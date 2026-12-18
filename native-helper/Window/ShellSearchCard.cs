using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;
using static ShortcutExpert.Detection.ShellAutomationTree;

namespace ShortcutExpert.Detection;

internal sealed class ShellSearchCard(nint walker, ShellSearchBudget budget)
{
    internal Rectangle Bounds { get; private set; }

    internal Reference FindButton(
        nint row,
        string caption,
        ShellSearchSection section,
        Rectangle bounds
    )
    {
        if (ShellSearchApp.CardApp(caption, section) is not { } app || !Enabled(row))
            return default;
        nint match = 0;
        try
        {
            foreach (var button in Children(walker, row))
            {
                if (!budget.Take(0))
                    return default;
                if (!IsLaunchButton(button, app))
                    continue;
                var area = RectangleIntersection(bounds, button);
                if (area.IsEmpty || !HasTitle(button, app, area, 1))
                    continue;
                if (match != 0)
                    return default;
                Marshal.AddRef(button);
                match = button;
                Bounds = area;
            }
            if (!budget.Active)
                return default;
            var result = new Reference(match);
            match = 0;
            return result;
        }
        finally
        {
            if (match != 0)
                Marshal.Release(match);
        }
    }

    private static Rectangle RectangleIntersection(Rectangle outer, nint element)
    {
        var result = System.Drawing.Rectangle.Intersect(outer, Rectangle(element));
        return result.Width > 0 && result.Height > 0 ? result : default;
    }

    private static bool IsLaunchButton(nint node, StandardApp app) =>
        Type(node) == ButtonType
        && Text(node, 45) == "button"
        && ShellSearchApp.TitleApp(Label(node)) == app
        && Enabled(node)
        && !Offscreen(node)
        && Invokable(node);

    private bool HasTitle(nint node, StandardApp app, Rectangle bounds, int depth)
    {
        foreach (var child in Children(walker, node))
        {
            if (!budget.Take(depth))
                return false;
            if (Offscreen(child))
                continue;
            var type = Type(child);
            if (
                type == 50020
                && ShellSearchApp.TitleApp(Label(child)) == app
                && bounds.IntersectsWith(Rectangle(child))
            )
                return true;
            if (type == 50026 && HasTitle(child, app, bounds, depth + 1))
                return true;
        }
        return false;
    }
}
