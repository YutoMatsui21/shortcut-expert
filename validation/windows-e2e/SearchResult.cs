using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using static E2EWin32;
using static ShortcutExpert.Detection.NativeUia;
using Point = E2EWin32.Point;

internal static class SearchResult
{
    private static readonly Guid InvokeId = new("fb377fbe-8ea6-46d5-9c73-6499642d3059");
    private static readonly Guid SelectionId = new("a8efa66a-0fda-421a-9194-38021f3578ea");
    private static readonly Guid ValueId = new("a94cd8b1-0844-4cd6-9d2d-640537ab39e9");

    internal static async Task<bool> ReadSettingsWithHelper(Point point)
    {
        var path = Environment.GetEnvironmentVariable("COACH_TEST_SHELL_READER");
        if (
            path is null
            || !Path.IsPathFullyQualified(path)
            || Path.GetFileName(path) != "WindowObserver.exe"
        )
            return false;
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add("--shell-launch-worker");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        using var helper = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            await helper.StandardInput.WriteLineAsync($"{point.X} {point.Y} None");
            helper.StandardInput.Close();
            string? line = await helper.StandardOutput.ReadLineAsync(timeout.Token);
            if (line is null || line.Length > 512)
                return false;
            using var response = JsonDocument.Parse(line);
            return response.RootElement.TryGetProperty("Item", out var item)
                && item.ValueKind == JsonValueKind.Object
                && item.GetProperty("App").GetString() == "settings"
                && item.GetProperty("Route").GetString() == "search-click";
        }
        finally
        {
            if (!helper.WaitForExit(750))
            {
                helper.Kill();
                await helper.WaitForExitAsync();
            }
        }
    }

    internal readonly record struct BoxState(
        bool Available,
        bool Focused,
        bool Matches,
        bool Empty
    );

    internal static Task<BoxState> ReadBox(nint host, string expected) =>
        Task.Run(() =>
        {
            using var api = Connect();
            using var root = FromWindow(api.Value, host);
            using var edit = NativeTaskbarPoint.UniqueId(api.Value, root.Value, "SearchTextBox");
            if (!Available(edit.Value))
                return new BoxState(false, false, false, false);
            using var query = Pattern(edit.Value, 10002, ValueId);
            string value = Text(query.Value, 4);
            return new BoxState(
                true,
                Int(edit.Value, 26) != 0,
                value == expected,
                value.Length == 0
            );
        });

    internal static bool SetEmptyBox(nint host, string value, Func<bool> permit)
    {
        using var api = Connect();
        using var root = FromWindow(api.Value, host);
        using var edit = NativeTaskbarPoint.UniqueId(api.Value, root.Value, "SearchTextBox");
        if (!Available(edit.Value) || Int(edit.Value, 21) != 50004 || Int(edit.Value, 26) == 0)
            return false;
        using var query = Pattern(edit.Value, 10002, ValueId);
        if (
            Text(query.Value, 4).Length != 0
            || Int(query.Value, 5) != 0
            || !CanInvoke(host, permit)
        )
            return false;

        nint text = Marshal.StringToBSTR(value);
        try
        {
            Marshal.ThrowExceptionForHR(Method<SetValue>(query.Value, 3)(query.Value, text));
            return true;
        }
        finally
        {
            Marshal.FreeBSTR(text);
        }
    }

    // IUIAutomationElement CurrentIsOffscreen, CurrentIsEnabled and CurrentHasKeyboardFocus.
    private static bool Available(nint item) =>
        item != 0 && Int(item, 38) == 0 && Int(item, 28) != 0;

    private static bool SelectedApp(nint item, ShellNode expected)
    {
        if (!Available(item))
            return false;
        if (Text(item, 23) != expected.Name || Int(item, 21) != 50007)
            return false;
        using var selection = Pattern(item, 10010, SelectionId);
        return Int(selection.Value, 6) != 0;
    }

    private static bool CanInvoke(nint host, Func<bool> permit) =>
        permit() && host == GetForegroundWindow() && Neutral() && InputDesktopName() == "Default";

    internal static bool Invoke(nint host, ShellNode item, string label, Func<bool> permit)
    {
        using var api = Connect();
        using var root = FromWindow(api.Value, host);
        using var target = FindSelectedApp(api.Value, root.Value, item, label);
        if (target.Value == 0)
            return false;
        using var pattern = Pattern(target.Value, 10000, InvokeId);
        if (!CanInvoke(host, permit))
            return false;
        Marshal.ThrowExceptionForHR(Method<InvokeItem>(pattern.Value, 3)(pattern.Value));
        return true;
    }

    internal static Point? ClickablePoint(nint host, ShellNode item, string label)
    {
        using var api = Connect();
        using var root = FromWindow(api.Value, host);
        using var target = FindSelectedApp(api.Value, root.Value, item, label);
        if (target.Value == 0)
            return null;
        Marshal.ThrowExceptionForHR(
            Method<GetClickablePoint>(target.Value, 84)(target.Value, out var point, out int found)
        );
        return found != 0 && GetAncestor(WindowFromPhysicalPoint(point), 2) == host ? point : null;
    }

    private static Reference FindSelectedApp(nint api, nint root, ShellNode item, string label)
    {
        using var edit = NativeTaskbarPoint.UniqueId(api, root, "SearchTextBox");
        if (!Available(edit.Value))
            return default;
        using var query = Pattern(edit.Value, 10002, ValueId);
        if (Text(query.Value, 4) != label)
            return default;
        using var target = NativeTaskbarPoint.UniqueId(api, root, item.AutomationId!);
        if (!SelectedApp(target.Value, item))
            return default;
        Marshal.AddRef(target.Value);
        return new(target.Value);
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

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetValue(nint pattern, nint text);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetClickablePoint(nint item, out Point point, out int found);
}
