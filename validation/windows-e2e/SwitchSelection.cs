using System.Windows.Automation;
using static E2EWin32;

internal readonly record struct SwitchSelection(nint Window, long ReadStarted, string? Problem)
{
    internal bool IsCurrent(long deadline)
    {
        long now = Environment.TickCount64;
        return Problem is null
            && GetForegroundWindow() == Window
            && now < deadline
            && now - ReadStarted <= 110;
    }

    internal static Task<SwitchSelection> Read(string title)
    {
        nint window = GetForegroundWindow();
        return Task.Run(() =>
        {
            try
            {
                long readStarted = Environment.TickCount64;
                string? problem = InspectSwitchSelection(title, window);
                return new SwitchSelection(window, readStarted, problem);
            }
            catch (Exception)
            {
                return new SwitchSelection(window, 0, "switch-selection-uia-provider-error");
            }
        });
    }

    private static string? InspectSwitchSelection(string title, nint window)
    {
        if (ShellSwitcher(window) is null or "ForegroundStaging")
            return "switch-selection-surface-not-ready";
        var root = AutomationElement.FromHandle(window);
        var selected = new PropertyCondition(SelectionItemPattern.IsSelectedProperty, true);
        var items = root.FindAll(TreeScope.Descendants, selected);
        string? problem = items.Count switch
        {
            0 => FocusProblem(root),
            1 => MatchesSelection(items[0], title) ? null : "switch-selection-not-fixture",
            _ => "switch-selected-items-not-unique",
        };
        if (problem is not null)
            return problem;
        return GetForegroundWindow() == window ? null : "switch-selection-surface-changed";
    }

    private static string FocusProblem(AutomationElement root)
    {
        var focus = AutomationElement.FocusedElement;
        if (focus is null || !focus.Current.HasKeyboardFocus)
            return "switch-selection-and-focus-unavailable";
        return System.Windows.Automation.Automation.Compare(focus, root)
            ? "switch-focus-on-surface-without-selection"
            : "switch-focus-on-element-without-selection";
    }

    private static bool MatchesSelection(AutomationElement item, string title)
    {
        var name = new PropertyCondition(AutomationElement.NameProperty, title);
        return !item.Current.IsOffscreen
            && (
                item.Current.Name == title
                || item.FindFirst(TreeScope.Descendants, name) is not null
            );
    }
}
