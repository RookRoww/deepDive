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
                Application.Run(new MainForm(remote, "Render PostgreSQL"));
            }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(ex.Message, "Render setup required");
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
}
