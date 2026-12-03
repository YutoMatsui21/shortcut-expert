using static NativeMethods;

internal static class WindowCloseTests
{
    internal static List<object> Run(List<string> passed)
    {
        var samples = new List<object>();
        CheckUnifiedDeadline(passed);
        CheckMouseReleaseDeadline(passed);
        CheckCompletion(samples, passed);
        CheckMouseCancellation(passed);
        CheckKeyCancellation(passed);
        CheckTimingAndDeparture(passed);
        CheckTargetChanges(passed);
        CheckHideAndDestroy(passed);
        CheckDeferredCompletion(passed);
        CheckDeferredDeliveryGrace(passed);
        CheckDeferredCancellation(passed);
        CheckCaptionFallback(passed);
        CheckCustomCaption(passed);
        CheckVerifiedCloseRectangle(passed);
        return samples;
    }

    private static readonly CloseWindow a = new(11, 7, 8, new(-1920, 0, 1920, 1080));
    private static readonly CloseWindow b = a with { Handle = 12 };

    private enum CloseInput
    {
        NativeClick,
        AccessibleClick,
        AltF4,
    }

    private static void Check(List<string> passed, string name, bool ok)
    {
        if (!ok)
            throw new Exception(name);
        passed.Add("close: " + name);
    }

    private static WindowClosePolicy Begin(bool mouse, uint tick = 100) =>
        Begin(mouse ? CloseInput.NativeClick : CloseInput.AltF4, tick);

    private static WindowClosePolicy Begin(CloseInput route, uint tick = 100)
    {
        var policy = new WindowClosePolicy();
        policy.Neutral();
        if (route != CloseInput.AltF4)
            policy.Mouse(new(WM_LBUTTONDOWN, Hit(route), new(tick, 100)));
        else
        {
            policy.Key(new(VK_LMENU, a, new(tick - 1, 99)) { Down = true, Injected = false });
            policy.Key(new(VK_F4, a, new(tick, 100)) { Down = true, Injected = false });
        }
        return policy;
    }

    private static WindowClosePolicy.ClickTarget Hit(CloseInput route) =>
        new(a, true, true) { Accessibility = route == CloseInput.AccessibleClick };

    private static void Release(
        WindowClosePolicy policy,
        CloseInput route = CloseInput.NativeClick
    ) => policy.Mouse(new(WM_LBUTTONUP, Hit(route), new(150, 150)));

    private static void CheckUnifiedDeadline(List<string> passed)
    {
        foreach (var route in Enum.GetValues<CloseInput>())
        foreach (uint age in new[] { 14_999u, 15_000u, 15_001u })
        {
            CheckDeadline(passed, route, age, hidden: false);
            CheckDeadline(passed, route, age, hidden: true);
        }
    }

    private static void CheckDeadline(List<string> passed, CloseInput route, uint age, bool hidden)
    {
        var policy = Begin(route);
        bool mouse = route != CloseInput.AltF4;
        if (mouse)
            Release(policy, route);
        uint closeTick = (mouse ? 150u : 100u) + age;
        var result = DeliverClose(policy, hidden, new(closeTick, closeTick + 120));
        Check(
            passed,
            $"15s deadline {route} hidden={hidden} age={age}",
            age <= 15_000 ? result?.Age == age : result is null
        );
    }

    private static WindowClosePolicy.CloseCompletion? DeliverClose(
        WindowClosePolicy policy,
        bool hidden,
        WindowClosePolicy.Timestamp time
    )
    {
        if (!hidden)
            return policy.Destroy(new(11, 8, false, time));
        policy.Lifecycle(new(EVENT_OBJECT_HIDE, 11, time.Tick, 8));
        return policy.Poll(new(true, true, time.At) { Visible = false });
    }

    private static void CheckMouseReleaseDeadline(List<string> passed)
    {
        foreach (uint release in new[] { 1100u, 1101u })
        {
            var policy = Begin(true);
            policy.Mouse(new(WM_LBUTTONUP, Hit(CloseInput.NativeClick), new(release, release)));
            var close = policy.Destroy(new(11, 8, false, new(release + 1, release + 1)));
            Check(
                passed,
                $"mouse release at tick {release}",
                (close is not null) == (release == 1100)
            );
        }
    }

    private static void CheckCompletion(List<object> samples, List<string> passed)
    {
        foreach (bool mouse in new[] { true, false })
        {
            var p = Begin(mouse);
            if (mouse)
                Release(p);
            Check(passed, "request alone emits nothing " + mouse, p.Target == a);
            Check(
                passed,
                "other window destroy cannot complete " + mouse,
                p.Destroy(new(12, 8, false, new(200, 200))) is null && p.Target == a
            );
            var result = p.Destroy(new(11, 8, false, new(200, 200)));
            Check(
                passed,
                "same target destroyed " + mouse,
                result is not null
                    && result.Origin == (mouse ? "mouse" : "key")
                    && result.Monitor == a.Monitor
            );
            Check(
                passed,
                "duplicate destroy " + mouse,
                p.Destroy(new(11, 8, false, new(201, 201))) is null
            );
            RecordCloseCandidate(samples, passed, mouse, result);
        }
    }

