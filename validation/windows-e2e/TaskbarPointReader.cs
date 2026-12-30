using System.Windows.Forms;
using ShortcutExpert.Detection;
using static E2EWin32;
using Point = E2EWin32.Point;

internal enum ShellPoint
{
    Taskbar,
    Start,
    RegisteredStartAll,
    RegisteredStartPinned,
    Search,
    OtherCategory,
    StandardStartPinned,
    StandardStartAll,
}

internal readonly record struct TaskbarNumber(int Slot, bool Empty)
{
    internal bool Valid => Slot is >= 1 and <= 10 && (!Empty || Slot == 10);
}

internal readonly record struct ShellHit(
    nint Window,
    Point Position,
    ShellFixture App,
    bool Prepare
);

internal sealed class TaskbarPointReader(string appId, ShellPoint target = ShellPoint.Taskbar)
    : IDisposable
{
    internal const string WorkerMode = "--native-taskbar-point-worker";
    private const string AppPrefix = "local.shortcut-expert-e2e.";
    private readonly UiaWorker worker = new(WorkerMode, 96);
    private bool ready;
    private bool abandoned;

    private enum Phase
    {
        Prepare,
        Press,
    }

    private sealed record NumberQuery(nint Bar, string Command);

    private NumberQuery? number;

    internal string? PrepareNumber(TaskbarNumber choice)
    {
        number = null;
        var numberBar = FindWindowW("Shell_TrayWnd", null);
        if (numberBar == 0 || !choice.Valid)
            return "taskbar-number-unconfirmed";
        var command =
            $"number {numberBar.ToInt64()} {choice.Slot} {(choice.Empty ? 1 : 0)} {appId}";
        if (Run(command, Phase.Prepare) is { } problem)
            return problem;
        number = new(numberBar, "press-" + command);
        return null;
    }

    internal string? CheckNumber()
    {
        if (number == null || !IsTray(number.Bar))
            return "taskbar-number-expired";
        return Run(number.Command, Phase.Press);
    }

    internal string? Prepare(nint tray, Point point)
    {
        string? issue = ReadPoint(tray, point, Phase.Prepare);
        ready = issue is null;
        return issue;
    }

    internal string? Problem(nint tray, Point point) =>
        ready ? ReadPoint(tray, point, Phase.Press) : "taskbar-point-worker-unconfirmed";

    private static readonly Dictionary<ShellPoint, string> prefixes = new()
    {
        [ShellPoint.Start] = "start-",
        [ShellPoint.RegisteredStartAll] = "registered-start-all-",
        [ShellPoint.RegisteredStartPinned] = "registered-start-pinned-",
        [ShellPoint.Search] = "search-",
        [ShellPoint.OtherCategory] = "category-",
        [ShellPoint.StandardStartPinned] = "standard-pinned-",
        [ShellPoint.StandardStartAll] = "standard-all-",
    };

    private string? ReadPoint(nint window, Point point, Phase phase)
    {
        var prefix = prefixes.GetValueOrDefault(target, "");
        string mode = phase == Phase.Prepare ? "prepare" : "press";
        return Run($"{prefix}{mode} {window.ToInt64()} {point.X} {point.Y} {appId}", phase);
    }

    private string? Run(string command, Phase phase)
    {
        bool preflight = phase == Phase.Prepare;
        if (preflight && ShellUi.HookProblem() is { } problem)
            return problem;
        if (abandoned)
            return "taskbar-point-worker-unconfirmed";
        // No startup, pipe continuation or worker retirement runs on the hook thread.
        var query = Task.Run(() => worker.Read<string>(command, startIfMissing: preflight));
        if (!query.Wait(preflight ? 1500 : PressDeadline))
        {
            abandoned = true;
            return preflight ? "taskbar-point-preflight-timeout" : "taskbar-point-press-timeout";
        }
        return QueryFailure(query.Result);
    }

    // Standard Start clicks recheck the prepared tile and its live hit element.
    // Keep this provider query bounded separately from the cached taskbar hit test.
    private int PressDeadline =>
        target is ShellPoint.StandardStartPinned or ShellPoint.StandardStartAll ? 200 : 110;

    private static string? QueryFailure(string? reply) =>
        reply == "matched" ? null : reply ?? "taskbar-point-worker-unconfirmed";

    public void Dispose() => worker.Dispose();

    internal static int RunWorker(int parentId)
    {
        // WPF UI Automation changes which proxy the tray point query uses in this process.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        NativeTaskbarPoint? native = null;
        string Read(string command)
        {
            try
            {
                return Inspect(native ??= new(), command);
            }
            catch (Exception)
            {
                return "taskbar-point-worker-unconfirmed";
            }
        }
        return UiaWorker.Run(parentId, Read, () => native?.Dispose());
    }

    private const string Invalid = "taskbar-point-invalid-request";

    private static string Inspect(NativeTaskbarPoint native, string command)
    {
        if (command.Split(' ') is not [var mode, var handle, var first, var second, var id])
            return Invalid;
        if (!nint.TryParse(handle, out nint window))
            return Invalid;
        if (
            mode
            is "standard-pinned-prepare"
                or "standard-pinned-press"
                or "standard-all-prepare"
                or "standard-all-press"
        )
            return CheckStandardStart(native, window, first, second, id, mode);
        if (ParseFixture(id) is not { } app)
            return Invalid;
        if (mode is "number" or "press-number")
            return CheckNumber(native, window, app, (first, second, mode == "number"));
        if (!int.TryParse(first, out int x) || !int.TryParse(second, out int y))
            return Invalid;
        var hit = new ShellHit(
            window,
            new(x, y),
            app,
            mode.EndsWith("prepare", StringComparison.Ordinal)
        );
        return InspectPoint(native, mode, hit);
    }

    private static string CheckStandardStart(
        NativeTaskbarPoint native,
        nint window,
        string x,
        string y,
        string app,
        string mode
    )
    {
        if (!int.TryParse(x, out int left) || !int.TryParse(y, out int top))
            return Invalid;
        var point = new Point(left, top);
        if (ShellSurface.Owner(window) != ShellSurface.Start || NativeHitRoot(point) != window)
            return "start-surface-changed";
        bool pinned = mode.StartsWith("standard-pinned-", StringComparison.Ordinal);
        bool matched = mode.EndsWith("-prepare", StringComparison.Ordinal)
            ? StandardStartItems.Prepare(native, window, app, pinned, point)
            : StandardStartItems.Recheck(native, window, app, pinned, point);
        return matched ? "matched" : "start-standard-target-changed";
    }

    private static ShellFixture? ParseFixture(string appId)
    {
        if (!appId.StartsWith(AppPrefix, StringComparison.Ordinal))
            return null;
        return Guid.TryParseExact(appId.AsSpan(AppPrefix.Length), "N", out var id)
            ? new ShellFixture(id)
            : null;
    }

    private static string CheckNumber(
        NativeTaskbarPoint native,
        nint bar,
        ShellFixture app,
        (string Slot, string Empty, bool Prepare) request
    )
    {
        if (!int.TryParse(request.Slot, out int slot) || request.Empty is not ("0" or "1"))
            return Invalid;
        var choice = new TaskbarNumber(slot, request.Empty == "1");
        if (!choice.Valid)
            return Invalid;
        if (!IsTray(bar))
            return "taskbar-number-unconfirmed";
        return native.NumberProblem(bar, choice, app, request.Prepare)
            ?? (IsTray(bar) ? "matched" : "taskbar-number-expired");
    }

    private static string InspectPoint(NativeTaskbarPoint native, string mode, ShellHit hit)
    {
        if (StartPointTarget(mode) is { } start)
            return CheckStart(native, hit, start);
        return mode switch
        {
            "search-prepare" or "search-press" => CheckSearch(native, hit),
            "prepare" or "press" => CheckButton(native, hit),
            _ => Invalid,
        };
    }

    private static ShellPoint? StartPointTarget(string mode) =>
        mode switch
        {
            "start-prepare" or "start-press" => ShellPoint.Start,
            "registered-start-all-prepare" or "registered-start-all-press" =>
                ShellPoint.RegisteredStartAll,
            "registered-start-pinned-prepare" or "registered-start-pinned-press" =>
                ShellPoint.RegisteredStartPinned,
            "category-prepare" or "category-press" => ShellPoint.OtherCategory,
            _ => null,
        };

    private static string CheckStart(NativeTaskbarPoint native, ShellHit hit, ShellPoint target)
    {
        bool SameSurface() =>
            ShellSurface.Owner(hit.Window) == ShellSurface.Start
            && NativeHitRoot(hit.Position) == hit.Window;
        if (!SameSurface())
            return "start-surface-changed";
        return native.StartProblem(hit, target)
            ?? (SameSurface() ? "matched" : "start-surface-changed");
    }

    private static string CheckSearch(NativeTaskbarPoint native, ShellHit hit)
    {
        bool SameSurface() =>
            hit.Window == GetForegroundWindow()
            && ShellSurface.Owner(hit.Window) == ShellSurface.Search
            && NativeHitRoot(hit.Position) == hit.Window;
        if (!SameSurface())
            return "search-surface-changed";
        return native.SearchProblem(hit) ?? (SameSurface() ? "matched" : "search-surface-changed");
    }

    private static string CheckButton(NativeTaskbarPoint native, ShellHit hit)
    {
        if (!TargetsTray(hit))
            return "taskbar-point-recipient-changed";
        return native.Problem(hit)
            ?? (TargetsTray(hit) ? "matched" : "taskbar-point-recipient-changed");
    }

    private static bool IsTray(nint window) =>
        window != 0 && window == FindWindowW("Shell_TrayWnd", null);

    private static bool TargetsTray(ShellHit hit) =>
        IsTray(hit.Window) && NativeHitRoot(hit.Position) == hit.Window;

    private static nint NativeHitRoot(Point point) =>
        GetAncestor(WindowFromPhysicalPoint(point), 2);
}
