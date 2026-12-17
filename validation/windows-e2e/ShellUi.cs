using Microsoft.Win32;

internal static class ShellUi
{
    internal static string? HookProblem()
    {
        using var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        object? configured = desktop?.GetValue("LowLevelHooksTimeout");
        return configured is null || (int.TryParse(configured.ToString(), out int ms) && ms >= 300)
            ? null
            : "shell-uia-hook-budget-unavailable";
    }
}
