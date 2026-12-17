using static ShortcutExpert.Detection.NativeUia;
using static ShortcutExpert.Detection.ShellAutomationTree;

namespace ShortcutExpert.Detection;

internal sealed class ShellSearchInspection(Func<Reference>? connect = null) : IDisposable
{
    private Reference api;

    internal ShellLaunchHit Read(ShellLaunchTarget target)
    {
        if (api.Value == 0)
            api = connect?.Invoke() ?? Connect(useAutomation8: true);
        using var window = FromWindow(api.Value, target.Root);
        if (window.Value == 0 || Owner(window.Value) != target.Process)
            return ShellLaunchHit.Unresolved();
        using var walker = Walker(api.Value, ControlView);
        var lookup = new SearchLookup(target, walker.Value);
        return lookup.ReadChildren(window.Value, depth: 0)
            ? lookup.Resolution.Complete(target)
            : ShellLaunchHit.Unresolved(ShellReadStage.Element);
    }

    // Search can expose app rows through a separate provider. Follow the
    // control view without accepting an unrelated action at the same point.
    private sealed class SearchLookup(ShellLaunchTarget target, nint walker)
    {
        private int remaining = 192;
        internal ShellHitResolution Resolution { get; } = new();

        internal bool ReadChildren(nint parent, int depth)
        {
            if (depth >= 12)
                return false;
            foreach (nint child in Children(walker, parent))
                if (--remaining < 0 || !ReadItem(child, depth + 1))
                    return false;
            return true;
        }

        private bool ReadItem(nint node, int depth)
        {
            if (Offscreen(node) || !WithinBranch(node))
                return true;
            Resolution.EnterElement();
            var hit = ShellPointInspection.Inspect(node, target, ShellLaunchSurface.Search, walker);
            Resolution.Observe(hit.Stage);
            return CanContinue(node, hit) && ReadChildren(node, depth);
        }

        private bool WithinBranch(nint node)
        {
            var bounds = ShellAutomationTree.Rectangle(node);
            return bounds.Width <= 0
                || bounds.Height <= 0
                || bounds.Contains(target.Point.X, target.Point.Y);
        }

        private bool CanContinue(nint node, ShellLaunchHit hit) =>
            hit.Item is not null ? Resolution.Accept(hit) : !IsActionAt(node, target.Point);
    }

    public void Dispose() => api.Dispose();
}
