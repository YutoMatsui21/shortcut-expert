using System.Windows.Automation;
using static NativeMethods;

namespace ShortcutExpert.Detection;

// The UIA worker reads geometry and button ordering without changing shell state.
internal static class TaskbarInspection
{
    internal static TaskbarSnapshot Read()
    {
        nint bar = FindWindowW("Shell_TrayWnd", null);
        if (!IsVisibleTaskbar(bar))
            return TaskbarSnapshot.Unknown;
        var root = AutomationElement.FromHandle(bar);
        var bounds = root.Current.BoundingRectangle;
        if (!ValidTaskbarBounds(bar, bounds))
            return TaskbarSnapshot.Unknown;
        var buttons = root.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)
        );
        return Snapshot(bar, bounds, ReadItems(buttons, bounds));
    }

    private static bool IsVisibleTaskbar(nint bar) => bar != 0 && IsWindowVisible(bar);

    private static TaskbarSnapshot Snapshot(
        nint bar,
        System.Windows.Rect bounds,
        List<TaskbarItem>? items
    )
    {
        if (items is not { Count: > 0 })
            return TaskbarSnapshot.Unknown;
        items.Sort((a, b) => a.X.CompareTo(b.X));
        return HasOverlap(items)
            ? TaskbarSnapshot.Unknown
            : new(
                null,
                bar.ToInt64(),
                bounds.X,
                bounds.Y,
                bounds.Width,
                bounds.Height,
                items.ToArray()
            );
    }

    // RTL and vertical layouts have no verified slot ordering.
    private static bool ValidTaskbarBounds(nint bar, System.Windows.Rect bounds) =>
        !bounds.IsEmpty
        && !(bounds.Width <= bounds.Height)
        && (GetWindowStyle(bar, -20).ToInt64() & 0x00400000) == 0;

    private static List<TaskbarItem>? ReadItems(
        AutomationElementCollection buttons,
        System.Windows.Rect bounds
    )
    {
        var items = new List<TaskbarItem>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (AutomationElement button in buttons)
        {
            var item = ReadItem(button.Current, bounds);
            if (!item.Valid)
                return null;
            if (item.Value is not { } value)
                continue;
            if (!TryAddItem(items, ids, value))
                return null;
        }
        return items;
    }

    private static bool TryAddItem(List<TaskbarItem> items, HashSet<string> ids, TaskbarItem item)
    {
        if (!ids.Add(item.Id) || items.Count >= 256)
            return false;
        items.Add(item);
        return true;
    }

    private static (bool Valid, TaskbarItem? Value) ReadItem(
        AutomationElement.AutomationElementInformation current,
        System.Windows.Rect bounds
    )
    {
        string id = current.AutomationId,
            cls = current.ClassName;
        if (VisibleOverflow(current, id))
            return (false, null);
        bool appId = id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase);
        bool appClass = cls.Contains("TaskListButton", StringComparison.OrdinalIgnoreCase);
        if ((appId, appClass) is (false, false))
            return (true, null);
        var rect = current.BoundingRectangle;
        if ((appId, appClass) is not (true, true))
            return (false, null);
        return UsableItem(current, rect, bounds)
            ? (true, new(id, rect.X, rect.Y, rect.Width, rect.Height))
            : (false, null);
    }

    private static bool VisibleOverflow(
        AutomationElement.AutomationElementInformation current,
        string id
    ) => id.Contains("Overflow", StringComparison.OrdinalIgnoreCase) && !current.IsOffscreen;

    private static bool UsableItem(
        AutomationElement.AutomationElementInformation current,
        System.Windows.Rect rect,
        System.Windows.Rect bounds
    ) => !current.IsOffscreen && current.IsEnabled && ValidItemBounds(rect, bounds);

    private static bool ValidItemBounds(System.Windows.Rect rect, System.Windows.Rect bounds) =>
        !rect.IsEmpty && HasArea(rect) && bounds.Contains(rect);

    private static bool HasArea(System.Windows.Rect rect) => !(rect.Width <= 0 || rect.Height <= 0);

    private static bool HasOverlap(List<TaskbarItem> items)
    {
        for (int i = 1; i < items.Count; i++)
            if (items[i - 1].X + items[i - 1].W > items[i].X)
                return true;
        return false;
    }
}
