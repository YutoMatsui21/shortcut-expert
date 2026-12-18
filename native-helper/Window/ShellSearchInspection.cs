using System.Diagnostics;
using System.Runtime.InteropServices;
using static NativeMethods;
using static ShortcutExpert.Detection.NativeUia;
using static ShortcutExpert.Detection.ShellAutomationTree;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal sealed record ShellSearchRow(int Left, int Top, int Right, int Bottom, StandardApp? App)
{
    internal bool Contains(Point point) =>
        point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
}

internal sealed record ShellSearchView(long Root, uint Process, ShellSearchRow[] Rows)
{
    internal ShellLaunchItem? At(Point point)
    {
        var matches = Rows.Where(row => row.Contains(point)).Take(2).ToArray();
        return matches is [{ App: { } app } row]
            ? new(
                Root,
                Process,
                row.Left,
                row.Top,
                row.Right,
                row.Bottom,
                app,
                StandardAppLaunchRoute.SearchClick,
                false
            )
            : null;
    }
}

internal sealed class ShellSearchInspection(Func<Reference>? connect = null) : IDisposable
{
    private Reference api;

    internal static int Run(int parent)
    {
        using var reader = new ShellSearchInspection();
        using var changes = new ShellSearchChanges();
        return UiaWorker.Run(parent, ReadCommand);

        object ReadCommand(string command)
        {
            try
            {
                if (
                    command.Split(' ') is not [var value, var signal]
                    || !long.TryParse(value, out var handle)
                    || !Guid.TryParseExact(signal, "N", out var id)
                )
                    return new Reply(null);
                nint root = (nint)handle;
                if (root == 0)
                {
                    changes.Reset();
                    return new Reply(null);
                }
                if (
                    !ShellSearchLaunchObserver.IsSearch(root)
                    || !GetWindowRect(root, out var rect)
                    || GetWindowThreadProcessId(root, out uint process) == 0
                )
                    return new Reply(null);
                var bounds = System.Drawing.Rectangle.FromLTRB(
                    rect.Left,
                    rect.Top,
                    rect.Right,
                    rect.Bottom
                );
                var result = reader.ReadView(
                    root,
                    process,
                    bounds,
                    (client, document, area) => changes.Observe(client, document, area, id)
                );
                return new Reply(result);
            }
            catch (Exception)
            {
                return new Reply(null);
            }
        }
    }

    internal sealed record Reply(ShellSearchView? View);

