using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;

namespace ShortcutExpert.Detection;

internal static partial class NativeTaskbarButtons
{
    internal static IEnumerable<nint> Find(nint client, nint root, int controlType = 50000)
    {
        using var cache = ButtonCache(client);
        using var condition = ControlTypeCondition(client, controlType);
        // IUIAutomationElement::FindAllBuildCache (TreeScope_Descendants).
        Marshal.ThrowExceptionForHR(
            Method<FindAll>(root, 8)(root, 4, condition.Value, cache.Value, out nint elements)
        );
        using var array = new Reference(elements);
        int count = Int(elements, 3);
        for (int index = 0; index < count; index++)
        {
            Marshal.ThrowExceptionForHR(
                Method<ArrayItem>(elements, 4)(elements, index, out nint element)
            );
            using var item = new Reference(element);
            yield return item.Value;
        }
    }

    private static Reference ControlTypeCondition(nint client, int controlType)
    {
        // CreatePropertyCondition(ControlTypeProperty, UIA_ButtonControlTypeId).
        Marshal.ThrowExceptionForHR(
            Method<PropertyCondition>(client, 23)(
                client,
                30003,
                new IntegerVariant(controlType),
                out nint condition
            )
        );
        return new(condition);
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private readonly struct IntegerVariant(int integer)
    {
        [FieldOffset(0)]
        private readonly ushort type = 3; // VT_I4

        [FieldOffset(8)]
        private readonly int value = integer;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int PropertyCondition(
        nint client,
        int property,
        IntegerVariant value,
        out nint condition
    );

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FindAll(
        nint root,
        int scope,
        nint condition,
        nint cache,
        out nint elements
    );

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ArrayItem(nint array, int index, out nint element);
}
