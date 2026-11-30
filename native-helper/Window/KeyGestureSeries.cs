using static NativeMethods;

namespace ShortcutExpert.Detection
{
    internal sealed partial class KeyGestureSeries(GestureManager? gestures = null)
    {
        private GestureManager.Gesture? gesture;

        private sealed record Series(
            nint Window,
            WindowState Before,
            int Transaction,
            long Started,
            long Last,
            string? Horizontal,
            string? Vertical,
            WindowState LastBefore,
            uint? LastKey = null,
            uint UnobservedDirections = 0,
            uint RepeatedDirections = 0
        );

        // Neutral input/geometry facts, shared with W03/W07 and the retained W06 policy.
        internal sealed record TerminalFacts(
            WindowState Before,
            WindowState After,
            string? Horizontal,
            string? Vertical,
            long Age
        );

        internal GestureManager.Input? Input =>
            series is { } s && gesture is { } g
                ? new(
                    g,
                    s.Before,
                    "key",
                    "win-held-arrows",
                    s.Started,
                    false,
                    false,
                    true,
                    s.Transaction
                )
                : null;

        internal TerminalFacts? Terminal(OperationObservation observation) =>
            !WinHeld && series is { } s && Valid(s, observation)
                ? new(
                    s.Before,
                    observation.After!,
                    s.Horizontal,
                    s.Vertical,
                    observation.At - s.Started
                )
                : null;

        // A read immediately after release can still be the pre-input snapshot.
        // Wait for a terminal state/placement change, never infer it from a key alone.
        internal bool ResultObserved(WindowState after)
        {
            if (series is not { } s || SameResultSnapshot(s.LastBefore, after))
                return false;
            if (after.Show == SW_SHOWMAXIMIZED)
                return s.LastKey == VK_UP;
            if (after.Show is SW_SHOWMINIMIZED or SW_MINIMIZE or SW_SHOWMINNOACTIVE)
                return s.LastKey == VK_DOWN;
            return DirectionalResultObserved(s, PlacementGeometry.Shape(after));
        }

        private static bool SameResultSnapshot(WindowState a, WindowState b) =>
            a.Show == b.Show
            && a.Arranged == b.Arranged
            && a.Monitor == b.Monitor
            && SameResultShape(a, b);

        private static bool SameResultShape(WindowState a, WindowState b)
        {
            var first = PlacementGeometry.Shape(a);
            var second = PlacementGeometry.Shape(b);
            return first is not null && second is not null ? first == second : a.Frame == b.Frame;
        }

        // Bounded direction categories, not an input sequence. Repeated physical
        // directions without an observed state advance cannot claim an old quarter.
        private static uint DirectionBit(uint key) =>
            key switch
            {
                VK_LEFT => 1,
                VK_RIGHT => 2,
                VK_UP => 4,
                VK_DOWN => 8,
                _ => 0,
            };

        private static Series TrackResultCorrelation(Series previous, KeyPressEvent press)
        {
            bool unchanged = SameResultSnapshot(previous.LastBefore, press.Before!);
            uint seen = unchanged ? previous.UnobservedDirections : 0;
            uint repeated = unchanged ? previous.RepeatedDirections : 0;
            uint bit = DirectionBit(press.Key);
            return previous with
            {
                LastKey = press.Key,
                UnobservedDirections = seen | bit,
                RepeatedDirections = repeated | (seen & bit),
            };
        }

        private static bool LastDirectionRepeated(Series s) =>
            s.LastKey is { } key && (s.RepeatedDirections & DirectionBit(key)) != 0;

        private static bool DirectionalResultObserved(Series s, string? shape)
        {
            if (shape is null || !MatchesHorizontal(s, shape))
                return false;
            if (shape.EndsWith("-half"))
                return s.Vertical is null; // retained W06 behavior
            return !LastDirectionRepeated(s)
                && s.Vertical is not null
                && shape.EndsWith("-" + s.Vertical);
        }

        private static bool MatchesHorizontal(Series s, string shape) =>
            s.Horizontal is not null && shape.StartsWith(s.Horizontal + "-");

        internal nint? PendingResultTarget(long now)
        {
            if (WinHeld || series is not { } s)
                return null;
            if (!WithinDeadline(s, now))
            {
                Cancel();
                return null;
            }
            return s.Window;
        }

        private Series? series;
        private bool cancelled;
        private readonly HashSet<uint> held = new();
        internal bool WinHeld => held.Contains(VK_LWIN) || held.Contains(VK_RWIN);
        internal bool Cancelled => cancelled;

        internal bool Owns(nint window) => series?.Window == window;

        internal void Cancel()
        {
            gestures?.Cancel(gesture);
            if (series is not null)
                cancelled = true;
            series = null;
        }

        internal void Reset()
        {
            gestures?.Cancel(gesture);
            gesture = null;
            series = null;
            cancelled = false;
            held.Clear();
        }

        internal void Foreground(nint window)
        {
            if (series?.Window != window)
                Cancel();
        }

        internal void Forget(nint window)
        {
            if (Owns(window))
                Cancel();
        }

        internal void Released(KeySequenceRelease release)
        {
            held.Remove(release.Key);
            if (!WinHeld)
                gestures?.AwaitResult(gesture, release.At);
        }

