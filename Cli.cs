using static HdrToggle.Native;

namespace HdrToggle;

/// <summary>
/// HdrToggle.exe --list                      monitors, HDR state, and whether settings include them
/// HdrToggle.exe --hdr on|off &lt;id|n|all&gt; switch one monitor (by settings id or display number) or every HDR monitor
/// HdrToggle.exe --toggle                    what the shortcut does, using settings.json
/// HdrToggle.exe --only &lt;name|id&gt;         include one saved monitor and leave out the others
/// </summary>
internal static class Cli
{
    private const string Usage = """
        Usage:
          HdrToggle --list
          HdrToggle --hdr on|off <id|display number|all>
          HdrToggle --toggle
          HdrToggle --only <name|id>

        --only includes one saved monitor in the HDR switch and leaves out the others. It takes a monitor's id
        or the start of its name, e.g. "LG TV". The monitor doesn't have to be connected.
        """;

    public static int Run(string[] args)
    {
        // A WinExe has no console of its own. Use the parent's, unless output is already redirected to a pipe or file.
        if (GetStdHandle(STD_OUTPUT_HANDLE) == IntPtr.Zero) AttachConsole(ATTACH_PARENT_PROCESS);

        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "--list":
                    return List();
                case "--hdr" when args.Length >= 3 && args[1] is "on" or "off":
                    return SetHdr(args[1] == "on", args[2]);
                case "--toggle":
                    return Toggle();
                // Joined, so an unquoted name still works: Start-Process passes '--only', 'LG TV' as --only LG TV.
                case "--only" when args.Length >= 2 && string.Join(' ', args[1..]).Trim() is { Length: > 0 } query:
                    return IncludeOnly(query);
                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            return 1;
        }
    }

    private static int List()
    {
        var settings = AppSettings.Load();
        var live = Displays.Enumerate();
        Console.WriteLine($"Settings: {AppSettings.FilePath}{(settings.IsNew ? " (not created yet)" : "")}");
        foreach (var m in live)
        {
            string included = settings.Find(m, live)?.Enabled == true ? "included" : "not included";
            string where = m.Active ? m.DisplayName : "inactive";
            string hdr = m.HdrSupported ? m.ColorModeText : "no HDR";
            string api = m.HasHdrStateApi ? "24H2 HDR API" : "advanced color API";
            Console.WriteLine($"{where,-10} {m.Label,-24} {hdr,-6} {included,-13} {api,-18} {m.Id}");
        }
        return 0;
    }

    private static int SetHdr(bool on, string which)
    {
        var live = Displays.Enumerate();
        var targets = which.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? live.Where(m => m.Active && m.HdrSupported).ToList()
            : live.Where(m => m.Active && (m.Id.Equals(which, StringComparison.OrdinalIgnoreCase)
                || m.DisplayNumber.ToString() == which
                || m.GdiName.EndsWith(which, StringComparison.OrdinalIgnoreCase))).ToList();
        if (targets.Count == 0)
        {
            Console.Error.WriteLine($"No connected monitor matches \"{which}\". Run --list to see them.");
            return 1;
        }

        int failures = 0;
        foreach (var m in targets)
        {
            if (!m.HdrSupported) { Console.WriteLine($"{m.Label}: doesn't support HDR"); failures++; continue; }
            int rc = Displays.SetHdr(m, on);
            Console.WriteLine(rc == 0 ? $"{m.Label}: HDR {(on ? "on" : "off")}" : $"{m.Label}: failed, error {rc}");
            if (rc != 0) failures++;
        }
        return failures == 0 ? 0 : 1;
    }

    private static int Toggle()
    {
        var settings = AppSettings.Load();
        if (settings.IsNew) settings.AddConnectedHdrMonitors(Displays.Enumerate());
        var r = HdrSwitcher.Toggle(settings.SnapshotMonitors());
        if (r.Problem is { } p) { Console.Error.WriteLine(p); return 1; }
        Console.WriteLine($"HDR {(r.TurnedOn ? "on" : "off")}: {string.Join(", ", r.Changed)}");
        if (r.Failed.Count > 0) Console.WriteLine($"Failed: {string.Join(", ", r.Failed)}");
        return r.Failed.Count == 0 ? 0 : 1;
    }

    private static int IncludeOnly(string query)
    {
        CommandResult result;
        if (Mutex.TryOpenExisting(Program.MutexName, out var running))
        {
            // The tray app saves its in-memory settings on every change, so it has to make this one too.
            running.Dispose();
            result = CommandPipe.Send(IncludeOnlyCommand.Name, query);
        }
        else
        {
            var settings = AppSettings.Load();
            result = IncludeOnlyCommand.Run(settings, query, () =>
            {
                try { settings.Save(); return null; }
                catch (Exception ex) { return $"Settings not saved: {ex.Message}"; }
            });
        }

        if (result.Output.Length > 0) Console.WriteLine(result.Output);
        if (result.Error.Length > 0) Console.Error.WriteLine(result.Error);
        return result.ExitCode;
    }
}
