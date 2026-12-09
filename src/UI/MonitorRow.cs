using System.ComponentModel;

namespace HdrToggle;

/// <summary>One monitor card: a connected monitor, or a saved one that isn't connected.</summary>
internal sealed class MonitorRow : INotifyPropertyChanged
{
    private bool _enabled, _expanded;

    /// <summary>The settings key: the saved entry's, or the live monitor's when it has none yet.</summary>
    public required string Id { get; init; }
    public MonitorInfo? Live { get; init; }
    public required string Name { get; init; }
    public required string Identity { get; init; }

    public bool Enabled
    {
        get => _enabled;
        set { _enabled = value; Changed(nameof(Enabled)); Changed(nameof(IsDimmed)); Changed(nameof(Detail)); Changed(nameof(DetailKind)); }
    }

    public bool Expanded
    {
        get => _expanded;
        set { _expanded = value; Changed(nameof(Expanded)); }
    }

    public bool NoHdr => Live is { Active: true, HdrSupported: false };
    public bool CanEnable => !NoHdr;
    public bool CanIdentify => Live is { Active: true };
    public bool CanForget => Live is null;
    public bool IsDimmed => !Enabled || Live is not { Active: true };

    public string Subtitle => Live switch
    {
        null => "Not connected",
        { Active: false } => "Turned off in Windows display settings",
        { HdrSupported: false } m => $"{m.DisplayName} · No HDR support",
        var m => $"{m.DisplayName} · {m.ColorModeText}",
    };

    public string Detail =>
        NoHdr ? "This monitor doesn't support HDR"
        : !Enabled ? "Left alone when you switch HDR"
        : Live is null ? "Switched with the others once it's connected"
        : !Live.Active ? "Switched with the others once it's turned back on in Windows"
        : "Switched when you switch HDR";

    public string DetailKind => !NoHdr && Enabled ? "Ok" : "Info";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
