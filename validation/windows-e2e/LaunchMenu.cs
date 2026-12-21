using System.Globalization;
using static E2EWin32;
using static ShellTrial;

internal sealed class LaunchMenu(ShellTrial trial, string route)
{
    internal object? Report { get; private set; }
    private bool reopened,
        categoryOpened;
    private bool scrollAttempted,
        scrollSucceeded;
    private bool matchingName,
        clipped;
    private bool startList,
        matchingListItem,
        matchingInvokableListItem,
        matchingTextChild;
    private readonly HashSet<string> matchingStartShapes = new(StringComparer.Ordinal);
    private bool allAppsButton;
    private SearchResult.BoxState? searchBox;
    internal object Availability =>
        new
        {
            matchingName,
            clipped,
            reopened,
            categoryOpened,
            scrollAttempted,
            scrollSucceeded,
            startList,
            matchingListItem,
            matchingInvokableListItem,
            matchingTextChild,
            matchingStartShapes,
            allAppsButton,
            searchBox,
        };
    private nint host;
    private nint foreground;
    private bool FixtureReady =>
        route.EndsWith("-taskbar-existing-click", StringComparison.Ordinal)
            ? trial.App.Owns(trial.App.Window)
            : trial.App.Stopped;
    private string Label =>
        SearchLabel(
            route == "search-settings-read" ? "settings" : SearchLaunchAcceptance.Tool(route)
        );

    private string SearchLabel(string? tool)
    {
        bool japanese = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "ja";
        return tool switch
        {
            "settings" => japanese ? "設定" : "Settings",
            "explorer" => japanese ? "エクスプローラー" : "File Explorer",
            "task-manager" => japanese ? "タスク マネージャー" : "Task Manager",
            _ => trial.App.Label,
        };
    }

    internal async Task ClickStandardSearch(SearchLaunchAcceptance acceptance, WindowsTool tool)
    {
        int section = SearchLaunchAcceptance.Section(route);
        await OpenMenu(search: true, typeQuery: section == 0);
        trial.Stage = "search-standard-result";
        string target = SearchLaunchAcceptance.Tool(route)!;
        var point = await acceptance.Locate(host, target, section);
        if (
            section == 0
            && point is null
            && await SearchResult.ReadBox(host, Label) is { Focused: true, Matches: true }
        )
        {
            // Some Search providers update ValuePattern before the results
            // provider refreshes. Exercise the focused input control once.
            trial.Stage = "search-standard-refresh";
            await trial.Input(foreground, FixtureGesture.Shortcut("space", [0x20]));
            await trial.Input(foreground, FixtureGesture.Shortcut("backspace", [0x08]));
            Require(await SearchResult.ReadBox(host, Label) is { Focused: true, Matches: true });
            trial.Stage = "search-standard-result";
            point = await acceptance.Locate(host, target, section);
        }
        trial.Guard(foreground);
        if (point is not { } match || GetAncestor(WindowFromPhysicalPoint(match), 2) != host)
            throw new InvalidOperationException();
        using var permit = acceptance.Permit(host, match);
        Require(permit is not null);
        var click = FixtureGesture.ClickOther(match, host, searchPointCurrent: acceptance.Current);
        await tool.ClickSearch(foreground, click);
    }

    internal async Task ClickStandardStart(SearchLaunchAcceptance acceptance, WindowsTool tool)
    {
        await OpenMenu(search: false);
        bool pinned = route.StartsWith("start-pinned-", StringComparison.Ordinal);
        string app = SearchLaunchAcceptance.Tool(route)!;
        trial.Stage = "start-standard-item";
        var item = await LocateStandardStart(pinned, app);
        Require(item is not null);
        trial.Guard(foreground);
        var point = item.GetValueOrDefault();
        Require(GetAncestor(WindowFromPhysicalPoint(point), 2) == host);
        using var reader = new TaskbarPointReader(
            app,
            pinned ? ShellPoint.StandardStartPinned : ShellPoint.StandardStartAll
        );
        if (reader.Prepare(host, point) is { } changed)
        {
            trial.Stage = changed;
            throw new InvalidOperationException();
        }
        using var permit = acceptance.Permit(host, point);
        Require(permit is not null);
        var click = FixtureGesture.ClickOther(point, host);
        click.TaskbarPoint = reader;
        await tool.ClickSearch(foreground, click);
    }

