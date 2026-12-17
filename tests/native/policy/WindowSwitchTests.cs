using ShortcutExpert.Detection;

internal static class WindowSwitchTests
{
    internal static List<object> Run(List<string> passed) => new Fixtures(passed).Run();

    private sealed class Fixtures(List<string> passed)
    {
        private static readonly SwitchWindow a = new(11, 7);
        private static readonly SwitchWindow b = new(12, 8);
        private static readonly SwitchWindow c = new(13, 9);

        internal List<object> Run()
        {
            CheckDiagnosticFailures();
            CheckDiagnosticCompletion();
            var mouse = CompleteDirectClick();
            CheckNeutralKeys();
            CheckNativeClock();
            CheckRejectedClicks();
            CheckUnverifiedClickTargets();
            var keyboard = CompleteKeyboardSwitch();
            CheckRejectedKeys();
            CheckLateAndUnknownForeground();
            CheckSwitcherContinuity();
            CheckStagingContinuity();
            CheckPollHandoff();
            CheckAsyncNeutral();
            CheckTabWithoutAlt();
            CheckMissingForeground();
            CheckGapRelease();
            CheckGapClock();
            CheckEscapeReason();
            CheckShellIdentities();
            CheckTransientRelease();
            CheckUnrelatedInputs();
            return CheckProtocol(mouse, keyboard);
        }

        private void Check(string name, bool ok)
        {
            if (!ok)
                throw new Exception("switch: " + name);
            passed.Add("switch: " + name);
        }

        private static WindowSwitchPolicy Mouse(bool neutral = true)
        {
            var p = new WindowSwitchPolicy();
            p.Neutral(new(0, 0, neutral));
            p.Mouse(new(0, 0, 0x201, b, a, false, false));
            return p;
        }

        private static WindowSwitchPolicy Key()
        {
            var p = new WindowSwitchPolicy();
            p.Neutral(new(0, 0, true));
            p.Key(new(0, 0, 0xa4, true, false, a));
            p.Key(new(0, 10, 9, true, false, null) { AltContext = true });
            p.Key(new(0, 20, 9, false, false, null));
            return p;
        }

        private static void Foreground(WindowSwitchPolicy p, SwitchWindow? w, long at = 30) =>
            p.Foreground(new(0, at, w?.Handle ?? 99, w?.Handle ?? 99, w, 0, 0), at);

        private void CheckDiagnosticFailures()
        {
            foreach (
                string mode in new[]
                {
                    "deadline",
                    "unknown",
                    "old-event",
                    "same",
                    "extra-key",
                    "no-neutral",
                }
            )
            {
                var reasons = new List<WindowDiagnosticReason>();
                SwitchCompletion? Run(bool diagnostics)
                {
                    var p = new WindowSwitchPolicy();
                    if (diagnostics)
                        p.Diagnostic = reasons.Add;
                    p.Neutral(new(0, 0, mode != "no-neutral"));
                    p.Key(new(0, 0, 0xa4, true, false, a));
                    p.Key(new(0, 10, 9, true, false, null) { AltContext = true });
                    p.Key(new(0, 20, 9, false, false, null));
                    p.Key(new(0, 25, 9, true, false, null) { AltContext = true });
                    p.Key(new(0, 26, 9, false, false, null));
                    if (mode == "extra-key")
                        p.Key(new(0, 27, 0x41, true, false, null));
                    var target = mode == "same" ? a : b;
                    if (mode == "unknown")
                        p.Foreground(new(0, 30, 99, 99, null, 0, 0), 30);
                    else
                        p.NativeForeground(
                            new(
                                0,
                                30,
                                target.Handle,
                                target.Handle,
                                target,
                                10,
                                mode == "old-event" ? 9u : 30u
                            )
                        );
                    p.Key(new(0, 40, 0xa4, false, false, target));
                    return p.Poll(new(0, 3500, target, null));
                }
                // The long poll exercises failure reasons; the next loop covers actual completion.
                Check("diagnostic failure parity " + mode, Run(false) == Run(true));
                Check(
                    "diagnostic reason observed " + mode,
                    reasons.Contains(WindowDiagnosticReason.W01AltDown)
                );
                if (mode == "unknown")
                    Check(
                        "unknown focus reason",
                        reasons.Contains(WindowDiagnosticReason.W01ForegroundUnknown)
                    );
                if (mode == "old-event")
                    Check(
                        "old native focus reason",
                        reasons.Contains(WindowDiagnosticReason.W01NativeEventOld)
                    );
                if (mode == "no-neutral")
                    Check("not ready reason", reasons.Contains(WindowDiagnosticReason.W01NotReady));
            }
        }

