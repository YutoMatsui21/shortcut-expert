using static E2EWin32;

internal sealed partial class ChromeFixture
{
    private readonly ShellControls controls = new(cli);
    private int expectedTab;
    private int beforeCount,
        afterCount;
    private bool selectionChanged;
    private bool IsTabTrial => Route is "chrome-tab" or "chrome-tab-close";
    private bool Maximize => Route == "chrome-max";
    private bool StartsMaximized => Route == "chrome-min-max";
    internal nint Recipient => IsTabTrial ? 0 : Window;

    internal string Stage { get; private set; } = "browser-launch";

    internal string Prepare(Target anchor, ForegroundSnapshot original)
    {
        if (!Neutral() || InputDesktopName() != "Default")
            return "input-not-neutral-or-interrupted";
        Stage = "browser-not-visible";
        if (!Discover())
            return "target-not-foreground";
        if (IsIconic(Window) || IsZoomed(Window) != StartsMaximized)
            return "browser-unexpected-state";
        var current = GetForegroundWindow();
        if (current == Window && IsTabTrial)
            return Stage = "target-ready";
        if (current != Window && current != anchor.Handle && !original.IsForeground)
            return "browser-foreground-changed";
        // On consecutive runs Windows may keep the standby window in front.
        // Acquire our own source first before transferring to the child job.
        Stage = "browser-anchor";
        var preparation = anchor.Prepare();
        if (!IsTabTrial || preparation != "target-ready")
            return Stage = preparation;
        Stage = "browser-transfer";
        if (!SetForegroundWindow(Window) && GetForegroundWindow() == anchor.Handle && Neutral())
            Target.ActivateWithThread(Window, Window);
        return GetForegroundWindow() == Window ? Stage = "target-ready" : "target-not-foreground";
    }

    internal nint Source(nint anchor) => IsTabTrial ? Window : anchor;

    internal string? Plan(nint anchor, out FixtureGesture? gesture)
    {
        gesture = null;
        if (!Ready(anchor))
            return "browser-target-changed";
        ShellNode? item;
        try
        {
            item = Task.Run(ResolveButton).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return "browser-control-unconfirmed";
        }
        if (
            !Ready(anchor)
            || item?.InWindow(Window) != true
            || !item.IsEnabled
            || !Matches(item.Center)
        )
            return "browser-hit-unconfirmed";
        string command = $"click --at {item.Center.X},{item.Center.Y}";
        gesture = new(command, [0x201, 0x202], item.Center)
        {
            PointerWindow = Window,
            Browser = this,
        };
        return null;
    }

    internal bool Matches(E2EWin32.Point point)
    {
        if (!OwnsWindow || IsIconic(Window) || IsZoomed(Window) != StartsMaximized)
            return false;
        if (IsTabTrial)
            return GetForegroundWindow() == Window;
        var pos = (point.X & 65535) | (point.Y << 16);
        return SendMessageTimeoutW(Window, 0x84, 0, pos, 2, 75, out nint result) != 0
            && result == (Maximize ? 9 : 8);
    }

    private bool Ready(nint anchor) =>
        OwnsWindow
        && Neutral()
        && InputDesktopName() == "Default"
        && GetForegroundWindow() == Source(anchor);

    private async Task<ShellNode?> ResolveButton()
    {
        var nodes = await controls.Read(Window);
        if (!IsTabTrial)
            return nodes.SingleOrDefault(n =>
                n.InWindow(Window)
                && n.Type == "Button"
                && (Maximize ? n.Name is "Maximize" or "最大化" : n.Name is "Minimize" or "最小化")
            );

        var tabs = await ReadTabs(nodes);
        beforeCount = tabs.Length;
        if (tabs is not [var first, var second] || first.Selected == second.Selected)
            return null;
        if (Route == "chrome-tab-close")
        {
            var selected = first.Selected ? first : second;
            return selected
                .Item.Tree()
                .SingleOrDefault(n => n.Type == "Button" && n.ClassName == "TabCloseButton");
        }
        expectedTab = first.Selected ? 1 : 0;
        return tabs[expectedTab].Item;
    }

    private async Task<(ShellNode Item, bool Selected)[]> ReadTabs(ShellNode[] nodes)
    {
        var tabs = nodes
            .Where(n => n.Type == "TabItem" && n.ClassName == "Tab")
            .OrderBy(n => n.X)
            .ToArray();
        if (
            tabs.Length is < 1 or > 2
            || tabs.Any(t =>
                !t.IsEnabled || !t.InWindow(Window) || string.IsNullOrWhiteSpace(t.Selector)
            )
            || tabs.Select(t => t.Selector).Distinct().Count() != tabs.Length
        )
            return [];
        // Both blank tabs have the same AutomationId. Use a fresh CLI selector
        // for each TabItem and compare by tab position in the same window.
        var states = new List<(ShellNode, bool)>();
        foreach (var item in tabs)
            states.Add((item, await controls.Selected(Window, item.Selector!)));
        return states.ToArray();
    }

    internal object Measure(nint anchor)
    {
        bool matched =
            OwnsWindow
            && (
                IsTabTrial ? TabResult()
                : Maximize ? GetForegroundWindow() == Window && IsZoomed(Window)
                : IsIconic(Window) && GetForegroundWindow() == anchor
            );
        return new
        {
            matched,
            beforeCount,
            afterCount,
            selectionChanged,
        };
    }

    private bool TabResult()
    {
        if (!Ready(0) || beforeCount != 2)
            return false;
        try
        {
            var tabs = Task.Run(async () => await ReadTabs(await controls.Read(Window)))
                .GetAwaiter()
                .GetResult();
            afterCount = tabs.Length;
            if (!Ready(0))
                return false;
            if (Route == "chrome-tab-close")
                return tabs is [var last] && last.Selected;
            selectionChanged =
                tabs.Length == 2 && tabs[expectedTab].Selected && !tabs[1 - expectedTab].Selected;
            return selectionChanged;
        }
        catch (Exception)
        {
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessageTimeoutW(
        nint window,
        uint message,
        nint wParam,
        nint lParam,
        uint flags,
        uint timeout,
        out nint result
    );
}
