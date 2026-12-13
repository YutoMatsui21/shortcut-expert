using System.Runtime.InteropServices;
using System.Windows.Forms;
using static E2EWin32;
using Point = E2EWin32.Point;

internal sealed class Target : Form
{
    private readonly FixtureAction action;
    private readonly Panel surface = new ClickSurface { Dock = DockStyle.Fill };
    private int rightClicks,
        doubleClicks;
    private System.Drawing.Rectangle workArea;
    private string? destinationMonitor;

    internal Target(FixtureAction action)
    {
        this.action = action;
        Text = "Shortcut Expert E2E fixture";
        ClientSize = new System.Drawing.Size(520, 320);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = action != FixtureAction.Taskbar;
        if (action == FixtureAction.Restore)
            WindowState = FormWindowState.Maximized;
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

    internal string Prepare()
    {
        nint window = Handle;
        Activate(window);
        return Issue(window) ?? "target-ready";
    }

    internal static void Activate(nint window)
    {
        if (GetForegroundWindow() != window)
        {
            SetActiveWindow(window);
            SetForegroundWindow(window);
            if (GetForegroundWindow() != window && Neutral())
                ActivateFromForeground(window);
        }
    }

    private static void ActivateFromForeground(nint window)
    {
        uint calling = GetCurrentThreadId();
        uint foreground = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        if (
            foreground == 0
            || foreground == calling
            || !AttachThreadInput(calling, foreground, true)
        )
            return;
        try
        {
            SetForegroundWindow(window);
        }
        finally
        {
            AttachThreadInput(calling, foreground, false);
        }
    }

    internal bool PositionForMonitorMove()
    {
        var monitors = Screen.AllScreens.OrderBy(screen => screen.Bounds.Left).ToArray();
        if (
            monitors.Length != 2
            || monitors[0].Bounds.Right != monitors[1].Bounds.Left
            || monitors[0].Bounds.Top != monitors[1].Bounds.Top
        )
            return false;
        var left = monitors[0].WorkingArea;
        if (left.Width < Width || left.Height < Height)
            return false;
        StartPosition = FormStartPosition.Manual;
        Location = new(left.Left + (left.Width - Width) / 2, left.Top + (left.Height - Height) / 2);
        destinationMonitor = monitors[1].DeviceName;
        return true;
    }

    internal string? Plan(int slot, out string arguments, out Point? point)
    {
        arguments = "";
        point = null;
        nint window = Handle;
        if (Issue(window) is { } issue)
            return issue;
        workArea = Screen.FromHandle(window).WorkingArea;
        string? keys = action switch
        {
            FixtureAction.Close => "alt+f4",
            FixtureAction.Switch => "alt+tab",
            FixtureAction.Restore => "win+down",
            FixtureAction.SnapLeft => "win+left",
            FixtureAction.SnapRight => "win+right",
            FixtureAction.MoveRight => "win+shift+right",
            FixtureAction.Taskbar => $"win+{slot % 10}",
            _ => null,
        };
        if (keys is not null)
        {
            arguments = $"send-keys {keys} --via send-input --allow-system-keys";
            return null;
        }
        if (action == FixtureAction.QuarterLeft)
        {
            if (CaptionPoint(window) is not { } caption)
                return "caption-unavailable";
            if (GetAncestor(WindowFromPhysicalPoint(caption), 2) != window)
                return "target-hit-mismatch";
            point = caption;
            arguments =
                $"drag \"{caption.X},{caption.Y}\" \"{workArea.Left + 1},{workArea.Top + 1}\" --hold-ms 80 --dwell-ms 450";
            return null;
        }
        if (action == FixtureAction.Maximize)
        {
            if (MaximizePoint(window) is not { } maximize)
                return "maximize-button-unavailable";
            point = maximize;
        }
        else
        {
            var client = surface.PointToScreen(new System.Drawing.Point(120, 100));
            point = new(client.X, client.Y);
        }
        if (GetAncestor(WindowFromPhysicalPoint(point.Value), 2) != window)
            return "target-hit-mismatch";
        string option =
            action == FixtureAction.Right ? " --right"
            : action == FixtureAction.Double ? " --double"
            : "";
        arguments = $"click --at {point.Value.X},{point.Value.Y}{option}";
        return null;
    }

    private string? Issue(nint window)
    {
        if (InputDesktopName() != "Default")
            return "desktop-changed";
        if (GetForegroundWindow() != window)
            return "target-not-foreground";
        if (!Neutral())
            return "input-not-neutral";
        return
            IsWindowVisible(window)
            && !IsIconic(window)
            && (IsZoomed(window) == (action == FixtureAction.Restore))
            ? null
            : "fixture-in-unexpected-state";
    }

    private static Point? CaptionPoint(nint window)
    {
        if (!GetWindowRect(window, out var frame))
            return null;
        int center = frame.Left + (frame.Right - frame.Left) / 2;
        int scale = (int)GetDpiForWindow(window);
        for (int offset = 12; offset <= 36; offset += 3)
        {
            Point candidate = new(center, frame.Top + offset * scale / 96);
            if (SendMessageW(window, 0x84, 0, (candidate.X & 65535) | (candidate.Y << 16)) == 2)
                return candidate;
        }
        return null;
    }

    private static Point? MaximizePoint(nint window)
    {
        var title = new TitleBarInfo
        {
            Size = (uint)Marshal.SizeOf<TitleBarInfo>(),
            State = new uint[6],
            Bounds = new Rect[6],
        };
        ReadTitleBar(window, 0x33f, 0, ref title);
        Rect button = title.Bounds[3];
        if (
            (title.State[3] & 0x18001) == 0
            && button.Right > button.Left
            && button.Bottom > button.Top
        )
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
            Point candidate = new(frame.Right - dipX * scale / 96, frame.Top + dipY * scale / 96);
            if (SendMessageW(window, 0x84, 0, (candidate.X & 65535) | (candidate.Y << 16)) == 9)
                return candidate;
        }
        return null;
    }