        private void CheckDiagnosticCompletion()
        {
            foreach (bool diagnostics in new[] { false, true })
            {
                var reasons = new List<WindowDiagnosticReason>();
                var p = Key();
                if (diagnostics)
                    p.Diagnostic = reasons.Add;
                Foreground(p, b);
                p.Key(new(0, 40, 0xa4, false, false, b));
                Check(
                    "diagnostic completed switch unchanged " + diagnostics,
                    p.Poll(new(0, 340, b, null))?.Target == b
                );
                Check(
                    "completion reason only opt-in " + diagnostics,
                    reasons.Contains(WindowDiagnosticReason.W01Completed) == diagnostics
                );
            }
        }

        private SwitchCompletion CompleteDirectClick()
        {
            var mouse = Mouse();
            Foreground(mouse, b);
            mouse.Mouse(new(0, 40, 0x202, b, null, false, false));
            var result = mouse.Poll(new(0, 100, b, null));
            Check("direct click", result?.Origin == "mouse" && result.Target == b);
            Check("once", mouse.Poll(new(0, 150, b, null)) is null);
            return result!;
        }

        private void CheckNeutralKeys()
        {
            int[] definedKeys = [1, 2, 4, 5, 6, 9, 13, 16, 17, 18, 27, 32, 0x41, 0x5b, 0x5c, 0xa4];
            var virtualKey = new WindowSwitchPolicy();
            virtualKey.Neutral(
                new(0, 0, WindowSwitchPolicy.KeysReleased(definedKeys, k => k != 7))
            );
            virtualKey.Mouse(new(0, 0, 0x201, b, a, false, false));
            Foreground(virtualKey, b);
            virtualKey.Mouse(new(0, 40, 0x202, b, null, false, false));
            Check(
                "non-key virtual values cannot prevent a confirmed click",
                virtualKey.Poll(new(0, 100, b, null))?.Target == b
            );
            foreach (int pressed in definedKeys)
            {
                var held = new WindowSwitchPolicy();
                held.Neutral(
                    new(0, 0, WindowSwitchPolicy.KeysReleased(definedKeys, k => k != pressed))
                );
                held.Mouse(new(0, 0, 0x201, b, a, false, false));
                Foreground(held, b);
                held.Mouse(new(0, 40, 0x202, b, null, false, false));
                Check(
                    "defined held key prevents adoption " + pressed,
                    held.Poll(new(0, 100, b, null)) is null
                );
            }
        }

        private void CheckNativeClock()
        {
            var coarseClock = new WindowSwitchPolicy();
            coarseClock.Neutral(new(0, 0, true));
            coarseClock.Mouse(new(0, 1000, 0x201, b, a, false, false));
            coarseClock.NativeForeground(new(0, 1005, 12, 12, b, 0, 0));
            coarseClock.Mouse(new(0, 1010, 0x202, b, null, false, false));
            Check(
                "coarse native tick must not become a pre-input Stopwatch time",
                coarseClock.Poll(new(0, 1060, b, null))?.Target == b
            );
            foreach (
                var (inputTick, eventTick, accepted) in new[]
                {
                    (100u, 99u, false),
                    (0xfffffff0u, 5u, true),
                }
            )
            {
                var p = Mouse();
                p.NativeForeground(new(0, 30, 12, 12, b, inputTick, eventTick));
                p.Mouse(new(0, 40, 0x202, b, null, false, false));
                Check(
                    "native stamp stale/wrap " + accepted,
                    (p.Poll(new(0, 100, b, null)) is not null) == accepted
                );
            }
        }

        private readonly record struct RejectedSwitch(string Label, Fault Failure);

