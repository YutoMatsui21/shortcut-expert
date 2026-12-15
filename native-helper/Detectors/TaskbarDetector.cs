using static NativeMethods;
using Point = NativeMethods.Point;

// Operation-local UIA confirmation. All methods run on the message-loop thread.
internal sealed class TaskbarDetector(
    DetectionSession session,
    CandidateSink sink,
    Func<long> now,
    Func<string?> displayTopology,
    Func<string>? date = null
)
{
    internal const int NeutralPollMilliseconds = 50;

    internal sealed record KeyFacts(uint Key, bool Down, bool Injected, bool Modifiers)
    {
        internal bool WinDown { get; init; }
        internal bool IsDigitPress => Down && Key is >= 0x30 and <= 0x39;
        internal bool IsWinPress => Down && !Injected && Key is VK_LWIN or VK_RWIN;
        internal bool IsWinChord => WinDown && !Modifiers;
    }

    internal sealed record MouseFacts(
        nint Message,
        Point Point,
        nint Root,
        bool Injected,
        bool Modifiers
    );

    internal sealed record Admission(
        string Origin,
        int Slot,
        TaskbarSnapshot Snapshot,
        long SnapshotAt,
        uint Process
    );

    internal sealed record Query(long Revision, long At, Func<bool> Lease, string? DisplayTopology);

    private sealed record Completion(
        Query Query,
        TaskbarSnapshot Snapshot,
        uint Process,
        MonitorBounds? Monitor
    );

    private sealed record Pending(
        TaskbarPending Fact,
        uint Process,
        GestureManager Manager,
        GestureManager.Input Input,
        ResultComposer.Pending Result
    );

    private readonly List<Pending> pending = new();
    private TaskbarKeys keys = new();
    private TaskbarSnapshot snapshot = TaskbarSnapshot.Unknown;
    private long snapshotAt;
    private uint snapshotProcess;
    private string? snapshotTopology;
    private (int Slot, TaskbarSnapshot Snapshot, long At, uint Process)? mouse;
    private int generation;
    private long revision;
    private long neutralAfterWinPress;
    internal Action<WindowDiagnosticReason>? Diagnostic { get; set; }

    internal TaskbarDetector Register(DetectionRouter router)
    {
        router.Subscribe(new[] { ObservedKind.DisplayInvalidated }, (_, _) => ResetInput());
        return this;
    }

    internal void Start(int epoch)
    {
        Stop();
        generation = epoch;
        neutralAfterWinPress = 0;
    }

    internal void Stop()
    {
        generation = 0;
        ResetInput();
    }

    private void ResetInput()
    {
        Cancel();
        keys = new();
        snapshot = TaskbarSnapshot.Unknown;
        snapshotTopology = null;
        mouse = null;
    }

    internal void Cancel()
    {
        revision++;
        foreach (var item in pending)
        {
            item.Result.Cancel();
            item.Manager.Reset(0);
        }
        pending.Clear();
    }

    internal void Neutral(bool released)
    {
        if (keys.ProtectsWinPress && now() < neutralAfterWinPress)
            return;
        if (keys.Neutral(released))
            Diagnostic?.Invoke(WindowDiagnosticReason.W12NeutralClearedHeldKeys);
    }

    internal void Key(KeyFacts facts)
    {
        if (generation == 0)
            return;
        if (facts.Down)
            mouse = null;
        int slot = ReadSlot(facts);
        if (slot != 0 && facts.IsWinChord)
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.W12KeyChordAccepted);
            Add(new("key", slot, snapshot, snapshotAt, snapshotProcess));
        }
        else if (facts.IsDigitPress)
            ReportRejected(facts);
    }

    private void ReportRejected(KeyFacts facts)
    {
        if (Diagnostic is not { } report)
            return;
        report(WindowDiagnosticReason.W12KeyChordRejected);
        if (facts is { Modifiers: true, WinDown: true, Injected: false } && keys.ProtectsWinPress)
            report(WindowDiagnosticReason.W12ModifierRejected);
    }

    private int ReadSlot(KeyFacts facts)
    {
        // A low-level Win key press reaches the hook before GetAsyncKeyState changes.
        if (facts.IsWinPress)
            neutralAfterWinPress = now() + NeutralPollMilliseconds;
        int slot = keys.Step(facts.Key, facts.Down, facts.Injected);
        if (facts.Injected)
        {
            Cancel();
            mouse = null;
        }
        return slot;
    }

    internal void Mouse(MouseFacts facts)
    {
        if (generation == 0)
            return;
        if (facts.Injected)
        {
            Cancel();
            mouse = null;
            return;
        }
        if (facts.Message is WM_LBUTTONDOWN or WM_LBUTTONUP)
            Click(facts);
        else if (facts.Message != 0x200)
            mouse = null;
    }

    private void Click(MouseFacts facts)
    {
        int slot = MouseSlot(facts);
        if (facts.Message == WM_LBUTTONDOWN)
        {
            mouse = slot > 0 ? (slot, snapshot, snapshotAt, snapshotProcess) : null;
            return;
        }
        ReleaseMouse(slot);
    }

    private int MouseSlot(MouseFacts facts) =>
        now() - snapshotAt is >= 0 and <= 750
        && facts.Root.ToInt64() == snapshot.Root
        && !facts.Modifiers
            ? snapshot.Hit(facts.Point)
            : 0;

    private void ReleaseMouse(int slot)
    {
        if (mouse is { } p && MatchesMouse(p, slot))
            Add(new("mouse", slot, p.Snapshot, p.At, p.Process));
        mouse = null;
    }

    private bool MatchesMouse(
        (int Slot, TaskbarSnapshot Snapshot, long At, uint Process) press,
        int slot
    ) => slot == press.Slot && press.Snapshot.Same(snapshot);

    internal Query BeginQuery(long at) =>
        new(revision, at, session.Lease(generation), displayTopology());

    internal void Add(Admission admission)
    {
        var (origin, slot, snapshot, snapshotAt, process) = admission;
        long at = now();
        if (!Admissible(admission))
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.W12SnapshotRejected);
            return;
        }
        var fact = new TaskbarPending(
            session.Allocator(generation)(),
            (date ?? (() => DateTime.Now.ToString("yyyy-MM-dd")))(),
            origin,
            slot,
            at,
            snapshotAt,
            snapshot
        );
        if (!TaskbarConfirmation.Valid(fact))
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.W12SnapshotRejected);
            if (Diagnostic != null && TaskbarConfirmation.EmptyNumber(fact))
                Diagnostic(WindowDiagnosticReason.W12EmptySlotRejected);
            return;
        }
        if (pending.Count >= 16)
        {
            Cancel();
            return;
        }
        // Each outstanding physical input retains its own lifetime; another accepted
        // click must not replace an earlier gesture while the single UIA worker waits.
        var manager = new GestureManager();
        manager.Reset(generation);
        var identity = new WindowState(process, "", 0, null);
        var input = manager.Begin(
            new((nint)snapshot.Root, new(at, identity)),
            new(false, false, true),
            new(origin, "taskbar", fact.Transaction)
        );
        manager.AwaitResult(input.Gesture, at);
        var result = new ResultComposer(session, manager, sink, now).Begin(
            new(input, fact.Date, at + 2500, () => true),
            new[] { new ResultComposer.Subscription("taskbar", at + 2500) }
        );
        pending.Add(new(fact, process, manager, input, result));
    }

    private bool Admissible(Admission input) =>
        generation > 0 && input.Process != 0 && input.Origin is "mouse" or "key";

    private bool Current(Query query) =>
        generation > 0 && query.Revision == revision && query.Lease();

    internal void Complete(
        Query query,
        TaskbarSnapshot snapshot,
        uint process,
        MonitorBounds? monitor
    )
    {
        if (!Current(query) || !RefreshDisplay(query))
            return;
        if (!this.snapshot.Same(snapshot))
            mouse = null;
        this.snapshot = snapshot;
        snapshotAt = query.At;
        snapshotProcess = process;
        foreach (var item in pending.ToArray())
        {
            if (!RefreshDisplay(query))
                return;
            Resolve(item, new(query, snapshot, process, monitor));
        }
    }

    private bool RefreshDisplay(Query query)
    {
        string? topology = displayTopology();
        bool queryMatches = topology is not null && query.DisplayTopology == topology;
        if (!queryMatches || (snapshotTopology ?? topology) != topology)
            ResetInput();
        if (!queryMatches)
            return false;
        snapshotTopology = topology;
        return true;
    }

    private void Resolve(Pending item, Completion completed)
    {
        if (!MatchingResult(item, completed))
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.W12ResultRejected);
            item.Result.Cancel();
            item.Manager.Reset(0);
        }
        else if (completed.Query.At > item.Fact.At)
            Confirm(item, completed);
        else
            return;
        pending.Remove(item);
    }

    private bool MatchingResult(Pending item, Completion completed) =>
        completed.Process == item.Process
        && item.Fact.Snapshot.Same(completed.Snapshot)
        && now() - item.Fact.At is >= 0 and <= 2500;

    private void Confirm(Pending item, Completion completed)
    {
        long at = now();
        var input = item.Input;
        if (!item.Manager.Complete(input.Gesture, new(input.Window, new(at, input.Before))))
        {
            item.Result.Cancel();
            Diagnostic?.Invoke(WindowDiagnosticReason.W12ResultRejected);
            return;
        }
        item.Result.Confirm(
            "taskbar",
            new(generation, input.Window, item.Process, input.Gesture.Source),
            input.Gesture,
            new IndependentTaskbarProof(
                item.Fact.Origin == "key"
                    ? IndependentTaskbarRoute.WinDigit
                    : IndependentTaskbarRoute.TaskbarClick,
                item.Fact.Slot,
                true,
                item.Fact.At - item.Fact.SnapshotAt,
                at - item.Fact.At,
                completed.Monitor
            )
        );
        item.Result.Seal();
        Diagnostic?.Invoke(
            item.Result.Published
                ? WindowDiagnosticReason.W12ResultConfirmed
                : WindowDiagnosticReason.W12ResultRejected
        );
    }
}
