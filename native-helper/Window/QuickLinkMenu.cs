using System.Runtime.InteropServices;
using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal static partial class QuickLinkMenu
{
    internal static ShellLaunchItem? Hit(
        nint root,
        uint process,
        Point point,
        Func<string, StandardApp?>? identify = null
    )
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
        return (identify ?? ShellLaunchCatalog.QuickLink)(label) is { } app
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
        const int capacity = 256;
        Span<char> text = stackalloc char[capacity];
        int length = GetMenuString(
            menu,
            (uint)index,
            MemoryMarshal.Cast<char, ushort>(text),
            text.Length,
            0x400
        );
        return length is > 0 and < capacity - 1
            ? new string(text[..length]).Split('\t')[0].Replace("&", "").Trim()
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

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMenuBarInfo(
        nint window,
        int part,
        int item,
        ref MenuBarInfo info
    );

    [LibraryImport("user32.dll")]
    private static partial int MenuItemFromPoint(nint window, nint menu, Point location);

    [LibraryImport("user32.dll")]
    private static partial uint GetMenuState(nint menu, uint item, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMenuItemRect(nint window, nint menu, uint item, out Rect rect);

    [LibraryImport("user32.dll")]
    private static partial int GetMenuItemCount(nint menu);

    [LibraryImport("user32.dll", EntryPoint = "GetMenuStringW")]
    private static partial int GetMenuString(
        nint menu,
        uint item,
        Span<ushort> text,
        int capacity,
        uint flags
    );
}