        private enum Fault
        {
            NoNeutral,
            NoEvent,
            StaleEvent,
            OldEvent,
            DifferentFinal,
            ReusedPid,
            DifferentUp,
            Late,
            NoUp,
            Injected,
            Modifier,
            Right,
            Xbutton,
            Wheel,
            Key,
            Competing,
            Stop,
            Esc,
            Same,
            Mouse,
            ExtraKey,
            Shift,
            WinDigit,
            AltAgain,
            Stale,
            HeldTooLong,
            UnverifiedTarget,
            EdgeTabs,
            ChangedAfterRelease,
        }

        private void CheckRejectedClicks()
        {
            RejectedSwitch[] cases =
            [
                new("no-neutral", Fault.NoNeutral),
                new("no-event", Fault.NoEvent),
                new("stale-event", Fault.StaleEvent),
                new("old-event", Fault.OldEvent),
                new("different-final", Fault.DifferentFinal),
                new("reused-pid", Fault.ReusedPid),
                new("different-up", Fault.DifferentUp),
                new("late", Fault.Late),
                new("no-up", Fault.NoUp),
                new("injected", Fault.Injected),
                new("modifier", Fault.Modifier),
                new("right", Fault.Right),
                new("xbutton", Fault.Xbutton),
                new("wheel", Fault.Wheel),
                new("key", Fault.Key),
                new("competing", Fault.Competing),
                new("stop", Fault.Stop),
            ];
            foreach (var scenario in cases)
                CheckRejectedClick(scenario);
        }

        private void CheckRejectedClick(RejectedSwitch scenario)
        {
            Fault fault = scenario.Failure;
            var policy = Mouse(fault != Fault.NoNeutral);
            ReplayClickForeground(policy, fault);
            if (fault != Fault.NoUp)
                policy.Mouse(
                    new(0, 40, 0x202, fault == Fault.DifferentUp ? c : b, null, false, false)
                );
            ApplyClickConflict(policy, fault);
            Check(scenario.Label, policy.Poll(ClickFinalState(fault)) is null);
        }

        private static void ReplayClickForeground(WindowSwitchPolicy policy, Fault fault)
        {
            if (fault == Fault.StaleEvent)
                policy.Foreground(new(0, 30, 12, 13, c, 0, 0), 30);
            else if (fault == Fault.OldEvent)
                policy.Foreground(new(0, 30, 12, 12, b, 0, 0), -1);
            else if (fault != Fault.NoEvent)
                Foreground(policy, b);
        }

        private static readonly HashSet<Fault> conflictingMouse =
        [
            Fault.Injected,
            Fault.Modifier,
            Fault.Right,
            Fault.Xbutton,
            Fault.Wheel,
        ];

        private static void ApplyClickConflict(WindowSwitchPolicy policy, Fault fault)
        {
            if (conflictingMouse.Contains(fault))
                policy.Mouse(MouseConflict(fault));
            if (fault == Fault.Key)
                policy.Key(new(0, 45, 0x41, true, false, null));
            if (fault == Fault.Competing)
                Foreground(policy, c, 45);
            if (fault == Fault.Stop)
                policy.Cancel();
        }

        private static SwitchMouseEvent MouseConflict(Fault fault) =>
            new(
                0,
                45,
                fault == Fault.Right ? 0x204
                    : fault == Fault.Xbutton ? 0x20b
                    : 0x20a,
                b,
                a,
                fault == Fault.Injected,
                fault == Fault.Modifier
            );

        private static SwitchPollEvent ClickFinalState(Fault fault) =>
            new(
                0,
                fault == Fault.Late ? 1501 : 100,
                fault == Fault.DifferentFinal ? c
                    : fault == Fault.ReusedPid ? b with { Process = 10 }
                    : b,
                null
            );

        private void CheckUnverifiedClickTargets()
        {
            foreach (var hit in new SwitchWindow?[] { null, a })
            {
                var p = new WindowSwitchPolicy();
                p.Neutral(new(0, 0, true));
                p.Mouse(new(0, 0, 0x201, hit, a, false, false));
                Foreground(p, b);
                p.Mouse(new(0, 40, 0x202, hit, null, false, false));
                Check("same window or W12/unknown root", p.Poll(new(0, 100, b, null)) is null);
            }
        }

