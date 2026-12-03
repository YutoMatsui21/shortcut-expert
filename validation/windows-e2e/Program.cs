using System.Globalization;
using System.IO;
using System.Text.Json;
using static E2EWin32;

internal sealed record DriverSettings(string Desktop, nuint Marker, string Executable);

internal static class Program
{
    internal static void Write(string state, object? data = null) =>
        Console.WriteLine(JsonSerializer.Serialize(new { state, data }));

    private static int Main(string[] args)
    {
        if (args is ["--restore", var desktop])
            return ValidDesktopName(desktop) ? DesktopRecovery.RestoreAfterExit(desktop) : 2;
        if (CheckEnvironment() is { } unavailable)
        {
            Write(unavailable);
            return 2;
        }
        if (args is ["--check"])
            return CheckAttachment();
        if (args is not ["--isolated-consented", var executable])
            return 2;
        var settings = ReadSettings(executable);
        return settings is null ? 2 : DesktopSupervisor.Run(settings);
    }

    private static int CheckAttachment()
    {
        using var desktop = new FixtureDesktop(
            DesktopPrefix + Guid.NewGuid().ToString("N"),
            _ => { }
        );
        bool attached = desktop.WaitForAttachment();
        Write(attached ? "ready" : desktop.AttachmentFailure, desktop.WindowsError);
        return attached ? 0 : 2;
    }

    private static DriverSettings? ReadSettings(string executable)
    {
        if (!Path.IsPathFullyQualified(executable))
            return null;
        string name = Environment.GetEnvironmentVariable("COACH_E2E_DESKTOP") ?? "";
        if (!ValidDesktopName(name))
            return null;
        string? tag = Environment.GetEnvironmentVariable("COACH_E2E_INPUT_TAG");
        nuint.TryParse(tag, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out nuint marker);
        return marker == 0 ? null : new(name, marker, executable);
    }

    private static bool ValidDesktopName(string name) =>
        name.StartsWith(DesktopPrefix, StringComparison.Ordinal)
        && Guid.TryParseExact(name[DesktopPrefix.Length..], "N", out _);

    private static string? CheckEnvironment()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return "interactive-windows-11-required";
        if (!Environment.UserInteractive || GetSystemMetrics(0x1000) != 0)
            return "interactive-windows-11-required";
        nint current = OpenInputDesktop(0, false, DesktopRead | DesktopSwitch);
        if (current == 0)
            return "input-desktop-inaccessible";
        try
        {
            return DesktopName(current) == "Default" && GetForegroundWindow() != 0
                ? null
                : "unlocked-console-desktop-required";
        }
        finally
        {
            CloseDesktop(current);
        }
    }
}
