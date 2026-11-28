namespace HdrToggle;

internal static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static string FilePath { get; set; } = Path.Combine(AppSettings.Folder, "log.txt");

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > MaxBytes)
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
            catch { /* logging must never take the app down */ }
        }
    }

    /// <summary>
    /// Opens an Explorer window with the log file selected. Opening the file itself goes to the user's .txt editor,
    /// which may add it to an existing window in the background (VS Code does), so it looks like nothing happened.
    /// Throws if Explorer can't be started.
    /// </summary>
    public static void ShowInExplorer() => ShowFile(FilePath, Gate);

    /// <summary>Opens Explorer with <paramref name="path"/> selected, creating an empty file first if it's missing.</summary>
    public static void ShowFile(string path, object? gate = null)
    {
        lock (gate ?? new object())
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (File.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite)) { }
            }
            catch { /* best effort; Explorer still opens */ }
        }
        System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
    }
}