        private SwitchCompletion CompleteKeyboardSwitch()
        {
            var multi = Key();
            multi.Key(new(0, 25, 9, true, false, null) { AltContext = true });
            multi.Key(new(0, 26, 9, true, false, null) { AltContext = true });
            multi.Key(new(0, 27, 9, false, false, null));
            Foreground(multi, c);
            multi.Key(new(0, 40, 0xa4, false, false, c));
            Check("settle waits", multi.Poll(new(0, 339, c, null)) is null);
            var keyResult = multi.Poll(new(0, 340, c, null));
            Check(
                "multiple Tab/repeat final only",
                keyResult?.Origin == "key" && keyResult.Target == c
            );
            return keyResult!;
        }

        private void CheckRejectedKeys()
        {
            RejectedSwitch[] cases =
            [
                new("esc", Fault.Esc),
                new("same", Fault.Same),
                new("mouse", Fault.Mouse),
                new("extra-key", Fault.ExtraKey),
                new("shift", Fault.Shift),
                new("win-digit", Fault.WinDigit),
                new("alt-again", Fault.AltAgain),
                new("injected", Fault.Injected),
                new("no-event", Fault.NoEvent),
                new("stale", Fault.Stale),
                new("late", Fault.Late),
                new("held-too-long", Fault.HeldTooLong),
                new("unverified-target", Fault.UnverifiedTarget),
                new("edge-tabs", Fault.EdgeTabs),
                new("changed-after-release", Fault.ChangedAfterRelease),
            ];
            foreach (var scenario in cases)
                CheckRejectedKey(scenario);
        }

        private void CheckRejectedKey(RejectedSwitch scenario)
        {
            Fault fault = scenario.Failure;
            var policy = Key();
            var releasedTarget = fault == Fault.Same ? a : b;
            if (fault == Fault.Stale)
                policy.Foreground(new(0, 30, 99, 12, b, 0, 0), 30);
            else if (fault != Fault.NoEvent)
                Foreground(policy, releasedTarget);
            policy.Key(new(0, 40, 0xa4, false, false, releasedTarget));
            ApplyKeyConflict(policy, fault);
            Check("key " + scenario.Label, policy.Poll(KeyFinalState(fault)) is null);
        }

        private static readonly Dictionary<Fault, uint> keyConflicts = new()
        {
            [Fault.Esc] = 27,
            [Fault.ExtraKey] = 0x41,
            [Fault.Shift] = 0xa0,
            [Fault.WinDigit] = 0x5b,
            [Fault.AltAgain] = 0xa4,
            [Fault.Injected] = 0x41,
        };

        private static void ApplyKeyConflict(WindowSwitchPolicy policy, Fault fault)
        {
            if (keyConflicts.TryGetValue(fault, out uint conflictingKey))
                policy.Key(new(0, 50, conflictingKey, true, fault == Fault.Injected, b));
            if (fault == Fault.Mouse)
                policy.Mouse(new(0, 50, 0x201, b, a, false, false));
            if (fault == Fault.ChangedAfterRelease)
                Foreground(policy, c, 50);
        }

        private static SwitchPollEvent KeyFinalState(Fault fault)
        {
            long at =
                fault == Fault.Late ? 2041
                : fault == Fault.HeldTooLong ? 15001
                : 340;
            var final = fault switch
            {
                Fault.Same => a,
                Fault.UnverifiedTarget => null,
                Fault.EdgeTabs => b with { KeyEligible = false },
                _ => b,
            };
            return new(0, at, final, null);
        }

        private void CheckLateAndUnknownForeground()
        {
            var delayed = Key();
            delayed.Key(new(0, 40, 0xa4, false, false, null));
            Foreground(delayed, b, 45);
            delayed.Foreground(new(0, 46, 99, 12, null, 0, 0), 20);
            Check(
                "post-release result and delayed Shell callback",
                delayed.Poll(new(0, 340, b, null))?.Target == b
            );
            var unknownCompetition = Key();
            Foreground(unknownCompetition, b);
            unknownCompetition.Key(new(0, 40, 0xa4, false, false, b));
            Foreground(unknownCompetition, null, 45);
            Foreground(unknownCompetition, b, 50);
            Check(
                "post-release unknown window cannot return and revive B",
                unknownCompetition.Poll(new(0, 340, b, null)) is null
            );
            foreach (bool previouslyConfirmed in new[] { false, true })
            {
                var p = Key();
                if (previouslyConfirmed)
                    Foreground(p, b, 25);
                Foreground(p, null, 30);
                Foreground(p, b, 35);
                p.Key(new(0, 40, 0xa4, false, false, b));
                Check(
                    "unverified foreground while Alt held cannot revive B " + previouslyConfirmed,
                    p.Poll(new(0, 340, b, null)) is null
                );
            }
        }

