using System.Windows.Automation;
using Microsoft.Win32;
using static E2EWin32;
using Point = E2EWin32.Point;

internal static class ShellUi
{
    private const int HookReadMs = 110;

    internal static string? HookProblem()
    {
        using var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        object? configured = desktop?.GetValue("LowLevelHooksTimeout");
        return configured is null || (int.TryParse(configured.ToString(), out int ms) && ms >= 300)
            ? null
            : "shell-uia-hook-budget-unavailable";
    }

    internal static string? TaskbarPreflightProblem(Point position, string appId) =>
        HookProblem() ?? TaskbarProblem(FindWindowW("Shell_TrayWnd", null), position, appId, true);

    internal static string? TaskbarProblem(
        nint bar,
        Point position,
        string appId,
        bool preflight = false
    ) =>
        Read(
            () => InspectTaskbarButton(bar, position, appId),
            preflight ? 1500 : HookReadMs,
            "taskbar-uia-read-unconfirmed"
        );

    private static string? InspectTaskbarButton(nint bar, Point position, string appId)
    {
        var root = AutomationElement.FromHandle(bar);
        var elements = root.FindAll(
            TreeScope.Descendants,
            new OrCondition(TaskbarId("Appid:" + appId), TaskbarId("Appid: " + appId))
        );
        if (elements.Count != 1)
            return "taskbar-fixture-button-not-unique";
        var item = elements[0].Current;
        if (!item.IsEnabled || item.IsOffscreen)
            return "taskbar-fixture-button-unavailable";
        if (!item.BoundingRectangle.Contains(position.X, position.Y))
            return "taskbar-point-outside-fixture-button";
        return InspectTaskbarPoint(position, elements[0], root);
    }

    private static string? InspectTaskbarPoint(
        Point position,
        AutomationElement expected,
        AutomationElement root
    )
    {
        var hit = AutomationElement.FromPoint(new System.Windows.Point(position.X, position.Y));
        if (hit is not null && System.Windows.Automation.Automation.Compare(hit, root))
            return "taskbar-point-resolved-to-root";
        for (int depth = 0; hit is not null && depth < 4; depth++)
        {
            if (System.Windows.Automation.Automation.Compare(hit, expected))
                return null;
            hit = TreeWalker.ControlViewWalker.GetParent(hit);
        }
        return "taskbar-point-did-not-resolve-to-fixture-button";
    }

    private static PropertyCondition TaskbarId(string id) =>
        new(AutomationElement.AutomationIdProperty, id, PropertyConditionFlags.IgnoreCase);

    internal static string? SwitchSelectionProblem(string title) =>
        Read(() => InspectSwitchSelection(title), HookReadMs, "switch-selection-uia-unconfirmed");

    private static string? InspectSwitchSelection(string title)
    {
        nint window = GetForegroundWindow();
        if (ShellSwitcher(window) is null or "ForegroundStaging")
            return "switch-selection-surface-not-ready";
        var root = AutomationElement.FromHandle(window);
        var selected = new PropertyCondition(SelectionItemPattern.IsSelectedProperty, true);
        var items = root.FindAll(TreeScope.Descendants, selected);
        if (items.Count != 1)
            return "switch-selection-not-unique";
        if (!MatchesSelection(items[0], title))
            return "switch-selection-not-fixture";
        return GetForegroundWindow() == window ? null : "switch-selection-surface-changed";
    }

    private static bool MatchesSelection(AutomationElement item, string title)
    {
        var name = new PropertyCondition(AutomationElement.NameProperty, title);
        return !item.Current.IsOffscreen
            && (
                item.Current.Name == title
                || item.FindFirst(TreeScope.Descendants, name) is not null
            );
    }

    private static T Read<T>(Func<T> inspect, int timeout, T unavailable)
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
                return unavailable;
            }
        });
        return query.Wait(timeout) ? query.Result : unavailable;
    }
}
