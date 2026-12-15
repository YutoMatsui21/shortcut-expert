using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;

internal sealed partial class NativeTaskbarPoint
{
    private nint FindUniqueButton(nint tray, string appId)
    {
        using var source = FromWindow(Client, tray);
        nint root = source.Value;
        using var compact = IdCondition("Appid:" + appId);
        using var spaced = IdCondition("Appid: " + appId);
        Marshal.ThrowExceptionForHR(
            Method<JoinConditions>(Client, 28)(
                Client,
                compact.Value,
                spaced.Value,
                out nint condition
            )
        );
        using var criteria = new Reference(condition);
        Marshal.ThrowExceptionForHR(Method<FindAll>(root, 6)(root, 4, condition, out nint array));
        using var matches = new Reference(array);
        if (Int(array, 3) != 1)
            return 0;
        Marshal.ThrowExceptionForHR(Method<ArrayElement>(array, 4)(array, 0, out nint element));
        return element;
    }

    private Reference IdCondition(string id)
    {
        nint bstr = Marshal.StringToBSTR(id);
        try
        {
            NativeVariant value = new() { Type = 8, Bstr = bstr }; // VT_BSTR
            // CreatePropertyConditionEx, AutomationIdProperty, IgnoreCase.
            Marshal.ThrowExceptionForHR(
                Method<IdPropertyCondition>(Client, 24)(Client, 30011, value, 1, out nint condition)
            );
            return new(condition);
        }
        finally
        {
            Marshal.FreeBSTR(bstr);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FindAll(nint element, int scope, nint condition, out nint array);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ArrayElement(nint array, int index, out nint element);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int IdPropertyCondition(
        nint instance,
        int property,
        NativeVariant value,
        int flags,
        out nint condition
    );

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int JoinConditions(nint instance, nint left, nint right, out nint condition);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct NativeVariant
    {
        [FieldOffset(0)]
        internal ushort Type;

        [FieldOffset(8)]
        internal nint Bstr;
    }
}
