using static NativeMethods;
using Point = NativeMethods.Point;

internal enum ObservedKind
{
    RawMouse,
    RawKey,
    MouseMessage,
    MouseMove,
    MouseRelease,
    MousePress,
    KeyPress,
    KeyRelease,
    KeyResult,
    Foreground,
    MinimizeStart,
    MoveStart,
    MoveEnd,
    Destroy,
    Tick,
    State,
    CaptionPress,
    CaptionResult,
    SwitchFacts,
    DisplayInvalidated,
}

// Local snapshots at the original observation point; never serialized or retained as history.
internal record ObservedEvent(ObservedKind Kind, int Generation, nint Target, long At);

internal sealed record MousePressEvent(
    int Generation,
    nint Target,
    long At,
    WindowState Before,
    int Hit,
    Point Point,
    uint DoubleClickTime,
    uint Flags,
    bool Modified,
    bool Foreground
) : ObservedEvent(ObservedKind.MousePress, Generation, Target, At);

internal sealed record KeyPressEvent(
    int Generation,
    nint Target,
    long At,
    WindowState? Before,
    uint Key,
    bool Win,
    bool Modified,
    uint Flags,
    bool Shift = false,
    bool Alt = false,
    uint? NativeTick = null
) : ObservedEvent(ObservedKind.KeyPress, Generation, Target, At);

internal sealed record KeyReleaseEvent(int Generation, long At, uint Key)
    : ObservedEvent(ObservedKind.KeyRelease, Generation, 0, At);

internal sealed record StateObservedEvent(
    int Generation,
    nint Target,
    long At,
    WindowState? Before,
    WindowState After,
    nint Foreground,
    string Date,
    MonitorBounds? Monitor
) : ObservedEvent(ObservedKind.State, Generation, Target, At);

internal sealed record MoveEndEvent(
    int Generation,
    nint Target,
    long At,
    WindowState? After,
    nint Foreground,
    string Date
) : ObservedEvent(ObservedKind.MoveEnd, Generation, Target, At);

internal sealed record TickEvent(
    int Generation,
    nint Target,
    long At,
    WindowState? After,
    nint Foreground,
    string Date
) : ObservedEvent(ObservedKind.Tick, Generation, Target, At);

internal sealed record MouseMessageEvent(int Generation, long At, nint Message)
    : ObservedEvent(ObservedKind.MouseMessage, Generation, 0, At);

internal sealed record MouseMoveEvent(int Generation, long At, Point Point, uint Flags)
    : ObservedEvent(ObservedKind.MouseMove, Generation, 0, At);

internal sealed record MouseReleaseEvent(
    int Generation,
    long At,
    Point Point,
    MonitorBounds? Monitor,
    MonitorBounds? Work,
    uint Flags,
    Point? PhysicalBefore,
    Point? PhysicalAfter
) : ObservedEvent(ObservedKind.MouseRelease, Generation, 0, At);

internal sealed record KeyResultEvent(
    int Generation,
    nint Target,
    long At,
    WindowState? After,
    bool Injected,
    string Date
) : ObservedEvent(ObservedKind.KeyResult, Generation, Target, At);

internal sealed record RawMouseEvent(
    int Generation,
    long At,
    nint Message,
    Point Point,
    uint Flags,
    uint InputTime,
    bool ShellLaunch = false
) : ObservedEvent(ObservedKind.RawMouse, Generation, 0, At);

internal sealed record RawKeyEvent(
    int Generation,
    long At,
    uint Key,
    bool Down,
    uint Flags,
    uint InputTime
) : ObservedEvent(ObservedKind.RawKey, Generation, 0, At);

internal sealed record CaptionPressEvent(int Generation, CaptionPressFacts Facts, string Date)
    : ObservedEvent(ObservedKind.CaptionPress, Generation, Facts.Target, Facts.At);

internal sealed record CaptionResultEvent(int Generation, CaptionCompletionFacts Facts)
    : ObservedEvent(ObservedKind.CaptionResult, Generation, Facts.Press.Target, Facts.At);

namespace ShortcutExpert.Detection
{
    internal sealed record ForegroundObservedEvent(
        int Generation,
        nint Target,
        long At,
        uint NativeTick,
        (nint Window, uint Process)? MinimizedWindow = null
    ) : ObservedEvent(ObservedKind.Foreground, Generation, Target, At);

    internal sealed record MinimizeStartedEvent(
        int Generation,
        nint Target,
        long At,
        uint Process,
        uint NativeTick
    ) : ObservedEvent(ObservedKind.MinimizeStart, Generation, Target, At);

    internal readonly record struct KeyChord(
        uint Key,
        (bool Win, bool Shift, bool Alt, bool Other) Modifiers
    )
    {
        internal string? ResolveRoute()
        {
            if (Modifiers.Other)
                return null;
            if (Modifiers.Win && !Modifiers.Alt)
                return Modifiers.Shift ? ShiftedWindowsRoute() : WindowsRoute();
            return (Key, Modifiers) is (VK_F4, (false, false, true, false)) ? "alt-f4" : null;
        }

        private string? ShiftedWindowsRoute() =>
            Key switch
            {
                VK_LEFT => "win-shift-left",
                VK_RIGHT => "win-shift-right",
                _ => null,
            };

        private string? WindowsRoute() =>
            Key switch
            {
                VK_UP => "win-up",
                VK_DOWN => "win-down",
                VK_LEFT => "win-left",
                VK_RIGHT => "win-right",
                _ => null,
            };
    }

    internal readonly record struct PointerRelease(Point Point, uint Flags)
    {
        internal MonitorBounds? Monitor { get; init; }
        internal MonitorBounds? Work { get; init; }
        internal (Point? Before, Point? After) Physical { get; init; }
        internal long? At { get; init; }
    }
}
