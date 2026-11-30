using Point = NativeMethods.Point;

internal sealed class GestureManager
{
    internal enum Phase
    {
        Observing,
        AwaitingResult,
        Completed,
        Cancelled,
        Expired,
    }

    internal sealed record Snapshot(long At, WindowState State);

    internal sealed record TargetSnapshot(nint Window, Snapshot Observation);

    // In-memory facts only; ID is local and is deliberately independent of transaction numbering.
    internal sealed class Gesture(
        long id,
        long revision,
        int generation,
        nint window,
        string source,
        Snapshot start,
        bool injected,
        bool modified,
        bool matched
    )
    {
        internal long Id { get; } = id;
        internal long Revision { get; } = revision;
        internal int Generation { get; } = generation;
        internal nint Window { get; } = window;
        internal string Source { get; } = source;
        internal Snapshot Start { get; } = start;
        internal Snapshot? End { get; set; }
        internal TargetSnapshot? ObservedSwitchTarget { get; set; }
        internal nint ResultWindow => ObservedSwitchTarget?.Window ?? Window;
        internal WindowState ResultIdentity =>
            ObservedSwitchTarget?.Observation.State ?? Start.State;
        internal long? ReleasedAt { get; set; }
        internal nint? Foreground { get; set; }
        internal bool Injected { get; } = injected;
        internal bool Modified { get; } = modified;
        internal bool Matched { get; } = matched;
        internal Phase State { get; set; } = Phase.Observing;

        // The independent route owns this physical input once subscribed. Kept on the
        // gesture so reopening a completed composer cannot emit the input twice.
        internal bool ResultsClaimed { get; set; }
        internal string? Route { get; set; }
    }

    internal readonly record struct InputDescription(string Origin, string Route, int Transaction);

    internal readonly record struct InputQualification(
        bool Injected,
        bool Conflicted,
        bool Matched,
        bool CaptionPress = false
    );

    internal sealed record InputIdentity(Gesture Gesture, Snapshot Observation);

    // Compatibility input: route, age convention, transaction and drag evidence still belong
    // to the existing policies. Cloning this record cannot clone the physical input identity.
    internal sealed record Input(
        InputIdentity Identity,
        InputDescription Description,
        InputQualification Qualification
    )
    {
        internal Gesture Gesture => Identity.Gesture;
        internal WindowState Before => Identity.Observation.State;
        internal long At => Identity.Observation.At;
        internal nint Window => Gesture.ResultWindow;
        internal string Origin => Description.Origin;
        internal string Route => Description.Route;
        internal int Transaction => Description.Transaction;
        internal bool Injected => Qualification.Injected;
        internal bool Conflicted => Qualification.Conflicted;
        internal bool Matched => Qualification.Matched;
        internal bool CaptionPress => Qualification.CaptionPress;
        internal WindowDragReleaseProbe? Probe { get; init; }

        internal Input WithConflict() =>
            this with
            {
                Qualification = Qualification with { Conflicted = true },
            };

        internal Input WithBefore(WindowState before) =>
            this with
            {
                Identity = Identity with
                {
                    Observation = Identity.Observation with { State = before },
                },
            };

        internal Input AsDrag(MoveStart observation) =>
            this with
            {
                Identity = Identity with
                {
                    Observation = Identity.Observation with { At = observation.At - At },
                },
                Description = Description with { Origin = "mouse", Route = "caption-drag" },
                Probe = observation.Probe ? new() : null,
            };
    }

    private int generation;
    private long revision,
        identity;
    internal Gesture? Current { get; private set; }

    internal void Reset(int nextGeneration)
    {
        Cancel(Current);
        generation = nextGeneration;
        revision++;
        Current = null;
        Clear();
        Moving.Clear();
    }

    internal Gesture Start(
        TargetSnapshot before,
        string source,
        InputQualification? qualification = null
    )
    {
        Cancel(Current);
        var input = qualification ?? new InputQualification(false, false, true);
        Current = new Gesture(
            checked(++identity),
            revision,
            generation,
            before.Window,
            source,
            before.Observation,
            input.Injected,
            input.Conflicted,
            input.Matched
        );
        if (generation <= 0)
            Current.State = Phase.Cancelled;
        return Current;
    }

    internal Gesture StartKeySeries(TargetSnapshot before) =>
        OwnsKeyStart(before) ? Current! : Start(before, "key");

    private bool OwnsKeyStart(TargetSnapshot before) =>
        Live(Current)
        && Current!.Source == "key"
        && Current.Window == before.Window
        && Current.Start == before.Observation;

    internal Input Begin(
        TargetSnapshot before,
        InputQualification qualification,
        InputDescription description,
        bool continueSeries = false
    )
    {
        var gesture =
            continueSeries && OwnsSeries(before)
                ? Current!
                : Start(before, description.Origin == "key" ? "key" : "caption", qualification);
        gesture.Route = description.Route;
        return new Input(new(gesture, before.Observation), description, qualification);
    }

    private bool OwnsSeries(TargetSnapshot before) =>
        Live(Current)
        && Current!.Window == before.Window
        && Current.Start.State.Process == before.Observation.State.Process;

