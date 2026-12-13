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
        ShowInTaskbar = action != FixtureAction.Taskbar;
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
            _ => true,
        };

    private bool PositionForMonitorMove(bool aligned)
    {
        var monitors = ReadDisplays();
        if (monitors.Length != 2)
            return false;
        if (HorizontallyAligned(monitors[0], monitors[1]) != aligned)
            return false;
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

    internal string? Plan(int slot, out FixtureGesture? gesture)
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
        return PlanPointer(window, out gesture);
    }

    private string? PlanPointer(nint window, out FixtureGesture? gesture)
    {
        gesture = null;
        if (PointerStart(window) is not { } start)
            return "fixture-pointer-point-unavailable";
        if (GetAncestor(WindowFromPhysicalPoint(start), 2) != window)
            return "target-hit-mismatch";
        gesture =
            action == FixtureAction.QuarterLeft
                ? FixtureGesture.DragTo(start, new(workArea.Left + 1, workArea.Top + 1))
                : FixtureGesture.Click(action, start);
        return null;
    }

    private Point? PointerStart(nint window)
    {
        if (action == FixtureAction.QuarterLeft)
            return CaptionPoint(window);
        if (action == FixtureAction.Maximize)
            return MaximizePoint(window);
        var client = surface.PointToScreen(new System.Drawing.Point(120, 100));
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
        int center = frame.Left + (frame.Right - frame.Left) / 2;
        int scale = (int)GetDpiForWindow(window);
        for (int offset = 12; offset <= 36; offset += 3)
        {
            Point candidate = new(center, frame.Top + offset * scale / 96);
            if (SendMessageW(window, 0x84, 0, (candidate.X & 65535) | (candidate.Y << 16)) == 2)
                return candidate;
        }
        return null;
    }

    private static Point? MaximizePoint(nint window)
    {
        var title = new TitleBarInfo
        {
            Size = (uint)Marshal.SizeOf<TitleBarInfo>(),
            State = new uint[6],
            Bounds = new Rect[6],
        };
        ReadTitleBar(window, 0x33f, 0, ref title);
        Rect button = title.Bounds[3];
        if ((title.State[3] & 0x18001) == 0 && button.HasArea)
            return new(
                button.Left + (button.Right - button.Left) / 2,
                button.Top + (button.Bottom - button.Top) / 2
            );
        if (!GetWindowRect(window, out Rect frame))
            return null;
        int scale = (int)GetDpiForWindow(window);
        for (int dipY = 14; dipY <= 28; dipY += 7)
        for (int dipX = 50; dipX <= 115; dipX += 5)
        {
            Point candidate = new(frame.Right - dipX * scale / 96, frame.Top + dipY * scale / 96);
            if (SendMessageW(window, 0x84, 0, (candidate.X & 65535) | (candidate.Y << 16)) == 9)
                return candidate;
        }
        return null;
    }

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
            FixtureAction.Switch or FixtureAction.Taskbar => GetForegroundWindow() == alternate,
            FixtureAction.MoveRight or FixtureAction.MoveUnaligned => IsWindowVisible(window)
                && MonitorMatches(window, destinationMonitor),
            _ => MatchesLayout(window),
        };

    private bool MonitorMatches(nint window, string? expected) =>
        Screen.FromHandle(window).DeviceName == expected
        && ReadDisplays().SequenceEqual(moveLayout!);

    private bool MatchesLayout(nint window)
    {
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
            Bottom =
                action == FixtureAction.QuarterLeft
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
