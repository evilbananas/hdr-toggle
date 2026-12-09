// Generates src/app.ico (the tray and program icon) and a preview PNG.
// Run from the repo root:  dotnet run --file tools/make-icon.cs -- [split|ramp] [preview.png]
// The screen design defaults to split; the preview defaults to icon-preview.png in the current folder.
#:package System.Drawing.Common@10.0.0
#:property TargetFramework=net10.0-windows

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// The tray and small icons ask for 16/20/24/28/32 at 100-200% scale, the taskbar for 24/30/36/42/48.
int[] sizes = [16, 20, 24, 28, 30, 32, 36, 40, 42, 48, 64, 256];
string icoPath = "src/app.ico";
string design = args.Length > 0 ? args[0] : "split";
string previewPath = args.Length > 1 ? args[1] : "icon-preview.png";

// What's on the screen, given a point on it (0-1 across, 0-1 down).
Func<double, double, Color> screen = design switch
{
    "split" => Split,
    "ramp" => (tx, _) => Ramp(tx),
    _ => throw new ArgumentException($"Unknown design \"{design}\". Use split or ramp."),
};

var frames = sizes.Select(size => Draw(size, screen)).ToList();
WriteIco(icoPath, frames);
WritePreview(previewPath, frames);
Console.WriteLine($"Wrote {Path.GetFullPath(icoPath)} and {Path.GetFullPath(previewPath)}");

// Color Profile Keeper's gray monitor (same frame, dark line and per-size layout, so the two apps match in the tray),
// with HDR Toggle's own screen instead of its spectrum. The design is on a 16-unit grid (at 16 px one unit is
// one pixel), but sizes that aren't a multiple of 16 can't just scale it: the rounding makes the edges uneven
// on the two sides. So each size gets its own whole-pixel layout from Fit.
static Bitmap Draw(int size, Func<double, double, Color> screen)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.PixelOffsetMode = PixelOffsetMode.Half;
    var l = Fit(size);
    float u = size / 16f;

    var gray = Color.FromArgb(150, 160, 176);
    var bezel = Color.FromArgb(30, 34, 40);
    using var grayBrush = new SolidBrush(gray);
    using var bezelBrush = new SolidBrush(bezel);

    int frameW = size - 2 * l.Margin, frameH = 2 * l.Frame + 2 * l.Line + l.BarH;
    FillRounded(bmp, new RectangleF(l.Margin, l.Top, frameW, frameH), 1.5f * u, gray);
    g.SmoothingMode = SmoothingMode.None;
    g.FillRectangle(bezelBrush, l.Margin + l.Frame, l.Top + l.Frame, frameW - 2 * l.Frame, frameH - 2 * l.Frame);

    // Each screen pixel averages a 4 x 4 grid of samples, so gradients stay smooth at 16 px, where one pixel
    // covers a big step of them, and an edge that falls inside a pixel is blended rather than jagged.
    int screenX = l.Margin + l.Frame + l.Line, screenY = l.Top + l.Frame + l.Line, screenW = 3 * l.BarW;
    const int n = 4;
    for (int y = 0; y < l.BarH; y++)
        for (int x = 0; x < screenW; x++)
        {
            int r = 0, gr = 0, bl = 0;
            for (int sy = 0; sy < n; sy++)
                for (int sx = 0; sx < n; sx++)
                {
                    var c = screen((x + (sx + 0.5) / n) / screenW, (y + (sy + 0.5) / n) / l.BarH);
                    r += c.R; gr += c.G; bl += c.B;
                }
            bmp.SetPixel(screenX + x, screenY + y, Color.FromArgb(r / (n * n), gr / (n * n), bl / (n * n)));
        }

    int neckY = l.Top + frameH;
    g.FillRectangle(grayBrush, (size - l.NeckW) / 2, neckY, l.NeckW, l.NeckH);
    g.Flush();
    FillRounded(bmp, new RectangleF((size - l.FootW) / 2, neckY + l.NeckH, l.FootW, l.FootH), l.FootH / 2f, gray);
    return bmp;
}

// Split: the left half plain SDR gray, the right half a bright HDR glow, warm white at the top to gold at the bottom.
static Color Split(double tx, double ty)
{
    if (tx < 0.5) return Color.FromArgb(78, 84, 96);
    Color top = Color.FromArgb(255, 250, 232), bottom = Color.FromArgb(255, 186, 64);
    int Mix(int a, int b) => (int)Math.Round(a + (b - a) * ty);
    return Color.FromArgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
}

