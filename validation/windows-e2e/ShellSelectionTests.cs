using static FixtureAction;

// Offline controls for Shell selection. No windows, COM clients or input.
internal static class ShellSelectionTests
{
    private static bool ExistingTools()
    {
        (bool Visible, uint? Cloak, bool Protect)[] cases =
        [
            (true, 0, true),
            (false, 2, true),
            (false, 4, true),
            (false, null, true),
            (false, 1, false),
        ];
        return cases.All(c => WindowsTool.ExistingSettings(c.Visible, c.Cloak) == c.Protect);
    }

    internal static bool Verify()
    {
        Func<bool>[] controls =
        [
            ExistingTools,
            QueryFailure,
            Menu,
            Pin,
            Slots,
            InputCommands,
            Overlays,
            Switches,
            SuppressedTab,
            InitialStaging,
            ReturnRelease,
        ];
        return controls.All(check => check());
    }

    private static bool QueryFailure()
    {
        string[] known = ["existing-system-window", "task-manager-elevation-boundary"];
        const string query = "system-query-unavailable";
        const string shell = "preexisting-shell-surface";
        return Program.ReadinessIssue(null, known) == null
            && Program.ReadinessIssue(null, null) == null
            && Program.ReadinessIssue(null, [.. known, query]) == query
            && Program.ReadinessIssue(shell, [query]) == shell;
    }

    private static bool InitialStaging() =>
        WinAppInvocation.InitialStaging(0, "ForegroundStaging")
        && !WinAppInvocation.InitialStaging(1, "ForegroundStaging")
        && !WinAppInvocation.InitialStaging(0, null)
        && WinAppInvocation.InitialStaging(0, "XamlExplorerHostIslandWindow")
        && WinAppInvocation.InitialStaging(0, "MultitaskingViewFrame")
        && !WinAppInvocation.InitialStaging(1, "XamlExplorerHostIslandWindow")
        && !WinAppInvocation.InitialStaging(0, "other");

    private static bool ReturnRelease()
    {
        var cycle = FixtureGesture.Keyboard(SwitchReturn, 0)!;
        var keys = new HeldKeys(cycle, cycle.KeyBatches!);
        var sent = new List<int>();
        int Emit(IEnumerable<int> packet)
        {
            int prior = sent.Count;
            sent.AddRange(packet);
            return sent.Count - prior;
        }

        keys.Poll(0, Emit);
        if (keys.PlanNext(true) == null || keys.PlanNext(false) != null)
            return false;
        keys.Poll(360, Emit);
        if (!keys.DeferReturn(true, 720))
            return false;
        keys.Poll(1169, Emit);
        return sent.SequenceEqual(cycle.Events[..^1])
            && StableReturn(keys)
            && keys.Poll(1170, Emit) == 0
            && sent.SequenceEqual(cycle.Events);
    }

    private static bool StableReturn(HeldKeys keys) =>
        !keys.NeedsPreview(1169)
        && keys.NeedsPreview(1170)
        && keys.PlanNext(false) == "switch-return-selection-changed"
        && keys.PlanNext(true) == null
        && !keys.DeferReturn(true, 1170);

    private static bool SuppressedTab()
    {
        var absent = new SwitchAbsence();
        return !absent.Confirmed(true, 3, 0)
            && !absent.Confirmed(true, 3, 799)
            && !absent.Confirmed(false, 3, 800)
            && !absent.Confirmed(true, 3, 801)
            && !absent.Confirmed(true, 4, 1601)
            && absent.Confirmed(true, 4, 2401);
    }

    private static bool Switches()
    {
        var selection = new SwitchSelection(2, 3);
        if (selection.SameHost(0) || selection.SameHost(1))
            return false;
        if (
            SwitchSelection.NoSwitcher(0, null)
            || SwitchSelection.NoSwitcher(2, "ForegroundStaging")
        )
            return false;
        return selection.SameHost(2)
            && SwitchSelection.NoSwitcher(3, null)
            && FixedTabs(SwitchEscape)
            && Returning();
    }

    private static bool Returning()
    {
        var cycle = FixtureGesture.Keyboard(SwitchReturn, 0)!;
        if (!FixedTabs(Switch) || !FixedTabs(SwitchTwice))
            return false;
        for (int n = 2; n < 16; n++)
            if (!cycle.AppendTab())
                return false;
        var expected = new[] { 0x12 }
            .Concat(Enumerable.Range(0, 16).SelectMany(_ => new[] { 9, -9 }))
            .Append(-0x12);
        return cycle.Switcher && !cycle.AppendTab() && cycle.Events.SequenceEqual(expected);
    }

    private static bool FixedTabs(FixtureAction action)
    {
        var gesture = FixtureGesture.Keyboard(action, 0)!;
        return gesture.Switcher && !gesture.AppendTab();
    }

    private static bool Slots()
    {
        (int Slot, bool Empty, bool Valid)[] cases =
        [
            (1, false, true),
            (10, true, true),
            (10, false, true),
            (9, true, false),
            (0, false, false),
            (11, false, false),
        ];
        return cases.All(c => new TaskbarNumber(c.Slot, c.Empty).Valid == c.Valid) && FreshNumber();
    }

