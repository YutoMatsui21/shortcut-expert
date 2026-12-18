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

    internal bool Read(
        Reference document,
        Reference results,
        Rectangle area,
        List<ShellSearchRow> rows
    )
    {
        if (area.IsEmpty)
            return true;
        using var condition = ActionTypes();
        using var actions = FindActions(document, condition);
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
            if (Blocker(element.Value, results.Value, area) is { } blocker)
                rows.Add(blocker);
        }
        return true;
    }

    private ShellSearchRow? Blocker(nint element, nint results, Rectangle area)
    {
        var bounds = Rectangle(element);
        if (!area.IntersectsWith(bounds) || Offscreen(element))
            return null;
        if (!Invokable(element) || IsScannedResult(element, results))
            return null;
        return new(bounds, null);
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

    private static Reference FindActions(Reference document, Reference condition)
    {
        Marshal.ThrowExceptionForHR(
            Method<FindAll>(document.Value, 6)(document.Value, 4, condition.Value, out var array)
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
    private delegate int FindAll(nint document, int scope, nint condition, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadIndex(nint array, int index, out nint result);
}
