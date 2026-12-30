using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using ShortcutExpert.Detection;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Tests;

internal static partial class ShellLinkFixtures
{
    private const nint Popup = 701;
    private const uint Process = 99;

    private enum MenuScenario
    {
        Ready,
        NoMenuInfo,
        NoMenuHandle,
        StateUnavailable,
        Disabled,
        Separator,
        Submenu,
        BoundsUnavailable,
        EmptyCaption,
        TruncatedCaption,
        DuplicateCaption,
        MoreThanMaximumItems,
        NoItems,
    }

    // Run before the Observer fixture redirects native imports.
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("shortcut-expert-link-fixture-");
        object? scripts = null;
        try
        {
            scripts = LaunchShellLink.Create("WScript.Shell");
            CheckInternetLinks(directory.FullName, scripts);
            CheckProgramLinks(directory.FullName, scripts);
            CheckGenericLinks(scripts);
            CheckWindowRegistration();
            CheckPinnedLinks(scripts);
            CheckQuickLinkCatalog(scripts);
            CheckDesktopCatalog(scripts);
        }
        finally
        {
            LaunchShellLink.Release(scripts);
            foreach (string file in Directory.GetFiles(directory.FullName))
                File.Delete(file);
            directory.Delete();
        }
    }

    private static void CheckInternetLinks(string directory, object scripts)
    {
        string shortcut = Path.Join(directory, "fixture.URL");
        File.WriteAllText(shortcut, "[InternetShortcut]\r\nURL=ms-settings:\r\n");
        AssertApp(StandardApp.Settings, LaunchShellLink.Identify(shortcut, scripts));
        File.WriteAllText(shortcut, "[InternetShortcut]\r\nURL=ms-settings:display\r\n");
        AssertApp(null, LaunchShellLink.Identify(shortcut, scripts));
        File.WriteAllText(shortcut, "[InternetShortcut]\r\nURL=https://example.invalid/\r\n");
        AssertApp(null, LaunchShellLink.Identify(shortcut, scripts));
        File.WriteAllText(
            shortcut,
            "[InternetShortcut]\r\nURL=ms-settings:\r\nURL=ms-settings:display\r\n"
        );
        AssertApp(null, LaunchShellLink.Identify(shortcut, scripts));
        File.WriteAllText(
            shortcut,
            "[InternetShortcut]\r\nURL=ms-settings:\r\n[InternetShortcut]\r\n"
        );
        AssertApp(null, LaunchShellLink.Identify(shortcut, scripts));
        File.WriteAllText(shortcut, "[Other]\r\nURL=ms-settings:\r\n");
        AssertApp(null, LaunchShellLink.Identify(shortcut, scripts));
        File.WriteAllText(
            shortcut,
            "[InternetShortcut]\r\nURL=ms-settings:\r\n" + new string('x', 65536)
        );
        AssertApp(null, LaunchShellLink.Identify(shortcut, scripts));
        File.WriteAllText(
            shortcut,
            "[InternetShortcut]\r\nURL=ms-settings:\r\n",
            System.Text.Encoding.Unicode
        );
        AssertApp(StandardApp.Settings, LaunchShellLink.Identify(shortcut, scripts));
        AssertApp(null, LaunchShellLink.Identify(Path.Join(directory, "fixture.txt"), scripts));
    }

    private static void CheckProgramLinks(string directory, object scripts)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string explorer = Path.Join(windows, "explorer.exe");
        string taskManager = Path.Join(windows, @"System32\Taskmgr.exe");
        const string explorerHome = "shell:::{52205FD8-5DFB-447D-801A-D0B52F2E83E1}";
        CheckProgramLink(
            directory,
            scripts,
            explorer,
            "",
            StandardApp.Explorer,
            StandardApp.Explorer
        );
        CheckProgramLink(
            directory,
            scripts,
            taskManager,
            "",
            StandardApp.TaskManager,
            StandardApp.TaskManager
        );
        CheckProgramLink(directory, scripts, explorer, explorerHome, null, StandardApp.Explorer);
        CheckProgramLink(directory, scripts, taskManager, "/0", null, StandardApp.TaskManager);
        CheckProgramLink(directory, scripts, explorer, $"\"{directory}\"", null, null);
        CheckProgramLink(directory, scripts, taskManager, "/1", null, null);
        CheckProgramLink(directory, scripts, directory, "", null, null);
    }

    private static void CheckProgramLink(
        string directory,
        object scripts,
        string target,
        string arguments,
        StandardApp? desktop,
        StandardApp? quickLink
    )
    {
        string path = Path.Join(directory, "fixture.lnk");
        WriteProgramLink(path, scripts, target, arguments);
        AssertApp(desktop, LaunchShellLink.Identify(path, scripts));
        AssertApp(quickLink, LaunchShellLink.Identify(path, scripts, quickLink: true));
    }

    private static void CheckGenericLinks(object scripts)
    {
        const string appId = "fixture.desktop";
        var directory = Directory.CreateTempSubdirectory("shortcut-expert-generic-link-");
        string image = Environment.ProcessPath!;
        string direct = Path.Join(directory.FullName, "Direct.lnk");
        string content = Path.Join(directory.FullName, "Content.lnk");
        var identity = new LaunchIdentity(image, false, appId);
        try
        {
            WriteProgramLink(direct, scripts, image, "");
            using var links = new DesktopLaunchLinks([directory.FullName]);
            Require(LaunchShellLink.Same(links.DirectTarget("Direct", appId, image), image));
            Require(links.DirectTarget("Direct", appId, @"C:\Different.exe") is null);
            Require(links.DirectTarget("Missing", appId, image) is null);
            Require(
                DesktopLaunchLinks.ReadPinInventory(directory.FullName)?.Verifies(identity) == true
            );
            ApplyPinProperties(direct, appId, null);
            Require(
                DesktopLaunchLinks.ReadPinInventory(directory.FullName)?.Verifies(identity) == true
            );
            ApplyPinProperties(direct, "fixture.different", null);
            Require(
                DesktopLaunchLinks.ReadPinInventory(directory.FullName)?.Verifies(identity) == false
            );

            ApplyPinProperties(direct, appId, null);
            WriteProgramLink(content, scripts, image, "document.txt");
            Require(links.DirectTarget("Content", appId, image) is null);
            Require(
                DesktopLaunchLinks.ReadPinInventory(directory.FullName)?.Verifies(identity) == false
            );
            Require(
                DesktopLaunchLinks.ReadPinInventory(Path.Join(directory.FullName, "absent")) is null
            );
            var conflicting = new TaskbarPinInventory([
                new(appId, image, true, CustomRelaunch: true),
            ]);
            Require(!conflicting.Verifies(identity));
        }
        finally
        {
            File.Delete(direct);
            File.Delete(content);
            directory.Delete();
        }
    }

    private static void Require(
        bool condition,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))]
            string? expression = null
    )
    {
        if (!condition)
            throw new InvalidOperationException(expression);
    }

    private static void CheckWindowRegistration()
    {
        const string appId = "fixture.window.group";
        var window = new System.Windows.Forms.NativeWindow();
        window.CreateHandle(new() { Style = unchecked((int)0x80000000) });
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            Require(SHGetPropertyStoreForWindow(window.Handle, ref iid, out var store) == 0);
            try
            {
                SetProperty(store, 5, appId);
                Require(WindowLaunchRegistration.TryRead(window.Handle, out var observed));
                Require(observed == appId);
            }
            finally
            {
                var key = new PropertyKey
                {
                    Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                    Id = 5,
                };
                var value = new PropVariant();
                store.SetValue(ref key, ref value);
                Marshal.ReleaseComObject(store);
            }
        }
        finally
        {
            window.DestroyHandle();
        }
    }

    internal static void CheckUnregisteredDesktopWindow()
    {
        var window = new System.Windows.Forms.NativeWindow();
        window.CreateHandle(new() { Style = unchecked((int)0x80000000) });
        try
        {
            var image =
                StandardAppWindow.Image(window.Handle) ?? throw new InvalidOperationException();
            var app = new LaunchIdentity(image, Packaged: false, "fixture.program.group");
            Require(WindowLaunchRegistration.TryRead(window.Handle, out var registered));
            Require(registered is null);
            Require(
                LaunchIdentityWindow.Matches(window.Handle, app, requireVisible: false) is null
            );
            Require(
                LaunchIdentityWindow.Matches(
                    window.Handle,
                    app,
                    requireVisible: false,
                    _ => app.AppId
                ) == true
            );
            Require(
                LaunchIdentityWindow.BaselineMember(window.Handle, app, false, _ => app.AppId)
                    == true
            );
            bool usedGroupForExclusion = false;
            Require(
                LaunchIdentityWindow.BaselineMember(
                    window.Handle,
                    app,
                    false,
                    _ => "other.group",
                    () => usedGroupForExclusion = true
                ) == false
            );
            Require(usedGroupForExclusion);
            var other = app with { Value = image + ".other" };
            Require(
                LaunchIdentityWindow.Matches(
                    window.Handle,
                    other,
                    requireVisible: false,
                    _ => app.AppId
                ) == false
            );
            var owner = TaskbarLaunchWindows.Identity(window.Handle)!.Value;
            Require(
                LaunchIdentityWindow.BaselineMember(window.Handle, other, false, _ => app.AppId)
                    is null
            );
            var inventory = new TaskbarPinInventory([])
            {
                WindowGroups = [new(new(owner), app.AppId)],
            };
            Require(inventory.Group(owner) == app.AppId);
            Require(inventory.Group(owner with { Thread = owner.Thread + 1 }) is null);
            var otherGroup = inventory.WindowGroups[0] with
            {
                Key = new(owner with { Handle = owner.Handle + 1 }),
                Presented = true,
            };
            Require(!inventory.HasPresentedCompetitor(owner, app.AppId));
            Require(
                (inventory with { WindowGroups = [otherGroup] }).HasPresentedCompetitor(
                    owner,
                    app.AppId
                )
            );
        }
        finally
        {
            window.DestroyHandle();
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(
        nint window,
        ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store
    );

    private static void WriteProgramLink(
        string path,
        object scripts,
        string target,
        string arguments
    )
    {
        // Each scenario gets its own shortcut contents, with no prior COM object kept alive.
        File.Delete(path);
        dynamic shortcut = ((dynamic)scripts).CreateShortcut(path);
        try
        {
            shortcut.TargetPath = target;
            shortcut.Arguments = arguments;
            shortcut.Save();
        }
        finally
        {
            LaunchShellLink.Release((object)shortcut);
        }
    }

    private static void CheckPinnedLinks(object scripts)
    {
        var directory = Directory.CreateTempSubdirectory("shortcut-expert-pin-fixture-");
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string explorer = Path.Join(windows, "explorer.exe");
        string taskManager = Path.Join(windows, @"System32\Taskmgr.exe");
        string first = Path.Join(directory.FullName, "fixture-one.lnk");
        string second = Path.Join(directory.FullName, "fixture-two.lnk");
        const string explorerId = "Microsoft.Windows.Explorer";
        int defaultExplorer = TaskbarSnapshot.PinFlag(StandardApp.Explorer);
        int ambiguousExplorer = TaskbarSnapshot.ConflictingPinFlag(StandardApp.Explorer);
        try
        {
            AssertPins(0, directory.FullName);
            WriteProgramLink(first, scripts, explorer, "");
            AssertPins(0, directory.FullName);
            ApplyPinProperties(first, explorerId, relaunch: null);
            AssertPins(defaultExplorer, directory.FullName);

            WriteProgramLink(second, scripts, explorer, "");
            ApplyPinProperties(second, explorerId, relaunch: null);
            AssertPins(ambiguousExplorer, directory.FullName);
            File.Delete(second);

            ApplyPinProperties(first, explorerId, explorer);
            AssertPins(ambiguousExplorer, directory.FullName);

            WriteProgramLink(first, scripts, taskManager, "");
            ApplyPinProperties(first, explorerId, relaunch: null);
            AssertPins(ambiguousExplorer, directory.FullName);
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
            directory.Delete();
        }
        AssertPins(0, directory.FullName);
    }

    private static void AssertPins(int expected, string directory)
    {
        if (PinnedTaskbarLaunch.Verify(directory) != expected)
            throw new InvalidOperationException("Taskbar pin evidence did not match the fixture.");
    }

    private static void CheckQuickLinkCatalog(object scripts)
    {
        var directory = Directory.CreateTempSubdirectory("shortcut-expert-winx-fixture-");
        string group = Path.Join(directory.FullName, "Group1");
        string duplicateGroup = Path.Join(directory.FullName, "Group2");
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string taskManager = Path.Join(windows, @"System32\Taskmgr.exe");
        string original = Path.Join(group, "01 - Fixture Task Manager.lnk");
        string duplicate = Path.Join(duplicateGroup, "02 - Fixture Task Manager.lnk");
        string misleadingSettings = Path.Join(group, "03 - Control Panel.lnk");
        try
        {
            AssertApp(
                null,
                ShellLaunchCatalog.QuickLink("Fixture Task Manager", directory.FullName)
            );
            Directory.CreateDirectory(group);
            Directory.CreateDirectory(duplicateGroup);
            WriteProgramLink(original, scripts, taskManager, "/0");
            AssertApp(
                StandardApp.TaskManager,
                ShellLaunchCatalog.QuickLink("Fixture Task Manager", directory.FullName)
            );
            AssertApp(null, ShellLaunchCatalog.QuickLink("Missing App", directory.FullName));
            WriteProgramLink(duplicate, scripts, taskManager, "/0");
            AssertApp(
                null,
                ShellLaunchCatalog.QuickLink("Fixture Task Manager", directory.FullName)
            );
            WriteProgramLink(misleadingSettings, scripts, taskManager, "/0");
            AssertApp(null, ShellLaunchCatalog.QuickLink("Settings", directory.FullName));
        }
        finally
        {
            File.Delete(original);
            File.Delete(duplicate);
            File.Delete(misleadingSettings);
            if (Directory.Exists(duplicateGroup))
                Directory.Delete(duplicateGroup);
            if (Directory.Exists(group))
                Directory.Delete(group);
            directory.Delete();
        }
    }

    private static void CheckDesktopCatalog(object scripts)
    {
        var directory = Directory.CreateTempSubdirectory("shortcut-expert-desktop-fixture-");
        string folder = Path.Join(directory.FullName, "Fixture Folder");
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string explorer = Path.Join(windows, "explorer.exe");
        string appLink = Path.Join(directory.FullName, "Fixture App.lnk");
        string folderLink = Path.Join(directory.FullName, "Fixture Link to Folder.lnk");
        try
        {
            Directory.CreateDirectory(folder);
            WriteProgramLink(appLink, scripts, explorer, "");
            WriteProgramLink(folderLink, scripts, folder, "");
            AssertApp(
                StandardApp.Explorer,
                ShellLaunchCatalog.Desktop("Fixture App", directory.FullName)
            );
            AssertApp(null, ShellLaunchCatalog.Desktop("Fixture Folder", directory.FullName));
            AssertApp(
                null,
                ShellLaunchCatalog.Desktop("Fixture Link to Folder", directory.FullName)
            );
            AssertApp(null, ShellLaunchCatalog.Desktop("Not present", directory.FullName));
        }
        finally
        {
            File.Delete(appLink);
            File.Delete(folderLink);
            if (Directory.Exists(folder))
                Directory.Delete(folder);
            directory.Delete();
        }
    }

    private static void ApplyPinProperties(string path, string appId, string? relaunch)
    {
        var type = Type.GetTypeFromCLSID(new("00021401-0000-0000-C000-000000000046"), true)!;
        var link = (IPersistFile)Activator.CreateInstance(type)!;
        try
        {
            link.Load(path, 2);
            var properties = (IPropertyStore)link;
            SetProperty(properties, 5, appId);
            if (relaunch is not null)
                SetProperty(properties, 2, relaunch);
            properties.Commit();
            link.Save(path, true);
        }
        finally
        {
            LaunchShellLink.Release(link);
        }
    }

    private static void SetProperty(IPropertyStore properties, uint id, string text)
    {
        var key = new PropertyKey { Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = id };
        var value = new PropVariant { Type = 31, Text = Marshal.StringToCoTaskMemUni(text) };
        try
        {
            properties.SetValue(ref key, ref value);
        }
        finally
        {
            Marshal.FreeCoTaskMem(value.Text);
        }
    }

    private static void AssertApp(StandardApp? expected, StandardApp? actual)
    {
        if (actual != expected)
            throw new InvalidOperationException($"Expected launch app {expected}; got {actual}.");
    }

    // The resolver supplies a synthetic Win32 menu; no desktop input or menu is opened.
    internal static void RunNativeMenu()
    {
        var center = new Point { X = 80, Y = 30 };
        foreach (MenuScenario scenario in Enum.GetValues<MenuScenario>())
        {
            FixtureQuickLinkMenu(scenario);
            int catalogReads = 0;
            StandardApp? Resolve(string label)
            {
                catalogReads++;
                if (label != "タスク マネージャー")
                    throw new InvalidOperationException("The menu caption was not normalized.");
                return StandardApp.TaskManager;
            }

            var hit = QuickLinkMenu.Hit(Popup, Process, center, Resolve);
            if (scenario == MenuScenario.Ready)
            {
                if (catalogReads != 1 || hit != ExpectedItem())
                    throw new InvalidOperationException(
                        "The confirmed menu item was not identified."
                    );
            }
            else if (hit is not null || catalogReads != 0)
                throw new InvalidOperationException(
                    $"An unconfirmed menu item was admitted in {scenario}."
                );
        }

        FixtureQuickLinkMenu(MenuScenario.Ready);
        if (
            QuickLinkMenu.Hit(101, Process, center) is not null
            || QuickLinkMenu.Hit(Popup, Process, new() { X = 5, Y = 30 }) is not null
            || QuickLinkMenu.Hit(Popup, Process, center, _ => null) is not null
        )
            throw new InvalidOperationException(
                "A foreign window, missed hit or unknown app was admitted."
            );
    }

    private static ShellLaunchItem ExpectedItem() =>
        new(
            Popup,
            Process,
            10,
            20,
            140,
            45,
            StandardApp.TaskManager,
            StandardAppLaunchRoute.StartContextClick,
            false
        );

    [LibraryImport("observer-win32")]
    private static partial void FixtureQuickLinkMenu(MenuScenario scenario);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        public ushort Type;

        [FieldOffset(8)]
        public nint Text;
    }

    [
        ComImport,
        Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),
        InterfaceType(ComInterfaceType.InterfaceIsIUnknown)
    ]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }
}
