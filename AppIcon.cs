using System.Windows.Media.Imaging;

namespace HdrToggle;

/// <summary>
/// app.ico, embedded in the exe: Color Profile Keeper's monitor with a brightness ramp on the screen.
/// It has a frame for each tray and taskbar size, so callers pick the one made for the size they need
/// rather than scaling a larger one down. Regenerate it with tools/make-icon.cs.
/// </summary>
internal static class AppIcon
{
    private static Stream Open() => typeof(AppIcon).Assembly.GetManifestResourceStream("app.ico")!;

    /// <summary>The frame closest to <paramref name="size"/> pixels, for the tray.</summary>
    public static Icon Create(int size)
    {
        using var stream = Open();
        return new Icon(stream, size, size);
    }

    /// <summary>A bitmap of the icon, for writing the notification icon to disk.</summary>
    public static Bitmap Draw(int size)
    {
        using var icon = Create(size);
        return icon.ToBitmap();
    }

    /// <summary>The icon for WPF, from the smallest frame that's at least <paramref name="size"/> pixels.</summary>
    public static BitmapSource ToImageSource(int size)
    {
        using var stream = Open();
        var frames = new IconBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        return frames.Where(f => f.PixelWidth >= size).MinBy(f => f.PixelWidth) ?? frames.MaxBy(f => f.PixelWidth)!;
    }
}
