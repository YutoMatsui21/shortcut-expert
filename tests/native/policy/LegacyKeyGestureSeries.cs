namespace ShortcutExpert.Detection;

// Legacy placement evidence used by v2 baseline fixtures.
internal sealed partial class KeyGestureSeries
{
    internal PlacementResult? Finish(nint window, WindowState? after, long now, bool injected)
    {
        var pending = RetireSeries(new(window, after, now, window, injected));
        if (pending is null)
            return null;
        string? shape = PlacementGeometry.Shape(after!);
        string? initial = PlacementGeometry.Shape(pending.Before);
        if (shape is null || shape == initial)
            return null;
        if (
            !MatchesHorizontal(shape, pending.Horizontal)
            || !MatchesVertical(shape, pending.Vertical)
        )
            return null;
        return new(
            pending.Transaction,
            "key",
            new(shape, true, now - pending.Started, false, after!.Monitor)
        );
    }

    private static bool MatchesHorizontal(string shape, string? horizontal) =>
        horizontal is not null && shape.StartsWith(horizontal + "-");

    private static bool MatchesVertical(string shape, string? vertical) =>
        shape.EndsWith("-half") ? vertical is null : shape.EndsWith("-" + vertical);
}
