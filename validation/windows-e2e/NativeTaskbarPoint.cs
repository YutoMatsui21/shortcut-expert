using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;
using Point = E2EWin32.Point;

internal sealed partial class NativeTaskbarPoint : IDisposable
{
    private readonly Reference automation;
    private readonly Reference pointProperties;
    internal nint Client => automation.Value;
    private nint preparedButton;

    internal NativeTaskbarPoint()
    {
        automation = Connect();
        try
        {
            pointProperties = ButtonCache(Client);
        }
        catch
        {
            automation.Dispose();
            throw;
        }
    }

    private const string UnknownOrder = "taskbar-order-unconfirmed";

    internal readonly record struct Slot(int X, int End, string Id);

    private Reference taskList;
    private readonly List<Slot> expected = [];

    internal string? NumberProblem(nint tray, TaskbarNumber number, ShellFixture app, bool prepare)
    {
        if (prepare && PrepareTaskList(tray) is { } problem)
            return problem;
        if (taskList.Value == 0)
            return UnknownOrder;
        var slots = new List<Slot>();
        return ReadSlots(CurrentButtons(), slots) ?? VerifyNumber(expected, slots, number, app);
    }

    // Find the same list as in the full tray on preflight. Only retain the
    // container, never the result of a prior Win or digit press.
    private string? PrepareTaskList(nint tray)
    {
        taskList.Dispose();
        taskList = default;
        expected.Clear();
        using var source = FromWindow(Client, tray);
        var all = ShortcutExpert.Detection.NativeTaskbarButtons.Find(Client, source.Value);
        if (ReadSlots(all, expected) is { } problem)
            return problem;
        using var frame = StringCondition(Client, "Taskbar.TaskbarFrameAutomationPeer", 0, 30012);
        taskList = new Reference(FindUnique(source.Value, frame.Value));
        return taskList.Value == 0 ? UnknownOrder : null;
    }

    internal static string? VerifyNumber(
        List<Slot> baseline,
        List<Slot> slots,
        TaskbarNumber number,
        ShellFixture app
    )
    {
        if (!baseline.SequenceEqual(slots))
            return "taskbar-order-changed";
        return AtNumber(slots, number, app) ? null : "taskbar-number-changed";
    }

    private static string? ReadSlots(IEnumerable<nint> buttons, List<Slot> slots)
    {
        foreach (var button in buttons)
        {
            if (AddSlot(button, slots) is { } problem)
                return problem;
        }
        slots.Sort((a, b) => a.X.CompareTo(b.X));
        return Ordered(slots) ? null : UnknownOrder;
    }

