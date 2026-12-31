using static E2EWin32;

internal sealed class ShellTrial(string cli, DriverCommands commands, string route = "standby")
{
    internal readonly ShellControls Controls = new(cli);
    internal readonly ShellFixture App = new(Guid.NewGuid());
    internal readonly Target Anchor = new(FixtureAction.Close) { ShowInTaskbar = false };
    internal string Stage = "shell-setup";
    private bool interrupted;
    private uint? menuIdle;
    private Observations? idle;
    private string? changedAt,
        changedBy;

    internal void StartWaitingGuard()
    {
        idle = new();
        ObserveWaiting(commands.Source.InitialInput);
    }

    internal void ObserveWaiting(uint? baseline = null)
    {
        menuIdle = baseline ?? LastInputTick();
        if (idle != null)
            Require(idle.WatchIdle(menuIdle.Value));
    }

    internal void PauseWaiting()
    {
        CheckWaiting();
        idle?.StopMonitoring();
    }

    private string? focusIssue;
    private string? cleanupStage;
    private object? taskbar,
        launch,
        systemTool,
        guard;
    private bool shellRestored,
        shortcutRemoved,
        fixtureStopped,
        catalogRemoved;

    private static bool Supported(string name) =>
        name
            is "start"
                or "search"
                or "search-click"
                or "search-settings-read"
                or "taskbar-cold"
                or NotificationCenter.Route
        || WindowsTool.Supports(name)
        || SearchLaunchAcceptance.Tool(name) is not null
        || SearchLaunchAcceptance.TaskbarRoute(name)
        || IsStartOsRoute(name)
        || GuardTrial.Supports(name);

    private static bool IsStartOsRoute(string route) =>
        (
            route.StartsWith("os-start-", StringComparison.Ordinal)
            || route.StartsWith("os-shift-", StringComparison.Ordinal)
        ) && SearchLaunchAcceptance.TaskbarRoute(route[3..]);

    internal static int Run(string route, string cli)
    {
        if (!Supported(route))
            return 2;
        var baseline = LastInputTick();
        var commands = new DriverCommands();
        if (!commands.Authorized(requireDriver: route != NotificationCenter.Route))
            return 2;
        var desktop = commands.Source;
        var probe = new ShellTrial(cli, commands, route);
        if (route == NotificationCenter.Route)
        {
            if (LastInputTick() != baseline)
                return 2;
            probe.center = new(probe, baseline);
        }
        using var form = probe.Anchor;
        if (route == "guard-switch")
            form.ShowInTaskbar = true;
        int result = 2;
        using var context = new ApplicationContext();
        probe.Anchor.Shown += async (_, _) =>
        {
            result = await probe.Execute(desktop);
            context.ExitThread();
        };
        if (!desktop.Unchanged)
            return 2;
        probe.Anchor.Show();
        if (!IsWindowVisible(probe.Anchor.Handle))
            ShowWindow(probe.Anchor.Handle, 1);
        Application.Run(context);
        return result;
    }

    private NotificationCenter? center;

    private Task<string?> Exercise()
    {
        if (center != null)
            return ExerciseWithCleanup(center.Open, center.Restore);
        if (GuardTrial.Supports(route))
            return ExerciseGuard();
        if (route == "search-settings-read")
            return ExerciseSearchRead();
        if (SearchLaunchAcceptance.Tool(route) is { } searchTool)
            return ExerciseSearchClick(searchTool);
        if (SearchLaunchAcceptance.TaskbarRoute(route) || IsStartOsRoute(route))
            return ExerciseShellTaskbar();
        return WindowsTool.Supports(route) ? ExerciseTool() : ExerciseFixture();
    }

    private async Task<string?> ExerciseSearchRead()
    {
        var menu = new LaunchMenu(this, route);
        var failure = await ExerciseWithCleanup(
            async () =>
            {
                StartWaitingGuard();
                await Focus();
                await menu.ReadSettings();
            },
            menu.Restore
        );
        launch = menu.Report ?? menu.Availability;
        return failure;
    }

    private async Task<string?> ExerciseSearchClick(string app)
    {
        var menu = new LaunchMenu(this, route);
        var tool = new WindowsTool(this, app);
        using var acceptance = new SearchLaunchAcceptance();
        System.Text.Json.JsonElement[] candidates = [];
        var failure = await ExerciseWithCleanup(
            async () =>
            {
                StartWaitingGuard();
                await Focus();
                Stage = "search-standard-arm";
                await acceptance.Start();
                if (route.StartsWith("start-", StringComparison.Ordinal))
                    await menu.ClickStandardStart(acceptance, tool);
                else
                    await menu.ClickStandardSearch(acceptance, tool);
                await Task.Delay(650);
                Stage = "search-standard-finish";
                candidates = await acceptance.Finish();
            },
            async () =>
            {
                try
                {
                    await tool.Restore();
                }
                finally
                {
                    await menu.Restore();
                }
            }
        );
        systemTool = tool.Report;
        launch = new
        {
            via = route,
            candidates,
            diagnostics = acceptance.DiagnosticCounts,
        };
        return failure;
    }

