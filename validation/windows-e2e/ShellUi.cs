using System.Windows.Automation;
using static E2EWin32;
using Point = E2EWin32.Point;

internal static class ShellUi
{
    internal static bool TaskbarButton(Point position, string appId) =>
        Read(() =>
        {
            var element = AutomationElement.FromPoint(
                new System.Windows.Point(position.X, position.Y)
            );
            for (int depth = 0; element is not null && depth < 4; depth++)
            {
                var current = element.Current;
                if (
                    current.AutomationId.Equals(
                        "Appid: " + appId,
                        StringComparison.OrdinalIgnoreCase
                    )
                    || current.AutomationId.Equals(
                        "Appid:" + appId,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                    return current.IsEnabled && !current.IsOffscreen;
                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
            return false;
        });

    internal static bool SelectedFixture(string title) =>
        Read(() =>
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
        });

    private static bool Read(Func<bool> inspect)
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
        return query.Wait(110) && query.Result;
    }
}
