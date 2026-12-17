using static E2EWin32;
using static ShellTrial;
using Point = E2EWin32.Point;

// Negative controls always point inside our inert panel. No product or user
// window is needed, even if the guard under test fails to block an input.
internal sealed class GuardTrial(ShellTrial trial, string route)
{
    private int downs,
        ups;
    private bool downVerified,
        stopped,
        rejected;
    private StartRecovery? start;
    private bool switchCancelled;
    private string? inputIssue;
    private bool Recovery => route is "guard-release" or "guard-key";

    internal static bool Supports(string name) =>
        name
            is "guard-focus"
                or "guard-recipient"
                or "guard-release"
                or "guard-key"
                or "guard-idle"
                or "guard-start"
                or "guard-switch";

    internal bool Interrupted { get; private set; }
    internal object Report =>
        new
        {
            route,
            downVerified,
            stopped,
            rejected,
            downs,
            ups,
            neutral = Neutral(),
            startRecovery = start?.Result,
            startActivation = start?.Activation,
            switchCancelled,
            inputIssue,
        };

    private FixtureGesture ArmKey(Observations observations)
    {
        CountShift();
        var gesture = new FixtureGesture("", [0x10, -0x10]) { KeyBatches = [1, 1] };
        Require(observations.Begin(trial.Anchor.Handle, 0, gesture));
        return gesture;
    }

    private void CountShift()
    {
        var form = trial.Anchor;
        form.KeyPreview = true;
        form.KeyDown += (_, key) =>
        {
            if (key.KeyCode == Keys.ShiftKey)
                downs++;
        };
        form.KeyUp += (_, key) =>
        {
            if (key.KeyCode == Keys.ShiftKey)
                ups++;
        };
    }

    private async Task ChallengeStart()
    {
        trial.Stage = "guard-start";
        var anchor = trial.Anchor.Handle;
        trial.Guard(anchor);
        Require(ShellSurface.MenusClosed());
        // Emit only the Win pair. The offline tests cover rejecting the
        // digit, so no real numbered application is at risk in this control.
        var gesture = new FixtureGesture("", [0x5B, -0x5B]) { KeyBatches = [2] };
        start = new(gesture.Events, anchor, trial.Controls);
        gesture.StartRecovery = start;
        await trial.Input(anchor, gesture);
        trial.Guard(anchor);
        stopped = start.Result == "start-restored" && ShellSurface.MenusClosed();
        Require(stopped);
    }

    private async Task ChallengeIdle()
    {
        CountShift();
        trial.Stage = "guard-idle";
        using var waiting = new Observations();
        Require(waiting.WatchIdle(LastInputTick()));
        var anchor = trial.Anchor.Handle;
        await trial.Input(anchor, new FixtureGesture("", [0x10, -0x10]) { KeyBatches = [2] });
        trial.Guard(anchor);
        downVerified = downs == 1 && ups == 1;
        rejected = waiting.Interruption == "idle-injected-key";
        stopped = !waiting.Begin(anchor, 0, new("", []));
        Require(downVerified && rejected && stopped);
    }

