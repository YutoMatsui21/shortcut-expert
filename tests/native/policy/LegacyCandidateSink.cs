// Legacy wire writers for compatibility fixtures, sharing the production sink gate.
internal sealed partial class CandidateSink
{
    internal void Compound(int epoch, string date, CompoundMoveResult result)
    {
        lock (gate)
        {
            if (generation == 0 || epoch != generation)
                return;
            Submit(
                new CandidateDraft(
                    generation,
                    result.Transaction,
                    date,
                    "mouse",
                    "compound-caption-drag",
                    false,
                    false,
                    new CompoundDragEvidence(
                        result.Terminal,
                        true,
                        true,
                        true,
                        result.InputAgeMs,
                        result.FromMonitor,
                        result.ToMonitor,
                        result.MoveDirection,
                        true,
                        result.TwoDisplayLayoutConfirmed
                    )
                )
            );
        }
    }

    internal readonly record struct LegacyInput(int Generation, int Transaction, string Date);

    private readonly record struct LegacyRoute(string Origin, string Route);

    internal void CaptionClick(LegacyInput input, CaptionClickEvidence evidence) =>
        SubmitLegacy(input, new("mouse", "inactive-caption-click"), evidence);

    internal void Close(LegacyInput input, string origin, WindowCloseEvidence evidence) =>
        SubmitLegacy(input, new(origin, origin == "mouse" ? "close-button" : "alt-f4"), evidence);

    internal void Placement(int epoch, string date, PlacementResult result)
    {
        lock (gate)
        {
            if (generation == 0 || epoch != generation)
                return;
            // Compound results await #113's atomic multi-operation transport/writer.
            if (result.Evidence.monitorChanged)
                return;
            Submit(
                new CandidateDraft(
                    generation,
                    result.Transaction,
                    date,
                    result.Origin,
                    result.Origin == "mouse" ? "caption-edge-drag" : "win-held-arrows",
                    false,
                    false,
                    result.Evidence
                )
            );
        }
    }

    internal void Switch(LegacyInput input, string origin, WindowSwitchEvidence evidence) =>
        SubmitLegacy(input, new(origin, origin == "mouse" ? "direct-click" : "alt-tab"), evidence);

    internal void Taskbar(LegacyInput input, string origin, TaskbarInputEvidence evidence) =>
        SubmitLegacy(
            input,
            new(origin, origin == "mouse" ? "taskbar-click" : "win-digit"),
            evidence
        );

    private void SubmitLegacy(LegacyInput input, LegacyRoute route, Evidence evidence)
    {
        lock (gate)
        {
            if (generation == 0 || input.Generation != generation)
                return;
            Submit(
                new(
                    generation,
                    input.Transaction,
                    input.Date,
                    route.Origin,
                    route.Route,
                    false,
                    false,
                    evidence
                )
            );
        }
    }

    internal void Complete(WindowCandidate candidate)
    {
        lock (gate)
        {
            if (generation == 0 || candidate.generation != generation)
                return;
            var envelope = CandidateProtocol.V2(candidate, 0, candidate.Transaction);
            Submit(
                new CandidateDraft(
                    envelope.generation,
                    envelope.transaction,
                    envelope.date,
                    envelope.origin,
                    envelope.route,
                    envelope.injected,
                    envelope.conflicted,
                    envelope.evidence
                )
            );
        }
    }
}
