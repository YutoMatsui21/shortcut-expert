using static NativeMethods;

internal static partial class Program
{
    private static string[] parallelCloseSamples = [];

    private static void IndependentCloseTests()
    {
        InactiveCloseScenarios();
        DelayedCloseActivationScenarios();
        HiddenCloseActivationScenarios();
        IndependentCloseLifecycleScenarios();
        CheckParallelCloses();
        CheckWaitingCancellation();
    }

    private static void HiddenCloseActivationScenarios()
    {
        foreach (
            string mode in new[]
            {
                "destroy-pending-before-hide",
                "destroyed",
                "deferred-destroy",
                "hidden-only",
                "reshown",
                "after-hide-no-pid",
                "replaced-after-destroy",
            }
        )
            Check(
                $"inactive close with late activation after confirmed hide {mode}",
                () => new CloseReplayFixture(true, mode).ReplayHiddenBeforeActivation()
            );
    }

    private static void DelayedCloseActivationScenarios()
    {
        Check(
            "inactive close keeps activation delivered before the destroyed window's notification",
            () => new CloseReplayFixture(true, "destroyed-before-lookup").ReplayDelayedActivation()
        );
        Check(
            "inactive close rejects an unverifiable foreground event dated after destruction",
            () => new CloseReplayFixture(true, "activation-after-destroy").ReplayDelayedActivation()
        );
        Check(
            "inactive close retains activation with a later same-window release",
            () => new CloseReplayFixture(true, "slow-release").ReplayDelayedActivation()
        );
        Check(
            "inactive close retains on-time activation delivered late",
            () => new CloseReplayFixture(true, "slow-delivery").ReplayDelayedActivation()
        );
    }

    private static void InactiveCloseScenarios()
    {
        Check(
            "non-foreground close button is accepted",
            () => new CloseReplayFixture(true, "background").ReplayHidden(accessible: false)
        );
        foreach (
            string mode in new[]
            {
                "both",
                "both-after-delayed-close",
                "activation-delivered-late",
                "activation-after-next-input",
                "close-only",
                "switch-only",
                "release-outside-button",
                "wrong-target",
                "old-event",
                "wrong-process",
                "drag",
                "no-result",
            }
        )
            Check(
                $"inactive close click {mode}",
                () => new CloseReplayFixture(true, mode).ReplayInactiveClick()
            );
    }

    private static void IndependentCloseLifecycleScenarios()
    {
        foreach (string route in new[] { "mouse", "key", "accessible" })
            Check(
                $"confirmed hidden close {route}",
                () =>
                    new CloseReplayFixture(route != "key", "hidden").ReplayHidden(
                        route == "accessible"
                    )
            );
        foreach (bool mouse in new[] { false, true })
        foreach (
            string mode in new[]
            {
                "valid",
                "deferred",
                "hide",
                "foreign",
                "modal",
                "reuse",
                "cancel",
                "stop",
                "reset",
                "lease",
                "injected",
                "timeout",
                "delayed-callback",
                "delayed-callback-alive",
                "delayed-callback-late-tick",
                "unreleased",
                "deferred-reuse",
                "deferred-stop",
                "deferred-timeout",
            }
        )
            Check(
                $"independent close {mouse}/{mode}",
                () =>
                {
                    var replay = new CloseReplayFixture(mouse, mode);
                    replay.Press();
                    replay.Interrupt();
                    replay.Destroy();
                    replay.Confirm();
                    replay.AssertOutput();
                }
            );
    }

    private static void CheckParallelCloses()
    {
        Check(
            "standard click and two Alt+F4 closes complete out of input order",
            () => new CloseReplayFixture(true, "parallel").ReplayOverlappingCloses()
        );
        Check(
            "UIA press with a native close release uses the same wait",
            () => new CloseReplayFixture(true, "mixed").ReplayMixedButton()
        );
    }

    private static void CheckWaitingCancellation()
    {
        foreach (string route in new[] { "close-button", "accessibility-close-button", "alt-f4" })
        foreach (
            string mode in new[]
            {
                "same-target",
                "other-target",
                "unknown",
                "injected-release",
                "shown",
                "polled-visible",
                "hard-deadline",
                "modal",
                "reuse",
                "stop",
                "reset",
            }
        )
            Check(
                $"close interruption {route}/{mode}",
                () => new CloseReplayFixture(route != "alt-f4", mode).ReplayInterruption(route)
            );
    }

