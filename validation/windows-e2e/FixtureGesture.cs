using Point = E2EWin32.Point;

internal enum CaptionButton
{
    Minimize = 2,
    Maximize = 3,
    Close = 5,
}

internal enum FixtureAction
{
    Close,
    Maximize,
    Right,
    Double,
    Switch,
    Restore,
    SnapLeft,
    SnapRight,
    QuarterLeft,
    MoveRight,
    MoveUnaligned,
    Taskbar,
    QuarterKey,
    SwitchTwice,
    SwitchEscape,
    SwitchReturn,
    CloseDialog,
    BackgroundMinMax,
    BackgroundClick,
    BackgroundMax,
    BackgroundMin,
    TaskbarClick,
    MoveDragUnknown,
    CompoundMaxLeft,
    CompoundMaxRight,
    CompoundMaxUnknownLeft,
    CompoundMaxUnknownRight,
    CompoundQuarterLeft,
    CompoundQuarterRight,
    CompoundQuarterUnknown,
    CompoundMax,
    CompoundQuarter,
    DragReturn,
    DragCancel,
    MaximizeKey,
    MaximizeDouble,
    MaximizeDrag,
    RestoreButton,
    RestoreDouble,
    Minimize,
    MinimizeMax,
    MinimizeRepeat,
    CloseButton,
    SnapDragLeft,
    SnapDragRight,
    QuarterLeftBottom,
    QuarterRight,
    QuarterRightBottom,
    QuarterKeyLeftBottom,
    QuarterKeyRight,
    QuarterKeyRightBottom,
    MoveUnalignedLeft,
    MoveDrag,
    MoveLeft,
    MoveDragLeft,
    MoveDragRight,
    SameClick,
    TaskbarModifier,
    TaskbarEmpty,
    SnapCancel,
    TaskView,
    SnapLayout,
    SelectLayout,
}

