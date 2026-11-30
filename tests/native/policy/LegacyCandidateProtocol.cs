using System.Text.Json.Serialization;

internal sealed record WindowCandidate
{
    public required string type { get; init; }
    public required int protocolVersion { get; init; }
    public required int generation { get; init; }
    public required int sequence { get; init; }
    public required string app { get; init; }
    public required string operation { get; init; }
    public required string date { get; init; }
    public required CandidateState before { get; init; }
    public required CandidateState after { get; init; }
    public required bool? afterArranged { get; init; }
    public required string origin { get; init; }
    public required string route { get; init; }
    public required bool injected { get; init; }
    public required bool conflicted { get; init; }
    public required bool moving { get; init; }
    public required bool elevated { get; init; }
    public required bool targetMatched { get; init; }
    public required long inputAgeMs { get; init; }
    public required MonitorBounds? monitor { get; init; }
    public required MonitorBounds? fromMonitor { get; init; }
    public required MonitorBounds? toMonitor { get; init; }
    public required string? moveDirection { get; init; }
    public bool moveConfirmed { get; init; }
    public bool twoDisplayLayoutConfirmed { get; init; }

    [JsonIgnore]
    internal int Transaction { get; init; }
}

// Converts the frozen legacy candidate shape for v2 compatibility fixtures.
internal static class CandidateProtocol
{
    internal static CandidateEnvelope V2(WindowCandidate c, int sequence, int transaction) =>
        new(
            "candidate",
            2,
            c.generation,
            sequence,
            transaction,
            c.date,
            c.origin,
            c.route,
            c.injected,
            c.conflicted,
            new WindowEvidence(
                new(
                    c.app,
                    c.operation,
                    c.before,
                    c.after,
                    c.afterArranged,
                    c.moving,
                    c.elevated,
                    c.targetMatched,
                    c.inputAgeMs,
                    c.monitor,
                    c.fromMonitor,
                    c.toMonitor,
                    c.moveDirection,
                    c.moveConfirmed,
                    c.twoDisplayLayoutConfirmed
                )
            )
        );
}
