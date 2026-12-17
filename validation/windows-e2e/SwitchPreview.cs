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

    private const int ColorTolerance = 12;

    private static bool Same(Color a, Color b) => Difference(a, b) <= ColorTolerance;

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
        return new SelectionRim(image, scale).Matches(r);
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
        private readonly int gap = (int)Math.Ceiling(3 * scale);

        internal bool Matches(Rectangle panel)
        {
            var samples = Enumerable.Range(1, 3).SelectMany(i => SideSamples(panel, i)).ToArray();
            if (samples.Any(s => s.Length == 0))
                return false;
            // The header height varies. All three top samples must share a
            // row, and there must be one consistent color range on all sides.
            for (int i = (int)(63 * scale); i <= 77 * scale; i++)
                if (TopColors(panel, i) is { } top && MatchSides(samples, top))
                    return true;
            return false;
        }

        private IEnumerable<Color[]> SideSamples(Rectangle panel, int fraction)
        {
            int x = Along(panel.Left, panel.Width, fraction);
            int y = Along(panel.Top, panel.Height, fraction);
            yield return Band(new(panel.Left, y), new(-1, 0));
            yield return Band(new(panel.Right, y), new(1, 0));
            yield return Band(new(x, panel.Bottom), new(0, 1));
        }

        private Color[] Band(Point start, Point direction)
        {
            var colors = new HashSet<Color>();
            for (int i = (int)(7 * scale); i <= 13 * scale; i++)
            {
                var point = new Point(start.X + direction.X * i, start.Y + direction.Y * i);
                if (Peak(point, direction) is { } color)
                    colors.Add(color);
            }
            return [.. colors];
        }

        private RimColors? TopColors(Rectangle panel, int distance)
        {
            RimColors? top = null;
            for (int fraction = 1; fraction <= 3; fraction++)
            {
                var point = new Point(
                    Along(panel.Left, panel.Width, fraction),
                    panel.Top - distance
                );
                if (Peak(point, new(0, -1)) is not { } color)
                    return null;
                top = top?.Including(color) ?? new(color, color);
            }
            return top is { Uniform: true } ? top : null;
        }

        private static bool MatchSides(Color[][] samples, RimColors top)
        {
            if (samples.Any(s => !s.Any(c => top.Including(c).Uniform)))
                return false;

            // A color interval can begin at any of at most 13 values per
            // channel and still contain the entire top row. Check each such
            // interval once, independent of the order of the side samples.
            for (int r = top.Min.R; r >= StartOfRange(top.Max.R); r--)
            for (int g = top.Min.G; g >= StartOfRange(top.Max.G); g--)
            for (int b = top.Min.B; b >= StartOfRange(top.Max.B); b--)
                if (ContainsAllSamples(samples, Color.FromArgb(r, g, b)))
                    return true;
            return false;
        }

        private static int StartOfRange(int maximum) => Math.Max(0, maximum - ColorTolerance);

        private static bool ContainsAllSamples(Color[][] samples, Color lower)
        {
            foreach (var colors in samples)
                if (!ContainsAnyColor(colors, lower))
                    return false;
            return true;
        }

        private static bool ContainsAnyColor(Color[] colors, Color lower)
        {
            foreach (var color in colors)
                if (FitsColorRange(color, lower))
                    return true;
            return false;
        }

        private static bool FitsColorRange(Color color, Color lower) =>
            InRange(color.R, lower.R) && InRange(color.G, lower.G) && InRange(color.B, lower.B);

        private static bool InRange(int value, int lower) =>
            value >= lower && value <= lower + ColorTolerance;

        private Color? Peak(Point point, Point direction)
        {
            Color At(int i) => image.GetPixel(point.X + direction.X * i, point.Y + direction.Y * i);
            var candidate = At(0);
            return Difference(candidate, At(-gap)) >= 80 && Difference(candidate, At(gap)) >= 80
                ? candidate
                : null;
        }

        private static int Along(int start, int length, int fraction) =>
            start + length * fraction / 4;
    }

    internal static bool TestSelection()
    {
        var marker = new SwitchPreview(0);
        using var image = new Bitmap(500, 320);
        var panel = new Rectangle(70, 105, 180, 110);
        using var canvas = Graphics.FromImage(image);
        return TestSingleEdge(marker, image, canvas, panel)
            && TestTopRim(marker, image, canvas, panel)
            && TestMarkerUniqueness(marker, image, canvas, panel)
            && TestRimColorDrift(marker, image, canvas, panel)
            && TestAlternateEdgeSample(marker, image, canvas, panel)
            && TestAlternateTopRow(marker, image, canvas, panel);
    }

    private static bool TestSingleEdge(
        SwitchPreview marker,
        Bitmap image,
        Graphics canvas,
        Rectangle panel
    )
    {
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
        return Selected(image, panel, 1);
    }

    private static bool TestAlternateTopRow(
        SwitchPreview marker,
        Bitmap image,
        Graphics canvas,
        Rectangle panel
    )
    {
        canvas.Clear(Color.Black);
        marker.Paint(canvas, panel);
        for (int i = 1; i <= 3; i++)
        {
            int x = panel.Left + i * panel.Width / 4;
            int y = panel.Top + i * panel.Height / 4;
            image.SetPixel(x, panel.Top - 67, Gray(242));
            image.SetPixel(x, panel.Top - 74, Gray(243));
            TestBand(image, new(panel.Left, y), new(-1, 0));
            TestBand(image, new(panel.Right, y), new(1, 0));
            if (i == 3)
                image.SetPixel(x, panel.Bottom + 9, Color.White);
            else
                TestBand(image, new(x, panel.Bottom), new(0, 1));
        }
        return Selected(image, panel, 1);
    }

    private static void TestBand(Bitmap image, Point origin, Point direction)
    {
        for (int d = 7; d <= 9; d++)
            image.SetPixel(origin.X + d * direction.X, origin.Y + d * direction.Y, Gray(236 + d));
    }

    private static Color Gray(int value) => Color.FromArgb(value, value, value);

    private static bool TestAlternateEdgeSample(
        SwitchPreview marker,
        Bitmap image,
        Graphics canvas,
        Rectangle panel
    )
    {
        canvas.Clear(Color.Black);
        marker.Paint(canvas, panel);
        var main = Color.FromArgb(243, 243, 243);
        using var sides = new Pen(main, 4);
        using var top = new Pen(Color.FromArgb(231, 231, 231), 4);
        canvas.DrawRectangle(sides, Rectangle.FromLTRB(60, 36, 260, 225));
        canvas.DrawLine(top, 60, 36, 260, 36);
        int y = panel.Top + panel.Height / 4;
        for (int offset = 4; offset <= 16; offset++)
            image.SetPixel(panel.Right + offset, y, Color.Black);
        image.SetPixel(panel.Right + 7, y, Color.White);
        image.SetPixel(panel.Right + 8, y, main);
        return Selected(image, panel, 1);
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
