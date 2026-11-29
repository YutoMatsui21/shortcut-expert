// Opt-in research only. No text, titles, paths, raw keys, cursor coordinates or input timeline is saved.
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
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static readonly string[] Cases =
        {
            "1 app Win+Z / Snap ON",
            "2 desktop Win+Z / Snap ON",
            "3 app Win+Z / Snap OFF",
            "4 app Win+Z / hover OFF",
            "5 long hover / both ON",
            "6 short hover / both ON",
            "7 hover / Snap OFF",
            "8 hover / hover OFF",
        };
        static Form panel,
            target;
        static ComboBox cases,
            oracle,
            application,
            activeState;
        static NumericUpDown threshold;
        static Label status,
            targetStatus;
        static Button arm,
            finish;
        static IntPtr hook;
        static HookProc callback = OnKey;
        static Keys keys = new Keys();
        static Dwell dwell = new Dwell();
        static bool observing;
        static int keyCalls,
            hoverCalls,
            repeats,
            hitTimeouts,
            titleTimeouts,
            titleMatches,
            hitMatches,
            desktopKeys,
            injectedKeys;
        static int hookCallbacks,
            winEvents,
            zEvents,
            cursorFailures,
            eligibleSamples,
            polls;
        static long maxQueryMs,
            maxPollGapMs,
            lastPoll;
        static int buttonHeldSamples;
        static readonly Dictionary<string, int> QueryFailures = new Dictionary<string, int>(),
            HitResults = new Dictionary<string, int>();
        static readonly Dictionary<string, int> CaptionSources = new Dictionary<string, int>();
        static string lastCaptionSource;
        static int geometryDisagreements,
            unstableSamples,
            dpiFailures;
        static readonly Dictionary<string, int> Rejections = new Dictionary<string, int>();
        static long started;
        static string output;
        static SettingSnapshot startSettings;
        static int trialNumber;
        static readonly Dictionary<IntPtr, int[]> Targets = new Dictionary<IntPtr, int[]>();
        static readonly Queue<IntPtr> PendingKeys = new Queue<IntPtr>();

        class SettingSnapshot
        {
            public bool spiSuccess;
            public bool? spiWindowArranging;
            public object windowArrangementActive,
                enableSnapAssistFlyout;
            public string arrangementRead,
                flyoutRead;
        }

        sealed class SettingKey
        {
            public string Path,
                Name;
            public RegistryValueKind Kind;
        }

        static object ReadSetting(SettingKey setting, out string state)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(setting.Path))
                {
                    if (key == null || key.GetValue(setting.Name) == null)
                    {
                        state = "missing";
                        return null;
                    }
                    if (key.GetValueKind(setting.Name) != setting.Kind)
                    {
                        state = "wrong-type";
                        return null;
                    }
                    object value = key.GetValue(setting.Name);
                    if (BinaryPreference(value, setting))
                    {
                        state = "known";
                        return value;
                    }
                    state = "invalid-value";
                    return null;
                }
            }
            catch
            {
                state = "read-failed";
                return null;
            }
        }

        static bool BinaryPreference(object value, SettingKey setting)
        {
            if (setting.Kind == RegistryValueKind.String)
                return (string)value == "0" || (string)value == "1";
            if (setting.Kind == RegistryValueKind.DWord)
                return (int)value == 0 || (int)value == 1;
            return false;
        }

        static SettingSnapshot Settings()
        {
            int value;
            bool ok = SystemParametersInfoW(0x0082, 0, out value, 0);
            var snapshot = new SettingSnapshot
            {
                spiSuccess = ok,
                spiWindowArranging = ok ? (bool?)(value != 0) : null,
            };
            snapshot.windowArrangementActive = ReadSetting(
                new SettingKey
                {
                    Path = "Control Panel\\Desktop",
                    Name = "WindowArrangementActive",
                    Kind = RegistryValueKind.String,
                },
                out snapshot.arrangementRead
            );
            snapshot.enableSnapAssistFlyout = ReadSetting(
                new SettingKey
                {
                    Path = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced",
                    Name = "EnableSnapAssistFlyout",
                    Kind = RegistryValueKind.DWord,
                },
                out snapshot.flyoutRead
            );
            return snapshot;
        }

        // Experimental, deliberately conservative policy. A missing preference is not evidence of ON.
        static bool? Gate(SettingSnapshot snapshot, bool hover)
        {
            if (!KnownArrangement(snapshot))
                return null;
            bool arrangement = (string)snapshot.windowArrangementActive == "1";
            if (arrangement != snapshot.spiWindowArranging.Value)
                return null;
            if (!arrangement)
                return false;
            if (!hover)
                return true;
            if (snapshot.flyoutRead != "known")
                return null;
            return (int)snapshot.enableSnapAssistFlyout == 1;
        }

        static bool KnownArrangement(SettingSnapshot snapshot)
        {
            return snapshot.spiSuccess
                && snapshot.spiWindowArranging != null
                && snapshot.arrangementRead == "known";
        }

        static int? GatedCount(SettingSnapshot snapshot, bool hover, int raw, bool stable)
        {
            bool? enabled = stable ? Gate(snapshot, hover) : null;
            return enabled == null ? (int?)null
                : enabled.Value ? raw
                : 0;
        }

        static void StartTrial()
        {
            if (observing)
                return;
            if (!AllKeysReleased())
            {
                status.Text = "Release Win, Z, Shift, Ctrl and Alt, then arm.";
                return;
            }
            startSettings = Settings();
            keys = new Keys();
            dwell = new Dwell();
            Targets.Clear();
            PendingKeys.Clear();
            keyCalls =
                hoverCalls =
                repeats =
                hitTimeouts =
                titleTimeouts =
                titleMatches =
                hitMatches =
                desktopKeys =
                injectedKeys =
                    0;
            hookCallbacks = winEvents = zEvents = cursorFailures = eligibleSamples = polls = 0;
            Rejections.Clear();
            QueryFailures.Clear();
            HitResults.Clear();
            maxQueryMs = maxPollGapMs = 0;
            lastPoll = Clock.ElapsedMilliseconds;
            buttonHeldSamples = 0;
            CaptionSources.Clear();
            lastCaptionSource = null;
            geometryDisagreements = unstableSamples = dpiFailures = 0;
            hook = SetWindowsHookExW(13, callback, GetModuleHandleW(null), 0);
            if (hook == IntPtr.Zero)
            {
                status.Text = "HOOK FAILED: " + Marshal.GetLastWin32Error();
                return;
            }
            oracle.SelectedIndex = 0; // Never carry the previous trial's display answer into a new trial.
            started = Clock.ElapsedMilliseconds;
            observing = true;
            trialNumber++;
            cases.Enabled =
                application.Enabled =
                activeState.Enabled =
                threshold.Enabled =
                arm.Enabled =
                    false;
            finish.Enabled = true;
            status.Text =
                "OBSERVING (60 seconds maximum). Perform one trial; select observed display and Finish.";
        }

        static bool AllKeysReleased()
        {
            return (GetAsyncKeyState(0x5b) & 0x8000) == 0
                && (GetAsyncKeyState(0x5c) & 0x8000) == 0
                && (GetAsyncKeyState(0x5a) & 0x8000) == 0
                && (GetAsyncKeyState(0x10) & 0x8000) == 0
                && (GetAsyncKeyState(0x11) & 0x8000) == 0
                && (GetAsyncKeyState(0x12) & 0x8000) == 0;
        }

        sealed class TrialOutcome
        {
            public string Oracle;
            public bool Unhooked;
            public List<object> Targets;
        }

        static void EndTrial(string outcome)
        {
            if (!observing)
                return;
            observing = false;
            bool unhooked = UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
            DrainStoppedKeys();
            var completed = new TrialOutcome
            {
                Oracle = outcome,
                Unhooked = unhooked,
                Targets = ReadTrialTargets(),
            };
            SaveTrial(completed);
            ResetTrialPanel(completed);
        }

        static void DrainStoppedKeys()
        {
            // Drain only keys already captured before stopping; no observation occurs after finish.
            while (PendingKeys.Count > 0)
            {
                var w = PendingKeys.Dequeue();
                if (Eligible(w))
                {
                    keyCalls++;
                    Count(w, 0);
                }
                else if (Category(w) == "desktop-shell")
                    desktopKeys++;
            }
        }

        static List<object> ReadTrialTargets()
        {
            var targets = new List<object>();
            foreach (var pair in Targets)
                targets.Add(
                    new
                    {
                        id = targets.Count + 1,
                        category = Category(pair.Key),
                        key = pair.Value[0],
                        hover = pair.Value[1],
                        foregroundAtCount = pair.Value[2],
                    }
                );
            return targets;
        }

        static void SaveTrial(TrialOutcome outcome)
        {
            var endSettings = Settings();
            bool stable = Json.Serialize(startSettings) == Json.Serialize(endSettings);
            var result = new
            {
                kind = "trial",
                trial = trialNumber,
                scenario = cases.SelectedIndex + 1,
                application = application.SelectedItem,
                requestedActiveState = activeState.SelectedItem,
                displayOracle = outcome.Oracle,
                thresholdMs = (int)threshold.Value,
                settingsBefore = startSettings,
                settingsAfter = endSettings,
                rawKeyCandidates = keyCalls,
                rawHoverCandidates = hoverCalls,
                desktopExcluded = desktopKeys,
                zDownWithoutNewChord = repeats,
                injectedRelevantKeyEvents = injectedKeys,
                hitSamples = hitMatches,
                titleBoundsSamples = titleMatches,
                hitQueryFailures = hitTimeouts,
                titleQueryFailures = titleTimeouts,
                hookCallbacks = hookCallbacks,
                winKeyEvents = winEvents,
                zKeyEvents = zEvents,
                keyTargetRejections = Rejections,
                cursorQueryFailures = cursorFailures,
                eligibleCursorSamples = eligibleSamples,
                pollCount = polls,
                queryFailures = QueryFailures,
                hitResults = HitResults,
                maxQueryMs = maxQueryMs,
                maxPollGapMs = maxPollGapMs,
                buttonHeldSamples = buttonHeldSamples,
                captionSources = CaptionSources,
                geometryDisagreements = geometryDisagreements,
                unstableSamples = unstableSamples,
                dpiFailures = dpiFailures,
                targets = outcome.Targets,
                hookRemoved = outcome.Unhooked,
                settingsStable = stable,
                experimentalGatedKeyCandidates = GatedCount(startSettings, false, keyCalls, stable),
                experimentalGatedHoverCandidates = GatedCount(
                    startSettings,
                    true,
                    hoverCalls,
                    stable
                ),
                displayProven = false,
            };
            File.AppendAllText(
                output,
                Json.Serialize(result) + Environment.NewLine,
                new UTF8Encoding(false)
            );
        }

        static void ResetTrialPanel(TrialOutcome outcome)
        {
            cases.Enabled =
                application.Enabled =
                activeState.Enabled =
                threshold.Enabled =
                arm.Enabled =
                    true;
            finish.Enabled = false;
            status.Text =
                "SAVED trial "
                + trialNumber
                + ": Win+Z="
                + keyCalls
                + ", hover="
                + hoverCalls
                + ", oracle="
                + outcome.Oracle
                + ". Observation stopped.";
        }

        static readonly Dictionary<string, Action> standaloneModes = new Dictionary<string, Action>(
            StringComparer.Ordinal
        )
        {
            { "--self-test", SelfTest },
            { "--query-self-test", QuerySelfTest },
            { "--geometry-self-test", GeometrySelfTest },
            { "--query-target", RunQueryTarget },
        };

        static void RunQueryTarget()
        {
            var window = new SlowWindow();
            Console.WriteLine(window.Handle.ToInt64());
            Console.Out.Flush();
            var deadline = new System.Windows.Forms.Timer { Interval = 3000 };
            deadline.Tick += (s, e) => Application.ExitThread();
            deadline.Start();
            try
            {
                Application.Run();
            }
            finally
            {
                deadline.Dispose();
                window.DestroyHandle();
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            Action run;
            if (args.Length == 1 && standaloneModes.TryGetValue(args[0], out run))
            {
                run();
                return 0;
            }
            if (args.Length != 2 || args[0] != "--observe-consented")
                return 2;
            output = args[1];
            RecordSession();
            Application.EnableVisualStyles();
            ShowTarget();
            BuildPanel();
            var timer = new System.Windows.Forms.Timer { Interval = 50 };
            timer.Tick += (s, e) => Tick();
            timer.Start();
            panel.FormClosing += (s, e) => EndTrial("cancelled");
            panel.Shown += (s, e) =>
            {
                Console.WriteLine("SNAP_INVOCATION_READY (idle; arm via panel)");
                Console.Out.Flush();
            };
            try
            {
                Application.Run(panel);
            }
            finally
            {
                timer.Stop();
                if (hook != IntPtr.Zero)
                    UnhookWindowsHookEx(hook);
                target.Dispose();
            }
            Console.WriteLine("SNAP_INVOCATION_CLOSED");
            return 0;
        }

        private static void RecordSession()
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            var os = new OsVersion();
            os.Size = (uint)Marshal.SizeOf(typeof(OsVersion));
            int osResult = RtlGetVersion(ref os);
            File.AppendAllText(
                output,
                Json.Serialize(
                    new
                    {
                        kind = "environment",
                        osVersionSuccess = osResult == 0,
                        build = os.Build,
                        session = Process.GetCurrentProcess().SessionId,
                        initialSettings = Settings(),
                        noRawInputSaved = true,
                    }
                ) + Environment.NewLine,
                new UTF8Encoding(false)
            );
        }

        private static void ShowTarget()
        {
            target = new Form
            {
                Text = "Snap Invocation - isolated standard target",
                Width = 650,
                Height = 400,
                StartPosition = FormStartPosition.Manual,
                Location = new PointDrawing(70, 140),
            };
            targetStatus = new Label
            {
                Text =
                    "Maximize / restore is the square button immediately LEFT of X.\nThe panel must be armed first. No product data is used.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
            };
            target.Controls.Add(targetStatus);
            target.Show();
        }

        private static void BuildPanel()
        {
            panel = new Form
            {
                Text = "Issue 83 - Snap invocation research",
                Width = 850,
                Height = 400,
                StartPosition = FormStartPosition.Manual,
                Location = new PointDrawing(750, 140),
            };
            var layout = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(12),
            };
            panel.Controls.Add(layout);
            layout.Controls.Add(
                new Label
                {
                    Text =
                        "Choose case/app, ARM, perform ONE trial, choose actual display, FINISH.\nOnly armed trials observe Win/Z and maximize hover. Auto-stop at 60 seconds.",
                    Width = 800,
                    Height = 42,
                }
            );
            cases = new ComboBox { Width = 760, DropDownStyle = ComboBoxStyle.DropDownList };
            cases.Items.AddRange(Cases);
            cases.SelectedIndex = 0;
            layout.Controls.Add(cases);
            application = new ComboBox { Width = 760, DropDownStyle = ComboBoxStyle.DropDownList };
            application.Items.AddRange(
                new object[] { "standard-fixture", "chrome", "desktop-shell", "other-app" }
            );
            application.SelectedIndex = 0;
            layout.Controls.Add(application);
            activeState = new ComboBox { Width = 760, DropDownStyle = ComboBoxStyle.DropDownList };
            activeState.Items.AddRange(
                new object[] { "active target", "inactive target", "desktop focused" }
            );
            activeState.SelectedIndex = 0;
            layout.Controls.Add(activeState);
            threshold = new NumericUpDown
            {
                Minimum = 100,
                Maximum = 3000,
                Increment = 100,
                Value = 500,
                Width = 150,
            };
            layout.Controls.Add(threshold);
            BuildTrialControls(layout);
        }

        static void BuildTrialControls(FlowLayoutPanel layout)
        {
            arm = new Button { Text = "ARM trial (60s max)", Width = 250 };
            arm.Click += (s, e) => StartTrial();
            layout.Controls.Add(arm);
            oracle = new ComboBox { Width = 760, DropDownStyle = ComboBoxStyle.DropDownList };
            oracle.Items.AddRange(
                new object[] { "unknown", "displayed", "not-displayed", "cancelled" }
            );
            oracle.SelectedIndex = 0;
            layout.Controls.Add(oracle);
            finish = new Button
            {
                Text = "FINISH / save display oracle",
                Width = 300,
                Enabled = false,
            };
            finish.Click += (s, e) => EndTrial((string)oracle.SelectedItem);
            layout.Controls.Add(finish);
            status = new Label
            {
                Width = 800,
                Height = 50,
                Text = "Idle. No observation. Settings are read only.",
            };
            layout.Controls.Add(status);
        }
    }
}