    private bool Restored(ForegroundSnapshot desktop) =>
        shellRestored && desktop.IsForeground && !interrupted;

    private async Task<string?> ExerciseShellTaskbar()
    {
        var shortcut = new ShellShortcut(App);
        using var stop = App.CreateLease();
        var pin = new TaskbarPin(this, stop);
        bool osOnly = IsStartOsRoute(route);
        var menu = new LaunchMenu(this, osOnly ? route[3..] : route);
        using var acceptance = osOnly ? null : new SearchLaunchAcceptance();
        bool existing = route.EndsWith("-existing-click", StringComparison.Ordinal);
        bool additional = route.EndsWith("-additional-click", StringComparison.Ordinal);
        using var permitAdditional = additional ? App.AllowAdditionalWindow() : null;
        int slot = 0;
        bool activated = false;
        bool windowSeen = false;
        System.Text.Json.JsonElement[] candidates = [];
        var failure = await ExerciseWithCleanup(
            async () =>
            {
                nint expected = await PrepareTaskbarFixture(
                    shortcut,
                    pin,
                    menu,
                    existing || additional
                );
                if (acceptance != null)
                    await acceptance.Start();
                try
                {
                    slot = await ActivatePinned(pin, menu, acceptance);
                    Stage = "shell-taskbar-foreground";
                    await Until(() =>
                    {
                        windowSeen |= App.Window != 0;
                        return PinnedWindowActive(expected, existing, additional);
                    });
                    activated = true;
                    await Task.Delay(1000);
                }
                finally
                {
                    if (acceptance != null)
                        candidates = await acceptance.Finish();
                }
            },
            () => RestoreShellTaskbar(menu, pin)
        );
        var removed = await RemoveFixture(stop, shortcut);
        taskbar = pin.Report;
        launch = new
        {
            via = route,
            slot,
            existing,
            activated,
            windowSeen,
            candidates,
            diagnostics = acceptance?.DiagnosticCounts,
            availability = menu.Availability,
            startPinRestored = menu.StartPinRestored,
            startPinFailure = menu.StartPinFailure,
            pinnedFixtureStatus = menu.PinnedFixtureStatus,
        };
        return failure ?? removed;
    }

    private bool PinnedWindowActive(nint expected, bool existing, bool additional)
    {
        var active = GetForegroundWindow();
        if (!App.Owns(active))
            return false;
        if (additional)
            return active != expected && App.Owns(expected);
        return !existing || active == expected;
    }

    private async Task<int> ActivatePinned(
        TaskbarPin pin,
        LaunchMenu menu,
        SearchLaunchAcceptance? acceptance
    )
    {
        if (route.Contains("shift-", StringComparison.Ordinal))
            return await pin.OpenAdditional(route.Contains("shift-key-", StringComparison.Ordinal));
        int slot = 0;
        await menu.ClickTaskbarApp(acceptance, async () => slot = await pin.Slot());
        return slot;
    }

    private async Task<nint> PrepareTaskbarFixture(
        ShellShortcut shortcut,
        TaskbarPin pin,
        LaunchMenu menu,
        bool existing
    )
    {
        await Register(shortcut, taskbarIdentity: true);
        // AppsFolder registration precedes publication by Start and Search.
        if (menu.IsPinnedStart)
        {
            await Task.Delay(20000);
            await menu.PinFixtureToStart();
        }
        await pin.Prepare(keepRunning: existing);
        nint expected = App.Window;
        Require(existing ? App.Owns(expected) : App.Stopped);
        if (!menu.IsPinnedStart)
            await Task.Delay(20000);
        return expected;
    }

    private async Task RestoreShellTaskbar(LaunchMenu menu, TaskbarPin pin)
    {
        string? menuFailure = null;
        try
        {
            try
            {
                await menu.Restore();
            }
            catch
            {
                menuFailure = Stage;
                throw;
            }
            finally
            {
                await menu.RestoreFixtureStartPin();
            }
        }
        catch
        {
            menuFailure ??= Stage;
            throw;
        }
        finally
        {
            try
            {
                await pin.Restore();
            }
            finally
            {
                if (menuFailure != null)
                    Stage = menuFailure;
            }
        }
    }