        private void CheckSwitcherContinuity()
        {
            var switcher = Key();
            switcher.Foreground(new(0, 30, 99, 99, null, 0, 0, KnownSwitcher: true), 30);
            switcher.Key(new(0, 40, 0xa4, false, false, null));
            switcher.Foreground(new(0, 45, 99, 99, null, 0, 0, KnownSwitcher: true), 45);
            Foreground(switcher, b, 50);
            Check(
                "same verified Shell switcher can close after Alt release before final B",
                switcher.Poll(new(0, 340, b, null))?.Target == b
            );
            foreach (
                var (cls, pid, shell, expected) in new[]
                {
                    ("XamlExplorerHostIslandWindow", 7u, 7u, true),
                    ("MultitaskingViewFrame", 7u, 7u, true),
                    ("XamlExplorerHostIslandWindow", 8u, 7u, false),
                    ("other", 7u, 7u, false),
                    ("XamlExplorerHostIslandWindow", 0u, 0u, false),
                }
            )
                Check(
                    "verified Shell identity " + cls + pid,
                    new SwitchShellWindow(cls, pid, shell, true).IsVisibleSwitcher == expected
                );
            foreach (var (handle, verified) in new[] { ((nint)99, false), ((nint)100, true) })
            {
                var p = Key();
                p.Foreground(new(0, 30, 99, 99, null, 0, 0, true), 30);
                p.Key(new(0, 40, 0xa4, false, false, null));
                p.Foreground(new(0, 45, handle, handle, null, 0, 0, verified), 45);
                Foreground(p, b, 50);
                Check(
                    "unknown or different switcher cannot revive B " + handle,
                    p.Poll(new(0, 340, b, null)) is null
                );
            }
            var noFinal = Key();
            noFinal.Foreground(new(0, 30, 99, 99, null, 0, 0, true), 30);
            noFinal.Key(new(0, 40, 0xa4, false, false, null));
            noFinal.Foreground(new(0, 45, 99, 99, null, 0, 0, true), 45);
            Check(
                "switcher alone cannot prove a final window",
                noFinal.Poll(new(0, 340, b, null)) is null
            );
            var returnedUi = Key();
            returnedUi.Foreground(new(0, 30, 99, 99, null, 0, 0, true), 30);
            returnedUi.Key(new(0, 40, 0xa4, false, false, null));
            Foreground(returnedUi, b, 45);
            returnedUi.Foreground(new(0, 50, 99, 99, null, 0, 0, true), 50);
            Check(
                "returning switcher invalidates old B confirmation",
                returnedUi.Poll(new(0, 340, b, null)) is null
            );
            Foreground(returnedUi, b, 350);
            Check(
                "fresh B callback after transient can settle",
                returnedUi.Poll(new(0, 400, b, null))?.Target == b
            );
        }

        private void CheckStagingContinuity()
        {
            var staging = Key();
            staging.Foreground(new(0, 25, 98, 98, null, 0, 0, KnownStaging: true), 25);
            staging.Foreground(new(0, 30, 99, 99, null, 0, 0, KnownSwitcher: true), 30);
            staging.Key(new(0, 40, 0xa4, false, false, null));
            staging.Foreground(new(0, 45, 98, 98, null, 0, 0, KnownStaging: true), 45);
            Foreground(staging, b, 50);
            Check(
                "observed staging can bridge a verified switcher close",
                staging.Poll(new(0, 340, b, null))?.Target == b
            );
            foreach (bool verified in new[] { false, true })
            {
                var p = Key();
                p.Foreground(new(0, 25, 98, 98, null, 0, 0, KnownStaging: verified), 25);
                p.Key(new(0, 40, 0xa4, false, false, null));
                p.Foreground(new(0, 45, 100, 100, null, 0, 0, KnownStaging: verified), 45);
                Foreground(p, b, 50);
                Check(
                    "only verified Shell staging can bridge release " + verified,
                    (p.Poll(new(0, 340, b, null)) is not null) == verified
                );
            }
            var oldB = Key();
            oldB.Foreground(new(0, 25, 98, 98, null, 0, 0, KnownStaging: true), 25);
            oldB.Foreground(new(0, 30, 99, 99, null, 0, 0, KnownSwitcher: true), 30);
            oldB.Key(new(0, 40, 0xa4, false, false, null));
            Foreground(oldB, b, 45);
            oldB.Foreground(new(0, 50, 98, 98, null, 0, 0, KnownStaging: true), 50);
            Check("staging transient clears previous B", oldB.Poll(new(0, 340, b, null)) is null);
            Foreground(oldB, b, 350);
            Check(
                "staging requires fresh final B callback",
                oldB.Poll(new(0, 400, b, null))?.Target == b
            );
        }

