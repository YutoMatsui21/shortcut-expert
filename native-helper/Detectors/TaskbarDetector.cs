using ShortcutExpert.Detection;
using static NativeMethods;
using Point = NativeMethods.Point;

// Operation-local UIA confirmation. All methods run on the message-loop thread.
internal sealed class TaskbarDetector(
    DetectionSession session,
    CandidateSink sink,
    Func<long> now,
    Func<string?> displayTopology,
    Func<string>? date = null,
    Func<TaskbarWindowBaseline?>? captureLaunch = null,
    Func<nint>? foreground = null
)
{
    internal const int NeutralPollMilliseconds = 50;

    internal bool ShiftOnly => keys.ShiftOnly;

    internal sealed record KeyFacts(uint Key, bool Down, bool Injected, bool Modifiers)
    {
        internal bool Shift { get; init; }
        internal bool WinDown { get; init; }
        internal bool IsDigitPress => Down && Key is >= 0x30 and <= 0x39;
        internal bool IsWinPress => Down && !Injected && Key is VK_LWIN or VK_RWIN;
        internal bool IsWinChord => WinDown && !Modifiers;

        internal bool MatchesChord(TaskbarKeys keys) => IsWinChord && Shift == keys.Shift;
    }

    internal sealed record MouseFacts(
        nint Message,
        Point Point,
        nint Root,
        bool Injected,
        bool Modifiers
    )
    {
        internal bool Shift { get; init; }
        internal uint Time { get; init; }
        internal bool ShellLaunch { get; init; }
        internal bool TaskbarSurface { get; init; }
    }

    internal sealed record Admission(
        string Origin,
        int Slot,
        TaskbarSnapshot Snapshot,
        long SnapshotAt,
        uint Process
    )
    {
        internal bool Shift { get; init; }
        internal TaskbarAppClick? AppClick { get; init; }
    }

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
        ResultComposer.Pending Result,
        TaskbarAppClick? AppClick
    )
    {
        internal bool Shift { get; init; }
        internal IndependentTaskbarRoute Route =>
            Fact.Origin == "mouse" ? IndependentTaskbarRoute.TaskbarClick
            : Shift ? IndependentTaskbarRoute.WinShiftDigit
            : IndependentTaskbarRoute.WinDigit;
        internal Completion? TaskbarMatch { get; set; }
    }

    private sealed record Press(Admission Admission, TaskbarAppClick? AppClick)
    {
        internal Admission? Release(int slot, TaskbarSnapshot snapshot, uint time)
        {
            if (slot != Admission.Slot || !Matches(snapshot))
                return null;
            if (AppClick?.Release(time) == false)
                return null;
            return Admission with { AppClick = AppClick };
        }

        internal bool Matches(TaskbarSnapshot snapshot) =>
            AppClick is null
                ? Admission.Snapshot.Same(snapshot)
                : Admission.Snapshot.SameItem(snapshot, Admission.Slot);
    }

    private readonly List<Pending> pending = new();
    private TaskbarKeys keys = new();
    private TaskbarSnapshot snapshot = TaskbarSnapshot.Unknown;
    private long snapshotAt;
    private uint snapshotProcess;
    private string? snapshotTopology;
    private long layoutRevision;
    private MonitorBounds? snapshotMonitor;
    private Press? mouse;
    private readonly Dictionary<StandardApp, long> appClickBlockedUntil = new();
    private readonly Dictionary<StandardApp, long> dedicatedKeyBlockedUntil = new();
    private int generation;
    private long revision;
    private long neutralAfterWinPress;
    private long shellLaunchBlockedUntil;
    private readonly List<MenuOpenerRelease> menuOpenerReleases = [];

    private sealed record MenuOpenerRelease(
        TaskbarSnapshot Before,
        Point Point,
        uint Process,
        long At
    );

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
        shellLaunchBlockedUntil = 0;
        appClickBlockedUntil.Clear();
        dedicatedKeyBlockedUntil.Clear();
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
        layoutRevision++;
        snapshotTopology = null;
        mouse = null;
    }

    internal void Cancel()
    {
        revision++;
        if (menuOpenerReleases.Count > 0)
            RejectMenuOpener(menuOpenerReleases[^1].At);
        menuOpenerReleases.Clear();
        foreach (var item in pending)
        {
            DelayAppRetry(item);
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
        if (facts.IsDigitPress && facts.WinDown)
            BlockShellLaunch();
        if (facts.Down)
        {
            CancelAppClick();
            mouse = null;
        }
        int slot = ReadSlot(facts);
        if (slot != 0 && facts.MatchesChord(keys))
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.W12KeyChordAccepted);
            Add(new("key", slot, snapshot, snapshotAt, snapshotProcess) { Shift = facts.Shift });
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
        if (PossibleTaskbarActivation(facts))
            NoteTaskbarRelease(facts);
        if (facts.Injected)
        {
            Cancel();
            mouse = null;
            return;
        }
        if (facts.Message != 0x200 && facts.Message != WM_LBUTTONUP)
            CancelAppClick();
        if (facts.Message == WM_LBUTTONUP)
            Diagnostic?.Invoke(WindowDiagnosticReason.W12MouseReleaseObserved);
        if (facts.Message is WM_LBUTTONDOWN or WM_LBUTTONUP)
            Click(facts);
        else if (facts.Message != 0x200)
            mouse = null;
    }

    private bool PossibleTaskbarActivation(MouseFacts facts) =>
        facts.TaskbarSurface
        && facts.Message switch
        {
            WM_LBUTTONUP => !facts.Shift || !facts.ShellLaunch,
            0x208 => true,
            _ => false,
        };

    private void NoteTaskbarRelease(MouseFacts input)
    {
        if (input.Injected || !KnownMenuOpener(input) || menuOpenerReleases.Count >= 8)
        {
            BlockShellLaunch();
            return;
        }
        menuOpenerReleases.Add(new(snapshot, input.Point, snapshotProcess, now()));
    }

    private bool KnownMenuOpener(MouseFacts input) =>
        input.Message == WM_LBUTTONUP
        && snapshot.Root == (long)input.Root
        && now() - snapshotAt is >= 0 and <= 750
        && snapshot.IsMenuOpener(input.Point);

    private void BlockShellLaunch()
    {
        menuOpenerReleases.Clear();
        shellLaunchBlockedUntil = now() + LaunchWindowResult.ResultDeadlineMs;
    }

    private void Click(MouseFacts facts)
    {
        int slot = MouseSlot(facts);
        if (facts.Message == WM_LBUTTONDOWN)
        {
            mouse = PressMouse(slot, facts.Time, facts.Shift);
            return;
        }
        ReleaseMouse(mouse?.Admission.Shift == facts.Shift ? slot : 0, facts.Time);
    }

    private int MouseSlot(MouseFacts facts) =>
        now() - snapshotAt is >= 0 and <= 750
        && facts.Root.ToInt64() == snapshot.Root
        && !facts.Modifiers
        && (!facts.Shift || ShiftOnly)
            ? snapshot.Hit(facts.Point)
            : 0;

    private Press? PressMouse(int slot, uint time, bool shift)
    {
        if (slot <= 0)
            return null;
        var admission = new Admission("mouse", slot, snapshot, snapshotAt, snapshotProcess)
        {
            Shift = shift,
        };
        if (AppButton(admission) is not { } app)
            return shift ? null : new(admission, null);
        if (
            now() < appClickBlockedUntil.GetValueOrDefault(app)
            || now() < dedicatedKeyBlockedUntil.GetValueOrDefault(app)
            || captureLaunch?.Invoke() is not { } baseline
        )
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.StandardTaskbarBaselineUnavailable);
            return null;
        }
        return new(admission, new(app, baseline, time, CanProveDestination(snapshot, app)));
    }

    private void ReleaseMouse(int slot, uint time)
    {
        var admission = mouse?.Release(slot, snapshot, time);
        mouse = null;
        if (admission is not null)
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.W12MousePairMatched);
            Add(admission);
        }
    }

    private static StandardApp? AppButton(Admission admission) =>
        admission.Slot > 0 && admission.Slot <= admission.Snapshot.Items.Length
            ? TaskbarAppClick.IdentifyButton(admission.Snapshot.Items[admission.Slot - 1].Id)
            : null;

    private void CancelAppClick()
    {
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var item = pending[i];
            if (item.AppClick is null)
                continue;
            Reject(item);
        }
    }

    internal Query BeginQuery(long at) =>
        new(revision, at, session.Lease(generation), displayTopology());

    internal TaskbarLaunchLayout? ShellLayout() =>
        menuOpenerReleases.Count == 0 ? ShellLayoutAtPress() : null;

    internal TaskbarLaunchLayout? ShellLayoutAtPress() =>
        now() >= shellLaunchBlockedUntil
        && generation != 0
        && snapshotTopology is not null
        && snapshotTopology == displayTopology()
            ? new(snapshot, snapshotAt, layoutRevision, snapshotProcess, snapshotMonitor)
            : null;

    internal void Add(Admission admission)
    {
        if (!Admissible(admission))
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.W12SnapshotRejected);
            return;
        }
        var fact = CreateFact(admission);
        if (!TaskbarConfirmation.Valid(fact))
        {
            RejectSnapshot(fact);
            return;
        }
        if (admission.Origin == "mouse" && !AppPaired(admission))
            return;
        if (admission.Origin == "key" && AppButton(admission) is { } keyApp)
            DelayAppRetry(keyApp, fact.At + 2500);
        if (pending.Count >= 16)
        {
            Cancel();
            return;
        }
        pending.Add(BeginResult(admission, fact));
        if (admission.AppClick is not null)
            Diagnostic?.Invoke(WindowDiagnosticReason.StandardTaskbarAwaitingResult);
    }

    private static bool AppPaired(Admission admission) =>
        AppButton(admission) == admission.AppClick?.App;

    private TaskbarPending CreateFact(Admission admission) =>
        new(
            session.Allocator(generation)(),
            (date ?? (() => DateTime.Now.ToString("yyyy-MM-dd")))(),
            admission.Origin,
            admission.Slot,
            now(),
            admission.SnapshotAt,
            admission.Snapshot
        );

    private void RejectSnapshot(TaskbarPending fact)
    {
        Diagnostic?.Invoke(WindowDiagnosticReason.W12SnapshotRejected);
        if (TaskbarConfirmation.EmptyNumber(fact))
            Diagnostic?.Invoke(WindowDiagnosticReason.W12EmptySlotRejected);
    }

    private Pending BeginResult(Admission admission, TaskbarPending fact)
    {
        // Each outstanding physical input retains its own lifetime; another accepted
        // click must not replace an earlier gesture while the single UIA worker waits.
        long at = fact.At;
        long deadline = at + (admission.AppClick is null ? 2500 : TaskbarAppClick.ResultDeadlineMs);
        var manager = new GestureManager();
        manager.Reset(generation);
        var identity = new WindowState(admission.Process, "", 0, null);
        var input = manager.Begin(
            new((nint)admission.Snapshot.Root, new(at, identity)),
            new(false, false, true),
            new(admission.Origin, "taskbar", fact.Transaction)
        );
        manager.AwaitResult(input.Gesture, at);
        var result = new ResultComposer(session, manager, sink, now).Begin(
            new(input, fact.Date, deadline, () => true),
            new[] { new ResultComposer.Subscription("taskbar", deadline) }
        );
        return new(fact, admission.Process, manager, input, result, admission.AppClick)
        {
            Shift = admission.Shift,
        };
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
        ConfirmMenuOpener(query.At, snapshot, process);
        if (mouse?.Matches(snapshot) == false)
            mouse = null;
        if (!this.snapshot.Same(snapshot) || snapshotProcess != process)
            layoutRevision++;
        this.snapshot = snapshot;
        snapshotAt = query.At;
        snapshotProcess = process;
        snapshotMonitor = monitor;
        foreach (var item in pending.ToArray())
        {
            if (!RefreshDisplay(query))
                return;
            Resolve(item, new(query, snapshot, process, monitor));
        }
    }

    private void ConfirmMenuOpener(long observedAt, TaskbarSnapshot after, uint process)
    {
        for (int index = menuOpenerReleases.Count - 1; index >= 0; index--)
        {
            var release = menuOpenerReleases[index];
            if (observedAt <= release.At)
                continue;
            menuOpenerReleases.RemoveAt(index);
            if (!CorroboratesOpener(release, after, process))
                RejectMenuOpener(release.At);
        }
    }

    private static bool CorroboratesOpener(
        MenuOpenerRelease release,
        TaskbarSnapshot after,
        uint process
    ) =>
        process == release.Process
        && release.Before.Same(after)
        && after.IsMenuOpener(release.Point);

    private void RejectMenuOpener(long at)
    {
        shellLaunchBlockedUntil = Math.Max(
            shellLaunchBlockedUntil,
            at + LaunchWindowResult.ResultDeadlineMs
        );
        layoutRevision++;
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
        if (item.AppClick is not null && InTime(item) && !MatchingResult(item, completed))
        {
            item.TaskbarMatch = null;
            return;
        }
        if (!MatchingResult(item, completed))
        {
            Reject(item);
            return;
        }
        if (completed.Query.At <= item.Fact.At)
            return;
        if (item.AppClick is not null)
        {
            if (item.TaskbarMatch is null)
                Diagnostic?.Invoke(WindowDiagnosticReason.StandardTaskbarMappingMatched);
            item.TaskbarMatch = completed;
            ResolveApp(item);
            return;
        }
        pending.Remove(item);
        Confirm(item, completed);
    }

    private void Reject(Pending item)
    {
        pending.Remove(item);
        DelayAppRetry(item);
        item.Result.Cancel();
        item.Manager.Reset(0);
        Diagnostic?.Invoke(WindowDiagnosticReason.W12ResultRejected);
    }

    private void DelayAppRetry(Pending item)
    {
        if (item.AppClick is { } click)
            DelayAppRetry(click.App, item.Fact.At + TaskbarAppClick.ResultDeadlineMs);
    }

    private void DelayAppRetry(StandardApp app, long until) =>
        appClickBlockedUntil[app] = Math.Max(appClickBlockedUntil.GetValueOrDefault(app), until);

    internal void DedicatedKeyLaunch(StandardApp app) =>
        dedicatedKeyBlockedUntil[app] = now() + StandardAppLaunchPolicy.ResultDeadlineMs;

    internal void DedicatedKeyConfirmed(StandardApp app) => dedicatedKeyBlockedUntil.Remove(app);

    internal bool WaitingForApp =>
        mouse?.AppClick is not null || pending.Any(item => item.AppClick is not null);

    internal bool NeedsAppSample => pending.Any(item => item.AppClick is not null);

    internal void AppCreated(TaskbarWindow window, uint time)
    {
        mouse?.AppClick?.Created(window, time);
        foreach (var item in pending.ToArray())
        {
            item.AppClick?.Created(window, time);
            ResolveApp(item);
        }
    }

    internal void AppDestroyed(nint window, uint time)
    {
        mouse?.AppClick?.Destroyed(window, time);
        foreach (var item in pending)
            item.AppClick?.Destroyed(window, time);
    }

    internal void AppForeground(
        TaskbarWindow window,
        StandardApp? actual,
        uint time,
        bool visibleOnly = false
    )
    {
        Diagnostic?.Invoke(WindowDiagnosticReason.StandardTaskbarWindowObserved);
        if (mouse?.AppClick is { } pressed)
            ReadAppWindow(pressed, window, actual, time, visibleOnly);
        foreach (var item in pending.ToArray())
        {
            if (item.AppClick is not { } click)
                continue;
            ReadAppWindow(click, window, actual, time, visibleOnly);
            ResolveApp(item);
        }
    }

    private void ReadAppWindow(
        TaskbarAppClick click,
        TaskbarWindow window,
        StandardApp? actual,
        uint time,
        bool visibleOnly
    )
    {
        if (click.App == actual)
            Diagnostic?.Invoke(WindowDiagnosticReason.StandardTaskbarTargetMatched);
        if (visibleOnly)
            click.Visibility(window, actual, time);
        else
            click.Foreground(window, actual, time);
    }

    private void ResolveApp(Pending item)
    {
        if (item.TaskbarMatch is not { } matched || item.AppClick?.Result() is not { } result)
            return;
        Diagnostic?.Invoke(WindowDiagnosticReason.StandardTaskbarOutcomeKnown);
        if (!AppResultStillCurrent(item, matched, result.Window))
        {
            Reject(item);
            return;
        }
        if (!result.New && now() - item.Fact.At > 2500)
        {
            Reject(item);
            return;
        }
        if (result.New && !HasCurrentDestination(item, matched))
            return;
        pending.Remove(item);
        var proof = result.New
            ? new StandardAppLaunchProof(
                item.AppClick!.App,
                StandardAppLaunchRoute.TaskbarClick,
                StandardAppLaunchResult.NewWindow,
                now() - item.Fact.At
            )
            : null;
        Confirm(item, matched, proof);
    }

    private static bool HasCurrentDestination(Pending item, Completion completed)
    {
        var app = item.AppClick!.App;
        return CanProveDestination(completed.Snapshot, app)
            && (app != StandardApp.Explorer || completed.Snapshot.LaunchPinsAt >= item.Fact.At);
    }

    private static bool CanProveDestination(TaskbarSnapshot snapshot, StandardApp app) =>
        app == StandardApp.Explorer
            ? snapshot.VerifiesLaunch(app)
            : !snapshot.HasConflictingPin(app);

    private bool AppResultStillCurrent(Pending item, Completion matched, TaskbarWindow window) =>
        foreground?.Invoke() == window.Handle
        && Current(matched.Query)
        && MatchingResult(item, matched);

    private bool MatchingResult(Pending item, Completion completed) =>
        completed.Process == item.Process
        && MatchesLayout(item, completed.Snapshot)
        && InTime(item);

    private bool InTime(Pending item) =>
        now() - item.Fact.At >= 0
        && now() - item.Fact.At
            <= (item.AppClick is null ? 2500 : TaskbarAppClick.ResultDeadlineMs);

    private static bool MatchesLayout(Pending item, TaskbarSnapshot snapshot) =>
        item.AppClick is null
            ? item.Fact.Snapshot.Same(snapshot)
            : snapshot.SameApp(item.Fact.Snapshot.Root, item.AppClick.App);

    private void Confirm(Pending item, Completion completed, StandardAppLaunchProof? launch = null)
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
            (IndependentProof?)launch
                ?? new IndependentTaskbarProof(
                    item.Route,
                    item.Fact.Slot,
                    true,
                    item.Fact.At - item.Fact.SnapshotAt,
                    at - item.Fact.At,
                    completed.Monitor
                )
        );
        item.Result.Seal();
        if (launch is null)
            Diagnostic?.Invoke(
                item.Result.Published
                    ? WindowDiagnosticReason.W12ResultConfirmed
                    : WindowDiagnosticReason.W12ResultRejected
            );
    }
}