    private sealed class CloseReplayFixture
    {
        private readonly bool mouse;
        private readonly string mode;
        private readonly DetectionSession session = new();
        private readonly List<object> messages = new();
        private readonly CloseWindow target = new(11, 7, 8, new(0, 0, 1920, 1080));
        private readonly WindowCloseDetector detector;
        private long at = 100;
        private bool Accepted => CompletedAtDestroy || mode == "deferred";
        private bool CompletedAtDestroy =>
            mode is "valid" or "delayed-callback" || KeyChordCompletesWithoutRelease;
        private bool KeyChordCompletesWithoutRelease => !mouse && mode == "unreleased";

        internal CloseReplayFixture(bool mouse, string mode)
        {
            this.mouse = mouse;
            this.mode = mode;
            session.Start(1);
            var sink = new CandidateSink(messages.Add);
            sink.Start(1, 2);
            detector = new(session, sink, () => at, () => "2026-11-15");
            detector.Start(1);
            detector.Neutral(true);
        }

        internal void Press()
        {
            if (mouse)
                PressCloseButton();
            else
                PressAltF4();
            Equal(true, detector.IsCloseInput(160));
            Equal(false, detector.IsCloseInput(1101));
            Equal(false, detector.IsCloseInput(99));
        }

        private void PressCloseButton()
        {
            bool foreground = mode != "background";
            detector.Mouse(new(WM_LBUTTONDOWN, new(target, true, foreground), new(100, at)));
            at = 150;
            if (mode != "unreleased")
                detector.Mouse(new(WM_LBUTTONUP, new(target, true, foreground), new(150, at)));
        }

        internal void ReplayHidden(bool accessible)
        {
            if (accessible)
                ClickClose(target, accessible: true);
            else
                Press();
            at = 180;
            detector.Poll(11, new(true, true, at) { Visible = false });
            Equal(0, messages.Count);
            detector.Lifecycle(new(EVENT_OBJECT_HIDE, 12, 181, target.Thread));
            detector.Lifecycle(new(EVENT_OBJECT_HIDE, 11, 181, target.Thread + 1));
            at = 184;
            detector.Poll(11, new(true, true, at) { Visible = false });
            Equal(0, messages.Count);
            detector.Lifecycle(new(EVENT_OBJECT_HIDE, 11, 185, target.Thread));
            at = 190;
            detector.Poll(11, new(true, true, at) { Visible = true });
            Equal(0, messages.Count);
            at = 200;
            detector.Poll(11, new(true, true, at) { Visible = false });
            Equal(1, messages.Count);
            at = 230;
            detector.Destroy(new(11, 8, false, new(230, at)));
            Equal(1, messages.Count);
            AssertProof(mouse ? 35 : 85, hidden: true);
        }

        internal void ReplayInactiveClick()
        {
            var hit = new WindowClosePolicy.ClickTarget(target, true, false);
            detector.Mouse(new(WM_LBUTTONDOWN, hit, new(100, at)) { SwitchEligible = true });
            ReplayActivationBeforeRelease();
            at = 150;
            detector.Mouse(
                new(
                    WM_LBUTTONUP,
                    hit with
                    {
                        Button = mode != "release-outside-button",
                    },
                    new(150, at)
                )
            );
            ReplayInactiveWindowHide();
            ReplayDeferredActivation();
            at = Math.Max(at, mode is "switch-only" or "no-result" ? 16_200 : 1620);
            detector.Poll(11, new(true, true, at) { Visible = true });
            AssertInactiveClickOutput();
        }

        private void ReplayActivationBeforeRelease()
        {
            at = 110;
            if (
                mode
                is not (
                    "close-only"
                    or "activation-delivered-late"
                    or "activation-after-next-input"
                    or "no-result"
                )
            )
                detector.ObserveActivation(
                    new(
                        mode == "wrong-target" ? 12 : 11,
                        target.Thread,
                        mode == "wrong-process" ? 90u : target.Process,
                        new(mode == "old-event" ? 99u : 105u, at)
                    )
                );
            if (mode == "drag")
                detector.PointerMoved(new NativeMethods.Point { X = 10 });
        }

        private void ReplayInactiveWindowHide()
        {
            if (mode is not ("switch-only" or "release-outside-button" or "no-result"))
            {
                at = mode == "both-after-delayed-close" ? 10_000 : 160;
                detector.Lifecycle(new(EVENT_OBJECT_HIDE, 11, (uint)at - 1, target.Thread));
                detector.Poll(11, new(true, true, at) { Visible = false });
            }
        }

