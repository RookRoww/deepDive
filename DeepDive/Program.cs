using Microsoft.Win32;
using System.Net.Http;
using System.Security.Principal;
using Microsoft.Data.SqlClient;

namespace DeepDive;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        if (args.Contains("--check-render", StringComparer.OrdinalIgnoreCase))
        {
            RenderProbe.RunAsync().GetAwaiter().GetResult();
            return;
        }

        if (args.Contains("--demo", StringComparer.OrdinalIgnoreCase))
        {
            Application.Run(new MainForm(new SessionStore(),
                "Demo mode. Changes last until you close Deep Dive."));
            return;
        }

        if (!args.Contains("--localdb", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                while (true)
                {
                    using var remote = new RenderStore();
                    if (!ChooseProfile(remote)) break;
                    using var dashboard = new MainForm(remote, sessionNotice: null);
                    Application.Run(dashboard);
                    if (!dashboard.SwitchRequested) break;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(ex.Message, "Could not open your profile");
            }
            return;
        }

        var local = new LocalDbStore(new DbConnector(
            Environment.GetEnvironmentVariable("DEEPDIVE_DB_NAME")?.Trim() is { Length: > 0 } name ? name : "DeepDive"));
        try
        {
            local.CheckResultTable();
            Application.Run(new MainForm(local, "LocalDB latency test"));
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(ex.Message, "LocalDB unavailable");
        }
    }

    private static Guid WindowsProfileId()
    {
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        using var gate = new Mutex(false, @"Local\DeepDive.Profile." + sid);
        try { gate.WaitOne(); } catch (AbandonedMutexException) { }
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\DeepDive");
            if (Guid.TryParse(key.GetValue("ProfileId") as string, out var saved)) return saved;
            var id = Guid.NewGuid();
            key.SetValue("ProfileId", id.ToString());
            return id;
        }
        finally { gate.ReleaseMutex(); }
    }


    private sealed record LocalProfile(Guid Id, string Name, bool NeedsSetup = false)
    {
        public override string ToString() => Name;
    }

    private static string ProfileDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "Deep Dive", "Profiles");

    private static bool PublishProfile(Guid id, string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"{id:D}.profile");
            if (File.Exists(path)) return true;
            using var marker = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static HashSet<Guid> ProfileIds(Guid ownId, string directory, out bool incomplete)
    {
        var ids = new HashSet<Guid> { ownId };
        incomplete = false;
        try
        {
            if (Directory.Exists(directory))
                foreach (var file in Directory.EnumerateFiles(directory, "*.profile"))
                    if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "D", out var id))
                        ids.Add(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            incomplete = true;
        }
        return ids;
    }

    private static (List<LocalProfile> Profiles, bool Incomplete) ProfilesOnComputer(
        Func<Guid, string?> lookup, Guid ownId, string directory, string cache)
    {
        var choices = new List<LocalProfile>();
        var ids = ProfileIds(ownId, directory, out var incomplete);
        foreach (var id in ids)
        {
            try
            {
                var name = lookup(id);
                CacheName(cache, id, name);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    choices.Add(new LocalProfile(id, name));
                    if (id == ownId && !PublishProfile(id, directory)) incomplete = true;
                }
                else if (id == ownId)
                    choices.Add(new LocalProfile(id, Environment.UserName, true));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                or InvalidOperationException or System.Text.Json.JsonException or IOException)
            {
                incomplete = true;
                if (CachedName(cache, id) is string saved) choices.Add(new LocalProfile(id, saved));
            }
        }
        if (choices.Count == 0) throw new InvalidOperationException("Could not load profiles. Check your connection and reopen Deep Dive.");
        return (choices, incomplete);
    }

    private static bool ChooseProfile(RenderStore store)
    {
        var authority = RenderStore.ServiceAddress().GetLeftPart(UriPartial.Authority);
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(authority)));
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Deep Dive", "ProfileNames", key);
        // A cached sign-in can finish while public name lookups are still running.
        using var lookup = new RenderStore();
        return ShowProfiles(store, WindowsProfileId(), ProfileDirectory, cache, lookup.ProfileName);
    }

    private static string? CachedName(string cache, Guid id)
    {
        try
        {
            var file = new FileInfo(Path.Combine(cache, $"{id:D}.txt"));
            if (!file.Exists || file.Length > 400) return null;
            var name = File.ReadAllText(file.FullName);
            return name.Length <= 100 && !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl)
                ? name : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void CacheName(string cache, Guid id, string? name)
    {
        try
        {
            var path = Path.Combine(cache, $"{id:D}.txt");
            if (string.IsNullOrWhiteSpace(name))
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            if (CachedName(cache, id) == name) return;
            Directory.CreateDirectory(cache);
            File.WriteAllText(path, name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A restricted Windows account can still sign in through Render.
        }
    }

    private static bool ShowProfiles(RenderStore store, Guid ownId, string directory, string cache,
        Func<Guid, string?> lookup)
    {
        using var form = new Form
        {
            Text = "Sign in to Deep Dive",
            StartPosition = FormStartPosition.CenterScreen, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false
        };
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(16)
        };
        form.Controls.Add(panel);
        Label AddLabel(string text)
        {
            var label = new Label { Text = text, AutoSize = true };
            panel.Controls.Add(label);
            return label;
        }
        var status = AddLabel("Loading profiles...");
        var profiles = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        panel.Controls.Add(profiles);
        var prompt = AddLabel("Password");
        var password = new TextBox { Width = 300, UseSystemPasswordChar = true, MaxLength = 128 };
        panel.Controls.Add(password);
        var confirmLabel = AddLabel("Confirm password");
        var confirm = new TextBox { Width = 300, UseSystemPasswordChar = true, MaxLength = 128 };
        panel.Controls.Add(confirm);
        var submit = new Button { Text = "Sign in", AutoSize = true };
        panel.Controls.Add(submit);

        void Update()
        {
            var selected = profiles.SelectedItem as LocalProfile;
            bool setup = selected?.NeedsSetup == true;
            prompt.Text = setup ? "Create a password (12–128 characters)" : "Password";
            confirm.Visible = confirmLabel.Visible = setup;
            submit.Text = setup ? "Create profile" : "Sign in";
            submit.Enabled = selected is not null && password.TextLength > 0 &&
                (!setup || (password.TextLength >= 12 && password.Text == confirm.Text));
        }
        bool updating = false;
        profiles.SelectedIndexChanged += (_, _) =>
        {
            if (updating) return;
            password.Clear();
            confirm.Clear();
            Update();
        };
        password.TextChanged += (_, _) => Update();
        confirm.TextChanged += (_, _) => Update();
        void Display(List<LocalProfile> choices, bool incomplete)
        {
            var selected = profiles.SelectedItem as LocalProfile;
            updating = true;
            profiles.BeginUpdate();
            try
            {
                profiles.Items.Clear();
                profiles.Items.AddRange(choices.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
                if (selected is not null && choices.Contains(selected))
                    profiles.SelectedItem = selected;
                else
                {
                    password.Clear();
                    confirm.Clear();
                    if (choices.Count == 1 && choices[0].NeedsSetup) profiles.SelectedIndex = 0;
                }
            }
            finally
            {
                profiles.EndUpdate();
                updating = false;
            }
            Update();
            status.Text = incomplete ? "Some profiles could not be refreshed." : "Select your profile";
        }

        Update();
        bool signingIn = false;
        form.FormClosing += (_, e) => e.Cancel = signingIn && e.CloseReason == CloseReason.UserClosing;
        form.Shown += async (_, _) =>
        {
            var cached = new List<LocalProfile>();
            foreach (var id in ProfileIds(ownId, directory, out _))
                if (CachedName(cache, id) is string name) cached.Add(new LocalProfile(id, name));
            if (cached.Count > 0) Display(cached, false);
            try
            {
                var (choices, incomplete) = await Task.Run(() => ProfilesOnComputer(lookup, ownId, directory, cache));
                if (form.IsDisposed || !form.Visible || signingIn) return;
                if (!cached.SequenceEqual(choices) || incomplete) Display(choices, incomplete);
            }
            catch (Exception ex)
            {
                if (form.IsDisposed || !form.Visible || signingIn) return;
                if (cached.Count > 0) status.Text = "Showing saved names. Sign-in requires a connection.";
                else
                {
                    MessageBox.Show(form, ex.Message, "Could not load profiles");
                    form.DialogResult = DialogResult.Cancel;
                }
            }
        };
        submit.Click += async (_, _) =>
        {
            if (profiles.SelectedItem is not LocalProfile selected) return;
            try
            {
                signingIn = true;
                panel.Enabled = false;
                status.Text = "Signing in...";
                var value = password.Text;
                await Task.Run(() => store.SignIn(selected.Id, selected.Name, value, selected.NeedsSetup));
                if (selected.NeedsSetup) CacheName(cache, selected.Id, selected.Name);
                if (selected.NeedsSetup && !await Task.Run(() => PublishProfile(selected.Id, directory)))
                    MessageBox.Show(form, "Your profile was created. Other Windows users may not see it on this computer.",
                        "Profile saved", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                signingIn = false;
                panel.Enabled = true;
                form.DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                signingIn = false;
                panel.Enabled = true;
                status.Text = "Select your profile";
                MessageBox.Show(form, ex.Message, "Could not sign in");
                password.SelectAll();
                password.Focus();
            }
        };
        form.AcceptButton = submit;
        return form.ShowDialog() == DialogResult.OK;
    }
}
