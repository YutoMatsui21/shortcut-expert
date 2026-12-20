using System.Runtime.InteropServices;
using static NativeMethods;
using static ShortcutExpert.Detection.NativeUia;
using static ShortcutExpert.Detection.ShellAutomationTree;

namespace ShortcutExpert.Detection;

internal sealed class ShellSearchInspection(
    Func<Reference>? connect = null,
    RegisteredLaunchApps? catalog = null
) : IDisposable
{
    private Reference api;
    private RegisteredLaunchApps registrations = catalog ?? new();

    private readonly record struct Surface(nint Root, uint Process, Rectangle Bounds);

    internal sealed record Reply(ShellSearchView? View);

    internal static int Run(int parent)
    {
        var reader = new ShellSearchInspection();
        var changes = new ShellSearchChanges();
        return UiaWorker.Run(parent, command => reader.ReadCommand(command, changes), Cleanup);

        void Cleanup()
        {
            try
            {
                changes.Dispose();
            }
            finally
            {
                reader.Dispose();
            }
        }
    }

    internal Reply ReadCommand(string command, ShellSearchChanges changes)
    {
        try
        {
            if (Parse(command) is not { } request)
                return new(null);
            var (root, id, mode) = request;
            if (root == 0)
                return Detach(changes);
            if (SearchWindow(root) is not { } surface)
                return new(null);
            Func<nint, nint, nint, bool>? watch =
                mode == ReadMode.Supplement
                    ? null
                    : (client, document, area) => changes.Observe(client, document, area, id);
            var catalog = mode == ReadMode.Dedicated ? null : registrations;
            return new(ReadView(surface, watch, catalog));
        }
        catch (Exception)
        {
            return new(null);
        }
    }

    private Reply Detach(ShellSearchChanges changes)
    {
        changes.Reset();
        registrations.Dispose();
        registrations = new();
        return new(null);
    }

    private enum ReadMode
    {
        Dedicated,
        GenericGuarded,
        Supplement,
    }

    private static (nint Root, Guid Signal, ReadMode Mode)? Parse(string command)
    {
        string[] fields = command.Split(' ');
        if (CommandMode(fields) is not { } mode)
            return null;
        return ParseEndpoint(fields[0], fields[1]) is { } endpoint
            ? (endpoint.Root, endpoint.Signal, mode)
            : null;
    }

    private static ReadMode? CommandMode(string[] fields) =>
        fields switch
        {
            [_, _] => ReadMode.Dedicated,
            [_, _, "generic"] => ReadMode.GenericGuarded,
            [_, _, "supplement"] => ReadMode.Supplement,
            _ => null,
        };

    private static (nint Root, Guid Signal)? ParseEndpoint(string root, string signal) =>
        long.TryParse(root, out long handle) && Guid.TryParseExact(signal, "N", out var id)
            ? ((nint)handle, id)
            : null;

    private static Surface? SearchWindow(nint root)
    {
        if (!ShellSearchLaunchObserver.IsSearch(root))
            return null;
        if (GetWindowThreadProcessId(root, out uint process) == 0)
            return null;
        return WindowBounds(root, process);
    }

    private static Surface? WindowBounds(nint root, uint process) =>
        GetWindowRect(root, out var rect)
            ? new(
                root,
                process,
                System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)
            )
            : null;

    internal ShellLaunchHit Read(ShellLaunchTarget target, bool includeOtherApps = false)
    {
        if (WindowBounds(target.Root, target.Process) is not { } surface)
            return ShellLaunchHit.Unresolved();
        var view = ReadView(surface, catalog: includeOtherApps ? registrations : null);
        if (view is null)
            return ShellLaunchHit.Unresolved();
        var item = view.At(target.Point);
        if (item is null)
            return ShellLaunchHit.Unresolved(ShellReadStage.Element);
        return target.IsCurrent
            ? ShellLaunchHit.Verified(item)
            : ShellLaunchHit.Unresolved(ShellReadStage.VerifiedItem);
    }

    private ShellSearchView? ReadView(
        Surface surface,
        Func<nint, nint, nint, bool>? observe = null,
        RegisteredLaunchApps? catalog = null
    )
    {
        if (api.Value == 0)
            api = connect?.Invoke() ?? Connect(useAutomation8: true);
        using var window = FromWindow(api.Value, surface.Root);
        if (window.Value == 0 || Owner(window.Value) != surface.Process)
            return null;
        if (surface.Bounds.IsEmpty)
            return null;
        using var walker = Walker(api.Value, RawView);
        var tree = new SearchBranch(api.Value, walker.Value, catalog);
        using var box = tree.Find(window, IsSearchBox);
        if (box.Value == 0 || Owner(box.Value) != surface.Process)
        {
            observe?.Invoke(api.Value, window.Value, 0);
            return null;
        }
        using var pane = RelatedPane(box.Value);
        if (pane.Value == 0)
        {
            observe?.Invoke(api.Value, window.Value, 0);
            return null;
        }
        return ReadResults(pane, tree, surface, observe);
    }

    private ShellSearchView? ReadResults(
        Reference pane,
        SearchBranch tree,
        Surface surface,
        Func<nint, nint, nint, bool>? observe
    )
    {
        // The offscreen intermediary panes contain the actual Chromium document.
        using var document = tree.Find(pane, SearchDocument);
        if (document.Value == 0)
        {
            observe?.Invoke(api.Value, pane.Value, 0);
            return null;
        }
        using var list = tree.Find(document, ResultsList);
        if (observe?.Invoke(api.Value, pane.Value, document.Value) == false)
            return null;
        return tree.CollectRows(list, surface, document);
    }

    private static bool IsSearchBox(nint node) =>
        Type(node) == 50004 && Id(node) == "SearchTextBox";

    private static bool SearchDocument(nint node) =>
        Type(node) == 50030 && Text(node, 45) == "document" && Label(node) is "Search" or "検索";

    private static bool ResultsList(nint node) =>
        Type(node) == 50008 && Text(node, 45) == "listbox" && Label(node) is "Results" or "結果";

    private sealed class SearchBranch(nint api, nint walker, RegisteredLaunchApps? registrations)
    {
        private readonly ShellSearchBudget budget = new();

        internal Reference Find(Reference from, Func<nint, bool> match) =>
            Find(from.Value, match, 0);

        private Reference Find(nint node, Func<nint, bool> match, int depth)
        {
            if (!budget.Take(depth))
                return default;
            if (match(node))
            {
                Marshal.AddRef(node);
                return new(node);
            }
            foreach (var child in Children(walker, node))
            {
                if (!budget.Active)
                    break;
                var found = Find(child, match, depth + 1);
                if (found.Value != 0)
                    return found;
            }
            return default;
        }

        internal ShellSearchView? CollectRows(Reference list, Surface surface, Reference document)
        {
            if (list.Value == 0)
                return null;
            using var scan = new ShellSearchRows(walker, surface.Bounds, budget, registrations);
            if (!scan.Read(list.Value, 0))
                return null;
            scan.ReadGeneric();
            return new ShellSearchActions(api, walker).Read(document, list, scan)
                ? new(surface.Root.ToInt64(), surface.Process, scan.Rows.ToArray())
                : null;
        }
    }

    private static Reference RelatedPane(nint box)
    {
        int status = Method<ReadPointer>(box, 48)(box, out var relation);
        using var array = new Reference(relation);
        if (status != 0 || relation == 0)
            return default;
        if (Int(relation, 3) != 1)
            return default;
        Marshal.ThrowExceptionForHR(Method<ReadIndex>(relation, 4)(relation, 0, out var pane));
        return new(pane);
    }

    public void Dispose()
    {
        registrations.Dispose();
        api.Dispose();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadPointer(nint element, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadIndex(nint array, int index, out nint result);
}