    private void CountPanelClicks()
    {
        var panel = trial.Anchor.Controls[0];
        panel.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                downs++;
        };
        panel.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ups++;
        };
    }

    internal async Task Run(string cli, DriverCommands commands)
    {
        trial.Stage = "guard-anchor";
        await trial.Focus();
        await (
            route switch
            {
                "guard-start" => ChallengeStart(),
                "guard-idle" => ChallengeIdle(),
                "guard-switch" => ChallengeSwitch(cli, commands),
                _ => ChallengePanel(cli, commands),
            }
        );
    }

    private async Task ChallengeSwitch(string cli, DriverCommands commands)
    {
        using var other = new Target(FixtureAction.SameClick);
        using var observations = new Observations();
        trial.Stage = "guard-switch-prepare";
        Require(observations.WatchIdle(LastInputTick()));
        var anchor = trial.Anchor.Handle;
        other.Show();
        await Until(() => other.Prepare() == "target-ready");
        other.MarkForSwitcher();
        await Task.Delay(200);
        Require(observations.Interruption == null);
        await trial.Focus();
        Require(ForegroundSnapshot.SwitchOrderProblem(anchor, other.Handle) == null);
        // Deliberately stop after the first Tab and before the normal commit.
        var hold = new FixtureGesture("", [0x12, 9, -9])
        {
            KeyBatches = [3],
            Switcher = true,
            SwitchSelection = other.Preview,
        };
        Require(observations.Begin(anchor, other.Handle, hold));
        trial.PauseWaiting();
        trial.Guard(anchor);
        await AbortSwitcher(observations, commands, hold, cli);
        trial.Guard(anchor);
        Require(stopped && switchCancelled && !Interrupted);
    }

    private async Task AbortSwitcher(
        Observations observations,
        DriverCommands commands,
        FixtureGesture hold,
        string cli
    )
    {
        var command = new WinAppInvocation(null, observations);
        trial.Stage = "guard-switch-open";
        try
        {
            Require(command.Start(cli, trial.Anchor.Handle, hold));
            // Send the first batch, then cut the usual polling path off.
            // Recovery must acquire the host without a second PollKeys.
            Require(command.Poll() == null);
            await Until(() => SwitchOpen(observations, commands));
            trial.Stage = "guard-switch-restore";
        }
        finally
        {
            nint host = GetForegroundWindow();
            command.Cancel("guard-stop");
            stopped = await command.StopWhilePumping();
            Interrupted = !stopped || observations.Interruption != null;
            switchCancelled = host != 0 && observations.DismissalAdmitted(host);
            trial.ObserveWaiting();
        }
    }

    private static bool SwitchOpen(Observations observations, DriverCommands commands)
    {
        Require(!commands.Disconnected && observations.Interruption == null);
        return observations.InputComplete
            && observations.OwnsAlt
            && SwitchSelection.IsSwitcher(GetForegroundWindow());
    }

    private async Task ChallengePanel(string cli, DriverCommands commands)
    {
        using var other = new Target(FixtureAction.SameClick) { ShowInTaskbar = false };
        var anchor = trial.Anchor.Handle;
        if (trial.Anchor.FocusClick()?.Start is not { } point)
            throw new InvalidOperationException();
        using var observations = new Observations();
        var gesture = await ArmChallenge(other, point, observations);
        trial.Guard(anchor);
        Require(!commands.Disconnected && observations.Interruption == null);
        Require(GetAncestor(WindowFromPhysicalPoint(point), 2) == anchor);
        trial.PauseWaiting();
        trial.Guard(anchor);
        await Challenge(cli, commands, observations, gesture);
        await Task.Delay(150);
        trial.Stage = "guard-result";
        trial.Guard(anchor);
        Require(stopped && Passed());
    }

    private bool Passed() =>
        Recovery ? downVerified && downs == 1 && ups == 1 : rejected && downs == 0 && ups == 0;

    private async Task<FixtureGesture> ArmChallenge(
        Target other,
        Point point,
        Observations observations
    )
    {
        var anchor = trial.Anchor.Handle;
        if (route == "guard-key")
            return ArmKey(observations);
        CountPanelClicks();
        var owner = anchor;
        var recipient = anchor;
        if (route == "guard-focus")
        {
            other.Show();
            await Until(() => other.Prepare() == "target-ready");
            owner = other.Handle;
        }
        if (route == "guard-recipient")
            recipient = other.Handle;
        var gesture = FixtureGesture.ClickOther(point, recipient);
        Require(observations.Begin(owner, 0, gesture));
        if (owner != anchor)
            await trial.Focus();
        return Recovery ? Hold(point) : gesture;
    }

    private async Task Challenge(
        string cli,
        DriverCommands commands,
        Observations observations,
        FixtureGesture gesture
    )
    {
        var command = new WinAppInvocation(null, observations);
        trial.Stage = "guard-challenge";
        try
        {
            Require(command.Start(cli, trial.Anchor.Handle, gesture));
            await Observe(command, observations, commands);
        }
        finally
        {
            command.Cancel("guard-stop");
            stopped = command.Stop();
            Interrupted = true;
            trial.ObserveWaiting();
            rejected &= observations.RejectedClickOnly;
            inputIssue = observations.Interruption;
            Interrupted = !stopped || (inputIssue != null && !rejected);
            observations.StopMonitoring();
        }
    }

    private bool Observing(DriverCommands commands) =>
        !commands.Disconnected
        && InputDesktopName() == "Default"
        && GetForegroundWindow() == trial.Anchor.Handle;

    private bool OwnsPress(Observations observations)
    {
        if (downs != 1 || !Recovery)
            return false;
        return route == "guard-key"
            ? !observations.InputComplete && GetAsyncKeyState(0xA0) < 0
            : observations.HoldingLeft && GetAsyncKeyState(1) < 0;
    }

    private async Task Observe(
        WinAppInvocation command,
        Observations observations,
        DriverCommands commands
    )
    {
        string expected =
            route == "guard-focus"
                ? "fixture-foreground-changed-before-press"
                : "fixture-pointer-recipient-changed";
        while (Observing(commands))
        {
            if (observations.Interruption is { } issue)
            {
                rejected = !Recovery && issue == expected;
                return;
            }
            if (OwnsPress(observations))
            {
                downVerified = true;
                return;
            }
            if (command.Poll() != null)
                return;
            await Task.Delay(15);
        }
    }

    private static FixtureGesture Hold(Point position)
    {
        string point = $"{position.X},{position.Y}";
        return new($"drag {point} {point} --hold-ms 1600", [0x201, 0x202], position);
    }
}
