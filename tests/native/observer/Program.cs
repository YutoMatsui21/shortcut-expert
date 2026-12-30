using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using ShortcutExpert.Detection;
using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Tests;

internal static partial class Program
{
    private const nint Root = 101,
        Child = 102,
        Other = 103,
        Forwarded = 73;
    private const uint DefaultProcessId = uint.MaxValue;
    private const int WindowObject = 0,
        Self = 0;
    private const int ClientHit = 1;
    private const nint MouseMove = 0x200,
        KeyUp = 0x101;
    private const string Library = "observer-win32";

    [LibraryImport(Library)]
    private static partial void FixtureTargets(nint foreground, nint logical, nint physical);

    [LibraryImport(Library)]
    private static partial void FixtureProcess(uint pid);

    [LibraryImport(Library)]
    private static partial void FixtureHit(int root, int child, int titleFails, int reparent);

    [LibraryImport(Library)]
    private static partial void FixtureState(uint show, int win);

    [LibraryImport(Library)]
    private static partial nint FixtureMouse(int code, nint message, uint flags);

    [LibraryImport(Library)]
    private static partial nint FixtureMouseAt(int code, nint message, uint flags, int x, int y);

    [LibraryImport(Library)]
    private static partial void FixtureRootDestroyed(int destroyed);

    [LibraryImport(Library)]
    private static partial void FixtureRootHidden(int hidden);

    [LibraryImport(Library)]
    private static partial void FixtureOtherBorderless(int enabled);

    [LibraryImport(Library)]
    private static partial void FixtureOwnedWindow(OwnedWindowScenario scenario);

    [LibraryImport(Library)]
    private static partial void FixtureTitleButtons(int enabled);

    [LibraryImport(Library)]
    private static partial nint FixtureKey(int code, nint message, uint key, uint flags);

