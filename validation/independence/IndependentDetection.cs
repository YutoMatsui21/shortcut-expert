using static NativeMethods;

// EXPERIMENT ONLY. Never linked by the production helper. All identities are synthetic.
internal static partial class IndependentDetection
{
    private const string Date = "2026-11-07";
    private static readonly WindowState Start = new(
        7,
        "ordinary-window",
        SW_SHOWNORMAL,
        false,
        new(-1920, 0, 1920, 1080),
        true,
        "pair",
        null,
        new(-1920, 0, 1920, 1040),
        96,
        true
    );

    // Identity is input + target + generation, not temporal proximity.
    internal sealed record Identity(int Generation, int Input, nint Target);

    internal sealed record Part(Identity Id, string Operation);

    // A small lifecycle gate, not an event framework. Final snapshots are immutable;
    // pending completions cannot publish before closure or after cancellation/reset.
    private sealed class GestureLifetime
    {
        private int generation = 1;
        private readonly Dictionary<Identity, string> states = new();

        internal void Begin(Identity id)
        {
            if (id.Generation == generation)
                states.TryAdd(id, "open");
        }

        internal void Close(Identity id)
        {
            if (states.GetValueOrDefault(id) == "open")
                states[id] = "closed";
        }

        internal void Cancel(Identity id) => states[id] = "cancelled";

        internal bool Take(Identity id)
        {
            if (id.Generation != generation || states.GetValueOrDefault(id) != "closed")
                return false;
            states[id] = "published";
            return true;
        }

        internal void Reset(int next)
        {
            generation = next;
            states.Clear();
        }
    }

    private static void Require(bool value, string name)
    {
        if (!value)
            throw new Exception("independence: " + name);
    }

    // Minimal composer alone is insufficient: W02 survives invalid compound terminals.
    private static string[] Bundle(Identity id, IEnumerable<Part?> parts) =>
        parts
            .Where(p => p is not null && p.Id == id)
            .Select(p => p!.Operation)
            .Distinct()
            .Order()
            .ToArray();

    private static Part?[] Evaluate<T>(
        T gesture,
        Func<T, Part?>[] detectors,
        Identity id,
        string kind
    )
    {
        var parts = detectors.Select(detect => detect(gesture)).ToArray();
        for (int i = 0; i < parts.Length; i++)
            Require(parts[i] == detectors[i](gesture), "solo " + kind);
        Require(Bundle(id, parts).SequenceEqual(Bundle(id, parts.Reverse())), "order " + kind);
        return parts;
    }

    private static CandidateEnvelope? Capture(Action<CandidateSink> emit)
    {
        var output = new List<object>();
        var wire = new CandidateSink(output.Add);
        wire.Start(1, 2);
        emit(wire);
        return output.Cast<CandidateEnvelope>().SingleOrDefault();
    }

    internal static object Run(Action<string, Drag, CandidateEnvelope?>? validateDrag = null)
    {
        var rows = new List<object>();
        var id = new Identity(1, 1, 11);
        int mismatches = RunDragCases(rows, id, validateDrag);
        RunClickCases(rows, id);
        Require(
            mismatches == 3,
            "minimal composer must expose three partial-adoption counterexamples"
        );
        CheckIdentity(id);
        CheckSinkGeneration();
        CheckGestureLifetime(id);
        return new
        {
            rows,
            minimalComposerMismatches = mismatches,
            globalInputCollected = false,
        };
    }

    private static void CheckIdentity(Identity id)
    {
        Require(
            Bundle(
                    id,
                    [
                        new(id, "W02"),
                        new(id, "W02"),
                        new(id with { Input = 2 }, "W03"),
                        new(id with { Target = 12 }, "W03"),
                        new(id with { Generation = 2 }, "W03"),
                    ]
                )
                .SequenceEqual(["W02"]),
            "identity and dedup"
        );
    }

    private static void CheckSinkGeneration()
    {
        var emissions = new List<object>();
        var sink = new CandidateSink(emissions.Add);
        sink.Start(1, 2);
        sink.Stop();
        sink.CaptionClick(new(1, 1, Date), new(null, true, true, true, 500, Start.Monitor));
        sink.Start(2, 2);
        sink.CaptionClick(new(1, 1, Date), new(null, true, true, true, 500, Start.Monitor));
        Require(emissions.Count == 0, "old completion after stop/reset");
    }

    private static void CheckGestureLifetime(Identity id)
    {
        var lifetime = new GestureLifetime();
        lifetime.Begin(id);
        Require(!lifetime.Take(id), "pending results cannot publish before closure");
        lifetime.Close(id);
        Require(lifetime.Take(id) && !lifetime.Take(id), "one publication per gesture");
        var other = id with { Input = 2 };
        lifetime.Begin(other);
        lifetime.Cancel(other);
        lifetime.Close(other);
        Require(!lifetime.Take(other), "cancelled late result");
        lifetime.Reset(2);
        lifetime.Begin(id);
        lifetime.Close(id);
        Require(!lifetime.Take(id), "reset old gesture");
    }
}
