using System.IO;
using static ShortcutExpert.Detection.LaunchShellLink;

namespace ShortcutExpert.Detection;

// Verify link identity and default destination inside a worker apart from the UIA query.
internal static class PinnedTaskbarLaunch
{
    internal static int Verify(string? pins = null)
    {
        object? shell = null,
            folder = null,
            scripts = null;
        try
        {
            pins ??= Path.Join(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"
            );
            var links = Directory.EnumerateFiles(pins, "*.lnk").Take(257).ToArray();
            if (links.Length is 0 or > 256)
                return 0;
            shell = Create("Shell.Application");
            folder = ((dynamic)shell).NameSpace(pins);
            if (folder is null)
                return 0;
            scripts = Create("WScript.Shell");
            return Verified(links, folder, scripts);
        }
        catch (Exception)
        {
            return 0;
        }
        finally
        {
            Release(scripts);
            Release(folder);
            Release(shell);
        }
    }

    private static int Verified(string[] links, object folder, object scripts)
    {
        int seen = 0,
            verified = 0;
        foreach (string path in links)
        {
            object? item = ((dynamic)folder).ParseName(Path.GetFileName(path));
            if (item is null)
                return 0;
            try
            {
                dynamic pin = item;
                string? id = pin.ExtendedProperty("System.AppUserModel.ID") as string;
                if (id is null || TaskbarAppClick.IdentifyAppId(id) is not { } app)
                    continue;
                int flag = TaskbarSnapshot.PinFlag(app);
                string? relaunch =
                    pin.ExtendedProperty("System.AppUserModel.RelaunchCommand") as string;
                if (
                    (seen & flag) == 0
                    && string.IsNullOrEmpty(relaunch)
                    && Identify(path, scripts) == app
                )
                    verified |= flag;
                else
                    verified &= ~flag;
                seen |= flag;
            }
            finally
            {
                Release(item);
            }
        }
        return verified | ((seen & ~verified) << 8);
    }
}