        private void ReplayDeferredActivation()
        {
            if (mode is "activation-delivered-late" or "activation-after-next-input")
            {
                Equal(0, messages.Count);
                at = 165;
                if (mode == "activation-after-next-input")
                    detector.Mouse(
                        new(
                            WM_RBUTTONDOWN,
                            new(target with { Handle = 12 }, false, true),
                            new(165, at)
                        )
                    );
                detector.ObserveActivation(new(11, target.Thread, target.Process, new(105, at)));
            }
        }

        private void AssertInactiveClickOutput()
        {
            string[] expected = mode switch
            {
                "both" or "both-after-delayed-close" or "activation-delivered-late" =>
                [
                    "W01",
                    "W11",
                ],
                "switch-only" or "release-outside-button" => ["W01"],
                "no-result" => [],
                _ => ["W11"],
            };
            AssertInactiveClickOutput(expected, hidden: true);
        }

        internal void ReplayDelayedActivation()
        {
            var hit = new WindowClosePolicy.ClickTarget(target, true, false);
            detector.Mouse(new(WM_LBUTTONDOWN, hit, new(100, at)) { SwitchEligible = true });
            bool slowRelease = mode == "slow-release";
            if (slowRelease)
                detector.ObserveActivation(new(11, target.Thread, target.Process, new(105, 110)));
            at = slowRelease ? 800 : 150;
            detector.Mouse(new(WM_LBUTTONUP, hit, new((uint)at, at)));
            if (!slowRelease)
                ObserveDelayedActivation();
            at = 950;
            detector.Destroy(new(11, target.Thread, false, new(slowRelease ? 850u : 200u, at)));
            at = 1620;
            detector.Poll(11, new(false, false, at));
            string[] expected = mode == "activation-after-destroy" ? ["W11"] : ["W01", "W11"];
            AssertInactiveClickOutput(expected, hidden: false);
        }

        private void ObserveDelayedActivation()
        {
            at = 910;
            uint tick = mode == "activation-after-destroy" ? 201u : 105u;
            uint process = mode == "slow-delivery" ? target.Process : 0;
            detector.ObserveActivation(new(11, target.Thread, process, new(tick, at)));
        }

        internal void ReplayHiddenBeforeActivation()
        {
            var hit = new WindowClosePolicy.ClickTarget(target, true, false);
            detector.Mouse(new(WM_LBUTTONDOWN, hit, new(100, at)) { SwitchEligible = true });
            at = 150;
            detector.Mouse(new(WM_LBUTTONUP, hit, new(150, at)));
            at = 210;
            detector.Lifecycle(new(EVENT_OBJECT_HIDE, 11, 200, target.Thread));
            if (mode == "destroy-pending-before-hide")
                detector.Destroy(new(11, target.Thread, true, new(220, 230)));
            at = 240;
            detector.Poll(11, new(true, true, at) { Visible = false });
            Equal(0, messages.Count);
            ReplayDestructionAfterHide();
            if (mode == "replaced-after-destroy")
            {
                detector.Poll(11, new(true, false, 740));
                Equal(1, messages.Count);
            }
            ReplayForegroundAfterHide();
            FinishHiddenActivationReplay();
        }

        private void ReplayDestructionAfterHide()
        {
            if (
                mode
                is "destroyed"
                    or "deferred-destroy"
                    or "after-hide-no-pid"
                    or "replaced-after-destroy"
            )
                detector.Destroy(new(11, target.Thread, mode == "deferred-destroy", new(220, 730)));
        }

        private void ReplayForegroundAfterHide()
        {
            if (mode == "reshown")
                detector.Lifecycle(new(EVENT_OBJECT_SHOW, 11, 230, target.Thread));
            uint foregroundTick = mode switch
            {
                "reshown" => 235u,
                "after-hide-no-pid" => 210u,
                _ => 105u,
            };
            uint process = mode == "reshown" ? target.Process : 0;
            detector.ObserveActivation(new(11, target.Thread, process, new(foregroundTick, 751)));
        }

        private void FinishHiddenActivationReplay()
        {
            if (mode is "deferred-destroy" or "destroy-pending-before-hide")
                Equal(0, messages.Count);
            bool destroyed =
                mode is "destroyed" or "deferred-destroy" or "destroy-pending-before-hide";
            if (destroyed)
                detector.Poll(11, new(false, false, 760));
            at = 1620;
            detector.Poll(11, new(!destroyed, !destroyed, at));
            AssertInactiveClickOutput(destroyed ? ["W01", "W11"] : ["W11"], hidden: true);
        }

