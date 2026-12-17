using static E2EWin32;
using static ShellTrial;

internal sealed class LaunchMenu(ShellTrial trial)
{
    internal object? Report { get; private set; }
    private bool reopened,
        categoryOpened;
    private bool matchingName,
        clipped;
    internal object Availability =>
        new
        {
            matchingName,
            clipped,
            reopened,
            categoryOpened,
        };
    private nint host;
    private nint foreground;
    private string Label => trial.App.Label;

    internal async Task Launch(bool search)
    {
        trial.Stage = "menu-already-open";
        Require(ShellSurface.MenusClosed());
        // Search's application index is updated asynchronously after SHCNE_CREATE.
        await Task.Delay(search ? 20000 : 10000);
        await OpenMenu(search);
        var item = await ResolveItem(search);
        if (!search && item == null)
            item = await ReopenStart();
        if (item == null)
            throw new InvalidOperationException();
        await LaunchItem(search, item);
    }

    private async Task<ShellNode?> ReopenStart()
    {
        await Restore();
        trial.Stage = "start-refresh";
        Require(ShellSurface.MenusClosed() && trial.App.Stopped);
        reopened = true;
        await OpenMenu(false);
        return await ResolveItem(false);
    }

    private async Task OpenMenu(bool search)
    {
        trial.Stage = "menu-open";
        Require(ShellSurface.MenusClosed() && trial.App.Stopped);
        await trial.Input(
            trial.Anchor.Handle,
            search
                ? FixtureGesture.Shortcut("win+s", [0x5B, 0x53])
                : FixtureGesture.Shortcut("ctrl+esc", [0x11, 0x1B])
        );
        trial.Stage = "menu-surface";
        string expected = search ? ShellSurface.Search : ShellSurface.Start;
        await Until(() => (host = ShellSurface.Menu(expected)) != 0);
        await Task.Delay(600);
        foreground = GetForegroundWindow();
        Require(ShellSurface.Owner(foreground) is ShellSurface.Start or ShellSurface.Search);
        if (search)
            await TypeQuery();
    }

    private async Task LaunchItem(bool search, ShellNode item)
    {
        trial.Stage = "menu-launch";
        trial.Guard(foreground);
        trial.Stage = "menu-hit";
        Require(trial.App.Stopped && item.InWindow(host));
        trial.Stage = "menu-invoke";
        if (search)
            await InvokeSearch(item);
        else
        {
            var title = item.Tree().Single(n => n.Name == Label && n.VisibleText);
            await ClickStart(title, ShellPoint.Start);
        }
        await ConfirmLaunch(search);
    }

    private async Task InvokeSearch(ShellNode item)
    {
        await Task.Delay(700);
        var refresh = FindSearch(await trial.Controls.Read(host), Label);
        Require(
            refresh != null
                && refresh.AutomationId == item.AutomationId
                && refresh.Name == item.Name
                && refresh.InWindow(host)
        );
        trial.BeforeInvoke(foreground);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        bool Permit() => !deadline.IsCancellationRequested && trial.CanSubmitSearch();
        Require(
            await Task.Run(() => SearchResult.Invoke(host, item, Label, Permit))
                .WaitAsync(deadline.Token)
        );
    }

    private bool AppVisible(nint window) =>
        window != 0 && IsWindowVisible(window) && !Cloaked(window);

    private async Task ConfirmLaunch(bool search)
    {
        trial.Stage = "menu-process";
        await Until(() => AppVisible(trial.App.Window));
        trial.Stage = "menu-visible";
        await Task.Delay(200);
        nint window = trial.App.Window;
        Require(AppVisible(window));
        var active = GetForegroundWindow();
        Require(active == window || active == trial.Anchor.Handle || active == foreground);
        trial.Guard(active);
        Report = new
        {
            reopened,
            categoryOpened,
            via = search ? "search" : "start",
            newProcess = true,
            visible = true,
            foreground = window == active,
        };
    }

    private async Task ClickStart(ShellNode node, ShellPoint target)
    {
        trial.Stage = target == ShellPoint.Start ? "start-hit" : "category-hit";
        trial.Guard(foreground);
        Require(trial.App.Stopped && node.InWindow(host));
        using var reader = new TaskbarPointReader(trial.App.AppId, target);
        if (reader.Prepare(host, node.Center) is { } issue)
        {
            trial.Stage = issue;
            throw new InvalidOperationException();
        }
        var click = FixtureGesture.ClickOther(node.Center, host);
        click.TaskbarPoint = reader;
        trial.Stage = target == ShellPoint.Start ? "start-click" : "category-click";
        await trial.Input(foreground, click);
    }