    private static bool FreshNumber()
    {
        var app = new ShellFixture(Guid.Empty);
        var buttons = Enumerable
            .Range(0, 9)
            .Select(i => new NativeTaskbarPoint.Slot(i, i + 1, "Appid:" + i))
            .ToList();
        buttons[2] = new(2, 3, "Appid:" + app.AppId);
        var added = new NativeTaskbarPoint.Slot(9, 10, "Appid:other");
        bool Match(TaskbarNumber number, List<NativeTaskbarPoint.Slot> current) =>
            NativeTaskbarPoint.VerifyNumber(buttons, current, number, app) == null;
        return Match(new(3, false), buttons)
            && Match(new(10, true), buttons)
            && !Match(new(2, false), buttons)
            && !Match(new(10, true), [.. buttons, added])
            && !Match(new(3, false), [.. buttons.AsEnumerable().Reverse()]);
    }

    private static bool InputCommands()
    {
        (FixtureAction Action, string Command, DriverCommands.ActionInput? Expected)[] cases =
        [
            (Taskbar, "act-2", new(2, null)),
            (TaskbarEmpty, "act-10", new(10, null)),
            (TaskbarEmpty, "act-9", null),
            (TaskbarModifier, "act-11", null),
            (TaskbarClick, "act-2", null),
            (TaskbarClick, "act--25,50", new(0, new E2EWin32.Point(-25, 50))),
            (TaskbarClick, "act-1,2,3", null),
            (Taskbar, "act-10,25", null),
            (TaskbarClick, "act", null),
            (Maximize, "act-1", null),
            (Maximize, "act", new(0, null)),
        ];
        return cases.All(c => DriverCommands.ParseInput(c.Command, c.Action) == c.Expected);
    }

    private static ShellNode Node(
        (string Type, string? Class) kind,
        string? name = null,
        string? id = null,
        ShellNode[]? children = null
    ) =>
        new()
        {
            Type = kind.Type,
            Name = name,
            AutomationId = id,
            ClassName = kind.Class,
            Children = children,
            IsOffscreen = false,
            Width = 2,
            Height = 2,
            IsEnabled = true,
            IsInvokable = true,
        };

    private static bool Menu()
    {
        const string name = "aaascetest";
        var title = Node(("Text", null), name);
        var app = Node(("ListItem", null), name + ", App", name + ".app", children: [title]);
        return Categories() && Start(name, app, title) && Search(name, app, title);
    }

    private static bool Categories()
    {
        var other = Node(("Button", "Button"), "その他");
        var categories = Node(("List", null), id: "AppsList", children: [other]);
        return LaunchMenu.FindOther([categories, other]) == other
            && LaunchMenu.FindOther([other]) == null
            && LaunchMenu.FindOther([categories, other, other]) == null;
    }

    private static bool Start(string name, ShellNode app, ShellNode title)
    {
        var list = Node(("List", null), id: "AppsList", children: [app]);
        return ExpandedCategory(app, name)
            && LaunchMenu.FindStart([list, app], name) == app
            && LaunchMenu.FindStart([list, app], name + "2") == null
            && LaunchMenu.FindStart([app, title], name) == null
            && LaunchMenu.FindStart([list, app, app], name) == null;
    }

    private static bool ExpandedCategory(ShellNode app, string name)
    {
        var expanded = Node(("List", "ListView"), children: [app]);
        return LaunchMenu.FindStart([expanded, app], name) == null
            && LaunchMenu.FindStart([expanded, app], name, true) == app
            && LaunchMenu.FindStart([expanded, expanded, app], name, true) == null;
    }

    private static bool Search(string name, ShellNode app, ShellNode title)
    {
        var label = Node(("Text", null), "App");
        var web = Node(("ListItem", null), name + ", Web", name + ".url");
        var duplicate = Node(("Pane", null), id: app.AutomationId);
        return LaunchMenu.FindSearch([app, title, label], name) == app
            && LaunchMenu.FindSearch([web, title, label], name) == null
            && LaunchMenu.FindSearch([app, title, label, duplicate], name) == null;
    }

    private static bool Pin()
    {
        var pin = Node(("ListItem", null), "Pin to taskbar");
        var unpin = Node(("ListItem", null), "タスクバーからピン留めを外す");
        return TaskbarPin.MenuCommand([pin], true) == pin
            && TaskbarPin.MenuCommand([unpin], false) == unpin
            && TaskbarPin.MenuCommand([unpin], true) == null
            && TaskbarPin.MenuCommand([pin], false) == null;
    }

    private static bool Overlays()
    {
        var view = Node(("Pane", null), id: "TaskViewTimelineRoot");
        return OverlayKeys.Resolve([view], TaskView, 0) != null
            && OverlayKeys.Resolve([view, view], TaskView, 0) == null
            && OverlayKeys.Resolve([view], SnapLayout, 0) == null
            && LayoutTips();
    }

    private static bool LayoutTips()
    {
        var a = Node(("Text", null), "6");
        var b = Node(("Text", null), "4");
        ShellNode Popup(params ShellNode[] tips) =>
            Node(("Pane", "Xaml_WindowedPopupClass"), children: tips);
        return OverlayKeys.Resolve([Popup(a)], SelectLayout, 0) != null
            && OverlayKeys.Resolve([Popup(b)], SelectLayout, 1) != null
            && OverlayKeys.Resolve([Popup(b)], SelectLayout, 0) == null
            && OverlayKeys.Resolve([Popup(a, b)], SelectLayout, 0) == null
            && OverlayKeys.Resolve([Popup(a), Popup(a)], SelectLayout, 0) == null
            && OverlayKeys.Resolve([Popup(b)], SelectLayout, 2) == null;
    }
}
