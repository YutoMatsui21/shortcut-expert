using static E2EWin32;
using static ShellTrial;

internal sealed partial class LaunchMenu
{
    internal bool IsPinnedStart => route.StartsWith("start-pinned-", StringComparison.Ordinal);
    internal bool StartPinRestored { get; private set; }
    internal string? StartPinFailure { get; private set; }
    internal string? PinnedFixtureStatus { get; private set; }
    private bool preparingStartPin;
    private bool startPinPending;
    private nint startContextSource;

    internal async Task PinFixtureToStart()
    {
        preparingStartPin = true;
        try
        {
            await OpenMenu(search: false);
            trial.Stage = "start-pin-baseline";
            Require(await ReadPinnedFixture() == null);
            var item = await ResolveItem(search: false);
            Require(item != null);
            await ChangeStartPin(item!, pin: true);
            await ReopenStartAfterPin();
            await VerifyStartPin(present: true);
        }
        catch
        {
            StartPinFailure = trial.Stage;
            throw;
        }
        finally
        {
            preparingStartPin = false;
            await DismissStartPinMenu();
            if (StartPinFailure is { } failure)
                trial.Stage = failure;
        }
    }

    internal async Task RestoreFixtureStartPin()
    {
        if (!startPinPending)
            return;
        trial.Stage = "start-unpin-restore";
        Require(trial.CanUnpin);
        if (!ShellSurface.MenusClosed())
            await DismissStartPinMenu();
        await OpenMenu(search: false, fixtureCleanup: true);
        try
        {
            if (await ReadPinnedFixture() != null)
            {
                var item = await FindVisiblePinnedFixture();
                Require(item != null);
                await ChangeStartPin(item!, pin: false);
                await ReopenStartAfterPin();
            }
            await VerifyStartPin(present: false);
            StartPinRestored = true;
        }
        finally
        {
            await DismissStartPinMenu();
        }
    }

    private async Task ReopenStartAfterPin()
    {
        // The category flyout can retain its pre-command view after pinning.
        await Restore();
        await OpenMenu(search: false, fixtureCleanup: true);
    }

    private async Task<ShellNode?> ReadPinnedFixture()
    {
        var item = await FindPinnedRegistration();
        PinnedFixtureStatus = item switch
        {
            null => "not-listed",
            { Visible: false } => "offscreen",
            { IsEnabled: false } => "disabled",
            { IsInvokable: false } => "not-invokable",
            _ => "ready",
        };
        return item;
    }

    private async Task<ShellNode?> FindPinnedRegistration()
    {
        PinnedFixtureStatus = "list-unconfirmed";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            trial.Guard(foreground);
            var nodes = await ReadStartTree(16);
            trial.Guard(foreground);
            var list = nodes.SingleOrDefault(n =>
                n.Type == "List" && n.AutomationId == "PinnedList"
            );
            if (list != null)
            {
                var item = list.Tree()
                    .SingleOrDefault(n =>
                        n.Type == "ListItem"
                        && string.Equals(
                            n.AutomationId,
                            "tile-W~" + trial.App.AppId,
                            StringComparison.OrdinalIgnoreCase
                        )
                    );
                if (item != null || PinnedRowsComplete(list))
                    return item;
            }
            await Task.Delay(250);
        }
        throw new InvalidOperationException();
    }

    private static bool PinnedRowsComplete(ShellNode node) =>
        node.Type == "ListItem"
        || !node.HasMoreChildren && (node.Children ?? []).All(PinnedRowsComplete);

    private async Task<ShellNode?> FindVisiblePinnedFixture()
    {
        trial.Stage = "start-pinned-item";
        var item = await ReadPinnedFixture();
        if (item is { Visible: false })
        {
            trial.BeforeInvoke(foreground);
            if (await trial.Controls.ScrollIntoView(host, item))
                item = await ReadPinnedFixture();
        }
        return item is { Visible: true, IsEnabled: true, IsInvokable: true } ? item : null;
    }

    private async Task VerifyStartPin(bool present)
    {
        trial.Stage = present ? "start-pin-not-visible" : "start-unpin-still-present";
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if ((await ReadPinnedFixture() != null) == present)
                return;
            await Task.Delay(300);
        }
        throw new InvalidOperationException();
    }

    private async Task ChangeStartPin(ShellNode item, bool pin)
    {
        trial.Stage = pin ? "start-pin-context" : "start-unpin-context";
        var surface = pin ? ShellPoint.RegisteredStartAll : ShellPoint.RegisteredStartPinned;
        using var reader = new TaskbarPointReader(trial.App.AppId, surface);
        var click = PrepareFixtureClick(item, reader, right: true);
        startContextSource = foreground;
        await trial.Input(foreground, click, recovery: !pin);
        await Task.Delay(400);
        trial.Stage = "start-context-foreground";
        var current = StartContextWindow();
        trial.Guard(current);
        var command = await ReadStartPinCommand(current, pin);
        trial.BeforeInvoke(current, recovery: !pin);
        if (pin)
            startPinPending = true;
        trial.Stage = pin ? "start-pin-invoke" : "start-unpin-invoke";
        await trial.Controls.Invoke(current, command);
        await Task.Delay(450);
        if (ShellSurface.MenusClosed() && GetForegroundWindow() == trial.Anchor.Handle)
        {
            startContextSource = 0;
            return;
        }
        foreground = StartContextWindow();
        Require(foreground != 0);
        startContextSource = 0;
    }

    private async Task<ShellNode> ReadStartPinCommand(nint current, bool pin)
    {
        trial.Stage = pin ? "start-pin-command" : "start-unpin-command";
        var nodes = await trial.Controls.Read(current, 18);
        var command = nodes.SingleOrDefault(node =>
            node
                is {
                    Type: "MenuItem",
                    ClassName: "MenuFlyoutItem",
                    Visible: true,
                    IsEnabled: true,
                    IsInvokable: true
                }
            && StartPinCommand(node.Name, pin)
        );
        Require(
            command != null
                && IsStartWindow(GetAncestor(WindowFromPhysicalPoint(command.Center), 2))
        );
        return command!;
    }

    private nint StartContextWindow()
    {
        nint current = GetForegroundWindow();
        if (current == startContextSource && ShellSurface.Menu(ShellSurface.Start) == host)
            return current;
        return IsStartWindow(current) && IsWindowVisible(host) && !Cloaked(host) ? current : 0;
    }

    private bool IsStartWindow(nint window)
    {
        if (ShellSurface.Owner(window) != ShellSurface.Start)
            return false;
        GetWindowThreadProcessId(host, out uint hostProcess);
        GetWindowThreadProcessId(window, out uint popupProcess);
        return popupProcess == hostProcess;
    }

    private static bool StartPinCommand(string? name, bool pin) =>
        pin
            ? name is "Pin to Start" or "スタートにピン留めする" or "スタートにピン留め"
            : name
                is "Unpin from Start"
                    or "スタートからピン留めを外す"
                    or "スタートからピン留めを解除する";

    private async Task DismissStartPinMenu()
    {
        if (startContextSource != 0)
        {
            var current = StartContextWindow();
            if (current != 0)
            {
                await trial.Input(current, FixtureGesture.Shortcut("esc", [0x1B]), recovery: true);
                await Task.Delay(200);
                foreground = StartContextWindow();
            }
            startContextSource = 0;
        }
        await Restore();
    }
}
