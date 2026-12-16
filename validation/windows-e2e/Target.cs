using System.Windows.Forms;
using static CaptionSurface;
using static E2EWin32;
using Point = E2EWin32.Point;

internal sealed partial class Target : Form
{
    private readonly FixtureAction action;
    private readonly Panel surface = new ClickSurface { Dock = DockStyle.Fill };
    internal nint CoverReference;
    internal string? DelayedSurface { get; private set; }
    private Point? preparedPoint;
    private long verifiedSince;

    private int leftClicks,
        rightClicks,
        doubleClicks;
    private System.Drawing.Rectangle workArea;
    private string? destinationMonitor;
    private Display[]? moveLayout;
    private Rect beforeDrag;
    internal SwitchPreview? Preview { get; private set; }

    internal void MarkForSwitcher()
    {
        Preview = new SwitchPreview(Handle);
        surface.Paint += (_, e) => Preview.Paint(e.Graphics, surface.ClientRectangle);
        surface.Refresh();
    }

    private readonly record struct Display(
        string Id,
        System.Drawing.Rectangle Bounds,
        System.Drawing.Rectangle WorkArea
    );

    internal Target(FixtureAction action)
    {
        this.action = action.GestureAction();
        Text = "Shortcut Expert E2E fixture";
        ClientSize = new System.Drawing.Size(520, 320);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = !action.IsTaskbar();
        if (action.InitiallyMaximized())
            WindowState = FormWindowState.Maximized;
        surface.MouseClick += CountClick;
        surface.MouseDoubleClick += CountDoubleClick;
        Controls.Add(surface);
    }