    private static void RecordCloseCandidate(
        List<object> samples,
        List<string> passed,
        bool mouse,
        WindowClosePolicy.CloseCompletion? result
    )
    {
        var messages = new List<object>();
        var protocol = new CandidateSink(messages.Add);
        protocol.Start(1, 2);
        protocol.Close(
            new(1, mouse ? 3000 : 3001, "2026-10-28"),
            result!.Origin,
            new(true, true, result.EvidenceAge, result.Monitor)
        );
        // Samples from independent protocols are joined after the earlier suites in TS.
        samples.Add(
            new
            {
                candidate = ((CandidateEnvelope)messages.Single()) with
                {
                    sequence = mouse ? 3000 : 3001,
                },
                expected = "W11",
            }
        );
        protocol.Stop();
        protocol.Close(
            new(1, 2, "2026-10-28"),
            result.Origin,
            new(true, true, result.EvidenceAge, result.Monitor)
        );
        Check(passed, "stopped protocol cannot emit " + mouse, messages.Count == 1);
    }

    private static void CheckMouseCancellation(List<string> passed)
    {
        foreach (
            string reason in new[]
            {
                "unreleased",
                "cancel",
                "identity-change",
                "timeout",
                "negative-age",
                "stale-tick",
                "future-tick",
                "thread",
                "mixed-key",
                "injected",
                "release-outside",
                "release-other",
                "release-modifier",
                "release-injected",
                "restart",
                "program",
            }
        )
        {
            var p = Begin(true);
            ApplyMouseCancellation(reason, ref p);
            Check(
                passed,
                reason,
                p.Destroy(
                    new(
                        11,
                        reason == "thread" ? 9u : 8u,
                        false,
                        new(
                            reason == "stale-tick" ? 99u
                                : reason == "future-tick" ? 15_151u
                                : 200u,
                            reason == "negative-age" ? 99 : 200
                        )
                    )
                )
                    is null
            );
        }
    }

    private static void ApplyMouseCancellation(string reason, ref WindowClosePolicy p)
    {
        if (reason != "unreleased" && !reason.StartsWith("release-"))
            Release(p);
        if (reason is "restart" or "program")
        {
            p = new();
            p.Neutral();
            return;
        }
        ApplyMouseInterruption(reason, p);
    }

    private static void ApplyMouseInterruption(string reason, WindowClosePolicy p)
    {
        switch (reason)
        {
            case "cancel":
                p.Cancel();
                break;
            case "identity-change":
                p.Poll(new(true, false, 180));
                break;
            case "timeout":
                p.Poll(new(true, true, 16_151));
                break;
            case "mixed-key":
                p.Key(new(0x41, a, new(160, 160)) { Down = true, Injected = false });
                break;
            case "injected":
                p.Key(new(VK_F4, a, new(160, 160)) { Down = true, Injected = true });
                break;
            default:
                ApplyReleaseConflict(reason, p);
                break;
        }
    }

    private static void ApplyReleaseConflict(string reason, WindowClosePolicy p)
    {
        switch (reason)
        {
            case "release-outside":
                p.Mouse(new(WM_LBUTTONUP, new(a, false, true), new(160, 160)));
                break;
            case "release-other":
                p.Mouse(new(WM_LBUTTONUP, new(b, true, true), new(160, 160)));
                break;
            case "release-modifier":
                p.Mouse(
                    new(WM_LBUTTONUP, new(a, true, true), new(160, 160))
                    {
                        Injected = false,
                        Modifiers = true,
                    }
                );
                break;
            case "release-injected":
                p.Mouse(
                    new(WM_LBUTTONUP, new(a, true, true), new(160, 160))
                    {
                        Injected = true,
                        Modifiers = false,
                    }
                );
                break;
        }
    }

    private static void CheckKeyCancellation(List<string> passed)
    {
        foreach (string reason in new[] { "ctrl", "shift", "injected", "held-at-start" })
        {
            var p = reason == "held-at-start" ? new WindowClosePolicy() : Begin(false);
            ApplyKeyCancellation(reason, p);
            Check(passed, "Alt+F4 " + reason, p.Destroy(new(11, 8, false, new(200, 200))) is null);
        }
    }

    private static void ApplyKeyCancellation(string reason, WindowClosePolicy p)
    {
        if (reason == "ctrl")
            p.Key(new(VK_CONTROL, a, new(160, 160)) { Down = true, Injected = false });
        if (reason == "shift")
            p.Key(new(VK_SHIFT, a, new(160, 160)) { Down = true, Injected = false });
        if (reason == "injected")
            p.Key(new(VK_F4, a, new(160, 160)) { Down = true, Injected = true });
    }

