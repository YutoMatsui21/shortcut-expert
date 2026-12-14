using System.Runtime.InteropServices;
using System.Windows.Forms;
using static E2EWin32;
using Point = E2EWin32.Point;

internal sealed class Target : Form
{
    private readonly FixtureAction action;
    private readonly Panel surface = new ClickSurface { Dock = DockStyle.Fill };
    private int rightClicks,
        doubleClicks;
    private System.Drawing.Rectangle workArea;
    private string? destinationMonitor;
    private Display[]? moveLayout;
    private Rect beforeDrag;

    private readonly record struct Display(
        string Id,
        System.Drawing.Rectangle Bounds,
        System.Drawing.Rectangle WorkArea
    );

    internal Target(FixtureAction action)
    {
        this.action = action;
        Text = "Shortcut Expert E2E fixture";
        ClientSize = new System.Drawing.Size(520, 320);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = action is not (FixtureAction.Taskbar or FixtureAction.TaskbarClick);
        if (action == FixtureAction.Restore)
            WindowState = FormWindowState.Maximized;
        surface.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
                rightClicks++;
        };
        surface.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                doubleClicks++;
        };
        Controls.Add(surface);
    }

    internal string Prepare()
    {
        nint window = Handle;
        Activate(window);
        return Issue(window) ?? "target-ready";
    }

    internal static void Activate(nint window)
    {
        if (GetForegroundWindow() != window)
        {
            SetActiveWindow(window);
            SetForegroundWindow(window);
            if (GetForegroundWindow() != window && Neutral())
                ActivateFromForeground(window);
        }
    }

    private static void ActivateFromForeground(nint window)
    {
        uint calling = GetCurrentThreadId();
        uint foreground = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        if (foreground == 0)
            return;
        if (foreground == calling)
            return;
        if (!AttachThreadInput(calling, foreground, true))
            return;
        try
        {
            SetForegroundWindow(window);
        }
        finally
        {
            AttachThreadInput(calling, foreground, false);
        }
    }

    internal bool SetupMonitor() =>
        action switch
        {
            FixtureAction.MoveRight => PositionForMonitorMove(aligned: true),
            FixtureAction.MoveUnaligned => PositionForMonitorMove(aligned: false),
            FixtureAction.CompoundMax or FixtureAction.CompoundQuarter => PositionForMonitorMove(
                aligned: false,
                reverse: true
            ),
            FixtureAction.DragReturn or FixtureAction.DragCancel => PositionForMonitorMove(
                aligned: false,
                reverse: true
            ),
            _ => true,
        };

    private bool PositionForMonitorMove(bool aligned, bool reverse = false)
    {
        var monitors = ReadDisplays();
        if (monitors.Length != 2)
            return false;
        if (HorizontallyAligned(monitors[0], monitors[1]) != aligned)
            return false;
        if (monitors[0].Bounds.IntersectsWith(monitors[1].Bounds))
            return false;
        if (reverse)
            Array.Reverse(monitors);
        var left = monitors[0].WorkArea;
        if (left.Width < Width || left.Height < Height)
            return false;
        StartPosition = FormStartPosition.Manual;
        Location = new(left.Left + (left.Width - Width) / 2, left.Top + (left.Height - Height) / 2);
        destinationMonitor = monitors[1].Id;
        moveLayout = monitors;
        return true;
    }

    private static Display[] ReadDisplays() =>
        Screen
            .AllScreens.Select(screen => new Display(
                screen.DeviceName,
                screen.Bounds,
                screen.WorkingArea
            ))
            .OrderBy(display => display.Bounds.Left)
            .ThenBy(display => display.Bounds.Top)
            .ToArray();

    private static bool HorizontallyAligned(Display left, Display right) =>
        left.Bounds.Right == right.Bounds.Left && left.Bounds.Top == right.Bounds.Top;

    internal void PositionForBackgroundClick(Target other)
    {
        StartPosition = FormStartPosition.Manual;
        Location = new(other.Left, other.Top + other.Height / 2);
    }

    internal string? Plan(int slot, Target? alternate, Point? taskbar, out FixtureGesture? gesture)
    {
        nint window = Handle;
        gesture = null;
        if (Issue(window) is { } issue)
            return issue;
        if (moveLayout is not null && !MonitorMatches(window, moveLayout[0].Id))
            return "monitor-layout-changed";
        workArea = Screen.FromHandle(window).WorkingArea;
        gesture = FixtureGesture.Keyboard(action, slot);
        if (gesture is not null)
            return null;
        if (
            action
            is FixtureAction.BackgroundClick
                or FixtureAction.BackgroundMax
                or FixtureAction.BackgroundMin
        )
            return PlanBackground(alternate!, out gesture);
        if (action == FixtureAction.TaskbarClick)
            return PlanOther(FindWindowW("Shell_TrayWnd", null), taskbar, out gesture);
        return PlanPointer(window, out gesture);
    }

    private string? PlanBackground(Target other, out FixtureGesture? gesture)
    {
        CaptionButton? button = action switch
        {
            FixtureAction.BackgroundMax => CaptionButton.Maximize,
            FixtureAction.BackgroundMin => CaptionButton.Minimize,
            _ => null,
        };
        var point = button is { } caption
            ? ButtonPoint(other.Handle, caption)
            : other.VisibleClientPoint();
        return PlanOther(other.Handle, point, out gesture, button);
    }

    private Point? VisibleClientPoint()
    {
        var area = surface.ClientSize;
        foreach (int y in new[] { area.Height / 4, area.Height / 2, 3 * area.Height / 4 })
        foreach (int x in new[] { area.Width / 2, area.Width / 4, 3 * area.Width / 4 })
        {
            if (VisibleClientPointAt(x, y) is { } point)
                return point;
        }
        return area.Width > 65 && area.Height > 100
            ? VisibleClientPointAt(area.Width - 65, 100)
            : null;
    }

    private Point? VisibleClientPointAt(int x, int y)
    {
        Point point = ClientPoint(x, y);
        return GetAncestor(WindowFromPhysicalPoint(point), 2) == Handle ? point : null;
    }

    private static string? PlanOther(
        nint recipient,
        Point? point,
        out FixtureGesture? gesture,
        CaptionButton? button = null
    )
    {
        gesture = null;
        if (recipient == 0 || point is not { } position)
            return "fixture-recipient-point-unavailable";
        if (GetAncestor(WindowFromPhysicalPoint(position), 2) != recipient)
            return "fixture-recipient-point-unavailable";
        gesture = FixtureGesture.ClickOther(position, recipient, button);
        return null;
    }

    private string? PlanPointer(nint window, out FixtureGesture? gesture)
    {
        gesture = null;
        if (PointerStart(window) is not { } start)
            return "fixture-pointer-point-unavailable";
        if (GetAncestor(WindowFromPhysicalPoint(start), 2) != window)
            return "target-hit-mismatch";
        if (action is FixtureAction.DragReturn or FixtureAction.DragCancel)
        {
            if (!GetWindowRect(window, out beforeDrag))
                return "fixture-frame-unavailable";
            var other = moveLayout![1].WorkArea;
            gesture = FixtureGesture.DragSequence(
                action,
                start,
                new(other.Left + other.Width / 2, other.Top + other.Height / 2)
            );
        }
        else if (action is FixtureAction.CompoundMax or FixtureAction.CompoundQuarter)
        {
            workArea = moveLayout![1].WorkArea;
            int x =
                action == FixtureAction.CompoundMax
                    ? workArea.Left + workArea.Width / 2
                    : workArea.Left + 1;
            gesture = FixtureGesture.DragTo(start, new(x, workArea.Top + 1));
        }
        else
            gesture =
                action == FixtureAction.QuarterLeft
                    ? FixtureGesture.DragTo(start, new(workArea.Left + 1, workArea.Top + 1))
                    : FixtureGesture.Click(action, start);
        return null;
    }

    private Point? PointerStart(nint window)
    {
        if (
            action
            is FixtureAction.QuarterLeft
                or FixtureAction.CompoundMax
                or FixtureAction.CompoundQuarter
                or FixtureAction.DragReturn
                or FixtureAction.DragCancel
        )
            return CaptionPoint(window);
        if (action == FixtureAction.Maximize)
            return ButtonPoint(window, CaptionButton.Maximize);
        return ClientPoint(120, 100);
    }

    private Point ClientPoint(int x, int y)
    {
        var client = surface.PointToScreen(new System.Drawing.Point(x, y));
        return new(client.X, client.Y);
    }

    private string? Issue(nint window)
    {
        if (InputDesktopName() != "Default")
            return "desktop-changed";
        if (GetForegroundWindow() != window)
            return "target-not-foreground";
        if (!Neutral())
            return "input-not-neutral";
        return
            IsWindowVisible(window)
            && !IsIconic(window)
            && (IsZoomed(window) == (action == FixtureAction.Restore))
            ? null
            : "fixture-in-unexpected-state";
    }

    private static Point? CaptionPoint(nint window)
    {
        if (!GetWindowRect(window, out var frame))
            return null;
        int center = frame.Left + (frame.Right - frame.Left) / 3;
        int scale = (int)GetDpiForWindow(window);
        for (int offset = 20; offset <= 36; offset += 3)
        {
            Point candidate = new(center, frame.Top + offset * scale / 96);
            if (SendMessageW(window, 0x84, 0, (candidate.X & 65535) | (candidate.Y << 16)) == 2)
                return candidate;
        }
        return null;
    }

    private static Point? ButtonPoint(nint window, CaptionButton button) =>
        ReadButtonBounds(window, button) is { } bounds
            ? VisibleButtonPoint(window, bounds)
            : HitTestButton(window, ButtonHit(button));

    internal static bool CaptionButtonMatches(nint window, Point point, CaptionButton button) =>
        ReadButtonBounds(window, button) is { } bounds
            ? point.X >= bounds.Left
                && point.X < bounds.Right
                && point.Y >= bounds.Top
                && point.Y < bounds.Bottom
            : ButtonAt(window, point, ButtonHit(button));

    private static int ButtonHit(CaptionButton button) => button == CaptionButton.Maximize ? 9 : 8;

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
        for (int dipX = 50; dipX <= 180; dipX += 5)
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

    internal object Result(nint window, nint alternate) =>
        new
        {
            rightClicks,
            doubleClicks,
            matched = Matches(window, alternate),
        };

    private bool Matches(nint window, nint alternate) =>
        action switch
        {
            FixtureAction.Close => !IsWindowVisible(window),
            FixtureAction.Maximize => IsZoomed(window),
            FixtureAction.Switch
            or FixtureAction.SwitchTwice
            or FixtureAction.BackgroundClick
            or FixtureAction.Taskbar
            or FixtureAction.TaskbarClick => GetForegroundWindow() == alternate,
            FixtureAction.SwitchEscape => GetForegroundWindow() == window && Normal(window),
            FixtureAction.BackgroundMax => GetForegroundWindow() == alternate
                && IsZoomed(alternate),
            FixtureAction.BackgroundMin => IsIconic(alternate) && GetForegroundWindow() == window,
            _ => MatchesLayout(window),
        };

    private bool MonitorMatches(nint window, string? expected) =>
        Screen.FromHandle(window).DeviceName == expected
        && ReadDisplays()
            .OrderBy(display => display.Id)
            .SequenceEqual(moveLayout!.OrderBy(display => display.Id));

    private bool MatchesLayout(nint window)
    {
        if (moveLayout is not null)
            return MatchesMonitorAction(window);
        if (!Normal(window))
            return false;
        return action switch
        {
            FixtureAction.Restore => true,
            FixtureAction.Right => rightClicks == 1,
            FixtureAction.Double => doubleClicks == 1,
            _ => Snapped(window),
        };
    }

    private bool MatchesMonitorAction(nint window) =>
        action switch
        {
            FixtureAction.CompoundMax => IsZoomed(window)
                && MonitorMatches(window, destinationMonitor),
            FixtureAction.CompoundQuarter => Normal(window)
                && Snapped(window)
                && MonitorMatches(window, destinationMonitor),
            FixtureAction.DragReturn or FixtureAction.DragCancel => RestoredDrag(window),
            _ => IsWindowVisible(window) && MonitorMatches(window, destinationMonitor),
        };

    private bool RestoredDrag(nint window)
    {
        if (!Normal(window) || !MonitorMatches(window, moveLayout![0].Id))
            return false;
        return GetWindowRect(window, out var frame) && frame.IsNear(beforeDrag, 2);
    }

    private static bool Normal(nint window) =>
        IsWindowVisible(window) && !IsZoomed(window) && !IsIconic(window);

    private bool Snapped(nint window)
    {
        if (!GetWindowRect(window, out var actual))
            return false;
        var expected = Arrangement();
        int tolerance = 16 * (int)GetDpiForWindow(window) / 96;
        return actual.IsNear(expected, tolerance);
    }

    private Rect Arrangement()
    {
        int split = workArea.Left + workArea.Width / 2;
        bool right = action == FixtureAction.SnapRight;
        return new()
        {
            Left = right ? split : workArea.Left,
            Top = workArea.Top,
            Right = right ? workArea.Right : split,
            Bottom = action
                is FixtureAction.QuarterLeft
                    or FixtureAction.QuarterKey
                    or FixtureAction.CompoundQuarter
                ? workArea.Top + workArea.Height / 2
                : workArea.Bottom,
        };
    }

    private sealed class ClickSurface : Panel
    {
        internal ClickSurface() =>
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
    }
}
