using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using static NativeMethods;
using Point = NativeMethods.Point;

// All mutable state lives on the helper's message thread. No raw input leaves this class.
internal sealed class SnapInvocationObserver(
    CandidateSink protocol,
    Func<int> transaction,
    Func<long> now,
    Func<SnapSettings>? readSettings = null
) : IDisposable
{
    private readonly Func<SnapSettings> settingsReader = readSettings ?? ReadSettings;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    private SnapKeys keys = new();
    private readonly SnapDwell dwell = new();
    private int generation;
    private SnapSettings settings;
    private long settingsAt;
    private bool physicalMouse;

    private sealed record KeyInvocation(
        nint Window,
        uint Process,
        long At,
        int Transaction,
        SnapSettings Settings
    );

    private readonly record struct HoverTarget(
        nint Window,
        uint Process,
        string? Source,
        bool Exit
    );

    private readonly record struct HoverGeometry(
        nint Window,
        uint Process,
        Point Point,
        Rect Bounds,
        Rect Button,
        string? Source
    );

    private KeyInvocation? pending;
    private static readonly int[] neutralKeys =
    [
        0x5b,
        0x5c,
        0x5a,
        0x10,
        0x11,
        0x12,
        0xa0,
        0xa1,
        0xa2,
        0xa3,
        0xa4,
        0xa5,
    ];

    internal void Start(int epoch)
    {
        Stop();
        generation = epoch;
        settings = settingsReader();
        settingsAt = now();
        keys.ObserveNeutral(neutralKeys.All(key => GetAsyncKeyState(key) >= 0));
        timer.Tick += Tick;
        timer.Start();
    }

    internal void Stop()
    {
        timer.Stop();
        timer.Tick -= Tick;
        generation = 0;
        pending = null;
        physicalMouse = false;
        keys = new();
        dwell.Reset();
    }

    internal void Key(uint key, bool down, uint flags)
    {
        if (generation == 0)
            return;
        bool injected = (flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;
        bool otherKeyPressed = down && key != 0x5a;
        if (injected || otherKeyPressed)
            pending = null;
        if (keys.Step(key, down, injected))
            PrepareKeyInvocation();
    }

    private void PrepareKeyInvocation()
    {
        nint window = GetAncestor(GetForegroundWindow(), GA_ROOT);
        long at = now();
        if (settings.Key != true || at - settingsAt > 200)
            return;
        if (EligibleProcess(new(window)) is not uint pid)
            return;
        if (ModifiersReleased())
            pending = new(window, pid, at, transaction(), settings);
    }

    private static bool ModifiersReleased() =>
        GetAsyncKeyState(VK_CONTROL) >= 0
        && GetAsyncKeyState(VK_MENU) >= 0
        && GetAsyncKeyState(VK_SHIFT) >= 0;

    internal void Mouse(nint message, uint flags)
    {
        if (generation == 0)
            return;
        bool injected = (flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0;
        if (!injected && message == 0x200)
        {
            physicalMouse = true;
            return;
        }
        if (injected)
            physicalMouse = false;
        dwell.Step(0, now());
        pending = null;
    }

    private static object? Setting(string path, string name, RegistryValueKind kind)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            return key?.GetValueKind(name) == kind ? key.GetValue(name) : null;
        }
        catch
        {
            return null;
        }
    }

    private static SnapSettings ReadSettings()
    {
        bool success = SystemParametersInfoW(0x82, 0, out int value, 0);
        return SnapSettings.Resolve(
            success && value is 0 or 1 ? value == 1 : null,
            Setting(@"Control Panel\Desktop", "WindowArrangementActive", RegistryValueKind.String),
            Setting(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                "EnableSnapAssistFlyout",
                RegistryValueKind.DWord
            )
        );
    }

    private readonly record struct SnapWindow(nint Handle);

    private static bool IsShellWindow(SnapWindow target) =>
        target.Handle == GetDesktopWindow() || target.Handle == GetShellWindow();

    private static readonly HashSet<string> shellClasses = new(StringComparer.Ordinal)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
    };

    private static string? WindowClass(SnapWindow target)
    {
        var name = new StringBuilder(256);
        return GetClassNameW(target.Handle, name, name.Capacity) != 0 ? name.ToString() : null;
    }

    private static bool IsVisibleRoot(SnapWindow target)
    {
        if (GetAncestor(target.Handle, GA_ROOT) != target.Handle || IsShellWindow(target))
            return false;
        return IsWindowVisible(target.Handle) && !IsIconic(target.Handle);
    }

    private static bool HasMaximizeStyle(SnapWindow target)
    {
        const long child = 0x40000000;
        const long maximizeBox = 0x10000;
        const long thickFrame = 0x40000;
        const long required = maximizeBox | thickFrame;
        long style = GetWindowStyle(target.Handle, GWL_STYLE).ToInt64();
        return (style & (child | required)) == required;
    }

    private static uint? EligibleProcess(SnapWindow target)
    {
        if (target.Handle == 0 || !IsVisibleRoot(target))
            return null;
        if (WindowClass(target) is not { } name || shellClasses.Contains(name))
            return null;
        if (!HasMaximizeStyle(target))
            return null;
        return ReadCandidateProcess(target);
    }

    private static uint? ReadCandidateProcess(SnapWindow target) =>
        GetWindowThreadProcessId(target.Handle, out uint pid) != 0
        && pid != 0
        && pid != Environment.ProcessId
        && Observer.OrdinaryProcess(pid)
            ? pid
            : null;

    private void Tick(object? sender, EventArgs args) => Sample();

    internal void Sample()
    {
        if (generation == 0)
            return;
        try
        {
            keys.ObserveNeutral(neutralKeys.All(key => GetAsyncKeyState(key) >= 0));
            SnapSettings current = RefreshSettings();
            CompleteKey(current);
            PollHover(current);
        }
        catch
        {
            pending = null;
            dwell.Step(0, now());
        }
    }

    private SnapSettings RefreshSettings()
    {
        SnapSettings current = settingsReader();
        if (current != settings)
        {
            pending = null;
            dwell.Step(0, now());
        }
        settings = current;
        settingsAt = now();
        return current;
    }

    private void CompleteKey(SnapSettings current)
    {
        var key = pending;
        pending = null;
        if (key is null || now() - key.At is < 0 or > 200)
            return;
        if (key.Settings != current || current.Key != true)
            return;
        if (EligibleProcess(new(key.Window)) != key.Process)
            return;
        if (settingsReader() != current)
            return;
        protocol.Invocation(
            generation,
            key.Transaction,
            "key",
            new(true, true, true, null, 0, now() - key.At, DisplayContext.Monitor(key.Window))
        );
    }

    private void PollHover(SnapSettings current)
    {
        nint previous = SetThreadDpiAwarenessContext(-4);
        if (previous == 0)
        {
            dwell.Step(0, now());
            return;
        }
        try
        {
            SampleHover(current, ReadHoverTarget());
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
        }
    }

    private HoverTarget ReadHoverTarget()
    {
        if (!GetPhysicalCursorPos(out Point point))
            return default;
        nint window = GetAncestor(WindowFromPoint(point), GA_ROOT);
        if (EligibleProcess(new(window)) is not uint pid || !GetWindowRect(window, out Rect bounds))
            return new(0, 0, null, KnownOutside(window));
        if (!WindowCaption.Read(window, out TitleInfo title))
            return new(0, 0, null, KnownOutside(window));
        string? source = SnapGeometry.Source(
            title.Bounds[2],
            title.Bounds[3],
            title.Bounds[5],
            bounds
        );
        var geometry = new HoverGeometry(window, pid, point, bounds, title.Bounds[3], source);
        return ConfirmHover(geometry, HoverHit(geometry, title));
    }

    private static bool? HoverHit(HoverGeometry geometry, TitleInfo title) =>
        geometry.Source switch
        {
            "title-rect" => (title.State[3] & 0x18001) == 0
                && SnapGeometry.Contains(geometry.Button, geometry.Point),
            "hit-fallback" => Hit(geometry.Window, geometry.Point),
            _ => null,
        };

    private static HoverTarget ConfirmHover(HoverGeometry geometry, bool? hit)
    {
        if (hit is null || !GetPhysicalCursorPos(out Point after))
            return default;
        if (!HoverGeometryUnchanged(geometry, after))
            return default;
        if (hit == true)
            return new(geometry.Window, geometry.Process, geometry.Source, false);
        bool exit =
            geometry.Source != "title-rect" || !SnapGeometry.Contains(geometry.Button, after);
        return new(0, 0, geometry.Source, exit);
    }

    private static bool HoverGeometryUnchanged(HoverGeometry geometry, Point after)
    {
        nint window = geometry.Window;
        if (GetAncestor(WindowFromPoint(after), GA_ROOT) != window)
            return false;
        if (!GetWindowRect(window, out Rect end) || !geometry.Bounds.Equals(end))
            return false;
        if (EligibleProcess(new(window)) != geometry.Process)
            return false;
        return geometry.Source == "title-rect"
            ? SnapGeometry.Contains(geometry.Button, geometry.Point)
                == SnapGeometry.Contains(geometry.Button, after)
            : geometry.Point.Equals(after);
    }

    private bool HoverSettingsVerified(HoverTarget target, bool buttons, SnapSettings current)
    {
        // OFF/unknown must not rearm an already counted dwell. A confirmed geometric exit may.
        if (target.Window == 0 || buttons)
            return true;
        if (!physicalMouse || current.Hover != true)
            return true;
        return settingsReader() == current;
    }

    private void SampleHover(SnapSettings current, HoverTarget target)
    {
        bool buttons = new[] { 1, 2, 4, 5, 6 }.Any(key => GetAsyncKeyState(key) < 0);
        bool verified = HoverSettingsVerified(target, buttons, current);
        long at = now();
        if (
            !dwell.Sample(
                target.Window,
                at,
                target.Exit,
                buttons,
                physicalMouse,
                current.Hover,
                target.Process,
                verified
            )
        )
            return;
        protocol.Invocation(
            generation,
            transaction(),
            "mouse",
            new(
                true,
                true,
                true,
                target.Source,
                dwell.Duration(at),
                0,
                DisplayContext.Monitor(target.Window)
            )
        );
    }

    private static bool? Hit(nint window, Point point)
    {
        if (
            point.X is < short.MinValue or > short.MaxValue
            || point.Y is < short.MinValue or > short.MaxValue
        )
            return null;
        int packed = (point.Y << 16) | (point.X & 0xffff);
        return
            SendMessageTimeoutW(
                window,
                WM_NCHITTEST,
                0,
                packed,
                SMTO_ABORTIFHUNG,
                30,
                out nuint result
            ) == 0
            ? null
            : (int)result == HTMAXBUTTON;
    }

    private bool KnownOutside(nint window)
    {
        if (window == 0)
            return false;
        if (IsShellWindow(new(window)))
            return true;
        if (WindowClass(new(window)) is { } name && shellClasses.Contains(name))
            return true;
        // A stable different root proves exit even if that window has no maximize button.
        if (window == dwell.Resident || !IsWindowVisible(window))
            return false;
        return PointerOverKnownRoot(window);
    }

    private static bool PointerOverKnownRoot(nint window)
    {
        if (GetWindowThreadProcessId(window, out uint pid) == 0 || pid == 0)
            return false;
        return GetPhysicalCursorPos(out Point point)
            && GetAncestor(WindowFromPoint(point), GA_ROOT) == window;
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }
}