    private async Task<int> Execute(ForegroundSnapshot desktop)
    {
        string? failure = await Exercise();
        returning = LastInputTick();
        interrupted |= OtherInput();
        idle?.Dispose();
        idle = null;
        string restoration = await RestoreDesktop(desktop);
        if (Restored(desktop) && center == null)
            DriverCommands.Offer(returning);
        Program.Write(
            "cleanup",
            new
            {
                foregroundRestored = desktop.IsForeground,
                restoration,
                shellRestored,
                shortcutRemoved,
                fixtureStopped,
                catalogRemoved,
                interrupted,
                taskbar,
                launch,
                systemTool,
                guard,
                cleanupStage,
                focusIssue,
                changedAt,
                changedBy,
            }
        );
        if (!Restored(desktop))
            failure ??= "shell-cleanup-unconfirmed";
        Program.Write(failure ?? "shell-passed");
        return failure == null ? 0 : 1;
    }

    private async Task<string?> ExerciseGuard()
    {
        var probe = new GuardTrial(this, route);
        try
        {
            StartWaitingGuard();
            await probe.Run(cli, commands);
            shellRestored = true;
            return null;
        }
        catch (Exception)
        {
            return Stage;
        }
        finally
        {
            interrupted |= probe.Interrupted;
            guard = probe.Report;
        }
    }

    private async Task<string?> ExerciseWithCleanup(Func<Task> exercise, Func<Task> restore)
    {
        string? failure = null;
        try
        {
            await exercise();
        }
        catch (Exception)
        {
            failure = Stage;
        }
        try
        {
            await restore();
            shellRestored = true;
        }
        catch (Exception)
        {
            cleanupStage = Stage;
            failure ??= Stage;
        }
        return failure;
    }

    private async Task<string?> ExerciseTool()
    {
        var tool = new WindowsTool(this, route);
        var failure = await ExerciseWithCleanup(
            async () =>
            {
                StartWaitingGuard();
                await Focus();
                await tool.Run();
            },
            tool.Restore
        );
        systemTool = tool.Report;
        return failure;
    }

    private bool ColdLaunch => route == "taskbar-cold";

    private async Task<string?> ExerciseFixture()
    {
        var shortcut = new ShellShortcut(App);
        using var stop = App.CreateLease();
        string? failure = ColdLaunch
            ? await ExercisePinnedLaunch(shortcut, stop)
            : await ExerciseMenuLaunch(shortcut);
        var removed = await RemoveFixture(stop, shortcut);
        return failure ?? removed;
    }

    private async Task<string?> ExercisePinnedLaunch(ShellShortcut shortcut, EventWaitHandle stop)
    {
        var pin = new TaskbarPin(this, stop);
        var failure = await ExerciseWithCleanup(
            async () =>
            {
                await Register(shortcut);
                await pin.Prepare();
                await WaitForTests();
            },
            pin.Restore
        );
        taskbar = pin.Report;
        return failure;
    }

    private async Task<string?> ExerciseMenuLaunch(ShellShortcut shortcut)
    {
        var menu = new LaunchMenu(this, route);
        var failure = await ExerciseWithCleanup(
            async () =>
            {
                await Register(shortcut);
                await menu.Launch();
            },
            menu.Restore
        );
        launch = menu.Report ?? menu.Availability;
        return failure;
    }

    private async Task Register(ShellShortcut shortcut, bool taskbarIdentity = false)
    {
        StartWaitingGuard();
        await Focus();
        Stage = "shell-install";
        shortcut.Install(ColdLaunch || taskbarIdentity);
        Stage = "shell-catalog";
        await Until(shortcut.Listed, 12000);
    }

    private async Task<string?> RemoveFixture(EventWaitHandle stop, ShellShortcut shortcut)
    {
        try
        {
            Stage = "shell-stop";
            await StopApp(stop);
            fixtureStopped = true;
            Stage = "shell-files-cleanup";
            Require(shortcut.Remove());
            shortcutRemoved = true;
            Stage = "shell-catalog-cleanup";
            await Until(() => !shortcut.Listed(), 8000);
            catalogRemoved = true;
            return null;
        }
        catch (Exception)
        {
            cleanupStage ??= Stage;
            return Stage;
        }
    }

    private uint returning;

    private async Task<string> RestoreDesktop(ForegroundSnapshot desktop)
    {
        string restoration = interrupted || !Neutral() ? "unsafe" : desktop.Restore();
        if (restoration != "restore-denied" || commands.Disconnected)
            return restoration;
        if (Anchor.FocusClick() is { } gesture)
        {
            try
            {
                Require(menuIdle == returning);
                returning = await FocusClick(gesture);
                restoration = desktop.Restore();
            }
            catch (Exception)
            {
                return "anchor-click";
            }
        }
        return restoration;
    }

    internal async Task<uint> FocusClick(FixtureGesture gesture)
    {
        Require(menuIdle != null);
        await Input(Anchor.Handle, gesture);
        uint current = LastInputTick();
        Require(menuIdle == current);
        return current;
    }

