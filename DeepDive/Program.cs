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
                using var remote = new RenderStore();
                if (ChooseProfile(remote))
                    Application.Run(new MainForm(remote, sessionNotice: null));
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

    private static bool ChooseProfile(RenderStore store)
    {
        var id = WindowsProfileId();
        var name = store.ProfileName(id);
        bool register = name is null;
        using var form = new Form
        {
            Text = register ? "Set up your profile" : "Sign in to Deep Dive",
            StartPosition = FormStartPosition.CenterScreen, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false
        };
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(16)
        };
        form.Controls.Add(panel);
        void Label(string text) => panel.Controls.Add(new Label { Text = text, AutoSize = true });
        Label(register ? "Your Windows profile" : "Select your profile");
        var profiles = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        profiles.Items.Add(name ?? Environment.UserName);
        if (register) profiles.SelectedIndex = 0;
        panel.Controls.Add(profiles);
        Label(register ? "Create a password (12–128 characters)" : "Password");
        var password = new TextBox { Width = 300, UseSystemPasswordChar = true, MaxLength = 128 };
        panel.Controls.Add(password);
        var confirm = new TextBox { Width = 300, UseSystemPasswordChar = true, MaxLength = 128 };
        using var confirmation = confirm;
        if (register)
        {
            Label("Confirm password");
            panel.Controls.Add(confirm);
        }
        var submit = new Button { Text = register ? "Create profile" : "Sign in", AutoSize = true, Enabled = false };
        panel.Controls.Add(submit);
        void Update() => submit.Enabled = profiles.SelectedIndex >= 0 && password.TextLength > 0 &&
            (!register || (password.TextLength >= 12 && password.Text == confirm.Text));
        profiles.SelectedIndexChanged += (_, _) => Update();
        password.TextChanged += (_, _) => Update();
        confirm.TextChanged += (_, _) => Update();
        submit.Click += (_, _) =>
        {
            try
            {
                store.SignIn(id, (string)profiles.SelectedItem!, password.Text, register);
                form.DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
            {
                MessageBox.Show(form, ex.Message, "Could not sign in");
                password.SelectAll();
                password.Focus();
            }
        };
        form.AcceptButton = submit;
        return form.ShowDialog() == DialogResult.OK;
    }
}
