using System.Runtime.InteropServices;

namespace ShortcutExpert.Detection;

// The taskbar workers use UIAutomationCore directly to avoid the WPF client proxy.
internal static partial class NativeUia
{
    internal const int CachedEnabled = 60;
    internal const int CachedId = 61;
    internal const int CachedClass = 62;
    internal const int CachedOffscreen = 70;
    internal const int CachedBounds = 75;

    private static readonly Guid AutomationClass = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    private static readonly Guid Automation8Class = new("E22AD333-B25F-460C-83D0-0581107395C9");
    private static readonly Guid AutomationInterface = new("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE");

    internal static Reference Connect(bool useAutomation8 = false)
    {
        Marshal.ThrowExceptionForHR(
            CoCreateInstance(
                useAutomation8 ? Automation8Class : AutomationClass,
                0,
                1,
                AutomationInterface,
                out nint client
            )
        );
        return new(client);
    }

    internal static Reference FromWindow(nint client, nint hwnd)
    {
        Marshal.ThrowExceptionForHR(Method<FromHandle>(client, 6)(client, hwnd, out nint value));
        return new(value);
    }

    internal static Reference ButtonCache(nint client)
    {
        Marshal.ThrowExceptionForHR(Method<Create>(client, 20)(client, out nint cache));
        var reference = new Reference(cache);
        try
        {
            var add = Method<AddProperty>(cache, 3);
            // BoundingRectangle, IsEnabled, AutomationId, ClassName, IsOffscreen.
            foreach (int property in new[] { 30001, 30010, 30011, 30012, 30022 })
                Marshal.ThrowExceptionForHR(add(cache, property));
            return reference;
        }
        catch
        {
            reference.Dispose();
            throw;
        }
    }

    internal static string Text(nint element, int slot)
    {
        Marshal.ThrowExceptionForHR(Method<ReadString>(element, slot)(element, out nint value));
        try
        {
            return value == 0 ? "" : Marshal.PtrToStringBSTR(value);
        }
        finally
        {
            Marshal.FreeBSTR(value);
        }
    }

    internal static int Int(nint element, int slot)
    {
        Marshal.ThrowExceptionForHR(Method<ReadInt>(element, slot)(element, out int value));
        return value;
    }

    internal static Rectangle Bounds(nint element, int slot)
    {
        Marshal.ThrowExceptionForHR(
            Method<ReadBounds>(element, slot)(element, out NativeRect rect)
        );
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    internal static T Method<T>(nint instance, int slot)
        where T : Delegate
    {
        if (instance == 0)
            throw new InvalidOperationException("Missing UI Automation interface");
        return Marshal.GetDelegateForFunctionPointer<T>(
            Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size)
        );
    }

    internal readonly record struct Reference(nint Value) : IDisposable
    {
        public void Dispose()
        {
            if (Value != 0)
                Marshal.Release(Value);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Create(nint instance, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FromHandle(nint automation, nint window, out nint element);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AddProperty(nint instance, int propertyId);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadString(nint instance, out nint value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadInt(nint instance, out int value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadBounds(nint instance, out NativeRect value);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(
        in Guid clsid,
        nint outer,
        uint context,
        in Guid iid,
        out nint instance
    );
}
