namespace HdrToggle;

internal sealed record ToggleResult(bool TurnedOn, List<string> Changed, List<string> Failed, string? Problem);

/// <summary>Turns HDR on or off together for every connected monitor that is switched on in the settings.</summary>
internal static class HdrSwitcher
{
    /// <summary>The connected monitors a switch would change right now.</summary>
    public static List<MonitorInfo> IncludedLive(AppSettings settings, IReadOnlyList<MonitorInfo> live)
    {
        var entries = settings.Monitors.Select(kv => (Id: kv.Key, Config: kv.Value)).ToList();
        return MonitorMatcher.Assign(entries, live, e => e.Id, e => e.Config.Model, e => e.Config.LastDevicePath)
            .Where(kv => kv.Key.Config.Enabled && kv.Value.Active && kv.Value.HdrSupported)
            .Select(kv => kv.Value)
            .ToList();
    }

    /// <summary>What a press would do: true turns HDR on, false off.</summary>
    public static bool WouldTurnOn(List<MonitorInfo> included) => !(included.Count > 0 && included.All(m => m.HdrOn));

    /// <summary>
    /// If every included monitor already has HDR on, turns them all off; otherwise turns them all on,
    /// so one press always leaves them matching. Safe to call off the UI thread with a settings snapshot.
    /// </summary>
    public static ToggleResult Toggle(List<(string Id, MonitorConfig Config)> monitors)
    {
        var live = Displays.Enumerate();
        var matched = MonitorMatcher.Assign(monitors, live, e => e.Id, e => e.Config.Model, e => e.Config.LastDevicePath);
        var targets = matched.Where(kv => kv.Key.Config.Enabled && kv.Value.Active && kv.Value.HdrSupported)
            .Select(kv => kv.Value).ToList();

        if (targets.Count == 0)
        {
            bool anyIncluded = monitors.Any(e => e.Config.Enabled);
            return new ToggleResult(false, [], [], anyIncluded
                ? "None of the monitors you picked are connected."
                : "No monitors are picked. Open the tray menu and check the monitors to switch.");
        }

        bool turnOn = !targets.All(m => m.HdrOn);
        var changed = new List<string>();
        var failed = new List<string>();
        foreach (var m in targets)
        {
            if (m.HdrOn == turnOn) { changed.Add(m.Label); continue; }
            int rc = Displays.SetHdr(m, turnOn);
            if (rc == 0) changed.Add(m.Label);
            else
            {
                failed.Add(m.Label);
                Log.Write($"{m.Label} ({m.DisplayName}): could not turn HDR {(turnOn ? "on" : "off")}, error {rc}.");
            }
        }
        return new ToggleResult(turnOn, changed, failed, null);
    }
}