// Ramp: near black on the left to bright gold on the right, for the wider range of brightness HDR adds.
// The color at t (0 = left edge, 1 = right edge): near black, a cool mid gray, gold, then warm white.
static Color Ramp(double t)
{
    (double At, Color C)[] stops =
    [
        (0.0, Color.FromArgb(24, 26, 34)), (0.45, Color.FromArgb(96, 104, 120)),
        (0.75, Color.FromArgb(255, 190, 70)), (1.0, Color.FromArgb(255, 252, 238)),
    ];
    int i = 1;
    while (i < stops.Length - 1 && t > stops[i].At) i++;
    var (a, b) = (stops[i - 1], stops[i]);
    double f = (t - a.At) / (b.At - a.At);
    int Mix(int x, int y) => (int)Math.Round(x + (y - x) * f);
    return Color.FromArgb(Mix(a.C.R, b.C.R), Mix(a.C.G, b.C.G), Mix(a.C.B, b.C.B));
}

// Fills a rounded rectangle with its own antialiasing: each pixel's alpha is the share of a 16 x 16 grid of
// sample points inside the shape. GDI+'s antialiasing comes out uneven between the left and right corners, which
// made the red side of the screen look lower; sampling like this gives mirror-image corners.
static void FillRounded(Bitmap bmp, RectangleF r, float radius, Color color)
{
    const int n = 16;
    radius = Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
    for (int y = (int)r.Top; y < (int)Math.Ceiling(r.Bottom); y++)
    for (int x = (int)r.Left; x < (int)Math.Ceiling(r.Right); x++)
    {
        int inside = 0;
        for (int sy = 0; sy < n; sy++)
        for (int sx = 0; sx < n; sx++)
        {
            float px = x + (sx + 0.5f) / n, py = y + (sy + 0.5f) / n;
            if (px < r.Left || px > r.Right || py < r.Top || py > r.Bottom) continue;
            float dx = Math.Max(Math.Max(r.Left + radius - px, px - (r.Right - radius)), 0);
            float dy = Math.Max(Math.Max(r.Top + radius - py, py - (r.Bottom - radius)), 0);
            if (dx * dx + dy * dy <= radius * radius) inside++;
        }
        if (inside == 0) continue;
        // Source-over onto whatever is already there.
        float a = inside / (float)(n * n);
        var dst = bmp.GetPixel(x, y);
        float da = dst.A / 255f, oa = a + da * (1 - a);
        int Mix(int s, int d) => (int)Math.Round((s * a + d * da * (1 - a)) / oa);
        bmp.SetPixel(x, y, Color.FromArgb((int)Math.Round(oa * 255), Mix(color.R, dst.R), Mix(color.G, dst.G), Mix(color.B, dst.B)));
    }
}

// The whole-pixel layout closest to the 16-unit design, with every part centered: equal bars, and the same
// frame and dark line widths on the left and right and on the top and bottom. Centering needs the bars' total
// width to have the same parity as the size, so at sizes like 20 the bars come out a pixel narrower than an
// exact scale-up would give, rather than lopsided.
static Layout Fit(int size)
{
    double u = size / 16.0;
    Layout? best = null;
    double bestErr = double.MaxValue;
    static double Sq(double x) => x * x;
    // Nothing worth having is more than a few pixels off its scaled-up value.
    int lo(double ideal, int min) => Math.Max(min, (int)ideal - 3);
    int hi(double ideal) => (int)Math.Ceiling(ideal) + 3;
    for (int margin = 0; margin <= 3; margin++)
    for (int frame = lo(u, 1); frame <= hi(u); frame++)
    for (int line = lo(u, 1); line <= hi(u); line++)
    {
        int bars3 = size - 2 * (margin + frame + line);
        if (bars3 < 3 || bars3 % 3 != 0) continue;
        int barW = bars3 / 3;
        for (int top = lo(u, 0); top <= hi(u); top++)
        for (int neckH = lo(2 * u, 1); neckH <= hi(2 * u); neckH++)
        for (int footH = lo(2 * u, 2); footH <= hi(2 * u); footH++)
        {
            int barH = size - top - 2 * frame - 2 * line - neckH - footH;
            if (barH < 1) continue;
            // Bars a bit too narrow cost more than a bit too wide, so a tie goes to the bigger screen.
            double barWeight = barW < 4 * u ? 4.5 : 3;
            double err = 4 * Sq(margin) + Sq(frame - u) + Sq(line - u) + barWeight * Sq(barW - 4 * u)
                + Sq(top - u) + Sq(barH - 7 * u) + Sq(neckH - 2 * u) + Sq(footH - 2 * u);
            if (err < bestErr) { bestErr = err; best = new(margin, frame, line, barW, top, barH, neckH, footH, 0, 0); }
        }
    }
    // Neck and foot widths only need the same parity as the size to sit centered.
    static int Even(double x, int size) { int n = (int)Math.Round(x); return (size - n) % 2 == 0 ? n : n + (x > n ? 1 : -1); }
    return best! with { NeckW = Even(4 * u, size), FootW = Even(10 * u, size) };
}