    private void CountClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
            rightClicks++;
        if (e.Button == MouseButtons.Left)
            leftClicks++;
    }

    private void CountDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
            doubleClicks++;
    }

    internal string Prepare(nint peer = 0)
    {
        nint window = Handle;
        Activate(window, peer);
        if (Issue(window) is { } issue)
            return issue;
        if (!action.FromCaption() && action.Caption() == null)
            return "target-ready";
        return PrepareCaption(window);
    }

    private string PrepareCaption(nint window)
    {
        if (PointerStart(window) is not { } point)
        {
            DelayedSurface = SurfaceProblem(window);
            preparedPoint = null;
            return "target-rendering";
        }
        if (preparedPoint != point)
        {
            preparedPoint = point;
            verifiedSince = Environment.TickCount64;
        }
        return Environment.TickCount64 - verifiedSince >= 140 ? "target-ready" : "target-rendering";
    }

    internal static void Activate(nint window, nint peer)
    {
        nint current = GetForegroundWindow();
        if (!CanTransfer(window, current, peer))
            return;
        if (!Neutral() || InputDesktopName() != "Default")
            return;
        SetActiveWindow(window);
        SetForegroundWindow(window);
        if (GetForegroundWindow() == current && Neutral())
            ActivateWithThread(window, current);
    }

    private static bool CanTransfer(nint window, nint current, nint peer)
    {
        if (current == window || current == 0)
            return false;
        return current == peer || ForegroundSnapshot.Owns(current);
    }

    internal static void ActivateWithThread(nint window, nint peer, Func<bool>? verified = null)
    {
        uint calling = GetCurrentThreadId();
        uint foreground = GetWindowThreadProcessId(peer, out _);
        if (foreground == 0)
            return;
        if (foreground == calling)
            return;
        if (!AttachThreadInput(calling, foreground, true))
            return;
        try
        {
            if (verified?.Invoke() == false)
                return;
            if (window == peer)
                SetActiveWindow(window);
            SetForegroundWindow(window);
        }
        finally
        {
            AttachThreadInput(calling, foreground, false);
        }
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
        left.Bounds.Right <= right.Bounds.Left && left.Bounds.Top == right.Bounds.Top;

    internal void PositionForBackgroundClick(Target other)
    {
        StartPosition = FormStartPosition.Manual;
        Location = new(other.Left, other.Top + other.Height / 2);
    }

    internal string? Plan(int slot, Target? alternate, Point? taskbar, out FixtureGesture? gesture)
    {
        nint window = Handle;
        gesture = null;
        if (PrepareFrame(window) is { } issue)
            return issue;
        gesture = FixtureGesture.Keyboard(action, slot);
        if (gesture is not null)
            return null;
        if (action.IsBackground())
            return PlanBackground(alternate!, out gesture);
        if (action == FixtureAction.TaskbarClick)
            return PlanOther(FindWindowW("Shell_TrayWnd", null), taskbar, out gesture);
        return PlanPointer(window, out gesture);
    }

    private string? PrepareFrame(nint window)
    {
        if (Issue(window) is { } issue)
            return issue;
        if (moveLayout is not null && !MonitorMatches(window, moveLayout[0].Id))
            return "monitor-layout-changed";
        workArea = Screen.FromHandle(window).WorkingArea;
        if (action.NeedsInitialFrame() && !GetWindowRect(window, out beforeDrag))
            return "fixture-frame-unavailable";
        return null;
    }

    private string? PlanBackground(Target other, out FixtureGesture? gesture)
    {
        CaptionButton? button = action switch
        {
            FixtureAction.BackgroundMax => CaptionButton.Maximize,
            FixtureAction.BackgroundMin or FixtureAction.BackgroundMinMax => CaptionButton.Minimize,
            _ => null,
        };
        if (
            IsIconic(other.Handle)
            || IsZoomed(other.Handle) != (action == FixtureAction.BackgroundMinMax)
        )
        {
            gesture = null;
            return "background-state-changed";
        }
        var point = button is { } caption
            ? ButtonPoint(other.Handle, caption)
            : other.VisibleClientPoint();
        return PlanOther(other.Handle, point, out gesture, button);
    }

    internal FixtureGesture? FocusClick()
    {
        if (!IsHandleCreated || GetForegroundWindow() != Handle)
            return null;
        if (InputDesktopName() != "Default" || !Neutral())
            return null;
        return VisibleClientPoint() is { } point
            ? FixtureGesture.Click(FixtureAction.SameClick, point)
            : null;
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
            return SurfaceProblem(window);
        if (GetAncestor(WindowFromPhysicalPoint(start), 2) != window)
            return "target-hit-mismatch";
        if (
            action
            is FixtureAction.DragReturn
                or FixtureAction.DragCancel
                or FixtureAction.SnapCancel
        )
        {
            if (!GetWindowRect(window, out beforeDrag))
                return "fixture-frame-unavailable";
            gesture = CancellationDrag(start);
        }
        else if (
            action
            is FixtureAction.MoveDrag
                or FixtureAction.MoveDragLeft
                or FixtureAction.MoveDragRight
        )
        {
            var other = moveLayout![1].WorkArea;
            gesture = FixtureGesture.DragTo(
                start,
                new(other.Left + other.Width / 2, other.Top + other.Height / 3)
            );
        }
        else if (action is FixtureAction.CompoundMax or FixtureAction.CompoundQuarter)
        {
            gesture = CompoundDrag(start);
        }
        else if (DragDestination() is { } end)
            gesture = FixtureGesture.DragTo(start, end);
        else
            gesture = FixtureGesture.Click(action, start);
        return null;
    }

    private FixtureGesture CancellationDrag(Point start)
    {
        bool snap = action == FixtureAction.SnapCancel;
        var other = snap ? workArea : moveLayout![1].WorkArea;
        int x = snap ? other.Left + 1 : other.Left + other.Width / 2;
        return FixtureGesture.DragSequence(action, start, new(x, other.Top + other.Height / 2));
    }

    private FixtureGesture CompoundDrag(Point start)
    {
        workArea = moveLayout![1].WorkArea;
        int x =
            action == FixtureAction.CompoundMax
                ? workArea.Left + workArea.Width / 2
                : workArea.Left + 1;
        return FixtureGesture.DragTo(start, new(x, workArea.Top + 1));
    }

    private Point? DragDestination()
    {
        int x = action.RightSide() ? workArea.Right - 2 : workArea.Left + 1;
        if (action is FixtureAction.SnapDragRight or FixtureAction.SnapDragLeft)
            return new(x, workArea.Top + workArea.Height / 2);
        if (action == FixtureAction.MaximizeDrag)
            return new(workArea.Left + workArea.Width / 2, workArea.Top + 1);
        if (action.TopCorner() || action.BottomCorner())
            return new(x, action.BottomCorner() ? workArea.Bottom - 2 : workArea.Top + 1);
        return null;
    }

    private Point? PointerStart(nint window)
    {
        if (action.FromCaption())
            return CaptionPoint(window);
        if (action.Caption() is { } button)
            return ButtonPoint(window, button);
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
            && (IsZoomed(window) == action.InitiallyMaximized())
            ? null
            : "fixture-in-unexpected-state";
    }

    private string SurfaceProblem(nint window) =>
        action.FromCaption()
            ? CaptionSurface.Problem(window, CoverReference)
            : "caption-button-unavailable";

    internal object Result(nint window, nint alternate) =>
        new
        {
            rightClicks,
            doubleClicks,
            delayedSurface = DelayedSurface,
            matched = Matches(window, alternate),
        };

    private bool Matches(nint window, nint alternate) =>
        action switch
        {
            FixtureAction.Close or FixtureAction.CloseButton => !IsWindowVisible(window),
            FixtureAction.Maximize
            or FixtureAction.MaximizeKey
            or FixtureAction.MaximizeDouble
            or FixtureAction.MaximizeDrag => IsZoomed(window),
            FixtureAction.Minimize or FixtureAction.MinimizeMax or FixtureAction.MinimizeRepeat =>
                IsIconic(window),
            _ => MatchesInteraction(window, alternate),
        };

    private bool MatchesInteraction(nint window, nint alternate) =>
        action switch
        {
            FixtureAction.TaskView or FixtureAction.SnapLayout or FixtureAction.TaskbarEmpty =>
                GetForegroundWindow() == window && UnchangedFrame(window),
            FixtureAction.SameClick => ActiveNormal(window) && leftClicks == 1,
            FixtureAction.SnapCancel => UnchangedFrame(window),
            FixtureAction.CloseDialog => dialogCancelled && ActiveNormal(window),
            FixtureAction.SwitchEscape or FixtureAction.SwitchReturn => ActiveNormal(window),
            _ => MatchesRecipient(window, alternate),
        };

    private bool MatchesRecipient(nint window, nint alternate) =>
        action switch
        {
            FixtureAction.Switch
            or FixtureAction.SwitchTwice
            or FixtureAction.BackgroundClick
            or FixtureAction.Taskbar
            or FixtureAction.TaskbarModifier
            or FixtureAction.TaskbarClick => GetForegroundWindow() == alternate,
            FixtureAction.BackgroundMax => GetForegroundWindow() == alternate
                && IsZoomed(alternate),
            FixtureAction.BackgroundMin or FixtureAction.BackgroundMinMax => IsIconic(alternate)
                && GetForegroundWindow() == window,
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
            FixtureAction.Restore or FixtureAction.RestoreButton or FixtureAction.RestoreDouble =>
                true,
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
            _ => Normal(window) && MonitorMatches(window, destinationMonitor),
        };

    private static bool ActiveNormal(nint window) =>
        GetForegroundWindow() == window && Normal(window);

    private bool UnchangedFrame(nint window) =>
        Normal(window) && GetWindowRect(window, out var frame) && frame.IsNear(beforeDrag, 2);

    private bool RestoredDrag(nint window) =>
        UnchangedFrame(window) && MonitorMatches(window, moveLayout![0].Id);

    private static bool Normal(nint window) =>
        IsWindowVisible(window) && !IsZoomed(window) && !IsIconic(window);

    internal bool AllowsAssist(nint window) =>
        action.CanShowAssist() && Normal(window) && Snapped(window);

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
        bool right = action.RightSide();
        int middle = workArea.Top + workArea.Height / 2;
        return new()
        {
            Left = right ? split : workArea.Left,
            Top = action.BottomCorner() ? middle : workArea.Top,
            Right = right ? workArea.Right : split,
            Bottom = action.TopCorner() ? middle : workArea.Bottom,
        };
    }

    private sealed class ClickSurface : Panel
    {
        internal ClickSurface() =>
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
    }
}
