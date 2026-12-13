using System.Windows.Forms;
using static E2EWin32;
using static Program;

internal enum FixtureAction
{
    Close,
    Maximize,
    Right,
    Double,
    Switch,
    Restore,
    SnapLeft,
    SnapRight,
    QuarterLeft,
    MoveRight,
    Taskbar,
}

internal sealed class Automation(
    DesktopProcess process,
    DriverCommands commands,
    EventWaitHandle scope,
    string winapp,
    string appId
)
{
    private Target? target;
    private Target? alternate;
    private FixtureAction action;
    private nint window;
    private DesktopProcess? input;
    private long inputDeadline;
    private long? exitObservedAt;
    private bool acted;
    private bool success;
    private bool taskbarIdentity;

    internal int Run(string executable)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        taskbarIdentity = SetCurrentProcessExplicitAppUserModelID(appId) == 0;
        nint original = GetForegroundWindow();
        GetWindowThreadProcessId(original, out uint originalProcess);
        bool cursorKnown = GetCursorPos(out var cursor);
        using var observations = new Observations();
        if (
            !observations.Active
            || !process.Start(
                executable,
                "--final-natural-acceptance --isolated-automation --caption-diagnostics"
            )
        )
        {
            Write("hooks-or-app-launch-unavailable");
            return 2;
        }
        try
        {
            Pump(observations);
        }
        finally
        {
            EndInput(observations);
            if (!Neutral())
                Write("input-release-unconfirmed");
            GetWindowThreadProcessId(GetForegroundWindow(), out uint foregroundProcess);
            GetWindowThreadProcessId(original, out uint existingProcess);
            bool canRestore =
                InputDesktopName() == "Default"
                && observations.Interruption is null
                && foregroundProcess == Environment.ProcessId;
            if (canRestore && originalProcess != 0 && existingProcess == originalProcess)
                Target.Activate(original);
            target?.Dispose();
            alternate?.Dispose();
            if (canRestore && cursorKnown)
                SetCursorPos(cursor.X, cursor.Y);
            Write("cleanup", new { foregroundRestored = GetForegroundWindow() == original });
        }
        return success ? 0 : 1;
    }

    private void Pump(Observations observations)
    {
        using var context = new ApplicationContext();
        using var timer = new System.Windows.Forms.Timer { Interval = 25 };
        long deadline = Environment.TickCount64 + 90_000;
        timer.Tick += (_, _) =>
        {
            string? reason =
                commands.Disconnected ? "interrupted"
                : InputDesktopName() != "Default" ? "desktop-changed"
                : Environment.TickCount64 >= deadline ? "desktop-deadline"
                : observations.Interruption;
            if (reason is not null)
            {
                Write(reason);
                context.ExitThread();
            }
            else if (input is not null)
                PollInput(observations);
            else if (commands.TryRead(out var command) && command is not null)
                Execute(command, observations, context);
        };
        timer.Start();
        Write("started");
        Application.Run(context);
    }

    private void Execute(string command, Observations observations, ApplicationContext context)
    {
        if (command is "app-state" or "quit" || process.Exited)
        {
            Write(process.Exited ? "app-exit" : "app-running", process.ExitCode);
            if (command != "app-state")
            {
                success = command == "quit" && process.ExitCode == 0;
                context.ExitThread();
            }
            return;
        }
        switch (command)
        {
            case "close":
                CreateTarget(FixtureAction.Close);
                break;
            case "maximize":
                CreateTarget(FixtureAction.Maximize);
                break;
            case "right":
                CreateTarget(FixtureAction.Right);
                break;
            case "double":
                CreateTarget(FixtureAction.Double);
                break;
            case "switch":
                CreateTarget(FixtureAction.Switch);
                break;
            case "restore":
                CreateTarget(FixtureAction.Restore);
                break;
            case "snap-left":
                CreateTarget(FixtureAction.SnapLeft);
                break;
            case "snap-right":
                CreateTarget(FixtureAction.SnapRight);
                break;
            case "quarter-left":
                CreateTarget(FixtureAction.QuarterLeft);
                break;
            case "move-right":
                CreateTarget(FixtureAction.MoveRight);
                break;
            case "taskbar":
                CreateTarget(FixtureAction.Taskbar);
                break;
            case "prepare" when target is not null && !acted:
                Write(target.Prepare());
                break;
            case "act" when target is not null && !acted && action != FixtureAction.Taskbar:
                StartInput(target, observations, 0);
                break;
            case var taskbarCommand
                when target is not null
                    && !acted
                    && action == FixtureAction.Taskbar
                    && taskbarCommand.StartsWith("act-", StringComparison.Ordinal)
                    && int.TryParse(taskbarCommand.AsSpan(4), out int slot)
                    && slot is >= 1 and <= 10:
                StartInput(target, observations, slot);
                break;
            case "measure" when target is not null && acted:
                Write(
                    "measured",
                    new
                    {
                        os = target.Result(window, action, alternate?.Handle ?? 0),
                        events = observations.Report(),
                    }
                );
                observations.StopMonitoring();
                break;
            default:
                Write("invalid-command");
                break;
        }
    }

    private void CreateTarget(FixtureAction requested)
    {
        nint bar =
            requested == FixtureAction.Taskbar && taskbarIdentity
                ? FindWindowW("Shell_TrayWnd", null)
                : 0;
        if (requested == FixtureAction.Taskbar && !HorizontalTaskbar(bar))
        {
            Write("taskbar-fixture-unavailable");
            return;
        }
        var fixture = new Target(requested);
        if (requested == FixtureAction.MoveRight && !fixture.PositionForMonitorMove())
        {
            fixture.Dispose();
            Write("monitor-layout-unavailable");
            return;
        }
        target?.Dispose();
        alternate?.Dispose();
        alternate = null;
        if (requested is FixtureAction.Switch or FixtureAction.Taskbar)
        {
            alternate = new Target(FixtureAction.Close);
            ShowFixture(alternate);
            alternate.Prepare();
        }
        target = fixture;
        window = ShowFixture(fixture);
        action = requested;
        acted = false;
        Write("target-created", bar == 0 ? null : new { taskbar = bar.ToInt64(), appId });
    }

    private static bool HorizontalTaskbar(nint bar) =>
        bar != 0
        && IsWindowVisible(bar)
        && (GetWindowLongPtrW(bar, -20) & 0x400000) == 0
        && GetWindowRect(bar, out var frame)
        && frame.Right - frame.Left > frame.Bottom - frame.Top;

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

    private void StartInput(Target fixture, Observations observations, int slot)
    {
        acted = true;
        string? issue = fixture.Plan(slot, out var arguments, out var point);
        if (issue is not null)
        {
            Write(issue);
            return;
        }
        if (!observations.Begin(window, alternate?.Handle ?? 0, action, point, slot))
        {
            Write("input-hooks-unavailable");
            return;
        }
        input = new DesktopProcess();
        inputDeadline = Environment.TickCount64 + 4000;
        exitObservedAt = null;
        scope.Set();
        if (!input.Start(winapp, $"ui {arguments} -w {window} --json", hide: true))
        {
            EndInput(observations);
            Write("winapp-start-failed");
        }
    }

    private void PollInput(Observations observations)
    {
        var child = input!;
        long now = Environment.TickCount64;
        var code = child.ExitCode;
        if (now < inputDeadline)
        {
            if (code is null)
                return;
            // Last release can still be queued when SendInput's caller has already exited.
            exitObservedAt ??= now;
            if (code == 0 && !observations.InputComplete && now - exitObservedAt.Value < 150)
                return;
        }
        EndInput(observations);
        Write(
            code == 0 ? "injected"
                : code is null ? "winapp-timeout"
                : "winapp-failed",
            code
        );
    }

    private void EndInput(Observations observations)
    {
        scope.Reset();
        observations.StopInput();
        input?.Dispose();
        input = null;
    }
}
