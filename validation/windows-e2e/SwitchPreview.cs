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
            if (found?.Contains(x, y) == true)
                continue;
            if (Candidate(image, new Point(x, y)) is not { } rect)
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

    private Rectangle? Candidate(Bitmap image, Point point)
    {
        if (!CrossesBoundary(image, point))
            return null;
        var rect = Extent(image, point);
        return rect.Width >= 80 && rect.Height >= 50 && Matches(image, rect) ? rect : null;
    }

    private bool CrossesBoundary(Bitmap image, Point point) =>
        Same(image.GetPixel(point.X, point.Y), left)
        && Same(image.GetPixel(point.X + 24, point.Y), right);

    private Rectangle Extent(Bitmap image, Point point) =>
        Rectangle.FromLTRB(
            Outside(point.X, -1, p => Same(image.GetPixel(p, point.Y), left)) + 1,
            Outside(point.Y, -1, p => Same(image.GetPixel(point.X, p), left)) + 1,
            Outside(point.X + 24, image.Width, p => Same(image.GetPixel(p, point.Y), right)),
            Outside(point.Y, image.Height, p => Same(image.GetPixel(point.X, p), left))
        );

    private static int Outside(int start, int limit, Func<int, bool> inside)
    {
        int step = Math.Sign(limit - start);
        int position = start + step;
        while (position != limit && inside(position))
            position += step;
        return position;
    }

    internal bool Matches(Bitmap image, Rectangle rect)
    {
        for (int row = 1; row <= 3; row++)
            if (!MatchesRow(image, rect, row))
                return false;
        return true;
    }

    private bool MatchesRow(Bitmap image, Rectangle rect, int row)
    {
        foreach (int column in new[] { 1, 2, 3, 5, 6, 7 })
        {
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
        var rim = new SelectionRim(image, scale);
        return rim.Surrounds(r, 1) && rim.Surrounds(r, 2) && rim.Surrounds(r, 3);
    }

    private sealed class SelectionRim(Bitmap image, double scale)
    {
        private Color? rim;

        internal bool Surrounds(Rectangle r, int fraction)
        {
            int x = r.Left + r.Width * fraction / 4;
            int y = r.Top + r.Height * fraction / 4;
            return Edge(new(r.Left, y), new(-1, 0))
                && Edge(new(r.Right, y), new(1, 0))
                && Edge(new(x, r.Bottom), new(0, 1))
                && Edge(new(x, r.Top), new(0, -1));
        }

        private bool Edge(Point start, Point direction)
        {
            Color At(int distance) =>
                image.GetPixel(start.X + direction.X * distance, start.Y + direction.Y * distance);
            int offset = direction.Y < 0 ? 64 : 0;
            int gap = (int)Math.Ceiling(3 * scale);
            for (int i = (int)((offset + 7) * scale); i <= (offset + 13) * scale; i++)
            {
                Color candidate = At(i);
                if (rim is { } known && !Same(known, candidate))
                    continue;
                if (!Contrast(candidate, At(i - gap), At(i + gap)))
                    continue;
                rim = candidate;
                return true;
            }
            return false;
        }

        private static bool Contrast(Color rim, Color inside, Color outside) =>
            Difference(rim, inside) >= 80 && Difference(rim, outside) >= 80;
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
