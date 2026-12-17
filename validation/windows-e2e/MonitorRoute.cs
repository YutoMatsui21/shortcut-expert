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
        return PositionWithin(monitors);
    }

    private bool PositionWithin(Display[] monitors)
    {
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
        if (screens.Length > 2)
            return UnknownPair(screens, route);
        if (screens is not [var first, var second] || first.Bounds.IntersectsWith(second.Bounds))
            return null;
        if (route is DragReturn or DragCancel)
            return [second, first];
        return HorizontallyAligned(first, second)
            ? AlignedPair(first, second, route)
            : UnalignedPair(first, second, route);
    }

    private static Display[]? AlignedPair(Display first, Display second, FixtureAction route) =>
        route switch
        {
            MoveRight or MoveDragRight or CompoundMaxRight or CompoundQuarterRight =>
            [
                first,
                second,
            ],
            MoveLeft or MoveDragLeft or CompoundMaxLeft or CompoundQuarterLeft => [second, first],
            _ => null,
        };

    private static Display[]? UnalignedPair(Display first, Display second, FixtureAction route) =>
        route switch
        {
            MoveUnaligned => [first, second],
            MoveUnalignedLeft or MoveDrag or CompoundMax or CompoundQuarter => [second, first],
            _ => null,
        };

    private static Display[]? UnknownPair(Display[] screens, FixtureAction route)
    {
        // With two non-overlapping screens W02 always has a shortcut. These
        // cases specifically require the absence of both two-screen proofs.
        var pairs =
            from source in screens
            from target in screens
            where UnknownDirectionFits(source, target, route)
            select (source, target);
        foreach (var (source, target) in pairs)
            return [source, target, .. screens.Where(d => d != source && d != target)];
        return null;
    }

    private static bool UnknownDirectionFits(Display source, Display target, FixtureAction route)
    {
        if (source.Bounds.IntersectsWith(target.Bounds))
            return false;
        return route switch
        {
            CompoundMaxUnknownLeft => target.Bounds.Right <= source.Bounds.Left,
            CompoundMaxUnknownRight => target.Bounds.Left >= source.Bounds.Right,
            MoveDragUnknown or CompoundQuarterUnknown => true,
            _ => false,
        };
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
        static Display monitor(string id, int x, int y)
        {
            var rect = new System.Drawing.Rectangle(x, y, 100, 100);
            return new(id, rect, rect);
        }
        var a = monitor("a", 0, 0);
        var b = monitor("b", 100, 0);
        var c = monitor("c", 0, 100);
        (Display[] Setup, FixtureAction Action, Display[]? Expected)[] cases =
        [
            ([a, b], CompoundMaxLeft, [b, a]),
            ([a, b], CompoundQuarterRight, [a, b]),
            ([a, b], CompoundMax, null),
            ([a, c], CompoundMax, [c, a]),
            ([a, c], CompoundQuarterRight, null),
            ([a, c], MoveDragUnknown, null),
            ([a, c], Maximize, null),
            ([a, a], MoveDrag, null),
            ([a, b, c], CompoundMaxUnknownLeft, [b, a, c]),
            ([a, b, c], CompoundMaxUnknownRight, [a, b, c]),
            ([a, b, c], MoveRight, null),
        ];
        return cases.All(c => SameLayout(SelectPair(c.Setup, c.Action), c.Expected));
    }

    private static bool SameLayout(Display[]? selected, Display[]? expected) =>
        expected == null ? selected == null : selected?.SequenceEqual(expected) == true;
}