    private async Task WaitForTests()
    {
        Stage = "shell-waiting";
        Guard(Anchor.Handle);
        // The product driver owns the input hooks only for the launch.
        // Guard all waits before pinning and again before unpinning.
        Require(menuIdle != null && DriverCommands.Offer(menuIdle.Value));
        idle!.StopMonitoring();
        menuIdle = null;
        interrupted = true;
        Program.Write("pinned", new { token = App.Token });
        await WaitForRestore();
        interrupted = false;
    }

    private void ResumePinned(string? command)
    {
        Stage = "pin-handoff";
        var current = LastInputTick();
        Require(DriverCommands.Accepts(command, "resume", current));
        Require(Neutral() && GetForegroundWindow() == Anchor.Handle);
        ObserveWaiting(current);
    }

    internal async Task WaitForRestore()
    {
        long deadline = Environment.TickCount64 + (ColdLaunch ? 125_000 : 35_000);
        while (!commands.Disconnected && Environment.TickCount64 < deadline)
        {
            if (commands.TryRead(out string? command))
            {
                if (ColdLaunch)
                    ResumePinned(command);
                else
                    Require(command == "restore");
                return;
            }
            await Task.Delay(75);
        }
        throw new InvalidOperationException();
    }

    private bool PrepareAnchor(nint peer)
    {
        var current = GetForegroundWindow();
        Guard(current);
        Require(current == peer || ForegroundSnapshot.Owns(current));
        focusIssue = Anchor.Prepare(peer);
        return focusIssue == "target-ready";
    }

    internal async Task Focus(nint source = 0)
    {
        Stage = "shell-anchor";
        nint peer = source != 0 ? source : commands.Source.Window;
        await Until(() => PrepareAnchor(peer));
        await Task.Delay(200);
        Guard(Anchor.Handle);
    }

    internal async Task StopApp(EventWaitHandle stop)
    {
        stop.Set();
        await Until(() => App.Stopped);
        await Task.Delay(250);
    }

    internal static void Require(bool pass)
    {
        if (!pass)
            throw new InvalidOperationException();
    }

    internal static async Task Until(Func<bool> test, int milliseconds = 5000)
    {
        long limit = Environment.TickCount64 + milliseconds;
        while (!test())
        {
            Require(Environment.TickCount64 < limit);
            await Task.Delay(80);
        }
    }

    private bool OtherInput() =>
        idle?.Interruption != null || (menuIdle is { } sample && LastInputTick() != sample);

    private void CheckWaiting()
    {
        if (OtherInput())
        {
            interrupted = true;
            changedAt ??= Stage;
            changedBy ??= idle?.Interruption ?? "session-time-only";
            Stage = "menu-other-input";
        }
        Require(!interrupted && InputDesktopName() == "Default");
    }

    internal void Guard(nint window)
    {
        CheckWaiting();
        Require(Neutral() && window != 0 && GetForegroundWindow() == window);
    }

    internal bool CanUnpin => !interrupted && !commands.Disconnected;

    internal bool CanSubmitSearch() =>
        !commands.Disconnected && idle?.Interruption == null && menuIdle == LastInputTick();

    internal void BeforeInvoke(nint window, bool recovery = false)
    {
        Require(recovery || !commands.Disconnected);
        Guard(window);
    }

    internal async Task Input(nint window, FixtureGesture gesture, bool recovery = false)
    {
        BeforeInvoke(window, recovery);
        using var observations = new Observations();
        var command = new WinAppInvocation(null, observations);
        try
        {
            Require(observations.Begin(window, 0, gesture));
            PauseWaiting();
            Guard(window);
            Require(command.Start(cli, window, gesture));
            await PollInput(command, observations, recovery, gesture.WheelDelta.HasValue);
        }
        finally
        {
            bool released = await command.StopWhilePumping();
            interrupted |= !released || observations.Interruption != null;
            if (!interrupted)
                ObserveWaiting();
            Stage = observations.Interruption ?? Stage;
            observations.StopMonitoring();
        }
        Require(!interrupted);
    }

    private async Task PollInput(
        WinAppInvocation command,
        Observations observations,
        bool recovery,
        bool wheel
    )
    {
        while (true)
        {
            if (observations.Interruption is { } problem)
                command.Cancel(problem);
            if (commands.Disconnected && !recovery)
                command.Cancel("interrupted");
            if (InputDesktopName() != "Default")
                command.Cancel("interrupted");
            if (command.Poll() is { } status)
            {
                CheckInputResult(status.State, wheel);
                return;
            }
            await Task.Delay(15);
        }
    }

    private void CheckInputResult(string state, bool wheel)
    {
        if (state == "injected")
            return;
        if (wheel)
            Stage = state;
        throw new InvalidOperationException();
    }
}
