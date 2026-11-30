using static NativeMethods;

internal static class InactiveCaptionTests
{
    internal static List<object> Run(List<string> passed) => new Fixtures(passed).Run();

    private sealed class Fixtures(List<string> passed)
    {
        private readonly List<object> samples = new();
        private static readonly WindowState state = new(
            7,
            "ordinary-window",
            SW_SHOWNORMAL,
            false,
            new(0, 0, 1920, 1080)
        );
        private static readonly SwitchWindow foreground = new(12, 8);
        private static readonly SwitchWindow target = new(11, 7);
        private static readonly HashSet<string> completionModes =
        [
            "normal",
            "post-release-move",
            "state-before-release",
            "no-foreground",
            "old-event",
            "no-state",
        ];

        internal List<object> Run()
        {
            CheckButtons();
            CheckRejectedPresses();
            CheckFallback();
            CheckDragOwnership();
            CheckTargets();
            CheckSwitchNeutrality();
            CheckStyles();
            return samples;
        }

        private void Check(string name, bool ok)
        {
            if (!ok)
                throw new Exception("caption: " + name);
            passed.Add("caption: " + name);
        }

        private readonly record struct ButtonCase(bool Maximize, bool MaximizedStart, string Mode)
        {
            internal bool ExcludesRestore => Maximize && MaximizedStart;
            internal bool Expected =>
                completionModes.Contains(Mode) || (Mode == "foreign-window" && !Maximize);
            internal string? Terminal =>
                Mode == "no-state" ? null
                : Maximize ? "maximized"
                : "minimized";
        }

        private void CheckButtons()
        {
            foreach (bool maximize in new[] { false, true })
            foreach (bool maximizedStart in new[] { false, true })
            foreach (
                string mode in new[]
                {
                    "normal",
                    "post-release-move",
                    "late-release",
                    "state-before-release",
                    "no-foreground",
                    "no-state",
                    "no-release",
                    "injected",
                    "move",
                    "key",
                    "wrong-process",
                    "wrong-release",
                    "old-event",
                    "foreign-window",
                    "expired",
                    "stopped",
                }
            )
                CheckButton(new(maximize, maximizedStart, mode));
        }

        private void CheckButton(ButtonCase scenario)
        {
            var (maximize, maximizedStart, mode) = scenario;
            var p = new InactiveCaptionPolicy();
            var before = state with { Show = maximizedStart ? SW_SHOWMAXIMIZED : SW_SHOWNORMAL };
            bool started = p.Start(
                new(new(11, before, 0, 1), maximize ? HTMAXBUTTON : HTMINBUTTON, new(), 100),
                new(true, true, false)
            );
            string name = $"{maximize}/{maximizedStart}/{mode}";
            if (scenario.ExcludesRestore)
            {
                Check("restore excluded " + name, !started);
                return;
            }
            Check("started " + name, started);
            var after = ReplayButton(p, scenario, before);
            VerifyButton(p, scenario, (before, after));
        }

        private static WindowState ReplayButton(
            InactiveCaptionPolicy p,
            ButtonCase scenario,
            WindowState before
        )
        {
            var (maximize, _, mode) = scenario;
            if (mode != "no-foreground")
                p.Foreground(new(11, 11, mode == "old-event" ? 99u : 101u));
            var after = before with { Show = maximize ? SW_SHOWMAXIMIZED : SW_SHOWMINIMIZED };
            if (mode == "wrong-process")
                after = after with { Process = 8 };
            ApplyRelease(p, scenario, after);
            ObserveButtonOutcome(p, scenario, after);
            return after;
        }

        private static void ObserveButtonOutcome(
            InactiveCaptionPolicy p,
            ButtonCase scenario,
            WindowState after
        )
        {
            string mode = scenario.Mode;
            if (mode is "key" or "stopped")
                p.Cancel();
            if (mode != "no-state")
                p.State(new(after, 150));
            bool lostAfterMinimize = !scenario.Maximize && mode != "no-state";
            if (mode == "foreign-window" || lostAfterMinimize)
                p.Foreground(new(12, 12, 160));
        }

