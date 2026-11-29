// Issues #9/#14 research only. Owned windows; bounded manual ARM/FINISH; no product detector.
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
        static readonly JavaScriptSerializer json = new JavaScriptSerializer();
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static readonly Hook mouseCallback = Mouse,
            keyCallback = Key;
        static readonly WinEvent eventCallback = (
            hook,
            kind,
            window,
            objectId,
            childId,
            thread,
            time
        ) =>
            ObserveWindowEvent(
                new WindowNotice
                {
                    Kind = kind,
                    Window = window,
                    RootObject = objectId == 0 && childId == 0,
                }
            );
        static readonly List<IntPtr> eventHooks = new List<IntPtr>();
        static readonly HashSet<uint> held = new HashSet<uint>();
        static Arranged arrangedApi;
        static Form panel,
            target,
            other;
        static IntPtr targetHandle,
            otherHandle;
        static Label status,
            instruction;
        static ComboBox cases,
            startScreen;
        static Button arm,
            finish,
            reset;
        static TextBox output;
        static string file,
            scenario,
            route,
            releaseZone;
        static IntPtr mouseHook,
            keyHook;
        static bool armed,
            pending,
            destroyed,
            captionPressed,
            drag,
            hookFault;
        static int unhookFailures;
        static long armAt,
            startAt,
            lastCaptionAt,
            lastDownAt;
        static Point lastCaptionPoint;
        static Snapshot before,
            last;
        static string previousShape;
        static Snapshot dragBefore,
            dragEnd;
        static int monitorTransitions,
            escapePresses,
            leftPresses,
            rightPresses,
            upPresses,
            shiftLeftPresses,
            shiftRightPresses;
        static int index,
            mouseInputs,
            keyPresses,
            repeats,
            winReleases,
            competing,
            injected,
            moveStarts,
            moveEnds,
            maximizeTransitions,
            restoreTransitions,
            minimizeTransitions,
            halfTransitions,
            quarterTransitions,
            destroyEvents,
            otherDestroyEvents,
            foregroundChanges,
            externalClicks,
            downPresses,
            shortDownGaps,
            longDownGaps,
            outsideTargetKeys;
        static int hitCaptionCount,
            hitMinCount,
            rectMinCount,
            rectMaxCount,
            rectCloseCount,
            rectHitDisagreements,
            titleInfoFailures,
            winKeyDowns,
            winChordArrows,
            arrowsWithoutWin,
            arrowsWithExtraModifier,
            asyncWinDisagreements;
        static readonly string[] caseNames =
        {
            "G03 same-monitor top drag",
            "G03 key maximize",
            "G02 key left",
            "G02 key right",
            "G02 cross and return",
            "G02 cross and cancel",
            "G07 destination key top left",
            "G07 destination key top right",
            "G07 cross corner left",
            "G07 cross corner right",
            "Compound key move then maximize",
            "Compound key move then quarter",
            "Negative program maximize (F6)",
            "Negative other maximize (F6)",
            "W03 caption double click",
            "W03 direct top drag",
            "W03 Snap Layout negative",
            "W04 restore button",
            "W04 restore double click",
            "W04 normal minimize button",
            "W04 maximized minimize button",
            "W04 key restore",
            "W04 key minimize",
            "W04 two physical Win+Down",
            "W04 held Down repeat",
            "W04 other input boundary",
            "W06 mouse left",
            "W06 mouse right",
            "W06 key left",
            "W06 key right",
            "W07 mouse top left",
            "W07 mouse top right",
            "W07 mouse bottom left",
            "W07 mouse bottom right",
            "W07 key top left",
            "W07 key top right",
            "W07 key bottom left",
            "W07 key bottom right",
            "W07 independent half then quarter",
            "Negative resize",
            "Negative drag cancel",
            "W02 maximized drag other monitor",
            "W02 key direction",
            "W11 mouse close",
            "W11 Alt+F4",
            "W11 cancel close",
            "W11 hide close",
            "W11 other destroyed",
        };

        static bool Neutral()
        {
            foreach (
                int k in new[]
                {
                    1,
                    2,
                    4,
                    0x10,
                    0x11,
                    0x12,
                    0x25,
                    0x26,
                    0x27,
                    0x28,
                    0x5b,
                    0x5c,
                    0x73,
                }
            )
                if (Down(k))
                    return false;
            return true;
        }

        static void Target()
        {
            if (target != null && !target.IsDisposed)
                target.Dispose();
            target = new Form
            {
                Text = "Issue 9 - Target A",
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(140, 180, 640, 440),
                MinimumSize = new Size(180, 140),
            };
            target.Controls.Add(
                new Label
                {
                    Dock = DockStyle.Fill,
                    Text =
                        "TARGET A: use title bar / caption buttons / manual Windows keys.\nNo product detector is running here.",
                    TextAlign = ContentAlignment.MiddleCenter,
                }
            );
            target.FormClosing += ConfirmTargetClose;
            target.Show();
            targetHandle = target.Handle;
            destroyed = false;
        }

        static void ConfirmTargetClose(object sender, FormClosingEventArgs e)
        {
            if (!armed)
                return;
            if (scenario == "W11 cancel close")
            {
                ConfirmCloseCancellation(e);
            }
            if (scenario == "W11 hide close")
            {
                e.Cancel = true;
                target.Hide();
                status.Text = "Target HIDDEN, not destroyed; FINISH.";
            }
            if (scenario == "W11 other destroyed")
            {
                e.Cancel = true;
                CloseOther();
            }
        }

        static void ConfirmCloseCancellation(FormClosingEventArgs e)
        {
            DialogResult answer = MessageBox.Show(
                target,
                "Close Target A? Select No for this negative case.",
                "Issue 9 - confirmation",
                MessageBoxButtons.YesNo
            );
            if (answer != DialogResult.Yes)
            {
                e.Cancel = true;
                status.Text = "Close CANCELLED by confirmation; FINISH.";
            }
        }

        static void CloseOther()
        {
            if (other != null && !other.IsDisposed)
                other.Close();
        }

        static readonly HashSet<string> maximizedStartCases = new HashSet<string>
        {
            "W04 restore button",
            "W04 restore double click",
            "W04 maximized minimize button",
            "W04 key restore",
            "W04 two physical Win+Down",
            "W04 other input boundary",
            "W02 maximized drag other monitor",
        };

        static void Prepare()
        {
            if (armed || pending)
                return;
            Target();
            if (other != null && !other.IsDisposed)
                other.Dispose();
            other = new Form
            {
                Text = "Issue 9 - Other B",
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(820, 500, 280, 180),
            };
            other.Show();
            otherHandle = other.Handle;
            target.Activate();
            string c = (string)cases.SelectedItem;
            if (startScreen != null && startScreen.SelectedIndex >= 0)
            {
                Screen selected = Screen.AllScreens[startScreen.SelectedIndex];
                Rectangle w = selected.WorkingArea;
                target.Location = new System.Drawing.Point(w.Left + 100, w.Top + 150);
            }
            if (maximizedStartCases.Contains(c))
                target.WindowState = FormWindowState.Maximized;
            status.Text =
                "Prepared. ARM then focus Target A within 5 seconds; release keys/buttons; wait for ARMED.";
        }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--self-test")
            {
                SelfTest();
                return;
            }
            if (args.Length != 3 || args[0] != "--observe-consented")
                throw new ArgumentException("Explicit consent and parent process required");
            Process parent = Process.GetProcessById(int.Parse(args[2]));
            // A parent crash or blocked modal UI cannot leave observation running indefinitely.
            var watchdog = new System.Threading.Timer(
                s =>
                {
                    try
                    {
                        if (parent.HasExited || clock.ElapsedMilliseconds > 1210000)
                            Process.GetCurrentProcess().Kill();
                    }
                    catch
                    {
                        Process.GetCurrentProcess().Kill();
                    }
                },
                null,
                1000,
                1000
            );
            file = args[1];
            bool dpi = SetProcessDpiAwarenessContext(new IntPtr(-4));
            IntPtr api = GetProcAddress(GetModuleHandleW("user32.dll"), "IsWindowArranged");
            if (api != IntPtr.Zero)
                arrangedApi = (Arranged)
                    Marshal.GetDelegateForFunctionPointer(api, typeof(Arranged));
            Application.EnableVisualStyles();
            BuildPanel();
            RecordSession(dpi);
            var timer = new Timer { Interval = 50 };
            timer.Tick += (s, e) =>
            {
                TickTrial();
            };
            timer.Start();
            panel.FormClosing += (s, e) =>
            {
                CloseTrial(timer);
            };
            Prepare();
            Application.Run(panel);
            watchdog.Dispose();
            parent.Dispose();
        }

        static void TickTrial()
        {
            if (clock.ElapsedMilliseconds > 1200000)
            {
                Finish(FinishCause.SessionTimeout);
                panel.Close();
                return;
            }
            if (pending && clock.ElapsedMilliseconds - armAt >= 5000)
                Start();
            if (armed)
            {
                Sample();
                if (clock.ElapsedMilliseconds - startAt > 45000)
                    Finish(FinishCause.TrialTimeout);
            }
        }

        private static void BuildPanel()
        {
            panel = new Form
            {
                Text = "Issue 9 - manual feasibility probe",
                Width = 860,
                Height = 510,
                StartPosition = FormStartPosition.CenterScreen,
            };
            cases = new ComboBox
            {
                Left = 12,
                Top = 12,
                Width = 810,
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            cases.Items.AddRange(caseNames);
            cases.SelectedIndex = 0;
            reset = new Button
            {
                Text = "1 Prepare / reset",
                Left = 12,
                Top = 50,
                Width = 170,
            };
            reset.Click += (s, e) => Prepare();
            startScreen = new ComboBox
            {
                Left = 570,
                Top = 50,
                Width = 250,
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            foreach (Screen screen in Screen.AllScreens)
                startScreen.Items.Add(MonitorRole(screen));
            startScreen.SelectedIndex = 0;
            BuildTrialControls();
            BuildTrialReadout();
            panel.Controls.AddRange(
                new Control[]
                {
                    cases,
                    startScreen,
                    reset,
                    arm,
                    finish,
                    instruction,
                    status,
                    output,
                }
            );
        }

        static void BuildTrialControls()
        {
            arm = new Button
            {
                Text = "2 ARM (5s delay)",
                Left = 195,
                Top = 50,
                Width = 180,
            };
            arm.Click += (s, e) =>
            {
                scenario = (string)cases.SelectedItem;
                pending = true;
                armAt = clock.ElapsedMilliseconds;
                arm.Enabled = reset.Enabled = cases.Enabled = false;
                status.Text = "Focus Target A; release input; observation starts after 5 seconds.";
            };
            finish = new Button
            {
                Text = "3 FINISH",
                Left = 390,
                Top = 50,
                Width = 160,
                Enabled = false,
            };
            finish.Click += (s, e) => Finish(FinishCause.Manual);
        }

        static void BuildTrialReadout()
        {
            instruction = new Label
            {
                Left = 12,
                Top = 94,
                Width = 810,
                Height = 58,
                Text =
                    "Select case, PREPARE, ARM, focus Target A, wait 6s, perform ONE operation, press F8 to FINISH.\nF8 also stops when panel is hidden. Only owned-window state/input categories are saved.",
            };
            status = new Label
            {
                Left = 12,
                Top = 155,
                Width = 810,
                Height = 65,
            };
            output = new TextBox
            {
                Left = 12,
                Top = 225,
                Width = 810,
                Height = 230,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
            };
        }

        private static void RecordSession(bool dpi)
        {
            OSVersion os = new OSVersion();
            os.Size = (uint)Marshal.SizeOf(os);
            RtlGetVersion(ref os);
            var displays = new List<object>();
            foreach (Screen screen in Screen.AllScreens)
            {
                // No device name or raw monitor coordinates. Topology remains in memory.
                Rectangle b = screen.Bounds;
                Rectangle w = screen.WorkingArea;
                displays.Add(
                    new
                    {
                        role = MonitorRole(screen),
                        primary = screen.Primary,
                        width = b.Width,
                        height = b.Height,
                        workWidth = w.Width,
                        workHeight = w.Height,
                    }
                );
            }
            Save(
                new
                {
                    kind = "environment",
                    windowsBuild = os.Major + "." + os.Minor + "." + os.Build,
                    dpiAware = dpi,
                    arrangedAvailable = arrangedApi != null,
                    displays,
                    scope = "owned-windows-only",
                    trialLimitSeconds = 45,
                    sessionLimitSeconds = 1200,
                }
            );
        }

        private static void CloseTrial(Timer timer)
        {
            Finish(FinishCause.PanelClose);
            Stop();
            timer.Stop();
            if (target != null && !target.IsDisposed)
                target.Dispose();
            if (other != null && !other.IsDisposed)
                other.Dispose();
            Save(
                new
                {
                    kind = "session-end",
                    trials = index,
                    hooksRemoved = unhookFailures == 0,
                    unhookFailures,
                }
            );
        }
    }
}
