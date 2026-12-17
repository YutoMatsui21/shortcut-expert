using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;

internal sealed partial class NativeTaskbarPoint
{
    // The full tray and this frame must agree before the CLI starts.
    // BuildUpdatedCache performs a fresh bulk read on *each* key-down.
    // It avoids walking every descendant on the hook's critical path.
    private IEnumerable<nint> CurrentButtons()
    {
        using var request = ButtonCache(Client);
        var cache = request.Value;
        const int controlType = 30003;
        Marshal.ThrowExceptionForHR(Method<SetInteger>(cache, 3)(cache, controlType));
        // TreeScope_Element | TreeScope_Children, AutomationElementMode_None.
        Marshal.ThrowExceptionForHR(Method<SetInteger>(cache, 7)(cache, 3));
        Marshal.ThrowExceptionForHR(Method<SetInteger>(cache, 11)(cache, 0));
        var root = taskList.Value;
        Marshal.ThrowExceptionForHR(Method<UpdatedCache>(root, 9)(root, cache, out var view));
        using var snapshot = new Reference(view);
        Marshal.ThrowExceptionForHR(Method<GetInterface>(view, 19)(view, out var raw));
        using var children = new Reference(raw);
        int count = Int(raw, 3);
        var read = Method<ArrayElement>(raw, 4);
        for (int i = 0; i < count; i++)
        {
            Marshal.ThrowExceptionForHR(read(raw, i, out var element));
            using var item = new Reference(element);
            if (Int(element, 53) == 50000)
                yield return element;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetInteger(nint cache, int value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int UpdatedCache(nint root, nint request, out nint result);
}
