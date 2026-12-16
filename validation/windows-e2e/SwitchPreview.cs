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
        return rim.SidesAndBottom(r, 1)
            && rim.SidesAndBottom(r, 2)
            && rim.SidesAndBottom(r, 3)
            && rim.AlignedTop(r);
    }

    private readonly record struct RimColors(Color Min, Color Max)
    {
        internal bool Uniform => Same(Min, Max);

        internal RimColors Including(Color color) =>
            new(
                Color.FromArgb(
                    Math.Min(Min.R, color.R),
                    Math.Min(Min.G, color.G),
                    Math.Min(Min.B, color.B)
                ),
                Color.FromArgb(
                    Math.Max(Max.R, color.R),
                    Math.Max(Max.G, color.G),
                    Math.Max(Max.B, color.B)
                )
            );
    }

    private sealed class SelectionRim(Bitmap image, double scale)
    {
        private RimColors? colors;

        internal bool SidesAndBottom(Rectangle r, int fraction)
        {
            int x = r.Left + r.Width * fraction / 4;
            int y = r.Top + r.Height * fraction / 4;
            return Edge(new(r.Left, y), new(-1, 0))
                && Edge(new(r.Right, y), new(1, 0))
                && Edge(new(x, r.Bottom), new(0, 1));
        }

        private bool Edge(Point start, Point direction)
        {
            for (int i = (int)(7 * scale); i <= 13 * scale; i++)
                if (RimAt(start, direction, i, ref colors))
                    return true;
            return false;
        }

        internal bool AlignedTop(Rectangle r)
        {
            // The header height varies. All three top samples must share a
            // single row and match the rim already found on the other sides.
            for (int i = (int)(63 * scale); i <= 77 * scale; i++)
                if (SameRow(r, i))
                    return true;
            return false;
        }

        private bool SameRow(Rectangle r, int distance)
        {
            var row = colors;
            for (int fraction = 1; fraction <= 3; fraction++)
                if (
                    !RimAt(
                        new(r.Left + r.Width * fraction / 4, r.Top),
                        new(0, -1),
                        distance,
                        ref row
                    )
                )
                    return false;
            return true;
        }

        private bool RimAt(Point start, Point direction, int distance, ref RimColors? sampled)
        {
            Color At(int i) => image.GetPixel(start.X + direction.X * i, start.Y + direction.Y * i);
            var candidate = At(distance);
            int gap = (int)Math.Ceiling(3 * scale);
            if (!Contrast(candidate, At(distance - gap), At(distance + gap)))
                return false;
            var next = sampled?.Including(candidate) ?? new(candidate, candidate);
            if (!next.Uniform)
                return false;
            sampled = next;
            return true;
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
        return TestTopRim(marker, image, canvas, panel)
            && TestMarkerUniqueness(marker, image, canvas, panel)
            && TestRimColorDrift(marker, image, canvas, panel);
    }

    private static bool TestRimColorDrift(
        SwitchPreview marker,
        Bitmap image,
        Graphics canvas,
        Rectangle panel
    )
    {
        marker.Paint(canvas, panel);
        using var white = new Pen(Color.White, 4);
        using var middle = new Pen(Color.FromArgb(243, 243, 243), 4);
        using var darker = new Pen(Color.FromArgb(231, 231, 231), 4);
        canvas.DrawRectangle(white, Rectangle.FromLTRB(60, 36, 260, 225));
        // Successive samples are close, but the far ends of the color
        // range cannot be evidence of a single rim.
        canvas.DrawLine(middle, 198, 225, 212, 225);
        canvas.DrawLine(darker, 60, 36, 260, 36);
        if (Selected(image, panel, 1))
            return false;
        // A middle color at the first sample cannot make both extremes valid.
        canvas.DrawLine(white, 194, 225, 216, 225);
        canvas.DrawLine(middle, 60, 126, 60, 138);
        return !Selected(image, panel, 1);
    }

    private static bool TestMarkerUniqueness(
        SwitchPreview marker,
        Bitmap image,
        Graphics canvas,
        Rectangle panel
    )
    {
        marker.Paint(canvas, new Rectangle(295, 105, 180, 110));
        if (marker.Locate(image, out bool ambiguous) != null || !ambiguous)
            return false;
        canvas.Clear(Color.Black);
        return marker.Locate(image, out _) == null && !marker.Matches(image, panel);
    }

    private static bool TestTopRim(
        SwitchPreview marker,
        Bitmap image,
        Graphics canvas,
        Rectangle panel
    )
    {
        // The measured distance varied with the windows in the switcher.
        // Both shapes must meet the same contrast on all four sides.
        using var pen = new Pen(Color.White, 4);
        foreach (int top in new[] { 40, 36 })
        {
            canvas.Clear(Color.Black);
            marker.Paint(canvas, panel);
            canvas.DrawRectangle(pen, Rectangle.FromLTRB(60, top, 260, 225));
            if (!Selected(image, panel, 1))
                return false;
        }

        canvas.DrawLine(Pens.Black, 60, 36, 260, 36);
        canvas.FillRectangle(Brushes.Black, 62, 32, 196, 8);
        for (int i = 1; i <= 3; i++)
        {
            int x = panel.Left + panel.Width * i / 4;
            int y = panel.Top - (62 + 5 * i);
            canvas.DrawLine(pen, x - 6, y, x + 6, y);
        }
        return !Selected(image, panel, 1);
    }
}