        private void CheckShellIdentities()
        {
            var manySurfaces = Key();
            for (int i = 0; i < 5; i++)
                manySurfaces.Foreground(new(0, 25 + i, 90 + i, 90 + i, null, 0, 0, true), 25 + i);
            Check("Shell surface set is bounded", !manySurfaces.Pending);
            CheckStagingIdentity();
            CheckShellVisibility();
        }

        private void CheckStagingIdentity()
        {
            Check(
                "Shell staging identity",
                new SwitchShellWindow("ForegroundStaging", 7, 7).IsStaging
            );
            Check(
                "no fake staging identity",
                new[]
                {
                    new SwitchShellWindow("other", 7, 7),
                    new SwitchShellWindow("ForegroundStaging", 8, 7),
                    new SwitchShellWindow("ForegroundStaging", 0, 0),
                }.All(candidate => !candidate.IsStaging)
            );
        }

        private void CheckShellVisibility()
        {
            foreach (
                string cls in new[] { "XamlExplorerHostIslandWindow", "MultitaskingViewFrame" }
            )
            {
                Check(
                    "invisible UI cannot prove switcher presence " + cls,
                    !new SwitchShellWindow(cls, 7, 7, false).IsVisibleSwitcher
                );
                Check(
                    "verified hidden Shell UI can bridge but cannot prove a switch " + cls,
                    HiddenSwitcherOnly(new SwitchShellWindow(cls, 7, 7, false))
                );
            }
        }

        private static bool HiddenSwitcherOnly(SwitchShellWindow hidden)
        {
            var unknown = hidden with { Visible = null };
            return hidden.IsHiddenSwitcher
                && !(hidden with { Visible = true }).IsHiddenSwitcher
                && !(hidden with { Process = 8 }).IsHiddenSwitcher
                && !unknown.IsHiddenSwitcher
                && !unknown.IsVisibleSwitcher;
        }

        private void CheckTransientRelease()
        {
            foreach (bool stagingSurface in new[] { false, true })
            {
                var p = Key();
                p.Foreground(new(0, 25, 98, 98, null, 0, 0, KnownStaging: true), 25);
                p.Foreground(new(0, 30, 99, 99, null, 0, 0, KnownSwitcher: true), 30);
                p.Key(new(0, 40, 0xa4, false, false, null));
                Foreground(p, b, 45);
                nint surface = stagingSurface ? 98 : 99;
                p.Foreground(
                    new(0, 50, surface, surface, null, 0, 0, !stagingSurface, stagingSurface),
                    50
                );
                Foreground(p, c, 55);
                Check(
                    "Shell transient cannot replace committed B with C " + stagingSurface,
                    p.Poll(new(0, 340, c, null)) is null
                );
            }
            var stagingOnly = Key();
            stagingOnly.Foreground(new(0, 25, 98, 98, null, 0, 0, KnownStaging: true), 25);
            stagingOnly.Key(new(0, 40, 0xa4, false, false, null));
            stagingOnly.Foreground(new(0, 45, 98, 98, null, 0, 0, KnownStaging: true), 45);
            Check("staging alone is not a result", stagingOnly.Poll(new(0, 340, b, null)) is null);
            Foreground(stagingOnly, b, 350);
            Check(
                "AltTab plus matched final window does not require UI display evidence",
                stagingOnly.Poll(new(0, 400, b, null))?.Target == b
            );
            var recreated = Key();
            recreated.Foreground(new(0, 25, 98, 98, null, 0, 0, KnownStaging: true), 25);
            recreated.Key(new(0, 40, 0xa4, false, false, null));
            recreated.Foreground(new(0, 45, 100, 100, null, 0, 0, KnownStaging: true), 45);
            Foreground(recreated, b, 50);
            Check(
                "Shell staging HWND recreation does not replace final-window identity",
                recreated.Poll(new(0, 340, b, null))?.Target == b
            );
            Check(
                "Shell process must not change within transaction",
                WindowSwitchPolicy.ShellHostUnchanged(7, 7)
                    && !WindowSwitchPolicy.ShellHostUnchanged(7, 8)
                    && !WindowSwitchPolicy.ShellHostUnchanged(0, 0)
            );
        }

