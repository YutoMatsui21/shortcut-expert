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
        static void Increment(Dictionary<string, int> counts, string key)
        {
            int n;
            counts.TryGetValue(key, out n);
            counts[key] = n + 1;
        }

        static bool Nonempty(Rect rect)
        {
            return rect.Right > rect.Left && rect.Bottom > rect.Top;
        }

        static bool Contains(Rect rect, Point point)
        {
            return point.X >= rect.Left
                && point.X < rect.Right
                && point.Y >= rect.Top
                && point.Y < rect.Bottom;
        }

        static bool Within(Rect inner, Rect outer)
        {
            return inner.Left >= outer.Left
                && inner.Top >= outer.Top
                && inner.Right <= outer.Right
                && inner.Bottom <= outer.Bottom;
        }

        static bool Overlaps(Rect a, Rect b)
        {
            return a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;
        }

        struct CaptionGeometry
        {
            public Rect Min,
                Max,
                Close,
                Window;

            public bool Empty()
            {
                return !Nonempty(Min) && !Nonempty(Max) && !Nonempty(Close);
            }

            public bool RequiredButtonsFit()
            {
                return Inside(Max) && Inside(Close) && !Overlaps(Max, Close);
            }

            public bool OptionalButtonFits()
            {
                if (!Nonempty(Min))
                    return true;
                return Within(Min, Window) && !Overlaps(Min, Max) && !Overlaps(Min, Close);
            }

            bool Inside(Rect button)
            {
                return Nonempty(button) && Within(button, Window);
            }
        }

        // A successful empty title response permits hit-test fallback.
        // Partial or inconsistent geometry is unknown.
        static string CaptionSource(TitleInfo info, Rect window)
        {
            var caption = new CaptionGeometry
            {
                Min = info.Bounds[2],
                Max = info.Bounds[3],
                Close = info.Bounds[5],
                Window = window,
            };
            if (caption.Empty())
                return "hit-fallback";
            return caption.RequiredButtonsFit() && caption.OptionalButtonFits()
                ? "title-rect"
                : null;
        }

        static readonly HashSet<string> shellClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "Progman",
            "WorkerW",
            "Shell_TrayWnd",
            "Shell_SecondaryTrayWnd",
        };

        static readonly HashSet<string> excludedCategories = new HashSet<string>(
            StringComparer.Ordinal
        )
        {
            "none",
            "desktop-shell",
            "probe-panel",
            "unknown",
        };

        static string Category(IntPtr window)
        {
            if (window == IntPtr.Zero)
                return "none";
            if (MatchesForm(target, window))
                return "standard-fixture";
            if (MatchesForm(panel, window))
                return "probe-panel";
            if (IsShellWindow(window))
                return "desktop-shell";
            return ExternalWindowCategory(window);
        }

        static bool MatchesForm(Form form, IntPtr window)
        {
            return form != null && form.IsHandleCreated && window == form.Handle;
        }

        static bool IsShellWindow(IntPtr window)
        {
            var name = new StringBuilder(256);
            GetClassName(window, name, name.Capacity);
            return window == GetDesktopWindow()
                || window == GetShellWindow()
                || shellClasses.Contains(name.ToString());
        }

        static string ExternalWindowCategory(IntPtr window)
        {
            uint pid;
            GetWindowThreadProcessId(window, out pid);
            try
            {
                using (var process = Process.GetProcessById((int)pid))
                    if (process.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase))
                        return "chrome";
            }
            catch
            {
                return "unknown";
            }
            return "other-app";
        }

        static bool Eligible(IntPtr window)
        {
            if (excludedCategories.Contains(Category(window)))
                return false;
            // A candidate filter, not a proof that this app supports Snap Layout.
            uint style = unchecked((uint)GetStyle(window, -16));
            return IsWindowVisible(window) && !IsIconic(window) && StyleAllowsMaximize(style);
        }

        static bool StyleAllowsMaximize(uint style)
        {
            const uint child = 0x40000000;
            const uint maximizeBox = 0x10000;
            const uint thickFrame = 0x40000;
            const uint required = maximizeBox | thickFrame;
            return (style & (child | required)) == required;
        }

        static void Count(IntPtr window, int index)
        {
            int[] counts;
            if (!Targets.TryGetValue(window, out counts))
            {
                counts = new int[3];
                Targets.Add(window, counts);
            }
            counts[index]++;
            if (GetForegroundWindow() == window)
                counts[2]++;
        }

        static IntPtr OnKey(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0 && ObservingKeyInput())
            {
                hookCallbacks++;
                ObserveKey(message, (KeyData)Marshal.PtrToStructure(data, typeof(KeyData)));
            }
            return CallNextHookEx(hook, code, message, data);
        }

        static bool ObservingKeyInput()
        {
            return observing && Clock.ElapsedMilliseconds - started < 60000;
        }

        static readonly HashSet<uint> observedKeys = new HashSet<uint>
        {
            0x5a,
            0x5b,
            0x5c,
            0x10,
            0x11,
            0x12,
            0xa0,
            0xa1,
            0xa2,
            0xa3,
            0xa4,
            0xa5,
        };

        static void ObserveKey(IntPtr message, KeyData key)
        {
            if (!observedKeys.Contains(key.Key))
                return;
            CountKeyType(key);
            bool down = message.ToInt64() == 0x100 || message.ToInt64() == 0x104;
            bool injected = (key.Flags & 0x12) != 0;
            if (injected)
                injectedKeys++;
            if (keys.Step(new KeySample(key.Key, down, injected)))
                PendingKeys.Enqueue(GetAncestor(GetForegroundWindow(), 2));
            else if (key.Key == 0x5a && IsPhysicalDown(down, injected))
                repeats++;
        }

        static void CountKeyType(KeyData key)
        {
            if (key.Key == 0x5a)
                zEvents++;
            else if (key.Key == 0x5b || key.Key == 0x5c)
                winEvents++;
        }

        static bool IsPhysicalDown(bool down, bool injected)
        {
            return down && !injected;
        }

        static void Tick()
        {
            if (!observing)
                return;
            if (StopExpired(started, Clock.ElapsedMilliseconds, () => EndTrial("timeout-unknown")))
                return;
            IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
            if (previous == IntPtr.Zero)
            {
                dpiFailures++;
                dwell.Step(
                    new DwellSample(
                        IntPtr.Zero,
                        Clock.ElapsedMilliseconds,
                        (int)threshold.Value,
                        false
                    )
                );
                return;
            }
            try
            {
                TickCore();
            }
            finally
            {
                SetThreadDpiAwarenessContext(previous);
            }
        }

        static bool StopExpired(long start, long now, Action stop)
        {
            if (now - start < 60000)
                return false;
            stop();
            return true;
        }

        sealed class HoverSample
        {
            public string Description = "outside eligible window";
            public IntPtr Candidate;
            public string CaptionSource;
            public bool KnownExit;
        }

        struct HitSample
        {
            public bool Available;
            public long Code;
        }

        static void TickCore()
        {
            keys.ObserveNeutral(AllKeysReleased());
            DrainPendingKeys();
            polls++;
            long pollAt = Clock.ElapsedMilliseconds;
            maxPollGapMs = Math.Max(maxPollGapMs, pollAt - lastPoll);
            lastPoll = pollAt;
            HoverSample sample = ReadHover();
            ObserveHover(sample);
            ShowTrialStatus(sample);
            if (Clock.ElapsedMilliseconds - started >= 60000)
                EndTrial("timeout-unknown");
        }

        static void DrainPendingKeys()
        {
            while (PendingKeys.Count > 0)
            {
                IntPtr window = PendingKeys.Dequeue();
                if (!Eligible(window))
                {
                    RecordRejectedKey(window);
                    continue;
                }
                keyCalls++;
                Count(window, 0);
            }
        }

        static void RecordRejectedKey(IntPtr window)
        {
            string reason = Category(window);
            if (reason == "desktop-shell")
                desktopKeys++;
            Increment(Rejections, reason);
        }

        static HoverSample ReadHover()
        {
            var sample = new HoverSample();
            Point point;
            if (!GetPhysicalCursorPos(out point))
            {
                cursorFailures++;
                return sample;
            }
            IntPtr window = GetAncestor(WindowFromPoint(point), 2);
            if (!Eligible(window))
            {
                sample.KnownExit = window != IntPtr.Zero;
                return sample;
            }
            eligibleSamples++;
            HitSample hit = ReadHoverHit(window, point, sample);
            ReadHoverCaption(window, point, hit, sample);
            return sample;
        }

        static bool CoordinatesFitHitTest(Point point)
        {
            return point.X >= short.MinValue
                && point.X <= short.MaxValue
                && point.Y >= short.MinValue
                && point.Y <= short.MaxValue;
        }

        static HitSample ReadHoverHit(IntPtr window, Point point, HoverSample sample)
        {
            if (!CoordinatesFitHitTest(point))
            {
                sample.Description = "coordinates outside signed hit-test range";
                return new HitSample();
            }
            long packed = unchecked((int)(((point.Y & 0xffff) << 16) | (point.X & 0xffff)));
            UIntPtr hit;
            // Own fixture dispatch is synchronous; external requests abort at 30 ms.
            if (!Query(window, 0x84, new IntPtr(packed), out hit))
            {
                hitTimeouts++;
                sample.Description = Category(window) + ": query failed";
                return new HitSample();
            }
            long code = unchecked((long)hit.ToUInt64());
            sample.Description = Category(window) + ":" + HitLabel(code);
            Increment(HitResults, sample.Description);
            if (code == 9)
                hitMatches++;
            return new HitSample { Available = true, Code = code };
        }

        static string HitLabel(long code)
        {
            switch (code)
            {
                case 9:
                    return "maximize";
                case 8:
                    return "minimize";
                case 20:
                    return "close";
                default:
                    return "other";
            }
        }

        struct HoverGeometry
        {
            public IntPtr Window;
            public Point Cursor;
            public Rect Button,
                Bounds;
        }

        static void ReadHoverCaption(IntPtr window, Point point, HitSample hit, HoverSample sample)
        {
            TitleInfo info;
            if (!ReadTitle(window, out info))
            {
                titleTimeouts++;
                return;
            }
            Rect bounds;
            if (!GetWindowRect(window, out bounds))
                return;
            sample.CaptionSource = CaptionSource(info, bounds);
            var geometry = new HoverGeometry
            {
                Window = window,
                Cursor = point,
                Button = info.Bounds[3],
                Bounds = bounds,
            };
            ChooseHoverCandidate(geometry, info, hit, sample);
            if (!HoverUnchanged(geometry, sample))
            {
                sample.Candidate = IntPtr.Zero;
                sample.KnownExit = false;
                unstableSamples++;
            }
            string source = sample.CaptionSource ?? "unknown";
            Increment(CaptionSources, Category(window) + ":" + source);
            sample.Description +=
                " / chosen=" + source + (sample.Candidate != IntPtr.Zero ? ":MAX" : "");
        }

        static bool TitleMax(TitleInfo info, Point point)
        {
            return Nonempty(info.Bounds[3])
                && (info.State[3] & 0x18001) == 0
                && Contains(info.Bounds[3], point);
        }

        static void ChooseHoverCandidate(
            HoverGeometry geometry,
            TitleInfo info,
            HitSample hit,
            HoverSample sample
        )
        {
            bool titleMax = TitleMax(info, geometry.Cursor);
            if (titleMax)
                titleMatches++;
            if (sample.CaptionSource == "title-rect")
            {
                SetHoverResult(sample, geometry, titleMax);
                if (hit.Available && titleMax != (hit.Code == 9))
                    geometryDisagreements++;
                return;
            }
            if (sample.CaptionSource == "hit-fallback" && hit.Available)
                SetHoverResult(sample, geometry, hit.Code == 9);
        }

        static void SetHoverResult(HoverSample sample, HoverGeometry geometry, bool hit)
        {
            sample.Candidate = hit ? geometry.Window : IntPtr.Zero;
            sample.KnownExit = !hit;
        }

        static bool HoverUnchanged(HoverGeometry geometry, HoverSample sample)
        {
            Point after;
            if (
                !GetPhysicalCursorPos(out after)
                || GetAncestor(WindowFromPoint(after), 2) != geometry.Window
            )
                return false;
            Rect afterBounds;
            if (
                !GetWindowRect(geometry.Window, out afterBounds)
                || !geometry.Bounds.Equals(afterBounds)
            )
                return false;
            if (sample.Candidate == IntPtr.Zero)
                return true;
            return sample.CaptionSource == "title-rect"
                ? Contains(geometry.Button, after)
                : after.X == geometry.Cursor.X && after.Y == geometry.Cursor.Y;
        }

        static readonly int[] mouseButtons = { 1, 2, 4, 5, 6 };

        static bool MouseButtonHeld()
        {
            foreach (int button in mouseButtons)
                if ((GetAsyncKeyState(button) & 0x8000) != 0)
                    return true;
            return false;
        }

        static void ObserveHover(HoverSample sample)
        {
            if (MouseButtonHeld())
            {
                sample.Candidate = IntPtr.Zero;
                sample.KnownExit = false;
                buttonHeldSamples++;
            }
            if (sample.CaptionSource != lastCaptionSource)
                dwell.Step(
                    new DwellSample(
                        IntPtr.Zero,
                        Clock.ElapsedMilliseconds,
                        (int)threshold.Value,
                        false
                    )
                );
            lastCaptionSource = sample.CaptionSource;
            if (
                dwell.Step(
                    new DwellSample(
                        sample.Candidate,
                        Clock.ElapsedMilliseconds,
                        (int)threshold.Value,
                        sample.KnownExit
                    )
                )
            )
            {
                hoverCalls++;
                Count(sample.Candidate, 1);
            }
        }

        static void ShowTrialStatus(HoverSample sample)
        {
            targetStatus.Text =
                "Maximize / restore is the square button immediately LEFT of X.\nLive hit: "
                + sample.Description
                + "\nMaximize samples: "
                + hitMatches
                + "   Hover candidates: "
                + hoverCalls;
            status.Text =
                "OBSERVING  Win+Z="
                + keyCalls
                + "  hover="
                + hoverCalls
                + "  desktop excluded="
                + desktopKeys
                + "  hit/timeouts="
                + hitMatches
                + "/"
                + hitTimeouts;
        }
    }
}
