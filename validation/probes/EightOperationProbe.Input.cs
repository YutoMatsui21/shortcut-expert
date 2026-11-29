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
        static int ButtonHit(Rect[] rects, uint[] states, Point point)
        {
            int result = 0;
            foreach (int i in new[] { 2, 3, 5 })
            {
                if (!EnabledButtonContains(rects[i], states[i], point))
                    continue;
                if (result != 0)
                    return 0; // Ambiguous rectangles are not evidence.
                result =
                    i == 2 ? 8
                    : i == 3 ? 9
                    : 20;
            }
            return result;
        }

        static bool EnabledButtonContains(Rect bounds, uint state, Point point)
        {
            if ((state & 0x18001) != 0 || !NonemptyButton(bounds))
                return false;
            return point.X >= bounds.L
                && point.X < bounds.R
                && point.Y >= bounds.T
                && point.Y < bounds.B;
        }

        static bool NonemptyButton(Rect bounds)
        {
            return bounds.R > bounds.L && bounds.B > bounds.T;
        }

        static int CaptionButton(Point point)
        {
            var info = new TitleInfo
            {
                Size = (uint)Marshal.SizeOf(typeof(TitleInfo)),
                State = new uint[6],
                Bounds = new Rect[6],
            };
            UIntPtr result;
            if (
                SendMessageTimeoutW(targetHandle, 0x33f, IntPtr.Zero, ref info, 2, 20, out result)
                == IntPtr.Zero
            )
            {
                titleInfoFailures++;
                return 0;
            }
            return ButtonHit(info.Bounds, info.State, point);
        }

        static IntPtr Mouse(int code, IntPtr message, IntPtr data)
        {
            try
            {
                if (code >= 0 && armed)
                    ObserveMouse(message.ToInt32(), data);
            }
            catch
            {
                hookFault = true;
            }
            return CallNextHookEx(mouseHook, code, message, data);
        }

        static readonly HashSet<int> mouseMessages = new HashSet<int>
        {
            0x201,
            0x202,
            0x204,
            0x207,
            0x20a,
        };

        static void ObserveMouse(int kind, IntPtr data)
        {
            if (!mouseMessages.Contains(kind))
                return;
            MouseData mouse = (MouseData)Marshal.PtrToStructure(data, typeof(MouseData));
            IntPtr root = GetAncestor(WindowFromPhysicalPoint(mouse.Point), 2);
            if (root == panel.Handle)
                return;
            if ((mouse.Flags & 3) != 0)
                injected++;
            if (kind == 0x201)
                ObserveMousePress(root, mouse.Point);
            else if (kind == 0x202)
            {
                if (captionPressed)
                    ObserveCaptionRelease(mouse.Point);
            }
            else
                competing++;
        }

        static void ObserveMousePress(IntPtr root, Point point)
        {
            if (root != targetHandle)
            {
                externalClicks++;
                return;
            }
            mouseInputs++;
            int hit = CaptionHit(point);
            if (hit == 2)
                ObserveCaptionPress(point);
            else
                SetRoute(MouseRoute(hit));
        }

        static int CaptionHit(Point point)
        {
            long packed = ((long)(ushort)point.Y << 16) | (ushort)point.X;
            int hit = SendMessageW(targetHandle, 0x84, IntPtr.Zero, new IntPtr(packed)).ToInt32();
            if (hit == 2)
                hitCaptionCount++;
            if (hit == 8)
                hitMinCount++;
            int button = CaptionButton(point);
            CountCaptionGeometry(button, hit);
            return button != 0 ? button : hit;
        }

        static void CountCaptionGeometry(int button, int hit)
        {
            if (button == 8)
                rectMinCount++;
            if (button == 9)
                rectMaxCount++;
            if (button == 20)
                rectCloseCount++;
            if (button != 0 && button != hit)
                rectHitDisagreements++;
        }

        static string MouseRoute(int hit)
        {
            switch (hit)
            {
                case 9:
                    return "max-button";
                case 8:
                    return "min-button";
                case 20:
                    return "close-button";
                default:
                    return "other-mouse";
            }
        }

        static void ObserveCaptionPress(Point point)
        {
            bool dbl =
                clock.ElapsedMilliseconds - lastCaptionAt <= SystemInformation.DoubleClickTime
                && Math.Abs(point.X - lastCaptionPoint.X)
                    <= SystemInformation.DoubleClickSize.Width / 2
                && Math.Abs(point.Y - lastCaptionPoint.Y)
                    <= SystemInformation.DoubleClickSize.Height / 2;
            SetRoute(dbl ? "caption-double-click" : "caption-press");
            captionPressed = true;
            lastCaptionAt = clock.ElapsedMilliseconds;
            lastCaptionPoint = point;
        }

        static void ObserveCaptionRelease(Point point)
        {
            Rectangle w = Screen.FromPoint(new System.Drawing.Point(point.X, point.Y)).WorkingArea;
            releaseZone =
                (
                    point.Y <= w.Top + 16 ? "top-"
                    : point.Y >= w.Bottom - 16 ? "bottom-"
                    : "middle-"
                )
                + (
                    point.X <= w.Left + 16 ? "left"
                    : point.X >= w.Right - 16 ? "right"
                    : "center"
                );
            captionPressed = false;
        }

        static IntPtr Key(int code, IntPtr message, IntPtr data)
        {
            try
            {
                if (code >= 0 && armed)
                    ObserveKey(message, (KeyData)Marshal.PtrToStructure(data, typeof(KeyData)));
            }
            catch
            {
                hookFault = true;
            }
            return CallNextHookEx(keyHook, code, message, data);
        }

        static void ObserveKey(IntPtr message, KeyData key)
        {
            int kind = message.ToInt32();
            bool down = kind == 0x100 || kind == 0x104;
            if (down && TryTrialControl(key))
                return;
            if (!down)
            {
                held.Remove(key.Key);
                if (WinKey(key))
                    winReleases++;
                return;
            }
            ObserveKeyDown(key);
        }

        static void ObserveKeyDown(KeyData key)
        {
            if (held.Contains(key.Key))
            {
                // A target-origin held key can repeat after minimizing the target.
                repeats++;
                CountInjectedKey(key);
                return;
            }
            if (GetForegroundWindow() == targetHandle)
                ObserveTargetKey(key);
            else if (GetForegroundWindow() != panel.Handle)
                outsideTargetKeys++;
        }

        static bool TryTrialControl(KeyData key)
        {
            if ((key.Flags & 0x12) != 0)
                return false;
            // Manual stop control works even when maximize/minimize/close hides the panel.
            if (key.Key == 0x77)
            {
                Finish(FinishCause.ManualHotkey);
                return true;
            }
            if (key.Key != 0x75 || GetForegroundWindow() != targetHandle)
                return false;
            if (!IsProgramScenario())
                return false;
            RunProgramScenario();
            return true;
        }

        static bool IsProgramScenario()
        {
            return scenario == "Negative program maximize (F6)"
                || scenario == "Negative other maximize (F6)";
        }

        static void RunProgramScenario()
        {
            // Deliberate program-origin negative, never treated as a mouse/key maximize route.
            competing++;
            SetRoute("program-control");
            panel.BeginInvoke((Action)MaximizeProgramTarget);
        }

        static void MaximizeProgramTarget()
        {
            if (!armed)
                return;
            if (scenario == "Negative program maximize (F6)")
                target.WindowState = FormWindowState.Maximized;
            else
                other.WindowState = FormWindowState.Maximized;
        }

        struct KeyModifiers
        {
            public bool Win,
                Shift,
                Alt,
                Ctrl;
        }

        static KeyModifiers ReadModifiers()
        {
            return new KeyModifiers
            {
                Win = Down(0x5b) || Down(0x5c),
                Shift = Down(0x10),
                Alt = Down(0x12),
                Ctrl = Down(0x11),
            };
        }

        static bool WinKey(KeyData key)
        {
            return key.Key == 0x5b || key.Key == 0x5c;
        }

        static bool ArrowKey(KeyData key)
        {
            return key.Key >= 0x25 && key.Key <= 0x28;
        }

        static readonly HashSet<uint> modifierKeys = new HashSet<uint>
        {
            0x5b,
            0x5c,
            0x10,
            0xa0,
            0xa1,
            0x12,
            0xa4,
            0xa5,
        };

        static void CountInjectedKey(KeyData key)
        {
            if ((key.Flags & 0x12) != 0)
                injected++;
        }

        static void ObserveTargetKey(KeyData key)
        {
            CountInjectedKey(key);
            held.Add(key.Key);
            KeyModifiers modifiers = ReadModifiers();
            if (WinKey(key))
                winKeyDowns++;
            if (ArrowKey(key))
                CountArrowEvidence(modifiers);
            if (modifierKeys.Contains(key.Key))
                return;
            keyPresses++;
            if (key.Key == 0x1b)
                escapePresses++;
            if (WinWithoutAltOrControl(modifiers))
                CountWinArrow(key, modifiers);
            SetKeyRoute(key, modifiers);
        }

        static bool WinWithoutAltOrControl(KeyModifiers modifiers)
        {
            return modifiers.Win && !modifiers.Ctrl && !modifiers.Alt;
        }

        static bool HasExtraModifier(KeyModifiers modifiers)
        {
            return modifiers.Ctrl || modifiers.Shift || modifiers.Alt;
        }

        static void CountArrowEvidence(KeyModifiers modifiers)
        {
            if (modifiers.Win)
                winChordArrows++;
            else
                arrowsWithoutWin++;
            if (HasExtraModifier(modifiers))
                arrowsWithExtraModifier++;
            bool rememberedWin = held.Contains(0x5b) || held.Contains(0x5c);
            if (rememberedWin != modifiers.Win)
                asyncWinDisagreements++;
        }

        static void CountWinArrow(KeyData key, KeyModifiers modifiers)
        {
            if (modifiers.Shift)
            {
                CountShiftedHorizontalArrow(key);
                return;
            }
            if (key.Key == 0x25)
                leftPresses++;
            else if (key.Key == 0x27)
                rightPresses++;
            else
                CountUnshiftedVerticalArrow(key);
        }

        static void CountShiftedHorizontalArrow(KeyData key)
        {
            if (key.Key == 0x25)
                shiftLeftPresses++;
            else if (key.Key == 0x27)
                shiftRightPresses++;
        }

        static void CountUnshiftedVerticalArrow(KeyData key)
        {
            if (key.Key == 0x26)
                upPresses++;
            if (key.Key != 0x28)
                return;
            if (downPresses > 0)
            {
                if (clock.ElapsedMilliseconds - lastDownAt <= 1000)
                    shortDownGaps++;
                else
                    longDownGaps++;
            }
            downPresses++;
            lastDownAt = clock.ElapsedMilliseconds;
        }

        static void SetKeyRoute(KeyData key, KeyModifiers modifiers)
        {
            bool winChord = WinWithoutAltOrControl(modifiers);
            if (winChord && ArrowKey(key))
                SetWinArrowRoute(key, modifiers);
            else if (key.Key == 0x73 && IsAltOnly(modifiers))
                SetRoute("alt-f4");
            else
            {
                competing++;
                SetRoute("unsupported-key");
            }
        }

        static bool IsAltOnly(KeyModifiers modifiers)
        {
            return modifiers.Alt && !modifiers.Win && !modifiers.Ctrl && !modifiers.Shift;
        }

        static readonly HashSet<string> winArrowRoutes = new HashSet<string>
        {
            "win-horizontal",
            "win-up",
            "win-down",
            "win-direction-series",
        };

        static void SetWinArrowRoute(KeyData key, KeyModifiers modifiers)
        {
            string value = WinArrowRoute(key, modifiers);
            if (!modifiers.Shift && ContinuesWinSeries(value))
                route = "win-direction-series";
            else
                SetRoute(value);
        }

        static bool ContinuesWinSeries(string value)
        {
            return value != route && winArrowRoutes.Contains(route);
        }

        static string WinArrowRoute(KeyData key, KeyModifiers modifiers)
        {
            if (modifiers.Shift)
                return key.Key == 0x25 || key.Key == 0x27
                    ? "win-shift-direction"
                    : "unsupported-key";
            if (key.Key == 0x28)
                return "win-down";
            return key.Key == 0x26 ? "win-up" : "win-horizontal";
        }

        struct WindowNotice
        {
            public uint Kind;
            public IntPtr Window;
            public bool RootObject;
        }

        static void ObserveWindowEvent(WindowNotice notice)
        {
            if (!armed)
                return;
            try
            {
                if (notice.Kind == 3)
                {
                    foregroundChanges++;
                    return;
                }
                if (notice.Kind == 0x8001 && notice.RootObject)
                {
                    ObserveDestroy(notice);
                    return;
                }
                if (notice.Window == targetHandle)
                    ObserveTargetEvent(notice);
            }
            catch
            {
                hookFault = true;
            }
        }

        static void ObserveDestroy(WindowNotice notice)
        {
            if (notice.Window == targetHandle)
            {
                destroyed = true;
                destroyEvents++;
                Sample();
            }
            else if (notice.Window == otherHandle)
                otherDestroyEvents++;
        }

        static readonly HashSet<uint> sampledEvents = new HashSet<uint> { 0xa, 0xb, 0x16, 0x17 };

        static void ObserveTargetEvent(WindowNotice notice)
        {
            if (notice.Kind == 0xa)
                BeginDrag();
            if (notice.Kind == 0xb)
            {
                moveEnds++;
                drag = false;
                dragEnd = Read();
            }
            if (notice.RootObject || sampledEvents.Contains(notice.Kind))
                Sample();
        }

        static void BeginDrag()
        {
            moveStarts++;
            drag = true;
            dragBefore = Read();
            if (captionPressed)
                SetRoute("caption-drag");
        }

        static void SetRoute(string value)
        {
            if (route == "none" || route == value)
                route = value;
            else if (route == "caption-press" && IsCaptionContinuation(value))
                route = value;
            else
            {
                competing++;
                route = "mixed";
            }
        }

        static bool IsCaptionContinuation(string value)
        {
            return value == "caption-double-click" || value == "caption-drag";
        }
    }
}
