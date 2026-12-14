using System.Windows.Forms;
using static E2EWin32;
using static Program;
using Point = E2EWin32.Point;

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
        ["quarter-key"] = FixtureAction.QuarterKey,
        ["switch-twice"] = FixtureAction.SwitchTwice,
        ["switch-escape"] = FixtureAction.SwitchEscape,
        ["background-click"] = FixtureAction.BackgroundClick,
        ["background-max"] = FixtureAction.BackgroundMax,
        ["background-min"] = FixtureAction.BackgroundMin,
        ["taskbar-click"] = FixtureAction.TaskbarClick,
        ["compound-max"] = FixtureAction.CompoundMax,
        ["compound-quarter"] = FixtureAction.CompoundQuarter,
        ["drag-return"] = FixtureAction.DragReturn,
        ["drag-cancel"] = FixtureAction.DragCancel,
    };

    private Target? target,
        alternate,
        third;
    private FixtureAction action;
    private nint window;
    private WinAppInvocation? input;
    private readonly TaskbarPointReader taskbarPoint = new(appId);
    private bool inputTerminated = true;
    private long inputRecoveryDeadline;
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
        using var reader = taskbarPoint;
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
        bool released = Released(observations) && inputTerminated;
        if (!released)
            Write("input-release-unconfirmed");
        bool restore = released && observations.Interruption is null;
        if (restore)
            desktop.Restore();
        target?.Dispose();
        alternate?.Dispose();
        third?.Dispose();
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
        deadline = Environment.TickCount64 + 125_000;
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
        if (inputRecoveryDeadline == 0)
            inputRecoveryDeadline = Environment.TickCount64 + 2000;
        inputTerminated = input.Stop();
        if (!inputTerminated)
        {
            if (Environment.TickCount64 < inputRecoveryDeadline)
                return;
            Write("winapp-shutdown-unconfirmed");
            context.ExitThread();
            return;
        }
        input = null;
        inputRecoveryDeadline = 0;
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
                new { os = target!.Result(window, ResultHandle), events = observations.Report() }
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
            StartInput(observations, slot, null);
        else if (action == FixtureAction.TaskbarClick && ReadTaskbarPoint(command) is { } point)
            StartInput(observations, 0, point);
        else
            Write("invalid-command");
    }

    private static Point? ReadTaskbarPoint(string command)
    {
        if (!command.StartsWith("act-", StringComparison.Ordinal))
            return null;
        var coordinate = command[4..].Split(',');
        return
            coordinate.Length == 2
            && int.TryParse(coordinate[0], out int x)
            && int.TryParse(coordinate[1], out int y)
            ? new(x, y)
            : null;
    }

    private int? ReadSlot(string command)
    {
        if (action == FixtureAction.TaskbarClick)
            return null;
        if (action != FixtureAction.Taskbar)
            return command == "act" ? 0 : null;
        if (!command.StartsWith("act-", StringComparison.Ordinal))
            return null;
        return int.TryParse(command.AsSpan(4), out int slot) && slot is >= 1 and <= 10
            ? slot
            : null;
    }

    private nint AlternateHandle => alternate?.Handle ?? 0;
    private nint ResultHandle => third?.Handle ?? AlternateHandle;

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
        third?.Dispose();
        alternate = null;
        third = null;
        if (requested == FixtureAction.SwitchTwice)
        {
            third = CreateAlternate("Shortcut Expert E2E " + appId);
        }
        if (
            requested
                is FixtureAction.Switch
                    or FixtureAction.SwitchTwice
                    or FixtureAction.SwitchEscape
                    or FixtureAction.Taskbar
                    or FixtureAction.TaskbarClick
            || IsBackground(requested)
        )
            alternate = CreateAlternate();
        if (IsBackground(requested))
            fixture.PositionForBackgroundClick(alternate!);
        target = fixture;
        window = ShowFixture(fixture);
        action = requested;
        acted = false;
        Write("target-created", bar == 0 ? null : new { taskbar = bar.ToInt64(), appId });
    }

    private bool TryPrepareFixture(Target fixture, FixtureAction requested, out nint bar)
    {
        bar = 0;
        if (requested is FixtureAction.Taskbar or FixtureAction.TaskbarClick)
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

    private static bool IsBackground(FixtureAction requested) =>
        requested
            is FixtureAction.BackgroundClick
                or FixtureAction.BackgroundMax
                or FixtureAction.BackgroundMin;

    private static Target CreateAlternate(string? title = null)
    {
        var form = new Target(FixtureAction.Close);
        if (title is not null)
            form.Text = title;
        ShowFixture(form);
        form.Prepare();
        return form;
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

    private void StartInput(Observations observations, int slot, Point? point)
    {
        acted = true;
        string? shellProblem = ShellProblem(point);
        if (shellProblem is not null)
        {
            Write(shellProblem);
            return;
        }
        string? switchProblem = SwitchProblem();
        if (switchProblem is not null)
        {
            Write(switchProblem);
            return;
        }
        string? issue = target!.Plan(slot, alternate, point, out var gesture);
        if (issue is not null)
        {
            Write(issue);
            return;
        }
        if (action == FixtureAction.TaskbarClick)
            gesture!.TaskbarPoint = taskbarPoint;
        if (action == FixtureAction.SwitchTwice)
            gesture!.SwitchSelection = third!.Text;
        if (!observations.Begin(window, ResultHandle, gesture!))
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

    private string? ShellProblem(Point? point) =>
        action switch
        {
            FixtureAction.SwitchTwice => ShellUi.HookProblem(),
            FixtureAction.TaskbarClick => TaskbarButtonProblem(point!.Value),
            _ => null,
        };

    private string? TaskbarButtonProblem(Point point) =>
        ShellUi.HookProblem() ?? taskbarPoint.Prepare(FindWindowW("Shell_TrayWnd", null), point);

    private string? SwitchProblem() =>
        action switch
        {
            FixtureAction.Switch or FixtureAction.SwitchEscape =>
                ForegroundSnapshot.SwitchOrderProblem(window, AlternateHandle),
            FixtureAction.SwitchTwice => ForegroundSnapshot.SwitchOrderProblem(
                window,
                AlternateHandle,
                ResultHandle
            ),
            _ => null,
        };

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
