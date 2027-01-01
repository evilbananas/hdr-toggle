using System.Text.Json;
using System.Text.Json.Serialization;

namespace HdrToggle;

internal sealed class MonitorConfig
{
    public string FriendlyName { get; set; } = "";
    public string Identity { get; set; } = "";       // human-readable EDID info, for the settings window
    public string? Model { get; set; }               // EDID manufacturer-product, e.g. "AUS-27F4"
    public string? LastDevicePath { get; set; }      // fallback match only, together with Model

    /// <summary>True: turning HDR on or off includes this monitor.</summary>
    public bool Enabled { get; set; }

    public MonitorConfig Clone() => (MonitorConfig)MemberwiseClone();
}

internal sealed class AppSettings
{
    /// <summary>Keyed by MonitorInfo.Id: the monitor's EDID manufacturer/product/serial, not its display number or port.</summary>
    public Dictionary<string, MonitorConfig> Monitors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The custom shortcut, e.g. "Ctrl+Alt+H". Null for none.</summary>
    public string? Hotkey { get; set; }

    /// <summary>Catch Win + Alt + B before Windows hands it to Game Bar, and switch our monitors instead.</summary>
    public bool UseWinAltB { get; set; } = true;

    /// <summary>Show a Windows notification each time HDR is switched. Failures are always shown.</summary>
    public bool NotifyOnToggle { get; set; } = true;

    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HDRToggle");

    public static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>Set when settings.json existed but could not be read or backed up; Save then refuses to overwrite it.</summary>
    [JsonIgnore] public bool ProtectExistingFile { get; private set; }

    /// <summary>No settings.json yet: the app's first run.</summary>
    [JsonIgnore] public bool IsNew { get; private set; }

    /// <summary>Copies of the monitor entries, for work done off the UI thread while the user may change settings.</summary>
    public List<(string Id, MonitorConfig Config)> SnapshotMonitors() =>
        Monitors.Select(kv => (kv.Key, kv.Value.Clone())).ToList();

    /// <summary>The saved entry for a connected monitor, if any. See <see cref="MonitorMatcher"/>.</summary>
    public MonitorConfig? Find(MonitorInfo m, IReadOnlyList<MonitorInfo> live)
    {
        var entries = Monitors.Select(kv => (Id: kv.Key, Config: kv.Value)).ToList();
        var match = MonitorMatcher.Assign(entries, live, e => e.Id, e => e.Config.Model, e => e.Config.LastDevicePath);
        return match.FirstOrDefault(kv => ReferenceEquals(kv.Value, m)).Key.Config;
    }

    /// <summary>The entry for a connected monitor, added (switched off) if it has none. Refreshes its name and port.</summary>
    public MonitorConfig Remember(MonitorInfo m, IReadOnlyList<MonitorInfo> live)
    {
        var config = Find(m, live);
        if (config is null)
        {
            config = new MonitorConfig();
            Monitors[m.Id] = config;
        }
        config.FriendlyName = m.Label;
        config.Identity = m.IdentityText;
        config.Model = m.Model;
        config.LastDevicePath = m.DevicePath;
        return config;
    }

    /// <summary>
    /// The ids of the saved entries that <paramref name="query"/> names, connected or not: the entry whose id it is,
    /// or else every entry whose name starts with it. Case-insensitive. More than one result means it's ambiguous.
    /// </summary>
    public List<string> MatchSaved(string query)
    {
        query = query.Trim();
        if (query.Length == 0) return [];
        if (Monitors.Keys.FirstOrDefault(k => k.Equals(query, StringComparison.OrdinalIgnoreCase)) is { } id) return [id];
        return Monitors.Where(kv => kv.Value.FriendlyName?.StartsWith(query, StringComparison.OrdinalIgnoreCase) == true)
            .Select(kv => kv.Key).ToList();
    }

    /// <summary>Includes the saved entry <paramref name="id"/> and leaves out all the others. False if nothing changed.</summary>
    public bool IncludeOnly(string id)
    {
        bool changed = false;
        foreach (var (key, config) in Monitors)
        {
            bool include = key.Equals(id, StringComparison.OrdinalIgnoreCase);
            if (config.Enabled == include) continue;
            config.Enabled = include;
            changed = true;
        }
        return changed;
    }

    /// <summary>First run: include every connected monitor that can do HDR, so the shortcut works straight away.</summary>
    public void AddConnectedHdrMonitors(IReadOnlyList<MonitorInfo> live)
    {
        foreach (var m in live.Where(m => m.Active && m.HdrSupported))
            Remember(m, live).Enabled = true;
    }

