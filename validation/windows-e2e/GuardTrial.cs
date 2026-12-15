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
    private bool Recovery => route == "guard-release";

    internal static bool Supports(string name) =>
        name is "guard-focus" or "guard-recipient" or "guard-release";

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

    internal async Task Run(string cli, DriverCommands commands)
    {
        using var other = new Target(FixtureAction.SameClick) { ShowInTaskbar = false };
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
        trial.Stage = "guard-anchor";
        await trial.Focus();
        var anchor = trial.Anchor.Handle;
        if (trial.Anchor.FocusClick()?.Start is not { } point)
            throw new InvalidOperationException();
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
        using var observations = new Observations();
        var gesture = FixtureGesture.ClickOther(point, recipient);
        Require(observations.Begin(owner, 0, gesture));
        if (owner != anchor)
            await trial.Focus();
        trial.Guard(anchor);
        Require(
            !commands.Disconnected
                && observations.Interruption == null
                && GetAncestor(WindowFromPhysicalPoint(point), 2) == anchor
        );
        var command = new WinAppInvocation(null, observations);
        trial.Stage = "guard-challenge";
        try
        {
            Require(command.Start(cli, anchor, Recovery ? Hold(point) : gesture));
            await Observe(command, observations, commands);
        }
        finally
        {
            command.Cancel("guard-stop");
            stopped = command.Stop();
            Interrupted = !stopped || (observations.Interruption != null && !rejected);
            observations.StopMonitoring();
        }
        await Task.Delay(150);
        trial.Stage = "guard-result";
        trial.Guard(anchor);
        Require(
            stopped && (Recovery ? downVerified && downs == 1 && ups == 1 : rejected && downs == 0)
        );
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
        while (
            !commands.Disconnected
            && InputDesktopName() == "Default"
            && GetForegroundWindow() == trial.Anchor.Handle
        )
        {
            if (observations.Interruption is { } issue)
            {
                rejected = !Recovery && issue == expected;
                return;
            }
            if (Recovery && downs == 1 && observations.HoldingLeft && GetAsyncKeyState(1) < 0)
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
