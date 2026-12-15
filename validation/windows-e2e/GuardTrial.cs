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
    private bool Recovery => route is "guard-release" or "guard-key";

    internal static bool Supports(string name) =>
        name is "guard-focus" or "guard-recipient" or "guard-release" or "guard-key";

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
        };

    private FixtureGesture ArmKey(Observations observations)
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
        var gesture = new FixtureGesture("", [0x10, -0x10]) { KeyBatches = [1, 1] };
        Require(observations.Begin(form.Handle, 0, gesture));
        return gesture;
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
        using var other = new Target(FixtureAction.SameClick) { ShowInTaskbar = false };
        trial.Stage = "guard-anchor";
        await trial.Focus();
        var anchor = trial.Anchor.Handle;
        if (trial.Anchor.FocusClick()?.Start is not { } point)
            throw new InvalidOperationException();
        using var observations = new Observations();
        var gesture = await ArmChallenge(other, point, observations);
        trial.Guard(anchor);
        Require(!commands.Disconnected && observations.Interruption == null);
        Require(GetAncestor(WindowFromPhysicalPoint(point), 2) == anchor);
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
            Interrupted = !stopped || (observations.Interruption != null && !rejected);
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