    private sealed record ShellTaskbarClick(
        SearchLaunchAcceptance Acceptance,
        TaskbarPointReader SlotReader,
        Func<Task<int>> ReadSlot
    );

    internal async Task ClickTaskbarApp(SearchLaunchAcceptance acceptance, Func<Task<int>> readSlot)
    {
        using var slotReader = new TaskbarPointReader(trial.App.AppId);
        var validation = new ShellTaskbarClick(acceptance, slotReader, readSlot);
        bool search = route.StartsWith("search", StringComparison.Ordinal);
        int section = SearchLaunchAcceptance.Section(route);
        await OpenMenu(search, typeQuery: section == 0);
        trial.Stage = "shell-taskbar-item";
        if (search)
            await ClickTaskbarSearch(validation, section);
        else
            await ClickTaskbarStart(validation);
    }

    private async Task ClickTaskbarStart(ShellTaskbarClick validation)
    {
        var item = await ResolveItem(search: false);
        Require(item is not null);
        await ClickMenuItem(item!, ShellPoint.Start, taskbar: validation);
    }

    private async Task ClickTaskbarSearch(ShellTaskbarClick validation, int section)
    {
        var acceptance = validation.Acceptance;
        var target = new SearchLaunchAcceptance.TargetApp(trial.App.AppId, section, Taskbar: true);
        var found = await acceptance.Locate(host, target);
        if (found is not { } point)
        {
            Require(section == 0);
            await ClickSearchResult(validation);
            return;
        }
        Require(GetAncestor(WindowFromPhysicalPoint(point), 2) == host);
        var click = FixtureGesture.ClickOther(point, host, searchPointCurrent: acceptance.Current);
        await PrepareShellSlot(click, validation);
        using var permit = acceptance.Permit(host, point);
        Require(permit is not null);
        await trial.Input(foreground, click);
    }

    private async Task ClickSearchResult(ShellTaskbarClick validation)
    {
        var row = await ResolveItem(search: true);
        Require(row is not null);
        var spot = await Task.Run(() => SearchResult.ClickablePoint(host, row!, Label))
            .WaitAsync(TimeSpan.FromSeconds(4));
        Require(spot.HasValue);
        await ClickMenuItem(row!, ShellPoint.Search, spot.GetValueOrDefault(), validation);
    }

    private async Task<E2EWin32.Point?> LocateStandardStart(bool pinned, string app)
    {
        for (int attempt = 0; attempt < (pinned ? 3 : 26); attempt++)
        {
            trial.Guard(foreground);
            trial.Stage = "start-standard-read";
            var view = await StandardStartItems.Read(host, app, pinned);
            if (view.Item is { } item)
                return item;
            if (attempt == 0 && view.AllButton is { } button)
            {
                trial.Stage = "start-standard-open-list";
                await trial.Input(foreground, FixtureGesture.ClickOther(button, host));
            }
            else if (view.Scroll is { } list)
            {
                trial.Stage = "start-standard-scroll";
                await trial.Input(foreground, FixtureGesture.ScrollStart(list, host));
            }
            await Task.Delay(250);
        }
        return null;
    }

    internal async Task ReadSettings()
    {
        await OpenMenu(search: true);
        ShellNode? item = null;
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        for (int attempt = 0; attempt < 6 && item is null; attempt++)
        {
            trial.Guard(foreground);
            var nodes = await trial.Controls.Read(host, depth: 20);
            foreach (var node in nodes)
                if (DescribeSettingsNode(node) is { } shape)
                    shapes.Add(shape);
            var candidates = nodes
                .Where(node =>
                    node.Type is "ListItem" or "Button"
                    && node.IsEnabled
                    && node.IsInvokable
                    && node.InWindow(host)
                    && (SettingsAppCaption(node.Name ?? "") || IsSettingsId(node.AutomationId))
                )
                .Take(2)
                .ToArray();
            if (candidates is [var exact])
                item = exact;
            if (item is null)
                await Task.Delay(500);
        }
        trial.Stage = "search-settings-item";
        Report = new
        {
            via = route,
            shellItem = item is not null,
            helperItem = false,
            shapes,
        };
        Require(item is not null);
        trial.Guard(foreground);
        trial.Stage = "search-settings-helper";
        bool helperItem = await SearchResult.ReadSettingsWithHelper(item!.Center);
        trial.Guard(foreground);
        Report = new
        {
            via = route,
            shellItem = true,
            helperItem,
            shapes,
        };
        Require(helperItem);
    }

