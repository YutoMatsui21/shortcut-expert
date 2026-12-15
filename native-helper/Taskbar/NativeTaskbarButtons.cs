using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;
using Rect = System.Windows.Rect;

namespace ShortcutExpert.Detection;

internal static partial class NativeTaskbarButtons
{
    internal static Rect Bounds(nint element, bool cached)
    {
        // Get(Cached|Current)PropertyValueEx preserves the provider's doubles.
        // The dedicated bounding-rectangle getters return an integer Win32 RECT.
        const ushort arrayOfDoubles = 0x2005;
        nint variant = Marshal.AllocCoTaskMem(24);
        try
        {
            Marshal.WriteInt16(variant, 0);
            Marshal.ThrowExceptionForHR(
                Method<ReadProperty>(element, cached ? 13 : 11)(element, 30001, 1, variant)
            );
            if ((ushort)Marshal.ReadInt16(variant) != arrayOfDoubles)
                return Rect.Empty;
            return ReadBounds(Marshal.GetObjectForNativeVariant(variant) as double[]);
        }
        finally
        {
            try
            {
                Marshal.ThrowExceptionForHR(VariantClear(variant));
            }
            finally
            {
                Marshal.FreeCoTaskMem(variant);
            }
        }
    }

    private static Rect ReadBounds(double[]? values)
    {
        if (values is not [var x, var y, var width, var height] || !values.All(double.IsFinite))
            return Rect.Empty;
        if (width <= 0 || height <= 0)
            return Rect.Empty;
        return new(x, y, width, height);
    }

    internal static IEnumerable<nint> Find(nint client, nint root)
    {
        using var cache = ButtonCache(client);
        using var condition = ButtonCondition(client);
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

    private static Reference ButtonCondition(nint client)
    {
        // CreatePropertyCondition(ControlTypeProperty, UIA_ButtonControlTypeId).
        Marshal.ThrowExceptionForHR(
            Method<PropertyCondition>(client, 23)(
                client,
                30003,
                new IntegerVariant(50000),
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

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadProperty(nint element, int id, int ignoreDefault, nint variant);

    [LibraryImport("oleaut32.dll")]
    private static partial int VariantClear(nint variant);
}
