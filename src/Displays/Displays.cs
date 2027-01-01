using System.Runtime.InteropServices;
using static HdrToggle.Native;

namespace HdrToggle;

/// <summary>One physical monitor as seen by the DisplayConfig API.</summary>
internal sealed record MonitorInfo(
    string Id,             // what settings are keyed by; see Displays.AssignIds
    EdidIdentity? Edid,    // manufacturer / product / serial reported by the monitor
    string DevicePath,     // \\?\DISPLAY#<hw id>#<instance>#{guid}; the instance part depends on the port
    string FriendlyName,   // from EDID, e.g. "LG TV SSCR2"
    bool Active,           // part of the desktop right now
    LUID TargetAdapterId,
    uint TargetId,
    string GdiName,        // \\.\DISPLAYn, empty when inactive
    bool HdrSupported,
    bool HdrOn,
    bool AcmOn,            // Auto Color Management is what's active right now (HDR off, ACM on)
    bool HasHdrStateApi,   // Windows reports HDR separately from ACM (24H2+), so the HDR-only set call works too
    bool SerialFromDriver, // the serial came from the monitor driver (WMI), not just the EDID
    uint SourceId,         // the desktop's video source; only meaningful when Active
    uint ConnectorInstance,
    int DisplayNumber = 0) // the number Windows Settings shows ("Display 1"); 0 when not part of the desktop
{
    /// <summary>The current color mode: "HDR", "ACM" or "SDR".</summary>
    public string ColorModeText => HdrOn ? "HDR" : AcmOn ? "ACM" : "SDR";

    public string Label => string.IsNullOrEmpty(FriendlyName) ? (Edid?.Name ?? DevicePath) : FriendlyName;

    /// <summary>"Display 1" as in Windows Settings, or empty when the monitor isn't part of the desktop.</summary>
    public string DisplayName => DisplayNumber > 0 ? $"Display {DisplayNumber}" : "";

    /// <summary>EDID manufacturer-product, e.g. "AUS-27F4"; the fallback match key together with DevicePath.</summary>
    public string? Model => Edid is { } e ? $"{e.Manufacturer}-{e.ProductCode:X4}" : null;

    public string IdentityText => Edid is null ? "no EDID"
        : Edid.Serial is null ? $"{Edid.Manufacturer} {Edid.ProductCode:X4}" : $"{Edid.Manufacturer} {Edid.ProductCode:X4}, {Edid.Serial}";
}

internal static class Displays
{
    /// <summary>Every connected monitor, active ones first. Inactive-but-connected ones are included (Active = false).</summary>
    public static List<MonitorInfo> Enumerate()
    {
        var paths = Query(QDC_ALL_PATHS);
        var byTarget = new Dictionary<(LUID, uint), PATH_INFO>();

        foreach (var p in paths)
        {
            if (p.targetInfo.targetAvailable == 0) continue;
            var key = (p.targetInfo.adapterId, p.targetInfo.id);
            bool active = (p.flags & DISPLAYCONFIG_PATH_ACTIVE) != 0;
            if (!byTarget.TryGetValue(key, out var existing) || (active && (existing.flags & DISPLAYCONFIG_PATH_ACTIVE) == 0))
                byTarget[key] = p;
        }

        var result = new List<MonitorInfo>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in byTarget.Values)
        {
            var info = Describe(p);
            if (info is not null && seenPaths.Add(info.DevicePath)) result.Add(info);
        }