        private static void ApplyRelease(
            InactiveCaptionPolicy p,
            ButtonCase scenario,
            WindowState after
        )
        {
            string mode = scenario.Mode;
            if (mode == "state-before-release")
                p.State(new(after, 90));
            if (mode == "move")
                p.Mouse(new(0x200, new() { X = 5 }, 0, false), new(11, 7, 95));
            if (mode != "no-release")
                p.Mouse(
                    new(WM_LBUTTONUP, new(), mode == "injected" ? 1u : 0u, false),
                    new(mode == "wrong-release" ? 12 : 11, 7, mode == "late-release" ? 600 : 100)
                );
            if (mode == "post-release-move")
                p.Mouse(new(0x200, new() { X = 5 }, 0, false), new(11, 7, 160));
        }

        private void VerifyButton(
            InactiveCaptionPolicy p,
            ButtonCase scenario,
            (WindowState Before, WindowState After) states
        )
        {
            var (maximize, maximizedStart, mode) = scenario;
            var (before, after) = states;
            string name = $"{maximize}/{maximizedStart}/{mode}";
            var result = p.Poll(mode == "no-state" ? before : after, mode == "expired" ? 751 : 510);
            Check("result " + name, (result is not null) == scenario.Expected);
            if (result is { } completed)
            {
                Check("single result " + name, p.Poll(after, 520) is null);
                Check("terminal " + name, completed.Evidence.terminal == scenario.Terminal);
                Check(
                    "switch " + name,
                    completed.Evidence.switched == (mode is not ("no-foreground" or "old-event"))
                );
                if (mode == "normal")
                {
                    var wire = new CandidateSink(samples.Add);
                    wire.Start(1, 2);
                    wire.CaptionClick(
                        new(1, completed.Transaction, "2026-11-04"),
                        completed.Evidence
                    );
                    wire.Stop();
                    wire.CaptionClick(new(1, 2, "2026-11-04"), completed.Evidence);
                }
            }
        }

        private readonly record struct FallbackCase(uint Initial, string Mode)
        {
            internal string? Terminal
            {
                get
                {
                    if (Mode == "minimize")
                        return "minimized";
                    bool maximized = Mode == "maximize" && Initial == SW_SHOWNORMAL;
                    return maximized ? "maximized" : null;
                }
            }
        }

        private static uint FallbackShow(FallbackCase scenario) =>
            scenario.Mode switch
            {
                "body" => scenario.Initial,
                "minimize" or "no-activation" => SW_SHOWMINIMIZED,
                "maximize" => SW_SHOWMAXIMIZED,
                _ => SW_SHOWNORMAL,
            };

        private void CheckFallback()
        {
            foreach (uint initial in new[] { SW_SHOWNORMAL, SW_SHOWMAXIMIZED })
            foreach (
                string mode in new[]
                {
                    "maximize",
                    "minimize",
                    "body",
                    "restore",
                    "no-activation",
                    "drag",
                    "injected",
                    "wrong-release",
                    "late-release",
                }
            )
                CheckFallbackCase(new(initial, mode));
        }

        private void CheckFallbackCase(FallbackCase scenario)
        {
            var (initial, mode) = scenario;
            var p = new InactiveCaptionPolicy();
            var before = state with { Show = initial };
            Check(
                "unidentified physical click starts " + mode,
                p.Start(new(new(11, before, 0, 9), 1, new(), 100), new(true, true, false))
            );
            if (mode != "no-activation")
                p.Foreground(new(11, 11, 110));
            var after = before with { Show = FallbackShow(scenario) };
            ReplayFallback(p, scenario, after);
            VerifyFallback(p, scenario, after);
        }

        private static void ReplayFallback(
            InactiveCaptionPolicy p,
            FallbackCase scenario,
            WindowState after
        )
        {
            string mode = scenario.Mode;
            if (mode == "drag")
                p.Cancel(); // MOVESIZESTART transfers ownership to the existing tracker.
            p.Mouse(
                new(WM_LBUTTONUP, new(), mode == "injected" ? 1u : 0u, false),
                new(mode == "wrong-release" ? 12 : 11, 7, mode == "late-release" ? 501 : 100)
            );
            p.State(new(after, 150));
            if (after.Show == SW_SHOWMINIMIZED)
                p.Foreground(new(12, 12, 160));
        }

