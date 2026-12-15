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

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadProperty(nint element, int id, int ignoreDefault, nint variant);

    [LibraryImport("oleaut32.dll")]
    private static partial int VariantClear(nint variant);
}