        private void CheckPollHandoff()
        {
            var p = Key();
            Check("a poll can straddle the start of a Shell handoff", p.AllowsHandoff(a, true));
            Check("an unknown window is not a handoff", !p.AllowsHandoff(a, false));
            Check("another ordinary window is not the source", !p.AllowsHandoff(b, true));
            Check("mouse cannot skip a conflicting poll", !Mouse().AllowsHandoff(a, true));
            p.Key(new(0, 35, 9, true, false, null) { AltContext = true });
            p.Key(new(0, 40, 9, false, false, null));
            p.Key(new(0, 45, 0xa4, false, false, null));
            Check("released Alt cannot skip a poll", !p.AllowsHandoff(a, true));
            Check("a handoff is not foreground evidence", p.Poll(new(0, 350, b, null)) is null);
            Foreground(p, b, 360);
            Check("new foreground is still required", p.Poll(new(0, 400, b, null))?.Target == b);
            var alt = new WindowSwitchPolicy();
            alt.Neutral(new(0, 0, true));
            alt.Key(new(0, 0, 0xa4, true, false, a));
            Check("Alt alone cannot skip a poll", !alt.AllowsHandoff(a, true));
            var changed = Key();
            Foreground(changed, b);
            Check("an established new target cannot skip a poll", !changed.AllowsHandoff(a, true));
        }

        private void CheckTabWithoutAlt()
        {
            var suppressed = new WindowSwitchPolicy();
            suppressed.Neutral(new(0, 0, true));
            suppressed.Key(new(0, 0, 0xa4, true, false, a));
            suppressed.Neutral(new(0, 12, true));
            suppressed.Key(new(0, 13, 9, true, false, null));
            Check("ordinary Tab after suppressed Alt", !suppressed.Pending);
            var lost = Key();
            lost.Key(new(0, 26, 9, true, false, null));
            Check("loss of Alt context on second Tab", !lost.Pending);
        }

        private void CheckAsyncNeutral()
        {
            foreach (int sampleAt in new[] { 0, 12, 49, 50, 250 })
            {
                var p = new WindowSwitchPolicy();
                p.Neutral(new(0, 0, true));
                p.Key(new(0, 0, 0xa4, true, false, a));
                p.Neutral(new(0, sampleAt, true));
                p.Key(new(0, sampleAt + 1, 9, true, false, null) { AltContext = true });
                p.Key(new(0, sampleAt + 2, 9, false, false, null));
                p.Key(new(0, sampleAt + 3, 0xa4, false, false, null));
                Foreground(p, b, sampleAt + 4);
                Check(
                    "neutral sample after Alt press " + sampleAt,
                    (p.Poll(new(0, sampleAt + 303, b, null))?.Target == b) == (sampleAt < 50)
                );
            }
            var injected = Key();
            injected.Neutral(new(0, 22, true));
            injected.Key(new(0, 24, 9, true, true, null) { AltContext = true });
            Check("neutral cannot admit injected Tab", !injected.Pending);
        }

        private void CheckGapClock()
        {
            foreach (
                var (gap, stamp, pass) in new[]
                {
                    (90u, 89u, false),
                    (90u, 90u, true),
                    (90u, 91u, true),
                    (0u, uint.MaxValue, false),
                    (uint.MaxValue, 1u, true),
                }
            )
            {
                var p = Key();
                p.Poll(new(0, 22, null, null, a, gap));
                p.NativeForeground(
                    new(0, 25, 98, 98, null, unchecked(gap - 10), stamp, KnownStaging: true)
                );
                p.Key(new(0, 30, 0xa4, false, false, null));
                Foreground(p, b, 40);
                Check(
                    "a Shell event must not predate the observed gap " + stamp,
                    (p.Poll(new(0, 340, b, null))?.Target == b) == pass
                );
            }
        }

