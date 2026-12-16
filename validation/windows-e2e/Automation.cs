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
    private uint? returning;
    private StartRecovery? startRecovery;
    private ForegroundSnapshot desktop;
    private bool focusClick,
        dismissing;
    private (nint Window, uint Quiet)? assist;
    private int focusStep;
    private long focusedSince;

    internal int Run(string executable)
    {
        taskbarIdentity = SetCurrentProcessExplicitAppUserModelID(appId) == 0;
        desktop = commands.Source;
        if (!desktop.Unchanged)
            return 2;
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
        if (!observations.WatchIdle(desktop.InitialInput))
        {
            Write("initial-input-guard-failed");
            return false;
        }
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
        restoration ??= restore ? ReturnToDriver() : "unsafe";
        bool browserStopped = browser?.Stop() != false;
        DisposeTargets();
        if (restore)
            ReturnIdleCheck();
        ReportCleanup(observations, browserStopped);
    }

    private void ReturnIdleCheck()
    {
        if (returning is { } baseline && desktop.IsForeground)
            DriverCommands.Offer(baseline);
    }

    private string ReturnToDriver()
    {
        returning ??= LastInputTick();
        return returning == LastInputTick() ? desktop.Restore() : "restore-interrupted";
    }

    private void ReportCleanup(Observations observations, bool browserStopped)
    {
        Write(
            "cleanup",
            new
            {
                foregroundRestored = desktop.IsForeground,
                winAppTerminated = inputTerminated,
                browserStopped,
                browserStage = browser?.Stage,
                restoration,
                startRecovery = startRecovery?.Result,
                startActivation = startRecovery?.Activation,
                focusClick,
                interruption = observations.Interruption,
            }
        );
    }

    private void DisposeTargets()
    {
        target?.Dispose();
        alternate?.Dispose();
        third?.Dispose();
    }

    private static bool Released(Observations observations) =>
        observations.RecoverRelease() && InputDesktopName() == "Default" && Neutral();

    private bool CanRestore(Observations observations) =>
        inputTerminated && observations.Interruption is null && Released(observations);

    private void Pump(Observations observations)
    {
        using var context = new ApplicationContext();
        // ThreadContext disposes the thread's remaining forms as Application.Run exits.
        // Return focus while a fixture still owns it, never from an unrelated window.
        context.ThreadExit += (_, _) =>
        {
            if (input is null && CanRestore(observations))
                restoration ??= ReturnToDriver();
        };
        using var timer = new System.Windows.Forms.Timer { Interval = 25 };
        deadline = Environment.TickCount64 + 125_000;
        timer.Tick += (_, _) =>
        {
            // Recovery can pump queued hook callbacks. Do not dispatch a
            // second command or re-enter Stop while handling the first one.
            timer.Stop();
            Poll(observations, context);
            timer.Start();
        };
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
        if (!FinishInput(context))
            return;
        if (result.State == "injected")
        {
            if (FinishHousekeeping(observations, context) || overlay?.InspectNext() == true)
                return;
        }
        Write(result.State, result.ExitCode);
        if (result.State != "injected")
            context.ExitThread();
    }

    private bool FinishInput(ApplicationContext context)
    {
        if (inputRecoveryDeadline == 0)
            inputRecoveryDeadline = Environment.TickCount64 + (startRecovery == null ? 2000 : 5000);
        inputTerminated = input!.Stop();
        if (!inputTerminated)
        {
            CheckRecoveryTimeout(context);
            return false;
        }
        input = null;
        inputRecoveryDeadline = 0;
        return true;
    }

    private void CheckRecoveryTimeout(ApplicationContext context)
    {
        if (Environment.TickCount64 < inputRecoveryDeadline)
            return;
        Write("winapp-shutdown-unconfirmed");
        context.ExitThread();
    }

    private bool FinishHousekeeping(Observations observations, ApplicationContext context)
    {
        if (dismissing)
        {
            if (!WaitBetweenTrials(observations))
                return true;
            dismissing = false;
            Write("dismissed");
            return true;
        }
        if (focusClick)
        {
            returning = LastInputTick();
            observations.StopMonitoring();
            Write("app-exit", product.ExitCode);
            context.ExitThread();
            return true;
        }
        return false;
    }

    private void Execute(string command, Observations observations, ApplicationContext context)
    {
        if (RespondToProductCommand(command, context, observations))
            return;
        if (RequestedTarget(command) is { } requested)
        {
            CreateTarget(requested, observations);
            return;
        }
        if (target is null)
        {
            Write("invalid-command");
            return;
        }
        RunTrialCommand(command, observations);
    }

    private FixtureAction? RequestedTarget(string command)
    {
        if (cold != null)
            return command == "taskbar-cold" ? FixtureAction.TaskbarClick : null;
        if (browser != null)
            return command == browser.Route && target == null ? FixtureAction.SameClick : null;
        return FixtureRoutes.ByName.TryGetValue(command, out var requested) ? requested : null;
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
        SendProductState(context, command);
        return true;
    }

    private void SendProductState(ApplicationContext context, string command)
    {
        Write(product.Exited ? "app-exit" : "app-running", product.ExitCode);
        if (command != "app-state")
            context.ExitThread();
    }

    private bool TryReturnFocus(Observations observations)
    {
        var current = LastInputTick();
        if (!CanRestore(observations))
            return false;
        returning = current;
        observations.StopMonitoring();
        restoration = ReturnToDriver();
        if (restoration != "restore-denied")
            return false;
        // The Shell can deny foreground transfer after Snap Assist. Only after
        // product exit, acquire the last input on a verified, inert fixture.
        foreach (var form in new[] { target, alternate, third })
        {
            if (form?.FocusClick() is not { } gesture)
                continue;
            return BeginFocusClick(form, gesture, observations);
        }
        return false;
    }

    private bool BeginFocusClick(Target form, FixtureGesture gesture, Observations observations)
    {
        if (returning != LastInputTick() || !observations.Begin(form.Handle, 0, gesture))
            return false;
        if (returning != LastInputTick())
            return false;
        focusClick = true;
        restoration = null;
        StartCommand(observations, form.Handle, gesture);
        return true;
    }

    private void RunTrialCommand(string command, Observations observations)
    {
        if (acted)
        {
            AfterInput(command, observations);
            return;
        }
        if (command == "prepare")
        {
            if (CanPrepare(observations))
                Prepare();
            return;
        }
        if (DriverCommands.ParseInput(command, action) is { } requested)
            StartInput(observations, requested.Slot, requested.Point);
        else
            Write("invalid-command");
    }

    private bool CanPrepare(Observations observations)
    {
        nint current = GetForegroundWindow();
        bool source = IsFixtureSource(current);
        if (source && PreparationStable(observations, current))
            return true;
        Write("fixture-source-changed");
        return false;
    }

    private bool PreparationStable(Observations observations, nint current) =>
        Neutral() && StopReason(observations) == null && GetForegroundWindow() == current;

    private bool IsFixtureSource(nint current) =>
        ForegroundSnapshot.Owns(current)
        || desktop.IsForeground
        || browser?.OwnsMain(current) == true;

    private static bool WaitBetweenTrials(Observations observations)
    {
        if (observations.WatchIdle(LastInputTick()))
            return true;
        Write("waiting-input-guard-failed");
        return false;
    }

    private string PrepareFixture() =>
        action.SwitchesWithAlt() ? PrepareSwitcher() : target!.Prepare(desktop.Window);

    private void Prepare()
    {
        string state = browser?.Prepare(target!, desktop) ?? PrepareFixture();
        Write(
            state,
            state == "target-rendering" ? target?.DelayedSurface ?? "caption-settling" : null
        );
    }

    private void AfterInput(string command, Observations observations)
    {
        switch (command)
        {
            case "measure":
                Measure(observations);
                break;
            case "dismiss-assist" when assist is { } host:
                DismissAssist(observations, host.Window, host.Quiet);
                break;
            case "assist-state":
                Write(
                    GetForegroundWindow() == window && Neutral()
                        ? "target-ready"
                        : "target-not-foreground"
                );
                break;
            default:
                Write("invalid-command");
                break;
        }
    }

    private void Measure(Observations observations)
    {
        var events = observations.Report();
        if (!WaitBetweenTrials(observations))
            return;
        var os = browser?.Measure(window) ?? target!.Result(window, ResultHandle);
        var current = GetForegroundWindow();
        assist = CaptureAssist(current);
        Write(
            "measured",
            new
            {
                os,
                events,
                snapAssist = assist != null,
                foreground = ForegroundSnapshot.Surface(current, InputSource, ResultHandle),
            }
        );
        if (observations.Interruption == null && CanReturnToTarget(current))
            Target.Activate(window, current);
    }

    private (nint Window, uint Quiet)? CaptureAssist(nint current) =>
        target!.AllowsAssist(window) && ShellSwitcher(current) == "XamlExplorerHostIslandWindow"
            ? (current, LastInputTick())
            : null;

    private bool CanReturnToTarget(nint current) =>
        IsWindowVisible(window)
        && Neutral()
        && GetForegroundWindow() == current
        && IsExternalFixture(current);

    private bool IsExternalFixture(nint current) =>
        cold?.Owns(current) == true || browser?.Window == current && browser.OwnsWindow;

    private bool SameForeground(nint host, uint quiet) =>
        GetForegroundWindow() == host && LastInputTick() == quiet && !commands.Disconnected;

    private bool AssistReady(nint host, uint quiet) =>
        ShellSwitcher(host) == "XamlExplorerHostIslandWindow"
        && IsWindowVisible(host)
        && !Cloaked(host)
        && target!.AllowsAssist(window)
        && Neutral()
        && SameForeground(host, quiet);

    private void DismissAssist(Observations observations, nint host, uint quiet)
    {
        // Only after FINISH. This Esc is housekeeping, outside the helper input scope.
        assist = null;
        var escape = FixtureGesture.Shortcut("esc", [0x1B]);
        if (!SameForeground(host, quiet))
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
        if (!AssistReady(host, quiet) || !observations.Begin(host, 0, escape))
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
        string state = NextSwitchWindow().Prepare(desktop.Window);
        if (state != "target-ready")
        {
            focusedSince = 0;
            return state;
        }
        if (!FocusSettled())
            return "target-not-foreground";
        focusStep++;
        focusedSince = 0;
        return focusStep == 3 ? SwitchProblem() ?? "target-ready" : "target-not-foreground";
    }

    private bool FocusSettled()
    {
        if (focusedSince == 0)
            focusedSince = Environment.TickCount64;
        return Environment.TickCount64 - focusedSince >= 160;
    }

    private Target NextSwitchWindow() =>
        focusStep switch
        {
            0 => third!,
            1 => alternate!,
            _ => target!,
        };

    private nint AlternateHandle => alternate?.Handle ?? 0;
    private nint InputSource => browser?.Source(window) ?? window;

    private nint ResultHandle =>
        cold?.Window ?? browser?.Recipient ?? third?.Handle ?? AlternateHandle;

    private void CreateTarget(FixtureAction requested, Observations observations)
    {
        var fixture = new Target(requested) { CoverReference = desktop.Window };
        if (!TryPrepareFixture(fixture, requested, out nint bar) || !CanPrepare(observations))
        {
            fixture.Dispose();
            return;
        }
        ReplaceTarget(fixture, requested);
        WriteTargetIdentity(bar);
    }

    private void ReplaceTarget(Target fixture, FixtureAction requested)
    {
        var previous = (target, alternate, third);
        try
        {
            ArrangeWindows(fixture, requested);
            ShowTarget(fixture, requested);
        }
        finally
        {
            previous.target?.Dispose();
            previous.alternate?.Dispose();
            previous.third?.Dispose();
        }
    }

    private void ShowTarget(Target fixture, FixtureAction requested)
    {
        if (requested == FixtureAction.CloseDialog)
            fixture.ConfirmCloseWith(winapp);
        target = fixture;
        window = ShowFixture(fixture);
        MarkSwitchTarget(requested, fixture);
        action = requested;
        acted = false;
        assist = null;
    }

    private SwitchPreview? switchPreview;

    private void MarkSwitchTarget(FixtureAction requested, Target source)
    {
        var recipient = requested switch
        {
            FixtureAction.Switch or FixtureAction.SwitchEscape => alternate,
            FixtureAction.SwitchTwice => third,
            FixtureAction.SwitchReturn => source,
            _ => null,
        };
        recipient?.MarkForSwitcher();
        switchPreview = recipient?.Preview;
    }

    private void WriteTargetIdentity(nint bar) =>
        Write(
            "target-created",
            bar == 0 ? null : new { taskbar = bar.ToInt64(), appId = cold?.AppId ?? appId }
        );

    private void ArrangeWindows(Target fixture, FixtureAction requested)
    {
        // Keep the supported fixture in the foreground until its replacement is ready.
        third =
            requested == FixtureAction.SwitchTwice
                ? CreateAlternate("Shortcut Expert E2E " + appId)
                : null;
        alternate = CreateRecipient(requested);
        if (requested.IsBackground())
            fixture.PositionForBackgroundClick(alternate!);
        if (requested.SwitchesWithAlt())
            ResetSwitchOrder();
    }

    private void ResetSwitchOrder()
    {
        focusStep = third == null ? 1 : 0;
        focusedSince = 0;
    }

    private Target? CreateRecipient(FixtureAction requested)
    {
        if (requested.LeavesForeground())
        {
            var fallback = new Target(FixtureAction.Close) { ShowInTaskbar = false };
            ShowFixture(fallback);
            return fallback;
        }
        if (cold != null || !requested.NeedsRecipient())
            return null;
        return CreateAlternate(maximized: requested == FixtureAction.BackgroundMinMax);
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
        return handle;
    }

    private void StartInput(Observations observations, int slot, Point? point)
    {
        acted = true;
        string? issue = PlanInput(slot, point, out var gesture) ?? StopReason(observations);
        if (issue is not null)
        {
            Write(issue);
            return;
        }
        ConfigureGesture(gesture!);
        nint source = InputSource;
        if (!observations.Begin(source, ResultHandle, gesture!))
        {
            Write("input-hooks-unavailable");
            return;
        }
        overlay = OverlayKeys.Applies(action) ? new(action, winapp) : null;
        StartCommand(observations, source, gesture!);
    }

    private string? PlanInput(int slot, Point? point, out FixtureGesture? gesture)
    {
        gesture = null;
        var problem = ShellProblem(point, slot) ?? SwitchProblem();
        if (problem is not null)
            return problem;
        return browser != null
            ? browser.Plan(window, out gesture)
            : target!.Plan(slot, alternate, point, out gesture);
    }

    private void ConfigureGesture(FixtureGesture gesture)
    {
        if (action.IsTaskbar())
            gesture.TaskbarPoint = taskbarPoint;
        startRecovery = gesture.StartRecovery = GuardNumber(gesture);
        gesture.SwitchSelection = switchPreview;
    }

    private StartRecovery? GuardNumber(FixtureGesture gesture) =>
        action
            is FixtureAction.Taskbar
                or FixtureAction.TaskbarEmpty
                or FixtureAction.TaskbarModifier
            ? new(gesture.Events, window, new(winapp))
            : null;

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
                PrepareNumber(slot),
            _ => null,
        };

    private string? PrepareNumber(int slot) =>
        ShellSurface.MenusClosed()
            ? taskbarPoint.PrepareNumber(new(slot, action == FixtureAction.TaskbarEmpty))
            : "preexisting-shell-surface";

    private string? TaskbarButtonProblem(Point point) =>
        taskbarPoint.Prepare(FindWindowW("Shell_TrayWnd", null), point);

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
