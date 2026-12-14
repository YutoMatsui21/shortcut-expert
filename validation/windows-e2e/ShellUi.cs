using System.Windows.Automation;
using Microsoft.Win32;
using static E2EWin32;
using Point = E2EWin32.Point;

internal static class ShellUi
{
    private const int HookReadMs = 110;

    internal static bool HookCanWait()
    {
        using var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        object? configured = desktop?.GetValue("LowLevelHooksTimeout");
        return configured is null || (int.TryParse(configured.ToString(), out int ms) && ms >= 300);
    }

    internal static bool TaskbarButton(
        nint bar,
        Point position,
        string appId,
        bool preflight = false
    ) => Read(() => MatchesTaskbarButton(bar, position, appId), preflight ? 1500 : HookReadMs);

    private static bool MatchesTaskbarButton(nint bar, Point position, string appId)
    {
        var root = AutomationElement.FromHandle(bar);
        var elements = root.FindAll(
            TreeScope.Descendants,
            new OrCondition(TaskbarId("Appid:" + appId), TaskbarId("Appid: " + appId))
        );
        if (elements.Count != 1)
            return false;
        var item = elements[0].Current;
        if (!item.IsEnabled || item.IsOffscreen)
            return false;
        if (!item.BoundingRectangle.Contains(position.X, position.Y))
            return false;
        return HitsElement(position, elements[0]);
    }

    private static bool HitsElement(Point position, AutomationElement expected)
    {
        var hit = AutomationElement.FromPoint(new System.Windows.Point(position.X, position.Y));
        for (int depth = 0; hit is not null && depth < 4; depth++)
        {
            if (System.Windows.Automation.Automation.Compare(hit, expected))
                return true;
            hit = TreeWalker.ControlViewWalker.GetParent(hit);
        }
        return false;
    }

    private static PropertyCondition TaskbarId(string id) =>
        new(AutomationElement.AutomationIdProperty, id, PropertyConditionFlags.IgnoreCase);

    internal static bool SelectedFixture(string title) =>
        Read(
            () =>
            {
                nint window = GetForegroundWindow();
                if (ShellSwitcher(window) is null or "ForegroundStaging")
                    return false;
                var root = AutomationElement.FromHandle(window);
                var selected = new PropertyCondition(SelectionItemPattern.IsSelectedProperty, true);
                var items = root.FindAll(TreeScope.Descendants, selected);
                if (items.Count != 1)
                    return false;
                var item = items[0];
                var name = new PropertyCondition(AutomationElement.NameProperty, title);
                return !item.Current.IsOffscreen
                    && (
                        item.Current.Name == title
                        || item.FindFirst(TreeScope.Descendants, name) is not null
                    )
                    && GetForegroundWindow() == window;
            },
            HookReadMs
        );

    private static bool Read(Func<bool> inspect, int timeout)
    {
        // Never wait on an unresponsive Shell provider on the low-level hook thread.
        var query = Task.Run(() =>
        {
            try
            {
                return inspect();
            }
            catch (Exception)
            {
                return false;
            }
        });
        return query.Wait(timeout) && query.Result;
    }
}
