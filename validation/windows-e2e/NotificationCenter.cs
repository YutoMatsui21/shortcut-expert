using static E2EWin32;
using static ShellTrial;

// Keep the input hooks installed while PowerShell compares the notification
// rows. The controller can request restoration but cannot supply a target.
internal sealed class NotificationCenter(ShellTrial trial, uint initialInput)
{
    internal const string Route = "notification-center";
    private static readonly FixtureGesture Toggle = FixtureGesture.Shortcut("win+n", [0x5b, 0x4e]);
    private nint window;
    private bool opened;

    internal async Task Open()
    {
        trial.Stage = "center-anchor";
        trial.StartWaitingGuard();
        Require(LastInputTick() == initialInput);
        await trial.Focus();
        trial.Stage = "center-open-input";
        await trial.Input(trial.Anchor.Handle, Toggle);
        trial.Stage = "center-window";
        await FindGrid();
        opened = true;
        Program.Write("center-open", new { window = window.ToInt64() });
        await trial.WaitForRestore(35_000);
    }

    private bool VisibleShell()
    {
        window = GetForegroundWindow();
        if (!IsWindowVisible(window) || Cloaked(window))
            return false;
        return ShellSurface.Owner(window) is ShellSurface.Shell or "ShellHost" or "explorer";
    }

    private async Task FindGrid()
    {
        long limit = Environment.TickCount64 + 5000;
        do
        {
            if (
                VisibleShell()
                && await trial.Controls.VisibleRoot(window, ShellRoot.NotificationCenterGrid)
            )
            {
                trial.Guard(window);
                return;
            }
            await Task.Delay(120);
        } while (Environment.TickCount64 < limit);
        throw new InvalidOperationException();
    }

    private async Task Verify()
    {
        trial.Guard(window);
        Require(await trial.Controls.VisibleRoot(window, ShellRoot.NotificationCenterGrid));
        trial.Guard(window);
    }

    internal async Task Restore()
    {
        trial.Stage = "center-close";
        if (window == 0 || !opened)
        {
            trial.Guard(trial.Anchor.Handle);
            return;
        }
        await Verify();
        await trial.Input(window, Toggle, recovery: true);
        await Until(() => GetForegroundWindow() == trial.Anchor.Handle);
        trial.Guard(trial.Anchor.Handle);
    }
}
