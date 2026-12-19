using System.Diagnostics;
using static ShortcutExpert.Detection.NativeUia;
using static ShortcutExpert.Detection.ShellAutomationTree;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal enum ShellSearchSection
{
    Results,
    Recent,
    TopApps,
}

internal sealed record ShellSearchCardHit(Rectangle Bounds, ShellSearchSection Section);

internal sealed record ShellSearchCardAction(
    Reference Element,
    Rectangle Bounds,
    Rectangle AcceptedBounds
);

internal sealed record ShellSearchRow(
    Rectangle Bounds,
    StandardApp? App,
    ShellSearchCardHit? Card = null
)
{
    internal bool Contains(Point point) => Bounds.Contains(point.X, point.Y);
}

internal sealed record ShellSearchView(long Root, uint Process, ShellSearchRow[] Rows)
{
    internal ShellLaunchItem? At(Point point, ShellSearchSection? section = null)
    {
        var matches = Rows.Where(row => row.Contains(point)).Take(2).ToArray();
        if (matches is not [var row] || row.App is not { } app)
            return null;
        if (section is not null && row.Card?.Section != section)
            return null;
        var rect = row.Card?.Bounds ?? row.Bounds;
        return rect.Contains(point.X, point.Y)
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
    : IDisposable
{
    private readonly record struct Branch(int Depth, int Group, int Parent);

    private readonly record struct RowText(string Value, Branch Branch);

    private int group;
    internal List<ShellSearchRow> Rows { get; } = [];
    internal List<ShellSearchCardAction> CardButtons { get; } = [];

    internal bool Read(nint node, int depth, nint parent = 0)
    {
        if (!budget.Take(depth))
            return false;
        int type = Type(node);
        if (type == ListItemType && Text(node, 45) == "option")
            return ReadOption(node, parent);
        return Children(walker, node).All(child => Read(child, depth + 1, node));
    }

    private bool ReadOption(nint row, nint parent)
    {
        var bounds = VisibleBounds(row);
        if (bounds.IsEmpty)
            return true;

        // Keep unrelated rows so their rectangles can rule out an overlapping hit.
        string caption = Label(row);
        bool knownName = ShellSearchApp.HasTargetName(caption);
        if (!knownName && ShellSearchApp.CardApp(caption, ShellSearchSection.Recent) is null)
            return Unidentified(bounds);
        var section = ShellSearchApp.Section(parent);
        if (section != ShellSearchSection.Results)
            return ReadCard(row, caption, bounds, section);
        if (!knownName || !Enabled(row) || !Invokable(row))
            return Unidentified(bounds);
        var text = new List<RowText>(2);
        if (!ReadText(row, bounds, text, new(0, 0, -1)))
            return false;
        var app = AppFromText(caption, text);
        Rows.Add(new(bounds, app));
        return true;
    }

    private bool Unidentified(Rectangle bounds)
    {
        Rows.Add(new(bounds, null));
        return true;
    }

    private bool ReadCard(nint row, string caption, Rectangle bounds, ShellSearchSection section)
    {
        var card = new ShellSearchCard(walker, budget);
        using var button = card.FindButton(row, caption, section, bounds);
        if (button.Value == 0)
            Rows.Add(new(bounds, null));
        else
        {
            Rows.Add(
                new(bounds, ShellSearchApp.CardApp(caption, section), new(card.Bounds, section))
            );
            System.Runtime.InteropServices.Marshal.AddRef(button.Value);
            CardButtons.Add(new(button, card.ElementBounds, card.Bounds));
        }
        return budget.Active;
    }

    public void Dispose()
    {
        foreach (var button in CardButtons)
            button.Element.Dispose();
    }

    private static StandardApp? AppFromText(string caption, List<RowText> text)
    {
        // A title and snippet in the same group do not supply a separate type.
        if (text is not [var title, var kind] || !SiblingGroups(title.Branch, kind.Branch))
            return null;
        return ShellSearchApp.Identify(caption, [title.Value, kind.Value]);
    }

    private static bool SiblingGroups(Branch title, Branch kind) =>
        title.Group != kind.Group && title.Parent >= 0 && title.Parent == kind.Parent;

    internal Rectangle AppArea() =>
        Rows.Where(row => row.App is not null)
            .Select(row => row.Bounds)
            .Aggregate(System.Drawing.Rectangle.Empty, IncludeBounds);

    private static Rectangle IncludeBounds(Rectangle area, Rectangle bounds) =>
        area.IsEmpty ? bounds : System.Drawing.Rectangle.Union(area, bounds);

    private Rectangle VisibleBounds(nint node)
    {
        if (Offscreen(node))
            return System.Drawing.Rectangle.Empty;
        var bounds = System.Drawing.Rectangle.Intersect(viewport, Rectangle(node));
        return bounds.Width > 0 && bounds.Height > 0 ? bounds : System.Drawing.Rectangle.Empty;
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