    [LibraryImport(Library)]
    private static partial void FixtureEvent(uint kind, nint window, int obj, int child);

    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--fixture-process"])
        {
            Console.ReadLine();
            return;
        }
        if (args is ["--desktop-group-fixture"])
        {
            ShellLinkFixtures.CheckUnregisteredDesktopWindow();
            return;
        }
        RunDesktopGroupFixture();
        ShellLinkFixtures.Run();
        nint library = NativeLibrary.Load(Path.GetFullPath(args.Single()));
        // All P/Invokes made by the production code linked into this test assembly
        // resolve against the fixture. There is no fallback to the desktop APIs.
        NativeLibrary.SetDllImportResolver(typeof(Program).Assembly, (_, _, _) => library);
        CaptionHitResolution();
        MouseEvents();
        KeyAndWindowEvents();
        InjectedInputCounters();
        CloseWindowEvents();
        AccessibleCloseWindowEvents();
        AccessibleCloseEvidence();
        AccessibleClosePollingInterval();
        InactiveCaptionCancellation();
        SnapInvocationFixtures();
        SwitchProcessLookupFailure();
        TaskbarUiaFixtures();
        StandardAppLaunchFixtures();
        ShellLinkFixtures.RunNativeMenu();
        ShellInspectionFixtures.Run();
        Console.WriteLine("Observer fixtures passed.");
    }

    private static void RunDesktopGroupFixture()
    {
        // A separate process keeps real Win32 P/Invoke bindings out of the native fake.
        string executable = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
        using var process =
            Process.Start(
                new ProcessStartInfo(executable, "--desktop-group-fixture")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                }
            ) ?? throw new InvalidOperationException("Desktop group fixture did not start.");
        if (!process.WaitForExit(10000))
        {
            process.Kill();
            throw new InvalidOperationException("Desktop group fixture timed out.");
        }
        Equal(0, process.ExitCode);
    }

    private static void AccessibleCloseWindowEvents()
    {
        AssertAccessibleClose(true, false, true);
        AssertAccessibleClose(false, false, false);
        AssertAccessibleClose(true, true, false);
    }

    private static void AccessibleCloseEvidence()
    {
        Equal(true, WindowCloseButtonInspection.NamesClose("closeButton", "閉じる"));
        Equal(false, WindowCloseButtonInspection.NamesClose("closeTab", "Close"));
        Equal(false, WindowCloseButtonInspection.NamesClose("closeButton", "Update and restart"));
        Equal(
            true,
            WindowCloseButtonInspection.IsContent(System.Windows.Automation.ControlType.TabItem)
        );
        Equal(
            true,
            WindowCloseButtonInspection.IsContent(System.Windows.Automation.ControlType.Document)
        );
        Equal(
            false,
            WindowCloseButtonInspection.IsContent(System.Windows.Automation.ControlType.Pane)
        );

        var target = new CloseWindow(Root, 2, 3, null);
        var sample = new WindowCloseButtonSample(target, new() { X = 780, Y = 10 }, new(), 96, 1);
        using var lookup = new WindowCloseButtonLookup(_ => Task.FromResult(true));
        lookup.Observe(sample, 100);
        Equal(true, lookup.Confirmed(sample, 150));
        Equal(false, lookup.Confirmed(sample with { Layout = 2 }, 150));
        Equal(false, lookup.Confirmed(sample with { Dpi = 144 }, 150));
        Equal(false, lookup.Confirmed(sample, 551));

        var reply = new TaskCompletionSource<bool>();
        using var pending = new WindowCloseButtonLookup(_ => reply.Task);
        pending.Observe(sample, 100);
        pending.InvalidateWindow(Root);
        reply.SetResult(true);
        Equal(false, pending.Confirmed(sample, 150));
    }

    private static void AccessibleClosePollingInterval()
    {
        var target = new CloseWindow(Root, 2, 3, null);
        var sample = new WindowCloseButtonSample(target, new() { X = 780, Y = 10 }, new(), 96, 1);
        var moved = sample with
        {
            Point = new() { X = 781, Y = 10 },
        };
        int queries = 0;
        using var lookup = new WindowCloseButtonLookup(_ =>
        {
            queries++;
            return Task.FromResult(true);
        });
        lookup.Observe(sample, 100);
        Equal(true, lookup.Confirmed(sample, 100));
        lookup.PointerMoved(moved.Point);
        Equal(false, lookup.IsDue(149));
        lookup.Observe(moved, 149);
        Equal(1, queries);
        Equal(true, lookup.IsDue(250));
        lookup.Observe(moved, 250);
        Equal(2, queries);
    }

    private static void AssertAccessibleClose(bool button, bool moved, bool expected)
    {
        var candidates = new List<object>();
        using var observer = new Observer(
            candidates.Add,
            inspectCloseButton: _ => Task.FromResult(button)
        );
        FixtureTargets(Root, Root, Root);
        FixtureState(SW_SHOWNORMAL, 0);
        FixtureHit(ClientHit, ClientHit, 0, 0);
        FixtureTitleButtons(0);
        FixturePointer(780, 10);
        try
        {
            observer.Start(1);
            ProbeCloseButton(observer);
            ProbeCloseButton(observer);
            Equal(Forwarded, FixtureMouseAt(0, WM_LBUTTONDOWN, 0, 780, 10));
            if (moved)
                Equal(Forwarded, FixtureMouseAt(0, MouseMove, 0, 790, 10));
            Equal(Forwarded, FixtureMouseAt(0, WM_LBUTTONUP, 0, 780, 10));
            Equal(0, candidates.Count);
            FixtureRootDestroyed(1);
            FixtureEvent(EVENT_OBJECT_DESTROY, Root, WindowObject, Self);
            Equal(expected ? 1 : 0, candidates.Count);
        }
        finally
        {
            FixtureRootDestroyed(0);
            FixtureTitleButtons(1);
            FixturePointer(10, 10);
            FixtureHit(HTCLOSE, HTCLOSE, 0, 0);
        }
    }

    private static void ProbeCloseButton(Observer observer)
    {
        var closing = typeof(Observer)
            .GetField("closing", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(observer);
        typeof(WindowCloseObserver)
            .GetMethod("ProbeCloseButton", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(closing, null);
    }

    private static void CloseWindowEvents()
    {
        AssertCloseWindowEvents(new(IndependentCloseRoute.CloseButton));
        AssertCloseWindowEvents(new(IndependentCloseRoute.AltF4));
        AssertCloseWindowEvents(new(IndependentCloseRoute.CloseButton) { Hidden = true });
        AssertCloseWindowEvents(new(IndependentCloseRoute.AltF4) { Hidden = true });
        AssertCloseWindowEvents(
            new(IndependentCloseRoute.CloseButton) { TitleReadFailsOnPress = true }
        );
        AssertCloseWindowEvents(
            new(IndependentCloseRoute.CloseButton)
            {
                TitleReadFailsOnPress = true,
                PressHit = ClientHit,
                Expected = false,
            }
        );
    }

    private sealed record CloseScenario(IndependentCloseRoute Route)
    {
        internal bool TitleReadFailsOnPress { get; init; }
        internal int PressHit { get; init; } = HTCLOSE;
        internal bool Expected { get; init; } = true;
        internal bool Hidden { get; init; }
    }

    private static void AssertCloseWindowEvents(CloseScenario scenario)
    {
        var candidates = new List<object>();
        var reasons = new List<CloseReason>();
        using var observer = new Observer(candidates.Add, closeDiagnostic: reasons.Add);
        FixtureTargets(Root, Root, Root);
        FixtureState(SW_SHOWNORMAL, 0);
        FixtureHit(scenario.PressHit, HTCLOSE, scenario.TitleReadFailsOnPress ? 1 : 0, 0);
        observer.Start(1);
        if (scenario.Route == IndependentCloseRoute.CloseButton)
        {
            Equal(Forwarded, FixtureMouseAt(0, WM_LBUTTONDOWN, 0, 780, 10));
            FixtureHit(HTCLOSE, HTCLOSE, 0, 0);
            Equal(Forwarded, FixtureMouseAt(0, WM_LBUTTONUP, 0, 780, 10));
        }
        else
        {
            Equal(Forwarded, FixtureKey(0, WM_SYSKEYDOWN, VK_LMENU, 0));
            Equal(Forwarded, FixtureKey(0, WM_SYSKEYDOWN, VK_F4, 0));
        }
        FixtureTargets(Other, Other, Other);
        FixtureRootHidden(scenario.Hidden ? 1 : 0);
        FixtureEvent(EVENT_OBJECT_HIDE, Root, WindowObject, Self);
        FixtureEvent(EVENT_SYSTEM_FOREGROUND, Other, WindowObject, Self);
        Equal(scenario.Hidden ? 1 : 0, candidates.Count);

        FixtureRootDestroyed(1);
        try
        {
            FixtureEvent(EVENT_OBJECT_DESTROY, Root, WindowObject, 1);
            Equal(scenario.Hidden ? 1 : 0, candidates.Count);
            FixtureEvent(EVENT_OBJECT_DESTROY, Root, WindowObject, Self);
            FixtureEvent(EVENT_OBJECT_DESTROY, Root, WindowObject, Self);
            if (!scenario.Expected)
            {
                Equal(0, candidates.Count);
                return;
            }
            if (candidates.Count != 1)
                throw new InvalidOperationException(
                    $"Close {scenario.Route}: {string.Join(", ", reasons)}."
                );
            var candidate = (CandidateEnvelope)candidates.Single();
            var proof = (IndependentCloseProof)
                ((IndependentResultsEvidence)candidate.evidence).results.Single();
            Equal(scenario.Route, proof.route);
            Equal(!scenario.Hidden, proof.destroyed);
            Equal(scenario.Hidden, proof.hidden);
        }
        finally
        {
            FixtureRootDestroyed(0);
            FixtureRootHidden(0);
        }
    }

    private static void CaptionHitResolution()
    {
        var reasons = new List<WindowDiagnosticReason>();
        var test = new CaptionHitTest(reasons.Add);
        var point = new Point { X = 10, Y = 10 };
        FixtureTargets(Root, Root, Child);
        FixtureHit(1, HTCAPTION, 0, 0);
        Equal(HTCAPTION, test.Read(Root, DefaultProcessId, point));
        Noted(reasons, WindowDiagnosticReason.ChildCaption, WindowDiagnosticReason.FinalCaption);
        FixtureHit(1, HTCAPTION, 0, 1);
        Equal(1, test.Read(Root, DefaultProcessId, point));
        Noted(reasons, WindowDiagnosticReason.HitChildUnmatched, WindowDiagnosticReason.FinalOther);
        FixtureHit(HTMAXBUTTON, HTCAPTION, 0, 0);
        Equal(HTMAXBUTTON, test.Read(Root, DefaultProcessId, new Point { X = 740, Y = 10 }));
        Noted(reasons, WindowDiagnosticReason.RawMaxButton, WindowDiagnosticReason.FinalButton);
        FixtureHit(1, -1, 0, 0);
        Equal(1, test.Read(Root, DefaultProcessId, point));
        Noted(reasons, WindowDiagnosticReason.ChildHitFailed);
        FixtureHit(1, HTCAPTION, 1, 0);
        Equal(1, test.Read(Root, DefaultProcessId, point));
        Noted(reasons, WindowDiagnosticReason.TitleReadFail);
        FixtureTargets(Root, Root, Root);
        Equal(1, test.Read(Root, DefaultProcessId, point));
        Noted(reasons, WindowDiagnosticReason.HitRoot);
        FixtureTargets(Root, Root, 0);
        Equal(1, test.Read(Root, DefaultProcessId, point));
        Noted(reasons, WindowDiagnosticReason.HitChildUnmatched);
    }

    private static void MouseEvents()
    {
        var reasons = new List<WindowDiagnosticReason>();
        var candidates = new List<object>();
        using var observer = new Observer(candidates.Add, windowDiagnostic: reasons.Add);
        FixtureTargets(Root, 0, Root);
        FixtureHit(HTCAPTION, HTCAPTION, 0, 0);
        observer.Start(1);
        Equal(true, observer.Active);
        Equal(Forwarded, FixtureMouse(-1, WM_LBUTTONDOWN, 0));
        Equal(0, reasons.Count);
        Equal(Forwarded, FixtureMouse(0, WM_LBUTTONDOWN, 0));
        Noted(reasons, WindowDiagnosticReason.TargetMissing);
        FixtureTargets(Root, Root, Root);
        Equal(Forwarded, FixtureMouse(0, WM_LBUTTONDOWN, 0));
        Noted(reasons, WindowDiagnosticReason.RawCaption, WindowDiagnosticReason.FinalCaption);
        Equal(Forwarded, FixtureMouse(0, MouseMove, 0));
        FixtureEvent(EVENT_SYSTEM_MOVESIZESTART, Root, WindowObject, Self);
        Equal(Forwarded, FixtureMouse(0, WM_LBUTTONUP, 0));
        FixtureEvent(EVENT_SYSTEM_MOVESIZEEND, Root, WindowObject, Self);
        Noted(
            reasons,
            WindowDiagnosticReason.MoveStart,
            WindowDiagnosticReason.MouseUp,
            WindowDiagnosticReason.MoveEnd
        );
        Equal(Forwarded, FixtureMouse(0, WM_RBUTTONDOWN, 0));

        FixtureTargets(Other, Root, Root);
        FixtureHit(ClientHit, HTCAPTION, 0, 0);
        Equal(Forwarded, FixtureMouse(0, WM_LBUTTONDOWN, LLMHF_INJECTED));
        Noted(reasons, WindowDiagnosticReason.CaptionInactivePress);
        Equal(0, candidates.Count);
        observer.Stop();
        Equal(false, observer.Active);
    }

    private static void KeyAndWindowEvents()
    {
        var reasons = new List<WindowDiagnosticReason>();
        var candidates = new List<object>();
        using var observer = new Observer(candidates.Add, windowDiagnostic: reasons.Add);
        FixtureTargets(Root, Root, Root);
        FixtureState(SW_SHOWNORMAL, 0);
        observer.Start(2);
        Equal(Forwarded, FixtureKey(0, WM_KEYDOWN, VK_LWIN, 0));
        FixtureState(SW_SHOWNORMAL, 1);
        Equal(Forwarded, FixtureKey(0, WM_KEYDOWN, 0x31, 0));
        Equal(Forwarded, FixtureKey(0, WM_KEYDOWN, VK_UP, 0));
        FixtureState(SW_SHOWMAXIMIZED, 1);
        PollResults(observer);
        FixtureState(SW_SHOWMAXIMIZED, 0);
        Equal(Forwarded, FixtureKey(0, KeyUp, VK_UP, 0));
        Equal(Forwarded, FixtureKey(0, KeyUp, VK_LWIN, 0));
        Equal(1, candidates.Count);
        Equal(true, System.Text.Json.JsonSerializer.Serialize(candidates[0]).Contains("win-up"));

        FixtureEvent(EVENT_SYSTEM_FOREGROUND, Root, WindowObject, Self);
        FixtureEvent(EVENT_SYSTEM_MINIMIZESTART, Root, WindowObject, Self);
        FixtureEvent(EVENT_OBJECT_DESTROY, Root, WindowObject, 1);
        FixtureEvent(EVENT_OBJECT_DESTROY, Root, WindowObject, Self);
        Equal(Forwarded, FixtureMouse(0, WM_LBUTTONDOWN, 0));
        Noted(reasons, WindowDiagnosticReason.TargetMissing);
        Equal(Forwarded, FixtureKey(0, KeyUp, VK_UP, LLKHF_INJECTED));
        Equal(1, candidates.Count);
    }

    private static void InjectedInputCounters()
    {
        var reasons = new List<WindowDiagnosticReason>();
        var candidates = new List<object>();
        using var observer = new Observer(candidates.Add, windowDiagnostic: reasons.Add);
        FixtureTargets(Root, Root, Root);
        FixtureState(SW_SHOWNORMAL, 0);
        observer.Start(1);
        Equal(Forwarded, FixtureMouse(0, MouseMove, LLMHF_INJECTED));
        Equal(Forwarded, FixtureMouse(0, WM_LBUTTONDOWN, LLMHF_INJECTED));
        Equal(Forwarded, FixtureMouse(0, WM_LBUTTONUP, LLMHF_INJECTED));
        Equal(Forwarded, FixtureKey(0, WM_KEYDOWN, VK_LWIN, LLKHF_INJECTED));
        FixtureState(SW_SHOWNORMAL, 1);
        Equal(Forwarded, FixtureKey(0, WM_KEYDOWN, VK_UP, LLKHF_INJECTED));
        FixtureState(SW_SHOWMAXIMIZED, 1);
        PollResults(observer);
        FixtureState(SW_SHOWMAXIMIZED, 0);
        Equal(Forwarded, FixtureKey(0, KeyUp, VK_UP, LLKHF_INJECTED));
        Equal(Forwarded, FixtureKey(0, KeyUp, VK_LWIN, LLKHF_INJECTED));
        Equal(2, reasons.Count(x => x == WindowDiagnosticReason.InjectedButtonObserved));
        Equal(4, reasons.Count(x => x == WindowDiagnosticReason.InjectedKeyObserved));
        Equal(false, reasons.Contains(WindowDiagnosticReason.E2EKeyProcessed));
        Equal(false, reasons.Contains(WindowDiagnosticReason.E2EMouseProcessed));
        Equal(0, candidates.Count);
    }

    private static void InactiveCaptionCancellation()
    {
        var executable = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
        using var target =
            Process.Start(
                new ProcessStartInfo(executable, "--fixture-process")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                }
            ) ?? throw new InvalidOperationException("The fixture target did not start.");
        try
        {
            FixtureProcess((uint)target.Id);
            AssertInactiveCaptionCancellation();
            AssertInactiveCloseCompound(accessibility: false);
            AssertCloseAfterKeyInputOnWindow(Root);
            AssertCloseAfterKeyInputOnWindow(Other);
            AssertCloseAfterKeyInputOnWindow(Other, borderless: true);
            AssertCloseAfterOwnedWindowClick(OwnedWindowScenario.ToolPalette);
            AssertCloseAfterOwnedWindowClick(OwnedWindowScenario.ConfirmationDialog);
            AssertCloseAfterOwnedWindowClick(OwnedWindowScenario.UnavailableOwner);
            AssertInactiveCloseCompound(accessibility: false, dragged: true);
            AssertInactiveCloseCompound(accessibility: true);
            AssertInactiveCloseCompound(
                accessibility: true,
                releaseHitWithUnavailableTitle: ClientHit
            );
            AssertInactiveCloseCompound(accessibility: true, releaseHitWithUnavailableTitle: -1);
            // The fixture's -1001 returns HTTRANSPARENT successfully instead of timing out.
            AssertInactiveCloseCompound(accessibility: true, releaseHitWithUnavailableTitle: -1001);
            AssertInactiveCloseCompound(
                accessibility: true,
                releaseHitWithUnavailableTitle: HTMAXBUTTON
            );
        }
        finally
        {
            FixtureProcess(0);
            target.StandardInput.Close();
            if (!target.WaitForExit(5000))
            {
                target.Kill();
                throw new InvalidOperationException("The fixture target did not exit.");
            }
        }
    }

    private static void AssertCloseAfterKeyInputOnWindow(nint recipient, bool borderless = false)
    {
        var candidates = new List<object>();
        using var observer = new Observer(candidates.Add);
        try
        {
            StartStandardClose(observer);
            FixtureOtherBorderless(borderless ? 1 : 0);
            FixtureTargets(recipient, recipient, recipient);
            Equal(Forwarded, FixtureKey(0, WM_KEYDOWN, 0x41, 0));
            FixtureRootDestroyed(1);
            FixtureEvent(EVENT_OBJECT_DESTROY, Root, WindowObject, Self);
            Equal(recipient == Root ? 0 : 1, candidates.Count);
        }
        finally
        {
            FixtureOtherBorderless(0);
            FixtureRootDestroyed(0);
        }
    }

    private enum OwnedWindowScenario
    {
        None,
        ToolPalette,
        ConfirmationDialog,
        UnavailableOwner,
    }

    private static void AssertCloseAfterOwnedWindowClick(OwnedWindowScenario scenario)
    {
        var candidates = new List<object>();
        using var observer = new Observer(candidates.Add);
        try
        {
            StartStandardClose(observer);
            // The owned window receives the click without taking foreground.
            FixtureOwnedWindow(scenario);
            FixtureTargets(Root, Other, Other);
            Equal(Forwarded, FixtureMouse(0, WM_LBUTTONDOWN, 0));
            Equal(Forwarded, FixtureMouse(0, WM_LBUTTONUP, 0));
            FixtureRootDestroyed(1);
            FixtureEvent(EVENT_OBJECT_DESTROY, Root, WindowObject, Self);
            Equal(scenario == OwnedWindowScenario.ConfirmationDialog ? 0 : 1, candidates.Count);
        }
        finally
        {
            FixtureOwnedWindow(OwnedWindowScenario.None);
            FixtureRootDestroyed(0);
        }
    }

    private static void StartStandardClose(Observer observer)
    {
        FixtureState(SW_SHOWNORMAL, 0);
        FixtureTargets(Root, Root, Root);
        FixtureHit(HTCLOSE, HTCLOSE, 0, 0);
        observer.Start(1);
        Equal(Forwarded, FixtureMouseAt(0, WM_LBUTTONDOWN, 0, 780, 10));
        Equal(Forwarded, FixtureMouseAt(0, WM_LBUTTONUP, 0, 780, 10));
    }

    private static void AssertInactiveCaptionCancellation()
    {
        var reasons = new List<WindowDiagnosticReason>();
        var candidates = new List<object>();
        using var observer = new Observer(candidates.Add, windowDiagnostic: reasons.Add);
        FixtureState(SW_SHOWNORMAL, 0);
        FixtureTargets(Other, Root, Root);
        FixtureHit(ClientHit, HTCAPTION, 0, 0);
        observer.Start(3);
        Equal(Forwarded, FixtureMouse(0, WM_LBUTTONDOWN, 0));
        Noted(reasons, WindowDiagnosticReason.CaptionStartAccepted);
        FixtureTargets(Root, Root, Root);
        FixtureEvent(EVENT_SYSTEM_FOREGROUND, Root, WindowObject, Self);
        PollResults(observer);
        FixtureEvent(EVENT_SYSTEM_MOVESIZESTART, Root, WindowObject, Self);
        Equal(Forwarded, FixtureMouse(0, WM_LBUTTONUP, 0));
        Equal(0, candidates.Count);
    }

    private static void AssertInactiveCloseCompound(
        bool accessibility,
        int? releaseHitWithUnavailableTitle = null,
        bool dragged = false
    )
    {
        var candidates = new List<object>();
        using var observer = new Observer(
            candidates.Add,
            inspectCloseButton: _ => Task.FromResult(true)
        );
        FixtureState(SW_SHOWNORMAL, 0);
        FixtureTargets(Other, Root, Root);
        FixtureHit(accessibility ? ClientHit : HTCLOSE, HTCLOSE, 0, 0);
        FixtureTitleButtons(accessibility ? 0 : 1);
        FixturePointer(780, 10);
        try
        {
            observer.Start(3);
            if (accessibility)
            {
                ProbeCloseButton(observer);
                ProbeCloseButton(observer);
            }
            Equal(Forwarded, FixtureMouseAt(0, WM_LBUTTONDOWN, 0, 780, 10));
            FixtureTargets(Root, Root, Root);
            FixtureEvent(EVENT_SYSTEM_FOREGROUND, Root, WindowObject, Self);
            FixtureEvent(EVENT_OBJECT_LOCATIONCHANGE, Root, WindowObject, Self);
            if (dragged)
                Equal(Forwarded, FixtureMouseAt(0, MouseMove, 0, 783, 10));
            if (releaseHitWithUnavailableTitle is { } releaseHit)
                FixtureHit(releaseHit, ClientHit, 1, 0);
            Equal(Forwarded, FixtureMouseAt(0, WM_LBUTTONUP, 0, 780, 10));
            FixtureTargets(Other, Other, Other);
            FixtureRootHidden(1);
            FixtureEvent(EVENT_OBJECT_HIDE, Root, WindowObject, Self);
            FixtureEvent(EVENT_SYSTEM_FOREGROUND, Other, WindowObject, Self);
            AssertInactiveCloseResults(candidates, releaseHitWithUnavailableTitle, dragged);
        }
        finally
        {
            FixtureRootHidden(0);
            FixtureTitleButtons(1);
            FixtureHit(HTCLOSE, HTCLOSE, 0, 0);
            FixturePointer(10, 10);
        }
    }

    private static void AssertInactiveCloseResults(
        List<object> candidates,
        int? releaseHitWithUnavailableTitle,
        bool dragged
    )
    {
        var candidate = (CandidateEnvelope)candidates.Single();
        var results = ((IndependentResultsEvidence)candidate.evidence).results;
        if (dragged)
        {
            Equal(true, results.Single() is IndependentCloseProof { hidden: true });
            return;
        }
        bool closeExpected =
            releaseHitWithUnavailableTitle is null or ClientHit
            || releaseHitWithUnavailableTitle == -1;
        Equal(closeExpected ? 2 : 1, results.Count);
        Equal(
            true,
            results[0] is IndependentSwitchProof { route: IndependentSwitchRoute.DirectClick }
        );
        if (closeExpected)
            Equal(true, results[1] is IndependentCloseProof { hidden: true });
    }

    private static void PollResults(Observer observer)
    {
        // Invoke only the Observer timer callback. Pumping the Windows message queue
        // would also schedule unrelated UI Automation work and couple tests to time.
        var callback =
            typeof(Observer).GetMethod(
                "PollMaximize",
                BindingFlags.Instance | BindingFlags.NonPublic
            ) ?? throw new InvalidOperationException("Missing Observer polling callback.");
        callback.Invoke(observer, null);
    }

    private static void Noted(
        List<WindowDiagnosticReason> actual,
        params WindowDiagnosticReason[] expected
    )
    {
        foreach (var reason in expected)
            if (!actual.Contains(reason))
                throw new InvalidOperationException(
                    $"Missing {reason}: {string.Join(", ", actual)}"
                );
        actual.Clear();
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, received {actual}.");
    }
}