    private static void CheckTimingAndDeparture(List<string> passed)
    {
        var wrapped = Begin(false, uint.MaxValue - 10);
        Check(
            passed,
            "native tick wrap",
            wrapped.Destroy(new(11, 8, false, new(5, 120))) is not null
        );
        var departure = Begin(false);
        departure.Foreground(new(12, false, true));
        Check(
            passed,
            "close activates B while A exists before destroy",
            departure.Destroy(new(11, 8, false, new(200, 200))) is not null
        );
    }

    private static void CheckTargetChanges(List<string> passed)
    {
        foreach (string mode in new[] { "modal", "disabled", "recreated" })
        {
            var p = Begin(false);
            if (mode == "modal")
                p.Foreground(new(12, true, true));
            if (mode == "disabled")
                p.Foreground(new(12, false, false));
            if (mode == "recreated")
                p.Lifecycle(new(EVENT_OBJECT_CREATE, 11, 160));
            Check(
                passed,
                mode + " cancellation is latched before destroy",
                p.Destroy(new(11, 8, false, new(200, 200))) is null
            );
        }
    }

    private static void CheckHideAndDestroy(List<string> passed)
    {
        foreach (bool mouse in new[] { true, false })
        {
            var p = Begin(mouse);
            if (mouse)
                Release(p);
            p.Lifecycle(new(EVENT_OBJECT_HIDE, 11, 160));
            p.Poll(new(true, true, 170)); // Same hidden HWND/process/thread, before DESTROY.
            p.Foreground(new(12, false, true));
            Check(
                passed,
                "observed normal close hide-before-destroy " + mouse,
                p.Destroy(new(11, 8, false, new(180, 180))) is not null
            );
        }
        var hideOnly = Begin(false);
        hideOnly.Lifecycle(new(EVENT_OBJECT_HIDE, 11, 160));
        hideOnly.Poll(new(true, true, 180));
        Check(
            passed,
            "hide-only cannot complete without DESTROY",
            hideOnly.Poll(new(false, false, 190)) is null
        );
        hideOnly.Poll(new(true, true, 16_101));
        Check(
            passed,
            "hide-only expires and cannot revive",
            hideOnly.Destroy(new(11, 8, false, new(200, 16_102))) is null
        );
        var oldHide = Begin(false);
        oldHide.Lifecycle(new(EVENT_OBJECT_HIDE, 11, 99));
        Check(
            passed,
            "stale hide cannot cancel new input",
            oldHide.Destroy(new(11, 8, false, new(200, 200))) is not null
        );
        var released = Begin(false);
        released.Key(new(VK_F4, a, new(110, 110)) { Down = false, Injected = false });
        released.Key(new(VK_LMENU, a, new(120, 120)) { Down = false, Injected = false });
        Check(
            passed,
            "ordinary key releases preserve result",
            released.Destroy(new(11, 8, false, new(200, 200))) is not null
        );
    }

    private static void CheckDeferredCompletion(List<string> passed)
    {
        foreach (bool mouse in new[] { true, false })
        {
            var p = Begin(mouse);
            if (mouse)
                Release(p);
            p.Lifecycle(new(EVENT_OBJECT_HIDE, 11, 160));
            p.Foreground(new(12, false, true));
            Check(
                passed,
                "DESTROY while HWND still exists waits " + mouse,
                p.Destroy(new(11, 8, true, new(180, 180))) is null && p.Target == a
            );
            Check(
                passed,
                "surviving HWND is not a close " + mouse,
                p.Poll(new(true, true, 190)) is null
            );
            Check(
                passed,
                "observed DESTROY plus eventual HWND disappearance " + mouse,
                p.Poll(new(false, false, 200)) is not null
            );
            Check(
                passed,
                "confirmation emits once " + mouse,
                p.Poll(new(false, false, 210)) is null
            );
        }
    }

    private static void CheckDeferredCancellation(List<string> passed)
    {
        foreach (string mode in new[] { "reuse", "create", "timeout", "stop", "no-destroy" })
        {
            var p = Begin(false);
            if (mode != "no-destroy")
                p.Destroy(new(11, 8, true, new(180, 180)));
            if (mode == "create")
                p.Lifecycle(new(EVENT_OBJECT_CREATE, 11, 190));
            if (mode == "stop")
                p = new();
            Check(
                passed,
                "deferred confirmation rejects " + mode,
                p.Poll(new(mode == "reuse", false, mode == "timeout" ? 16_101 : 200)) is null
            );
            if (mode == "reuse")
                Check(
                    passed,
                    "reuse cancellation is latched",
                    p.Poll(new(false, false, 210)) is null
                );
        }
    }

