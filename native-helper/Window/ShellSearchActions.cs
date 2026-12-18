using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;
using static ShortcutExpert.Detection.ShellAutomationTree;

namespace ShortcutExpert.Detection;

// Ask UIA to filter the document before reading any coordinates. In particular,
// unrelated text and layout nodes don't share the budget for finding results.
internal sealed class ShellSearchActions(nint client, nint walker)
{
    private const int HyperlinkType = 50005;
    private const int ActionLimit = 512;

    internal bool Read(Reference document, Reference results, ShellSearchRows scan)
    {
        var area = scan.AppArea();
        if (area.IsEmpty)
            return true;
        using var condition = ActionTypes();
        using var cache = RawActionCache();
        using var actions = FindActions(document, condition, cache);
        if (actions.Value == 0)
            return false;
        int count = Int(actions.Value, 3);
        if (count > ActionLimit)
            return false;
        for (int index = 0; index < count; index++)
        {
            using var element = ArrayElement(actions, index);
            if (element.Value == 0)
                return false;
            ReadAction(element.Value, results.Value, area, scan);
        }
        return true;
    }

    private void ReadAction(nint element, nint results, Rectangle area, ShellSearchRows scan)
    {
        var bounds = Bounds(element, CachedBounds);
        if (!area.IntersectsWith(bounds) || Int(element, CachedOffscreen) != 0)
            return;
        if (!Invokable(element) || IsScannedResult(element, results))
            return;
        var card = scan.CardButtons.Find(button =>
            bounds == button.Bounds && SameElement(client, element, button.Element.Value)
        );
        if (card is null)
            scan.Rows.Add(new(bounds, null));
        else
            KeepOutside(card, scan.Rows);
    }

    // The button can protrude from its owning row. Its excess cannot be clicked
    // as that card, but it can still consume a click meant for a nearby result.
    private static void KeepOutside(ShellSearchCardAction card, List<ShellSearchRow> rows)
    {
        var outer = card.Bounds;
        var inner = card.AcceptedBounds;
        Rectangle[] edges =
        [
            System.Drawing.Rectangle.FromLTRB(outer.Left, outer.Top, outer.Right, inner.Top),
            System.Drawing.Rectangle.FromLTRB(outer.Left, inner.Bottom, outer.Right, outer.Bottom),
            System.Drawing.Rectangle.FromLTRB(outer.Left, inner.Top, inner.Left, inner.Bottom),
            System.Drawing.Rectangle.FromLTRB(inner.Right, inner.Top, outer.Right, inner.Bottom),
        ];
        foreach (var edge in edges)
            if (edge.Width > 0 && edge.Height > 0)
                rows.Add(new(edge, null));
    }

    private bool IsScannedResult(nint element, nint results)
    {
        if (Type(element) != ListItemType || Text(element, 45) != "option")
            return false;
        return Ancestors(walker, element, 40)
            .Any(parent => Type(parent) == 50008 && SameElement(client, parent, results));
    }

    private Reference ActionTypes()
    {
        using var button = Condition(ButtonType);
        using var item = Condition(ListItemType);
        using var menu = Condition(MenuItemType);
        using var hyperlink = Condition(HyperlinkType);
        nint[] alternatives = [button.Value, item.Value, menu.Value, hyperlink.Value];
        Marshal.ThrowExceptionForHR(
            Method<OrConditions>(client, 30)(
                client,
                alternatives,
                alternatives.Length,
                out var condition
            )
        );
        return new(condition);
    }

    private Reference Condition(int controlType)
    {
        var value = new IntVariant { Type = 3, Value = controlType };
        Marshal.ThrowExceptionForHR(
            Method<PropertyCondition>(client, 23)(client, 30003, value, out var condition)
        );
        return new(condition);
    }

    private Reference RawActionCache()
    {
        Marshal.ThrowExceptionForHR(Method<ReadPointer>(client, 20)(client, out var request));
        var cache = new Reference(request);
        try
        {
            Marshal.ThrowExceptionForHR(Method<ReadPointer>(client, 17)(client, out var filter));
            using var raw = new Reference(filter);
            Marshal.ThrowExceptionForHR(Method<SetTreeFilter>(request, 9)(request, raw.Value));
            var add = Method<AddProperty>(request, 3);
            Marshal.ThrowExceptionForHR(add(request, 30001)); // BoundingRectangle
            Marshal.ThrowExceptionForHR(add(request, 30022)); // IsOffscreen
            return cache;
        }
        catch
        {
            cache.Dispose();
            throw;
        }
    }

    private static Reference FindActions(Reference document, Reference condition, Reference cache)
    {
        Marshal.ThrowExceptionForHR(
            Method<FindAll>(document.Value, 8)(
                document.Value,
                4,
                condition.Value,
                cache.Value,
                out var array
            )
        );
        return new(array);
    }

    private static Reference ArrayElement(Reference array, int index)
    {
        Marshal.ThrowExceptionForHR(
            Method<ReadIndex>(array.Value, 4)(array.Value, index, out var element)
        );
        return new(element);
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct IntVariant
    {
        [FieldOffset(0)]
        internal ushort Type;

        [FieldOffset(8)]
        internal int Value;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int PropertyCondition(
        nint client,
        int property,
        IntVariant value,
        out nint result
    );

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int OrConditions(
        nint client,
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] nint[] values,
        int count,
        out nint result
    );

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FindAll(
        nint document,
        int scope,
        nint condition,
        nint cache,
        out nint result
    );

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadPointer(nint instance, out nint value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetTreeFilter(nint instance, nint filter);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AddProperty(nint instance, int property);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadIndex(nint array, int index, out nint result);
}
