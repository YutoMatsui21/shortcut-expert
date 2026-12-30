using System.Diagnostics;
using static E2EWin32;
using static ShellTrial;

internal sealed class TaskbarPin(ShellTrial trial, EventWaitHandle stop)
{
    private readonly nint bar = FindWindowW("Shell_TrayWnd", null);
    private ShellFixture App => trial.App;
    private string[]? baseline;
    private bool attempted;
    private bool stopped;
    private bool pinned;
    private bool unpinned;
    private bool restored;
    private nint menu;
    internal object? Report =>
        baseline == null
            ? null
            : new
            {
                attempted,
                stopped,
                pinned,
                unpinned,
                restored,
            };

    internal async Task Prepare(bool keepRunning = false)
    {
        trial.Stage = "pin-baseline";
        Require(bar != 0 && ShellUi.HookProblem() == null && App.Window == 0);
        baseline = Order(await Buttons());
        await Warm();
        await Change(true);
        if (keepRunning)
        {
            await ReturnToAnchor();
            Require(App.Owns(App.Window));
            pinned = true;
            return;
        }
        trial.Stage = "pin-stop";
        await ReturnToAnchor();
        await trial.StopApp(stop);
        stopped = true;
        await Task.Delay(500);
        trial.Stage = "pin-persistence";
        var icons = await Buttons();
        Require(Own(icons) != null && Order(icons).SequenceEqual(baseline));
        pinned = true;
        stop.Reset();
        trial.Guard(trial.Anchor.Handle);
    }

    internal async Task<int> Slot()
    {
        var buttons = await Buttons();
        int slot = Array.IndexOf(buttons, Own(buttons)) + 1;
        Require(slot is >= 1 and <= 10);
        return slot;
    }

    internal async Task<int> OpenAdditional(bool key)
    {
        trial.Stage = "additional-taskbar-input";
        await Task.Delay(1200);
        int slot = await Slot();
        using var number = new TaskbarPointReader(App.AppId);
        Require(number.PrepareNumber(new(slot, Empty: false)) == null);
        using var hit = new TaskbarPointReader(App.AppId);
        var gesture = key ? ShiftDigit(slot, number) : await ShiftClick(number, hit);
        await trial.Input(trial.Anchor.Handle, gesture);
        return slot;
    }

    private static FixtureGesture ShiftDigit(int slot, TaskbarPointReader reader)
    {
        var keys = FixtureGesture.Shortcut(
            $"win+shift+{slot % 10}",
            [0x5b, 0x10, 0x30 + slot % 10]
        );
        keys.TaskbarPoint = reader;
        return keys;
    }

    private async Task<FixtureGesture> ShiftClick(TaskbarPointReader number, TaskbarPointReader hit)
    {
        var item = Own(await Buttons());
        Require(item != null && item.InWindow(bar));
        var point = item!.Center;
        Require(hit.Prepare(bar, point) == null);
        return new("", [0x10, 0x201, 0x202, -0x10], point)
        {
            TaskbarPoint = hit,
            ShellTaskbarSlot = number,
            PointerWindow = bar,
            ShiftClick = true,
        };
    }

    private async Task Warm()
    {
        trial.Stage = "pin-warm";
        await Task.Delay(1800);
        trial.Guard(trial.Anchor.Handle);
        using var warm = Process.Start(
            new ProcessStartInfo(App.Executable) { UseShellExecute = false }
        )!;
        await Until(() => App.Window != 0 && IsWindowVisible(App.Window) && !Cloaked(App.Window));
        await Task.Delay(1200);
        GetWindowThreadProcessId(App.Window, out uint pid);
        Require(pid == warm.Id);
        await ReturnToAnchor();
    }

    internal async Task Restore()
    {
        trial.Stage = "pin-restore";
        if (baseline == null)
            return;
        Require(trial.CanUnpin);
        await ReturnToAnchor();
        if (attempted)
        {
            await Change(false);
            await ReturnToAnchor();
        }
        await trial.StopApp(stop);
        trial.Stage = "pin-order";
        for (int i = 0; i < 6; i++)
        {
            var icons = await Buttons();
            if (Own(icons) == null && Order(icons).SequenceEqual(baseline))
            {
                restored = true;
                return;
            }
            await Task.Delay(400);
        }
        throw new InvalidOperationException();
    }