    internal bool IsCloseInput(long at) =>
        Current is { Route: "close-button" or "alt-f4" } current
        && IsCurrent(current)
        && current.State is Phase.Observing or Phase.AwaitingResult or Phase.Completed
        && at - current.Start.At is >= 0 and <= 1000;

    internal bool IsCurrent(Gesture? value) =>
        value is not null
        && ReferenceEquals(value, Current)
        && value.Revision == revision
        && value.Generation == generation
        && generation > 0;

    private bool Live(Gesture? value) =>
        IsCurrent(value) && value!.State is Phase.Observing or Phase.AwaitingResult;

    internal bool AwaitResult(Gesture? value, long? releasedAt = null)
    {
        if (!Live(value))
            return false;
        value!.State = Phase.AwaitingResult;
        value.ReleasedAt ??= releasedAt;
        return true;
    }

    internal bool Complete(Gesture? value, TargetSnapshot after)
    {
        if (!Live(value) || !MatchesCompletion(value!, after))
            return false;
        value!.End = after.Observation;
        value.State = Phase.Completed;
        return true;
    }

    private static bool MatchesCompletion(Gesture value, TargetSnapshot after) =>
        value.ResultWindow == after.Window
        && value.ResultIdentity.Process == after.Observation.State.Process
        && after.Observation.At >= value.Start.At;

    // Switching observes a different target without replacing the physical input identity.
    // Only switch adapters call this with eligible foreground facts, before completion.
    internal bool ObserveSwitchTarget(Gesture value, TargetSnapshot current)
    {
        if (!Live(value) || !ValidSwitchObservation(current, value.Start))
            return false;
        value.ObservedSwitchTarget = current;
        return true;
    }

    private static bool ValidSwitchObservation(TargetSnapshot current, Snapshot start) =>
        current.Window != 0
        && current.Observation.State.Process != 0
        && current.Observation.At >= start.At;

    internal bool Cancel(Gesture? value)
    {
        if (!Live(value))
            return false;
        value!.State = Phase.Cancelled;
        return true;
    }

    // Deadline selection remains with each policy, especially W11 DESTROY and W12 UIA.
    internal bool Expire(Gesture? value, long now, long deadline)
    {
        if (!Live(value) || now <= deadline)
            return false;
        value!.State = Phase.Expired;
        return true;
    }

    internal void Foreground(nint window)
    {
        if (Live(Current))
            Current!.Foreground = window;
        if (Press?.Window != window)
            Press = null;
        if (Maximize?.Window != window)
        {
            Cancel(Maximize?.Gesture);
            Maximize = null;
        }
        if (Pending is { Route: "win-shift-left" or "win-shift-right" } && Pending.Window != window)
        {
            Cancel(Pending.Gesture);
            Pending = null;
        }
        if (Drags.Keys.Any(target => target != window))
        {
            Cancel(Current);
            Drags.Clear();
            Release = null;
        }
    }

    internal void RetireUnreferenced(bool retainedByPolicy = false)
    {
        var gesture = Current;
        if (retainedByPolicy || !Live(gesture))
            return;
        if (!HasPolicyReference(gesture!))
            Cancel(gesture);
    }

    private bool HasPolicyReference(Gesture gesture) =>
        Pending?.Gesture == gesture
        || Press?.Gesture == gesture
        || Maximize?.Gesture == gesture
        || HasDrag(gesture);

    private bool HasDrag(Gesture gesture) => Drags.Values.Any(drag => drag.Gesture == gesture);

    internal void AbandonPress()
    {
        var press = Press;
        Press = null;
        if (press is null || Pending?.Gesture == press.Gesture)
            return;
        if (!HasDrag(press.Gesture))
            Cancel(press.Gesture);
    }

    internal readonly record struct MoveStart(nint Window, long At, bool Probe);

    internal void MoveStarted(MoveStart observation)
    {
        Release = null;
        Moving.Add(observation.Window);
        Maximize = null;
        if (Press is { } press && RecentPress(press, observation))
            Drags[observation.Window] = press.AsDrag(observation);
        Press = null;
        // Compatibility conflict applies to the pending state candidate during a move.
        if (Pending?.Window == observation.Window)
            Pending = Pending.WithConflict();
    }

    private static bool RecentPress(Input press, MoveStart observation) =>
        press.Window == observation.Window && observation.At - press.At is >= 0 and <= 1000;

    internal void Clear()
    {
        Cancel(Current);
        Pending = Press = Maximize = null;
        Drags.Clear();
        Release = null;
    }

    // Detach policy references without changing the saved terminal facts.
    internal void Forget(nint window, bool preserveGesture = false)
    {
        if (!preserveGesture && Current?.Window == window)
            Cancel(Current);
        if (Press?.Window == window)
            Press = null;
        if (Maximize?.Window == window)
            Maximize = null;
        Moving.Remove(window);
        Drags.Remove(window);
        if (Pending?.Window == window)
            Pending = null;
    }

    internal readonly HashSet<nint> Moving = new();
    internal readonly Dictionary<nint, Input> Drags = new();
    internal (MonitorBounds Monitor, MonitorBounds Work, Point Point)? Release;
    internal Input? Pending;
    internal Input? Press;
    internal Input? Maximize;
}
