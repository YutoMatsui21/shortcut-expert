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

    internal bool InspectNext()
    {
        int count = action == FixtureAction.SelectLayout ? 2 : 1;
        if (step >= count)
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
            if (!Neutral() || InputDesktopName() != "Default")
                return null;
            nint current = GetForegroundWindow();
            if (host != 0 && host != current)
            {
                Problem = "overlay-foreground-changed";
                return null;
            }
            string? cls = ShellSwitcher(current);
            if (cls != "XamlExplorerHostIslandWindow")
            {
                Problem = cls == "ForegroundStaging" ? "overlay-staging" : "overlay-not-foreground";
                continue;
            }
            var nodes = await new ShellControls(cli).Read(current).ConfigureAwait(false);
            if (!IsWindowVisible(current) || Cloaked(current) || current != GetForegroundWindow())
            {
                Problem =
                    !IsWindowVisible(current) ? "overlay-not-visible"
                    : Cloaked(current) ? "overlay-cloaked"
                    : "overlay-replaced";
                continue;
            }
            if (Resolve(nodes, action, step) is { } gesture)
            {
                host = current;
                return new(host, gesture);
            }
            Problem =
                action == FixtureAction.TaskView ? "task-view-root-missing"
                : step == 0 ? "layout-tip-missing"
                : "region-tip-missing";
        } while (Environment.TickCount64 < limit);
        return null;
    }

    internal static FixtureGesture? Resolve(ShellNode[] nodes, FixtureAction action, int step)
    {
        if (action == FixtureAction.TaskView)
            return nodes.Count(n => n.Visible && n.AutomationId == "TaskViewTimelineRoot") == 1
                ? FixtureGesture.Shortcut("esc", [0x1B])
                : null;
        var popup = nodes.SingleOrDefault(n =>
            n.Visible && n.ClassName == "Xaml_WindowedPopupClass"
        );
        var tips = popup
            ?.Tree()
            .Where(n => n.Visible && n.Type == "Text" && n.Name is [>= '1' and <= '9'])
            .ToArray();
        if (tips is not [var tip])
            return null;
        if (action == FixtureAction.SnapLayout)
            return FixtureGesture.Shortcut("esc", [0x1B]);
        // Only the confirmed 6 (quarters) -> 4 (bottom right) key-tip layout.
        if (tip.Name != (step == 0 ? "6" : "4"))
            return null;
        int digit = step == 0 ? 0x36 : 0x34;
        return FixtureGesture.Shortcut($"vk=0x{digit:X}", [digit]);
    }
}
