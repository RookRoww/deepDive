using System.ComponentModel;
using System.Diagnostics;

namespace DeepDive;

internal sealed class Launcher
{
    private readonly Func<ProcessStartInfo, int?> _start;

    public Launcher() : this(StartProcess) { }

    internal Launcher(Action<ProcessStartInfo> start) => _start = info => { start(info); return null; };

    private Launcher(Func<ProcessStartInfo, int?> start) => _start = start;

    public IReadOnlyList<Result> Launch(Space space)
    {
        DateTime time = DateTime.Now;
        return space.Items.Where(item => item.Enabled).OrderBy(item => item.Order)
            .Select(item => LaunchItem(space.Id, item, time)).ToList();
    }

    private Result LaunchItem(int spaceId, Item item, DateTime time)
    {
        Result Outcome(string code, string message, bool needsFix = false) => new()
        {
            SpaceId = spaceId, ItemId = item.Id, Time = time,
            Code = code, Message = message, NeedsFix = needsFix
        };

        if (ItemRules.Validate(item) is { } error)
            return Outcome("INVALID_TARGET", error, true);

        string target = item.Target.Trim();
        string type = ItemRules.Code(item.Type);
        if (type == "APP" && string.Equals(Path.GetFullPath(target), Environment.ProcessPath,
            StringComparison.OrdinalIgnoreCase))
            return Outcome("SELF_LAUNCH", "Deep Dive is already open. Choose another application.", true);
        if (type == "APP" && !File.Exists(target))
            return Outcome("NOT_FOUND", "Application file not found or inaccessible.", true);
        if (type == "DOCUMENT" && !File.Exists(target))
            return Outcome("NOT_FOUND", "Document not found or inaccessible.", true);
        if (type == "FOLDER" && !Directory.Exists(target))
            return Outcome("NOT_FOUND", "Folder not found or inaccessible.", true);

        try
        {
            var exit = _start(new ProcessStartInfo
            {
                FileName = type == "WEBSITE" ? new Uri(target).AbsoluteUri : target,
                UseShellExecute = true,
                WorkingDirectory = type == "APP" ? Path.GetDirectoryName(target) ?? "" : ""
            });
            if (type == "APP" && exit is int code && code != 0)
                return Outcome("EARLY_EXIT", $"Application exited immediately with code {code}.", true);
            return type == "WEBSITE"
                ? Outcome("BROWSER_SENT", "Request sent to the default browser.")
                : Outcome("REQUEST_SENT", "Launch request sent.");
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException
            or UnauthorizedAccessException or ArgumentException)
        {
            string message = $"Windows could not open this item. {exception.Message}";
            return Outcome("LAUNCH_FAILED", message.Length > 255 ? message[..252] + "..." : message, true);
        }
    }

    private static int? StartProcess(ProcessStartInfo info)
    {
        using Process? process = Process.Start(info);
        // A successful shell request may hand off to another instance without a process handle.
        if (process is null || string.IsNullOrEmpty(info.WorkingDirectory)) return null;
        try { return process.WaitForExit(300) ? process.ExitCode : null; }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}
