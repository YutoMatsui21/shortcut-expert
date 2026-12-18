using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;

namespace ShortcutExpert.Detection;

internal sealed class ShellSearchChanges : IDisposable
{
    private const int Subtree = 7;
    private nint client;
    private nint structureRoot;
    private nint propertyRoot;
    private Guid id;
    private ChangeHandler? handler;
    private nint structureInterface;
    private nint propertyInterface;
    private bool ready;
    private bool nestedStructure;

    internal static string SignalName(Guid id) => $@"Local\ShortcutExpert-Search-{id:N}";

    internal bool Observe(nint api, nint document, nint resultsArea, Guid signal)
    {
        if (
            ready
            && signal == id
            && SameElement(api, structureRoot, document)
            && SameElement(api, propertyRoot, resultsArea)
        )
            return true;
        Reset();
        if (!EventWaitHandle.TryOpenExisting(SignalName(signal), out var changed))
            return false;
        handler = new(changed);
        try
        {
            ready = Register(api, document, resultsArea, signal);
            if (ready)
                return true;
        }
        catch
        {
            Reset();
            throw;
        }
        Reset();
        return false;
    }

    private bool Register(nint api, nint outer, nint content, Guid signal)
    {
        client = api;
        id = signal;
        Marshal.AddRef(outer);
        structureRoot = outer;
        if (content != 0)
            Marshal.AddRef(content);
        propertyRoot = content;
        structureInterface = Marshal.GetComInterfaceForObject<
            ChangeHandler,
            ISearchStructureChange
        >(handler!);
        var subscribe = Method<ChangeRegistration>(client, 37);
        if (subscribe(client, outer, Subtree, 0, structureInterface) < 0)
            return false;
        if (content == 0)
            return true;
        if (!SameElement(api, outer, content))
        {
            nestedStructure = subscribe(client, content, Subtree, 0, structureInterface) >= 0;
            if (!nestedStructure)
                return false;
        }
        propertyInterface = Marshal.GetComInterfaceForObject<ChangeHandler, ISearchPropertyChange>(
            handler!
        );
        // Use only properties that can change the identity, visibility, or
        // physical bounds of a row. Focus/selection alone can be hover.
        int[] properties = [30001, 30005, 30010, 30022, 30053, 30055];
        return Method<PropertyRegistration>(client, 34)(
                client,
                content,
                Subtree,
                0,
                propertyInterface,
                properties,
                properties.Length
            ) >= 0;
    }

    private static bool SameElement(nint api, nint previous, nint current) =>
        previous == current
        || previous != 0
            && current != 0
            && Method<Compare>(api, 3)(api, previous, current, out int same) >= 0
            && same != 0;

    internal void Reset()
    {
        ready = false;
        if (structureInterface != 0)
        {
            if (nestedStructure)
                _ = Method<Remove>(client, 38)(client, propertyRoot, structureInterface);
            nestedStructure = false;
            _ = Method<Remove>(client, 38)(client, structureRoot, structureInterface);
            Marshal.Release(structureInterface);
            structureInterface = 0;
        }
        if (propertyInterface != 0)
        {
            _ = Method<Remove>(client, 36)(client, propertyRoot, propertyInterface);
            Marshal.Release(propertyInterface);
            propertyInterface = 0;
        }
        if (structureRoot != 0)
            Marshal.Release(structureRoot);
        if (propertyRoot != 0)
            Marshal.Release(propertyRoot);
        structureRoot = propertyRoot = 0;
        handler?.Dispose();
        handler = null;
    }

    public void Dispose() => Reset();

    [ComVisible(true)]
    private sealed class ChangeHandler(EventWaitHandle signal)
        : ISearchStructureChange,
            ISearchPropertyChange,
            IDisposable
    {
        public int HandleStructureChanged(nint sender, int change, nint runtime) => Signal();

        public int HandlePropertyChanged(nint sender, int property, AutomationVariant value) =>
            Signal();

        private int Signal()
        {
            try
            {
                signal.Set();
            }
            catch (ObjectDisposedException) { }
            return 0;
        }

        public void Dispose() => signal.Dispose();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Compare(nint instance, nint left, nint right, out int same);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ChangeRegistration(
        nint instance,
        nint element,
        int scope,
        nint cache,
        nint handler
    );

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int PropertyRegistration(
        nint instance,
        nint element,
        int scope,
        nint cache,
        nint handler,
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 6)] int[] properties,
        int count
    );

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Remove(nint instance, nint element, nint handler);
}

[ComVisible(true), Guid("e81d1b4e-11c5-42f8-9754-e7036c79f054")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ISearchStructureChange
{
    [PreserveSig]
    int HandleStructureChanged(nint sender, int change, nint runtime);
}

[ComVisible(true), Guid("40cd37d4-c756-4b0c-8c6f-bddfeeb13b50")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ISearchPropertyChange
{
    [PreserveSig]
    int HandlePropertyChanged(nint sender, int property, AutomationVariant value);
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
public struct AutomationVariant
{
    [FieldOffset(0)]
    internal ushort Type;
}
