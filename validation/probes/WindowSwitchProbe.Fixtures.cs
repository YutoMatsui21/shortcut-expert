namespace ShortcutExpert.Validation
{
    using System;
    using System.Collections.Generic;

    partial class WindowSwitchProbe
    {
        static int checks;

        static void Check(bool condition, string label)
        {
            checks++;
            if (!condition)
                throw new Exception("Self-test: " + label);
        }

        static SwitchKey KeyDown(string kind, long at)
        {
            return new SwitchKey
            {
                Kind = kind,
                Down = true,
                At = at,
            };
        }

        static SwitchKey KeyUp(string kind, long at)
        {
            return new SwitchKey { Kind = kind, At = at };
        }

        static Policy AltTrial(int tabs)
        {
            Policy p = new Policy("A");
            p.Key(KeyDown("alt", 0));
            for (int i = 0; i < tabs; i++)
            {
                p.Key(KeyDown("tab", 10 + i * 20));
                p.Key(KeyUp("tab", 20 + i * 20));
            }
            p.Key(KeyUp("alt", 100));
            return p;
        }

        static void SelfTest()
        {
            VerifyClickAndTaskbar();
            VerifyTaskbarExclusions();
            VerifyKeyboardSwitch();
            VerifyInputConflicts();
            VerifyForegroundAgreement();
            VerifyStopLabels();
            Console.WriteLine(
                "WINDOW_SWITCH_SELF_TEST_OK ("
                    + checks
                    + " fixture checks; no hooks or live observation)"
            );
        }

        static void VerifyStopLabels()
        {
            policy = new Policy("A");
            var cases = new Dictionary<FinishCause, string>
            {
                { FinishCause.Button, "finish-button" },
                { FinishCause.PanelClick, "panel-click" },
                { FinishCause.PanelClose, "panel-close" },
                { FinishCause.TrialTimeout, "trial-timeout" },
            };
            foreach (var fixture in cases)
            {
                var record = TrialRecord(fixture.Key, new ObservedWindow(), "unknown", "fixture");
                var row =
                    (Dictionary<string, object>)json.DeserializeObject(json.Serialize(record));
                Check(Equals(row["stop"], fixture.Value), "serialized stop label " + fixture.Value);
            }
        }

        static readonly SwitchPress clickA = new SwitchPress { Target = "A", Ordinary = true };
        static readonly SwitchPress clickB = new SwitchPress { Target = "B", Ordinary = true };
        static readonly SwitchTarget resultB = new SwitchTarget
        {
            Alias = "B",
            Ordinary = true,
            At = 400,
        };

        static void VerifyClickAndTaskbar()
        {
            Policy p = new Policy("A");
            p.MouseDown(clickB);
            p.Foreground(
                new SwitchTarget
                {
                    Alias = "B",
                    Ordinary = true,
                    At = 5,
                }
            );
            p.MouseRelease(new SwitchTarget { Alias = "B", At = 10 });
            Check(p.Result(resultB) == "mouse", "direct click");
            p = new Policy("A");
            p.MouseDown(clickA);
            p.MouseRelease(new SwitchTarget { Alias = "A", At = 10 });
            Check(
                p.Result(
                    new SwitchTarget
                    {
                        Alias = "A",
                        Ordinary = true,
                        At = 400,
                    }
                ) == "excluded",
                "same window"
            );
            p = new Policy("A");
            p.Foreground(
                new SwitchTarget
                {
                    Alias = "B",
                    Ordinary = true,
                    At = 5,
                }
            );
            Check(p.Result(resultB) == "unknown", "program foreground");
            VerifyClickRejections();
        }

        static void VerifyClickRejections()
        {
            var p = new Policy("A");
            p.MouseDown(clickB);
            p.Foreground(
                new SwitchTarget
                {
                    Alias = "C",
                    Ordinary = true,
                    At = 5,
                }
            );
            p.MouseRelease(new SwitchTarget { Alias = "B", At = 10 });
            Check(
                p.Result(
                    new SwitchTarget
                    {
                        Alias = "C",
                        Ordinary = true,
                        At = 400,
                    }
                ) == "unknown",
                "mismatch"
            );
            p = new Policy("A");
            p.MouseDown(clickB);
            p.Foreground(
                new SwitchTarget
                {
                    Alias = "B",
                    Ordinary = true,
                    At = 1600,
                }
            );
            p.MouseRelease(new SwitchTarget { Alias = "B", At = 1700 });
            Check(
                p.Result(
                    new SwitchTarget
                    {
                        Alias = "B",
                        Ordinary = true,
                        At = 1800,
                    }
                ) == "unknown",
                "mouse expiry"
            );
        }

        static void VerifyTaskbarExclusions()
        {
            var p = new Policy("A");
            p.MouseDown(new SwitchPress { Target = "taskbar", Taskbar = true });
            p.Foreground(
                new SwitchTarget
                {
                    Alias = "B",
                    Ordinary = true,
                    At = 5,
                }
            );
            Check(p.Result(resultB) == "excluded", "W12 taskbar");
            p = new Policy("A");
            p.Key(KeyDown("win", 0));
            p.Key(KeyDown("other", 1));
            p.Foreground(
                new SwitchTarget
                {
                    Alias = "B",
                    Ordinary = true,
                    At = 5,
                }
            );
            Check(p.Result(resultB) == "excluded", "W12 Win digit");
        }

        static void VerifyKeyboardSwitch()
        {
            var p = AltTrial(1);
            Check(p.Result(resultB) == "key", "Alt Tab");
            p = AltTrial(3);
            Check(
                p.Tabs == 3
                    && p.Result(
                        new SwitchTarget
                        {
                            Alias = "C",
                            Ordinary = true,
                            At = 400,
                        }
                    ) == "key",
                "multiple Tab one result"
            );
            p = AltTrial(1);
            Check(
                p.Result(
                    new SwitchTarget
                    {
                        Alias = "A",
                        Ordinary = true,
                        At = 400,
                    }
                ) == "excluded",
                "return to origin"
            );
            p = AltTrial(1);
            p.Key(KeyDown("esc", 200));
            Check(p.Result(resultB) == "excluded", "Esc");
            p = AltTrial(1);
            p.MouseDown(
                new SwitchPress
                {
                    Target = "B",
                    Ordinary = true,
                    At = 200,
                }
            );
            Check(
                p.Result(
                    new SwitchTarget
                    {
                        Alias = "B",
                        Ordinary = true,
                        At = 500,
                    }
                ) == "unknown",
                "switcher mouse"
            );
            p = AltTrial(1);
            p.Key(KeyDown("other", 200));
            Check(
                p.Result(
                    new SwitchTarget
                    {
                        Alias = "B",
                        Ordinary = true,
                        At = 500,
                    }
                ) == "unknown",
                "modifier/other"
            );
            VerifyKeyboardOutcomeBoundaries();
        }

        static void VerifyKeyboardOutcomeBoundaries()
        {
            var p = AltTrial(1);
            Check(
                p.Result(new SwitchTarget { Alias = "external", At = 500 }) == "unknown",
                "external/popup/Edge tabs"
            );
            p = AltTrial(1);
            Check(
                p.Result(
                    new SwitchTarget
                    {
                        Alias = "B",
                        Ordinary = true,
                        At = 2300,
                    }
                ) == "unknown",
                "key expiry"
            );
            p = AltTrial(1);
            Check(
                p.Result(
                    new SwitchTarget
                    {
                        Alias = "B",
                        Ordinary = true,
                        At = 200,
                    }
                ) == "unknown",
                "settle too soon"
            );
        }

        static void VerifyInputConflicts()
        {
            var p = new Policy("A");
            p.Key(
                new SwitchKey
                {
                    Kind = "alt",
                    Down = true,
                    Injected = true,
                }
            );
            p.Key(KeyDown("tab", 1));
            Check(p.Result(resultB) == "unknown", "injected modifier");
            p = new Policy("A");
            p.MouseDown(
                new SwitchPress
                {
                    Target = "B",
                    Ordinary = true,
                    Injected = true,
                }
            );
            Check(p.Result(resultB) == "unknown", "injected click");
            p = new Policy("A");
            p.MouseDown(clickB);
            p.MouseRelease(new SwitchTarget { Alias = "C", At = 20 });
            Check(p.Result(resultB) == "unknown", "release mismatch");
            p = new Policy("A");
            p.Key(KeyDown("tab", 0));
            Check(p.Result(resultB) == "unknown", "Tab without Alt");
            p = new Policy("A");
            p.Key(KeyDown("alt", 0));
            p.Key(KeyDown("tab", 1));
            p.Key(KeyDown("tab", 2));
            Check(p.Tabs == 1, "Tab repeat");
            VerifySettlingConflicts();
        }

        static void VerifySettlingConflicts()
        {
            var p = AltTrial(1);
            p.Foreground(new SwitchTarget { Alias = "shell", At = 50 });
            Check(p.Result(resultB) == "key", "Shell intermediate");
            p = AltTrial(1);
            p.Key(KeyDown("alt", 200));
            Check(
                p.Result(
                    new SwitchTarget
                    {
                        Alias = "B",
                        Ordinary = true,
                        At = 500,
                    }
                ) == "unknown",
                "second Alt while settling"
            );
            p = new Policy("A");
            p.MouseDown(clickB);
            p.Foreground(
                new SwitchTarget
                {
                    Alias = "B",
                    Ordinary = true,
                    At = 5,
                }
            );
            p.MouseRelease(new SwitchTarget { Alias = "B", At = 10 });
            p.Key(KeyDown("alt", 50));
            Check(p.Result(resultB) == "unknown", "Alt during mouse settling");
            p = AltTrial(1);
            p.Invalidate("stopped-before-settle");
            Check(p.Result(resultB) == "unknown", "early stop cannot adopt");
            p = AltTrial(1);
            p.Invalidate("unsupported-or-competing-mouse");
            Check(p.Result(resultB) == "unknown", "auxiliary button conflict");
        }

        static void VerifyForegroundAgreement()
        {
            var p = AltTrial(1);
            Check(
                p.ObserveForeground(
                    new ForegroundSample
                    {
                        Event = new SwitchTarget
                        {
                            Alias = "B",
                            Ordinary = true,
                            At = 200,
                        },
                        Current = "B",
                    }
                ),
                "current foreground corroborates event"
            );
            Check(
                !p.ObserveForeground(
                    new ForegroundSample
                    {
                        Event = new SwitchTarget { Alias = "shell", At = 210 },
                        Current = "B",
                    }
                )
                    && p.Result(
                        new SwitchTarget
                        {
                            Alias = "B",
                            Ordinary = true,
                            At = 500,
                        }
                    ) == "key",
                "late Shell event does not replace current B"
            );
            p = new Policy("A");
            p.MouseDown(clickB);
            p.MouseRelease(new SwitchTarget { Alias = "B", At = 10 });
            Check(
                !p.ObserveForeground(
                    new ForegroundSample
                    {
                        Event = new SwitchTarget
                        {
                            Alias = "B",
                            Ordinary = true,
                            At = 20,
                        },
                        Current = "C",
                    }
                )
                    && p.Result(resultB) == "unknown",
                "stale target event cannot prove click result"
            );
        }
    }
}
