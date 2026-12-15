using System.Windows.Forms;
using static E2EWin32;
using static Program;
using Point = E2EWin32.Point;

internal sealed class Automation(
    DesktopProcess product,
    DriverCommands commands,
    EventWaitHandle scope,
    string winapp,
    string appId,
    ShellFixture? cold,
    ChromeFixture? browser
)
{
    private Target? target,
        alternate,
        third;
    private FixtureAction action;
    private nint window;
    private WinAppInvocation? input;
    private OverlayKeys? overlay;
    private readonly TaskbarPointReader taskbarPoint = new(cold?.AppId ?? appId);
    private bool inputTerminated = true;
    private long inputRecoveryDeadline;
    private bool acted,
        success,
        taskbarIdentity;
    private long deadline;
    private string? restoration;
    private ForegroundSnapshot desktop;
    private bool focusClick,
        dismissing;
    private (nint Window, uint Quiet)? assist;
    private int focusStep;
    private long focusedSince;

    internal int Run(string executable)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        taskbarIdentity = SetCurrentProcessExplicitAppUserModelID(appId) == 0;
        desktop = ForegroundSnapshot.Capture();
        if (browser?.Start() == false)
        {
            Write("browser-fixture-unavailable");
            return 2;
        }
        using var observations = new Observations(cold, browser?.Id);
        using var reader = taskbarPoint;
        if (!StartProduct(executable, observations))
            return 2;
        try
        {
            Pump(observations);
        }
        finally
        {
            Cleanup(observations);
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

    private void Cleanup(Observations observations)
    {
        if (input is not null)
            inputTerminated = input.Stop();
        bool released = Released(observations) && inputTerminated;
        if (!released)
            Write("input-release-unconfirmed");
        bool restore = released && observations.Interruption is null;
        restoration ??= restore ? desktop.Restore() : "unsafe";
        bool browserStopped = browser?.Stop() != false;
        target?.Dispose();
        alternate?.Dispose();
        third?.Dispose();
        Write(
            "cleanup",
            new
            {
                foregroundRestored = desktop.IsForeground,
                winAppTerminated = inputTerminated,
                browserStopped,
                browserStage = browser?.Stage,
                restoration,
                focusClick,
                interruption = observations.Interruption,
            }
        );
    }

    private static bool Released(Observations observations) =>
        observations.RecoverRelease() && InputDesktopName() == "Default" && Neutral();

    private void Pump(Observations observations)
    {
        using var context = new ApplicationContext();
        // ThreadContext disposes the thread's remaining forms as Application.Run exits.
        // Return focus while a fixture still owns it, never from an unrelated window.
        context.ThreadExit += (_, _) =>
        {
            if (
                input is null
                && inputTerminated
                && observations.Interruption is null
                && Released(observations)
            )
                restoration ??= desktop.Restore();
        };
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
            PollInput(context, stop, observations);
            return;
        }
        if (stop is not null)
        {
            Write(stop);
            context.ExitThread();
        }
        else if (overlay?.Pending == true)
            ContinueOverlay(observations, context);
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

    private void ContinueOverlay(Observations observations, ApplicationContext context)
    {
        if (!overlay!.TryRead(out var next))
            return;
        if (next == null || !observations.Continue(next))
        {
            Write(next == null ? overlay.Problem : "overlay-input-unconfirmed");
            context.ExitThread();
            return;
        }
        StartCommand(observations, next.Host, next.Gesture);
    }

    private void PollInput(ApplicationContext context, string? stop, Observations observations)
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
        if (dismissing && result.State == "injected")
        {
            observations.StopMonitoring();
            dismissing = false;
            Write("dismissed");
            return;
        }
        if (focusClick && result.State == "injected")
        {
            observations.StopMonitoring();
            Write("app-exit", product.ExitCode);
            context.ExitThread();
            return;
        }
        if (result.State == "injected" && overlay?.InspectNext() == true)
            return;
        Write(result.State, result.ExitCode);
        if (result.State != "injected")
            context.ExitThread();
    }

    private void Execute(string command, Observations observations, ApplicationContext context)
    {
        if (RespondToProductCommand(command, context, observations))
            return;
        if (cold != null && command == "taskbar-cold")
        {
            CreateTarget(FixtureAction.TaskbarClick);
            return;
        }
        if (browser != null && command == browser.Route && target == null)
        {
            CreateTarget(FixtureAction.SameClick);
            return;
        }
        if (
            cold == null
            && browser == null
            && FixtureRoutes.ByName.TryGetValue(command, out var requested)
        )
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

    private bool RespondToProductCommand(
        string command,
        ApplicationContext context,
        Observations observations
    )
    {
        if (command is not ("app-state" or "quit") && !product.Exited)
            return false;
        success = command == "quit" && product.ExitCode == 0;
        if (success && TryReturnFocus(observations))
            return true;
        Write(product.Exited ? "app-exit" : "app-running", product.ExitCode);
        if (command != "app-state")
            context.ExitThread();
        return true;
    }

    private bool TryReturnFocus(Observations observations)
    {
        if (!inputTerminated || observations.Interruption != null || !Released(observations))
            return false;
        restoration = desktop.Restore();
        if (restoration != "restore-denied")
            return false;
        // The Shell can deny foreground transfer after Snap Assist. Only after
        // product exit, acquire the last input on a verified, inert fixture.
        foreach (var form in new[] { target, alternate, third })
        {
            if (form?.FocusClick() is not { } gesture)
                continue;
            if (!observations.Begin(form.Handle, 0, gesture))
                return false;
            focusClick = true;
            restoration = null;
            StartCommand(observations, form.Handle, gesture);
            return true;
        }
        return false;
    }

    private void RunTrialCommand(string command, Observations observations)
    {
        if (command == "measure" && acted)
        {
            var events = observations.Report();
            observations.StopMonitoring();
            var os = browser?.Measure(window) ?? target!.Result(window, ResultHandle);
            var current = GetForegroundWindow();
            bool snapped = target!.AllowsAssist(window);
            assist =
                snapped && ShellSwitcher(current) == "XamlExplorerHostIslandWindow"
                    ? (current, LastInputTick())
                    : null;
            Write(
                "measured",
                new
                {
                    os,
                    events,
                    snapAssist = assist != null,
                }
            );
            if (
                IsWindowVisible(window)
                && Neutral()
                && (cold?.Owns(current) == true || browser?.Window == current && browser.OwnsWindow)
            )
                Target.Activate(window);
            return;
        }
        if (acted && assist is { } host && command == "dismiss-assist")
        {
            DismissAssist(observations, host.Window, host.Quiet);
            return;
        }
        if (acted && command == "assist-state")
        {
            Write(
                GetForegroundWindow() == window && Neutral()
                    ? "target-ready"
                    : "target-not-foreground"
            );
            return;
        }
        if (acted)
        {
            Write("invalid-command");
            return;
        }
        if (command == "prepare")
        {
            string state =
                browser?.Prepare(target!, desktop)
                ?? (action.SwitchesWithAlt() ? PrepareSwitcher() : target!.Prepare());
            Write(
                state,
                state == "target-rendering" ? target?.DelayedSurface ?? "caption-settling" : null
            );
            return;
        }
        if (ReadSlot(command) is { } slot)
            StartInput(observations, slot, null);
        else if (action == FixtureAction.TaskbarClick && ReadTaskbarPoint(command) is { } point)
            StartInput(observations, 0, point);
        else
            Write("invalid-command");
    }

    private void DismissAssist(Observations observations, nint host, uint quiet)
    {
        // Only after FINISH. This Esc is housekeeping, outside the helper input scope.
        assist = null;
        var escape = FixtureGesture.Shortcut("esc", [0x1B]);
        if (GetForegroundWindow() != host || LastInputTick() != quiet || commands.Disconnected)
        {
            Write("snap-assist-changed");
            return;
        }
        var inspect = Task.Run(() => new ShellControls(winapp).IsSnapAssist(host));
        if (!inspect.Wait(5600) || !inspect.Result)
        {
            Write("snap-assist-unconfirmed");
            return;
        }
        if (
            ShellSwitcher(host) != "XamlExplorerHostIslandWindow"
            || !IsWindowVisible(host)
            || Cloaked(host)
            || !target!.AllowsAssist(window)
            || !Neutral()
            || commands.Disconnected
            || GetForegroundWindow() != host
            || LastInputTick() != quiet
            || !observations.Begin(host, 0, escape)
        )
        {
            Write("snap-assist-changed");
            return;
        }
        dismissing = true;
        StartCommand(observations, host, escape);
    }

    private string PrepareSwitcher()
    {
        if (focusStep == 3)
            return SwitchProblem() ?? "target-ready";
        var next = focusStep switch
        {
            0 => third!,
            1 => alternate!,
            _ => target!,
        };
        string state = next.Prepare();
        if (state != "target-ready")
        {
            focusedSince = 0;
            return state;
        }
        if (focusedSince == 0)
            focusedSince = Environment.TickCount64;
        if (Environment.TickCount64 - focusedSince < 160)
            return "target-not-foreground";
        focusStep++;
        focusedSince = 0;
        return focusStep == 3 ? SwitchProblem() ?? "target-ready" : "target-not-foreground";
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
        if (!action.IsTaskbar())
            return command == "act" ? 0 : null;
        if (!command.StartsWith("act-", StringComparison.Ordinal))
            return null;
        return int.TryParse(command.AsSpan(4), out int slot) && slot is >= 1 and <= 10
            ? slot
            : null;
    }

    private nint AlternateHandle => alternate?.Handle ?? 0;
    private nint ResultHandle =>
        cold?.Window ?? browser?.Recipient ?? third?.Handle ?? AlternateHandle;

    private void CreateTarget(FixtureAction requested)
    {
        var fixture = new Target(requested) { CoverReference = desktop.Window };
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
        if (requested.LeavesForeground())
        {
            alternate = new Target(FixtureAction.Close) { ShowInTaskbar = false };
            ShowFixture(alternate);
        }
        if (
            cold == null
            && (
                requested.SwitchesWithAlt()
                || IsBackground(requested)
                || requested
                    is FixtureAction.Taskbar
                        or FixtureAction.TaskbarModifier
                        or FixtureAction.TaskbarClick
            )
        )
            alternate = CreateAlternate(maximized: requested == FixtureAction.BackgroundMinMax);
        if (IsBackground(requested))
            fixture.PositionForBackgroundClick(alternate!);
        if (requested.SwitchesWithAlt())
        {
            focusStep = third == null ? 1 : 0;
            focusedSince = 0;
            third?.MarkForSwitcher();
        }
        if (requested == FixtureAction.CloseDialog)
            fixture.ConfirmCloseWith(winapp);
        target = fixture;
        window = ShowFixture(fixture);
        if (requested == FixtureAction.SwitchReturn)
            fixture.MarkForSwitcher();
        action = requested;
        acted = false;
        Write(
            "target-created",
            bar == 0 ? null : new { taskbar = bar.ToInt64(), appId = cold?.AppId ?? appId }
        );
    }

    private bool TryPrepareFixture(Target fixture, FixtureAction requested, out nint bar)
    {
        bar = 0;
        if (requested.IsTaskbar())
        {
            bar = taskbarIdentity ? FindWindowW("Shell_TrayWnd", null) : 0;
            if (!HorizontalTaskbar(bar))
            {
                Write("taskbar-fixture-unavailable");
                return false;
            }
        }
        if (!fixture.SetupMonitor(requested))
        {
            Write("monitor-layout-unavailable", Target.MonitorSummary());
            return false;
        }
        return true;
    }

    private static bool IsBackground(FixtureAction requested) =>
        requested
            is FixtureAction.BackgroundClick
                or FixtureAction.BackgroundMax
                or FixtureAction.BackgroundMin
                or FixtureAction.BackgroundMinMax;

    private static Target CreateAlternate(string? title = null, bool maximized = false)
    {
        var form = new Target(maximized ? FixtureAction.Restore : FixtureAction.Close);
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
        string? shellProblem = ShellProblem(point, slot);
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
        FixtureGesture? gesture;
        string? issue =
            browser != null
                ? browser.Plan(window, out gesture)
                : target!.Plan(slot, alternate, point, out gesture);
        issue ??= StopReason(observations);
        if (issue is not null)
        {
            Write(issue);
            return;
        }
        if (action.IsTaskbar())
            gesture!.TaskbarPoint = taskbarPoint;
        if (action == FixtureAction.SwitchTwice)
            gesture!.SwitchSelection = third!.Preview;
        if (action == FixtureAction.SwitchReturn)
            gesture!.SwitchSelection = target!.Preview;
        nint source = browser?.Source(window) ?? window;
        if (!observations.Begin(source, ResultHandle, gesture!))
        {
            Write("input-hooks-unavailable");
            return;
        }
        overlay = OverlayKeys.Applies(action) ? new(action, winapp) : null;
        StartCommand(observations, source, gesture!);
    }

    private void StartCommand(Observations observations, nint recipient, FixtureGesture gesture)
    {
        input = new(dismissing || focusClick ? null : scope, observations);
        if (input.Start(winapp, recipient, gesture))
            return;
        inputTerminated = input.Stop();
        input = null;
        Write("winapp-start-failed");
    }

    private string? ShellProblem(Point? point, int slot) =>
        action switch
        {
            FixtureAction.TaskbarClick when cold?.IsWaiting() == false =>
                "taskbar-fixture-not-stopped",
            FixtureAction.TaskbarClick => TaskbarButtonProblem(point!.Value),
            FixtureAction.Taskbar or FixtureAction.TaskbarModifier or FixtureAction.TaskbarEmpty =>
                taskbarPoint.PrepareNumber(slot, action == FixtureAction.TaskbarEmpty),
            _ => null,
        };

    private string? TaskbarButtonProblem(Point point) =>
        ShellUi.HookProblem() ?? taskbarPoint.Prepare(FindWindowW("Shell_TrayWnd", null), point);

    private string? SwitchProblem() =>
        action switch
        {
            FixtureAction.Switch or FixtureAction.SwitchEscape or FixtureAction.SwitchReturn =>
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
