using System.Diagnostics;
using System.Runtime.InteropServices;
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
    ShellSearchCardHit? Card = null,
    LaunchIdentity? Identity = null
)
{
    internal bool Launchable => App is not null || Identity is not null;

    internal bool Contains(Point point) => Bounds.Contains(point.X, point.Y);
}

internal sealed record ShellSearchView(long Root, uint Process, ShellSearchRow[] Rows)
{
    internal ShellLaunchItem? At(Point point)
    {
        var matches = Rows.Where(row => row.Contains(point)).Take(2).ToArray();
        if (matches is not [{ Launchable: true } row])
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
                row.App,
                StandardAppLaunchRoute.SearchClick,
                false
            )
            {
                Identity = row.Identity,
            }
            : null;
    }
}

internal sealed class ShellSearchBudget(int limit = 420, int durationMs = 800)
{
    private readonly Stopwatch time = Stopwatch.StartNew();
    private int remaining = limit;

    internal bool Active => remaining > 0 && time.ElapsedMilliseconds < durationMs;

    internal bool Take(int depth)
    {
        if (depth >= 40 || !Active)
            return false;
        remaining--;
        return true;
    }
}

internal sealed class ShellSearchRows(
    nint walker,
    Rectangle viewport,
    ShellSearchBudget budget,
    RegisteredLaunchApps? registrations
) : IDisposable
{
    private sealed record GenericRow(
        Reference Element,
        string Caption,
        int Index,
        ShellSearchSection Section
    );

    private readonly List<GenericRow> genericRows = [];

    private readonly ShellSearchRowText titleReader = new(walker, budget);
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

        string caption = Label(row);
        if (!KnownCandidate(caption))
            return TrackGeneric(row, parent, caption, bounds);
        var section = ShellSearchApp.Section(parent);
        return section == ShellSearchSection.Results
            ? ReadDedicatedResult(row, caption, bounds)
            : ReadCard(row, caption, bounds, section);
    }

    private static bool KnownCandidate(string caption) =>
        ShellSearchApp.HasTargetName(caption)
        || ShellSearchApp.CardApp(caption, ShellSearchSection.Recent) is not null;

    private static bool Actionable(nint row) => Enabled(row) && Invokable(row);

    private bool ReadDedicatedResult(nint row, string caption, Rectangle bounds)
    {
        if (!ShellSearchApp.HasTargetName(caption) || !Actionable(row))
            return Unidentified(bounds);
        if (!titleReader.Read(row, bounds, out var labels))
            return false;
        Rows.Add(new(bounds, labels is null ? null : ShellSearchApp.Identify(caption, labels)));
        return true;
    }

    private bool TrackGeneric(nint row, nint parent, string caption, Rectangle bounds)
    {
        if (registrations is null || genericRows.Count >= 18)
            return Unidentified(bounds);
        var section = ShellSearchApp.Section(parent);
        bool candidate =
            section == ShellSearchSection.Results
                ? ShellSearchApp.HasGenericAppType(caption)
                : ShellSearchApp.GenericCardTitle(caption, section) is not null;
        if (candidate)
        {
            Marshal.AddRef(row);
            genericRows.Add(new(new(row), caption, Rows.Count, section));
        }
        return Unidentified(bounds);
    }

    internal void ReadGeneric()
    {
        // Refusing the generic read must not discard the dedicated rows.
        var optional = new ShellSearchBudget(120, 175);
        var reader = new ShellSearchRowText(walker, optional);
        foreach (var item in genericRows)
        {
            if (!optional.Active)
                break;
            ReadGenericRow(item, reader, optional);
        }
    }

    private void ReadGenericRow(
        GenericRow item,
        ShellSearchRowText reader,
        ShellSearchBudget optional
    )
    {
        var row = Rows[item.Index];
        try
        {
            if (item.Section == ShellSearchSection.Results)
            {
                var title = ReadGenericTitle(item, row.Bounds, reader);
                if (title is not null)
                    Rows[item.Index] = row with { Identity = registrations?.Search(title) };
            }
            else
                ReadGenericCard(item, row, optional);
        }
        catch (COMException) { }
    }

    private void ReadGenericCard(GenericRow item, ShellSearchRow row, ShellSearchBudget optional)
    {
        string? title = ShellSearchApp.GenericCardTitle(item.Caption, item.Section);
        if (title is null)
            return;
        var card = new ShellSearchCard(walker, optional);
        using var button = card.FindButton(
            item.Element.Value,
            row.Bounds,
            label => label.Trim() == title
        );
        if (button.Value == 0 || registrations?.Search(title) is not { } identity)
            return;
        Rows[item.Index] = row with { Card = new(card.Bounds, item.Section), Identity = identity };
        Marshal.AddRef(button.Value);
        CardButtons.Add(new(button, card.ElementBounds, card.Bounds));
    }

    private static string? ReadGenericTitle(
        GenericRow item,
        Rectangle bounds,
        ShellSearchRowText reader
    )
    {
        nint row = item.Element.Value;
        if (!Actionable(row) || !reader.Read(row, bounds, out var labels))
            return null;
        return labels is not null ? ShellSearchApp.GenericTitle(item.Caption, labels) : null;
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
            Marshal.AddRef(button.Value);
            CardButtons.Add(new(button, card.ElementBounds, card.Bounds));
        }
        return budget.Active;
    }

    public void Dispose()
    {
        foreach (var button in CardButtons)
            button.Element.Dispose();
        foreach (var item in genericRows)
            item.Element.Dispose();
    }

    internal Rectangle AppArea() =>
        Rows.Where(row => row.Launchable)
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
}
