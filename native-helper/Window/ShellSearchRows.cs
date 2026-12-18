using System.Diagnostics;
using static ShortcutExpert.Detection.NativeUia;
using static ShortcutExpert.Detection.ShellAutomationTree;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal sealed record ShellSearchRow(Rectangle Bounds, StandardApp? App)
{
    internal bool Contains(Point point) => Bounds.Contains(point.X, point.Y);
}

internal sealed record ShellSearchView(long Root, uint Process, ShellSearchRow[] Rows)
{
    internal ShellLaunchItem? At(Point point)
    {
        var matches = Rows.Where(row => row.Contains(point)).Take(2).ToArray();
        return matches is [{ App: { } app, Bounds: var rect }]
            ? new(
                Root,
                Process,
                rect.Left,
                rect.Top,
                rect.Right,
                rect.Bottom,
                app,
                StandardAppLaunchRoute.SearchClick,
                false
            )
            : null;
    }
}

internal sealed class ShellSearchBudget
{
    private readonly Stopwatch time = Stopwatch.StartNew();
    private int remaining = 420;

    internal bool Active => remaining > 0 && time.ElapsedMilliseconds < 800;

    internal bool Take(int depth)
    {
        if (depth >= 40 || !Active)
            return false;
        remaining--;
        return true;
    }
}

internal sealed class ShellSearchRows(nint walker, Rectangle viewport, ShellSearchBudget budget)
{
    private readonly record struct Branch(int Depth, int Group, int Parent);

    private readonly record struct RowText(string Value, Branch Branch);

    private int group;
    internal List<ShellSearchRow> Rows { get; } = [];

    internal bool Read(nint node, int depth)
    {
        if (!budget.Take(depth))
            return false;
        int type = Type(node);
        if (type == ListItemType && Text(node, 45) == "option")
            return ReadOption(node);
        if (IndependentAction(node))
            AddBlocker(node);
        return Children(walker, node).All(child => Read(child, depth + 1));
    }

    private bool ReadOption(nint row)
    {
        var bounds = VisibleBounds(row);
        if (bounds.IsEmpty)
            return true;

        // Keep unrelated rows so their rectangles can rule out an overlapping hit.
        string caption = Label(row);
        if (!TargetAction(row, caption))
        {
            Rows.Add(new(bounds, null));
            return true;
        }
        var text = new List<RowText>(2);
        if (!ReadText(row, bounds, text, new(0, 0, -1)))
            return false;
        var app = AppFromText(caption, text);
        Rows.Add(new(bounds, app));
        return app is null || ReadAlternativeActions(row, 0);
    }

    private static bool TargetAction(nint row, string caption) =>
        ShellSearchApp.HasTargetName(caption) && Enabled(row) && Invokable(row);

    private static StandardApp? AppFromText(string caption, List<RowText> text)
    {
        // A title and snippet in the same group do not supply a separate type.
        if (text is not [var title, var kind] || !SiblingGroups(title.Branch, kind.Branch))
            return null;
        return ShellSearchApp.Identify(caption, [title.Value, kind.Value]);
    }

    private static bool SiblingGroups(Branch title, Branch kind) =>
        title.Group != kind.Group && title.Parent >= 0 && title.Parent == kind.Parent;

    private bool ReadAlternativeActions(nint node, int depth)
    {
        foreach (var child in Children(walker, node))
        {
            if (!budget.Take(depth))
                return false;
            if (Offscreen(child))
                continue;
            if (IndependentAction(child))
                AddBlocker(child);
            else if (!ReadAlternativeActions(child, depth + 1))
                return false;
        }
        return true;
    }

    private static bool IndependentAction(nint node) =>
        Type(node) is (ButtonType or MenuItemType or 50005) && Invokable(node);

    internal bool ReadObstacles(nint document, Func<nint, bool> alreadyScanned)
    {
        var area = Rows.Where(row => row.App is not null)
            .Select(row => row.Bounds)
            .Aggregate(System.Drawing.Rectangle.Empty, IncludeBounds);
        return area.IsEmpty || ReadObstacles(document, alreadyScanned, area, 0);
    }

    private static Rectangle IncludeBounds(Rectangle area, Rectangle bounds) =>
        area.IsEmpty ? bounds : System.Drawing.Rectangle.Union(area, bounds);

    private bool ReadObstacles(
        nint node,
        Func<nint, bool> alreadyScanned,
        Rectangle area,
        int depth
    )
    {
        if (!budget.Take(depth))
            return false;
        if (!CanOverlap(node, area))
            return true;
        int type = Type(node);
        // The results list has already been scanned. Its cached bounds need
        // to compete with any separate actions in the same Search document.
        if (type == 50008 && alreadyScanned(node))
            return true;
        if (IndependentAction(node) || type == ListItemType && Invokable(node))
            AddBlocker(node);
        return Children(walker, node)
            .All(child => ReadObstacles(child, alreadyScanned, area, depth + 1));
    }

    private static bool CanOverlap(nint node, Rectangle area)
    {
        var bounds = Rectangle(node);
        // Providers can omit the rectangle of an intermediary group.
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return true;
        return area.IntersectsWith(bounds);
    }

    private Rectangle VisibleBounds(nint node)
    {
        if (Offscreen(node))
            return System.Drawing.Rectangle.Empty;
        var bounds = System.Drawing.Rectangle.Intersect(viewport, Rectangle(node));
        return bounds.Width > 0 && bounds.Height > 0 ? bounds : System.Drawing.Rectangle.Empty;
    }

    private void AddBlocker(nint element)
    {
        var overlap = VisibleBounds(element);
        if (!overlap.IsEmpty)
            Rows.Add(new(overlap, null));
    }

    private bool ReadText(nint node, Rectangle bounds, List<RowText> text, Branch branch)
    {
        foreach (var child in Children(walker, node))
        {
            if (!budget.Take(branch.Depth))
                return false;
            if (!ReadTextChild(child, bounds, text, branch))
                return false;
            if (text.Count >= 2)
                break;
        }
        return true;
    }

    private bool ReadTextChild(nint node, Rectangle bounds, List<RowText> text, Branch branch)
    {
        if (Offscreen(node))
            return true;
        switch (Type(node))
        {
            case ListItemType or ButtonType:
                return true;
            case 50020:
                var rect = Rectangle(node);
                if (!rect.IsEmpty && bounds.IntersectsWith(rect))
                    text.Add(new(Label(node).Trim(), branch));
                return true;
            default:
                return ReadText(node, bounds, text, new(branch.Depth + 1, ++group, branch.Group));
        }
    }
}
