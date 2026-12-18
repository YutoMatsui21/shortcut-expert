using static NativeMethods;

namespace ShortcutExpert.Detection;

internal sealed partial class Observer
{
    private static readonly (uint Min, uint Max)[] winEventRanges =
    [
        (EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE),
        // One out-of-context subscription preserves the order of equal-tick system events.
        (EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_MINIMIZEEND),
        (EVENT_OBJECT_CREATE, EVENT_OBJECT_REORDER),
        (EVENT_OBJECT_VALUECHANGE, EVENT_OBJECT_VALUECHANGE),
        (EVENT_OBJECT_CONTENTSCROLLED, EVENT_OBJECT_CONTENTSCROLLED),
        (EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED),
    ];

    internal readonly record struct WindowEvent(
        uint Kind,
        nint Window,
        (int Id, int Child) Object,
        (uint Thread, uint Time) Source
    )
    {
        internal bool IsWindow => Object is (OBJID_WINDOW, CHILDID_SELF);
        internal uint Time => Source.Time;
    }

    private void OnEvent(WindowEvent notification)
    {
        if (!CanObserveWindowEvent(notification))
            return;
        try
        {
            shellLaunch.WindowEvent(notification);
            if (!OnlyShellLaunchUses(notification.Kind))
                DispatchWindowEvent(notification);
        }
        catch
        {
            CancelInput(WindowDiagnosticReason.DragCancelledByWindowEventError);
        }
    }

    private bool CanObserveWindowEvent(WindowEvent notification) =>
        ObservingLiveWindows && notification.Window != 0 && !IgnoreSystemEvent(notification.Kind);

    private static bool OnlyShellLaunchUses(uint kind) =>
        kind
            is EVENT_OBJECT_REORDER
                or EVENT_OBJECT_CONTENTSCROLLED
                or EVENT_OBJECT_CLOAKED
                or EVENT_OBJECT_VALUECHANGE;

    private void DispatchWindowEvent(WindowEvent notification)
    {
        if (notification.IsWindow)
            DispatchWindowLifecycle(notification);
        var foreground = ObserveForeground(notification);
        UpdateCaptionFromEvent(notification);
        closing.Event(notification);
        if (foreground is not null)
        {
            router.Dispatch(foreground);
            switching.Foreground(notification.Window, notification.Time);
        }
        ObserveWindowEvent(notification);
    }

    private void DispatchWindowLifecycle(WindowEvent notification)
    {
        var (kind, window, _, _) = notification;
        uint time = notification.Time;
        taskbar.WindowEvent(kind, window, time);
        if (kind == EVENT_SYSTEM_FOREGROUND)
            standardApps.Foreground(epoch, window, time);
        if (kind is EVENT_OBJECT_SHOW or EVENT_OBJECT_UNCLOAKED or EVENT_SYSTEM_MINIMIZEEND)
            standardApps.Shown(epoch, window, time);
    }
}
