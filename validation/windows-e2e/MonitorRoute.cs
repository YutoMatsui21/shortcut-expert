using static FixtureAction;

internal sealed partial class Target
{
    // Order the chosen pair first to plan the gesture, but retain all displays
    // to reject a topology change while a trial is armed.
    internal bool SetupMonitor(FixtureAction route)
    {
        if (!route.MovesMonitor())
            return true;
        var monitors = SelectPair(ReadDisplays(), route);
        if (monitors is null)
            return false;
        var area = monitors[0].WorkArea;
        if (area.Width < Width || area.Height < Height)
            return false;
        StartPosition = FormStartPosition.Manual;
        Location = new(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        destinationMonitor = monitors[1].Id;
        moveLayout = monitors;
        return true;
    }

    private static Display[]? SelectPair(Display[] screens, FixtureAction route)
    {
        if (
            route
            is MoveDragUnknown
                or CompoundMaxUnknownRight
                or CompoundMaxUnknownLeft
                or CompoundQuarterUnknown
        )
            return UnknownPair(screens, route);
        if (screens is not [var first, var second] || first.Bounds.IntersectsWith(second.Bounds))
            return null;
        bool aligned = HorizontallyAligned(first, second);
        return route switch
        {
            DragReturn or DragCancel => [second, first],
            MoveRight or MoveDragRight or CompoundMaxRight or CompoundQuarterRight => aligned
                ? screens
                : null,
            MoveLeft or MoveDragLeft or CompoundMaxLeft or CompoundQuarterLeft => aligned
                ? [second, first]
                : null,
            MoveUnaligned => aligned ? null : screens,
            _ => aligned ? null : [second, first],
        };
    }

    private static Display[]? UnknownPair(Display[] screens, FixtureAction route)
    {
        // With two non-overlapping screens W02 always has a shortcut. These
        // cases specifically require the absence of both two-screen proofs.
        if (screens.Length < 3)
            return null;
        foreach (var source in screens)
        foreach (var target in screens)
        {
            if (source.Bounds.IntersectsWith(target.Bounds))
                continue;
            if (route == CompoundMaxUnknownLeft && target.Bounds.Right > source.Bounds.Left)
                continue;
            if (route == CompoundMaxUnknownRight && target.Bounds.Left < source.Bounds.Right)
                continue;
            return [source, target, .. screens.Where(d => d != source && d != target)];
        }
        return null;
    }

    internal static object MonitorSummary()
    {
        var displays = ReadDisplays();
        bool aligned = displays is [var first, var second] && HorizontallyAligned(first, second);
        var routes = FixtureRoutes
            .ByName.Where(pair => pair.Value.MovesMonitor())
            .ToLookup(pair => SelectPair(displays, pair.Value) != null, pair => pair.Key);
        return new
        {
            count = displays.Length,
            aligned,
            available = routes[true],
            unavailable = routes[false],
        };
    }

    internal static bool TestMonitorRules()
    {
        Display monitor(string id, int x, int y)
        {
            var rect = new System.Drawing.Rectangle(x, y, 100, 100);
            return new(id, rect, rect);
        }
        var a = monitor("a", 0, 0);
        var b = monitor("b", 100, 0);
        var c = monitor("c", 0, 100);
        return SelectPair([a, b], CompoundMaxLeft) is [var l, var r]
            && l == b
            && r == a
            && SelectPair([a, b], CompoundQuarterRight) is [var x, var y]
            && x == a
            && y == b
            && SelectPair([a, c], CompoundQuarterRight) == null
            && SelectPair([a, b], CompoundMax) == null
            && SelectPair([a, c], MoveDragUnknown) == null
            && SelectPair([a, b, c], CompoundMaxUnknownLeft) is [var start, var end, _]
            && start == b
            && end == a
            && SelectPair([a, b, c], MoveRight) == null;
    }
}