    private static string? AddSlot(nint button, List<Slot> slots)
    {
        string id = Text(button, CachedId);
        bool offscreen = Int(button, CachedOffscreen) != 0;
        if (!offscreen && id.Contains("Overflow", StringComparison.OrdinalIgnoreCase))
            return "taskbar-overflow";
        bool app = id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase);
        if (app != IsTaskButton(button))
            return UnknownOrder;
        if (!app)
            return null;
        if (offscreen || Int(button, CachedEnabled) == 0)
            return UnknownOrder;
        var rect = Bounds(button, CachedBounds);
        if (!HasArea(rect))
            return UnknownOrder;
        slots.Add(new(rect.Left, rect.Right, id));
        return null;
    }

    private static bool HasArea(System.Drawing.Rectangle rect) => rect.Width > 0 && rect.Height > 0;

    private static bool IsTaskButton(nint element) =>
        Text(element, CachedClass).Contains("TaskListButton", StringComparison.OrdinalIgnoreCase);

    private static bool Ordered(List<Slot> slots)
    {
        if (slots.Count == 0)
            return false;
        if (
            slots.Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()
            != slots.Count
        )
            return false;
        for (int i = 1; i < slots.Count; i++)
            if (slots[i].X < slots[i - 1].End)
                return false;
        return true;
    }

    private static bool AtNumber(List<Slot> slots, TaskbarNumber number, ShellFixture app)
    {
        if (!number.Valid)
            return false;
        if (number.Empty)
            return slots.Count < number.Slot;
        return number.Slot <= slots.Count && MatchesApp(slots[number.Slot - 1].Id, app);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetInterface(nint self, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ParentElement(nint walker, nint child, out nint parent);

    private bool OwnsPoint(nint element, Func<nint, bool> matches)
    {
        // The Windows 11 category view exposes Group/Text below the ListItem.
        if (matches(element))
            return true;
        Marshal.ThrowExceptionForHR(Method<GetInterface>(Client, 16)(Client, out var raw));
        using var walker = new Reference(raw);
        var up = Method<ParentElement>(raw, 3);
        Marshal.ThrowExceptionForHR(up(raw, element, out var container));
        using var group = new Reference(container);
        if (container == 0)
            return false;
        if (matches(container))
            return true;
        Marshal.ThrowExceptionForHR(up(raw, container, out var parent));
        using var entry = new Reference(parent);
        return parent != 0 && matches(parent);
    }

    private static bool IsStartItem(nint item, ShellFixture? fixture, ShellPoint target)
    {
        if (Int(item, 28) == 0 || Int(item, 38) != 0)
            return false;
        if (fixture == null)
            return Int(item, 21) == 50000 && ShellNode.OtherName(Text(item, 23));
        return Int(item, 21) == 50007 && MatchesStartFixture(item, fixture, target);
    }

    private static bool MatchesStartFixture(nint item, ShellFixture fixture, ShellPoint target)
    {
        if (target == ShellPoint.RegisteredStartPinned)
            return Text(item, 29)
                .Equals("tile-W~" + fixture.AppId, StringComparison.OrdinalIgnoreCase);
        if (!Text(item, 23).Contains(fixture.Label, StringComparison.Ordinal))
            return false;
        return target != ShellPoint.RegisteredStartAll
            || Text(item, 29).Equals("W~" + fixture.AppId, StringComparison.OrdinalIgnoreCase);
    }

    private Reference ElementAt(Point point)
    {
        // IUIAutomation::ElementFromPointBuildCache
        var read = Method<HitTest>(Client, 11);
        Marshal.ThrowExceptionForHR(read(Client, point, pointProperties.Value, out var element));
        return new Reference(element);
    }

    private bool SameButton(nint element)
    {
        Marshal.ThrowExceptionForHR(
            Method<CompareElements>(Client, 3)(Client, preparedButton, element, out int same)
        );
        return same != 0;
    }

    private bool ReceivesPoint(Point point, nint expected)
    {
        using var hit = ElementAt(point);
        return hit.Value != 0
            && Available(hit.Value, point)
            && OwnsPoint(
                hit.Value,
                candidate =>
                    Method<CompareElements>(Client, 3)(Client, expected, candidate, out int same)
                        == 0
                    && same != 0
            );
    }

    internal bool PrepareStandardTile(Point point, nint tile)
    {
        if (!ReceivesPoint(point, tile))
            return false;
        RememberButton(tile);
        return true;
    }

    internal bool RecheckStandardTile(Point point, Func<nint, bool> stillIdentifies) =>
        preparedButton != 0
        && stillIdentifies(preparedButton)
        && ReceivesPoint(point, preparedButton);

    private static bool Available(nint element, Point point) =>
        Bounds(element, CachedBounds).Contains(point.X, point.Y)
        && Int(element, CachedEnabled) != 0
        && Int(element, CachedOffscreen) == 0;

    internal string? StartProblem(ShellHit hit, ShellPoint target)
    {
        using var item = ElementAt(hit.Position);
        nint element = item.Value;
        if (element == 0)
            return "start-point-empty";
        if (!Available(element, hit.Position))
            return "start-point-unavailable";
        var fixture = target == ShellPoint.OtherCategory ? null : hit.App;
        if (!OwnsPoint(element, candidate => IsStartItem(candidate, fixture, target)))
            return Int(element, 21) == 50026
                ? "start-group-unconfirmed"
                : "start-point-wrong-parent";
        return CheckStartIdentity(element, hit.Prepare);
    }

    internal string? SearchProblem(ShellHit hit)
    {
        using var item = ElementAt(hit.Position);
        nint element = item.Value;
        if (element == 0 || !Available(element, hit.Position))
            return "search-point-unavailable";
        if (!OwnsPoint(element, candidate => IsSearchItem(candidate, hit.App.Label)))
            return "search-point-wrong-parent";
        return CheckStartIdentity(element, hit.Prepare) is null ? null : "search-point-changed";
    }

    private static bool IsSearchItem(nint item, string label) =>
        Int(item, 21) == 50007
        && Int(item, 28) != 0
        && Int(item, 38) == 0
        && Text(item, 29).Contains(label, StringComparison.OrdinalIgnoreCase)
        && Text(item, 23).Split(',', StringSplitOptions.TrimEntries)
            is [var name, "アプリ" or "App", ..]
        && name == label;

    private string? CheckStartIdentity(nint element, bool prepare)
    {
        if (prepare)
        {
            RememberButton(element);
            return null;
        }
        if (preparedButton == 0)
            return "start-point-not-ready";
        return SameButton(element) ? null : "start-point-changed";
    }

    private void RememberButton(nint element)
    {
        ReleasePreparedButton();
        Marshal.AddRef(element);
        preparedButton = element;
    }

    internal string? Problem(ShellHit hit)
    {
        if (hit.Prepare)
        {
            ReleasePreparedButton();
            preparedButton = FindUniqueButton(hit.Window, hit.App.AppId);
        }
        if (preparedButton == 0)
            return "taskbar-fixture-button-not-unique";
        using var item = ElementAt(hit.Position);
        nint element = item.Value;
        if (element == 0)
            return "taskbar-native-point-no-element";
        if (Text(element, CachedClass) == "Shell_TrayWnd")
            return "taskbar-native-point-resolved-to-root";
        if (!MatchesButton(element, hit.App))
            return "taskbar-native-point-identity-mismatch";
        return Available(element, hit.Position) ? null : "taskbar-native-point-button-unavailable";
    }

    private bool MatchesButton(nint element, ShellFixture app) =>
        SameButton(element) && IsTaskButton(element) && MatchesApp(Text(element, CachedId), app);

    private static bool MatchesApp(string id, ShellFixture app) =>
        id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase)
        && id.AsSpan(6).Trim().Equals(app.AppId, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        ReleasePreparedButton();
        taskList.Dispose();
        pointProperties.Dispose();
        automation.Dispose();
    }

    private void ReleasePreparedButton()
    {
        if (preparedButton == 0)
            return;
        Marshal.Release(preparedButton);
        preparedButton = 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int CompareElements(nint instance, nint left, nint right, out int equal);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int HitTest(nint instance, Point point, nint cache, out nint element);
}