        private void AssertInactiveClickOutput(string[] expected, bool hidden)
        {
            Equal(expected.Length == 0 ? 0 : 1, messages.Count);
            if (expected.Length == 0)
                return;
            var envelope = (CandidateEnvelope)messages.Single();
            var results = ((IndependentResultsEvidence)envelope.evidence).results;
            Equal(expected.Length, results.Count);
            Equal(expected.Contains("W01"), results.Any(proof => proof is IndependentSwitchProof));
            Equal(
                expected.Contains("W11"),
                results.Any(proof => proof is IndependentCloseProof close && close.hidden == hidden)
            );
            independentMouseSamples.Add(
                new
                {
                    line = System.Text.Json.JsonSerializer.Serialize(envelope),
                    expected,
                    origin = "mouse",
                }
            );
            detector.Destroy(new(11, target.Thread, false, new(170, at)));
            Equal(1, messages.Count);
        }

        internal void ReplayMixedButton()
        {
            var hit = new WindowClosePolicy.ClickTarget(target, true, true)
            {
                Accessibility = true,
            };
            detector.Mouse(new(WM_LBUTTONDOWN, hit, new(100, at)));
            at = 150;
            detector.Mouse(new(WM_LBUTTONUP, hit with { Accessibility = false }, new(150, at)));
            at = 15_150;
            detector.Destroy(new(11, 8, false, new((uint)at, at)));
            AssertProof(15_000, IndependentCloseRoute.CloseButton);
        }

        internal void ReplayOverlappingCloses()
        {
            ClickClose(target, accessible: false);
            at = 400;
            var other = target with { Handle = 12 };
            PressAltF4(other);
            RepeatCloseKeys(other);
            var third = target with { Handle = 13 };
            at = 600;
            PressAltF4(third);
            at = 13_000;
            foreach (var window in new[] { third, other, target })
                detector.Destroy(new(window.Handle, window.Thread, false, new((uint)at, at)));
            Equal(3, messages.Count);

            var envelopes = messages.Cast<CandidateEnvelope>().ToArray();
            for (int index = 0; index < envelopes.Length; index++)
            {
                Equal(3 - index, envelopes[index].transaction);
                Equal(index + 1, envelopes[index].sequence);
            }
            parallelCloseSamples = messages
                .Select(value => System.Text.Json.JsonSerializer.Serialize(value))
                .ToArray();
        }

        private void ClickClose(CloseWindow window, bool accessible)
        {
            var hit = new WindowClosePolicy.ClickTarget(window, true, true)
            {
                Accessibility = accessible,
            };
            detector.Mouse(new(WM_LBUTTONDOWN, hit, new((uint)at, at)));
            at += 50;
            detector.Mouse(new(WM_LBUTTONUP, hit, new((uint)at, at)));
        }

        internal void ReplayInterruption(string route)
        {
            if (mouse)
                ClickClose(target, route == "accessibility-close-button");
            else
                PressAltF4();
            detector.Lifecycle(new(EVENT_OBJECT_HIDE, 11, 500, 8));
            at = 600;
            InterruptWaitingClose();
            at = 15_300;
            uint tick = mode == "hard-deadline" ? 15_200u : 15_000u;
            detector.Destroy(new(11, 8, false, new(tick, at)));
            Equal(mode == "other-target" ? 1 : 0, messages.Count);
            Equal(false, detector.Tracks(11));
        }

        private void InterruptWaitingClose()
        {
            switch (mode)
            {
                case "same-target":
                case "other-target":
                case "unknown":
                    detector.Key(new(0x41, null, new(600, at)) { Down = true }, InterruptingWindow);
                    break;
                case "injected-release":
                    detector.Key(new(VK_F4, null, new(600, at)) { Injected = true });
                    break;
                case "stop":
                case "reset":
                    StopOrReset();
                    break;
                default:
                    ObserveWaitingWindowChange();
                    break;
            }
        }

        private void ObserveWaitingWindowChange()
        {
            switch (mode)
            {
                case "shown":
                    detector.Lifecycle(new(EVENT_OBJECT_SHOW, 11, 601, 8));
                    break;
                case "polled-visible":
                    detector.Poll(11, new(true, true, 15_250) { Visible = true });
                    break;
                case "modal":
                    detector.Foreground(11, new(12, true, false));
                    break;
                case "reuse":
                    detector.Poll(11, new(true, false, 610));
                    break;
            }
        }

        private nint InterruptingWindow() =>
            mode switch
            {
                "same-target" => 11,
                "other-target" => 12,
                _ => 0,
            };

        private void StopOrReset()
        {
            if (mode == "stop")
                detector.Stop();
            else
                detector.Start(1);
        }

        private void PressAltF4() => PressAltF4(target);