internal sealed class FixtureGesture(
    string arguments,
    int[] events,
    Point? start = null,
    bool drag = false
)
{
    internal string Arguments { get; } = arguments;
    internal int[] Events { get; private set; } = events;
    internal Point? Start { get; } = start;
    internal bool Drag { get; } = drag;
    internal int[]? KeyBatches { get; init; }
    internal nint PointerWindow { get; init; }
    internal ChromeFixture? Browser { get; init; }
    internal CaptionButton? Button { get; init; }
    internal bool Switcher { get; init; }
    internal bool CycleToSource { get; init; }
    internal bool CancelsSwitch => Switcher && Events.Contains(0x1b);
    internal bool Overlay { get; set; }
    internal TaskbarPointReader? TaskbarPoint { get; set; }
    internal TaskbarPointReader? ShellTaskbarSlot { get; set; }
    internal Func<bool>? SearchPointCurrent { get; init; }
    internal bool ShiftClick { get; init; }
    internal int? WheelDelta { get; init; }
    internal StartRecovery? StartRecovery { get; set; }
    internal SwitchPreview? SwitchSelection { get; set; }
    internal Point? Destination { get; init; }
    internal TimedDrag? MultiStageDrag { get; init; }
    private static readonly Dictionary<FixtureAction, (string Chord, int[] Keys)> shortcuts = new()
    {
        [FixtureAction.TaskView] = ("win+tab", [0x5B, 9]),
        [FixtureAction.SnapLayout] = ("win+z", [0x5B, 0x5A]),
        [FixtureAction.SelectLayout] = ("win+z", [0x5B, 0x5A]),
        [FixtureAction.CloseDialog] = ("alt+f4", [0x12, 0x73]),
        [FixtureAction.Close] = ("alt+f4", [0x12, 0x73]),
        [FixtureAction.MaximizeKey] = ("win+up", [0x5b, 0x26]),
        [FixtureAction.Restore] = ("win+down", [0x5b, 0x28]),
        [FixtureAction.SnapLeft] = ("win+left", [0x5b, 0x25]),
        [FixtureAction.SnapRight] = ("win+right", [0x5b, 0x27]),
        [FixtureAction.MoveRight] = ("win+shift+right", [0x5b, 0x10, 0x27]),
        [FixtureAction.MoveUnaligned] = ("win+shift+right", [0x5b, 0x10, 0x27]),
        [FixtureAction.MoveLeft] = ("win+shift+left", [0x5b, 0x10, 0x25]),
        [FixtureAction.MoveUnalignedLeft] = ("win+shift+left", [0x5b, 0x10, 0x25]),
    };

    internal static FixtureGesture? Keyboard(FixtureAction action, int slot)
    {
        if (HeldKeys(action) is { } held)
            return held;
        if (action is FixtureAction.Taskbar or FixtureAction.TaskbarEmpty)
            return Shortcut($"win+{slot % 10}", [0x5b, 0x30 + slot % 10]);
        if (action == FixtureAction.TaskbarModifier)
            return Shortcut($"ctrl+win+{slot % 10}", [0x11, 0x5b, 0x30 + slot % 10]);
        return shortcuts.TryGetValue(action, out var keys) ? Shortcut(keys.Chord, keys.Keys) : null;
    }

    private static FixtureGesture? HeldKeys(FixtureAction action) =>
        action switch
        {
            FixtureAction.QuarterKey => Quarter(0x25, 0x26),
            FixtureAction.QuarterKeyLeftBottom => Quarter(0x25, 0x28),
            FixtureAction.QuarterKeyRight => Quarter(0x27, 0x26),
            FixtureAction.QuarterKeyRightBottom => Quarter(0x27, 0x28),
            FixtureAction.MinimizeRepeat => new(
                "",
                [0x5B, 0x28, -0x28, -0x5B, 0x5B, 0x28, -0x28, -0x5B]
            )
            {
                KeyBatches = [4, 2, 2],
            },
            _ => SwitchKeys(action),
        };

    private static FixtureGesture? SwitchKeys(FixtureAction action) =>
        action switch
        {
            FixtureAction.Switch => new("", [0x12, 9, -9, -0x12])
            {
                KeyBatches = [3, 1],
                Switcher = true,
            },
            FixtureAction.SwitchTwice or FixtureAction.SwitchReturn => new(
                "",
                [0x12, 9, -9, 9, -9, -0x12]
            )
            {
                KeyBatches = [3, 2, 1],
                Switcher = true,
                CycleToSource = action == FixtureAction.SwitchReturn,
            },
            FixtureAction.SwitchEscape => new("", [0x12, 9, -9, 0x1B, -0x1B, -0x12])
            {
                KeyBatches = [3, 2, 1],
                Switcher = true,
            },
            _ => null,
        };

    internal bool AppendTab()
    {
        const int maxTabs = 16;
        if (!CycleToSource || Events.Length >= 2 + 2 * maxTabs)
            return false;
        Events = [.. Events[..^1], 9, -9, -0x12];
        return true;
    }

    private static FixtureGesture Quarter(int horizontal, int vertical) =>
        new("", [0x5B, horizontal, -horizontal, vertical, -vertical, -0x5B])
        {
            KeyBatches = [3, 2, 1],
        };

    internal static FixtureGesture ClickOther(
        Point point,
        nint recipient,
        CaptionButton? button = null,
        Func<bool>? searchPointCurrent = null
    ) =>
        new($"click --at {point.X},{point.Y}", [0x201, 0x202], point)
        {
            PointerWindow = recipient,
            Button = button,
            SearchPointCurrent = searchPointCurrent,
        };

    internal static FixtureGesture Shortcut(string chord, int[] keys) =>
        new(
            $"send-keys {chord} --via send-input --allow-system-keys",
            [.. keys, .. keys.Reverse().Select(key => -key)]
        );

    internal static FixtureGesture ScrollStart(Point point, nint window, short delta = -480) =>
        new("", [(int)MouseMessage.Wheel], point) { WheelDelta = delta, PointerWindow = window };

    internal static FixtureGesture Click(FixtureAction action, Point point)
    {
        var (suffix, events) = action switch
        {
            FixtureAction.Right => (" --right", new[] { 0x204, 0x205 }),
            FixtureAction.Double or FixtureAction.MaximizeDouble or FixtureAction.RestoreDouble => (
                " --double",
                new[] { 0x201, 0x202, 0x201, 0x202 }
            ),
            _ => ("", new[] { 0x201, 0x202 }),
        };
        return new($"click --at {point.X},{point.Y}{suffix}", events, point)
        {
            Button = action.Caption(),
        };
    }

    internal static FixtureGesture DragTo(Point start, Point end) =>
        new(
            $"drag \"{start.X},{start.Y}\" \"{end.X},{end.Y}\" --hold-ms 80 --dwell-ms 450",
            [0x201, 0x202],
            start,
            true
        )
        {
            Destination = end,
        };

    internal static FixtureGesture DragSequence(FixtureAction action, Point start, Point end) =>
        new(
            "",
            action is FixtureAction.DragCancel or FixtureAction.SnapCancel
                ? [0x201, 0x1b, -0x1b, 0x202]
                : [0x201, 0x202],
            start,
            true
        )
        {
            Destination = end,
            MultiStageDrag = new(start, end, action),
        };
}
