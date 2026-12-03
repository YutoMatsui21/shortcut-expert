using static E2EWin32;

internal static class DesktopRecovery
{
    internal static int RestoreAfterExit(string name)
    {
        string current = InputDesktopName();
        if (current == "Default")
            return 0;
        if (current != name)
            return 2;
        nint original = OpenDesktopW("Default", 0, false, DesktopRead | DesktopSwitch);
        if (original == 0)
            return 2;
        try
        {
            return DesktopSupervisor.Restore(original, name, null) ? 0 : 2;
        }
        finally
        {
            CloseDesktop(original);
        }
    }
}
