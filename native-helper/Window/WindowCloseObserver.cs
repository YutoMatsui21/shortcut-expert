using System.Runtime.InteropServices;
using System.Text;
using static NativeMethods;
using Point = NativeMethods.Point;

// Reads only the target needed for a bounded close transaction. No app/title/path is emitted.
internal sealed class WindowCloseObserver(
    WindowCloseDetector detector,
    Func<long> now,
    Action<CloseReason>? diagnostic = null,
    Func<long>? displayRevision = null,
    Func<WindowCloseButtonSample, Task<bool>>? inspectCloseButton = null,
    Func<bool>? switchMousePending = null
) : IDisposable
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    private readonly WindowCloseButtonLookup buttons = new(inspectCloseButton);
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
        buttons.Stop();
        policy.Stop();
    }

    internal void Cancel()
    {
        buttons.Invalidate();
        policy.Cancel();
    }

    internal void CancelPress()
    {
        buttons.Invalidate();
        policy.CancelPress();
    }

    private void Neutral() => policy.Neutral(neutralKeys.All(k => GetAsyncKeyState(k) >= 0));

    private CloseWindow? Read(nint window, bool report = true)
    {
        var rejection = TargetRejection(window);
        if (rejection is { } reason)
            return RejectTarget(reason, report);

        uint thread = GetWindowThreadProcessId(window, out uint pid);
        if (thread == 0 || !IsEligibleProcess(pid))
            return RejectTarget(CloseReason.TargetProcess, report);
        if (report)
            diagnostic?.Invoke(CloseReason.TargetEligible);
        return new(window, pid, thread, DisplayContext.Monitor(window));
    }

    private CloseWindow? RejectTarget(CloseReason reason, bool report)
    {
        if (report)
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

    private enum ButtonEvidence
    {
        None,
        Native,
        Accessibility,
    }

    private ButtonEvidence CloseButton(CloseWindow target, Point point, bool released)
    {
        nint window = target.Handle;
        if (!GetWindowRect(window, out Rect rect))
        {
            diagnostic?.Invoke(CloseReason.GeometryReadFailed);
            return ButtonEvidence.None;
        }
        if (!WindowCaption.Read(window, out TitleInfo title))
            return CloseWithoutTitleInfo(target, point, rect, released);
        var geometry = new WindowCaption.WindowCaptionGeometry(title, rect, point);
        if (geometry.Source == "title-rect")
            return WindowCaption.CloseButton(geometry, diagnostic)
                ? ButtonEvidence.Native
                : ButtonEvidence.None;
        int hit = WindowCaption.QueryRootHit(window, point);
        var (root, process, thread) = ReadIdentity(target, point);
        bool native = WindowCaption.VerifiedRootClose(hit, root, process, thread);
        if (WindowCaption.CloseButton(geometry, diagnostic, native))
            return ButtonEvidence.Native;
        return
            root
            && process
            && thread
            && hit == HTCLIENT
            && geometry.Source == "hit-fallback"
            && ConfirmAccessibleClose(
                target,
                point,
                rect,
                requirePress: released && policy.HasAccessiblePress(target)
            )
            ? ButtonEvidence.Accessibility
            : ButtonEvidence.None;
    }

    private ButtonEvidence CloseWithoutTitleInfo(
        CloseWindow target,
        Point point,
        Rect rect,
        bool released
    )
    {
        diagnostic?.Invoke(CloseReason.GeometryReadFailed);
        int? hit = WindowCaption.ReadRootHit(target.Handle, point);
        var (root, process, thread) = ReadIdentity(target, point);
        bool confirmed = WindowCaption.VerifiedRootClose(hit ?? -1, root, process, thread);
        diagnostic?.Invoke(confirmed ? CloseReason.RootHitConfirmed : CloseReason.RootHitRejected);
        if (confirmed)
            return ButtonEvidence.Native;
        if (released && hit is null)
            diagnostic?.Invoke(CloseReason.ReleaseHitUnavailable);
        return
            released
            && (hit is null or HTCLIENT)
            && (root, process, thread) is (true, true, true)
            && policy.HasAccessiblePress(target)
            && ConfirmAccessibleClose(target, point, rect, requirePress: true)
            ? ButtonEvidence.Accessibility
            : ButtonEvidence.None;
    }

    private static (bool Root, bool Process, bool Thread) ReadIdentity(
        CloseWindow target,
        Point point
    )
    {
        bool root =
            GetAncestor(target.Handle, GA_ROOT) == target.Handle
            && GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT) == target.Handle;
        uint thread = GetWindowThreadProcessId(target.Handle, out uint process);
        return (root, process == target.Process, thread == target.Thread);
    }

    private bool ConfirmAccessibleClose(
        CloseWindow target,
        Point point,
        Rect rect,
        bool requirePress
    )
    {
        var sample = new WindowCloseButtonSample(
            target,
            point,
            rect,
            GetDpiForWindow(target.Handle),
            displayRevision?.Invoke() ?? 0
        );
        long at = now();
        bool confirmed = requirePress
            ? buttons.ConfirmedPress(sample, at)
            : buttons.Confirmed(sample, at);
        if (!confirmed)
        {
            if (requirePress)
                diagnostic?.Invoke(CloseReason.ReleasePressEvidenceRejected);
            return false;
        }
        diagnostic?.Invoke(CloseReason.AccessibilityClose);
        return true;
    }

    private void Mouse(RawMouseEvent input)
    {
        if (generation == 0)
            return;
        if (IsUnflaggedMove(input))
        {
            buttons.PointerMoved(input.Point);
            policy.PointerMoved(input.Point);
            return;
        }
        var previous = policy.Target;
        ReportMouseInput(input);
        var (window, hit) = ReadClickTarget(input);
        CompetingMouse(input.Message, input.Point, input.Flags, window, hit);
        var evidence = hit is null
            ? ButtonEvidence.None
            : CloseButton(hit, input.Point, released: input.Message == WM_LBUTTONUP);
        bool button = evidence != ButtonEvidence.None;
        if (button)
            diagnostic?.Invoke(CloseReason.CloseRectangle);
        var target = new WindowClosePolicy.ClickTarget(hit, button, GetForegroundWindow() == window)
        {
            Accessibility = evidence == ButtonEvidence.Accessibility,
        };
        bool injected = MouseInjected(input);
        bool modifiers = ModifiersHeld();
        bool released = policy.Mouse(
            new(input.Message, target, new(input.InputTime, now()))
            {
                Injected = injected,
                Modifiers = modifiers,
                SwitchEligible =
                    input.Message == WM_LBUTTONDOWN && switchMousePending?.Invoke() == true,
                Point = input.Point,
            }
        );
        if (
            input.Message == WM_LBUTTONDOWN
            && hit is not null
            && evidence == ButtonEvidence.Accessibility
            && policy.HasAccessiblePress(hit)
        )
            buttons.RememberPress();
        else if (input.Message != WM_LBUTTONDOWN || policy.Target is null)
            buttons.Invalidate();
        ReportMouseResult(previous, released);
    }

    internal bool IsCloseInput(long at) => policy.IsCloseInput(at);

    internal bool OwnsMousePress(uint tick) => policy.OwnsMousePress(tick);

    internal void CompetingMouse(nint message, Point point, uint flags) =>
        CompetingMouse(message, point, flags, 0, null);

    private void CompetingMouse(nint message, Point point, uint flags, nint hit, CloseWindow? click)
    {
        if (!policy.HasWaiting || (message == 0x200 && flags == 0))
            return;
        if (
            (flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0
            || !ReadInputQueue(out var gui)
        )
        {
            policy.Interrupt(0);
            return;
        }
        nint pointer = hit != 0 ? hit : GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT);
        nint recipient = gui.Capture == 0 ? pointer : GetAncestor(gui.Capture, GA_ROOT);
        // Wheel targeting can follow either focus or the pointer. Treat disagreement as unknown.
        if (message is WM_MOUSEWHEEL or 0x20E && recipient != gui.Active)
            recipient = 0;
        policy.Interrupt(VerifiedInputTarget(recipient, click));
    }

    private nint VerifiedInputTarget(nint recipient, CloseWindow? click = null) =>
        click?.Handle == recipient || Read(recipient, report: false) is not null ? recipient : 0;

    private static bool ReadInputQueue(out GuiThreadInfo gui)
    {
        gui = new() { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(0, ref gui)
            && gui.Active != 0
            && gui.Active == GetForegroundWindow()
            && gui.MenuOwner == 0
            && gui.MoveSize == 0;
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

    private void ReportMouseResult(CloseWindow? previous, bool released)
    {
        if (previous is null && policy.Target is not null)
            diagnostic?.Invoke(CloseReason.PendingMouse);
        if (released)
            diagnostic?.Invoke(CloseReason.ReleasedMouse);
    }

    private void Key(RawKeyEvent input)
    {
        if (generation == 0)
            return;
        buttons.Invalidate();
        if (policy.HasWaiting && input.Down)
            policy.Interrupt(KeyRecipient(input));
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

    private nint KeyRecipient(RawKeyEvent input)
    {
        if (KeyInjected(input) || MayBeGlobalKey(input.Key) || !ReadInputQueue(out var gui))
            return 0;
        return GetAncestor(gui.Focus, GA_ROOT) == gui.Active ? VerifiedInputTarget(gui.Active) : 0;
    }

    private static bool MayBeGlobalKey(uint key) =>
        key is VK_LWIN or VK_RWIN or 0x5D or >= 0xA6 and <= 0xB7
        || GetAsyncKeyState(VK_LWIN) < 0
        || GetAsyncKeyState(VK_RWIN) < 0
        || GetAsyncKeyState(VK_CONTROL) < 0
        || (GetAsyncKeyState(VK_MENU) < 0 && key != VK_F4);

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
        {
            // Activation of the pressed close target can arrive before mouse-up.
            // The physical point, root and geometry are checked again on release.
            if (policy.Target?.Handle != notification.Window)
                buttons.Invalidate();
            if (notification.IsWindow && policy.TracksActivation(notification.Window))
            {
                _ = GetWindowThreadProcessId(notification.Window, out uint process);
                policy.ObserveActivation(
                    notification.Window,
                    notification.Source.Thread,
                    process,
                    new(notification.Time, now())
                );
            }
            ObserveForeground(notification);
        }
        if (!notification.IsWindow)
            return;
        if (
            notification.Kind
            is EVENT_OBJECT_CREATE
                or EVENT_OBJECT_HIDE
                or EVENT_OBJECT_SHOW
                or EVENT_OBJECT_DESTROY
        )
            buttons.InvalidateWindow(notification.Window);
        if (notification.Kind == EVENT_OBJECT_LOCATIONCHANGE)
            WindowLocationChanged(notification.Window);
        switch (notification.Kind)
        {
            case EVENT_OBJECT_CREATE:
            case EVENT_OBJECT_HIDE:
            case EVENT_OBJECT_SHOW:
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

    private void WindowLocationChanged(nint window)
    {
        if (
            buttons.PressedWindow == window
            && GetWindowRect(window, out Rect rect)
            && buttons.PressGeometryMatches(
                rect,
                GetDpiForWindow(window),
                displayRevision?.Invoke() ?? 0
            )
        )
            return;
        buttons.InvalidateWindow(window);
    }

    private void ObserveForeground(Observer.WindowEvent notification)
    {
        nint owner = GetWindow(notification.Window, 4);
        foreach (var target in policy.Targets())
        {
            if (notification.Window == target.Handle)
                continue;
            policy.Foreground(
                target.Handle,
                notification.Window,
                owner == target.Handle,
                !IsWindow(target.Handle) || IsWindowEnabled(target.Handle)
            );
            diagnostic?.Invoke(
                policy.Tracks(target.Handle)
                    ? CloseReason.ForegroundDeparture
                    : CloseReason.ForegroundCancel
            );
        }
    }

    private void ObserveLifecycle(Observer.WindowEvent notification)
    {
        if (!policy.Tracks(notification.Window))
            return;
        if (notification.Kind == EVENT_OBJECT_HIDE)
            diagnostic?.Invoke(CloseReason.HideObserved);
        policy.Lifecycle(
            notification.Kind,
            notification.Window,
            notification.Time,
            notification.Source.Thread
        );
        if (
            notification.Kind == EVENT_OBJECT_HIDE
            && policy.TargetFor(notification.Window) is { } target
        )
            PollTarget(target);
        if (notification.Kind == EVENT_OBJECT_CREATE && !policy.Tracks(notification.Window))
            diagnostic?.Invoke(CloseReason.RecreatedCancel);
    }

    private void Tick(object? sender, EventArgs args)
    {
        try
        {
            foreach (var target in policy.Targets())
                PollTarget(target);
            Neutral();
            if (policy.Ready && policy.Target is null)
                ProbeCloseButton();
        }
        catch
        {
            diagnostic?.Invoke(CloseReason.Exception);
            Cancel();
        }
    }

    private void ProbeCloseButton()
    {
        long at = now();
        if (buttons.IsDue(at))
            buttons.Observe(ReadHover(), at);
    }

    private WindowCloseButtonSample? ReadHover()
    {
        if (!GetPhysicalCursorPos(out Point point))
            return null;
        nint window = GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT);
        if (window == 0 || !GetWindowRect(window, out Rect rect))
            return null;
        uint dpi = GetDpiForWindow(window);
        // Limit background queries to the top of the window. Position is never button evidence.
        if (!SnapGeometry.Contains(rect, point) || dpi == 0 || point.Y - rect.Top >= dpi)
            return null;
        var target = Read(window, report: false);
        return target is not null && ReadIdentity(target, point) is (true, true, true)
            ? new(target, point, rect, dpi, displayRevision?.Invoke() ?? 0)
            : null;
    }

    private void PollTarget(CloseWindow target)
    {
        bool exists = IsWindow(target.Handle);
        uint pid = 0;
        uint thread = exists ? GetWindowThreadProcessId(target.Handle, out pid) : 0;
        bool? visible = exists ? IsWindowVisible(target.Handle) : null;
        nint foreground = visible == false ? GetForegroundWindow() : 0;
        if (foreground != 0 && GetWindow(foreground, 4) == target.Handle)
        {
            policy.Foreground(target.Handle, foreground, ownedDialog: true, enabled: false);
            return;
        }
        policy.Poll(
            target.Handle,
            new(exists, pid == target.Process && thread == target.Thread, now())
            {
                Visible = visible,
            }
        );
    }

    public void Dispose()
    {
        Stop();
        buttons.Dispose();
        timer.Dispose();
    }
}
