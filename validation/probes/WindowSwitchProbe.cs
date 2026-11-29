// Issue #7 research only. No product IPC, storage, notification or arbitrary key logging.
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

    partial class WindowSwitchProbe
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Point
        {
            public int X,
                Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MouseData
        {
            public Point Point;
            public uint Data,
                Flags,
                Time;
            public UIntPtr Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct KeyData
        {
            public uint Key,
                Scan,
                Flags,
                Time;
            public UIntPtr Extra;
        }

        delegate IntPtr Hook(int code, IntPtr message, IntPtr data);
        delegate void WinEvent(
            IntPtr hook,
            uint type,
            IntPtr window,
            int obj,
            int child,
            uint thread,
            uint time
        );

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern IntPtr WindowFromPhysicalPoint(Point point);

        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr window, uint flags);

        [DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr window, uint command);

        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassNameW(IntPtr window, StringBuilder name, int count);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookExW(int id, Hook callback, IntPtr module, uint thread);

        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWinEventHook(
            uint first,
            uint last,
            IntPtr module,
            WinEvent callback,
            uint process,
            uint thread,
            uint flags
        );

        [DllImport("user32.dll")]
        static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll")]
        static extern bool SetProcessDpiAwarenessContext(IntPtr context);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandleW(string name);

        public struct SwitchPress
        {
            public string Target;
            public bool Ordinary,
                Taskbar,
                Injected;
            public long At;
        }

        public struct SwitchKey
        {
            public string Kind;
            public bool Down,
                Injected;
            public long At;
        }

        public struct SwitchTarget
        {
            public string Alias;
            public bool Ordinary;
            public long At;
        }

        public struct ForegroundSample
        {
            public SwitchTarget Event;
            public string Current;
        }

        // Pure trial oracle. Only one final result; ambiguity invalidates the entire trial.
        public class Policy
        {
            public string Before,
                Target,
                Origin = "none",
                Reason = "no-correlated-input";
            public bool Alt,
                TabHeld,
                Released,
                Cancelled,
                Tainted,
                MouseUp,
                ForegroundMatched;
            public int Tabs,
                Inputs;
            public long Started,
                ReleaseAt,
                MouseAt;

            public Policy(string before)
            {
                Before = before;
            }

            public void Invalidate(string reason)
            {
                Tainted = true;
                Reason = reason;
            }

            public void MouseDown(SwitchPress press)
            {
                if (press.Injected)
                {
                    Invalidate("injected-input");
                    return;
                }
                if (!CanBeginClick())
                {
                    Invalidate("competing-input");
                    return;
                }
                Inputs++;
                if (press.Taskbar)
                {
                    Origin = "w12";
                    Reason = "taskbar-input-w12-only";
                    return;
                }
                if (!press.Ordinary)
                {
                    Invalidate("non-ordinary-or-external-window");
                    return;
                }
                Origin = "mouse";
                Target = press.Target;
                MouseAt = press.At;
                if (press.Target == Before)
                    Reason = "same-window";
            }

            bool CanBeginClick()
            {
                return !Alt && Origin == "none" && Inputs == 0;
            }

            public void MouseRelease(SwitchTarget target)
            {
                if (Origin == "mouse")
                {
                    MouseUp = target.Alias == Target && target.At - MouseAt <= 1500;
                    if (!MouseUp)
                        Invalidate("mouse-release-mismatch-or-expired");
                }
            }

            public void Key(SwitchKey key)
            {
                if (key.Injected)
                {
                    Invalidate("injected-input");
                    return;
                }
                if (key.Kind == "alt")
                    ObserveAlt(key);
                else if (key.Kind == "tab")
                    ObserveTab(key);
                else if (key.Down)
                    OtherKeyDown(key);
            }

            bool CompetingKeyOrigin()
            {
                return Origin != "none" && Origin != "key";
            }

            void ObserveAlt(SwitchKey key)
            {
                if (!key.Down)
                {
                    Alt = false;
                    if (Origin == "key")
                    {
                        Released = true;
                        ReleaseAt = key.At;
                    }
                    return;
                }
                if (Released || CompetingKeyOrigin())
                    Invalidate("competing-alt-press");
                if (!Alt)
                    Started = key.At;
                Alt = true;
            }

            void ObserveTab(SwitchKey key)
            {
                if (!key.Down)
                {
                    TabHeld = false;
                    return;
                }
                if (TabHeld)
                    return;
                TabHeld = true;
                if (!CanBeginTab())
                {
                    Invalidate("competing-input");
                    return;
                }
                Origin = "key";
                Tabs++;
            }

            bool CanBeginTab()
            {
                return Alt && !Released && !CompetingKeyOrigin();
            }

            void OtherKeyDown(SwitchKey key)
            {
                if (key.Kind == "esc" && Origin == "key")
                {
                    Cancelled = true;
                    Reason = "cancelled";
                    return;
                }
                if (key.Kind == "win")
                {
                    if (Origin == "none" && !Alt)
                    {
                        Origin = "w12";
                        Reason = "win-chord-excluded";
                    }
                    else
                        Invalidate("competing-input");
                    return;
                }
                // Shift, Ctrl, Enter, cursor keys, typing: conservative exclusion (no key values retained).
                if (Origin != "w12")
                    Invalidate("unsupported-or-competing-key");
            }

            public void Foreground(SwitchTarget target)
            {
                if (target.Alias == Before)
                    return;
                if (Origin == "mouse")
                {
                    bool matched = target.Alias == Target && target.Ordinary;
                    if (matched && target.At - MouseAt <= 1500)
                        ForegroundMatched = true;
                    else
                        Invalidate("foreground-mismatch-or-expired");
                }
                // During Alt+Tab the foreground may temporarily be Shell; final HWND is polled after release.
                if (Origin == "none")
                    Invalidate("foreground-without-input");
            }

            public bool ObserveForeground(ForegroundSample sample)
            {
                // Out-of-context callbacks describe a past event; they need not describe the current foreground.
                if (sample.Event.Alias != sample.Current)
                    return false;
                Foreground(sample.Event);
                return true;
            }

            public string Result(SwitchTarget final)
            {
                if (Tainted)
                    return "unknown";
                if (Cancelled)
                    return "excluded";
                if (final.Alias == Before)
                {
                    Reason = "same-window";
                    return "excluded";
                }
                if (Origin == "w12")
                    return "excluded";
                if (!final.Ordinary)
                {
                    Reason = "non-ordinary-or-external-final";
                    return "unknown";
                }
                return ResultForEligibleWindow(final);
            }

            string ResultForEligibleWindow(SwitchTarget final)
            {
                if (MatchedClick(final))
                {
                    Reason = "matched-direct-click";
                    return "mouse";
                }
                if (ReleasedAltTab() && InSettleWindow(final))
                {
                    Reason = "alt-release-and-final-window";
                    return "key";
                }
                Reason = "incomplete-or-expired";
                return "unknown";
            }

            bool MatchedClick(SwitchTarget final)
            {
                return Origin == "mouse" && MouseUp && ForegroundMatched && final.Alias == Target;
            }

            bool ReleasedAltTab()
            {
                return Origin == "key" && Released && !Alt && Tabs > 0;
            }

            bool InSettleWindow(SwitchTarget final)
            {
                return final.At - Started <= 15000
                    && final.At - ReleaseAt >= 250
                    && final.At - ReleaseAt <= 2000;
            }
        }

        static readonly JavaScriptSerializer json = new JavaScriptSerializer();
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static readonly Dictionary<IntPtr, string> aliases = new Dictionary<IntPtr, string>();
        static readonly List<object> events = new List<object>();
        static Form panel;
        static readonly List<Form> targets = new List<Form>();
        static Label status;
        static ComboBox scenario;
        static TextBox output;
        static Button arm,
            finish;
        static IntPtr mouseHook,
            keyHook,
            fgHook,
            switchHook;
        static Policy policy;
        static readonly Hook mouseCallback = Mouse,
            keyCallback = Key;
        static readonly WinEvent eventCallback = (hook, type, window, obj, child, thread, time) =>
            ObserveEvent(
                new SwitchNotification
                {
                    Type = type,
                    Window = new ObservedWindow { Handle = window },
                    Time = time,
                }
            );
        static string file,
            caseName;
        static long trialStart,
            armAt,
            settleAt;
        static int trials;
        static bool armed,
            pending,
            done;
        static string settledResult,
            settledReason,
            settledFinal;
        static long settledAt,
            maxCallbackLagMs;
        static int staleForegroundEvents;
        static IntPtr lastForeground;

        struct ObservedWindow
        {
            public IntPtr Handle;

            public string Alias()
            {
                if (Handle == IntPtr.Zero)
                    return "none";
                string alias;
                if (!aliases.TryGetValue(Handle, out alias))
                {
                    alias = "external-" + (aliases.Count + 1);
                    aliases.Add(Handle, alias);
                }
                return alias;
            }

            public bool IsTaskbar()
            {
                StringBuilder text = new StringBuilder(128);
                GetClassNameW(Handle, text, text.Capacity);
                string cls = text.ToString();
                return cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd";
            }

            public bool IsOrdinary()
            {
                // Research gate is intentionally restricted to the three known ordinary windows.
                foreach (Form target in targets)
                    if (target.Handle == Handle)
                        return IsWindowVisible(Handle)
                            && GetAncestor(Handle, 2) == Handle
                            && GetWindow(Handle, 4) == IntPtr.Zero;
                return false;
            }

            public bool IsPanel()
            {
                return Handle == panel.Handle;
            }

            public ObservedWindow Root()
            {
                return new ObservedWindow { Handle = GetAncestor(Handle, 2) };
            }

            public ObservedWindow Owner()
            {
                return new ObservedWindow { Handle = GetWindow(Handle, 4) };
            }
        }

        static void Trace(string kind, ObservedWindow window)
        {
            if (events.Count >= 256)
            {
                policy.Invalidate("trace-overflow");
                return;
            }
            // Preserve bounded API arrival order, not an input timestamp sequence or OS uptime.
            events.Add(
                new
                {
                    kind = kind,
                    window = window.Alias(),
                    ordinary = window.IsOrdinary(),
                    root = window.Root().Alias(),
                    owner = window.Owner().Alias(),
                }
            );
        }

        static void Save(object row)
        {
            string line = json.Serialize(row);
            File.AppendAllText(file, line + Environment.NewLine, new UTF8Encoding(false));
            output.AppendText(line + Environment.NewLine);
        }

        static bool Neutral()
        {
            int[] keys = { 1, 2, 4, 5, 6, 0x09, 0x0d, 0x10, 0x11, 0x12, 0x1b, 0x5b, 0x5c };
            foreach (int key in keys)
                if (GetAsyncKeyState(key) < 0)
                    return false;
            return true;
        }

        static void Start()
        {
            pending = false;
            var before = new ObservedWindow { Handle = GetForegroundWindow() };
            if (!before.IsOrdinary() || !Neutral())
            {
                status.Text = "ARM refused: foreground must be A/B/C, with keys/buttons released.";
                arm.Enabled = true;
                scenario.Enabled = true;
                return;
            }
            policy = new Policy(before.Alias());
            events.Clear();
            trialStart = clock.ElapsedMilliseconds;
            done = false;
            settleAt = 0;
            lastForeground = before.Handle;
            maxCallbackLagMs = 0;
            staleForegroundEvents = 0;
            mouseHook = SetWindowsHookExW(14, mouseCallback, GetModuleHandleW(null), 0);
            keyHook = SetWindowsHookExW(13, keyCallback, GetModuleHandleW(null), 0);
            fgHook = SetWinEventHook(3, 3, IntPtr.Zero, eventCallback, 0, 0, 0);
            switchHook = SetWinEventHook(0x14, 0x15, IntPtr.Zero, eventCallback, 0, 0, 0);
            if (!InputHooksReady() || !EventHooksReady())
            {
                Stop();
                status.Text = "Hook setup failed; no trial saved.";
                arm.Enabled = scenario.Enabled = true;
                return;
            }
            armed = true;
            finish.Enabled = true;
            Trace("armed", before);
            status.Text =
                "ARMED: perform one case. Auto stop after 20s; FINISH also stops. Results do not prove causal attribution.";
        }

        static bool InputHooksReady()
        {
            return mouseHook != IntPtr.Zero && keyHook != IntPtr.Zero;
        }

        static bool EventHooksReady()
        {
            return fgHook != IntPtr.Zero && switchHook != IntPtr.Zero;
        }

        static void Stop()
        {
            armed = false;
            if (mouseHook != IntPtr.Zero)
                UnhookWindowsHookEx(mouseHook);
            if (keyHook != IntPtr.Zero)
                UnhookWindowsHookEx(keyHook);
            if (fgHook != IntPtr.Zero)
                UnhookWinEvent(fgHook);
            if (switchHook != IntPtr.Zero)
                UnhookWinEvent(switchHook);
            mouseHook = keyHook = fgHook = switchHook = IntPtr.Zero;
        }

        enum FinishCause
        {
            Button,
            PanelClick,
            PanelClose,
            TrialTimeout,
        }

        static string FinishLabel(FinishCause cause)
        {
            switch (cause)
            {
                case FinishCause.PanelClick:
                    return "panel-click";
                case FinishCause.PanelClose:
                    return "panel-close";
                case FinishCause.TrialTimeout:
                    return "trial-timeout";
                default:
                    return "finish-button";
            }
        }

        static void Finish(FinishCause cause)
        {
            if (!armed)
                return;
            var final = new ObservedWindow { Handle = GetForegroundWindow() };
            // Only the settle timer can freeze an adopted candidate. Early FINISH cannot bypass it.
            if (!done)
                policy.Invalidate("stopped-before-settle");
            string result = done
                ? settledResult
                : policy.Result(
                    new SwitchTarget
                    {
                        Alias = final.Alias(),
                        Ordinary = final.IsOrdinary(),
                        At = clock.ElapsedMilliseconds,
                    }
                );
            string reason = done ? settledReason : policy.Reason;
            Stop();
            Save(TrialRecord(cause, final, result, reason));
            arm.Enabled = scenario.Enabled = true;
            finish.Enabled = false;
            status.Text = "DISARMED. Review result; no hooks active.";
        }

        static object TrialRecord(
            FinishCause cause,
            ObservedWindow final,
            string result,
            string reason
        )
        {
            return new
            {
                kind = "trial",
                index = ++trials,
                scenario = caseName,
                stop = FinishLabel(cause),
                before = policy.Before,
                final = done ? settledFinal : final.Alias(),
                result = result,
                reason = reason,
                tabs = policy.Tabs,
                settledMs = done ? settledAt - trialStart : -1,
                events = events.ToArray(),
                staleForegroundEvents = staleForegroundEvents,
                maxCallbackLagMs = maxCallbackLagMs,
                scope = "owned-three-window-research",
                causalAttributionProven = false,
                taskbarNumber = "unknown",
                productPass = false,
            };
        }

        static readonly HashSet<long> observedMouseMessages = new HashSet<long>
        {
            0x201,
            0x202,
            0x204,
            0x205,
            0x207,
            0x208,
            0x20b,
            0x20c,
            0x20a,
            0x20e,
        };

        static IntPtr Mouse(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0 && armed)
            {
                long type = message.ToInt64();
                if (observedMouseMessages.Contains(type))
                    ObserveMouse(type, (MouseData)Marshal.PtrToStructure(data, typeof(MouseData)));
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        static void ObserveMouse(long type, MouseData value)
        {
            var root = new ObservedWindow
            {
                Handle = GetAncestor(WindowFromPhysicalPoint(value.Point), 2),
            };
            // End before the panel click can alter foreground. Panel input is never a candidate.
            if (root.IsPanel() && type == 0x201)
            {
                Finish(FinishCause.PanelClick);
                return;
            }
            if (done)
                return;
            if (type == 0x201)
                ObserveMousePress(root, value);
            else if (type == 0x202)
                ObserveMouseRelease(root, value);
            else
                policy.Invalidate("unsupported-or-competing-mouse");
        }

        static void ObserveMousePress(ObservedWindow root, MouseData value)
        {
            bool injected = (value.Flags & 1) != 0;
            Trace(injected ? "injected-mouse" : "left-down", root);
            policy.MouseDown(
                new SwitchPress
                {
                    Target = root.Alias(),
                    Ordinary = root.IsOrdinary(),
                    Taskbar = root.IsTaskbar(),
                    Injected = injected,
                    At = clock.ElapsedMilliseconds,
                }
            );
        }

        static void ObserveMouseRelease(ObservedWindow root, MouseData value)
        {
            Trace("left-up", root);
            if ((value.Flags & 1) != 0)
                policy.Invalidate("injected-input");
            else
                policy.MouseRelease(
                    new SwitchTarget { Alias = root.Alias(), At = clock.ElapsedMilliseconds }
                );
            settleAt = clock.ElapsedMilliseconds + 300;
        }

        static readonly HashSet<long> observedKeyMessages = new HashSet<long>
        {
            0x100,
            0x101,
            0x104,
            0x105,
        };
        static readonly Dictionary<uint, string> keyLabels = new Dictionary<uint, string>
        {
            { 0x12, "alt" },
            { 0xa4, "alt" },
            { 0xa5, "alt" },
            { 9, "tab" },
            { 0x1b, "esc" },
            { 0x5b, "win" },
            { 0x5c, "win" },
        };

        static IntPtr Key(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0 && AcceptKeys())
            {
                long type = message.ToInt64();
                if (observedKeyMessages.Contains(type))
                    ObserveKey(type, (KeyData)Marshal.PtrToStructure(data, typeof(KeyData)));
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        static bool AcceptKeys()
        {
            return armed && !done;
        }

        static void ObserveKey(long type, KeyData value)
        {
            bool down = type == 0x100 || type == 0x104;
            string key;
            // Do not retain arbitrary virtual keys, scan codes, text or coordinates.
            if (keyLabels.TryGetValue(value.Key, out key))
                Trace(
                    key + (down ? "-down" : "-up"),
                    new ObservedWindow { Handle = GetForegroundWindow() }
                );
            else
                key = "other";
            policy.Key(
                new SwitchKey
                {
                    Kind = key,
                    Down = down,
                    Injected = (value.Flags & 0x10) != 0,
                    At = clock.ElapsedMilliseconds,
                }
            );
            if (key == "alt" && !down)
                settleAt = clock.ElapsedMilliseconds + 300;
        }

        struct SwitchNotification
        {
            public uint Type,
                Time;
            public ObservedWindow Window;
        }

        static void ObserveEvent(SwitchNotification notification)
        {
            if (!armed || done)
                return;
            var current = new ObservedWindow { Handle = GetForegroundWindow() };
            maxCallbackLagMs = Math.Max(
                maxCallbackLagMs,
                unchecked((uint)Environment.TickCount - notification.Time)
            );
            Trace(
                notification.Type == 3 ? "foreground"
                    : notification.Type == 0x14 ? "switch-start"
                    : "switch-end",
                notification.Window
            );
            if (notification.Type == 3)
            {
                Trace("foreground-callback-current", current);
                if (policy.ObserveForeground(ReadForeground(notification, current)))
                    lastForeground = notification.Window.Handle;
                else
                {
                    staleForegroundEvents++;
                    Trace("stale-foreground-event", notification.Window);
                }
            }
        }

        static ForegroundSample ReadForeground(
            SwitchNotification notification,
            ObservedWindow current
        )
        {
            string target = notification.Window.Alias();
            string active = current.Alias();
            bool ordinary = notification.Window.IsOrdinary();
            return new ForegroundSample
            {
                Event = new SwitchTarget
                {
                    Alias = target,
                    Ordinary = ordinary,
                    At = clock.ElapsedMilliseconds,
                },
                Current = active,
            };
        }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--self-test")
            {
                SelfTest();
                return;
            }
            if (args.Length != 2 || args[0] != "--observe-consented")
                throw new ArgumentException("Explicit consent required");
            if (!SetProcessDpiAwarenessContext(new IntPtr(-4)))
                throw new InvalidOperationException("DPI setup failed");
            file = args[1];
            Application.EnableVisualStyles();
            BuildPanel();
            ShowTargets();
            BindTrialControls();
            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 50 };
            long sessionStart = clock.ElapsedMilliseconds;
            timer.Tick += delegate
            {
                TickSession(
                    new SessionTick { Start = sessionStart, Now = clock.ElapsedMilliseconds }
                );
            };
            timer.Start();
            panel.FormClosing += delegate
            {
                CloseTrials(timer);
            };
            panel.FormClosed += delegate
            {
                RecordSessionEnd();
            };
            Application.Run(panel);
            GC.KeepAlive(mouseCallback);
            GC.KeepAlive(keyCallback);
            GC.KeepAlive(eventCallback);
        }

        struct SessionTick
        {
            public long Start,
                Now;
        }

        static void TickSession(SessionTick tick)
        {
            if (tick.Now - tick.Start >= 1200000)
            {
                panel.Close();
                return;
            }
            if (pending && tick.Now >= armAt)
                Start();
            if (!armed)
                return;
            if (CanSettle(tick))
                SettleTrial(tick);
            if (IsProgrammaticTrialDue(tick))
            {
                targets[1].Activate();
                caseName = "programmatic-foreground-triggered";
            }
            if (tick.Now - trialStart >= 20000)
                Finish(FinishCause.TrialTimeout);
        }

        static bool CanSettle(SessionTick tick)
        {
            return !done && settleAt > 0 && tick.Now >= settleAt;
        }

        static bool IsProgrammaticTrialDue(SessionTick tick)
        {
            return caseName == "programmatic-foreground" && !done && tick.Now - trialStart >= 3000;
        }

        static void SettleTrial(SessionTick tick)
        {
            var final = new ObservedWindow { Handle = GetForegroundWindow() };
            // Poll + callback agreement, then freeze exactly one final candidate.
            if (final.Handle != lastForeground)
                policy.Invalidate("foreground-poll-event-disagreement");
            Trace("settle-poll", final);
            settledResult = policy.Result(
                new SwitchTarget
                {
                    Alias = final.Alias(),
                    Ordinary = final.IsOrdinary(),
                    At = tick.Now,
                }
            );
            settledReason = policy.Reason;
            settledFinal = final.Alias();
            settledAt = tick.Now;
            done = true;
            status.Text =
                "RESULT FROZEN: " + settledResult + " / " + settledReason + ". Click FINISH.";
        }

        private static void BuildPanel()
        {
            panel = new Form
            {
                Text = "W01 research - manual ARM",
                Width = 880,
                Height = 510,
            };
            aliases.Add(panel.Handle, "panel");
            status = new Label
            {
                Left = 12,
                Top = 10,
                Width = 830,
                Height = 65,
                Text =
                    "DISARMED. Select case; ARM gives 4 seconds to click starting window A/B/C. No observation until countdown ends.",
            };
            BuildScenarioSelector();
            arm = new Button
            {
                Left = 12,
                Top = 120,
                Width = 200,
                Height = 36,
                Text = "ARM after 4 seconds",
            };
            finish = new Button
            {
                Left = 230,
                Top = 120,
                Width = 200,
                Height = 36,
                Text = "FINISH",
                Enabled = false,
            };
            output = new TextBox
            {
                Left = 12,
                Top = 175,
                Width = 830,
                Height = 280,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
            };
            panel.Controls.AddRange(new Control[] { status, scenario, arm, finish, output });
        }

        static void BuildScenarioSelector()
        {
            scenario = new ComboBox
            {
                Left = 12,
                Top = 80,
                Width = 400,
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            scenario.Items.AddRange(
                new object[]
                {
                    "direct-click-two",
                    "alt-tab-two",
                    "alt-tab-multiple-three",
                    "escape-cancel",
                    "return-to-origin",
                    "same-window-click",
                    "programmatic-foreground",
                    "taskbar-click-w12",
                    "win-digit-w12",
                    "switcher-mouse-unknown",
                    "external-window-unknown",
                }
            );
            scenario.SelectedIndex = 0;
        }

        private static void ShowTargets()
        {
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            for (int i = 0; i < 3; i++)
            {
                Form target = new Form
                {
                    Text = "W01 trial " + (char)('A' + i),
                    Width = 360,
                    Height = 240,
                    StartPosition = FormStartPosition.Manual,
                    Left = work.Left + 40 + i * 180,
                    Top = work.Top + 40 + i * 90,
                    BackColor =
                        i == 0 ? Color.LightBlue
                        : i == 1 ? Color.LightGreen
                        : Color.LightYellow,
                };
                target.Controls.Add(
                    new Label
                    {
                        Left = 20,
                        Top = 20,
                        Width = 300,
                        Height = 80,
                        Text =
                            "Window "
                            + (char)('A' + i)
                            + "\nResearch target. Click visible client area.\nKeep all three windows available.",
                    }
                );
                targets.Add(target);
                aliases.Add(target.Handle, ((char)('A' + i)).ToString());
                target.Show();
            }
        }

        private static void BindTrialControls()
        {
            arm.Click += delegate
            {
                caseName = Convert.ToString(scenario.SelectedItem);
                pending = true;
                armAt = clock.ElapsedMilliseconds + 4000;
                arm.Enabled = scenario.Enabled = false;
                status.Text =
                    "COUNTDOWN: click starting window A/B/C now. ARM starts after 4 seconds.";
            };
            finish.Click += delegate
            {
                Finish(FinishCause.Button);
            };
        }

        private static void CloseTrials(Timer timer)
        {
            pending = false;
            if (armed)
                Finish(FinishCause.PanelClose);
            Stop();
            timer.Stop();
            foreach (Form target in targets)
                target.Close();
        }

        private static void RecordSessionEnd()
        {
            Save(
                new
                {
                    kind = "session-end",
                    completedTrials = trials,
                    observationActive = false,
                }
            );
        }
    }
}
