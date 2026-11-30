using ShortcutExpert.Detection;
using static NativeMethods;

internal static class InputDetectionFacts
{
    internal static bool MoveContext(WindowState before, WindowState after) =>
        before.Process == after.Process
        && SameDisplayLayout(before, after)
        && KnownMoveGeometry(before)
        && KnownMoveGeometry(after);

    private static bool SameDisplayLayout(WindowState a, WindowState b) =>
        a.DisplayLayout is not null && a.DisplayLayout == b.DisplayLayout;

    private static bool KnownMoveGeometry(WindowState state) =>
        state
            is {
                HasCaption: true,
                Monitor: not null,
                Work: not null,
                Dpi: > 0,
                Show: SW_SHOWNORMAL or SW_SHOWMAXIMIZED,
            };

    internal static bool Valid(
        GestureManager.Input input,
        GestureManager.Snapshot result,
        long limit = 1000
    ) =>
        input is { Injected: false, Conflicted: false, Matched: true }
        && input.Before.Process == result.State.Process
        && Recent(input, result, limit);

    private static bool Recent(
        GestureManager.Input input,
        GestureManager.Snapshot result,
        long limit
    )
    {
        long age = result.At - input.At;
        return age >= 0 && age <= limit;
    }
}

internal static partial class MonitorMoveDetector
{
    internal static IndependentMonitorMoveProof? Key(
        GestureManager.Input input,
        GestureManager.Snapshot result
    )
    {
        var before = input.Before;
        var after = result.State;
        if (!InputDetectionFacts.Valid(input, result))
            return null;
        if (!InputDetectionFacts.MoveContext(before, after) || before.Monitor == after.Monitor)
            return null;
        if (input.Route is not ("win-shift-left" or "win-shift-right"))
            return null;
        var direction = HorizontalDirection(before, after);
        return new(
            input.Route == "win-shift-left"
                ? IndependentMonitorMoveRoute.WinShiftLeft
                : IndependentMonitorMoveRoute.WinShiftRight,
            true,
            true,
            result.At - input.At,
            before.Monitor!,
            after.Monitor!,
            direction,
            TwoDisplayLayout(before, after)
        );
    }

    private static IndependentMoveDirection? HorizontalDirection(
        WindowState before,
        WindowState after
    )
    {
        if (!before.HorizontalPair || !after.HorizontalPair)
            return null;
        if (before.Monitor!.y != after.Monitor!.y)
            return null;
        return after.Monitor!.x < before.Monitor!.x
            ? IndependentMoveDirection.Left
            : IndependentMoveDirection.Right;
    }

    private static bool TwoDisplayLayout(WindowState before, WindowState after) =>
        before.TwoDisplayPair
        && after.TwoDisplayPair
        && MonitorMovePolicy.Separate(before.Monitor!, after.Monitor!);
}

internal static partial class MaximizeDetector
{
    internal static IndependentStateProof? Key(
        GestureManager.Input? input,
        GestureManager.Snapshot result
    ) =>
        input is { Route: "win-up" }
        && InputDetectionFacts.Valid(input, result)
        && MaximizeTransition(input.Before, result.State)
            ? Proof(input, result, IndependentStateRoute.WinUp)
            : null;

    internal static IndependentStateProof? Click(
        GestureManager.Input input,
        GestureManager.Snapshot result,
        bool stationary
    )
    {
        if (!stationary)
            return null;
        if (!InputDetectionFacts.Valid(input, result, ClickAgeLimit(input)))
            return null;
        if (!KnownMouseTransition(input.Before, result.State))
            return null;
        var route = ClickRoute(input.Route);
        return route is { } known ? Proof(input, result, known) : null;
    }

    private static long ClickAgeLimit(GestureManager.Input input) =>
        input.Route == "unknown" ? 500 : 1000;

    private static IndependentStateRoute? ClickRoute(string route) =>
        route switch
        {
            "max-button" => IndependentStateRoute.MaxButton,
            "caption-double-click" => IndependentStateRoute.CaptionDoubleClick,
            "unknown" => IndependentStateRoute.MouseStateFallback,
            _ => null,
        };

    private static bool MaximizeTransition(WindowState before, WindowState after) =>
        before.Show == SW_SHOWNORMAL && after.Show == SW_SHOWMAXIMIZED;

    private static bool KnownMouseTransition(WindowState before, WindowState after) =>
        before.Arranged is not null && MaximizeTransition(before, after);

    private static IndependentStateProof Proof(
        GestureManager.Input input,
        GestureManager.Snapshot result,
        IndependentStateRoute route
    ) =>
        new(
            route,
            IndependentStateAction.Maximize,
            IndependentBeforeState.Normal,
            IndependentAfterState.Maximized,
            input.Before.Arranged,
            result.State.Arranged,
            result.At - input.At,
            result.State.Monitor
        );
}

internal static partial class QuarterPlacementDetector
{
    internal static IndependentPlacementProof? Key(KeyGestureSeries.TerminalFacts f)
    {
        string? shape = PlacementGeometry.Shape(f.After);
        if (shape is null || shape == PlacementGeometry.Shape(f.Before))
            return null;
        if (!MatchesDirections(f, shape))
            return null;
        return QuarterProof(f.After, f.Age, shape);
    }

    private static IndependentPlacementProof? QuarterProof(
        WindowState after,
        long age,
        string shape
    )
    {
        var quarter = QuarterShape(shape);
        return quarter is { } confirmed
            ? new(
                IndependentPlacementRoute.WinHeldArrows,
                confirmed,
                true,
                true,
                age,
                after.Monitor!
            )
            : null;
    }

    private static IndependentPlacementShape? QuarterShape(string? shape) =>
        shape switch
        {
            "left-top" => IndependentPlacementShape.LeftTop,
            "right-top" => IndependentPlacementShape.RightTop,
            "left-bottom" => IndependentPlacementShape.LeftBottom,
            "right-bottom" => IndependentPlacementShape.RightBottom,
            _ => null,
        };

    private static bool MatchesDirections(KeyGestureSeries.TerminalFacts f, string shape) =>
        HorizontalMatches(f, shape) && VerticalMatches(f, shape);

    private static bool HorizontalMatches(KeyGestureSeries.TerminalFacts f, string shape) =>
        f.Horizontal is not null && shape.StartsWith(f.Horizontal + "-");

    private static bool VerticalMatches(KeyGestureSeries.TerminalFacts f, string shape) =>
        f.Vertical is not null && shape.EndsWith("-" + f.Vertical);
}
