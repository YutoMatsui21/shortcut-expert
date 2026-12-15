using System.Drawing;
using System.Security.Cryptography;

// The Windows 11 XAML switcher can expose just its host through UIA. Paint a pair of
// per-run swatches on our destination and look for a new, continuous selection rim.
internal sealed class SwitchPreview(nint target)
{
    internal nint Target { get; } = target;

    private static int RandomChannel() => RandomNumberGenerator.GetInt32(16, 72);

    private readonly Color left = Color.FromArgb(
        RandomChannel(),
        255 - RandomChannel(),
        255 - RandomChannel()
    );
    private readonly Color right = Color.FromArgb(
        255 - RandomChannel(),
        RandomChannel(),
        255 - RandomChannel()
    );

    internal void Paint(Graphics surface, Rectangle area)
    {
        using var first = new SolidBrush(left);
        using var second = new SolidBrush(right);
        surface.FillRectangle(second, area);
        surface.FillRectangle(first, area.X, area.Y, area.Width / 2, area.Height);
    }

    private static int Difference(Color a, Color b) =>
        Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    private static bool Same(Color a, Color b) => Difference(a, b) <= 12;

    internal Rectangle? Locate(Bitmap image, out bool ambiguous)
    {
        ambiguous = false;
        Rectangle? found = null;
        for (int y = 12; y < image.Height; y += 12)
        for (int x = 12; x + 24 < image.Width; x += 12)
        {
            if (found?.Contains(x, y) == true || !Same(image.GetPixel(x, y), left))
                continue;
            if (!Same(image.GetPixel(x + 24, y), right))
                continue;
            var rect = Extent(image, x, y);
            if (rect.Width < 80 || rect.Height < 50 || !Matches(image, rect))
                continue;
            if (found.HasValue)
            {
                ambiguous = true;
                return null;
            }
            found = rect;
        }
        return found;
    }

    private Rectangle Extent(Bitmap image, int x, int y)
    {
        int l = x,
            r = x + 24,
            t = y,
            b = y;
        while (l > 0 && Same(image.GetPixel(l - 1, y), left))
            l--;
        while (r + 1 < image.Width && Same(image.GetPixel(r + 1, y), right))
            r++;
        while (t > 0 && Same(image.GetPixel(x, t - 1), left))
            t--;
        while (b + 1 < image.Height && Same(image.GetPixel(x, b + 1), left))
            b++;
        return Rectangle.FromLTRB(l, t, r + 1, b + 1);
    }

    internal bool Matches(Bitmap image, Rectangle rect)
    {
        for (int row = 1; row <= 3; row++)
        for (int column = 1; column <= 7; column++)
        {
            if (column == 4)
                continue;
            var sample = image.GetPixel(
                rect.Left + column * rect.Width / 8,
                rect.Top + row * rect.Height / 4
            );
            if (!Same(sample, column < 4 ? left : right))
                return false;
        }
        return true;
    }

    // Scan across each side, perpendicular to the rim. A single changed edge
    // (for example the adjoining selected preview) is not sufficient.
    internal static bool Selected(Bitmap image, Rectangle r, double scale)
    {
        Color? rim = null;
        foreach (int fraction in new[] { 1, 2, 3 })
        {
            int x = r.Left + r.Width * fraction / 4;
            int y = r.Top + r.Height * fraction / 4;
            if (
                !Edge(image, r.Left, y, -1, 0, scale, ref rim)
                || !Edge(image, r.Right, y, 1, 0, scale, ref rim)
                || !Edge(image, x, r.Bottom, 0, 1, scale, ref rim)
                || !Edge(image, x, r.Top, 0, -1, scale, ref rim)
            )
                return false;
        }
        return true;
    }

    private static bool Edge(
        Bitmap image,
        int x,
        int y,
        int dx,
        int dy,
        double scale,
        ref Color? rim
    )
    {
        Color At(int distance) => image.GetPixel(x + dx * distance, y + dy * distance);
        int offset = dy < 0 ? 64 : 0;
        int gap = (int)Math.Ceiling(3 * scale);
        for (int i = (int)((offset + 7) * scale); i <= (offset + 13) * scale; i++)
        {
            Color candidate = At(i);
            if (rim is { } known && !Same(known, candidate))
                continue;
            if (Difference(candidate, At(i - gap)) < 80 || Difference(candidate, At(i + gap)) < 80)
                continue;
            rim = candidate;
            return true;
        }
        return false;
    }

    internal static bool TestSelection()
    {
        var marker = new SwitchPreview(0);
        using var image = new Bitmap(500, 320);
        var panel = new Rectangle(70, 105, 180, 110);
        using var canvas = Graphics.FromImage(image);
        canvas.Clear(Color.Black);
        marker.Paint(canvas, panel);
        if (marker.Locate(image, out _) != panel || Selected(image, panel, 1))
            return false;
        using var pen = new Pen(Color.White, 4);
        var rim = new Rectangle(60, 31, 200, 194);
        canvas.DrawLine(pen, rim.Left, rim.Top, rim.Left, rim.Bottom);
        if (Selected(image, panel, 1))
            return false;
        canvas.DrawRectangle(pen, rim);
        if (!Selected(image, panel, 1))
            return false;
        marker.Paint(canvas, new Rectangle(295, 105, 180, 110));
        if (marker.Locate(image, out bool ambiguous) != null || !ambiguous)
            return false;
        canvas.Clear(Color.Black);
        return marker.Locate(image, out _) == null && !marker.Matches(image, panel);
    }
}