    internal ShellLaunchHit Read(ShellLaunchTarget target)
    {
        if (!GetWindowRect(target.Root, out var rect))
            return ShellLaunchHit.Unresolved();
        var view = ReadView(
            target.Root,
            target.Process,
            System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)
        );
        if (view is null)
            return ShellLaunchHit.Unresolved();
        var item = view.At(target.Point);
        if (item is not null)
            return target.IsCurrent
                ? ShellLaunchHit.Verified(item)
                : ShellLaunchHit.Unresolved(ShellReadStage.VerifiedItem);
        return ShellLaunchHit.Unresolved(ShellReadStage.Element);
    }

    private ShellSearchView? ReadView(
        nint root,
        uint process,
        System.Drawing.Rectangle viewport,
        Func<nint, nint, nint, bool>? observe = null
    )
    {
        if (api.Value == 0)
            api = connect?.Invoke() ?? Connect(useAutomation8: true);
        using var window = FromWindow(api.Value, root);
        if (window.Value == 0 || Owner(window.Value) != process || viewport.IsEmpty)
            return null;
        using var walker = Walker(api.Value, RawView);
        var budget = new Budget();
        using var box = Find(
            walker.Value,
            window.Value,
            budget,
            node => Type(node) == 50004 && Id(node) == "SearchTextBox"
        );
        if (box.Value == 0 || Owner(box.Value) != process)
            return null;
        using var pane = RelatedPane(box.Value);
        if (pane.Value == 0)
            return null;
        // Walk through offscreen intermediary panes to the Chromium provider.
        using var document = Find(
            walker.Value,
            pane.Value,
            budget,
            node =>
                Type(node) == 50030
                && Text(node, 45) == "document"
                && Label(node) is "Search" or "検索"
        );
        if (document.Value == 0)
        {
            observe?.Invoke(api.Value, pane.Value, 0);
            return null;
        }
        using var list = Find(
            walker.Value,
            document.Value,
            budget,
            node =>
                Type(node) == 50008
                && Text(node, 45) == "listbox"
                && Label(node) is "Results" or "結果"
        );
        // Watch the group that owns the list. Its children can be replaced;
        // changes in the separate preview do not invalidate a result row.
        using var resultsArea = list.Value == 0 ? default : Parent(walker.Value, list.Value);
        if (observe is not null && !observe(api.Value, document.Value, resultsArea.Value))
            return null;
        if (list.Value == 0 || observe is not null && resultsArea.Value == 0)
            return null;
        var scan = new SearchTree(walker.Value, viewport, budget);
        return scan.Read(list.Value, 0) ? new(root.ToInt64(), process, scan.Rows.ToArray()) : null;
    }

    private static Reference Find(
        nint walker,
        nint node,
        Budget budget,
        Func<nint, bool> matches,
        int depth = 0
    )
    {
        if (!budget.Take(depth))
            return default;
        if (matches(node))
        {
            Marshal.AddRef(node);
            return new(node);
        }
        foreach (var child in Children(walker, node))
        {
            if (!budget.Active)
                break;
            var found = Find(walker, child, budget, matches, depth + 1);
            if (found.Value != 0)
                return found;
        }
        return default;
    }

    private static Reference RelatedPane(nint box)
    {
        int status = Method<ReadPointer>(box, 48)(box, out var relation);
        using var array = new Reference(relation);
        if (status != 0 || relation == 0 || Int(relation, 3) != 1)
            return default;
        Marshal.ThrowExceptionForHR(Method<ReadIndex>(relation, 4)(relation, 0, out var pane));
        return new(pane);
    }

    private sealed class Budget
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

    private sealed class SearchTree(nint walker, System.Drawing.Rectangle viewport, Budget budget)
    {
        internal List<ShellSearchRow> Rows { get; } = [];
        private int textGroup;

        private readonly record struct RowText(string Value, int Group, int ParentGroup);

        internal bool Read(nint node, int depth)
        {
            if (!budget.Take(depth))
                return false;
            var type = Type(node);
            if (type == ListItemType && Text(node, 45) == "option")
                return ReadRow(node);
            if (Action(type) && !Offscreen(node) && Invokable(node))
                AddBlocker(Rectangle(node));
            foreach (var child in Children(walker, node))
                if (!Read(child, depth + 1))
                    return false;
            return true;
        }

        private bool ReadRow(nint row)
        {
            if (Offscreen(row))
                return true;
            var bounds = System.Drawing.Rectangle.Intersect(viewport, Rectangle(row));
            if (bounds.Width <= 0 || bounds.Height <= 0)
                return true;
            StandardApp? app = null;
            var name = Label(row);
            // Most options are unrelated. Avoid traversing their descendants,
            // but keep their rectangles so an overlap cannot qualify a click.
            if (ShellSearchApp.HasTargetName(name) && Enabled(row) && Invokable(row))
            {
                var text = new List<RowText>(2);
                if (!ReadText(row, bounds, text, 0, 0, -1))
                    return false;
                // The renderer exposes an app's title and type in separate
                // sibling groups. A two-line label in one group can be a Web
                // title and snippet; it is not an independent type field.
                if (
                    text is [var title, var kind]
                    && title.Group != kind.Group
                    && title.ParentGroup >= 0
                    && title.ParentGroup == kind.ParentGroup
                )
                    app = ShellSearchApp.Identify(name, [title.Value, kind.Value]);
            }
            Rows.Add(new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, app));
            return app is null || ReadNestedActions(row, 0);
        }

        private bool ReadNestedActions(nint node, int depth)
        {
            foreach (var child in Children(walker, node))
            {
                if (!budget.Take(depth))
                    return false;
                if (Offscreen(child))
                    continue;
                if (Action(Type(child)) && Invokable(child))
                    AddBlocker(Rectangle(child));
                else if (!ReadNestedActions(child, depth + 1))
                    return false;
            }
            return true;
        }

        private static bool Action(int type) => type is ButtonType or MenuItemType or 50005;

        private void AddBlocker(System.Drawing.Rectangle rect)
        {
            var overlap = System.Drawing.Rectangle.Intersect(viewport, rect);
            if (overlap.Width > 0 && overlap.Height > 0)
                Rows.Add(new(overlap.Left, overlap.Top, overlap.Right, overlap.Bottom, null));
        }

        private bool ReadText(
            nint node,
            System.Drawing.Rectangle bounds,
            List<RowText> text,
            int depth,
            int group,
            int parentGroup
        )
        {
            foreach (var child in Children(walker, node))
            {
                if (!budget.Take(depth))
                    return false;
                var type = Type(child);
                if (type == ListItemType || type == ButtonType || Offscreen(child))
                    continue;
                if (type == 50020)
                {
                    var textRect = Rectangle(child);
                    if (
                        textRect.Width > 0
                        && textRect.Height > 0
                        && bounds.IntersectsWith(textRect)
                    )
                        text.Add(new(Label(child).Trim(), group, parentGroup));
                }
                else if (!ReadText(child, bounds, text, depth + 1, ++textGroup, group))
                    return false;
                if (text.Count >= 2)
                    return true;
            }
            return true;
        }
    }

    public void Dispose() => api.Dispose();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadPointer(nint element, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadIndex(nint array, int index, out nint result);
}
