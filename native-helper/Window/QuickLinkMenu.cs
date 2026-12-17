using System.Runtime.InteropServices;
using System.Text;
using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal static class QuickLinkMenu
{
    internal static ShellLaunchItem? Hit(nint root, uint process, Point point)
    {
        if (StandardAppWindow.WindowClass(root) != "#32768")
            return null;
        var info = new MenuBarInfo { Size = Marshal.SizeOf<MenuBarInfo>() };
        if (!GetMenuBarInfo(root, -4, 0, ref info) || info.Menu == 0) // OBJID_CLIENT
            return null;
        int index = MenuItemFromPoint(root, info.Menu, point);
        if (index < 0)
            return null;
        uint state = GetMenuState(info.Menu, (uint)index, 0x400);
        if (state == uint.MaxValue || (state & 0x813) != 0) // separator, popup, disabled or grayed
            return null;
        if (!GetMenuItemRect(root, info.Menu, (uint)index, out var bounds))
            return null;
        string label = Caption(info.Menu, index);
        if (label.Length == 0 || !Unique(info.Menu, label))
            return null;
        return ShellLaunchCatalog.QuickLink(label) is { } app
            ? new(
                root.ToInt64(),
                process,
                bounds.Left,
                bounds.Top,
                bounds.Right,
                bounds.Bottom,
                app,
                StandardAppLaunchRoute.StartContextClick,
                false
            )
            : null;
    }

    private static bool Unique(nint menu, string label)
    {
        int count = GetMenuItemCount(menu);
        return count is > 0 and <= 64
            && Enumerable.Range(0, count).Count(i => Caption(menu, i) == label) == 1;
    }

    private static string Caption(nint menu, int index)
    {
        var text = new StringBuilder(256);
        int length = GetMenuStringW(menu, (uint)index, text, text.Capacity, 0x400);
        return length is > 0 and < 255
            ? text.ToString().Split('\t')[0].Replace("&", "").Trim()
            : "";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MenuBarInfo
    {
        internal int Size;
        internal Rect Bounds;
        internal nint Menu,
            Window;
        internal int Focus;
    }

    [DllImport("user32.dll")]
    private static extern bool GetMenuBarInfo(
        nint window,
        int part,
        int item,
        ref MenuBarInfo info
    );

    [DllImport("user32.dll")]
    private static extern int MenuItemFromPoint(nint window, nint menu, Point location);

    [DllImport("user32.dll")]
    private static extern uint GetMenuState(nint menu, uint item, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMenuItemRect(nint window, nint menu, uint item, out Rect rect);

    [DllImport("user32.dll")]
    private static extern int GetMenuItemCount(nint menu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetMenuStringW(
        nint menu,
        uint item,
        StringBuilder text,
        int capacity,
        uint flags
    );
}
