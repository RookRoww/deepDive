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

    private static (List<LocalProfile> Profiles, bool Incomplete) ProfilesOnComputer(
        Func<Guid, string?> lookup, Guid ownId, string directory)
    {
        var choices = new List<LocalProfile>();
        var seen = new HashSet<Guid>();
        bool incomplete = false;
        void Add(Guid id)
        {
            if (!seen.Add(id)) return;
            try
            {
                var name = lookup(id);
                if (name is { Length: > 0 })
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
            }
        }

        Add(ownId);
        try
        {
            if (Directory.Exists(directory))
                foreach (var file in Directory.EnumerateFiles(directory, "*.profile"))
                    if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "D", out var id))
                        Add(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            incomplete = true;
        }
        if (choices.Count == 0) throw new InvalidOperationException("Could not load profiles. Check your connection and reopen Deep Dive.");
        return (choices, incomplete);
    }

    private static bool ChooseProfile(RenderStore store)
    {
        var ownId = WindowsProfileId();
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
        profiles.SelectedIndexChanged += (_, _) =>
        {
            password.Clear();
            confirm.Clear();
            Update();
        };
        password.TextChanged += (_, _) => Update();
        confirm.TextChanged += (_, _) => Update();
        Update();
        panel.Enabled = false;
        form.FormClosing += (_, e) => e.Cancel = !panel.Enabled && e.CloseReason == CloseReason.UserClosing;
        form.Shown += async (_, _) =>
        {
            try
            {
                var (choices, incomplete) = await Task.Run(() => ProfilesOnComputer(store.ProfileName, ownId, ProfileDirectory));
                profiles.Items.AddRange(choices.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
                if (choices.Count == 1 && choices[0].NeedsSetup) profiles.SelectedIndex = 0;
                status.Text = incomplete ? "Some profiles could not be loaded or shared." : "Select your profile";
            }
            catch (Exception ex)
            {
                MessageBox.Show(form, ex.Message, "Could not load profiles");
                form.DialogResult = DialogResult.Cancel;
            }
            finally { panel.Enabled = true; }
        };
        submit.Click += async (_, _) =>
        {
            if (profiles.SelectedItem is not LocalProfile selected) return;
            try
            {
                panel.Enabled = false;
                status.Text = "Signing in...";
                var value = password.Text;
                await Task.Run(() => store.SignIn(selected.Id, selected.Name, value, selected.NeedsSetup));
                if (selected.NeedsSetup && !await Task.Run(() => PublishProfile(selected.Id, ProfileDirectory)))
                    MessageBox.Show(form, "Your profile was created. Other Windows users may not see it on this computer.",
                        "Profile saved", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                panel.Enabled = true;
                form.DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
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
