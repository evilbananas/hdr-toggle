namespace HdrToggle;

internal static class Program
{
    /// <summary>Set by a second launch, so starting the app again (say from the Start menu) opens its settings.</summary>
    public const string ShowSettingsEventName = @"Local\HDRToggle.ShowSettings";

    /// <summary>Held by the tray app while it runs in this session.</summary>
    public const string MutexName = @"Local\HDRToggle";

    [STAThread]
    private static int Main(string[] args)
    {
        // Command-line mode for testing and scripting: list monitors, switch HDR, without the tray.
        if (args.Length > 0) return Cli.Run(args);

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool first);
        if (!first)
        {
            // Already running in this session: ask that copy to show its settings. This launch came from the user, so it
            // may bring a window to the front; pass that on, or the settings window would open behind the others.
            try
            {
                Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                using var show = EventWaitHandle.OpenExisting(ShowSettingsEventName);
                show.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { /* it's still starting or just exiting */ }
            return 0;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
        return 0;
    }
}
