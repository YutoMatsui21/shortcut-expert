using ShortcutExpert.Detection;
using static NativeMethods;

internal static partial class Program
{
    private sealed class IndependentRouterFixture
    {
        internal readonly DetectionSession Session = new();
        internal readonly CandidateTracker Tracker;
        internal readonly DetectionRouter Router = new();
        internal readonly List<object> Output = new();
        internal readonly CandidateSink Sink;

        internal IndependentRouterFixture(bool independent = true)
        {
            Session.Start(1);
            Tracker = new(Session);
            Tracker.Reset(1);
            Sink = new(Output.Add);
            Sink.Start(1, 2);
            Router.Reset(1);
            Tracker.IndependentResults = independent;
            if (independent)
                new WindowResultPipeline(Session, Sink).Register(
                    Router,
                    Tracker,
                    date: () => "2026-11-15"
                );
            else
                new LegacyTrackerEventAdapter(Tracker, Sink).Register(Router);
        }

        internal readonly record struct KeyPressOptions(
            bool Shift = false,
            uint Flags = 0,
            nint? Target = null
        );

        internal void Press(
            WindowState? before,
            uint key,
            long at,
            KeyPressOptions options = default
        ) =>
            Router.Dispatch(
                new KeyPressEvent(
                    1,
                    options.Target ?? 11,
                    at,
                    before,
                    key,
                    true,
                    false,
                    options.Flags,
                    options.Shift
                )
            );

        internal void Release(uint key, long at) =>
            Router.Dispatch(new KeyReleaseEvent(1, at, key));

        internal void State(WindowState after, long at, nint target = 11, nint foreground = 11) =>
            Router.Dispatch(
                new StateObservedEvent(
                    1,
                    target,
                    at,
                    Tracker.Gestures.Current?.Start.State,
                    after,
                    foreground,
                    "2026-11-15",
                    after.Monitor
                )
            );

        internal void Result(WindowState after, long at, bool injected = false) =>
            Router.Dispatch(new KeyResultEvent(1, 11, at, after, injected, "2026-11-15"));
    }

    private static WindowState IndependentNormal() =>
        normal with
        {
            Monitor = new(0, 0, 1920, 1080),
            Work = new(0, 0, 1920, 1040),
            Dpi = 96,
            DisplayLayout = "pair",
            HorizontalPair = true,
            TwoDisplayPair = true,
        };
}