        private void CheckEscapeReason()
        {
            foreach (bool early in new[] { false, true })
            {
                var p = Key();
                var reasons = new List<WindowDiagnosticReason>();
                p.Diagnostic = reasons.Add;
                if (early)
                    p.Cancel();
                p.Key(new(0, 24, 0x1b, true, false, null));
                Check(
                    "Escape reason at live cancellation " + early,
                    reasons.Contains(WindowDiagnosticReason.W01EscapeCancelled) != early
                );
            }
        }

        private void CheckGapRelease()
        {
            foreach (var atRelease in new SwitchWindow?[] { a, null, c })
            {
                var p = Key();
                p.Poll(new(0, 22, null, null, a));
                p.Key(new(0, 23, 0xa4, false, false, atRelease));
                p.Foreground(new(0, 25, 98, 98, null, 0, 0, KnownStaging: true), 25);
                Foreground(p, b, 30);
                Check(
                    "Alt release invalidates a pending Shell gap",
                    p.Poll(new(0, 340, b, null)) == null
                );
            }
        }

        private void CheckMissingForeground()
        {
            foreach (
                string mode in new[]
                {
                    "staging",
                    "switcher",
                    "unverified",
                    "late",
                    "skipped",
                    "wrong-source",
                    "second-gap",
                    "after-release",
                }
            )
            {
                var p = Key();
                if (mode == "after-release")
                    p.Key(new(0, 21, 0xa4, false, false, null));
                p.Poll(new(0, 22, null, null, mode == "wrong-source" ? b : a));
                if (mode == "second-gap")
                    p.Poll(new(0, 23, null, null, a));
                int at = mode == "late" ? 73 : 25;
                if (mode != "skipped")
                    p.Foreground(
                        new(
                            0,
                            at,
                            98,
                            98,
                            null,
                            0,
                            0,
                            mode == "switcher",
                            mode is not ("unverified" or "switcher")
                        ),
                        at
                    );
                if (mode != "after-release")
                    p.Key(new(0, at + 1, 0xa4, false, false, null));
                Foreground(p, b, at + 5);
                Check(
                    "missing foreground requires prompt Shell evidence " + mode,
                    (p.Poll(new(0, at + 301, b, null))?.Target == b)
                        == (mode is "switcher" or "staging")
                );
            }
        }

        private void CheckUnrelatedInputs()
        {
            var program = new WindowSwitchPolicy();
            program.Neutral(new(0, 0, true));
            Foreground(program, b);
            Check("program foreground alone", program.Poll(new(0, 340, b, null)) is null);
            var taskbar = new WindowSwitchPolicy();
            taskbar.Neutral(new(0, 0, true));
            taskbar.Key(new(0, 0, 0x5b, true, false, a));
            taskbar.Key(new(0, 10, 0x31, true, false, a));
            Foreground(taskbar, b);
            Check("Win digit never W01", taskbar.Poll(new(0, 340, b, null)) is null);
        }

        private List<object> CheckProtocol(SwitchCompletion mouse, SwitchCompletion keyboard)
        {
            var emitted = new List<object>();
            var protocol = new CandidateSink(emitted.Add);
            protocol.Start(1, 2);
            foreach (var sample in new[] { mouse, keyboard })
                protocol.Switch(
                    new(1, emitted.Count + 1, "2026-10-21"),
                    sample.Origin,
                    new(
                        true,
                        true,
                        true,
                        true,
                        sample.InputAgeMs,
                        sample.SettleMs,
                        new(0, 0, 1920, 1080)
                    )
                );
            protocol.Stop();
            protocol.Switch(
                new(1, 3, "2026-10-21"),
                "mouse",
                new(true, true, true, true, 100, 50, null)
            );
            protocol.Start(2, 2);
            protocol.Switch(
                new(1, 4, "2026-10-21"),
                "mouse",
                new(true, true, true, true, 100, 50, null)
            );
            bool rejectedV1 = false;
            try
            {
                protocol.Start(3, 1);
            }
            catch (ArgumentException)
            {
                rejectedV1 = true;
            }
            Check("v1 start fails before emission", rejectedV1);
            Check("epoch stop and v1", emitted.Count == 2);
            return emitted;
        }
    }
}
