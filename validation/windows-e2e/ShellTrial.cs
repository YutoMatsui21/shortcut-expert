using static E2EWin32;

internal sealed class ShellTrial(string cli, DriverCommands commands)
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

    private void ObserveWaiting()
    {
        if (idle == null)
            return;
        Require(idle.Begin(0, 0, new("", [])));
        idle.StopInput();
        menuIdle = LastInputTick();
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

    internal static int Run(string route, string cli)
    {
        if (
            route is not ("start" or "search" or "taskbar-cold")
            && !WindowsTool.Supports(route)
            && !GuardTrial.Supports(route)
        )
            return 2;
        var commands = new DriverCommands();
        if (!commands.WaitForPermission())
            return 2;
        if (NonNeutralInputIssue(GetAsyncKeyState) is { } issue)
        {
            Program.Write(issue);
            return 2;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var desktop = ForegroundSnapshot.Capture();
        var probe = new ShellTrial(cli, commands);
        int result = 2;
        using var context = new ApplicationContext();
        probe.Anchor.Shown += async (_, _) =>
        {
            result = await probe.Execute(route, desktop);
            context.ExitThread();
        };
        probe.Anchor.Show();
        if (!IsWindowVisible(probe.Anchor.Handle))
            ShowWindow(probe.Anchor.Handle, 1);
        Application.Run(context);
        return result;
    }

    private async Task<int> Execute(string route, ForegroundSnapshot desktop)
    {
        string? failure =
            GuardTrial.Supports(route) ? await ExerciseGuard(route)
            : WindowsTool.Supports(route) ? await ExerciseTool(route)
            : await ExerciseFixture(route);
        idle?.Dispose();
        idle = null;
        string restoration = await RestoreDesktop(desktop);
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
        if (!shellRestored || !desktop.IsForeground || interrupted)
            failure ??= "shell-cleanup-unconfirmed";
        Program.Write(failure ?? "shell-passed");
        return failure == null ? 0 : 1;
    }

    private async Task<string?> ExerciseGuard(string route)
    {
        var probe = new GuardTrial(this, route);
        try
        {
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
            interrupted = probe.Interrupted;
            guard = probe.Report;
        }
    }

    private async Task<string?> ExerciseTool(string route)
    {
        var tool = new WindowsTool(this, route);
        string? failure = null;
        try
        {
            await Focus();
            await tool.Run();
        }
        catch (Exception)
        {
            failure = Stage;
        }
        try
        {
            await tool.Restore();
            shellRestored = true;
        }
        catch (Exception)
        {
            cleanupStage = Stage;
            failure ??= Stage;
        }
        systemTool = tool.Report;
        return failure;
    }

    private async Task<string?> ExerciseFixture(string route)
    {
        var shortcut = new ShellShortcut(App);
        using var stop = App.CreateLease();
        var menu = new LaunchMenu(this);
        var tray = new TaskbarPin(this, stop);
        string? failure = null;
        bool pin = route == "taskbar-cold";
        try
        {
            await Register(shortcut, route);
            if (pin)
            {
                await tray.Prepare();
                await WaitForTests();
            }
            else
                await menu.Launch(route == "search");
        }
        catch (Exception)
        {
            failure = Stage;
        }
        try
        {
            if (pin)
                await tray.Restore();
            else
                await menu.Restore();
            shellRestored = true;
        }
        catch (Exception)
        {
            cleanupStage = Stage;
            failure ??= Stage;
        }
        taskbar = tray.Report;
        launch = menu.Report ?? (pin ? null : menu.Availability);
        var removed = await RemoveFixture(stop, shortcut);
        return failure ?? removed;
    }

    private async Task Register(ShellShortcut shortcut, string route)
    {
        await Focus();
        if (route != "taskbar-cold")
        {
            idle = new();
            ObserveWaiting();
        }
        Stage = "shell-install";
        shortcut.Install(route != "search");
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

    private async Task<string> RestoreDesktop(ForegroundSnapshot desktop)
    {
        string restoration = interrupted || !Neutral() ? "unsafe" : desktop.Restore();
        if (
            restoration == "restore-denied"
            && !commands.Disconnected
            && Anchor.FocusClick() is { } gesture
        )
        {
            try
            {
                await Input(Anchor.Handle, gesture);
                restoration = desktop.Restore();
            }
            catch (Exception)
            {
                return "anchor-click";
            }
        }
        return restoration;
    }

    private async Task WaitForTests()
    {
        Stage = "shell-waiting";
        Program.Write("pinned", new { token = App.Token });
        long deadline = Environment.TickCount64 + 125_000;
        while (!commands.Disconnected && Environment.TickCount64 < deadline)
        {
            if (commands.TryRead(out string? command))
            {
                Require(command == "restore");
                return;
            }
            await Task.Delay(75);
        }
        throw new InvalidOperationException();
    }

    internal async Task Focus()
    {
        Stage = "shell-anchor";
        await Until(() => (focusIssue = Anchor.Prepare()) == "target-ready");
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

    internal void Guard(nint window)
    {
        if (idle?.Interruption != null || menuIdle is { } sample && LastInputTick() != sample)
        {
            interrupted = true;
            changedAt ??= Stage;
            changedBy ??= idle?.Interruption ?? "session-time-only";
            Stage = "menu-other-input";
        }
        Require(
            !interrupted
                && InputDesktopName() == "Default"
                && Neutral()
                && window != 0
                && GetForegroundWindow() == window
        );
    }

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
        idle?.StopMonitoring();
        using var observations = new Observations();
        var command = new WinAppInvocation(null, observations);
        try
        {
            Require(observations.Begin(window, 0, gesture) && command.Start(cli, window, gesture));
            await PollInput(command, observations, recovery);
        }
        finally
        {
            bool released = command.Stop();
            interrupted |= !released || observations.Interruption != null;
            if (!interrupted)
                ObserveWaiting();
            Stage = observations.Interruption ?? Stage;
            observations.StopMonitoring();
        }
        Require(!interrupted);
    }

    private async Task PollInput(WinAppInvocation command, Observations observations, bool recovery)
    {
        while (true)
        {
            if (observations.Interruption is { } problem)
                command.Cancel(problem);
            if ((commands.Disconnected && !recovery) || InputDesktopName() != "Default")
                command.Cancel("interrupted");
            if (command.Poll() is { } status)
            {
                Require(status.State == "injected");
                return;
            }
            await Task.Delay(15);
        }
    }
}
