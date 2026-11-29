namespace ShortcutExpert.Validation
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Windows.Forms;

    partial class EightOperationProbe
    {
        static void Stop()
        {
            armed = false;
            pending = false;
            if (mouseHook != IntPtr.Zero && !UnhookWindowsHookEx(mouseHook))
                unhookFailures++;
            if (keyHook != IntPtr.Zero && !UnhookWindowsHookEx(keyHook))
                unhookFailures++;
            foreach (IntPtr h in eventHooks)
                if (h != IntPtr.Zero && !UnhookWinEvent(h))
                    unhookFailures++;
            eventHooks.Clear();
            mouseHook = keyHook = IntPtr.Zero;
            held.Clear();
        }

        static void Save(object row)
        {
            string line = json.Serialize(row);
            File.AppendAllText(
                file,
                line + Environment.NewLine,
                new System.Text.UTF8Encoding(false)
            );
            output.AppendText(line + Environment.NewLine);
        }

        static void Start()
        {
            pending = false;
            if (!CanArmTarget() || !Neutral())
            {
                status.Text = "ARM refused: focus Target A and release all keys/buttons.";
                arm.Enabled = cases.Enabled = reset.Enabled = true;
                return;
            }
            ResetTrial();
            InstallTrialHooks();
            if (!HooksReady())
            {
                Stop();
                status.Text = "Hook setup failed. No trial.";
                arm.Enabled = cases.Enabled = reset.Enabled = true;
                return;
            }
            armed = true;
            finish.Enabled = true;
            status.Text = "ARMED: perform ONE case; then FINISH. Timeout 45s.";
        }

        static bool CanArmTarget()
        {
            return target != null && !target.IsDisposed && GetForegroundWindow() == targetHandle;
        }

        static bool HooksReady()
        {
            return mouseHook != IntPtr.Zero
                && keyHook != IntPtr.Zero
                && !eventHooks.Contains(IntPtr.Zero);
        }

        private static void ResetTrial()
        {
            before = Read();
            last = before;
            previousShape = before.shape;
            destroyed = captionPressed = drag = hookFault = false;
            route = "none";
            releaseZone = "none";
            lastCaptionAt = -100000;
            dragBefore = dragEnd = null;
            monitorTransitions =
                escapePresses =
                leftPresses =
                rightPresses =
                upPresses =
                shiftLeftPresses =
                shiftRightPresses =
                    0;
            mouseInputs =
                keyPresses =
                repeats =
                winReleases =
                competing =
                injected =
                moveStarts =
                moveEnds =
                maximizeTransitions =
                restoreTransitions =
                minimizeTransitions =
                halfTransitions =
                quarterTransitions =
                destroyEvents =
                otherDestroyEvents =
                foregroundChanges =
                externalClicks =
                downPresses =
                shortDownGaps =
                longDownGaps =
                outsideTargetKeys =
                    0;
            held.Clear();
            startAt = clock.ElapsedMilliseconds;
            hitCaptionCount =
                hitMinCount =
                rectMinCount =
                rectMaxCount =
                rectCloseCount =
                rectHitDisagreements =
                titleInfoFailures =
                winKeyDowns =
                winChordArrows =
                arrowsWithoutWin =
                arrowsWithExtraModifier =
                asyncWinDisagreements =
                    0;
        }

        private static void InstallTrialHooks()
        {
            mouseHook = SetWindowsHookExW(14, mouseCallback, GetModuleHandleW(null), 0);
            keyHook = SetWindowsHookExW(13, keyCallback, GetModuleHandleW(null), 0);
            uint pid = (uint)Process.GetCurrentProcess().Id;
            foreach (
                uint[] range in new[]
                {
                    new uint[] { 3, 3 },
                    new uint[] { 0xa, 0xb },
                    new uint[] { 0x16, 0x17 },
                    new uint[] { 0x8001, 0x8001 },
                    new uint[] { 0x800b, 0x800b },
                }
            )
                eventHooks.Add(
                    SetWinEventHook(range[0], range[1], IntPtr.Zero, eventCallback, pid, 0, 0)
                );
        }

        enum FinishCause
        {
            Manual,
            ManualHotkey,
            PanelClose,
            TrialTimeout,
            SessionTimeout,
        }

        static string FinishLabel(FinishCause cause)
        {
            switch (cause)
            {
                case FinishCause.ManualHotkey:
                    return "manual-f8";
                case FinishCause.PanelClose:
                    return "panel-close";
                case FinishCause.TrialTimeout:
                    return "timeout";
                case FinishCause.SessionTimeout:
                    return "session-timeout";
                default:
                    return "manual";
            }
        }

        static void Finish(FinishCause cause)
        {
            if (!armed)
                return;
            Sample();
            Stop();
            Save(TrialRecord(cause));
            status.Text =
                "FINISHED; hooks removed. Report what you actually did/saw, then choose next case.";
            finish.Enabled = false;
            arm.Enabled = cases.Enabled = reset.Enabled = true;
        }

        private static object TrialRecord(FinishCause cause)
        {
            bool moved =
                before.monitor != IntPtr.Zero
                && last.monitor != IntPtr.Zero
                && before.monitor != last.monitor;
            return new
            {
                kind = "trial",
                index = ++index,
                scenario,
                stop = FinishLabel(cause),
                before = before.Safe(),
                after = last.Safe(),
                route,
                releaseZone,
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
                outsideTargetKeys,
                monitorChanged = moved,
                movingAtStop = drag,
                hookFault,
                unhookFailures,
                dragBefore = dragBefore == null ? null : dragBefore.Safe(),
                dragEnd = dragEnd == null ? null : dragEnd.Safe(),
                monitorTransitions,
                escapePresses,
                leftPresses,
                rightPresses,
                upPresses,
                shiftLeftPresses,
                shiftRightPresses,
                hitCaptionCount,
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
                asyncWinDisagreements,
                researchOnly = true,
                causalAttributionProven = false,
                productPass = false,
            };
        }
    }
}
