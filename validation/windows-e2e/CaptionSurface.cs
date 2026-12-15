using System.Runtime.InteropServices;
using System.Windows.Forms;
using static E2EWin32;
using Point = E2EWin32.Point;

internal static class CaptionSurface
{
    internal static string Problem(nint window, nint anchor)
    {
        if (!GetWindowRect(window, out var frame))
            return "fixture-frame-unavailable";
        Point middle = new(
            (frame.Left + frame.Right) / 2,
            frame.Top + 24 * (int)GetDpiForWindow(window) / 96
        );
        var root = GetAncestor(WindowFromPhysicalPoint(middle), 2);
        if (root == window)
            return "caption-hit-mismatch";
        if (root == 0)
            return "caption-no-surface";
        return CoverProblem(root, anchor) ?? SurfaceVisibility(root, window, middle);
    }

    private static string? CoverProblem(nint root, nint anchor)
    {
        if (ShellSwitcher(root) != null)
            return "caption-covered-switcher";
        if (ShellSurface.Owner(root) != null)
            return "caption-covered-shell";
        if ((GetWindowLongPtrW(root, -20).ToInt64() & 8) != 0)
            return "caption-covered-topmost";
        if (root == anchor)
            return "caption-covered-anchor";
        return null;
    }

    private static string SurfaceVisibility(nint root, nint window, Point middle)
    {
        if (Cloaked(window))
            return "caption-source-cloaked";
        if (Cloaked(root))
            return "caption-covered-cloaked";
        if (!Screen.AllScreens.Any(s => s.Bounds.Contains(middle.X, middle.Y)))
            return "caption-source-offscreen";
        GetWindowThreadProcessId(root, out var pid);
        return pid == Environment.ProcessId ? "caption-covered-fixture" : "caption-covered-other";
    }

    internal static Point? CaptionPoint(nint window)
    {
        if (!GetWindowRect(window, out var frame))
            return null;
        int scale = (int)GetDpiForWindow(window);
        foreach (int percent in new[] { 33, 50, 20, 40, 60 })
            for (int offset = 20; offset <= 36; offset += 3)
            {
                int x = frame.Left + (frame.Right - frame.Left) * percent / 100;
                Point candidate = new(x, frame.Top + offset * scale / 96);
                if (ButtonAt(window, candidate, 2))
                    return candidate;
            }
        return null;
    }

    internal static Point? ButtonPoint(nint window, CaptionButton button) =>
        ReadButtonBounds(window, button) is { } bounds
            ? VisibleButtonPoint(window, bounds)
            : HitTestButton(window, ButtonHit(button));

    internal static bool CaptionButtonMatches(nint window, Point point, CaptionButton button) =>
        ReadButtonBounds(window, button) is { } bounds
            ? bounds.Contains(point)
            : ButtonAt(window, point, ButtonHit(button));

    private static int ButtonHit(CaptionButton button) =>
        button switch
        {
            CaptionButton.Maximize => 9,
            CaptionButton.Close => 20,
            _ => 8,
        };

    private static Rect? ReadButtonBounds(nint window, CaptionButton caption)
    {
        var title = new TitleBarInfo
        {
            Size = (uint)Marshal.SizeOf<TitleBarInfo>(),
            State = new uint[6],
            Bounds = new Rect[6],
        };
        ReadTitleBar(window, 0x33f, 0, ref title);
        int index = (int)caption;
        Rect button = title.Bounds[index];
        return (title.State[index] & 0x18001) == 0 && button.HasArea ? button : null;
    }

    private static Point? VisibleButtonPoint(nint window, Rect bounds)
    {
        int width = bounds.Right - bounds.Left;
        int y = bounds.Top + (bounds.Bottom - bounds.Top) / 2;
        int middle = bounds.Left + width / 2;
        int inset = width / 4;
        foreach (int x in new[] { middle, middle - inset, middle + inset })
        {
            Point point = new(x, y);
            if (GetAncestor(WindowFromPhysicalPoint(point), 2) == window)
                return point;
        }
        return null;
    }

    private static Point? HitTestButton(nint window, int location)
    {
        if (!GetWindowRect(window, out Rect frame))
            return null;
        int scale = (int)GetDpiForWindow(window);
        for (int dipY = 14; dipY <= 28; dipY += 7)
        for (int dipX = 10; dipX <= 180; dipX += 5)
        {
            Point candidate = new(frame.Right - dipX * scale / 96, frame.Top + dipY * scale / 96);
            if (ButtonAt(window, candidate, location))
                return candidate;
        }
        return null;
    }

    private static bool ButtonAt(nint window, Point point, int hit) =>
        GetAncestor(WindowFromPhysicalPoint(point), 2) == window
        && SendMessageW(window, 0x84, 0, (point.X & 65535) | (point.Y << 16)) == hit;
}
