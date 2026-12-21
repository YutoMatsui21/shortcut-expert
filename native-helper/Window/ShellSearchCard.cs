using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;
using static ShortcutExpert.Detection.ShellAutomationTree;

namespace ShortcutExpert.Detection;

internal sealed class ShellSearchCard(nint walker, ShellSearchBudget budget)
{
    internal Rectangle Bounds { get; private set; }
    internal Rectangle ElementBounds { get; private set; }

    internal Reference FindButton(
        nint row,
        string caption,
        ShellSearchSection section,
        Rectangle bounds
    )
    {
        var app = ShellSearchApp.CardApp(caption, section);
        return app is { } known
            ? FindButton(row, bounds, label => ShellSearchApp.TitleApp(label) == known)
            : default;
    }

    internal Reference FindButton(nint row, Rectangle bounds, Func<string, bool> titleMatches)
    {
        if (!Enabled(row))
            return default;
        using var buttons = MatchingButtons(row, titleMatches, bounds).GetEnumerator();
        if (!buttons.MoveNext())
            return default;
        var (match, area, elementBounds) = buttons.Current;
        Marshal.AddRef(match);
        bool accepted = false;
        try
        {
            if (buttons.MoveNext() || !budget.Active)
                return default;
            Bounds = area;
            ElementBounds = elementBounds;
            accepted = true;
            return new(match);
        }
        finally
        {
            if (!accepted)
                Marshal.Release(match);
        }
    }

    private IEnumerable<(nint Button, Rectangle Area, Rectangle ElementBounds)> MatchingButtons(
        nint row,
        Func<string, bool> titleMatches,
        Rectangle bounds
    )
    {
        foreach (var button in Children(walker, row))
        {
            if (!budget.Take(0))
                yield break;
            if (!IsLaunchButton(button, titleMatches))
                continue;
            var elementBounds = Rectangle(button);
            var area = System.Drawing.Rectangle.Intersect(bounds, elementBounds);
            if (area.Width > 0 && area.Height > 0 && HasTitle(button, titleMatches, area, 1))
                yield return (button, area, elementBounds);
        }
    }

    private static bool IsLaunchButton(nint node, Func<string, bool> titleMatches) =>
        Type(node) == ButtonType
        && Text(node, 45) == "button"
        && titleMatches(Label(node))
        && Enabled(node)
        && !Offscreen(node)
        && Invokable(node);

    private bool HasTitle(nint node, Func<string, bool> titleMatches, Rectangle bounds, int depth)
    {
        foreach (var child in Children(walker, node))
        {
            if (!budget.Take(depth))
                return false;
            if (Offscreen(child))
                continue;
            if (TitleNode(child, titleMatches, bounds, depth))
                return true;
        }
        return false;
    }

    private bool TitleNode(
        nint child,
        Func<string, bool> titleMatches,
        Rectangle bounds,
        int depth
    ) =>
        Type(child) switch
        {
            50020 => titleMatches(Label(child)) && bounds.IntersectsWith(Rectangle(child)),
            50026 => HasTitle(child, titleMatches, bounds, depth + 1),
            _ => false,
        };
}
