using static FixtureAction;

// Offline controls for Shell selection. No windows, COM clients or input.
internal static class ShellSelectionTests
{
    internal static bool Verify() => Menu() && Pin() && Overlays();

    private static ShellNode Node(
        string type,
        string? name = null,
        string? id = null,
        string? cls = null,
        ShellNode[]? children = null
    ) =>
        new()
        {
            Type = type,
            Name = name,
            AutomationId = id,
            ClassName = cls,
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
        var title = Node("Text", name);
        var app = Node("ListItem", name + ", App", name + ".app", children: [title]);
        var list = Node("List", id: "AppsList", children: [app]);
        var label = Node("Text", "App");
        var web = Node("ListItem", name + ", Web", name + ".url");
        var other = Node("Button", "その他", cls: "Button");
        var expanded = Node("List", cls: "ListView", children: [app]);
        var categories = Node("List", id: "AppsList", children: [other]);
        return LaunchMenu.FindOther([categories, other]) == other
            && LaunchMenu.FindOther([other]) == null
            && LaunchMenu.FindOther([categories, other, other]) == null
            && LaunchMenu.FindStart([expanded, app], name) == null
            && LaunchMenu.FindStart([expanded, app], name, true) == app
            && LaunchMenu.FindStart([expanded, expanded, app], name, true) == null
            && LaunchMenu.FindStart([list, app], name) == app
            && LaunchMenu.FindStart([list, app], name + "2") == null
            && LaunchMenu.FindStart([app, title], name) == null
            && LaunchMenu.FindStart([list, app, app], name) == null
            && LaunchMenu.FindSearch([app, title, label], name) == app
            && LaunchMenu.FindSearch([web, title, label], name) == null
            && LaunchMenu.FindSearch([app, title, label, Node("Pane", id: app.AutomationId)], name)
                == null;
    }

    private static bool Pin()
    {
        var pin = Node("ListItem", "Pin to taskbar");
        var unpin = Node("ListItem", "タスクバーからピン留めを外す");
        return TaskbarPin.MenuCommand([pin], true) == pin
            && TaskbarPin.MenuCommand([unpin], false) == unpin
            && TaskbarPin.MenuCommand([unpin], true) == null
            && TaskbarPin.MenuCommand([pin], false) == null;
    }

    private static bool Overlays()
    {
        var view = Node("Pane", id: "TaskViewTimelineRoot");
        var a = Node("Text", "6");
        var b = Node("Text", "4");
        ShellNode Popup(params ShellNode[] tips) =>
            Node("Pane", cls: "Xaml_WindowedPopupClass", children: tips);
        return OverlayKeys.Resolve([view], TaskView, 0) != null
            && OverlayKeys.Resolve([view, view], TaskView, 0) == null
            && OverlayKeys.Resolve([view], SnapLayout, 0) == null
            && OverlayKeys.Resolve([Popup(a)], SelectLayout, 0) != null
            && OverlayKeys.Resolve([Popup(b)], SelectLayout, 1) != null
            && OverlayKeys.Resolve([Popup(b)], SelectLayout, 0) == null
            && OverlayKeys.Resolve([Popup(a, b)], SelectLayout, 0) == null;
    }
}
