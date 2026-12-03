using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Forms;
using static E2EWin32;
using Point = E2EWin32.Point;

internal sealed class Target : Form
{
    private readonly Panel surface;
    private readonly DriverCommands commands;
    private Point click;
    private volatile bool automationWindow;
    private int rightClicks,
        doubleClicks;

    internal Target(DriverCommands commands)
    {
        this.commands = commands;
        Text = "Shortcut Expert E2E fixture";
        ClientSize = new System.Drawing.Size(520, 320);
        StartPosition = FormStartPosition.CenterScreen;
        surface = new ClickSurface { Dock = DockStyle.Fill };
        surface.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
                rightClicks++;
        };
        surface.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                doubleClicks++;
        };
        Controls.Add(surface);
    }

    internal void Inspect(nint desktop)
    {
        nint window = Handle;
        new Thread(() =>
        {
            if (!SetThreadDesktop(desktop))
                return;
            try
            {
                automationWindow =
                    AutomationElement.FromHandle(window).Current.ControlType == ControlType.Window;
            }
            catch (Exception) { }
        })
        {
            IsBackground = true,
        }.Start();
    }

    internal string Prepare()
    {
        nint window = Handle;
        if (!Activate(window))
            return "target-not-foreground";
        if (!Neutral())
            return "input-not-neutral";
        if (IsZoomed(window))
            return "target-already-maximized";
        return "target-ready";
    }

    private static bool Activate(nint window)
    {
        if (GetForegroundWindow() == window)
            return true;
        SetActiveWindow(window);
        SetForegroundWindow(window);
        return GetForegroundWindow() == window;
    }

    private Point ClientPoint()
    {
        var point = surface.PointToScreen(new System.Drawing.Point(120, 100));
        return new(point.X, point.Y);
    }

    internal string Position(FixtureAction action, DriverSettings settings)
    {
        nint window = Handle;
        if (InputIssue(window, settings) is { } issue)
            return issue;
        Point? chosen = action == FixtureAction.Maximize ? MaximizePoint(window) : ClientPoint();
        if (chosen is not { } point)
            return "maximize-button-unavailable";
        click = point;
        return QueueCursor(point, settings);
    }

    private string QueueCursor(Point point, DriverSettings settings) =>
        commands.SendWhileRunning(() => SendCursor(point, settings));

    private static string SendCursor(Point point, DriverSettings settings)
    {
        int x = Normalize(point.X, GetSystemMetrics(76), GetSystemMetrics(78));
        int y = Normalize(point.Y, GetSystemMetrics(77), GetSystemMetrics(79));
        if (x < 0 || y < 0)
            return "cursor-position-unavailable";
        if (InputDesktopName() != settings.Desktop)
            return "desktop-changed";
        return Send([Input.Motion(new(x, y), settings.Marker)]) == 1
            ? "cursor-positioned"
            : "cursor-position-unavailable";
    }

    private static int Normalize(int position, int origin, int extent)
    {
        long offset = (long)position - origin;
        if (offset < 0 || offset >= extent)
            return -1;
        return (int)((offset * 65536 + 32768) / extent);
    }

    private static Point? MaximizePoint(nint window)
    {
        if (MaximizeBounds(window) is { } button)
            return new(
                button.Left + (button.Right - button.Left) / 2,
                button.Top + (button.Bottom - button.Top) / 2
            );
        if (!GetWindowRect(window, out Rect frame))
            return null;
        int scale = (int)GetDpiForWindow(window);
        for (int dipY = 14; dipY <= 28; dipY += 7)
        for (int dipX = 50; dipX <= 115; dipX += 5)
        {
            Point point = new(frame.Right - dipX * scale / 96, frame.Top + dipY * scale / 96);
            if (Hit(window, point) == 9)
                return point;
        }
        return null;
    }

    private static Rect? MaximizeBounds(nint window)
    {
        var title = new TitleBarInfo
        {
            Size = (uint)Marshal.SizeOf<TitleBarInfo>(),
            State = new uint[6],
            Bounds = new Rect[6],
        };
        ReadTitleBar(window, 0x33f, 0, ref title);
        Rect button = title.Bounds[3];
        return
            (title.State[3] & 0x18001) == 0
            && button.Right > button.Left
            && button.Bottom > button.Top
            ? button
            : null;
    }

    private static nint Hit(nint window, Point point) =>
        SendMessageW(window, 0x84, 0, (point.X & 65535) | (point.Y << 16));

    private string? PointIssue(nint window, FixtureAction action)
    {
        if (!GetPhysicalCursorPos(out Point position) || position != click)
            return "cursor-position-mismatch";
        if (GetAncestor(WindowFromPhysicalPoint(click), 2) != window)
            return "target-hit-mismatch";
        if (
            !(action == FixtureAction.Maximize ? OnMaximizeButton(window) : Hit(window, click) == 1)
        )
            return "target-region-mismatch";
        return null;
    }

    private bool OnMaximizeButton(nint window)
    {
        if (MaximizeBounds(window) is not { } button)
            return Hit(window, click) == 9;
        return click.X >= button.Left
            && click.X < button.Right
            && click.Y >= button.Top
            && click.Y < button.Bottom;
    }

    internal string Act(FixtureAction action, DriverSettings settings)
    {
        if (InputIssue(Handle, settings) is { } issue)
            return issue;
        if (action == FixtureAction.Close)
            return SendClose(settings);
        if (PointIssue(Handle, action) is { } rejection)
            return rejection;
        return SendMouse(action, settings);
    }

    private static string? InputIssue(nint window, DriverSettings settings)
    {
        if (InputDesktopName() != settings.Desktop)
            return "desktop-changed";
        if (GetForegroundWindow() != window)
            return "target-not-foreground";
        if (!Neutral())
            return "input-not-neutral";
        return null;
    }

    private string SendClose(DriverSettings settings)
    {
        nuint marker = settings.Marker;
        return SendBatch(
            [
                Input.Key(0x12, false, marker),
                Input.Key(0x73, false, marker),
                Input.Key(0x73, true, marker),
                Input.Key(0x12, true, marker),
            ],
            settings.Desktop
        );
    }

    private string SendMouse(FixtureAction action, DriverSettings settings)
    {
        bool right = action == FixtureAction.Right;
        Input down = Input.Mouse(right ? 8u : 2u, settings.Marker);
        Input up = Input.Mouse(right ? 16u : 4u, settings.Marker);
        return SendBatch(
            action == FixtureAction.Double ? [down, up, down, up] : [down, up],
            settings.Desktop
        );
    }

    internal string? Eligibility()
    {
        nint window = Handle;
        if (GetAncestor(window, 2) != window)
            return "fixture-not-root";
        if (GetWindow(window, 4) != 0)
            return "fixture-has-owner";
        if (window == GetDesktopWindow() || window == GetShellWindow())
            return "fixture-is-desktop-surface";
        return IsWindowVisible(window) && !IsIconic(window) ? null : "fixture-not-visible";
    }

    private string SendBatch(Input[] inputs, string desktop) =>
        commands.SendWhileRunning(() => InsertBatch(inputs, desktop));

    private static string InsertBatch(Input[] inputs, string desktop)
    {
        if (InputDesktopName() != desktop)
            return "desktop-changed";
        uint sent = Send(inputs);
        if (sent == inputs.Length)
            return "injected";
        return ReleasePartial(ReleasesFor(inputs, sent), desktop)
            ? "input-rejected"
            : "input-release-unconfirmed";
    }

    private static Input[] ReleasesFor(Input[] inputs, uint sent)
    {
        if (sent == 0)
            return [];
        if (inputs[0].Type == 1)
            return sent == 2 ? [inputs[2], inputs[3]] : [inputs[3]];
        return sent % 2 == 0 ? [] : [inputs[1]];
    }

    private static bool ReleasePartial(Input[] pending, string desktop)
    {
        // SendInput reports the count inserted. Retry only releases that were not inserted.
        for (int attempt = 0; attempt < 2 && pending.Length > 0; attempt++)
        {
            if (InputDesktopName() != desktop)
                return false;
            pending = pending[(int)Send(pending)..];
        }
        return pending.Length == 0;
    }

    internal object Result(nint window, FixtureAction action) =>
        new
        {
            automationWindow,
            rightClicks,
            doubleClicks,
            matched = action switch
            {
                FixtureAction.Close => !IsWindowVisible(window),
                FixtureAction.Maximize => IsZoomed(window),
                FixtureAction.Right => rightClicks == 1 && NormalVisible(window),
                FixtureAction.Double => doubleClicks == 1 && NormalVisible(window),
                _ => false,
            },
        };

    private static bool NormalVisible(nint window) =>
        IsWindowVisible(window) && !IsZoomed(window) && !IsIconic(window);

    private sealed class ClickSurface : Panel
    {
        internal ClickSurface() =>
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
    }
}
