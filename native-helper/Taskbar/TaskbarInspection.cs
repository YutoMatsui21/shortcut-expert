using System.Runtime.InteropServices;
using static NativeMethods;
using static ShortcutExpert.Detection.NativeUia;
using Rect = System.Windows.Rect;

namespace ShortcutExpert.Detection;

// The UIA worker reads geometry and button ordering without changing shell state.
internal static class TaskbarInspection
{
    internal static TaskbarSnapshot Read(nint client)
    {
        nint bar = FindWindowW("Shell_TrayWnd", null);
        if (!IsVisibleTaskbar(bar))
            return TaskbarSnapshot.Unknown;
        using var root = FromWindow(client, bar);
        var bounds = NativeTaskbarButtons.Bounds(root.Value, cached: false);
        if (!ValidTaskbarBounds(bar, bounds))
            return TaskbarSnapshot.Unknown;
        var buttons = NativeTaskbarButtons.Find(client, root.Value);
        var openers = new List<TaskbarItem>();
        var items = ReadItems(buttons, bounds, openers);
        return Snapshot(bar, bounds, items) with { MenuOpeners = openers.ToArray() };
    }

    private static bool IsVisibleTaskbar(nint bar) => bar != 0 && IsWindowVisible(bar);

    private static TaskbarSnapshot Snapshot(nint bar, Rect bounds, List<TaskbarItem>? items)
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
    private static bool ValidTaskbarBounds(nint bar, Rect bounds) =>
        !bounds.IsEmpty
        && bounds.Width > bounds.Height
        && (GetWindowStyle(bar, -20).ToInt64() & 0x00400000) == 0;

    private static List<TaskbarItem>? ReadItems(
        IEnumerable<nint> buttons,
        Rect bounds,
        List<TaskbarItem> openers
    )
    {
        var items = new List<TaskbarItem>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (nint button in buttons)
        {
            var item = ReadItem(button, bounds);
            if (!item.Valid)
                return null;
            if (item.Value is { } value && !TryAddItem(items, ids, value))
                return null;
            if (item.Value is null && ReadMenuOpener(button, bounds) is { } opener)
                openers.Add(opener);
        }
        return items;
    }

    private static TaskbarItem? ReadMenuOpener(nint element, Rect bounds)
    {
        string id = Text(element, CachedId);
        if (
            id is not ("StartButton" or "SearchButton")
            || Text(element, CachedClass) != "ToggleButton"
        )
            return null;
        if (Int(element, CachedOffscreen) != 0 || Int(element, CachedEnabled) == 0)
            return null;
        try
        {
            var rect = NativeTaskbarButtons.Bounds(element, cached: true);
            return InsideTaskbar(rect, bounds)
                ? new(id, rect.X, rect.Y, rect.Width, rect.Height)
                : null;
        }
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            return null;
        }
    }

    private static bool TryAddItem(List<TaskbarItem> items, HashSet<string> ids, TaskbarItem item)
    {
        if (!ids.Add(item.Id) || items.Count >= 256)
            return false;
        items.Add(item);
        return true;
    }

    private static (bool Valid, TaskbarItem? Value) ReadItem(nint element, Rect bounds)
    {
        string id = Text(element, CachedId),
            cls = Text(element, CachedClass);
        bool offscreen = Int(element, CachedOffscreen) != 0;
        if (id.Contains("Overflow", StringComparison.OrdinalIgnoreCase) && !offscreen)
            return (false, null);
        bool appId = id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase);
        bool appClass = cls.Contains("TaskListButton", StringComparison.OrdinalIgnoreCase);
        if ((appId, appClass) is (false, false))
            return (true, null);
        if ((appId, appClass) is not (true, true))
            return (false, null);
        var rect = NativeTaskbarButtons.Bounds(element, cached: true);
        bool enabled = Int(element, CachedEnabled) != 0;
        return !offscreen && enabled && InsideTaskbar(rect, bounds)
            ? (true, new(id, rect.X, rect.Y, rect.Width, rect.Height))
            : (false, null);
    }

    private static bool InsideTaskbar(Rect rect, Rect bounds) =>
        !rect.IsEmpty && bounds.Contains(rect);

    private static bool HasOverlap(List<TaskbarItem> items)
    {
        for (int i = 1; i < items.Count; i++)
            if (items[i - 1].X + items[i - 1].W > items[i].X)
                return true;
        return false;
    }
}