    private async Task TypeQuery()
    {
        trial.Stage = "search-box";
        Require(foreground == host);
        var nodes = await trial.Controls.Read(host);
        Require(
            nodes.Count(n => n.Visible && n.Type == "Edit" && n.AutomationId == "SearchTextBox")
                == 1
        );
        Require(await SearchResult.CheckBox(host, "").WaitAsync(TimeSpan.FromSeconds(4)));
        await SendQuery();
        await Task.Delay(500);
        trial.Stage = "search-value";
        Require(await SearchResult.CheckBox(host, Label).WaitAsync(TimeSpan.FromSeconds(4)));
    }

    private async Task SendQuery()
    {
        trial.Stage = "search-type";
        var packets = Label
            .ToUpperInvariant()
            .SelectMany(key => new[] { (int)key, -key })
            .ToArray();
        await trial.Input(host, new($"send-keys text={Label} --via send-input", packets));
    }

    private async Task<ShellNode[]> ReadItems(bool search)
    {
        trial.Stage = "item-guard";
        trial.Guard(foreground);
        trial.Stage = "item-read";
        var nodes = await trial.Controls.Read(host);
        trial.Stage = search ? "search-item" : "start-item";
        matchingName |= nodes.Any(n =>
            n.Name?.Contains(Label, StringComparison.OrdinalIgnoreCase) == true
        );
        clipped |= nodes.Any(n => n.HasMoreChildren);
        return nodes;
    }

    private async Task<ShellNode?> ResolveItem(bool search)
    {
        // Reopening Start closes the category. Only scope the lookup to a
        // ListView if this particular menu was expanded by us.
        bool expanded = false;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            var nodes = await ReadItems(search);
            var item = search ? FindSearch(nodes, Label) : FindStart(nodes, Label, expanded);
            if (item != null)
                return item;
            if (!search && attempt == 1)
                expanded = await OpenOther(nodes);
            await Task.Delay(600);
        }
        return null;
    }

    private async Task<bool> OpenOther(ShellNode[] nodes)
    {
        if (FindOther(nodes) is not { } category)
            return false;
        await ClickStart(category, ShellPoint.OtherCategory);
        categoryOpened = true;
        return true;
    }

    internal static ShellNode? FindOther(ShellNode[] nodes)
    {
        var list = nodes.SingleOrDefault(n => n.Visible && n.AutomationId == "AppsList");
        var button = list?.Tree().SingleOrDefault(n => n.IsOtherCategory);
        return button != null && nodes.Count(n => n.IsOtherCategory) == 1 ? button : null;
    }

    internal static ShellNode? FindStart(ShellNode[] nodes, string label, bool expanded = false)
    {
        // An expanded category replaces the AppsList grid with a ListView.
        bool InScope(ShellNode n) =>
            n.Visible
            && (
                expanded
                    ? n.Type == "List" && n.ClassName == "ListView"
                    : n.AutomationId == "AppsList"
            );
        var items = nodes
            .Where(InScope)
            .SelectMany(n => n.Tree())
            .Where(n => n.IsStartItem(label))
            .ToArray();
        if (items is not [var hit])
            return null;
        return nodes.Count(n => n.Type == hit.Type && n.Name == hit.Name) == 1 ? hit : null;
    }

    internal static ShellNode? FindSearch(ShellNode[] nodes, string label)
    {
        var hit = nodes.SingleOrDefault(n => n.IsSearchItem(label));
        if (hit == null)
            return null;
        var text = nodes.Where(n => n.VisibleText).Select(n => n.Name).ToArray();
        if (!text.Contains(label) || !text.Any(t => t is "アプリ" or "App"))
            return null;
        return nodes.Count(n => n.AutomationId == hit.AutomationId) == 1 ? hit : null;
    }

    private bool ActiveMenu(nint current) =>
        current == foreground
        && ShellSurface.Owner(current) is ShellSurface.Search or ShellSurface.Start;

    private bool OriginalMenuOpen(nint current) =>
        current == foreground
        && host != 0
        && (
            host == ShellSurface.Menu(ShellSurface.Start)
            || host == ShellSurface.Menu(ShellSurface.Search)
        );

    internal async Task Restore()
    {
        trial.Stage = "menu-restore";
        var current = GetForegroundWindow();
        if (current == trial.Anchor.Handle && ShellSurface.MenusClosed())
            return;
        Require(trial.App.Owns(current) || ActiveMenu(current));
        trial.Guard(current);
        if (OriginalMenuOpen(current))
        {
            await trial.Input(current, FixtureGesture.Shortcut("esc", [0x1B]), recovery: true);
            await Until(ShellSurface.MenusClosed);
        }
        current = GetForegroundWindow();
        Require(current == trial.Anchor.Handle || trial.App.Owns(current));
        await trial.Focus(current);
        await Until(ShellSurface.MenusClosed);
    }
}