        private void VerifyFallback(
            InactiveCaptionPolicy p,
            FallbackCase scenario,
            WindowState after
        )
        {
            var (initial, mode) = scenario;
            var result = p.Poll(after, 510);
            bool good = mode is "maximize" or "minimize" or "body" or "restore";
            Check("fallback result " + initial + "/" + mode, (result is not null) == good);
            if (result is { } completed)
            {
                string? terminal = scenario.Terminal;
                Check("fallback terminal " + mode, completed.Evidence.terminal == terminal);
                Check("fallback switch " + mode, completed.Evidence.switched);
                if (terminal is not null)
                {
                    var wire = new CandidateSink(samples.Add);
                    wire.Start(1, 2);
                    wire.CaptionClick(
                        new(1, completed.Transaction, "2026-11-04"),
                        completed.Evidence
                    );
                }
            }
        }

        private void CheckRejectedPresses()
        {
            foreach (
                string mode in new[]
                {
                    "active",
                    "injected",
                    "modifier",
                    "unknown-button",
                    "minimized",
                }
            )
            {
                var p = new InactiveCaptionPolicy();
                Check(
                    "reject " + mode,
                    !p.Start(
                        new(
                            new(
                                11,
                                mode == "minimized"
                                    ? state with
                                    {
                                        Show = SW_SHOWMINIMIZED,
                                    }
                                    : state,
                                0,
                                1
                            ),
                            mode == "unknown-button" ? HTCAPTION : HTMINBUTTON,
                            new(),
                            100
                        ),
                        new(mode != "active", mode != "injected", mode == "modifier")
                    )
                );
            }
        }

        private void CheckDragOwnership()
        {
            var dragTracker = new CandidateTracker();
            dragTracker.Reset(1);
            dragTracker.Mouse(new(0, 11, 0, state, 1, new(), 500, 0, false, false));
            var dragClick = new InactiveCaptionPolicy();
            Check(
                "fallback retains shadow drag tracking",
                dragClick.Start(new(new(11, state, 0, 9), 1, new(), 100), new(true, true, false))
                    && dragClick.Fallback
            );
            dragTracker.ForegroundChanged(11);
            dragClick.Cancel(); // Same ownership handoff as Observer's MOVESIZESTART.
            dragTracker.CancelMouseState(); // Cancel shadow click evidence without losing the drag press.
            dragTracker.MoveStart(11, 30);
            Check(
                "custom surface drag keeps its candidate",
                dragTracker.HasDrag && !dragClick.Pending
            );
        }

        private void CheckTargets()
        {
            Check(
                "captionless click eligible",
                InactiveCaptionPolicy.EligiblePress(true, foreground, target, 7)
            );
            Check(
                "same window rejected",
                !InactiveCaptionPolicy.EligiblePress(true, target, target, 7)
            );
            Check(
                "unknown foreground rejected",
                !InactiveCaptionPolicy.EligiblePress(true, null, target, 7)
            );
            Check(
                "process mismatch rejected",
                !InactiveCaptionPolicy.EligiblePress(true, foreground, target, 9)
            );
            Check(
                "nonneutral rejected",
                !InactiveCaptionPolicy.EligiblePress(false, foreground, target, 7)
            );
        }

        private void CheckSwitchNeutrality()
        {
            var switching = new WindowSwitchPolicy();
            Check("initial not ready", !switching.CanStartMouse);
            switching.Neutral(new(0, 0, true));
            Check("neutral ready", switching.CanStartMouse);
            switching.Mouse(new(0, 0, WM_LBUTTONDOWN, target, foreground, false, false));
            Check("pending press not reusable", !switching.CanStartMouse);
            switching.Cancel();
            Check("cancel needs neutral", !switching.CanStartMouse);
        }

        private void CheckStyles()
        {
            Check(
                "ordinary W01 still requires caption",
                !WindowSwitchPolicy.AllowsStyle(0x10000000, 0, false)
            );
            Check(
                "compound accepts no caption",
                WindowSwitchPolicy.AllowsStyle(0x10000000, 0, false, false)
            );
            foreach (
                var styles in new (long? Style, long? Extended, bool? Cloaked)[]
                {
                    (null, 0, false),
                    (0x10000000, null, false),
                    (0x50000000, 0, false),
                    (0x10000000, 0x80, false),
                    (0x10000000, 0x08000000, false),
                    (0x10000000, 0, true),
                    (0x10000000, 0, null),
                }
            )
                Check(
                    "compound retains style safety",
                    !WindowSwitchPolicy.AllowsStyle(
                        styles.Style,
                        styles.Extended,
                        styles.Cloaked,
                        false
                    )
                );
        }
    }
}