        private void PressAltF4(CloseWindow window)
        {
            detector.Key(
                new(VK_LMENU, window, new((uint)at - 1, at - 1)) { Down = true },
                () => window.Handle
            );
            detector.Key(
                new(VK_F4, window, new((uint)at, at)) { Down = true },
                () => window.Handle
            );
        }

        private void RepeatCloseKeys(CloseWindow window)
        {
            detector.Key(
                new(VK_F4, window, new((uint)++at, at)) { Down = true },
                () => target.Handle
            );
            detector.Key(new(VK_F4, null, new((uint)++at, at)));
            detector.Key(new(VK_LMENU, null, new((uint)++at, at)) { Down = true }, () => 0);
            detector.Key(new(VK_LMENU, null, new((uint)++at, at)));
        }

        internal void Interrupt()
        {
            InterruptBeforeClose();
            if (mouse || ReportsHideForKey())
                detector.Lifecycle(new(EVENT_OBJECT_HIDE, 11, 175));
            detector.Foreground(11, new(12, false, true));
        }

        private void InterruptBeforeClose()
        {
            switch (mode)
            {
                case "cancel":
                    detector.Cancel();
                    break;
                case "stop":
                case "reset":
                    StopOrReset();
                    break;
                case "lease":
                    session.Stop();
                    session.Start(1);
                    break;
                case "modal":
                    detector.Foreground(11, new(12, true, true));
                    break;
                case "injected":
                    detector.Key(new(0x41, null, new(170, 170)) { Down = true, Injected = true });
                    break;
                case "reuse":
                    detector.Lifecycle(new(EVENT_OBJECT_CREATE, 11, 170));
                    break;
            }
        }

        private bool ReportsHideForKey() =>
            !mode.StartsWith("delayed-callback") && mode != "deferred-timeout";

        internal void Destroy()
        {
            if (mode.StartsWith("delayed-callback"))
                DeliverLateDestroy();
            else if (mode != "hide")
                DeliverDestroy();
            Equal(CompletedAtDestroy ? 1 : 0, messages.Count);
        }

        private void DeliverDestroy()
        {
            at = mode == "timeout" ? 16_200 : 200;
            detector.Destroy(
                new(mode == "foreign" ? 12 : 11, 8, mode.StartsWith("deferred"), new(200, at))
            );
        }

        private void DeliverLateDestroy()
        {
            bool alive = mode == "delayed-callback-alive";
            at = 15_350;
            if (!alive)
                detector.Poll(11, new(false, false, at));
            at = 15_400;
            uint tick = mode == "delayed-callback-late-tick" ? 15_200u : 200u;
            detector.Destroy(new(11, 8, alive, new(tick, at)));
        }

        internal void Confirm()
        {
            if (!mode.StartsWith("deferred"))
                return;
            if (mode == "deferred-stop")
                detector.Stop();
            at = mode == "deferred-timeout" ? 16_200 : 210;
            detector.Poll(11, new(mode == "deferred-reuse", false, at));
        }

        internal void AssertOutput()
        {
            Equal(Accepted ? 1 : 0, messages.Count);
            if (Accepted)
                AssertProof();
            at = Accepted ? 220 : 16_200;
            detector.Poll(11, new(true, true, at));
            detector.Destroy(new(11, 8, false, new(220, at)));
            Equal(Accepted ? 1 : 0, messages.Count);
        }

        private void AssertProof(
            long? expectedAge = null,
            IndependentCloseRoute? expectedRoute = null,
            bool hidden = false
        )
        {
            Equal(true, detector.IsCloseInput(220));
            var envelope = (CandidateEnvelope)messages.Single();
            Equal("independent-results", envelope.route);
            var proof = (IndependentCloseProof)
                ((IndependentResultsEvidence)envelope.evidence).results.Single();
            Equal(!hidden, proof.destroyed);
            Equal(hidden, proof.hidden);
            if (expectedAge is not null || mode == "delayed-callback")
                Equal(expectedAge ?? (mouse ? 50L : 100L), proof.inputAgeMs);
            if (expectedRoute is { } route)
                Equal(route, proof.route);
            independentMouseSamples.Add(
                new
                {
                    line = System.Text.Json.JsonSerializer.Serialize(envelope),
                    expected = new[] { "W11" },
                    origin = mouse ? "mouse" : "key",
                }
            );
            detector.Mouse(
                new(WM_LBUTTONDOWN, new(target with { Handle = 12 }, false, false), new(220, 220))
                {
                    Injected = false,
                    Modifiers = false,
                }
            );
            Equal(false, detector.IsCloseInput(220));
        }
    }
}