    private static bool IsSettingsId(string? id) =>
        id?.Contains(
            "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
            StringComparison.OrdinalIgnoreCase
        ) == true;

    private static bool SettingsAppCaption(string value) =>
        value.Split(
            [',', '、', '，', '\n', '\r'],
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries
        )
            is ["設定" or "Settings", "システム" or "System", ..];

    private static string? DescribeSettingsNode(ShellNode node)
    {
        bool canonicalId = IsSettingsId(node.AutomationId);
        var name = node.Name ?? "";
        if (
            !canonicalId
            && !name.Contains("設定")
            && !name.Contains("Settings", StringComparison.OrdinalIgnoreCase)
        )
            return null;
        string type = node.Type is "ListItem" or "Text" or "Button" or "Group"
            ? node.Type
            : "other";
        string label =
            name is "設定" or "Settings" ? "exact"
            : SettingsAppCaption(name) ? "app"
            : name.Contains("アプリ") || name.Contains(" App", StringComparison.OrdinalIgnoreCase)
                ? "app-word"
            : "related";
        return $"{type}:{label}:{(canonicalId ? "known-id" : "other-id")}:{(node.Visible ? "visible" : "hidden")}";
    }

    internal async Task Launch()
    {
        bool search = route is "search" or "search-click";
        trial.Stage = "menu-already-open";
        Require(ShellSurface.MenusClosed());
        // Start and Search publish the registered fixture asynchronously after SHCNE_CREATE.
        await Task.Delay(20000);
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

    private async Task OpenMenu(bool search, bool typeQuery = true)
    {
        trial.Stage = "menu-open";
        Require(ShellSurface.MenusClosed() && FixtureReady);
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
        if (search && typeQuery)
            await TypeQuery();
    }

    private async Task LaunchItem(bool search, ShellNode item)
    {
        trial.Stage = "menu-launch";
        trial.Guard(foreground);
        trial.Stage = "menu-hit";
        Require(trial.App.Stopped && item.InWindow(host));
        trial.Stage = "menu-invoke";
        if (route == "search-click")
            await ClickSearch(item);
        else if (search)
            await InvokeSearch(item);
        else
        {
            var title = item.Tree().Single(n => n.Name == Label && n.VisibleText);
            await ClickMenuItem(title, ShellPoint.Start);
        }
        await ConfirmLaunch();
    }

    private async Task ClickSearch(ShellNode item)
    {
        trial.Stage = "search-clickable-point";
        trial.Guard(foreground);
        var point = await Task.Run(() => SearchResult.ClickablePoint(host, item, Label))
            .WaitAsync(TimeSpan.FromSeconds(4));
        Require(point.HasValue);
        await ClickMenuItem(item, ShellPoint.Search, point.GetValueOrDefault());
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

    private async Task ConfirmLaunch()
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
            via = route,
            newProcess = true,
            visible = true,
            foreground = window == active,
        };
    }

    private async Task ClickMenuItem(
        ShellNode node,
        ShellPoint target,
        E2EWin32.Point? clickable = null,
        ShellTaskbarClick? taskbar = null
    )
    {
        string step = target switch
        {
            ShellPoint.Start => "start",
            ShellPoint.Search => "search",
            _ => "category",
        };
        trial.Stage = step + "-hit";
        trial.Guard(foreground);
        Require(FixtureReady && node.InWindow(host));
        using var reader = new TaskbarPointReader(trial.App.AppId, target);
        var point = clickable ?? node.Center;
        var click = PrepareMenuClick(reader, point);
        if (taskbar is not null)
            await PrepareShellSlot(click, taskbar);
        using var permit = PermitMenuClick(taskbar?.Acceptance, point);
        trial.Stage = step + "-click";
        await trial.Input(foreground, click);
    }

    private async Task PrepareShellSlot(FixtureGesture click, ShellTaskbarClick validation)
    {
        int slot = await validation.ReadSlot();
        if (validation.SlotReader.PrepareNumber(new(slot, Empty: false)) is { } problem)
        {
            trial.Stage = problem;
            throw new InvalidOperationException();
        }
        click.ShellTaskbarSlot = validation.SlotReader;
    }