    private async Task ReturnToAnchor()
    {
        nint current = GetForegroundWindow();
        if (current == trial.Anchor.Handle)
        {
            trial.Guard(current);
            return;
        }
        Require(App.Owns(current) || current == bar || current == menu && MenuOwner(current));
        trial.Guard(current);
        await trial.Focus(current);
    }

    private async Task<ShellNode[]> Buttons()
    {
        var tree = await trial.Controls.Read(bar);
        Require(
            !tree.Any(n =>
                n.HasMoreChildren
                || n.Visible
                    && n.AutomationId?.Contains("overflow", StringComparison.OrdinalIgnoreCase)
                        == true
            )
        );
        var buttons = tree.Where(n =>
                n.ClassName?.Contains("TaskListButton", StringComparison.OrdinalIgnoreCase) == true
            )
            .OrderBy(n => n.X)
            .ToArray();
        Require(
            buttons.Length > 0
                && buttons.All(n =>
                    n.Visible
                    && n.IsEnabled
                    && n.AutomationId?.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase)
                        == true
                )
        );
        Require(
            buttons.Select(n => n.AutomationId).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                == buttons.Length
        );
        return buttons;
    }

    private bool IsOwn(ShellNode node) =>
        string.Equals(
            node.AutomationId![6..].Trim(),
            App.AppId,
            StringComparison.OrdinalIgnoreCase
        );

    private ShellNode? Own(ShellNode[] nodes) => nodes.SingleOrDefault(IsOwn);

    private string[] Order(ShellNode[] nodes) =>
        nodes.Where(n => !IsOwn(n)).Select(n => n.AutomationId!).ToArray();

    private async Task OpenMenu(bool pin)
    {
        trial.Stage = pin ? "pin-button" : "unpin-button";
        var icons = await Buttons();
        var button = Own(icons);
        Require(button != null && button.InWindow(bar));
        var point = button!.Center;
        using var reader = new TaskbarPointReader(App.AppId);
        string? problem = reader.Prepare(bar, point);
        if (problem != null)
            trial.Stage = problem;
        Require(problem == null);
        nint owner = trial.Anchor.Handle;
        await trial.Input(
            owner,
            new($"click --at {point.X},{point.Y} --right", [0x204, 0x205], point)
            {
                PointerWindow = bar,
                TaskbarPoint = reader,
            },
            recovery: !pin
        );
        trial.Stage = pin ? "pin-menu" : "unpin-menu";
        await Task.Delay(500);
        await Until(() => MenuOwner(menu = GetForegroundWindow()) && menu != bar);
    }

    private static bool MenuOwner(nint hwnd) =>
        ShellSurface.Owner(hwnd) is ShellSurface.Shell or "ShellHost" or "explorer";

    private async Task<ShellNode> ResolveCommand(bool pin)
    {
        var nodes = await trial.Controls.Read(menu);
        trial.Guard(menu);
        trial.Stage = pin ? "pin-identity" : "unpin-identity";
        Require(nodes.Any(n => n.Visible && n.Name == App.Label));
        var item = MenuCommand(nodes, pin);
        trial.Stage = pin ? "pin-command" : "unpin-command";
        Require(
            item != null
                && item.InWindow(menu)
                && nodes.Count(n => n.Type == item.Type && n.Name == item.Name) == 1
        );
        return item!;
    }

    private async Task Change(bool pin)
    {
        await OpenMenu(pin);
        var item = await ResolveCommand(pin);
        trial.BeforeInvoke(menu, recovery: !pin);
        if (pin)
            attempted = true;
        await trial.Controls.Invoke(menu, item);
        await Until(() => GetForegroundWindow() != menu);
        if (!pin)
            unpinned = true;
        await Task.Delay(450);
    }

    internal static ShellNode? MenuCommand(ShellNode[] nodes, bool pin)
    {
        static bool Matches(string? name, bool pin)
        {
            var key = name?.Replace(" ", "").Replace("_", "").ToLowerInvariant();
            return pin
                ? key
                    is "pintotaskbar"
                        or "taskbarpin"
                        or "タスクバーにピン留めする"
                        or "タスクバーにピン留め"
                : key
                    is "unpinfromtaskbar"
                        or "taskbarunpin"
                        or "タスクバーからピン留めを外す"
                        or "タスクバーからピン留めを解除する";
        }
        return nodes.SingleOrDefault(n =>
            n.Visible
            && n.IsEnabled
            && n.IsInvokable
            && n.Name != null
            && (Matches(n.Name, pin) || Matches(n.AutomationId, pin))
        );
    }
}
