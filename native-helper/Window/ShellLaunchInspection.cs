using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal enum ShellContextSource
{
    None,
    StartButton,
    TaskbarBackground,
}

internal enum ShellReadStage
{
    Unknown,
    Surface,
    Element,
    RecognizedCaption,
    VerifiedItem,
}

internal sealed record ShellLaunchHit(
    ShellLaunchItem? Item,
    ShellContextSource Context,
    ShellReadStage Stage = ShellReadStage.Unknown
)
{
    internal static ShellLaunchHit Unresolved(ShellReadStage stage = ShellReadStage.Unknown) =>
        new(null, ShellContextSource.None, stage);

    internal static ShellLaunchHit Verified(ShellLaunchItem item) =>
        new(item, ShellContextSource.None, ShellReadStage.VerifiedItem);

    internal bool Identified => Item is not null || Context != ShellContextSource.None;
}

internal readonly record struct ShellLaunchTarget(
    Point Point,
    nint Root,
    uint Process,
    ShellContextSource Context
)
{
    internal bool IsCurrent => GetAncestor(WindowFromPhysicalPoint(Point), GA_ROOT) == Root;

    internal ShellLaunchItem Item(
        Rectangle bounds,
        StandardApp app,
        StandardAppLaunchRoute route,
        bool doubleClick = false
    ) =>
        new(
            Root.ToInt64(),
            Process,
            bounds.Left,
            bounds.Top,
            bounds.Right,
            bounds.Bottom,
            app,
            route,
            doubleClick
        );
}

internal sealed class ShellLaunchInspection : IDisposable
{
    private readonly NativeUia.Reference api = NativeUia.Connect();
    private readonly ShellStartMenuInspection startMenu = new();
    private readonly ShellSearchInspection search = new();

    internal static int Run(int parent)
    {
        ShellLaunchInspection? reader = null;
        return UiaWorker.Run(parent, ReadCommand, () => reader?.Dispose());

        ShellLaunchHit ReadCommand(string command)
        {
            try
            {
                return TryReadCommand(command, out var point, out var context)
                    ? (reader ??= new()).Read(point, context)
                    : ShellLaunchHit.Unresolved();
            }
            catch (Exception)
            {
                return ShellLaunchHit.Unresolved();
            }
        }
    }

    internal static bool TryReadCommand(
        string command,
        out Point point,
        out ShellContextSource context
    )
    {
        point = default;
        context = default;
        if (command.Split(' ') is not [var x, var y, var menu])
            return false;
        return int.TryParse(x, out point.X)
            && int.TryParse(y, out point.Y)
            && Enum.TryParse(menu, out context)
            && Enum.IsDefined(context);
    }

    internal ShellLaunchHit Read(Point point, ShellContextSource context)
    {
        nint root = GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT);
        if (root == 0 || GetWindowThreadProcessId(root, out uint process) == 0)
            return ShellLaunchHit.Unresolved();
        bool shellOwned =
            GetWindowThreadProcessId(GetShellWindow(), out uint shellProcess) != 0
            && shellProcess == process;
        var cls = StandardAppWindow.WindowClass(root);
        var image = shellOwned ? null : StandardAppWindow.Image(root);
        var surface = ShellLaunchSurfacePolicy.Classify(context, shellOwned, cls, image);
        var target = new ShellLaunchTarget(point, root, process, context);
        return ReadSurface(target, surface);
    }

    private ShellLaunchHit ReadSurface(ShellLaunchTarget target, ShellLaunchSurface surface) =>
        surface switch
        {
            ShellLaunchSurface.Unknown => ShellLaunchHit.Unresolved(),
            ShellLaunchSurface.Start => startMenu.Read(target),
            ShellLaunchSurface.Search => search.Read(target),
            ShellLaunchSurface.NativeQuickLink => ReadNativeQuickLink(target),
            _ => ShellPointInspection.Read(api.Value, target, surface),
        };

    private ShellLaunchHit ReadNativeQuickLink(ShellLaunchTarget target) =>
        QuickLinkMenu.Hit(target.Root, target.Process, target.Point) is { } item
            ? ShellLaunchHit.Verified(item)
            : ShellPointInspection.Read(api.Value, target, ShellLaunchSurface.QuickLink);

    public void Dispose()
    {
        search.Dispose();
        api.Dispose();
    }
}
