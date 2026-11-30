using System.Text;
using static NativeMethods;
using Point = NativeMethods.Point;

// Reads only the target needed for a bounded close transaction. No app/title/path is emitted.
internal sealed class WindowCloseObserver(
    WindowCloseDetector detector,
    Func<long> now,
    Action<CloseReason>? diagnostic = null
) : IDisposable
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    private WindowCloseDetector policy => detector;
    private int generation;
    private static readonly int[] neutralKeys = Enum.GetValues<System.Windows.Forms.Keys>()
        .Select(k => (int)k)
        .Where(k => k is >= 1 and <= 254)
        .Distinct()
        .ToArray();

    internal void Register(DetectionRouter router) =>
        router.Subscribe(
            new[] { ObservedKind.RawMouse, ObservedKind.RawKey },
            (observed, _) =>
            {
                if (observed is RawMouseEvent mouse)
                    Mouse(mouse);
                if (observed is RawKeyEvent key)
                    Key(key);
            }
        );

    internal void Start(int epoch)
    {
        Stop();
        generation = epoch;
        policy.Start(epoch);
        Neutral();
        timer.Tick += Tick;
        timer.Start();
    }

    internal void Stop()
    {
        timer.Stop();
        timer.Tick -= Tick;
        generation = 0;
        policy.Stop();
    }

    internal void Cancel() => policy.Cancel();

    private void Neutral() => policy.Neutral(neutralKeys.All(k => GetAsyncKeyState(k) >= 0));

    private CloseWindow? Read(nint window)
    {
        var rejection = TargetRejection(window);
        if (rejection is { } reason)
            return RejectTarget(reason);

        uint thread = GetWindowThreadProcessId(window, out uint pid);
        if (thread == 0 || !IsEligibleProcess(pid))
            return RejectTarget(CloseReason.TargetProcess);
        diagnostic?.Invoke(CloseReason.TargetEligible);
        return new(window, pid, thread, DisplayContext.Monitor(window));
    }

    private CloseWindow? RejectTarget(CloseReason reason)
    {
        diagnostic?.Invoke(reason);
        return null;
    }

    private static CloseReason? TargetRejection(nint window)
    {
        if (!IsOrdinaryRoot(window) || !IsVisibleUnownedWindow(window))
            return CloseReason.TargetAbsent;
        if (!HasEligibleStyle(window))
            return CloseReason.TargetStyle;
        if (IsCloakedOrUnknown(window))
            return CloseReason.TargetCloaked;
        return IsEligibleClass(window) ? null : CloseReason.TargetClass;
    }

    private static bool IsOrdinaryRoot(nint window) =>
        window != 0
        && window != GetDesktopWindow()
        && window != GetShellWindow()
        && GetAncestor(window, GA_ROOT) == window;

    private static bool IsVisibleUnownedWindow(nint window) =>
        GetWindow(window, 4) == 0 && IsWindowVisible(window) && !IsIconic(window);

    private static bool HasEligibleStyle(nint window)
    {
        long style = GetWindowStyle(window, GWL_STYLE).ToInt64(),
            extended = GetWindowStyle(window, -20).ToInt64();
        return (style & 0x40000000) == 0
            && (style & WS_CAPTION) == WS_CAPTION
            && (extended & (0x80 | 0x08000000)) == 0;
    }

    private static bool IsCloakedOrUnknown(nint window) =>
        DwmGetWindowAttribute(window, DWMWA_CLOAKED, out int cloaked, sizeof(int)) != 0
        || cloaked != 0;

    private static bool IsEligibleClass(nint window)
    {
        var cls = new StringBuilder(256);
        return GetClassNameW(window, cls, cls.Capacity) != 0
            && cls.ToString()
                is not (
                    "Shell_TrayWnd"
                    or "Shell_SecondaryTrayWnd"
                    or "Progman"
                    or "WorkerW"
                    or "XamlExplorerHostIslandWindow"
                    or "MultitaskingViewFrame"
                );
    }

    private static bool IsEligibleProcess(uint pid) =>
        pid != 0 && pid != Environment.ProcessId && Observer.OrdinaryProcess(pid);

    private static bool CloseButton(
        CloseWindow target,
        Point point,
        Action<CloseReason>? diagnostic
    )
    {
        nint window = target.Handle;
        if (
            !GetWindowRect(window, out Rect rect)
            || !WindowCaption.Read(window, out TitleInfo title)
        )
        {
            diagnostic?.Invoke(CloseReason.GeometryReadFailed);
            return false;
        }
        bool rootCloseConfirmed = false;
        if (
            SnapGeometry.Source(title.Bounds[2], title.Bounds[3], title.Bounds[5], rect)
            != "title-rect"
        )
        {
            int hit = WindowCaption.QueryRootHit(window, point);
            uint thread = GetWindowThreadProcessId(window, out uint process);
            rootCloseConfirmed = WindowCaption.VerifiedRootClose(
                hit,
                GetAncestor(window, GA_ROOT) == window
                    && GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT) == window,
                process == target.Process,
                thread == target.Thread
            );
        }
        return WindowCaption.CloseButton(new(title, rect, point), diagnostic, rootCloseConfirmed);
    }

    private void Mouse(RawMouseEvent input)
    {
        if (generation == 0 || IsUnflaggedMove(input))
            return;
        var previous = policy.Target;
        ReportMouseInput(input);
        var (window, hit) = ReadClickTarget(input);
        bool button = hit is not null && CloseButton(hit, input.Point, diagnostic);
        if (button)
            diagnostic?.Invoke(CloseReason.CloseRectangle);
        var target = new WindowClosePolicy.ClickTarget(
            hit,
            button,
            GetForegroundWindow() == window
        );
        bool injected = MouseInjected(input);
        bool modifiers = ModifiersHeld();
        policy.Mouse(
            new(input.Message, target, new(input.InputTime, now()))
            {
                Injected = injected,
                Modifiers = modifiers,
            }
        );
        ReportMouseResult(input, previous);
    }

    private static bool IsUnflaggedMove(RawMouseEvent input) =>
        input is { Message: 0x200, Flags: 0 };

    private static bool MouseInjected(RawMouseEvent input) =>
        (input.Flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0;

    private static bool ModifiersHeld() =>
        new[] { VK_SHIFT, VK_CONTROL, VK_MENU, VK_LWIN, VK_RWIN }.Any(k => GetAsyncKeyState(k) < 0);

    private void ReportMouseInput(RawMouseEvent input)
    {
        if (input.Message == WM_LBUTTONDOWN)
            diagnostic?.Invoke(CloseReason.MouseDown);
        if (input.Message == WM_LBUTTONUP)
            diagnostic?.Invoke(CloseReason.MouseUp);
        if (!policy.Ready)
            diagnostic?.Invoke(CloseReason.NotReady);
    }

    private (nint Window, CloseWindow? Hit) ReadClickTarget(RawMouseEvent input)
    {
        if (input.Message is not (WM_LBUTTONDOWN or WM_LBUTTONUP))
            return (0, null);
        nint window = GetAncestor(WindowFromPhysicalPoint(input.Point), GA_ROOT);
        return (window, Read(window));
    }

    private void ReportMouseResult(RawMouseEvent input, CloseWindow? previous)
    {
        if (policy.Target is null)
            return;
        if (previous is null)
            diagnostic?.Invoke(CloseReason.PendingMouse);
        if (input.Message == WM_LBUTTONUP && policy.Target is not null)
            diagnostic?.Invoke(CloseReason.ReleasedMouse);
    }

    private void Key(RawKeyEvent input)
    {
        if (generation == 0)
            return;
        var previous = policy.Target;
        bool f4Pressed = input is { Key: VK_F4, Down: true };
        if (f4Pressed)
            ReportF4();
        policy.Key(
            new(
                input.Key,
                f4Pressed ? Read(GetForegroundWindow()) : null,
                new(input.InputTime, now())
            )
            {
                Down = input.Down,
                Injected = KeyInjected(input),
            }
        );
        if (previous is null && policy.Target is not null)
            diagnostic?.Invoke(CloseReason.PendingKey);
    }

    private static bool KeyInjected(RawKeyEvent input) =>
        (input.Flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;

    private void ReportF4()
    {
        diagnostic?.Invoke(CloseReason.KeyF4);
        if (!policy.Ready)
            diagnostic?.Invoke(CloseReason.NotReady);
    }

    internal void Event(Observer.WindowEvent notification)
    {
        if (generation == 0)
            return;
        if (notification.Kind == EVENT_SYSTEM_FOREGROUND)
            ObserveForeground(notification);
        if (!notification.IsWindow)
            return;
        switch (notification.Kind)
        {
            case EVENT_OBJECT_CREATE:
            case EVENT_OBJECT_HIDE:
                ObserveLifecycle(notification);
                break;
            case EVENT_OBJECT_DESTROY:
                policy.Destroy(
                    new(
                        notification.Window,
                        notification.Source.Thread,
                        IsWindow(notification.Window),
                        new(notification.Time, now())
                    ),
                    diagnostic
                );
                break;
        }
    }

    private void ObserveForeground(Observer.WindowEvent notification)
    {
        if (policy.Target is not { } target || notification.Window == target.Handle)
            return;
        bool exists = IsWindow(target.Handle);
        policy.Foreground(
            notification.Window,
            GetWindow(notification.Window, 4) == target.Handle,
            !exists || IsWindowEnabled(target.Handle)
        );
        diagnostic?.Invoke(
            policy.Target is null ? CloseReason.ForegroundCancel : CloseReason.ForegroundDeparture
        );
    }

    private void ObserveLifecycle(Observer.WindowEvent notification)
    {
        if (policy.Target?.Handle != notification.Window)
            return;
        if (notification.Kind == EVENT_OBJECT_HIDE)
            diagnostic?.Invoke(CloseReason.HideObserved);
        policy.Lifecycle(notification.Kind, notification.Window, notification.Time);
        if (policy.Target is null)
            diagnostic?.Invoke(CloseReason.RecreatedCancel);
    }

    private void Tick(object? sender, EventArgs args)
    {
        try
        {
            if (policy.Target is { } target)
                PollTarget(target);
            Neutral();
        }
        catch
        {
            diagnostic?.Invoke(CloseReason.Exception);
            Cancel();
        }
    }

    private void PollTarget(CloseWindow target)
    {
        bool exists = IsWindow(target.Handle);
        uint pid = 0;
        uint thread = exists ? GetWindowThreadProcessId(target.Handle, out pid) : 0;
        policy.Poll(new(exists, pid == target.Process && thread == target.Thread, now()));
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }
}