    public static AppSettings Load()
    {
        if (!File.Exists(FilePath)) return new AppSettings { IsNew = true };

        // Antivirus or sync software can hold the file for a moment at logon; wait that out.
        string? text = null;
        for (int attempt = 0; text is null; attempt++)
        {
            try { text = File.ReadAllText(FilePath); }
            catch (IOException) when (attempt < 10) { Thread.Sleep(300); }
            // Still gone after the retries (it existed a moment ago): nothing to protect, so it's a first run.
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                Log.Write("settings.json disappeared while loading; starting with new settings.");
                return new AppSettings { IsNew = true };
            }
            catch (Exception ex)
            {
                Log.Write($"Could not read settings: {ex.Message}. Not overwriting the file until the app restarts.");
                return new AppSettings { ProtectExistingFile = true };
            }
        }

        try
        {
            var s = JsonSerializer.Deserialize(text, SettingsJson.Default.AppSettings)
                ?? throw new JsonException("The file contains null.");
            s.Monitors = new(s.Monitors ?? [], StringComparer.OrdinalIgnoreCase);
            return s;
        }
        catch (Exception ex)
        {
            // Keep the damaged file, so starting fresh never destroys the only copy of the user's settings.
            string backup = $"{FilePath}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}";
            try
            {
                File.Copy(FilePath, backup);
                Log.Write($"Settings file is damaged ({ex.Message}); saved a copy as {Path.GetFileName(backup)} and starting fresh.");
                return new AppSettings();
            }
            catch (Exception copyEx)
            {
                Log.Write($"Settings file is damaged ({ex.Message}) and could not be backed up ({copyEx.Message}). Not overwriting it.");
                return new AppSettings { ProtectExistingFile = true };
            }
        }
    }

    public void Save()
    {
        if (ProtectExistingFile)
            throw new InvalidOperationException(
                "settings.json could not be read when the app started, so it won't be overwritten. Restart the app and try again.");
        Directory.CreateDirectory(Folder);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings));
        File.Move(tmp, FilePath, overwrite: true);
        IsNew = false;
    }
}

/// <summary>
/// Pairs saved monitors with connected monitors, one to one:
///  1. Exact identity first, so a monitor that is configured itself is never claimed by another entry.
///  2. Then same make and model on the same device path, but only for a monitor whose serial did not come
///     from the monitor driver. That covers a one-off driver lookup failure, where the identity changes,
///     without letting a second unit of the same model inherit another unit's setting.
///  3. Then model alone, for a monitor without a serial that moved to another port or graphics card. Only when it is
///     the one saved and the one connected monitor of that model. A replacement of the same model looks identical,
///     so it gets the old one's setting.
/// </summary>
internal static class MonitorMatcher
{
    public static Dictionary<T, MonitorInfo> Assign<T>(IReadOnlyList<T> entries, IReadOnlyList<MonitorInfo> live,
        Func<T, string> id, Func<T, string?> model, Func<T, string?> lastDevicePath) where T : notnull
    {
        var result = new Dictionary<T, MonitorInfo>();
        var taken = new HashSet<MonitorInfo>(ReferenceEqualityComparer.Instance);

        foreach (var e in entries)
        {
            var m = live.FirstOrDefault(x => !taken.Contains(x) && Same(x.Id, id(e)));
            if (m is not null) { result[e] = m; taken.Add(m); }
        }

        foreach (var e in entries)
        {
            if (result.ContainsKey(e) || model(e) is not { } mdl) continue;
            var m = live.FirstOrDefault(x => !taken.Contains(x) && !x.SerialFromDriver
                && Same(x.Model, mdl) && Same(x.DevicePath, lastDevicePath(e)));
            if (m is not null) { result[e] = m; taken.Add(m); }
        }

        foreach (var e in entries)
        {
            // An id without a serial is the model, then "@" and the port; see Displays.AssignIds.
            if (result.ContainsKey(e) || model(e) is not { } mdl
                || !id(e).StartsWith(mdl + "@", StringComparison.OrdinalIgnoreCase)
                || entries.Count(x => Same(model(x), mdl)) != 1) continue;
            var sameModel = live.Where(x => Same(x.Model, mdl)).ToList();
            if (sameModel is [{ Edid.HasSerial: false } m] && !taken.Contains(m)) { result[e] = m; taken.Add(m); }
        }
        return result;
    }

    /// <summary>The other way round: each connected monitor's saved entry. Monitors are compared by reference.</summary>
    public static Dictionary<MonitorInfo, T> ByMonitor<T>(Dictionary<T, MonitorInfo> assigned) where T : notnull
    {
        var result = new Dictionary<MonitorInfo, T>(ReferenceEqualityComparer.Instance);
        foreach (var (entry, monitor) in assigned) result[monitor] = entry;
        return result;
    }

    private static bool Same(string? a, string? b) => a is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJson : JsonSerializerContext;
