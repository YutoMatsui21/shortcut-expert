// Serialization inputs for the pre-migration window candidate shape.
internal sealed partial class CandidateTracker
{
    private int generation,
        sequence;

    internal bool IndependentResults { get; set; }

    partial void ReadBaselineMode(ref bool legacy) => legacy = !IndependentResults;

    partial void ResetBaseline(int nextGeneration)
    {
        generation = nextGeneration;
        sequence = 0;
    }

    private readonly record struct LegacyInputEvidence(
        GestureManager.Input? Input,
        long Age,
        bool Matched,
        bool Moving
    );

    private WindowCandidate Build(
        string operation,
        (WindowState Before, WindowState After) snapshots,
        LegacyInputEvidence input,
        (string Date, MonitorBounds? Monitor) observation
    )
    {
        var (before, after) = snapshots;
        var candidate = input.Input;
        bool recent = RecentInput(candidate, input.Age);
        string? direction = MoveDirection(before, after);
        bool moved = operation == "monitor-move";
        bool requireCaption = candidate?.Origin != "mouse";
        string origin = recent ? candidate!.Origin : "unknown";
        return new WindowCandidate
        {
            type = "candidate",
            protocolVersion = 1,
            generation = generation,
            sequence = checked(++sequence),
            app = before.App,
            operation = operation,
            date = observation.Date,
            before = new(State(before.Show), before.Arranged),
            after = new(operation == "close" ? "closed" : State(after.Show)),
            afterArranged = after.Arranged,
            origin = origin,
            route = origin != "unknown" ? candidate!.Route : "unknown",
            injected = candidate?.Injected ?? false,
            conflicted = candidate?.Conflicted ?? false,
            moving = input.Moving,
            elevated = false,
            targetMatched = recent && candidate!.Matched && input.Matched,
            inputAgeMs = input.Age,
            monitor = observation.Monitor,
            fromMonitor = before.Monitor,
            toMonitor = after.Monitor,
            moveDirection = direction,
            moveConfirmed = moved && StableMove(before, after, requireCaption),
            twoDisplayLayoutConfirmed = moved && TwoDisplayLayout(before, after, requireCaption),
            Transaction = candidate?.Transaction ?? NextTransaction(),
        };
    }

    private static string? MoveDirection(WindowState before, WindowState after) =>
        before.HorizontalPair
        && after.HorizontalPair
        && before.Monitor is not null
        && after.Monitor is not null
        && before.Monitor.y == after.Monitor.y
        && before.Monitor != after.Monitor
            ? after.Monitor.x < before.Monitor.x
                ? "left"
                : "right"
            : null;

    private static bool TwoDisplayLayout(
        WindowState before,
        WindowState after,
        bool requireCaption = true
    ) =>
        before.TwoDisplayPair
        && after.TwoDisplayPair
        && StableMove(before, after, requireCaption)
        && MonitorMovePolicy.Separate(before.Monitor!, after.Monitor!);

    private static bool RecentInput(GestureManager.Input? candidate, long age) =>
        candidate is not null && age is >= 0 and <= InputMatchWindowMs;

    private static bool StableMove(
        WindowState before,
        WindowState after,
        bool requireCaption = true
    ) =>
        CompatibleMoveTarget(before, after, requireCaption)
        && HasMoveGeometry(before)
        && HasMoveGeometry(after);

    private static bool CompatibleMoveTarget(
        WindowState before,
        WindowState after,
        bool requireCaption
    ) =>
        (!requireCaption || before.HasCaption && after.HasCaption)
        && before.Process == after.Process
        && before.DisplayLayout is not null
        && before.DisplayLayout == after.DisplayLayout;

    private static bool HasMoveGeometry(WindowState value) =>
        value.Monitor is not null
        && value.Work is not null
        && value.Dpi > 0
        && State(value.Show) is "normal" or "maximized";
}
