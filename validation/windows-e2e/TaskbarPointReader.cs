using System.Windows.Forms;
using ShortcutExpert.Detection;
using static E2EWin32;
using Point = E2EWin32.Point;

internal enum ShellPoint
{
    Taskbar,
    Start,
    OtherCategory,
}

internal sealed class TaskbarPointReader(string appId, ShellPoint target = ShellPoint.Taskbar)
    : IDisposable
{
    internal const string WorkerMode = "--native-taskbar-point-worker";
    private const string AppPrefix = "local.shortcut-expert-e2e.";
    private readonly UiaWorker worker = new(WorkerMode, 96);
    private bool ready;
    private bool abandoned;

    private nint numberBar;
    private Task<(string? Problem, long ConfirmedAt)>? numberCheck;

    internal string? PrepareNumber(int slot, bool empty)
    {
        numberBar = FindWindowW("Shell_TrayWnd", null);
        if (numberBar == 0 || slot is < 1 or > 10 || empty && slot != 10)
            return "taskbar-number-unconfirmed";
        var command = $"number {numberBar.ToInt64()} {slot} {(empty ? 1 : 0)} {appId}";
        if (Run(command, true) is { } problem)
            return problem;
        // Listing all buttons can take longer than a hook may wait. Begin the
        // second read before launching the CLI and expire it on slow launches.
        numberCheck = Task.Run(async () =>
        {
            var reply = await worker.Read<string>(command, startIfMissing: false);
            var issue = reply == "matched" ? null : reply ?? "taskbar-number-unconfirmed";
            return (issue, Environment.TickCount64);
        });
        return null;
    }

    internal string? CheckNumber()
    {
        if (numberCheck == null || !numberCheck.Wait(110))
            return "taskbar-number-pending";
        var (problem, at) = numberCheck.Result;
        if (Environment.TickCount64 - at > 600 || FindWindowW("Shell_TrayWnd", null) != numberBar)
            return "taskbar-number-expired";
        return problem;
    }

    internal string? Prepare(nint tray, Point point)
    {
        string? problem = Query(tray, point, preflight: true);
        ready = problem is null;
        return problem;
    }

    internal string? Problem(nint tray, Point point) =>
        ready ? Query(tray, point, preflight: false) : "taskbar-point-worker-unconfirmed";

    private string? Query(nint tray, Point point, bool preflight)
    {
        if (abandoned)
            return "taskbar-point-worker-unconfirmed";
        string mode = preflight ? "prepare" : "press";
        mode = target switch
        {
            ShellPoint.Start => "start-" + mode,
            ShellPoint.OtherCategory => "category-" + mode,
            _ => mode,
        };
        string command = $"{mode} {tray.ToInt64()} {point.X} {point.Y} {appId}";
        return Run(command, preflight);
    }

    private string? Run(string command, bool preflight)
    {
        if (abandoned)
            return "taskbar-point-worker-unconfirmed";
        // No startup, pipe continuation or worker retirement runs on the hook thread.
        var query = Task.Run(() => worker.Read<string>(command, startIfMissing: preflight));
        if (!query.Wait(preflight ? 1500 : 110))
        {
            abandoned = true;
            return preflight ? "taskbar-point-preflight-timeout" : "taskbar-point-press-timeout";
        }
        string result = query.Result ?? "taskbar-point-worker-unconfirmed";
        return result == "matched" ? null : result;
    }

    public void Dispose() => worker.Dispose();

    internal static int RunWorker(int parentId)
    {
        // WPF UI Automation changes which proxy the tray point query uses in this process.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        NativeTaskbarPoint? native = null;
        return UiaWorker.Run(
            parentId,
            command => Inspect(native ??= new(), command),
            () => native?.Dispose()
        );
    }

    private static string Inspect(NativeTaskbarPoint native, string command)
    {
        if (command.Split(' ') is not [var mode, var handle, var x, var y, var appId])
            return "taskbar-point-invalid-request";
        if (
            mode
                is not (
                    "prepare"
                    or "press"
                    or "number"
                    or "start-prepare"
                    or "start-press"
                    or "category-prepare"
                    or "category-press"
                )
            || !IsTestApp(appId)
        )
            return "taskbar-point-invalid-request";
        if (ParsePlacement(handle, x, y) is not { } placement)
            return "taskbar-point-invalid-request";
        bool category = mode.StartsWith("category-", StringComparison.Ordinal);
        if (category || mode.StartsWith("start-", StringComparison.Ordinal))
        {
            var (host, where) = placement;
            if (ShellSurface.Owner(host) != ShellSurface.Start || NativeHitRoot(where) != host)
                return "start-surface-changed";
            var fixture = new ShellFixture(Guid.ParseExact(appId[AppPrefix.Length..], "N"));
            return native.StartProblem(
                    where,
                    category ? null : fixture.Label,
                    mode.EndsWith("-prepare", StringComparison.Ordinal)
                ) ?? (NativeHitRoot(where) == host ? "matched" : "start-surface-changed");
        }
        if (mode == "number")
        {
            var (bar, choice) = placement;
            if (bar == 0 || bar != FindWindowW("Shell_TrayWnd", null))
                return "taskbar-number-unconfirmed";
            return native.NumberProblem(bar, choice.X, choice.Y == 1, appId) ?? "matched";
        }
        return CheckButton(native, placement, appId, mode == "prepare");
    }

    private static string CheckButton(
        NativeTaskbarPoint native,
        (nint Tray, Point Position) placement,
        string appId,
        bool prepare
    )
    {
        var (tray, point) = placement;
        if (!TargetsTray(point, tray))
            return "taskbar-point-recipient-changed";
        try
        {
            string? problem = native.Problem(tray, point, appId, prepare);
            return problem
                ?? (TargetsTray(point, tray) ? "matched" : "taskbar-point-recipient-changed");
        }
        catch (Exception)
        {
            return "taskbar-point-worker-unconfirmed";
        }
    }

    private static (nint Tray, Point Position)? ParsePlacement(string tray, string x, string y)
    {
        if (!nint.TryParse(tray, out nint handle))
            return null;
        if (!int.TryParse(x, out int px))
            return null;
        if (!int.TryParse(y, out int py))
            return null;
        return (handle, new(px, py));
    }

    private static bool TargetsTray(Point point, nint tray)
    {
        if (tray == 0)
            return false;
        if (tray != FindWindowW("Shell_TrayWnd", null))
            return false;
        return NativeHitRoot(point) == tray;
    }

    private static nint NativeHitRoot(Point point) =>
        GetAncestor(WindowFromPhysicalPoint(point), 2);

    private static bool IsTestApp(string appId) =>
        appId.StartsWith(AppPrefix, StringComparison.Ordinal)
        && Guid.TryParseExact(appId.AsSpan(AppPrefix.Length), "N", out _);
}
