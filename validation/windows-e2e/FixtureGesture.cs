using Point = E2EWin32.Point;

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
}

internal sealed class FixtureGesture(
    string arguments,
    int[] events,
    Point? start = null,
    bool drag = false
)
{
    internal string Arguments { get; } = arguments;
    internal int[] Events { get; } = events;
    internal Point? Start { get; } = start;
    internal bool Drag { get; } = drag;
    private static readonly Dictionary<FixtureAction, (string Chord, int[] Keys)> shortcuts = new()
    {
        [FixtureAction.Close] = ("alt+f4", [0x12, 0x73]),
        [FixtureAction.Switch] = ("alt+tab", [0x12, 9]),
        [FixtureAction.Restore] = ("win+down", [0x5b, 0x28]),
        [FixtureAction.SnapLeft] = ("win+left", [0x5b, 0x25]),
        [FixtureAction.SnapRight] = ("win+right", [0x5b, 0x27]),
        [FixtureAction.MoveRight] = ("win+shift+right", [0x5b, 0x10, 0x27]),
        [FixtureAction.MoveUnaligned] = ("win+shift+right", [0x5b, 0x10, 0x27]),
    };

    internal static FixtureGesture? Keyboard(FixtureAction action, int slot)
    {
        if (action == FixtureAction.Taskbar)
            return Shortcut($"win+{slot % 10}", [0x5b, 0x30 + slot % 10]);
        return shortcuts.TryGetValue(action, out var keys) ? Shortcut(keys.Chord, keys.Keys) : null;
    }

    private static FixtureGesture Shortcut(string chord, int[] keys) =>
        new(
            $"send-keys {chord} --via send-input --allow-system-keys",
            [.. keys, .. keys.Reverse().Select(key => -key)]
        );

    internal static FixtureGesture Click(FixtureAction action, Point point)
    {
        var (suffix, events) = action switch
        {
            FixtureAction.Right => (" --right", new[] { 0x204, 0x205 }),
            FixtureAction.Double => (" --double", new[] { 0x201, 0x202, 0x201, 0x202 }),
            _ => ("", new[] { 0x201, 0x202 }),
        };
        return new($"click --at {point.X},{point.Y}{suffix}", events, point);
    }

    internal static FixtureGesture DragTo(Point start, Point end) =>
        new(
            $"drag \"{start.X},{start.Y}\" \"{end.X},{end.Y}\" --hold-ms 80 --dwell-ms 450",
            [0x201, 0x202],
            start,
            true
        );
}
