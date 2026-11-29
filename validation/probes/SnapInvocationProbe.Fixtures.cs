namespace ShortcutExpert.Validation
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Drawing;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Web.Script.Serialization;
    using System.Windows.Forms;
    using Microsoft.Win32;
    using PointDrawing = System.Drawing.Point;

    partial class SnapInvocationProbe
    {
        static int assertions;

        static void Check(bool condition, string name)
        {
            assertions++;
            if (!condition)
                throw new Exception(name);
        }

        static bool Advance(Dwell dwell, IntPtr target, long start, long end)
        {
            bool fired = false;
            for (long at = start; at <= end; at += 50)
                fired = dwell.Step(new DwellSample(target, at, 500)) || fired;
            return fired;
        }

        static void SelfTest()
        {
            VerifyDwell();
            VerifyKeyboard();
            VerifySettingGates();
            VerifyCaptionSources();
            VerifyTrialTimeout();
            Console.WriteLine(
                "SNAP_INVOCATION_SELF_TEST_OK (" + assertions + " assertions; no live observation)"
            );
        }

        private static void VerifyDwell()
        {
            var d = new Dwell();
            IntPtr a = new IntPtr(1),
                b = new IntPtr(2);
            Check(!Advance(d, a, 0, 450), "below");
            Check(!d.Step(new DwellSample(a, 499, 500)), "just below");
            Check(d.Step(new DwellSample(a, 500, 500)), "threshold");
            Check(!Advance(d, a, 550, 900), "no duplicate");
            Check(!d.Step(new DwellSample(IntPtr.Zero, 901, 500)), "leave");
            Check(!Advance(d, a, 902, 1352), "reenter");
            Check(d.Step(new DwellSample(a, 1402, 500)), "reenter fires");
            Check(!Advance(d, b, 1403, 1853), "target switch");
            Check(d.Step(new DwellSample(b, 1903, 500)), "second target");
            Check(!d.Step(new DwellSample(b, 2204, 500)), "long observation gap resets dwell");
            Check(!Advance(d, b, 2254, 2704), "gap must not rearm an already counted hover");
            Check(!d.Step(new DwellSample(IntPtr.Zero, 2754, 500)), "failed query resets dwell");
            Check(!Advance(d, b, 2804, 3254), "failure cannot bridge dwell");
            Check(d.Step(new DwellSample(b, 3304, 500)), "confirmed exit permits reentry");
            Check(
                !d.Step(new DwellSample(IntPtr.Zero, 3354, 500, false)),
                "unknown sample is not an exit"
            );
            Check(!Advance(d, b, 3404, 3904), "unknown sample must not rearm counted hover");
            var pendingGap = new Dwell();
            Advance(pendingGap, a, 0, 450);
            Check(!pendingGap.Step(new DwellSample(a, 751, 500)), "gap resets a pending dwell");
            Check(Advance(pendingGap, a, 801, 1251), "fresh full dwell after pending gap");
        }

        private static void VerifyKeyboard()
        {
            var k = new Keys();
            Check(!k.Step(new KeySample(0x5a, true, false)), "z alone");
            k.Step(new KeySample(0x5a, false, false));
            k.Step(new KeySample(0x5b, true, false));
            Check(k.Step(new KeySample(0x5a, true, false)), "win z");
            Check(!k.Step(new KeySample(0x5a, true, false)), "repeat");
            k.Step(new KeySample(0x5a, false, false));
            Check(k.Step(new KeySample(0x5a, true, false)), "second press");
            k.Step(new KeySample(0x5a, false, false));
            k.Step(new KeySample(0x5b, false, false));
            k.Step(new KeySample(0x5c, true, false));
            Check(k.Step(new KeySample(0x5a, true, false)), "right win");
            Check(!new Keys().Step(new KeySample(0x5b, true, true)), "injection");
            var mixed = new Keys();
            mixed.Step(new KeySample(0x5b, true, true));
            Check(!mixed.Step(new KeySample(0x5a, true, false)), "injected modifier ignored");
            mixed.Step(new KeySample(0x5a, false, false));
            mixed.Step(new KeySample(0x5b, true, false));
            Check(
                !mixed.Step(new KeySample(0x5a, true, false)),
                "injection requires a fresh neutral observation epoch"
            );
            mixed.ObserveNeutral(false);
            mixed.Step(new KeySample(0x5a, false, false));
            Check(
                !mixed.Step(new KeySample(0x5a, true, false)),
                "non-neutral observation cannot clear injection taint"
            );
            mixed.ObserveNeutral(true);
            mixed.Step(new KeySample(0x5b, true, false));
            Check(
                mixed.Step(new KeySample(0x5a, true, false)),
                "neutral observation restores physical chords in the same trial"
            );
            foreach (uint modifier in new uint[] { 0xa0, 0xa1, 0xa2, 0xa3, 0xa4, 0xa5 })
            {
                var modified = new Keys();
                modified.Step(new KeySample(modifier, true, false));
                modified.Step(new KeySample(0x5b, true, false));
                Check(!modified.Step(new KeySample(0x5a, true, false)), "extra modifier rejected");
                modified.Step(new KeySample(modifier, false, false));
                Check(!modified.Step(new KeySample(0x5a, true, false)), "held z not retriggered");
                modified.Step(new KeySample(0x5a, false, false));
                Check(
                    modified.Step(new KeySample(0x5a, true, false)),
                    "fresh unmodified chord accepted"
                );
            }
        }

        private static void VerifySettingGates()
        {
            var settings = new SettingSnapshot
            {
                spiSuccess = true,
                spiWindowArranging = true,
                windowArrangementActive = "1",
                arrangementRead = "known",
                flyoutRead = "missing",
            };
            Check(Gate(settings, false) == true, "missing flyout does not disable keyboard");
            Check(Gate(settings, true) == null, "missing hover preference is unknown");
            settings.flyoutRead = "known";
            settings.enableSnapAssistFlyout = 0;
            Check(
                Gate(settings, false) == true && Gate(settings, true) == false,
                "hover off affects hover only"
            );
            settings.enableSnapAssistFlyout = 1;
            Check(Gate(settings, true) == true, "explicit hover on");
            settings.spiWindowArranging = false;
            Check(Gate(settings, false) == null, "inconsistent sources are unknown");
            settings.windowArrangementActive = "0";
            Check(
                Gate(settings, false) == false && Gate(settings, true) == false,
                "snap off affects both"
            );
            settings.spiSuccess = false;
            Check(Gate(settings, false) == null, "failed SPI is unknown");
            settings.spiSuccess = true;
            settings.spiWindowArranging = true;
            settings.windowArrangementActive = "1";
            foreach (
                string state in new string[]
                {
                    "missing",
                    "wrong-type",
                    "invalid-value",
                    "read-failed",
                }
            )
            {
                settings.flyoutRead = state;
                Check(Gate(settings, true) == null, "invalid hover source is unknown");
            }
            Check(
                GatedCount(settings, false, 1, false) == null,
                "changed settings invalidate trial"
            );
        }

        private static void VerifyCaptionSources()
        {
            var title = new TitleInfo { State = new uint[6], Bounds = new Rect[6] };
            var window = new Rect
            {
                Left = 0,
                Top = 0,
                Right = 300,
                Bottom = 200,
            };
            Check(
                CaptionSource(title, window) == "hit-fallback",
                "successful empty geometry permits fallback"
            );
            title.Bounds[2] = new Rect
            {
                Left = 180,
                Top = 0,
                Right = 220,
                Bottom = 30,
            };
            title.Bounds[3] = new Rect
            {
                Left = 220,
                Top = 0,
                Right = 260,
                Bottom = 30,
            };
            title.Bounds[5] = new Rect
            {
                Left = 260,
                Top = 0,
                Right = 300,
                Bottom = 30,
            };
            Check(CaptionSource(title, window) == "title-rect", "valid caption geometry preferred");
            Check(
                Contains(title.Bounds[3], new Point { X = 220, Y = 0 }),
                "rectangle includes left top"
            );
            Check(
                !Contains(title.Bounds[3], new Point { X = 260, Y = 15 }),
                "close boundary is not maximize"
            );
            title.Bounds[5].Left = 250;
            Check(CaptionSource(title, window) == null, "overlap is unknown");
            title.Bounds[5].Left = 260;
            title.Bounds[3].Top = -1;
            Check(CaptionSource(title, window) == null, "out of window is unknown");
            title.Bounds[3] = new Rect();
            Check(
                CaptionSource(title, window) == null,
                "partial geometry does not permit fallback"
            );
        }

        private static void VerifyTrialTimeout()
        {
            int stops = 0;
            Check(
                !StopExpired(100, 60099, () => stops++) && stops == 0,
                "trial remains active below cutoff"
            );
            Check(
                StopExpired(100, 60100, () => stops++) && stops == 1,
                "cutoff stops before any DPI work"
            );
        }

        // Message-only fixture in a separate process. No input hooks or user-window queries.
        class SlowWindow : NativeWindow
        {
            public SlowWindow()
            {
                CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
            }

            protected override void WndProc(ref Message message)
            {
                if (message.Msg == 0x84)
                {
                    System.Threading.Thread.Sleep(250);
                    message.Result = new IntPtr(9);
                    return;
                }
                base.WndProc(ref message);
            }
        }

        static void QuerySelfTest()
        {
            using (
                var process = Process.Start(
                    new ProcessStartInfo
                    {
                        FileName = Process.GetCurrentProcess().MainModule.FileName,
                        Arguments = "--query-target",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                    }
                )
            )
            {
                try
                {
                    var window = new IntPtr(long.Parse(process.StandardOutput.ReadLine()));
                    UIntPtr result;
                    bool success = Query(window, 0x84, IntPtr.Zero, out result);
                    Check(!success, "slow external window must not become a positive hit");
                    Check(maxQueryMs < 1000, "query must return before fixture process deadline");
                    var pending = new Dwell();
                    Advance(pending, window, 0, 450);
                    Check(
                        !pending.Step(
                            new DwellSample(success ? window : IntPtr.Zero, 500, 500, false)
                        ),
                        "failed query cannot complete pending dwell"
                    );
                    Check(
                        !Advance(pending, window, 550, 1000),
                        "failure requires a fresh full dwell"
                    );
                    Check(
                        pending.Step(new DwellSample(window, 1050, 500)),
                        "later successful full dwell can recover"
                    );
                    Console.WriteLine(
                        Json.Serialize(
                            new
                            {
                                kind = "query-self-test",
                                failures = QueryFailures,
                                maxQueryMs = maxQueryMs,
                                liveObservation = false,
                            }
                        )
                    );
                    Console.WriteLine("SNAP_INVOCATION_QUERY_SELF_TEST_OK");
                }
                finally
                {
                    if (!process.HasExited)
                        process.Kill();
                    process.WaitForExit();
                }
            }
        }

        class GeometryForm : Form
        {
            protected override bool ShowWithoutActivation
            {
                get { return true; }
            }
        }

        static void GeometrySelfTest()
        {
            bool set = SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            using (
                var form = new GeometryForm
                {
                    Text = "Issue 83 isolated geometry fixture",
                    Width = 650,
                    Height = 400,
                }
            )
            {
                target = form;
                var timer = new System.Windows.Forms.Timer { Interval = 500 };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    try
                    {
                        WriteGeometryResult(form, set);
                    }
                    finally
                    {
                        form.Close();
                    }
                };
                form.Shown += (s, e) => timer.Start();
                try
                {
                    Application.Run(form);
                }
                finally
                {
                    timer.Dispose();
                }
            }
        }

        static void WriteGeometryResult(GeometryForm form, bool dpiSet)
        {
            TitleInfo info;
            Check(ReadTitle(form.Handle, out info), "own title query");
            var rows = new List<object>();
            foreach (int index in new[] { 2, 3, 5 })
                rows.Add(GeometryRow(form, info.Bounds[index], index));
            Console.WriteLine(
                Json.Serialize(
                    new
                    {
                        kind = "geometry-self-test",
                        processDpiSet = dpiSet,
                        threadAwareness = GetAwarenessFromDpiAwarenessContext(
                            GetThreadDpiAwarenessContext()
                        ),
                        targetAwareness = GetAwarenessFromDpiAwarenessContext(
                            GetWindowDpiAwarenessContext(form.Handle)
                        ),
                        targetDpi = GetDpiForWindow(form.Handle),
                        rows = rows,
                        liveInputObserved = false,
                    }
                )
            );
            Console.WriteLine("SNAP_INVOCATION_GEOMETRY_SELF_TEST_COMPLETE");
        }

        static object GeometryRow(GeometryForm form, Rect rect, int index)
        {
            var physical = new Point
            {
                X = (rect.Left + rect.Right) / 2,
                Y = (rect.Top + rect.Bottom) / 2,
            };
            var logical = physical;
            bool converted = PhysicalToLogicalPointForPerMonitorDPI(form.Handle, ref logical);
            var grid = GeometryGrid(form, rect);
            return new
            {
                element = index,
                nonempty = rect.Right > rect.Left && rect.Bottom > rect.Top,
                physicalHit = GeometryHit(form, physical),
                convertedHit = converted ? GeometryHit(form, logical) : null,
                conversionChanged = physical.X != logical.X || physical.Y != logical.Y,
                grid = grid,
            };
        }

        static List<object> GeometryGrid(GeometryForm form, Rect rect)
        {
            var grid = new List<object>();
            foreach (int y in new[] { 20, 50, 80 })
            foreach (int x in new[] { 20, 50, 80 })
                grid.Add(
                    new
                    {
                        xPercent = x,
                        yPercent = y,
                        result = GeometryHit(
                            form,
                            new Point
                            {
                                X = rect.Left + (rect.Right - rect.Left) * x / 100,
                                Y = rect.Top + (rect.Bottom - rect.Top) * y / 100,
                            }
                        ),
                    }
                );
            return grid;
        }

        static object GeometryHit(GeometryForm form, Point point)
        {
            long packed = unchecked((int)(((point.Y & 0xffff) << 16) | (point.X & 0xffff)));
            UIntPtr code;
            bool ok = Query(form.Handle, 0x84, new IntPtr(packed), out code);
            return new { success = ok, code = ok ? (long?)unchecked((long)code.ToUInt64()) : null };
        }
    }
}
