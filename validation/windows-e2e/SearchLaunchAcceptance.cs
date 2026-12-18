using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Point = E2EWin32.Point;

// Drives one real Search click through the isolated helper. The observer and
// the inspection worker are separate so that the test never primes its cache.
internal sealed class SearchLaunchAcceptance : IDisposable
{
    private readonly string helper;
    private readonly string scope = $@"Local\ShortcutExpertE2E-{Guid.NewGuid():N}";
    private readonly EventWaitHandle armed;
    private Process? observer;
    private Process? scanner;
    private EventWaitHandle? changed;
    private readonly Guid scannerId = Guid.NewGuid();
    private bool resultsChanged;
    private readonly List<JsonElement> candidates = [];
    internal Dictionary<string, int> DiagnosticCounts { get; } = new();

    internal static string? Tool(string route) =>
        route switch
        {
            "search-explorer-click" => "explorer",
            "search-settings-click" => "settings",
            "search-task-manager-click" => "task-manager",
            _ => null,
        };

    internal SearchLaunchAcceptance()
    {
        helper = Environment.GetEnvironmentVariable("COACH_E2E_SEARCH_HELPER") ?? "";
        if (!Path.IsPathFullyQualified(helper) || Path.GetFileName(helper) != "WindowObserver.exe")
            throw new InvalidOperationException("search-test-helper-required");
        armed = new(true, EventResetMode.ManualReset, scope);
    }

    internal async Task Start()
    {
        var start = StartInfo("--window-validation-consented");
        start.Environment["COACH_E2E_SCOPE"] = scope;
        start.Environment["COACH_E2E_FIXTURE_PID"] = Environment.ProcessId.ToString();
        start.Environment["COACH_TEST_DATA_DIR"] = Path.GetDirectoryName(helper);
        observer = Process.Start(start) ?? throw new InvalidOperationException();
        await ReadUntil("ready");
        await observer.StandardInput.WriteLineAsync(
            """{"command":"start","protocolVersion":2,"generation":1,"requestId":1}"""
        );
        await ReadUntil("started");
    }

    internal async Task<JsonElement[]> Finish()
    {
        if (observer is null)
            return [];
        await observer.StandardInput.WriteLineAsync("""{"command":"stop","requestId":2}""");
        await ReadUntil("stopped");
        return candidates.ToArray();
    }

    internal EventWaitHandle? Permit(nint host, Point point) =>
        SearchClickPermit.Issue(scope, host, point.X, point.Y);

    internal async Task<Point?> Locate(nint host, string app)
    {
        changed ??= new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            $@"Local\ShortcutExpert-Search-{scannerId:N}"
        );
        scanner ??=
            Process.Start(StartInfo($"--search-launch-worker {Environment.ProcessId}"))
            ?? throw new InvalidOperationException();
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!deadline.IsCancellationRequested)
            {
                _ = changed.WaitOne(0);
                resultsChanged = false;
                await scanner.StandardInput.WriteLineAsync($"{host.ToInt64()} {scannerId:N}");
                var line = await scanner.StandardOutput.ReadLineAsync(deadline.Token);
                if (line is null || line.Length > 32768)
                    return null;
                using var response = JsonDocument.Parse(line);
                if (Target(response.RootElement, app) is { } match && Current())
                    return match;
                await Task.Delay(100, deadline.Token);
            }
            return null;
        }
        catch (OperationCanceledException)
        {
            StopScanner();
            return null;
        }
    }

    internal bool Current()
    {
        resultsChanged |= changed?.WaitOne(0) == true;
        return !resultsChanged && scanner is { HasExited: false };
    }

    private void StopScanner()
    {
        if (scanner is null)
            return;
        Stop(scanner);
        scanner.Dispose();
        scanner = null;
    }

    private static Point? Target(JsonElement response, string app)
    {
        var view = response.GetProperty("View");
        if (view.ValueKind != JsonValueKind.Object)
            return null;
        var rows = view.GetProperty("Rows").EnumerateArray().Select(ReadRow).ToArray();
        var wanted = rows.Where(row => row.App == app).Take(2).ToArray();
        if (wanted is not [var item])
            return null;
        var point = new Point(
            item.Bounds.Left + item.Bounds.Width / 2,
            item.Bounds.Top + item.Bounds.Height / 2
        );
        return rows.Count(row => row.Bounds.Contains(point.X, point.Y)) == 1 ? point : null;
    }

    private static (Rectangle Bounds, string? App) ReadRow(JsonElement row)
    {
        var bounds = row.GetProperty("Bounds");
        return (
            Rectangle.FromLTRB(
                bounds.GetProperty("Left").GetInt32(),
                bounds.GetProperty("Top").GetInt32(),
                bounds.GetProperty("Right").GetInt32(),
                bounds.GetProperty("Bottom").GetInt32()
            ),
            row.GetProperty("App").GetString()
        );
    }

    private async Task ReadUntil(string marker)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (
            await observer!.StandardOutput.ReadLineAsync(deadline.Token) is { Length: < 32768 } line
        )
        {
            using var message = JsonDocument.Parse(line);
            var type = message.RootElement.GetProperty("type").GetString();
            if (type == marker)
                return;
            if (type is "candidate" && candidates.Count < 8)
                candidates.Add(message.RootElement.Clone());
            if (type == "window-diagnostics")
                ReadDiagnosticCounts(message.RootElement);
        }
        throw new InvalidOperationException("search-test-observer-stopped");
    }

    private void ReadDiagnosticCounts(JsonElement message)
    {
        if (!message.TryGetProperty("counts", out var counts))
            return;
        foreach (var count in counts.EnumerateObject().Where(count => SearchDiagnostic(count.Name)))
            if (count.Value.TryGetInt32(out int value) && value > 0)
                DiagnosticCounts[count.Name] = value;
    }

    private static bool SearchDiagnostic(string key) =>
        key.StartsWith("Search", StringComparison.Ordinal)
        || key.StartsWith("ShellLaunch", StringComparison.Ordinal)
        || key is "E2EMouseProcessed" or "InjectedButtonObserved";

    private ProcessStartInfo StartInfo(string arguments) =>
        new(helper, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };

    private static void Stop(Process process)
    {
        process.StandardInput.Close();
        if (!process.WaitForExit(1000))
            process.Kill();
        process.WaitForExit();
    }

    public void Dispose()
    {
        StopScanner();
        changed?.Dispose();
        if (observer is not null)
        {
            Stop(observer);
            observer.Dispose();
        }
        armed.Dispose();
    }
}
