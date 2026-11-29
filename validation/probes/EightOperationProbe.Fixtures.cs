namespace ShortcutExpert.Validation
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Drawing;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Web.Script.Serialization;
    using System.Windows.Forms;

    partial class EightOperationProbe
    {
        static void SelfTest()
        {
            int n = 0;
            Action<bool> check = b =>
            {
                if (!b)
                    throw new Exception("self-test " + n);
                n++;
            };
            VerifyHalfPlacement(check);
            VerifyQuarterPlacement(check);
            VerifyPlacementBounds(check);
            VerifySafeSnapshot(check);
            VerifyCaptionButtons(check);
            VerifyStopLabels(check);
            Console.WriteLine(
                "EIGHT_OPERATION_SELF_TEST_OK "
                    + n
                    + " (pure geometry/serialization; no hooks/windows)"
            );
        }

        static void VerifyHalfPlacement(Action<bool> check)
        {
            check(
                Shape(
                    new Rect
                    {
                        L = 0,
                        T = 0,
                        R = 960,
                        B = 1080,
                    },
                    new Rectangle(0, 0, 1920, 1080)
                ) == "half-left"
            );
            check(
                Shape(
                    new Rect
                    {
                        L = 960,
                        T = 0,
                        R = 1920,
                        B = 1080,
                    },
                    new Rectangle(0, 0, 1920, 1080)
                ) == "half-right"
            );
        }

        static void VerifyQuarterPlacement(Action<bool> check)
        {
            foreach (int x in new[] { -1920, 0 })
            foreach (int y in new[] { -1080, 0 })
            {
                check(
                    Shape(
                        new Rect
                        {
                            L = x,
                            T = y,
                            R = x + 960,
                            B = y + 540,
                        },
                        new Rectangle(x, y, 1920, 1080)
                    ) == "quarter-top-left"
                );
                check(
                    Shape(
                        new Rect
                        {
                            L = x + 960,
                            T = y,
                            R = x + 1920,
                            B = y + 540,
                        },
                        new Rectangle(x, y, 1920, 1080)
                    ) == "quarter-top-right"
                );
                check(
                    Shape(
                        new Rect
                        {
                            L = x,
                            T = y + 540,
                            R = x + 960,
                            B = y + 1080,
                        },
                        new Rectangle(x, y, 1920, 1080)
                    ) == "quarter-bottom-left"
                );
                check(
                    Shape(
                        new Rect
                        {
                            L = x + 960,
                            T = y + 540,
                            R = x + 1920,
                            B = y + 1080,
                        },
                        new Rectangle(x, y, 1920, 1080)
                    ) == "quarter-bottom-right"
                );
            }
        }

        static void VerifyPlacementBounds(Action<bool> check)
        {
            check(
                Shape(
                    new Rect
                    {
                        L = 0,
                        T = 40,
                        R = 960,
                        B = 1080,
                    },
                    new Rectangle(0, 40, 1920, 1040)
                ) == "half-left"
            );
            check(
                Shape(
                    new Rect
                    {
                        L = 4,
                        T = 0,
                        R = 960,
                        B = 1080,
                    },
                    new Rectangle(0, 0, 1920, 1080)
                ) == "other"
            );
            check(
                Shape(
                    new Rect
                    {
                        L = 0,
                        T = 0,
                        R = 700,
                        B = 1080,
                    },
                    new Rectangle(0, 0, 1920, 1080)
                ) == "other"
            );
        }

        static void VerifySafeSnapshot(Action<bool> check)
        {
            string safe = json.Serialize(new Snapshot().Safe());
            check(
                !safe.Contains("\"monitor\":")
                    && !safe.Contains("rect")
                    && safe.Contains("monitorRole")
            );
        }

        static void VerifyCaptionButtons(Action<bool> check)
        {
            var rects = new Rect[6];
            var states = new uint[6];
            rects[2] = new Rect
            {
                L = 0,
                T = 0,
                R = 20,
                B = 20,
            };
            rects[3] = new Rect
            {
                L = 20,
                T = 0,
                R = 40,
                B = 20,
            };
            rects[5] = new Rect
            {
                L = 40,
                T = 0,
                R = 60,
                B = 20,
            };
            check(ButtonHit(rects, states, new Point { X = 10, Y = 10 }) == 8);
            check(ButtonHit(rects, states, new Point { X = 20, Y = 10 }) == 9);
            check(ButtonHit(rects, states, new Point { X = 50, Y = 10 }) == 20);
            check(ButtonHit(rects, states, new Point { X = 60, Y = 10 }) == 0);
            states[2] = 0x8000;
            check(ButtonHit(rects, states, new Point { X = 10, Y = 10 }) == 0);
            states[2] = 0x10000;
            check(ButtonHit(rects, states, new Point { X = 10, Y = 10 }) == 0);
            states[2] = 1;
            check(ButtonHit(rects, states, new Point { X = 10, Y = 10 }) == 0);
            states[2] = 0;
            rects[3] = rects[2];
            check(ButtonHit(rects, states, new Point { X = 10, Y = 10 }) == 0);
        }

        static void VerifyStopLabels(Action<bool> check)
        {
            before = new Snapshot();
            last = new Snapshot();
            var cases = new Dictionary<FinishCause, string>
            {
                { FinishCause.Manual, "manual" },
                { FinishCause.ManualHotkey, "manual-f8" },
                { FinishCause.PanelClose, "panel-close" },
                { FinishCause.TrialTimeout, "timeout" },
                { FinishCause.SessionTimeout, "session-timeout" },
            };
            foreach (var fixture in cases)
            {
                var row =
                    (Dictionary<string, object>)
                        json.DeserializeObject(json.Serialize(TrialRecord(fixture.Key)));
                check(Equals(row["stop"], fixture.Value));
            }
        }
    }
}
