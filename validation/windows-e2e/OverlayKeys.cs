using static E2EWin32;

// A single WinApp chord opens the overlay. Gate every subsequent key on a fresh
// inspection of the Shell surface and on its HWND again in the low-level hook.
internal sealed class OverlayKeys(FixtureAction action, string cli)
{
    private int step;
    private Task<Next?>? reading;
    private nint host;
    internal string Problem { get; private set; } = "overlay-not-ready";

    internal sealed record Next(nint Host, FixtureGesture Gesture);

    internal static bool Applies(FixtureAction action) =>
        action is FixtureAction.TaskView or FixtureAction.SnapLayout or FixtureAction.SelectLayout;

    private static int StepCount(FixtureAction action) =>
        action == FixtureAction.SelectLayout ? 2 : 1;

    internal bool InspectNext()
    {
        if (step >= StepCount(action))
            return false;
        reading = Inspect();
        return true;
    }

    internal bool Pending => reading != null;

    internal bool TryRead(out Next? next)
    {
        next = null;
        if (reading?.IsCompleted != true)
            return false;
        if (reading.IsCompletedSuccessfully)
            next = reading.Result;
        else
            Problem = "overlay-inspection-failed";
        reading = null;
        step++;
        return true;
    }

    private async Task<Next?> Inspect()
    {
        long limit = Environment.TickCount64 + 3600;
        do
        {
            await Task.Delay(150).ConfigureAwait(false);
            if (ActiveHost() is not { } current)
                return null;
            if (await ReadGesture(current).ConfigureAwait(false) is { } gesture)
            {
                host = current;
                gesture.Overlay = true;
                return new(host, gesture);
            }
        } while (Environment.TickCount64 < limit);
        return null;
    }

    private nint? ActiveHost()
    {
        if (!Neutral() || InputDesktopName() != "Default")
            return null;
        nint current = GetForegroundWindow();
        if (host == 0 || host == current)
            return current;
        Problem = "overlay-foreground-changed";
        return null;
    }

    private async Task<FixtureGesture?> ReadGesture(nint current)
    {
        var cls = ShellSwitcher(current);
        if (cls != "XamlExplorerHostIslandWindow")
        {
            Problem = cls == "ForegroundStaging" ? "overlay-staging" : "overlay-not-foreground";
            return null;
        }
        var nodes = await new ShellControls(cli).Read(current).ConfigureAwait(false);
        if (SurfaceProblem(current) is { } problem)
        {
            Problem = problem;
            return null;
        }
        var gesture = Resolve(nodes, action, step);
        if (gesture is null)
            Problem = MissingControl();
        return gesture;
    }

    private static string? SurfaceProblem(nint current)
    {
        if (!IsWindowVisible(current))
            return "overlay-not-visible";
        if (Cloaked(current))
            return "overlay-cloaked";
        return current == GetForegroundWindow() ? null : "overlay-replaced";
    }

    private string MissingControl() =>
        action == FixtureAction.TaskView ? "task-view-root-missing"
        : step == 0 ? "layout-tip-missing"
        : "region-tip-missing";

    internal static FixtureGesture? Resolve(ShellNode[] nodes, FixtureAction action, int step)
    {
        if (!Applies(action) || step < 0)
            return null;
        if (step >= StepCount(action))
            return null;
        return action == FixtureAction.TaskView
            ? TaskViewKey(nodes)
            : LayoutKey(nodes, action, step);
    }

    private static FixtureGesture Escape() => FixtureGesture.Shortcut("esc", [0x1B]);

    private static FixtureGesture? TaskViewKey(ShellNode[] nodes) =>
        nodes.Count(n => n.Visible && n.AutomationId == "TaskViewTimelineRoot") == 1
            ? Escape()
            : null;

    private static FixtureGesture? LayoutKey(ShellNode[] nodes, FixtureAction action, int step)
    {
        if (SingleTip(nodes) is not { } tip)
            return null;
        if (action == FixtureAction.SnapLayout)
            return Escape();
        // Only the confirmed 6 (quarters) -> 4 (bottom right) key-tip layout.
        if (tip.Name != (step == 0 ? "6" : "4"))
            return null;
        int digit = step == 0 ? 0x36 : 0x34;
        return FixtureGesture.Shortcut($"vk=0x{digit:X}", [digit]);
    }

    private static ShellNode? SingleTip(ShellNode[] nodes)
    {
        var popups = nodes
            .Where(n => n.Visible && n.ClassName == "Xaml_WindowedPopupClass")
            .ToArray();
        if (popups is not [var popup])
            return null;
        var tips = popup
            .Tree()
            .Where(n => n.VisibleText && n.Name is [>= '1' and <= '9'])
            .ToArray();
        return tips is [var tip] ? tip : null;
    }
}