        internal bool Key(KeyPressEvent press, bool modified, Func<int> transaction)
        {
            bool injected = IsInjected(press);
            if (IsPhysicalWindowsKey(press, injected))
            {
                HoldWindowsKey(press.Key);
                return false;
            }
            return TrackArrow(press, modified, injected, transaction);
        }

        private static bool IsInjected(KeyPressEvent press) =>
            (press.Flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;

        private static bool IsPhysicalWindowsKey(KeyPressEvent press, bool injected) =>
            !injected && press.Key is VK_LWIN or VK_RWIN;

        private void HoldWindowsKey(uint key)
        {
            if (!WinHeld && series is null)
                cancelled = false;
            held.Add(key);
        }

        private bool TrackArrow(
            KeyPressEvent press,
            bool modified,
            bool injected,
            Func<int> transaction
        )
        {
            bool arrow = DirectionBit(press.Key) != 0;
            bool active = series is not null;
            if (IgnoreAfterCancellation(press, arrow))
                return true;
            if (!IsEligibleArrow(press, arrow, modified, injected))
                return CancelForInput(press, active && arrow);
            if (!held.Add(press.Key))
                return active; // repeat cannot extend a transaction or its deadline
            return AdvanceSeries(press, transaction);
        }

        private bool IgnoreAfterCancellation(KeyPressEvent press, bool arrow) =>
            cancelled && arrow && press.Win;

        private static bool IsEligibleArrow(
            KeyPressEvent press,
            bool arrow,
            bool modified,
            bool injected
        ) => arrow && press.Win && !modified && !injected && press.Before is { HasCaption: true };

        private bool CancelForInput(KeyPressEvent press, bool consumed)
        {
            Cancel();
            if (press is { Win: true, Key: VK_LEFT or VK_RIGHT })
                cancelled = true;
            return consumed;
        }

        private bool AdvanceSeries(KeyPressEvent press, Func<int> transaction)
        {
            if (series is { } current && !CanContinue(current, press))
            {
                Cancel();
                return true;
            }
            series ??= StartSeries(press, transaction);
            if (series is null)
                return cancelled;
            series = UpdateDirections(TrackResultCorrelation(series, press), press);
            return true;
        }

        private static bool CanContinue(Series current, KeyPressEvent press) =>
            current.Window == press.Target
            && PlacementGeometry.Compatible(current.Before, press.Before!)
            && current.Before.Monitor == press.Before!.Monitor
            && press.At - current.Started is >= 0 and <= 15000;

        private Series? StartSeries(KeyPressEvent press, Func<int> transaction)
        {
            var before = press.Before!;
            string? initial = PlacementGeometry.Shape(before);
            if (initial is null && !IsHorizontal(press))
                return null;
            if (!ValidInitialState(before, initial))
            {
                cancelled = true;
                return null;
            }
            gesture = gestures?.StartKeySeries(press.Target, before, press.At);
            return new(
                press.Target,
                before,
                transaction(),
                press.At,
                press.At,
                initial?.Split('-')[0],
                null,
                before
            );
        }

        private static bool IsHorizontal(KeyPressEvent press) => press.Key is VK_LEFT or VK_RIGHT;

        private static bool ValidInitialState(WindowState before, string? initial) =>
            before.Arranged is not null
            && (before.Arranged != true || initial is not null)
            && before.Monitor is not null
            && before.DisplayLayout is not null
            && before.Show is (SW_SHOWNORMAL or SW_SHOWMAXIMIZED);

        private static Series UpdateDirections(Series current, KeyPressEvent press) =>
            current with
            {
                Last = press.At,
                LastBefore = press.Before!,
                Horizontal = press.Key switch
                {
                    VK_LEFT => "left",
                    VK_RIGHT => "right",
                    _ => current.Horizontal,
                },
                Vertical = press.Key switch
                {
                    VK_UP => "top",
                    VK_DOWN => "bottom",
                    _ => current.Vertical,
                },
            };

        private static bool Valid(Series pending, OperationObservation observation) =>
            !observation.Injected
            && pending.Window == observation.Target
            && observation.After is { } after
            && CompatibleResult(pending.Before, after)
            && WithinDeadline(pending, observation.At);

        private static bool CompatibleResult(WindowState before, WindowState after) =>
            PlacementGeometry.Compatible(before, after)
            && before.Monitor == after.Monitor
            && before.Work == after.Work
            && before.Dpi == after.Dpi;

        private static bool WithinDeadline(Series pending, long at) =>
            at - pending.Started is >= 0 and <= 15000 && at - pending.Last is >= 0 and <= 1000;

        private Series? RetireSeries(OperationObservation observation)
        {
            var pending = series;
            series = null;
            cancelled = false;
            if (pending is null || !Valid(pending, observation))
            {
                if (pending is not null && observation.At - pending.Started > 15000)
                    gestures?.Expire(gesture, observation.At, pending.Started + 15000);
                else
                    gestures?.Cancel(gesture);
                return null;
            }
            gestures?.Complete(gesture, observation.Target, observation.After!, observation.At);
            return pending;
        }

        internal void Retire(OperationObservation observation) => RetireSeries(observation);
    }
}