// ICO with 32-bit DIB frames up to 64 px (what System.Drawing.Icon and old shell paths read best)
// and a PNG frame for 256 px (what Explorer uses for large views).
static void WriteIco(string path, List<Bitmap> frames)
{
    var images = frames.Select(f => f.Width >= 256 ? Png(f) : Dib(f)).ToList();
    using var w = new BinaryWriter(File.Create(path));
    w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)frames.Count);
    int offset = 6 + 16 * frames.Count;
    for (int i = 0; i < frames.Count; i++)
    {
        int sz = frames[i].Width;
        w.Write((byte)(sz >= 256 ? 0 : sz)); w.Write((byte)(sz >= 256 ? 0 : sz));
        w.Write((byte)0); w.Write((byte)0);
        w.Write((ushort)1); w.Write((ushort)32);
        w.Write(images[i].Length); w.Write(offset);
        offset += images[i].Length;
    }
    foreach (var img in images) w.Write(img);
}

static byte[] Png(Bitmap b)
{
    using var ms = new MemoryStream();
    b.Save(ms, ImageFormat.Png);
    return ms.ToArray();
}

static byte[] Dib(Bitmap b)
{
    int n = b.Width;
    int maskStride = ((n + 31) / 32) * 4;
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    // BITMAPINFOHEADER; height is doubled to cover the AND mask.
    w.Write(40); w.Write(n); w.Write(n * 2); w.Write((ushort)1); w.Write((ushort)32);
    w.Write(0); w.Write(n * n * 4 + maskStride * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
    for (int y = n - 1; y >= 0; y--)
        for (int x = 0; x < n; x++)
        {
            var c = b.GetPixel(x, y);
            w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
        }
    // AND mask: 1 = transparent. Alpha already carries this, but older readers want it.
    for (int y = n - 1; y >= 0; y--)
    {
        var row = new byte[maskStride];
        for (int x = 0; x < n; x++)
            if (b.GetPixel(x, y).A == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
        w.Write(row);
    }
    return ms.ToArray();
}

// Each size at 1:1 and enlarged 6x with nearest-neighbour, on a dark and a light taskbar color.
static void WritePreview(string path, List<Bitmap> frames)
{
    var small = frames.Where(f => f.Width <= 48).ToList();
    const int zoom = 6, pad = 16;
    int rowH = 48 + 8 + 48 * zoom + pad * 2;
    int width = pad + small.Sum(f => Math.Max(f.Width * zoom, 60) + pad);
    using var sheet = new Bitmap(width, rowH * 2);
    using var g = Graphics.FromImage(sheet);
    g.InterpolationMode = InterpolationMode.NearestNeighbor;
    g.PixelOffsetMode = PixelOffsetMode.Half;
    Color[] bgs = [Color.FromArgb(32, 32, 32), Color.FromArgb(238, 240, 243)];
    for (int r = 0; r < 2; r++)
    {
        using (var bg = new SolidBrush(bgs[r])) g.FillRectangle(bg, 0, r * rowH, width, rowH);
        int x = pad;
        foreach (var f in small)
        {
            int y = r * rowH + pad;
            g.DrawImage(f, x, y, f.Width, f.Height);                                  // actual size
            g.DrawImage(f, new Rectangle(x, y + f.Height + 8, f.Width * zoom, f.Height * zoom)); // zoomed
            x += Math.Max(f.Width * zoom, 60) + pad;
        }
    }
    sheet.Save(path, ImageFormat.Png);
}

record Layout(int Margin, int Frame, int Line, int BarW, int Top, int BarH, int NeckH, int FootH, int NeckW, int FootW);
