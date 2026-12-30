using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static NativeMethods;

namespace ShortcutExpert.Detection;

internal static class StandardAppWindow
{
    private static readonly string windows = Environment.GetFolderPath(
        Environment.SpecialFolder.Windows
    );

    internal static StandardApp? Identify(nint window)
    {
        if (!IsVisibleRoot(window))
            return null;
        var image = Image(window);
        if (Matches(image, "explorer.exe") && WindowClass(window) == "CabinetWClass")
            return StandardApp.Explorer;
        if (Matches(image, @"System32\Taskmgr.exe"))
            return StandardApp.TaskManager;
        return SettingsWindow(window, image) ? StandardApp.Settings : null;
    }

    internal static bool IsVisibleRoot(nint window) =>
        window != 0
        && GetAncestor(window, GA_ROOT) == window
        && IsWindowVisible(window)
        && !IsIconic(window)
        && DwmGetWindowAttribute(window, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0
        && cloaked == 0;

    internal static bool ShellLaunchSurface(nint window)
    {
        if (window == 0)
            return false;
        string? className = WindowClass(window);
        if (
            className
            is "Shell_TrayWnd"
                or "Shell_SecondaryTrayWnd"
                or "Progman"
                or "WorkerW"
                or "#32768"
        )
        {
            return GetWindowThreadProcessId(GetShellWindow(), out uint shell) != 0
                && shell != 0
                && GetWindowThreadProcessId(window, out var owner) != 0
                && owner == shell;
        }
        if (className is not ("Windows.UI.Core.CoreWindow" or "ApplicationFrameWindow"))
            return false;
        string? image = Image(window);
        return Matches(
                image,
                @"SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\SearchHost.exe"
            )
            || Matches(
                image,
                @"SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe"
            );
    }

    private static bool SettingsWindow(nint window, string? image)
    {
        const string settings = @"ImmersiveControlPanel\SystemSettings.exe";
        if (Matches(image, settings))
            return true;
        if (!Matches(image, @"System32\ApplicationFrameHost.exe"))
            return false;
        bool confirmed = false;
        EnumChildWindows(
            window,
            (child, _) =>
            {
                confirmed = IsWindowVisible(child) && Matches(Image(child), settings);
                return !confirmed;
            },
            0
        );
        return confirmed;
    }

    internal static bool Matches(string? image, string relative) =>
        image is not null
        && Path.Join(windows, relative).Equals(image, StringComparison.OrdinalIgnoreCase);

    internal static string? Image(nint window)
    {
        if (GetWindowThreadProcessId(window, out uint pid) == 0)
            return null;
        nint process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == 0)
            return null;
        try
        {
            var image = new StringBuilder(520);
            int size = image.Capacity;
            return QueryFullProcessImageNameW(process, 0, image, ref size)
                ? image.ToString()
                : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    internal static string? WindowClass(nint window)
    {
        var name = new StringBuilder(128);
        return GetClassNameW(window, name, name.Capacity) == 0 ? null : name.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(
        nint process,
        uint flags,
        StringBuilder path,
        ref int size
    );

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint window, Enumerate callback, nint context);
}
