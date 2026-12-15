using System.Runtime.InteropServices;
using static E2EWin32;
using static ShortcutExpert.Detection.NativeUia;

internal static class SearchResult
{
    private static readonly Guid InvokeId = new("fb377fbe-8ea6-46d5-9c73-6499642d3059");
    private static readonly Guid SelectionId = new("a8efa66a-0fda-421a-9194-38021f3578ea");
    private static readonly Guid ValueId = new("a94cd8b1-0844-4cd6-9d2d-640537ab39e9");

    internal static Task<bool> CheckBox(nint host, string value) =>
        Task.Run(() =>
        {
            using var api = Connect();
            using var root = FromWindow(api.Value, host);
            using var edit = NativeTaskbarPoint.UniqueId(api.Value, root.Value, "SearchTextBox");
            if (
                edit.Value == 0
                || Int(edit.Value, 38) != 0
                || Int(edit.Value, 28) == 0
                || Int(edit.Value, 26) == 0
            )
                return false;
            using var query = Pattern(edit.Value, 10002, ValueId);
            return Text(query.Value, 4) == value;
        });

    internal static bool Invoke(nint host, ShellNode item, string label, Func<bool> permit)
    {
        using var api = Connect();
        using var root = FromWindow(api.Value, host);
        using var edit = NativeTaskbarPoint.UniqueId(api.Value, root.Value, "SearchTextBox");
        using var query = Pattern(edit.Value, 10002, ValueId);
        if (Text(query.Value, 4) != label)
            return false;
        using var target = NativeTaskbarPoint.UniqueId(api.Value, root.Value, item.AutomationId!);
        nint hit = target.Value;
        if (hit == 0)
            return false;
        using var selection = Pattern(hit, 10010, SelectionId);
        if (
            Text(hit, 23) != item.Name
            || Int(hit, 21) != 50007
            || Int(hit, 28) == 0
            || Int(hit, 38) != 0
        )
            return false;
        if (Int(selection.Value, 6) == 0)
            return false;
        using var pattern = Pattern(hit, 10000, InvokeId);
        if (
            !permit()
            || host != GetForegroundWindow()
            || !Neutral()
            || InputDesktopName() != "Default"
        )
            return false;
        Marshal.ThrowExceptionForHR(Method<InvokeItem>(pattern.Value, 3)(pattern.Value));
        return true;
    }

    private static Reference Pattern(nint item, int kind, Guid iid)
    {
        if (item == 0)
            throw new InvalidOperationException();
        Marshal.ThrowExceptionForHR(
            Method<GetCurrentPatternAs>(item, 14)(item, kind, ref iid, out var pattern)
        );
        if (pattern == 0)
            throw new InvalidOperationException();
        return new(pattern);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetCurrentPatternAs(nint item, int kind, ref Guid iid, out nint pattern);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int InvokeItem(nint pattern);
}
