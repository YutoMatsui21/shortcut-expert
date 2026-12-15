using System.Drawing;
using System.Drawing.Imaging;
using static E2EWin32;

internal readonly record struct SwitchSelection(
    nint Window,
    nint Target,
    long ReadStarted,
    Rectangle Panel,
    string? Problem
)
{
    internal bool IsCurrent(long deadline)
    {
        long now = Environment.TickCount64;
        return Problem is null
            && GetForegroundWindow() == Window
            && IsWindowVisible(Target)
            && now < deadline
            && now - ReadStarted <= 110;
    }

    internal static Task<SwitchSelection> Read(SwitchPreview preview, SwitchSelection? before)
    {
        nint window = GetForegroundWindow();
        return Task.Run(() =>
        {
            var snapshot = Inspect(preview, window, before);
            if (snapshot.Problem is "switch-preview-missing" or "switch-rim-unconfirmed")
            {
                Thread.Sleep(100);
                if (IsSwitcher(window))
                    return Inspect(preview, window, before);
            }
            if (
                snapshot.Problem == "switch-preview-changed"
                && before is { } previous
                && IsSwitcher(window)
            )
                return Relocate(preview, previous);
            return snapshot;
        });
    }

    // A second Tab can scroll the grid. Require a unique marked preview in
    // the same switcher, then sample its border again just before release.
    private static SwitchSelection Relocate(SwitchPreview preview, SwitchSelection previous)
    {
        var found = Inspect(preview, previous.Window, null, selected: true);
        if (found.Problem != null)
            return found;
        if (
            Math.Abs(previous.Panel.Width - found.Panel.Width) > 12
            || Math.Abs(previous.Panel.Height - found.Panel.Height) > 12
        )
            return found with { Problem = "switch-preview-size-changed" };
        return Inspect(preview, previous.Window, found);
    }

    private static SwitchSelection Inspect(
        SwitchPreview preview,
        nint window,
        SwitchSelection? before,
        bool selected = false
    )
    {
        var result = new SwitchSelection(window, preview.Target, 0, Rectangle.Empty, null);
        try
        {
            if (!IsSwitcher(window) || (before.HasValue && before.Value.Window != window))
                return result with { Problem = "switch-surface-changed" };
            double scale = GetDpiForWindow(window) / 96.0;
            if (!GetWindowRect(window, out var rect) || scale < 1)
                return result with { Problem = "switch-bounds-unavailable" };
            var surface = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            var crop = before is { } first ? Around(first.Panel, scale) : surface;
            if (!surface.Contains(crop) || crop.Width * (long)crop.Height is <= 0 or > 20000000)
                return result with { Problem = "switch-clip-unavailable" };
            result = result with { ReadStarted = Environment.TickCount64 };
            using var image = Capture(crop);
            if (before is { } prior)
                return Confirm(result, prior, preview, image, crop, scale);
            if (preview.Locate(image, out bool ambiguous) is not { } panel)
                return result with
                {
                    Problem = ambiguous ? "switch-preview-not-unique" : "switch-preview-missing",
                };
            if (
                !new Rectangle(System.Drawing.Point.Empty, image.Size).Contains(
                    Around(panel, scale)
                )
                || SwitchPreview.Selected(image, panel, scale) != selected
            )
                return result with
                {
                    Problem = selected
                        ? "switch-rim-unconfirmed"
                        : "switch-preview-baseline-unconfirmed",
                };
            panel.Offset(crop.Location);
            return Hit(window, panel)
                ? result with
                {
                    Panel = panel,
                }
                : result with
                {
                    Problem = "switch-preview-occluded",
                };
        }
        catch (Exception)
        {
            return result with { Problem = "switch-preview-read-failed" };
        }
    }

    private static SwitchSelection Confirm(
        SwitchSelection result,
        SwitchSelection prior,
        SwitchPreview preview,
        Bitmap image,
        Rectangle crop,
        double scale
    )
    {
        var r = prior.Panel;
        r.Offset(-crop.X, -crop.Y);
        if (!preview.Matches(image, r))
            return result with { Problem = "switch-preview-changed" };
        if (!SwitchPreview.Selected(image, r, scale))
            return result with { Problem = "switch-rim-unconfirmed" };
        return Hit(result.Window, prior.Panel)
            ? result with
            {
                Panel = prior.Panel,
            }
            : result with
            {
                Problem = "switch-preview-occluded",
            };
    }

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

    private static bool IsSwitcher(nint window) =>
        GetForegroundWindow() == window
        && InputDesktopName() == "Default"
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
