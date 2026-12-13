using System.Windows.Forms;
using static E2EWin32;
using static Program;

internal sealed class Automation(
    DesktopProcess product,
    DriverCommands commands,
    EventWaitHandle scope,
    string winapp,
    string appId
)
{
    private static readonly Dictionary<string, FixtureAction> actions = new()
    {
        ["close"] = FixtureAction.Close,
        ["maximize"] = FixtureAction.Maximize,
        ["right"] = FixtureAction.Right,
        ["double"] = FixtureAction.Double,
        ["switch"] = FixtureAction.Switch,
        ["restore"] = FixtureAction.Restore,
        ["snap-left"] = FixtureAction.SnapLeft,
        ["snap-right"] = FixtureAction.SnapRight,
        ["quarter-left"] = FixtureAction.QuarterLeft,
        ["move-right"] = FixtureAction.MoveRight,
        ["move-unaligned"] = FixtureAction.MoveUnaligned,
        ["taskbar"] = FixtureAction.Taskbar,
    };

    private Target? target,
        alternate;
    private FixtureAction action;
    private nint window;
    private WinAppInvocation? input;
    private bool inputTerminated = true;
    private bool acted,
        success,
        taskbarIdentity;
    private long deadline;

    internal int Run(string executable)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        taskbarIdentity = SetCurrentProcessExplicitAppUserModelID(appId) == 0;
        var desktop = ForegroundSnapshot.Capture();
        using var observations = new Observations();
        if (!StartProduct(executable, observations))
            return 2;
        try
        {
            Pump(observations);
        }
        finally
        {
            Cleanup(observations, desktop);
        }
        return success ? 0 : 1;
    }

    private bool StartProduct(string executable, Observations observations)
    {
        const string args =
            "--final-natural-acceptance --isolated-automation --caption-diagnostics";
        if (observations.Active && product.Start(executable, args))
            return true;
        Write("hooks-or-app-launch-unavailable");
        return false;
    }

    private void Cleanup(Observations observations, ForegroundSnapshot desktop)
    {
        if (input is not null)
            inputTerminated = input.Stop();
        bool released = inputTerminated && Released(observations);
        if (!released)
            Write("input-release-unconfirmed");
        bool restore = released && observations.Interruption is null;
        if (restore)
            desktop.Restore();
        target?.Dispose();
        alternate?.Dispose();
        Write(
            "cleanup",
            new { foregroundRestored = desktop.IsForeground, winAppTerminated = inputTerminated }
        );
    }

    private static bool Released(Observations observations) =>
        observations.RecoverRelease() && InputDesktopName() == "Default" && Neutral();

    private void Pump(Observations observations)
    {
        using var context = new ApplicationContext();
        using var timer = new System.Windows.Forms.Timer { Interval = 25 };
        deadline = Environment.TickCount64 + 90_000;
        timer.Tick += (_, _) => Poll(observations, context);
        timer.Start();
        Write("started");
        Application.Run(context);
    }

    private void Poll(Observations observations, ApplicationContext context)
    {
        var stop = StopReason(observations);
        if (input is not null)
        {
            PollInput(context, stop);
            return;
        }
        if (stop is not null)
        {
            Write(stop);
            context.ExitThread();
        }
        else if (commands.TryRead(out var command) && command is not null)
            Execute(command, observations, context);
    }

    private string? StopReason(Observations observations)
    {
        if (commands.Disconnected)
            return "interrupted";
        if (InputDesktopName() != "Default")
            return "desktop-changed";
        return Environment.TickCount64 >= deadline ? "desktop-deadline" : observations.Interruption;
    }

    private void PollInput(ApplicationContext context, string? stop)
    {
        if (stop is not null)
            input!.Cancel(stop);
        if (input!.Poll() is not { } result)
            return;
        inputTerminated = input.Stop();
        input = null;
        if (!inputTerminated)
        {
            Write("winapp-shutdown-unconfirmed");
            context.ExitThread();
            return;
        }
        Write(result.State, result.ExitCode);
        if (result.State != "injected")
            context.ExitThread();
    }

    private void Execute(string command, Observations observations, ApplicationContext context)
    {
        if (RespondToProductCommand(command, context))
            return;
        if (actions.TryGetValue(command, out var requested))
        {
            CreateTarget(requested);
            return;
        }
        if (target is null)
        {
            Write("invalid-command");
            return;
        }
        RunTrialCommand(command, observations);
    }

    private bool RespondToProductCommand(string command, ApplicationContext context)
    {
        if (command is not ("app-state" or "quit") && !product.Exited)
            return false;
        Write(product.Exited ? "app-exit" : "app-running", product.ExitCode);
        if (command == "app-state")
            return true;
        success = command == "quit" && product.ExitCode == 0;
        context.ExitThread();
        return true;
    }

    private void RunTrialCommand(string command, Observations observations)
    {
        if (command == "measure" && acted)
        {
            Write(
                "measured",
                new { os = target!.Result(window, AlternateHandle), events = observations.Report() }
            );
            observations.StopMonitoring();
            return;
        }
        if (acted)
        {
            Write("invalid-command");
            return;
        }
        if (command == "prepare")
        {
            Write(target!.Prepare());
            return;
        }
        if (ReadSlot(command) is { } slot)
            StartInput(observations, slot);
        else
            Write("invalid-command");
    }

    private int? ReadSlot(string command)
    {
        if (action != FixtureAction.Taskbar)
            return command == "act" ? 0 : null;
        if (!command.StartsWith("act-", StringComparison.Ordinal))
            return null;
        return int.TryParse(command.AsSpan(4), out int slot) && slot is >= 1 and <= 10
            ? slot
            : null;
    }

    private nint AlternateHandle => alternate?.Handle ?? 0;

    private void CreateTarget(FixtureAction requested)
    {
        var fixture = new Target(requested);
        if (!TryPrepareFixture(fixture, requested, out nint bar))
        {
            fixture.Dispose();
            return;
        }
        // Keep the supported fixture in the foreground until its replacement is ready.
        target?.Dispose();
        alternate?.Dispose();
        alternate = null;
        if (requested is FixtureAction.Switch or FixtureAction.Taskbar)
            CreateAlternate();
        target = fixture;
        window = ShowFixture(fixture);
        action = requested;
        acted = false;
        Write("target-created", bar == 0 ? null : new { taskbar = bar.ToInt64(), appId });
    }

    private bool TryPrepareFixture(Target fixture, FixtureAction requested, out nint bar)
    {
        bar = 0;
        if (requested == FixtureAction.Taskbar)
        {
            bar = taskbarIdentity ? FindWindowW("Shell_TrayWnd", null) : 0;
            if (!HorizontalTaskbar(bar))
            {
                Write("taskbar-fixture-unavailable");
                return false;
            }
        }
        if (!fixture.SetupMonitor())
        {
            Write("monitor-layout-unavailable");
            return false;
        }
        return true;
    }

    private void CreateAlternate()
    {
        alternate = new Target(FixtureAction.Close);
        ShowFixture(alternate);
        alternate.Prepare();
    }

    private static nint ShowFixture(Target form)
    {
        form.Show();
        nint handle = form.Handle;
        // A hidden driver can inherit SW_HIDE for its first ShowWindow call.
        if (!IsWindowVisible(handle))
            ShowWindow(handle, 1);
        SetForegroundWindow(handle);
        return handle;
    }

    private void StartInput(Observations observations, int slot)
    {
        acted = true;
        if (!SwitchPrepared())
        {
            Write("switch-fixture-order-unconfirmed");
            return;
        }
        string? issue = target!.Plan(slot, out var gesture);
        if (issue is not null)
        {
            Write(issue);
            return;
        }
        if (!observations.Begin(window, AlternateHandle, gesture!))
        {
            Write("input-hooks-unavailable");
            return;
        }
        input = new(scope, observations);
        if (input.Start(winapp, window, gesture!))
            return;
        inputTerminated = input.Stop();
        input = null;
        Write("winapp-start-failed");
    }

    private bool SwitchPrepared() =>
        action != FixtureAction.Switch || ForegroundSnapshot.SwitchPair(window, AlternateHandle);

    private static bool HorizontalTaskbar(nint bar)
    {
        if (bar == 0 || !IsWindowVisible(bar))
            return false;
        if ((GetWindowLongPtrW(bar, -20) & 0x400000) != 0)
            return false;
        return GetWindowRect(bar, out var frame)
            && frame.Right - frame.Left > frame.Bottom - frame.Top;
    }
}
