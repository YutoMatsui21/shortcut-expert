namespace ShortcutExpert.Detection;

internal enum ShellLaunchSurface
{
    Unknown,
    Start,
    Search,
    Desktop,
    Taskbar,
    TaskbarMenu,
    QuickLink,
    NativeQuickLink,
}

internal static class ShellLaunchSurfacePolicy
{
    internal static ShellLaunchSurface Classify(
        ShellContextSource context,
        bool shellOwned,
        string? windowClass,
        string? image
    )
    {
        bool trustedPopup = shellOwned || ShellPopup(image);
        if (context == ShellContextSource.StartButton && trustedPopup)
            return windowClass == "#32768"
                ? ShellLaunchSurface.NativeQuickLink
                : ShellLaunchSurface.QuickLink;
        if (shellOwned)
            return ClassifyShellWindow(windowClass, context);
        if (IsStartImage(image))
            return ShellLaunchSurface.Start;
        if (IsSearchImage(image))
            return ShellLaunchSurface.Search;
        return context == ShellContextSource.TaskbarBackground && trustedPopup
            ? ShellLaunchSurface.TaskbarMenu
            : ShellLaunchSurface.Unknown;
    }

    internal static bool IsStartImage(string? image) =>
        StandardAppWindow.Matches(
            image,
            @"SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe"
        );

    internal static bool IsSearchImage(string? image) =>
        StandardAppWindow.Matches(
            image,
            @"SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\SearchHost.exe"
        );

    private static ShellLaunchSurface ClassifyShellWindow(
        string? windowClass,
        ShellContextSource context
    ) =>
        windowClass switch
        {
            "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" => ShellLaunchSurface.Taskbar,
            "Progman" or "WorkerW" => ShellLaunchSurface.Desktop,
            _ => context == ShellContextSource.TaskbarBackground
                ? ShellLaunchSurface.TaskbarMenu
                : ShellLaunchSurface.Unknown,
        };

    private static bool ShellPopup(string? image) =>
        StandardAppWindow.Matches(image, @"System32\ShellHost.exe")
        || StandardAppWindow.Matches(
            image,
            @"SystemApps\MicrosoftWindows.Client.Core_cw5n1h2txyewy\ShellHost.exe"
        )
        || StandardAppWindow.Matches(
            image,
            @"SystemApps\ShellExperienceHost_cw5n1h2txyewy\ShellExperienceHost.exe"
        );
}
