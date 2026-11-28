namespace HdrToggle;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Command-line mode for testing and scripting: list monitors, switch HDR, without the tray.
        if (args.Length > 0) return Cli.Run(args);

        using var mutex = new Mutex(initiallyOwned: true, @"Local\HDRToggle", out bool first);
        if (!first) return 0; // already running in this session

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
        return 0;
    }
}
