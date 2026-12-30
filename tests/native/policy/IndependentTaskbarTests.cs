using ShortcutExpert.Detection;
using static NativeMethods;

internal static partial class Program
{
    private static void IndependentTaskbarTests()
    {
        foreach (string origin in new[] { "mouse", "key" })
        {
            foreach (
                string mode in new[]
                {
                    "valid",
                    "delay",
                    "unknown",
                    "slot",
                    "stale",
                    "failure",
                    "reorder",
                    "early",
                    "timeout",
                    "stop",
                    "reset",
                    "lease",
                    "process",
                    "cancel",
                }
            )
                Check(
                    $"independent taskbar {origin}/{mode}",
                    () => new TaskbarReplay(origin, mode).ConfirmAdmission()
                );
            foreach (
                string mode in new[]
                {
                    "valid",
                    "repeat",
                    "injected",
                    "modifier",
                    "unknown",
                    "delay",
                    "failure",
                    "cancel",
                    "root",
                    "unreleased",
                }
            )
                Check(
                    $"taskbar input and W01 exclusion {origin}/{mode}",
                    () => new TaskbarReplay(origin, mode).ReplayInput()
                );
        }
        Check(
            "Shift digit without window change",
            () => new TaskbarReplay("key", "shift").ReplayInput()
        );
        Check(
            "old UIA completion cannot resolve a new gesture after same-generation reset",
            TaskbarResetCompletion
        );
        Check("taskbar pending overflow cancels all results", TaskbarPendingOverflow);
        Check(
            "taskbar retains distinct pending gestures and consumes completions once",
            () => TaskbarConcurrentInputs(false)
        );
        TaskbarDisplayTests();
        TaskbarDiagnosticTests();
        Check(
            "a standard-app button requires a window result for mouse but not for Win+digit",
            () =>
            {
                foreach (string origin in new[] { "mouse", "key" })
                {
                    var replay = new TaskbarReplay(
                        origin,
                        "valid",
                        "Appid: Microsoft.Windows.Explorer"
                    );
                    replay.Add();
                    replay.At = 200;
                    replay.Detector.Complete(
                        replay.Detector.BeginQuery(150),
                        replay.Layout,
                        7,
                        null
                    );
                    Equal(origin == "key" ? 1 : 0, replay.Output.Count);
                }
            }
        );
        foreach (
            string result in new[]
            {
                "new",
                "window-first",
                "existing",
                "early-foreground",
                "unknown",
                "different-app",
                "cancelled",
                "timeout",
                "reused",
                "unverified-pin",
                "visibility-only",
                "other-button-changed",
                "pin-changed",
                "hidden-to-visible",
                "hidden-without-pin",
                "transient-snapshot",
            }
        )
            Check(
                $"a standard-app taskbar click routes only its confirmed {result} outcome",
                () => StandardTaskbarResult(result)
            );
        foreach (bool conflicting in new[] { false, true })
            Check(
                $"a Settings taskbar click checks the destination without requiring a pin, conflict={conflicting}",
                () => SettingsTaskbarResult(conflicting)
            );
    }

    private const string ShellAppId = "fixture-app";

    private static void ShellTaskbarTests()
    {
        Check("shell launches validate the press-time taskbar number", ShellTaskbarMapping);
        Check(
            "shell launches distinguish cold, existing, and additional windows",
            ShellTaskbarOutcomes
        );
        Check("taskbar input can compete before a W12 proof is possible", UnconfirmedTaskbarInput);
        Check("known Start and Search buttons do not imply another app launch", TaskbarMenuOpeners);
        Check(
            "successive pending openers preserve press evidence without a leftover block",
            SuccessiveOpeners
        );
    }

