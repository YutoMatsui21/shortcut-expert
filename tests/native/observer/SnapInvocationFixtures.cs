using static NativeMethods;

namespace ShortcutExpert.Tests;

internal static partial class Program
{
    [System.Runtime.InteropServices.LibraryImport(Library)]
    private static partial void FixturePointer(int x, int y);

    [System.Runtime.InteropServices.LibraryImport(Library)]
    private static partial void FixtureSnapStyle(int enabled);

    [System.Runtime.InteropServices.LibraryImport(Library)]
    private static partial void FixtureThreadLookupFails(int fails);

    private static void SnapInvocationFixtures()
    {
        FixtureState(SW_SHOWNORMAL, 0);
        FixtureTargets(Root, Root, Root);
        FixtureHit(ClientHit, HTCAPTION, 0, 0);
        FixtureSnapStyle(1);
        try
        {
            SnapKeyboardEvidence();
            SnapHoverEvidence();
            SnapUnverifiedHover();
        }
        finally
        {
            FixtureSnapStyle(0);
            FixturePointer(10, 10);
            FixtureTargets(Root, Root, Root);
            FixtureThreadLookupFails(0);
        }
    }

    private static void SnapKeyboardEvidence()
    {
        List<string> routes = [];
        var sink = RecordingSnapRoutes(routes);
        long clock = 100;
        var settings = new SnapSettings(true, true);
        using var snap = new SnapInvocationObserver(sink, () => 1, () => clock, () => settings);
        snap.Start(3);
        // An unavailable thread ID invalidates the target even if a PID was written.
        FixtureThreadLookupFails(1);
        PressWinZ(snap);
        snap.Sample();
        Equal(0, routes.Count);
        FixtureThreadLookupFails(0);

        PressWinZ(snap);
        settings = new SnapSettings(false, false);
        snap.Sample();
        Equal(0, routes.Count);
        settings = new SnapSettings(true, true);
        snap.Sample();

        PressWinZ(snap);
        FixtureProcess(uint.MaxValue - 1);
        snap.Sample();
        Equal(0, routes.Count);
        FixtureProcess(0);

        PressWinZ(snap);
        clock += 50;
        snap.Sample();
        Equal("win-z", routes.Single());
    }

    private static void SnapHoverEvidence()
    {
        List<string> routes = [];
        long clock = 0;
        using var snap = new SnapInvocationObserver(
            RecordingSnapRoutes(routes),
            () => 1,
            () => clock,
            () => new SnapSettings(true, true)
        );
        snap.Start(3);
        FixturePointer(740, 10);

        snap.Mouse(MouseMove, LLMHF_INJECTED);
        SampleDwell(snap, ref clock);
        Equal(0, routes.Count);
        snap.Mouse(MouseMove, 0);
        SampleDwell(snap, ref clock);
        Equal("max-button-hover", routes.Single());
        SampleDwell(snap, ref clock);
        Equal(1, routes.Count);
        ExitAndReenterSnapButton(snap, ref clock);
        Equal(2, routes.Count);
    }

    private static void ExitAndReenterSnapButton(SnapInvocationObserver snap, ref long clock)
    {
        // Leaving the maximize rectangle allows another dwell to be measured.
        FixturePointer(10, 10);
        snap.Sample();
        FixtureTargets(Root, Root, Root);
        FixtureHit(ClientHit, HTCAPTION, 1, 0);
        snap.Sample();
        FixtureHit(ClientHit, HTCAPTION, 0, 0);
        FixturePointer(740, 10);
        SampleDwell(snap, ref clock);
    }

    private static void SnapUnverifiedHover()
    {
        List<string> routes = [];
        long clock = 0;
        var on = new SnapSettings(true, true);
        var reads = 0;
        using var snap = new SnapInvocationObserver(
            RecordingSnapRoutes(routes),
            () => 1,
            () => clock,
            () => ++reads % 2 == 0 ? on : new SnapSettings(true, null)
        );
        snap.Start(3);
        snap.Mouse(MouseMove, 0);
        FixturePointer(740, 10);
        SampleDwell(snap, ref clock);
        Equal(0, routes.Count);

        FixtureTargets(Root, GetShellWindow(), GetShellWindow());
        snap.Sample();
        FixtureTargets(Root, Other, Other);
        FixtureSnapStyle(0);
        snap.Sample();
        Equal(0, routes.Count);
    }

    private static CandidateSink RecordingSnapRoutes(List<string> routes)
    {
        var sink = new CandidateSink(value => routes.Add(((CandidateEnvelope)value).route));
        sink.Start(3, 2);
        return sink;
    }

    private static void PressWinZ(SnapInvocationObserver snap)
    {
        snap.Key(VK_LWIN, true, 0);
        snap.Key(0x5a, true, 0);
        snap.Key(0x5a, false, 0);
        snap.Key(VK_LWIN, false, 0);
    }

    private static void SampleDwell(SnapInvocationObserver snap, ref long clock)
    {
        for (int sample = 0; sample < 6; sample++)
        {
            snap.Sample();
            clock += 100;
        }
    }

    private static void SwitchProcessLookupFailure()
    {
        FixtureThreadLookupFails(1);
        try
        {
            var reasons = new List<WindowDiagnosticReason>();
            Equal(null, WindowSwitchObserver.Read(Root, reasons.Add));
            Equal(WindowDiagnosticReason.W01ReadProcessRejected, reasons.Single());
        }
        finally
        {
            FixtureThreadLookupFails(0);
        }
    }
}
