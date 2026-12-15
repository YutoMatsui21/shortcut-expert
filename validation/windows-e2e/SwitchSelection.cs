using System.Drawing;
using System.Drawing.Imaging;
using static E2EWin32;

internal readonly record struct SwitchSelection(nint Window, nint Target)
{
    private long ReadStarted { get; init; }
    private Rectangle Panel { get; init; }
    internal string? Problem { get; private init; }
    internal bool Highlighted { get; private init; }

    private readonly record struct CaptureArea(Rectangle Bounds, double Scale)
    {
        internal bool Fits(Rectangle surface) =>
            surface.Contains(Bounds) && Bounds.Width * (long)Bounds.Height is > 0 and <= 20000000;
    }

    internal bool SameHost(nint original) => original != 0 && Window == original;

    internal bool FreshOn(nint original, long deadline) =>
        SameHost(original) && IsCurrent(deadline);

    internal static bool NoSwitcher(nint foreground, string? shell) =>
        foreground != 0 && shell == null;

    internal bool IsCurrent(long deadline)
    {
        long now = Environment.TickCount64;
        return Problem is null
            && IsSwitcher(Window)
            && IsWindowVisible(Target)
            && now < deadline
            && now - ReadStarted <= 110;
    }

    internal static Task<SwitchSelection> Read(SwitchPreview preview, SwitchSelection? before)
    {
        nint window = GetForegroundWindow();
        return Task.Run(() =>
        {
            var snapshot = ReadPanel(preview, window, before);
            if (snapshot.Problem != null)
                return snapshot;
            // Every next Tab and every commit requires a fresh cropped
            // observation. A changing rim cannot be used for either.
            var latest = Inspect(preview, window, snapshot);
            if (latest.Problem != null || latest.Highlighted == snapshot.Highlighted)
                return latest;
            return latest with { Problem = "switch-rim-changing" };
        });
    }

    private static SwitchSelection ReadPanel(
        SwitchPreview preview,
        nint window,
        SwitchSelection? before
    )
    {
        var snapshot = Inspect(preview, window, before);
        if (snapshot.Problem == "switch-preview-missing")
        {
            Thread.Sleep(100);
            return Inspect(preview, window, before);
        }
        if (snapshot.Problem == "switch-preview-changed" && before is { } previous)
            return Relocate(preview, previous);
        return snapshot;
    }

    // Further Tab presses can scroll the grid. Search again for the
    // unique marked preview on that same switcher, with the same dimensions.
    private static SwitchSelection Relocate(SwitchPreview preview, SwitchSelection previous)
    {
        var found = Inspect(preview, previous.Window, null);
        if (found.Problem != null)
            return found;
        if (
            Math.Abs(previous.Panel.Width - found.Panel.Width) > 12
            || Math.Abs(previous.Panel.Height - found.Panel.Height) > 12
        )
            return found with { Problem = "switch-preview-size-changed" };
        return found;
    }

    private static SwitchSelection Inspect(
        SwitchPreview preview,
        nint window,
        SwitchSelection? before
    )
    {
        var result = new SwitchSelection(window, preview.Target);
        try
        {
            if (before.HasValue && before.Value.Window != window)
                return result with { Problem = "switch-surface-changed" };
            if (Area(window, before, out var crop) is { } problem)
                return result with { Problem = problem };
            result = result with { ReadStarted = Environment.TickCount64 };
            using var image = Capture(crop.Bounds);
            return before is { } prior
                ? result.Confirm(prior.Panel, preview, image, crop)
                : result.Locate(preview, image, crop);
        }
        catch (Exception)
        {
            return result with { Problem = "switch-preview-read-failed" };
        }
    }

    private static string? Area(nint window, SwitchSelection? before, out CaptureArea crop)
    {
        crop = default;
        if (!IsSwitcher(window))
            return "switch-surface-changed";
        double scale = GetDpiForWindow(window) / 96.0;
        if (!GetWindowRect(window, out var rect) || scale < 1)
            return "switch-bounds-unavailable";
        var surface = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        crop = new(before is { } first ? Around(first.Panel, scale) : surface, scale);
        return crop.Fits(surface) ? null : "switch-clip-unavailable";
    }

    private SwitchSelection Locate(SwitchPreview preview, Bitmap image, CaptureArea crop)
    {
        if (preview.Locate(image, out bool ambiguous) is not { } panel)
            return this with
            {
                Problem = ambiguous ? "switch-preview-not-unique" : "switch-preview-missing",
            };
        var frame = new Rectangle(System.Drawing.Point.Empty, image.Size);
        if (!frame.Contains(Around(panel, crop.Scale)))
            return this with { Problem = "switch-clip-unavailable" };
        bool selected = SwitchPreview.Selected(image, panel, crop.Scale);
        panel.Offset(crop.Bounds.Location);
        return CheckVisibility(panel, selected);
    }

    private SwitchSelection Confirm(
        Rectangle previous,
        SwitchPreview preview,
        Bitmap image,
        CaptureArea crop
    )
    {
        var r = previous;
        r.Offset(-crop.Bounds.X, -crop.Bounds.Y);
        if (!preview.Matches(image, r))
            return this with { Problem = "switch-preview-changed" };
        return CheckVisibility(previous, SwitchPreview.Selected(image, r, crop.Scale));
    }

    private SwitchSelection CheckVisibility(Rectangle panel, bool selected) =>
        Hit(Window, panel)
            ? this with
            {
                Panel = panel,
                Highlighted = selected,
            }
            : this with
            {
                Problem = "switch-preview-occluded",
            };

    private static Rectangle Around(Rectangle r, double scale)
    {
        int margin = (int)Math.Ceiling(18 * scale);
        return Rectangle.FromLTRB(
            r.Left - margin,
            r.Top - (int)Math.Ceiling(84 * scale),
            r.Right + margin,
            r.Bottom + margin
        );
    }

    internal static bool IsSwitcher(nint window) =>
        GetForegroundWindow() == window && InputDesktopName() == "Default" && Visible(window);

    private static bool Visible(nint window) =>
        IsWindowVisible(window)
        && !Cloaked(window)
        && ShellSwitcher(window) is "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame";

    private static bool Hit(nint window, Rectangle r)
    {
        var point = new E2EWin32.Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        return IsSwitcher(window) && GetAncestor(WindowFromPhysicalPoint(point), 2) == window;
    }

    private static Bitmap Capture(Rectangle crop)
    {
        var image = new Bitmap(crop.Width, crop.Height, PixelFormat.Format32bppRgb);
        try
        {
            using var canvas = Graphics.FromImage(image);
            canvas.CopyFromScreen(crop.Location, System.Drawing.Point.Empty, crop.Size);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }
}

// A later hook can swallow Tab. Keep checking for a late switcher before
// releasing just our Alt on the original fixture. Never send Esc here.
internal struct SwitchAbsence
{
    private (uint Input, long Since)? first;

    internal static bool AtSource(nint foreground, nint target) =>
        foreground == target
        && ForegroundSnapshot.Owns(target)
        && IsWindowVisible(target)
        && !Cloaked(target)
        && OnlyLeftAlt();

    internal bool Confirmed(bool onSource, uint input, long now)
    {
        if (!onSource)
        {
            first = null;
            return false;
        }
        if (first is not { } start || start.Input != input)
        {
            first = (input, now);
            return false;
        }
        return now - start.Since >= 800;
    }
}
