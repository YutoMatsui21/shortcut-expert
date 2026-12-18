using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal static class ShellAutomationTree
{
    internal const int ControlView = 14;
    internal const int RawView = 16;
    internal const int ButtonType = 50000;
    internal const int ListItemType = 50007;
    internal const int MenuItemType = 50011;

    internal static int Type(nint element) => Int(element, 21);

    internal static uint Owner(nint element) => (uint)Int(element, 20);

    internal static bool Enabled(nint element) => Int(element, 28) != 0;

    internal static bool Offscreen(nint element) => Int(element, 38) != 0;

    internal static string Id(nint element) => Text(element, 29);

    internal static string Label(nint element) => Text(element, 23);

    internal static string Class(nint element) => Text(element, 30);

    internal static Rectangle Rectangle(nint element) => Bounds(element, 43);

    internal static Reference AtPoint(nint client, Point point)
    {
        Marshal.ThrowExceptionForHR(Method<FromPoint>(client, 7)(client, point, out nint element));
        return new(element);
    }

    internal static Reference Walker(nint client, int view)
    {
        Marshal.ThrowExceptionForHR(Method<GetWalker>(client, view)(client, out nint walker));
        return new(walker);
    }

    internal static IEnumerable<nint> Ancestors(nint walker, nint hit, int limit)
    {
        // Keep the borrowed starting element alive while the caller visits the chain.
        yield return hit;
        if (limit > 1)
            foreach (var parent in Navigate(walker, hit, 3, 3, limit - 1))
                yield return parent;
    }

    internal static Reference Parent(nint walker, nint child) => new(Next(walker, child, 3));

    internal static bool SameElement(nint client, nint left, nint right)
    {
        if (left == right)
            return true;
        if (left == 0 || right == 0)
            return false;
        return Method<CompareElements>(client, 3)(client, left, right, out int same) >= 0
            && same != 0;
    }

    internal static IEnumerable<nint> Children(
        nint walker,
        nint parent,
        int limit = int.MaxValue
    ) => Navigate(walker, parent, 4, 6, limit);

    private static IEnumerable<nint> Navigate(
        nint walker,
        nint from,
        int first,
        int step,
        int limit
    )
    {
        nint current = Next(walker, from, first);
        try
        {
            for (int i = 0; current != 0 && i < limit; i++)
            {
                yield return current;
                nint next = Next(walker, current, step);
                Marshal.Release(current);
                current = next;
            }
        }
        finally
        {
            if (current != 0)
                Marshal.Release(current);
        }
    }

    private static nint Next(nint walker, nint from, int operation)
    {
        Marshal.ThrowExceptionForHR(Method<Walk>(walker, operation)(walker, from, out nint next));
        return next;
    }

    internal static bool Invokable(nint item)
    {
        int status = Method<Pattern>(item, 16)(item, 10000, out nint pattern);
        using var reference = new Reference(pattern);
        return status == 0 && pattern != 0;
    }

    internal static bool IsActionAt(nint element, Point point) =>
        Type(element) is ButtonType or ListItemType or MenuItemType
        && Enabled(element)
        && !Offscreen(element)
        && Rectangle(element).Contains(point.X, point.Y)
        && Invokable(element);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FromPoint(nint client, Point point, out nint element);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetWalker(nint client, out nint walker);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Walk(nint walker, nint element, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int CompareElements(nint client, nint left, nint right, out int same);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Pattern(nint element, int id, out nint pattern);
}
