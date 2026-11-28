using System.Drawing.Drawing2D;

namespace HdrToggle;

/// <summary>
/// Placeholder icon drawn in code until there's a real app.ico: a blue rounded square with a half-filled circle.
/// </summary>
internal static class AppIcon
{
    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = size / 16f;

        using (var square = RoundedRect(new RectangleF(1 * s, 1 * s, 14 * s, 14 * s), 3.5f * s))
        using (var blue = new SolidBrush(Color.FromArgb(0x00, 0x67, 0xC0)))
            g.FillPath(blue, square);

        var circle = new RectangleF(4.4f * s, 4.4f * s, 7.2f * s, 7.2f * s);
        using (var pen = new Pen(Color.White, Math.Max(1f, 1.3f * s)))
            g.DrawEllipse(pen, circle);
        g.FillPie(Brushes.White, circle.X, circle.Y, circle.Width, circle.Height, -90, 180);
        return bmp;
    }

    public static Icon Create(int size)
    {
        using var bmp = Draw(size);
        IntPtr handle = bmp.GetHicon();
        try
        {
            using var fromHandle = Icon.FromHandle(handle);
            return (Icon)fromHandle.Clone();
        }
        finally { Native.DestroyIcon(handle); }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
