using System.Runtime.InteropServices;
using Rect = E2EWin32.Rect;

internal sealed partial class NativeTaskbarPoint
{
    private nint FindUniqueButton(nint tray, string appId)
    {
        Marshal.ThrowExceptionForHR(
            Method<ElementFromHandle>(client, 6)(client, tray, out nint root)
        );
        using var source = new ComReference(root);
        using var compact = IdCondition("Appid:" + appId);
        using var spaced = IdCondition("Appid: " + appId);
        Marshal.ThrowExceptionForHR(
            Method<JoinConditions>(client, 28)(
                client,
                compact.Value,
                spaced.Value,
                out nint condition
            )
        );
        using var criteria = new ComReference(condition);
        Marshal.ThrowExceptionForHR(Method<FindAll>(root, 6)(root, 4, condition, out nint array));
        using var matches = new ComReference(array);
        Marshal.ThrowExceptionForHR(Method<ReadBool>(array, 3)(array, out int count));
        if (count != 1)
            return 0;
        Marshal.ThrowExceptionForHR(Method<ArrayElement>(array, 4)(array, 0, out nint element));
        return element;
    }

    private ComReference IdCondition(string id)
    {
        nint bstr = Marshal.StringToBSTR(id);
        try
        {
            NativeVariant value = new() { Type = 8, Bstr = bstr }; // VT_BSTR
            // CreatePropertyConditionEx, AutomationIdProperty, IgnoreCase.
            Marshal.ThrowExceptionForHR(
                Method<IdPropertyCondition>(client, 24)(client, 30011, value, 1, out nint condition)
            );
            return new(condition);
        }
        finally
        {
            Marshal.FreeBSTR(bstr);
        }
    }

    private static Rect Bounds(nint element, int slot)
    {
        Marshal.ThrowExceptionForHR(Method<ReadBounds>(element, slot)(element, out Rect rect));
        return rect;
    }

    private readonly record struct ComReference(nint Value) : IDisposable
    {
        public void Dispose()
        {
            if (Value != 0)
                Marshal.Release(Value);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ElementFromHandle(nint automation, nint window, out nint element);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int CreateCondition(nint automation, out nint condition);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FindAll(nint element, int scope, nint condition, out nint array);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ArrayElement(nint array, int index, out nint element);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadBounds(nint element, out Rect rect);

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