    private static void CheckDeferredDeliveryGrace(List<string> passed)
    {
        var policy = Begin(false);
        var destroy = new WindowClosePolicy.DestroyEvent(11, 8, true, new(15_100, 15_150));
        Check(passed, "on-time DESTROY awaits disappearance", policy.Destroy(destroy) is null);
        Check(
            passed,
            "a pending DESTROY can survive a visible poll during confirmation grace",
            policy.Poll(new(true, true, 15_170) { Visible = true }) is null && policy.Target == a
        );
        Check(
            passed,
            "disappearance at the grace boundary uses the on-time event tick",
            policy.Poll(new(false, false, 16_100))?.Age == 15_000
        );
    }

    private static void CheckCaptionFallback(List<string> passed)
    {
        var title = new TitleInfo { State = new uint[6], Bounds = new Rect[6] };
        var rect = new Rect { Right = 300, Bottom = 200 };
        var point = new Point { X = 280, Y = 10 };
        Check(
            passed,
            "hit-test fallback cannot prove window close",
            !WindowCaption.CloseButton(new(title, rect, point))
        );
        Check(
            passed,
            "explicit identity-verified root HTCLOSE replaces absent custom button geometry",
            WindowCaption.CloseButton(new(title, rect, point), rootCloseConfirmed: true)
        );
        foreach (int hit in new[] { 1, 0, -1, HTCAPTION, HTMAXBUTTON, HTMINBUTTON, 10, 12 })
            Check(
                passed,
                "client/tab/resize/unknown cannot prove root close " + hit,
                !WindowCaption.VerifiedRootClose(hit, true, true, true)
            );
        foreach (string mismatch in new[] { "root", "process", "thread" })
            Check(
                passed,
                "root close rejects changed " + mismatch,
                !WindowCaption.VerifiedRootClose(
                    HTCLOSE,
                    mismatch != "root",
                    mismatch != "process",
                    mismatch != "thread"
                )
            );
        Check(
            passed,
            "matching root close proof",
            WindowCaption.VerifiedRootClose(HTCLOSE, true, true, true)
        );
    }

    private static void CheckCustomCaption(List<string> passed)
    {
        var rect = new Rect { Right = 300, Bottom = 200 };
        var point = new Point { X = 280, Y = 10 };
        foreach (bool missingGeometry in new[] { false, true })
        {
            var custom = new TitleInfo { State = new uint[6], Bounds = new Rect[6] };
            if (!missingGeometry)
                custom.Bounds[3] = new Rect
                {
                    Left = 220,
                    Right = 250,
                    Bottom = 30,
                };
            foreach (bool proof in new[] { false, true })
            {
                bool button = WindowCaption.CloseButton(
                    new(custom, rect, point),
                    rootCloseConfirmed: proof
                );
                Check(
                    passed,
                    "custom geometry requires proof " + missingGeometry + proof,
                    button == proof
                );
                var policy = new WindowClosePolicy();
                policy.Neutral();
                policy.Mouse(new(WM_LBUTTONDOWN, new(a, button, true), new(100, 100)));
                policy.Mouse(new(WM_LBUTTONUP, new(a, button, true), new(150, 150)));
                Check(
                    passed,
                    "custom close still requires same-target destroy " + missingGeometry + proof,
                    (policy.Destroy(new(11, 8, false, new(200, 200))) is not null) == proof
                );
            }
        }
    }

    private static void CheckVerifiedCloseRectangle(List<string> passed)
    {
        var title = new TitleInfo { State = new uint[6], Bounds = new Rect[6] };
        var rect = new Rect { Right = 300, Bottom = 200 };
        var point = new Point { X = 280, Y = 10 };
        title.Bounds[3] = new Rect
        {
            Left = 220,
            Right = 250,
            Bottom = 30,
        };
        title.Bounds[5] = new Rect
        {
            Left = 250,
            Right = 300,
            Bottom = 30,
        };
        Check(
            passed,
            "verified close rectangle",
            WindowCaption.CloseButton(new(title, rect, point))
        );
        Check(
            passed,
            "tab close outside window close",
            !WindowCaption.CloseButton(new(title, rect, new Point { X = 200, Y = 50 }))
        );
        Check(
            passed,
            "valid geometry cannot be bypassed by root proof",
            !WindowCaption.CloseButton(
                new(title, rect, new Point { X = 200, Y = 50 }),
                rootCloseConfirmed: true
            )
        );
        title.State[5] = 1;
        Check(passed, "disabled close", !WindowCaption.CloseButton(new(title, rect, point)));
        Check(
            passed,
            "valid geometry disabled state retains priority",
            !WindowCaption.CloseButton(new(title, rect, point), rootCloseConfirmed: true)
        );
    }
}