        return NumberDisplays(AssignIds(result).ToList())
            .OrderByDescending(m => m.Active).ThenBy(m => m.DisplayNumber).ThenBy(m => m.Label).ToList();
    }

    /// <summary>
    /// The numbers Windows Settings shows. The \\.\DISPLAYn names don't match them: n goes up each time the driver
    /// recreates a display (driver updates, some sleeps and replugs), so it drifts to 6, 7 and beyond. Each graphics
    /// card numbers its video sources from 0, and with one card Settings shows that number plus one. With several
    /// cards, number the sources in order across them.
    /// </summary>
    private static IEnumerable<MonitorInfo> NumberDisplays(List<MonitorInfo> monitors)
    {
        var active = monitors.Where(m => m.Active).ToList();
        bool oneCard = active.Select(m => m.TargetAdapterId).Distinct().Count() <= 1;
        var order = active.OrderBy(m => m.TargetAdapterId.HighPart).ThenBy(m => m.TargetAdapterId.LowPart).ThenBy(m => m.SourceId).ToList();
        foreach (var m in monitors)
        {
            if (!m.Active) yield return m;
            else yield return m with { DisplayNumber = oneCard ? (int)m.SourceId + 1 : order.IndexOf(m) + 1 };
        }
    }

    /// <summary>
    /// Turns HDR on or off for one monitor. On 24H2+ this uses the HDR-only call, so a monitor with
    /// Auto Color Management keeps ACM when HDR goes off; older Windows only has the "advanced color" call.
    /// </summary>
    /// <returns>0 on success, otherwise the Win32 error code.</returns>
    public static int SetHdr(MonitorInfo m, bool on)
    {
        if (m.HasHdrStateApi)
        {
            int rc = Set(DEVICE_INFO_SET_HDR_STATE, m, on);
            if (rc == 0) return 0;
            Log.Write($"{m.Label}: HDR state call failed ({rc}); trying the advanced color call.");
        }
        return Set(DEVICE_INFO_SET_ADVANCED_COLOR_STATE, m, on);
    }

    private static int Set(int type, MonitorInfo m, bool on)
    {
        var state = new SET_COLOR_STATE
        {
            header = Header<SET_COLOR_STATE>(type, m.TargetAdapterId, m.TargetId),
            value = on ? 1u : 0u,
        };
        return DisplayConfigSetDeviceInfo(ref state);
    }

    /// <summary>
    /// Settings key per monitor, so settings follow the monitor rather than a display number or port:
    ///  1. EDID manufacturer + product + serial, when the monitor reports a serial and no other connected monitor shares it.
    ///  2. Otherwise that EDID key plus the device instance (port-specific), so identical serial-less monitors stay apart.
    ///     MonitorMatcher still finds one that moved to another port if it's the only one of its model.
    ///  3. With no readable EDID at all, the device path.
    /// </summary>
    private static IEnumerable<MonitorInfo> AssignIds(List<MonitorInfo> monitors)
    {
        var counts = monitors.Where(m => m.Edid is not null)
            .GroupBy(m => m.Edid!.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        foreach (var m in monitors)
        {
            string id = m.Edid switch
            {
                null => m.DevicePath,
                { HasSerial: true } e when counts[e.Key] == 1 => e.Key,
                var e => $"{e.Key}@{InstancePart(m.DevicePath)}",
            };
            yield return m with { Id = id };
        }
    }

    private static string InstancePart(string devicePath)
    {
        var parts = devicePath.Split('#');
        return parts.Length >= 3 ? parts[2] : devicePath;
    }

    private static PATH_INFO[] Query(uint flags)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (GetDisplayConfigBufferSizes(flags, out uint np, out uint nm) != 0) return [];
            var paths = new PATH_INFO[np];
            IntPtr modes = Marshal.AllocHGlobal((int)Math.Max(1, nm) * MODE_INFO_SIZE);
            try
            {
                int rc = QueryDisplayConfig(flags, ref np, paths, ref nm, modes, IntPtr.Zero);
                if (rc == 0) return paths.AsSpan(0, (int)np).ToArray();
                if (rc != ERROR_INSUFFICIENT_BUFFER) return []; // anything else: give up quietly
                // Topology changed between the two calls; retry.
            }
            finally { Marshal.FreeHGlobal(modes); }
        }
        return [];
    }

    private static MonitorInfo? Describe(PATH_INFO p)
    {
        var tn = new TARGET_DEVICE_NAME
        {
            header = Header<TARGET_DEVICE_NAME>(DEVICE_INFO_GET_TARGET_NAME, p.targetInfo.adapterId, p.targetInfo.id)
        };
        if (DisplayConfigGetDeviceInfo(ref tn) != 0 || string.IsNullOrEmpty(tn.monitorDevicePath)) return null;

        bool active = (p.flags & DISPLAYCONFIG_PATH_ACTIVE) != 0;
        string gdi = "";
        if (active)
        {
            var sn = new SOURCE_DEVICE_NAME
            {
                header = Header<SOURCE_DEVICE_NAME>(DEVICE_INFO_GET_SOURCE_NAME, p.sourceInfo.adapterId, p.sourceInfo.id)
            };
            if (DisplayConfigGetDeviceInfo(ref sn) == 0) gdi = sn.viewGdiDeviceName;
        }

        var (hdrSupported, hdrOn, acmOn, newApi) = GetColorState(p.targetInfo.adapterId, p.targetInfo.id);

        // Manufacturer/product from the cached EDID; serial from the monitor driver (WMI, cached) when it has one,
        // because many monitors leave the serial out of the EDID or only put a short number there.
        var edid = Edid.ForDevicePath(tn.monitorDevicePath);
        bool fromDriver = false;
        if (edid is not null && MonitorSerials.For(tn.monitorDevicePath) is { } fullSerial)
        {
            edid = edid with { Serial = fullSerial };
            fromDriver = true;
        }

        return new MonitorInfo("", edid, tn.monitorDevicePath, tn.monitorFriendlyDeviceName, active,
            p.targetInfo.adapterId, p.targetInfo.id, gdi, hdrSupported, hdrOn, acmOn, newApi, fromDriver,
            p.sourceInfo.id, tn.connectorInstance);
    }

    /// <summary>
    /// HDR and ACM state. Windows 11 24H2+ reports the active mode (SDR, WCG = ACM, HDR) separately.
    /// The older call only says "advanced color on", which is also true with ACM on, so it is only used
    /// where the new call isn't available, and reports no ACM.
    /// </summary>
    private static (bool hdrSupported, bool hdrOn, bool acmOn, bool newApi) GetColorState(LUID adapter, uint targetId)
    {
        var v2 = new ADVANCED_COLOR_INFO_2 { header = Header<ADVANCED_COLOR_INFO_2>(DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2, adapter, targetId) };
        if (DisplayConfigGetDeviceInfo(ref v2) == 0)
            return ((v2.value & 0x10) != 0, v2.activeColorMode == 2, v2.activeColorMode == 1, true);

        var v1 = new ADVANCED_COLOR_INFO { header = Header<ADVANCED_COLOR_INFO>(DEVICE_INFO_GET_ADVANCED_COLOR_INFO, adapter, targetId) };
        if (DisplayConfigGetDeviceInfo(ref v1) == 0)
            return ((v1.value & 0x1) != 0, (v1.value & 0x2) != 0, false, false);

        return (false, false, false, false);
    }

    private static DEVICE_INFO_HEADER Header<T>(int type, LUID adapter, uint id) =>
        new() { type = type, size = Marshal.SizeOf<T>(), adapterId = adapter, id = id };
}