    private FixtureGesture PrepareMenuClick(TaskbarPointReader reader, E2EWin32.Point point)
    {
        if (reader.Prepare(host, point) is { } issue)
        {
            trial.Stage = issue;
            throw new InvalidOperationException();
        }
        var click = FixtureGesture.ClickOther(point, host);
        click.TaskbarPoint = reader;
        return click;
    }

    private EventWaitHandle? PermitMenuClick(
        SearchLaunchAcceptance? acceptance,
        E2EWin32.Point point
    ) =>
        acceptance is null
            ? null
            : acceptance.Permit(host, point) ?? throw new InvalidOperationException();

    private async Task TypeQuery()
    {
        trial.Stage = "search-box";
        Require(foreground == host);
        var nodes = await trial.Controls.Read(host);
        Require(
            nodes.Count(n => n.Visible && n.Type == "Edit" && n.AutomationId == "SearchTextBox")
                == 1
        );
        var empty = await SearchResult.ReadBox(host, "").WaitAsync(TimeSpan.FromSeconds(4));
        Require(empty.Available && empty.Focused && empty.Empty);
        trial.Stage = "search-set-value";
        trial.BeforeInvoke(foreground);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        bool Permit() => !deadline.IsCancellationRequested && trial.CanSubmitSearch();
        Require(
            await Task.Run(() => SearchResult.SetEmptyBox(host, Label, Permit))
                .WaitAsync(deadline.Token)
        );
        await Task.Delay(500);
        trial.Stage = "search-value";
        searchBox = await SearchResult.ReadBox(host, Label).WaitAsync(TimeSpan.FromSeconds(4));
        Require(searchBox is { Available: true, Focused: true, Matches: true });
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
        if (!search)
            DescribeStartItems(nodes);
        clipped |= nodes.Any(n => n.HasMoreChildren);
        return nodes;
    }

    private void DescribeStartItems(ShellNode[] nodes)
    {
        startList |= nodes.Any(node => node.Visible && node.AutomationId == "AppsList");
        allAppsButton |= nodes.Any(node =>
            node.ShapeIsButton && node.AutomationId is "AllAppsButton" or "ShowAllAppsButton"
        );
        foreach (
            var node in nodes.Where(node =>
                node.Name?.Contains(Label, StringComparison.OrdinalIgnoreCase) == true
            )
        )
        {
            string type = node.Type is "ListItem" or "Text" or "Button" or "Group"
                ? node.Type
                : "other";
            matchingStartShapes.Add(
                $"{type}:{(node.Visible ? "visible" : "hidden")}:{(node.IsInvokable ? "invokable" : "passive")}"
            );
        }
        var candidates = nodes.Where(node =>
            node.Visible
            && node.Type == "ListItem"
            && node.Name?.Contains(Label, StringComparison.Ordinal) == true
        );
        foreach (var entry in candidates)
        {
            matchingListItem = true;
            matchingInvokableListItem |= entry.IsInvokable;
            matchingTextChild |= entry.Tree().Any(node => node.VisibleText && node.Name == Label);
        }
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
            if (!search && !scrollAttempted && FindOffscreenFixture(nodes, Label) is { } hidden)
                await ScrollToFixture(hidden);
            if (!search && attempt == 1)
                expanded = await OpenOther(nodes);
            await Task.Delay(600);
        }
        return null;
    }

    private static ShellNode? FindOffscreenFixture(ShellNode[] nodes, string label)
    {
        var entries = nodes
            .Where(node =>
                node.Type == "ListItem"
                && node.IsEnabled
                && node.IsInvokable
                && node.Name?.Contains(label, StringComparison.Ordinal) == true
                && node.Tree().Any(child => child.Type == "Text" && child.Name == label)
            )
            .Take(2)
            .ToArray();
        return entries is [{ Visible: false } item] ? item : null;
    }

    private async Task ScrollToFixture(ShellNode item)
    {
        scrollAttempted = true;
        trial.Stage = "start-scroll";
        trial.BeforeInvoke(foreground);
        Require(FixtureReady && ShellSurface.Menu(ShellSurface.Start) == host);
        scrollSucceeded = await trial.Controls.ScrollIntoView(host, item);
        trial.Guard(foreground);
    }

    private async Task<bool> OpenOther(ShellNode[] nodes)
    {
        if (FindOther(nodes) is not { } category)
            return false;
        await ClickMenuItem(category, ShellPoint.OtherCategory);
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