    internal object Result(nint window, FixtureAction action, nint alternate) =>
        new
        {
            rightClicks,
            doubleClicks,
            matched = action switch
            {
                FixtureAction.Close => !IsWindowVisible(window),
                FixtureAction.Maximize => IsZoomed(window),
                FixtureAction.Switch or FixtureAction.Taskbar => alternate != 0
                    && GetForegroundWindow() == alternate,
                FixtureAction.Restore => IsWindowVisible(window)
                    && !IsZoomed(window)
                    && !IsIconic(window),
                FixtureAction.SnapLeft => Snapped(window, right: false, quarter: false),
                FixtureAction.SnapRight => Snapped(window, right: true, quarter: false),
                FixtureAction.QuarterLeft => Snapped(window, right: false, quarter: true),
                FixtureAction.MoveRight => IsWindowVisible(window)
                    && Screen.FromHandle(window).DeviceName == destinationMonitor,
                FixtureAction.Right => rightClicks == 1
                    && IsWindowVisible(window)
                    && !IsZoomed(window)
                    && !IsIconic(window),
                FixtureAction.Double => doubleClicks == 1
                    && IsWindowVisible(window)
                    && !IsZoomed(window)
                    && !IsIconic(window),
                _ => false,
            },
        };

    private bool Snapped(nint window, bool right, bool quarter)
    {
        if (IsZoomed(window) || IsIconic(window) || !GetWindowRect(window, out var rect))
            return false;
        int tolerance = 16 * (int)GetDpiForWindow(window) / 96;
        int expectedLeft = right ? workArea.Left + workArea.Width / 2 : workArea.Left;
        int expectedRight = right ? workArea.Right : workArea.Left + workArea.Width / 2;
        int expectedBottom = quarter ? workArea.Top + workArea.Height / 2 : workArea.Bottom;
        return Math.Abs(rect.Left - expectedLeft) <= tolerance
            && Math.Abs(rect.Right - expectedRight) <= tolerance
            && Math.Abs(rect.Top - workArea.Top) <= tolerance
            && Math.Abs(rect.Bottom - expectedBottom) <= tolerance;
    }

    private sealed class ClickSurface : Panel
    {
        internal ClickSurface() =>
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
    }
}
