using System.Text.Json;
using System.Windows.Automation;
using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal static class WindowCloseButtonInspection
{
    internal sealed record Request(long Window, uint Process, uint Thread, int X, int Y);

    internal static int RunWorker(int parentId) => UiaWorker.Run(parentId, Read);

    private static object Read(string command)
    {
        try
        {
            return JsonSerializer.Deserialize<Request>(command) is { } request && Read(request);
        }
        catch
        {
            return false;
        }
    }

    private static bool Read(Request request)
    {
        nint window = (nint)request.Window;
        var point = new Point { X = request.X, Y = request.Y };
        if (!MatchesWindow(request, point) || WindowCaption.QueryRootHit(window, point) != HTCLIENT)
            return false;

        var root = AutomationElement.FromHandle(window);
        var screenPoint = new System.Windows.Point(point.X, point.Y);
        var hit = AutomationElement.FromPoint(screenPoint);
        var button = CloseButtonInWindow(hit, root);
        return button is not null
            && MatchesButton(button, screenPoint)
            && MatchesWindow(request, point);
    }

    private static bool MatchesWindow(Request request, Point point)
    {
        nint window = (nint)request.Window;
        return window != 0
            && IsWindowVisible(window)
            && GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT) == window
            && GetWindowThreadProcessId(window, out uint process) == request.Thread
            && process == request.Process;
    }

    private static AutomationElement? CloseButtonInWindow(
        AutomationElement hit,
        AutomationElement root
    )
    {
        var walker = TreeWalker.RawViewWalker;
        AutomationElement? button = null;
        AutomationElement? element = hit;
        for (int depth = 0; element is not null && depth < 12; depth++)
        {
            if (Automation.Compare(element, root))
                return button;
            var type = element.Current.ControlType;
            if (IsContent(type))
                return null;
            if (type == ControlType.Button)
                button ??= element;
            element = walker.GetParent(element);
        }
        return null;
    }

    private static bool MatchesButton(AutomationElement button, System.Windows.Point point)
    {
        var state = button.Current;
        return state.IsEnabled
            && !state.IsOffscreen
            && state.BoundingRectangle.Contains(point)
            && NamesClose(state.AutomationId, state.Name)
            && button.TryGetCurrentPattern(InvokePattern.Pattern, out _)
            && HasWindowControls(button);
    }

    internal static bool IsContent(ControlType type) =>
        type == ControlType.Tab || type == ControlType.TabItem || type == ControlType.Document;

    internal static bool NamesClose(string? id, string? label) => IsClose(id) && IsClose(label);

    private static bool HasWindowControls(AutomationElement close)
    {
        var walker = TreeWalker.RawViewWalker;
        return MatchesNeighbors(close, walker.GetPreviousSibling)
            || MatchesNeighbors(close, walker.GetNextSibling);
    }

    private static bool MatchesNeighbors(
        AutomationElement close,
        Func<AutomationElement, AutomationElement?> sibling
    ) =>
        sibling(close) is { } maximize
        && ControlRole(maximize) == CaptionRole.Maximize
        && sibling(maximize) is { } minimize
        && ControlRole(minimize) == CaptionRole.Minimize;

    private enum CaptionRole
    {
        Other,
        Minimize,
        Maximize,
    }

    private static CaptionRole ControlRole(AutomationElement element)
    {
        var state = element.Current;
        if (state.ControlType != ControlType.Button || state.IsOffscreen)
            return CaptionRole.Other;
        var role = ClassifyNeighbor(state.Name);
        return role != CaptionRole.Other ? role : ClassifyNeighbor(state.AutomationId);
    }

    private static CaptionRole ClassifyNeighbor(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "minimize" or "minimizebutton" or "minimize-restore" or "最小化" =>
                CaptionRole.Minimize,
            "maximize"
            or "maximizebutton"
            or "maximize-restore"
            or "restore"
            or "restorebutton"
            or "最大化"
            or "元に戻す" => CaptionRole.Maximize,
            _ => CaptionRole.Other,
        };

    private static bool IsClose(string? value) =>
        value?.Trim().ToLowerInvariant()
            is "close"
                or "closebutton"
                or "close window"
                or "closewindow"
                or "closewindowbutton"
                or "window-close"
                or "閉じる"
                or "ウィンドウを閉じる"
                or "×";
}