    private static void SuccessiveOpeners()
    {
        var replay = new TaskbarReplay("mouse", "unknown");
        var snapshot = replay.Layout with
        {
            MenuOpeners = [new("StartButton", 50, 0, 20, 40), new("SearchButton", 70, 0, 20, 40)],
        };
        replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), snapshot, 7, null);
        foreach (int x in new[] { 55, 75 })
        {
            replay.At += 50;
            replay.Detector.Mouse(
                new(WM_LBUTTONUP, new() { X = x, Y = 10 }, 11, false, false)
                {
                    TaskbarSurface = true,
                }
            );
        }
        var before = replay.Detector.ShellLayoutAtPress();
        Equal(true, before is not null);
        Equal<TaskbarLaunchLayout?>(null, replay.Detector.ShellLayout());
        replay.At += 50;
        replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), snapshot, 7, null);
        Equal(before?.Revision, replay.Detector.ShellLayout()?.Revision);
    }

    private static void TaskbarMenuOpeners()
    {
        foreach (
            var (blocked, age, root, x, moved) in new (bool, int, nint, int, bool)[]
            {
                (false, 100, 11, 55, false), // Start
                (false, 100, 11, 75, false), // Search
                (true, 751, 11, 55, false), // stale opener location
                (true, 100, 19, 55, false), // secondary taskbar
                (true, 100, 11, 10, false), // app button
                (true, 100, 11, 55, true), // app moved to the prior opener location
            }
        )
        {
            var replay = new TaskbarReplay("mouse", "unknown");
            var snapshot = replay.Layout with
            {
                MenuOpeners =
                [
                    new("StartButton", 50, 0, 20, 40),
                    new("SearchButton", 70, 0, 20, 40),
                ],
            };
            replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), snapshot, 7, null);
            replay.At += age;
            replay.Detector.Mouse(
                new(WM_LBUTTONUP, new() { X = x, Y = 10 }, root, false, false)
                {
                    TaskbarSurface = true,
                }
            );
            Equal<TaskbarLaunchLayout?>(null, replay.Detector.ShellLayout());
            replay.At += 50;
            var after = moved
                ? snapshot with
                {
                    Items = [snapshot.Items[0] with { X = 50 }],
                }
                : snapshot;
            replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), after, 7, null);
            Equal(blocked, replay.Detector.ShellLayout() is null);
        }
    }

    private static void UnconfirmedTaskbarInput()
    {
        foreach (var origin in new[] { "key", "mouse", "unmatched-shift" })
        {
            var replay = new TaskbarReplay(origin, "unknown");
            if (origin == "key")
                replay.Detector.Key(new(0x31, true, false, false) { WinDown = true });
            else
                replay.Detector.Mouse(
                    new(WM_LBUTTONUP, new(), 11, false, false)
                    {
                        TaskbarSurface = true,
                        Shift = origin == "unmatched-shift",
                    }
                );
            replay.At += 100;
            replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), replay.Layout, 7, null);
            Equal<TaskbarLaunchLayout?>(null, replay.Detector.ShellLayout());
            Equal(0, replay.Output.Count);
            replay.At += LaunchWindowResult.ResultDeadlineMs;
            replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), replay.Layout, 7, null);
            Equal(true, replay.Detector.ShellLayout() is not null);
        }
    }

    private static TaskbarLaunchLayout ShellLayout()
    {
        var items = Enumerable
            .Range(1, 10)
            .Select(slot => new TaskbarItem(
                "Appid: " + (slot == 10 ? ShellAppId : $"other-{slot}"),
                slot * 40,
                0,
                40,
                40
            ))
            .ToArray();
        return new(new(null, 11, 0, 0, 500, 40, items), 100, 2, 7, null);
    }

    private static void ShellTaskbarMapping()
    {
        var layout = ShellLayout();
        var slot = ShellTaskbarSlot.Bind(layout, ShellAppId, 200)!;
        Equal(10, slot.Slot);
        Equal<ShellTaskbarSlot?>(null, ShellTaskbarSlot.Bind(layout, "absent", 200));
        Equal<ShellTaskbarSlot?>(null, ShellTaskbarSlot.Bind(layout, ShellAppId, 851));
        var reordered = layout.Snapshot with { Items = layout.Snapshot.Items.Reverse().ToArray() };
        var duplicate = layout.Snapshot with
        {
            Items = [.. layout.Snapshot.Items, layout.Snapshot.Items[9]],
        };
        Equal<ShellTaskbarSlot?>(
            null,
            ShellTaskbarSlot.Bind(layout with { Snapshot = duplicate }, ShellAppId, 200)
        );
        foreach (
            var after in new[]
            {
                layout with
                {
                    ObservedAt = 220,
                },
                layout with
                {
                    ObservedAt = 230,
                    Snapshot = reordered,
                },
                layout with
                {
                    ObservedAt = 230,
                    Revision = 4,
                },
                layout with
                {
                    ObservedAt = 230,
                    Process = 8,
                },
            }
        )
            Equal<IndependentTaskbarProof?>(
                null,
                slot.Confirm(
                    after,
                    (220, 250),
                    IndependentTaskbarRoute.StartClick,
                    ShellTaskbarResult.NewWindow
                )
            );
    }

    private static void ShellTaskbarOutcomes()
    {
        var target = new TaskbarWindow(31, 17, 14);
        var old = new TaskbarWindow(32, 17, 14);
        var cases = new (
            TaskbarWindow[] Seen,
            uint? CreatedAt,
            bool Direct,
            bool Match,
            bool Released,
            bool Destroyed,
            ShellTaskbarResult? Result
        )[]
        {
            ([], 225, true, true, true, false, ShellTaskbarResult.NewWindow),
            ([target], null, false, true, true, false, ShellTaskbarResult.ExistingWindow),
            ([old], 225, true, true, true, false, ShellTaskbarResult.AdditionalWindow),
            ([old], 225, false, true, true, false, null),
            ([old], 210, true, true, true, false, null),
            (
                [old, new TaskbarWindow(33, 17, 14)],
                225,
                true,
                true,
                true,
                false,
                ShellTaskbarResult.AdditionalWindow
            ),
            ([old], null, true, true, true, false, null),
            ([target, old], null, true, true, true, false, null),
            ([], 225, false, true, true, false, null),
            ([], null, true, true, true, false, null),
            ([], 225, true, false, true, false, null),
            ([], 225, true, true, false, false, null),
            ([target], null, true, true, true, true, null),
        };
        foreach (var item in cases)
        {
            var layout = ShellLayout();
            var launch = new ShellTaskbarLaunch(
                new("fixture.exe", false, ShellAppId),
                ShellTaskbarSlot.Bind(layout, ShellAppId, 200)!,
                new(11, item.Seen.ToHashSet())
                {
                    Hidden =
                        item.Seen.Length == 1 && item.Seen[0] == old
                            ? [new TaskbarWindow(44, 17, 14)]
                            : [],
                },
                200,
                "2026-12-21",
                IndependentTaskbarRoute.SearchClick
            )
            {
                VerifiedAtPress = true,
            };
            if (item.CreatedAt is { } createdAt)
                launch.Created(target, createdAt);
            if (item.Released)
                launch.Release(220, 220);
            launch.Foreground(target, 230);
            launch.Visibility(target, item.Match, 245);
            if (item.Destroyed)
                launch.Destroyed(target.Handle, 246);
            var result = launch.Confirm(target, layout with { ObservedAt = 240 }, 250, item.Direct);
            Equal(item.Result, result?.result);
        }
    }

    private static void SettingsTaskbarResult(bool conflicting)
    {
        var target = new TaskbarWindow(14, 8, 3);
        var replay = new TaskbarReplay(
            "mouse",
            "valid",
            "Appid: windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
            () => new(12, []) { Hidden = [target] }
        );
        var detector = replay.Detector;
        var layout = replay.Layout with
        {
            VerifiedLaunchPins = conflicting
                ? TaskbarSnapshot.ConflictingPinFlag(StandardApp.Settings)
                : 0,
        };
        detector.Complete(detector.BeginQuery(50), layout, 7, null);
        detector.DedicatedKeyLaunch(StandardApp.Settings);
        detector.DedicatedKeyConfirmed(StandardApp.Settings);
        var point = new Point { X = 20, Y = 20 };
        detector.Mouse(new(WM_LBUTTONDOWN, point, 11, false, false) { Time = 100 });
        replay.At = 110;
        detector.Mouse(new(WM_LBUTTONUP, point, 11, false, false) { Time = 110 });
        replay.Active = target.Handle;
        replay.At = 130;
        detector.Complete(detector.BeginQuery(120), layout, 7, null);
        detector.AppForeground(target, StandardApp.Settings, 130);
        Equal(conflicting ? 0 : 1, replay.Output.Count);
        if (!conflicting)
        {
            var envelope = (CandidateEnvelope)replay.Output.Single();
            var results = ((IndependentResultsEvidence)envelope.evidence).results;
            Equal(
                true,
                results.Single()
                    is StandardAppLaunchProof
                    {
                        app: StandardApp.Settings,
                        result: StandardAppLaunchResult.NewWindow,
                    }
            );
        }
    }

    private static void StandardTaskbarResult(string outcome)
    {
        var existing = new TaskbarWindow(13, 7, 3);
        var fresh = new TaskbarWindow(14, 7, 3);
        var result = outcome
            is "existing"
                or "early-foreground"
                or "other-button-changed"
                or "reused"
            ? existing
            : fresh;
        var replay = new TaskbarReplay(
            "mouse",
            "valid",
            "Appid: Microsoft.Windows.Explorer",
            () =>
                new(12, [existing])
                {
                    Hidden = outcome is "hidden-to-visible" or "hidden-without-pin" ? [fresh] : [],
                },
            defaultLaunch: outcome is not ("unverified-pin" or "hidden-without-pin")
        );
        var detector = replay.Detector;
        detector.Complete(detector.BeginQuery(50), replay.Layout, 7, null);
        var point = new Point { X = 20, Y = 20 };
        detector.Mouse(new(WM_LBUTTONDOWN, point, 11, false, false) { Time = 100 });
        if (outcome == "early-foreground")
            detector.AppForeground(result, StandardApp.Explorer, 105);
        replay.At = 110;
        detector.Mouse(new(WM_LBUTTONUP, point, 11, false, false) { Time = 110 });
        Equal(0, replay.Output.Count);
        if (outcome == "cancelled")
            detector.Key(new(0x41, true, false, false));
        if (outcome == "reused")
            detector.AppDestroyed(result.Handle, 112);
        if (
            outcome
            is not (
                "existing"
                or "early-foreground"
                or "other-button-changed"
                or "unknown"
                or "hidden-to-visible"
                or "hidden-without-pin"
            )
        )
            detector.AppCreated(result, 115);
        replay.Active = result.Handle;
        replay.At = 120;
        var after = outcome switch
        {
            "other-button-changed" => replay.Layout with
            {
                Items = [.. replay.Layout.Items, new("fixture extra", 50, 0, 40, 40)],
            },
            "pin-changed" => replay.Layout with { VerifiedLaunchPins = 0 },
            _ => replay.Layout with { LaunchPinsAt = 120 },
        };
        if (outcome != "window-first")
            detector.Complete(
                detector.BeginQuery(120),
                outcome == "transient-snapshot" ? TaskbarSnapshot.Unknown : after,
                7,
                null
            );
        replay.At = outcome == "timeout" ? 5111 : 130;
        detector.AppForeground(
            result,
            outcome == "different-app" ? StandardApp.Settings : StandardApp.Explorer,
            (uint)replay.At,
            visibleOnly: outcome is "visibility-only" or "early-foreground"
        );
        if (outcome is "window-first" or "transient-snapshot")
        {
            replay.At = 150;
            detector.Complete(
                detector.BeginQuery(140),
                replay.Layout with
                {
                    LaunchPinsAt = 140,
                },
                7,
                null
            );
        }
        if (
            outcome
            is "new"
                or "window-first"
                or "existing"
                or "early-foreground"
                or "other-button-changed"
                or "hidden-to-visible"
                or "transient-snapshot"
        )
        {
            detector.AppForeground(result, StandardApp.Explorer, 151);
            var envelope = (CandidateEnvelope)replay.Output.Single();
            var proof = ((IndependentResultsEvidence)envelope.evidence).results.Single();
            if (outcome is "existing" or "early-foreground" or "other-button-changed")
                Equal(
                    true,
                    proof is IndependentTaskbarProof { route: IndependentTaskbarRoute.TaskbarClick }
                );
            else
                Equal(
                    true,
                    proof
                        is StandardAppLaunchProof
                        {
                            app: StandardApp.Explorer,
                            result: StandardAppLaunchResult.NewWindow
                        }
                );
        }
        else
            Equal(0, replay.Output.Count);
    }

    private static void TaskbarDiagnosticTests()
    {
        Check(
            "taskbar key chord survives neutral polling during low-level delivery",
            () => TaskbarNeutralDuringChord(true)
        );
        Check(
            "taskbar does not use a stale held Win key during the neutral delay",
            () => TaskbarNeutralDuringChord(false)
        );
        Check(
            "taskbar can rearm immediately after injected input is released",
            () => TaskbarNeutralAfterRelease(injectedPress: true)
        );
        Check(
            "taskbar rearms after an injected release of a physical Win press",
            () => TaskbarNeutralAfterRelease(injectedPress: false)
        );
        Check(
            "taskbar diagnostics identify key, layout, and confirmation boundaries",
            TaskbarDiagnostics
        );
        Check("taskbar exclusion reasons require direct evidence", TaskbarExclusions);
        Check(
            "taskbar diagnostics reject expiry during confirmation",
            () => TaskbarDiagnosticExpiry(TaskbarExpiryStage.Confirmation)
        );
        Check(
            "taskbar diagnostics reject expiry during publication",
            () => TaskbarDiagnosticExpiry(TaskbarExpiryStage.Publication)
        );
    }

    private static void TaskbarNeutralAfterRelease(bool injectedPress)
    {
        var replay = new TaskbarReplay("key", "valid");
        var detector = replay.Detector;
        detector.Complete(detector.BeginQuery(50), replay.Layout, 7, null);
        detector.Key(new(VK_RWIN, true, injectedPress, false));
        detector.Key(new(VK_RWIN, false, true, false));
        replay.At = 105;
        detector.Neutral(true);
        detector.Key(new(VK_LWIN, true, false, false));
        detector.Key(new(0x31, true, false, false) { WinDown = true });
        replay.At = 125;
        detector.Complete(detector.BeginQuery(106), replay.Layout, 7, null);
        Equal(1, replay.Output.Count);
    }

    private static void TaskbarNeutralDuringChord(bool winStillDown)
    {
        var replay = new TaskbarReplay("key", "valid");
        var detector = replay.Detector;
        detector.Complete(detector.BeginQuery(50), replay.Layout, 7, null);
        detector.Key(new(0x5b, true, false, false));
        detector.Neutral(true);
        replay.At = 102;
        detector.Key(new(0x31, true, false, false) { WinDown = winStillDown });
        replay.At = 125;
        detector.Complete(detector.BeginQuery(103), replay.Layout, 7, null);
        Equal(winStillDown ? 1 : 0, replay.Output.Count);
    }

    private static void TaskbarExclusions()
    {
        foreach (string mode in new[] { "empty", "stale", "unknown", "modifier", "no-win" })
        {
            var replay = new TaskbarReplay("key", "valid");
            var detector = replay.Detector;
            var reasons = new List<WindowDiagnosticReason>();
            detector.Diagnostic = reasons.Add;
            detector.Complete(
                detector.BeginQuery(50),
                mode == "unknown" ? TaskbarSnapshot.Unknown : replay.Layout,
                7,
                null
            );
            replay.At = mode == "stale" ? 801 : 100;
            if (mode != "no-win")
                detector.Key(new(VK_LWIN, true, false, false));
            detector.Key(new(0x30, true, false, mode is "modifier" or "no-win") { WinDown = true });
            Equal(mode == "empty", reasons.Contains(WindowDiagnosticReason.W12EmptySlotRejected));
            Equal(mode == "modifier", reasons.Contains(WindowDiagnosticReason.W12ModifierRejected));
            Equal(0, replay.Output.Count);
        }
    }

    private static void TaskbarDiagnostics()
    {
        var replay = new TaskbarReplay("key", "valid");
        var reasons = new List<WindowDiagnosticReason>();
        var detector = replay.Detector;
        detector.Diagnostic = reasons.Add;
        detector.Key(new(0x31, true, false, false));
        detector.Key(new(0x31, false, false, false));
        detector.Key(new(0x5b, true, false, false));
        replay.At += TaskbarDetector.NeutralPollMilliseconds;
        detector.Neutral(true);
        detector.Key(new(0x5b, true, false, false));
        detector.Key(new(0x31, true, false, false) { WinDown = true });
        Equal(0, replay.Output.Count);
        Equal(
            true,
            reasons.SequenceEqual([
                WindowDiagnosticReason.W12KeyChordRejected,
                WindowDiagnosticReason.W12NeutralClearedHeldKeys,
                WindowDiagnosticReason.W12KeyChordAccepted,
                WindowDiagnosticReason.W12SnapshotRejected,
            ])
        );
        reasons.Clear();
        replay.Add();
        detector.Complete(detector.BeginQuery(151), TaskbarSnapshot.Unknown, 0, null);
        replay.Add();
        replay.At = 180;
        detector.Complete(detector.BeginQuery(160), replay.Layout, 7, null);
        Equal(1, replay.Output.Count);
        Equal(
            true,
            reasons.SequenceEqual([
                WindowDiagnosticReason.W12ResultRejected,
                WindowDiagnosticReason.W12ResultConfirmed,
            ])
        );
    }

    private enum TaskbarExpiryStage
    {
        Confirmation,
        Publication,
    }

    private static void TaskbarDiagnosticExpiry(TaskbarExpiryStage stage)
    {
        var replay = new TaskbarReplay("key", "valid");
        var reasons = new List<WindowDiagnosticReason>();
        replay.Detector.Diagnostic = reasons.Add;
        replay.Add();
        int reads = 0;
        int validReads = stage == TaskbarExpiryStage.Confirmation ? 2 : 6;
        replay.ReadClock = () => ++reads <= validReads ? 2600 : 2601;
        replay.Detector.Complete(replay.Detector.BeginQuery(101), replay.Layout, 7, null);
        Equal(0, replay.Output.Count);
        Equal(true, reasons.SequenceEqual([WindowDiagnosticReason.W12ResultRejected]));
    }

    private static void TaskbarDisplayTests()
    {
        Check(
            "display notification invalidates an unchanged layout before router dispatch",
            TaskbarDisplayRoundTrip
        );
        Check(
            "taskbar display notifications are observed before dispatcher delivery",
            TaskbarDisplayNotificationThread
        );
        Check("display change invalidates taskbar input and UIA snapshots", TaskbarDisplayChange);
        Check(
            "taskbar display topology is order-independent and rejects incomplete reads",
            TaskbarDisplayTopology
        );
        Check(
            "display change before router delivery rejects an in-flight UIA query",
            () => TaskbarTopologyChange(false)
        );
        Check(
            "fresh UIA query cannot confirm input from the old display topology",
            () => TaskbarTopologyChange(true)
        );
        Check(
            "an unreadable display topology cannot confirm taskbar input",
            () => TaskbarTopologyChange(true, null)
        );
        Check(
            "display change during output discards remaining taskbar gestures",
            () => TaskbarConcurrentInputs(true)
        );
    }

    private static void TaskbarDisplayNotificationThread()
    {
        var previous = SynchronizationContext.Current;
        var dispatcherContext = new SynchronizationContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(dispatcherContext);
            DisplayTopology.SubscribeWithoutMarshalling(() =>
                Equal<SynchronizationContext?>(null, SynchronizationContext.Current)
            );
            Equal(dispatcherContext, SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static void TaskbarDisplayRoundTrip()
    {
        var replay = new TaskbarReplay("mouse", "valid");
        replay.Add();
        var query = replay.Detector.BeginQuery(101);
        replay.Topology.Changed();
        replay.Topology.Changed();
        replay.At = 120;
        replay.Detector.Complete(query, replay.Layout, 7, null);
        Equal(0, replay.Output.Count);
        replay.Add();
        replay.At = 140;
        replay.Detector.Complete(replay.Detector.BeginQuery(121), replay.Layout, 7, null);
        Equal(1, replay.Output.Count);
    }

    private static void TaskbarDisplayTopology()
    {
        int secondaryScale = 150;
        bool Monitor(nint handle, ref MonitorInfo info)
        {
            info.Monitor = new Rect { Left = (int)handle * 100, Right = (int)handle * 100 + 100 };
            return handle != 3;
        }
        int Scale(nint handle, out int scale)
        {
            scale = handle == 1 ? 100 : secondaryScale;
            return handle == 4 ? -1 : 0;
        }
        string? Read(params int[] handles) =>
            DisplayTopology.Read(
                callback => handles.All(handle => callback(handle, 0, 0, 0)),
                Monitor,
                Scale
            );

        string? initial = Read(1, 2);
        Equal(true, initial is not null);
        Equal(initial, Read(2, 1));
        Equal(false, initial == Read(1));
        secondaryScale = 200;
        Equal(false, initial == Read(1, 2));
        Equal<string?>(null, Read(1, 3));
        Equal<string?>(null, Read(1, 4));
        Equal<string?>(null, Read());
    }

    private static void TaskbarTopologyChange(bool queryAfterChange, string? topology = "changed")
    {
        var replay = new TaskbarReplay("mouse", "valid");
        var detector = replay.Detector;
        var point = new Point { X = 20, Y = 20 };
        detector.Complete(detector.BeginQuery(50), replay.Layout, 7, null);
        detector.Mouse(new(WM_LBUTTONDOWN, point, 11, false, false));
        detector.Mouse(new(WM_LBUTTONUP, point, 11, false, false));

        var query = detector.BeginQuery(101);
        replay.DisplayTopology = topology;
        if (queryAfterChange)
            query = detector.BeginQuery(102);
        replay.At = 110;
        detector.Complete(query, replay.Layout, 7, null);
        Equal(0, replay.Output.Count);

        replay.DisplayTopology = "changed";
        replay.At = 115;
        detector.Complete(detector.BeginQuery(111), replay.Layout, 7, null);
        replay.At = 120;
        detector.Mouse(new(WM_LBUTTONDOWN, point, 11, false, false));
        detector.Mouse(new(WM_LBUTTONUP, point, 11, false, false));
        replay.At = 130;
        detector.Complete(detector.BeginQuery(121), replay.Layout, 7, null);
        Equal(1, replay.Output.Count);
    }

    private static void TaskbarDisplayChange()
    {
        var replay = new TaskbarReplay("mouse", "valid");
        replay.Detector.Complete(replay.Detector.BeginQuery(50), replay.Layout, 7, null);
        var point = new Point { X = 20, Y = 20 };
        replay.Add();
        replay.Detector.Mouse(new(WM_LBUTTONDOWN, point, 11, false, false));
        var old = replay.Detector.BeginQuery(101);

        replay.At = 110;
        replay.Router.Dispatch(new ObservedEvent(ObservedKind.DisplayInvalidated, 1, 0, replay.At));
        replay.Detector.Complete(old, replay.Layout, 7, null);
        replay.Detector.Mouse(new(WM_LBUTTONUP, point, 11, false, false));
        replay.Detector.Mouse(new(WM_LBUTTONDOWN, point, 11, false, false));
        replay.Detector.Mouse(new(WM_LBUTTONUP, point, 11, false, false));
        replay.At = 130;
        replay.Detector.Complete(replay.Detector.BeginQuery(120), replay.Layout, 7, null);
        Equal(0, replay.Output.Count);

        replay.Detector.Mouse(new(WM_LBUTTONDOWN, point, 11, false, false));
        replay.Detector.Mouse(new(WM_LBUTTONUP, point, 11, false, false));
        replay.At = 150;
        replay.Detector.Complete(replay.Detector.BeginQuery(140), replay.Layout, 7, null);
        Equal(1, replay.Output.Count);
    }

    private static void TaskbarConcurrentInputs(bool displayChanges)
    {
        var replay = new TaskbarReplay("mouse", "valid");
        if (displayChanges)
            replay.AfterOutput = () => replay.DisplayTopology = "changed";
        replay.Add();
        replay.At = 110;
        replay.Add();
        replay.At = 200;
        var query = replay.Detector.BeginQuery(111);
        replay.Detector.Complete(query, replay.Layout, 7, null);
        int expected = displayChanges ? 1 : 2;
        Equal(expected, replay.Output.Count);
        Equal(
            expected,
            replay.Output.Cast<CandidateEnvelope>().Select(e => e.transaction).Distinct().Count()
        );
        replay.Detector.Complete(query, replay.Layout, 7, null);
        Equal(expected, replay.Output.Count);
    }

    private static void TaskbarResetCompletion()
    {
        var replay = new TaskbarReplay("mouse", "valid");
        replay.Add();
        var old = replay.Detector.BeginQuery(101);
        replay.Detector.Start(1);
        replay.At = 120;
        replay.Add();
        replay.At = 200;
        replay.Detector.Complete(old, replay.Layout, 7, null);
        Equal(0, replay.Output.Count);
        replay.Detector.Complete(replay.Detector.BeginQuery(121), replay.Layout, 7, null);
        Equal(1, replay.Output.Count);
    }

    private static void TaskbarPendingOverflow()
    {
        var replay = new TaskbarReplay("mouse", "valid");
        for (int i = 0; i < 17; i++)
            replay.Add();
        replay.At = 200;
        replay.Detector.Complete(replay.Detector.BeginQuery(101), replay.Layout, 7, null);
        Equal(0, replay.Output.Count);
    }

    private sealed class TaskbarReplay
    {
        private readonly string origin,
            mode;
        private readonly DetectionSession session = new();
        private readonly WindowSwitchDetector switching;
        internal readonly List<object> Output = new();
        internal readonly DetectionRouter Router = new();
        internal readonly TaskbarDetector Detector;
        internal readonly DisplayTopology Topology;
        internal long At = 100;
        internal Func<long>? ReadClock;
        internal string? DisplayTopology = "initial";
        internal Action? AfterOutput;
        internal nint Active = 12;
        internal readonly TaskbarSnapshot Layout = new(
            null,
            11,
            0,
            0,
            100,
            40,
            new[] { new TaskbarItem("fixture", 0, 0, 40, 40) }
        );
        private bool Key => origin == "key";

        internal TaskbarReplay(
            string origin,
            string mode,
            string? itemId = null,
            Func<TaskbarWindowBaseline?>? capture = null,
            bool defaultLaunch = false
        )
        {
            this.origin = origin;
            this.mode = mode;
            if (itemId is not null)
                Layout = Layout with
                {
                    Items = [Layout.Items[0] with { Id = itemId }],
                    VerifiedLaunchPins = defaultLaunch
                        ? TaskbarSnapshot.PinFlag(StandardApp.Explorer)
                        : 0,
                };
            session.Start(1);
            var sink = new CandidateSink(candidate =>
            {
                Output.Add(candidate);
                AfterOutput?.Invoke();
            });
            sink.Start(1, 2);
            Router.Reset(1);
            Topology = new(() => DisplayTopology);
            Detector = new TaskbarDetector(
                session,
                sink,
                () => ReadClock?.Invoke() ?? At,
                Topology.Capture,
                () => "2026-11-15",
                capture,
                () => Active
            ).Register(Router);
            Detector.Start(1);
            Detector.Neutral(true);
            switching = new(session, sink, new DetectionRouter(), session.Allocator(1), new());
            switching.Start(1);
            switching.Dispatch(new SwitchNeutralEvent(1, 0, true));
        }

        internal void Add() =>
            Detector.Add(
                new(
                    origin,
                    mode == "slot" ? 2 : 1,
                    mode == "unknown" ? TaskbarSnapshot.Unknown : Layout,
                    mode == "stale" ? -651 : 50,
                    7
                )
            );

        internal void ConfirmAdmission()
        {
            var query = Detector.BeginQuery(mode == "early" ? 99 : 101);
            Add();
            Equal(0, Output.Count);
            Interrupt();
            At =
                mode == "timeout" ? 2601
                : mode == "delay" ? 2500
                : 200;
            var result = Result();
            Detector.Complete(query, result, mode == "process" ? 8u : 7u, new(0, 0, 1920, 1080));
            bool accepted = mode is "valid" or "delay";
            AssertCount(accepted);
            Detector.Complete(query, result, 7, null);
            AssertCount(accepted);
            if (accepted)
                Export();
        }

        private TaskbarSnapshot Result() =>
            mode switch
            {
                "failure" => TaskbarSnapshot.Unknown,
                "reorder" => Layout with
                {
                    Items = new[] { new TaskbarItem("other", 0, 0, 40, 40) },
                },
                _ => Layout,
            };

        private void Interrupt()
        {
            switch (mode)
            {
                case "stop":
                    Detector.Stop();
                    break;
                case "reset":
                    Detector.Start(1);
                    break;
                case "lease":
                    session.Stop();
                    session.Start(1);
                    break;
                case "cancel":
                    Detector.Cancel();
                    break;
            }
        }

        internal void ReplayInput()
        {
            At = 50;
            Detector.Complete(
                Detector.BeginQuery(0),
                mode == "unknown" ? TaskbarSnapshot.Unknown : Layout,
                7,
                null
            );
            At = 100;
            if (Key)
                PressKeys();
            else
                Click();
            Equal(0, Output.Count);
            switching.Dispatch(new SwitchForegroundEvent(1, 150, 13, 13, new(13, 9), 100, 150));
            switching.Dispatch(new SwitchPollEvent(1, 500, new(13, 9), null));
            Interrupt();
            At = mode == "delay" ? 2000 : 200;
            Detector.Complete(Detector.BeginQuery(151), Result(), 7, null);
            AssertCount(InputAccepted());
            if (mode == "shift")
                Export();
        }

        private bool InputAccepted() =>
            mode is "valid" or "repeat" or "delay" or "shift"
            || Key && mode is "root" or "unreleased";

        private void PressKeys()
        {
            Detector.Key(new(VK_LWIN, true, false, false));
            if (mode == "shift")
                Detector.Key(new(0xa0, true, false, false));
            Detector.Key(
                new(0x31, true, mode == "injected", mode == "modifier")
                {
                    WinDown = true,
                    Shift = mode == "shift",
                }
            );
            if (mode == "repeat")
                Detector.Key(new(0x31, true, false, false) { WinDown = true });
            switching.Dispatch(new SwitchKeyEvent(1, 100, VK_LWIN, true, false, new(12, 8)));
            switching.Dispatch(new SwitchKeyEvent(1, 100, 0x31, true, false, null));
        }

        private void Click()
        {
            var point = new Point { X = 20, Y = 20 };
            Detector.Mouse(
                new(
                    WM_LBUTTONDOWN,
                    point,
                    mode == "root" ? 99 : 11,
                    mode == "injected",
                    mode == "modifier"
                )
            );
            if (mode != "unreleased")
                Detector.Mouse(new(WM_LBUTTONUP, point, 11, false, mode == "modifier"));
            // Taskbar classes are ineligible W01 targets independently of UIA results.
            switching.Dispatch(
                new SwitchMouseEvent(1, 100, WM_LBUTTONDOWN, null, new(12, 8), false, false)
            );
            switching.Dispatch(
                new SwitchMouseEvent(1, 110, WM_LBUTTONUP, null, null, false, false)
            );
        }

        private void AssertCount(bool accepted)
        {
            Equal(accepted ? 1 : 0, Output.Count);
            if (!accepted)
                return;
            var envelope = (CandidateEnvelope)Output.Single();
            Equal("independent-results", envelope.route);
            Equal(
                true,
                ((IndependentResultsEvidence)envelope.evidence).results.Single()
                    is IndependentTaskbarProof { slot: 1, mappingConfirmed: true }
            );
        }

        private void Export() =>
            independentMouseSamples.Add(
                new
                {
                    line = System.Text.Json.JsonSerializer.Serialize(
                        (CandidateEnvelope)Output.Single()
                    ),
                    expected = new[] { mode == "shift" ? "W18" : "W12" },
                    origin,
                }
            );
    }
}
