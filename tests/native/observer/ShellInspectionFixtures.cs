using System.Runtime.InteropServices;
using ShortcutExpert.Detection;
using Point = NativeMethods.Point;
using Rect = System.Windows.Rect;

namespace ShortcutExpert.Tests;

internal static partial class ShellInspectionFixtures
{
    private const string Library = "observer-win32";
    private const nint Window = 101;
    private const uint Owner = 17;
    private const string ExplorerId = "Microsoft.Windows.Explorer";
    private const string SettingsId =
        "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

    [LibraryImport(Library)]
    private static partial void FixtureTargets(nint foreground, nint logical, nint physical);

    [LibraryImport(Library)]
    private static partial void FixtureShellTree(ShellTree tree);

    [LibraryImport(Library)]
    private static partial nint FixtureShellAutomation();

    [LibraryImport(Library)]
    private static partial int FixtureTaskbarReferences();

    [LibraryImport(Library)]
    private static partial void FixtureGenericSearchApp(int enabled);

    private enum ShellTree
    {
        SearchReady,
        SearchNoWindow,
        SearchWrongOwner,
        SearchOffscreen,
        SearchOutside,
        SearchWrongCaption,
        SearchNonInvokable,
        SearchDuplicate,
        SearchBlocked,
        SearchMixedText,
        SearchExternalOverlap,
        SearchUnrelatedBranch,
        SearchRecent,
        SearchTop,
        SearchRecentSettingsPage,
        SearchTopBlocked,
        SearchTopProtrusion,
        SearchBroken,
        TaskbarStart,
        TaskbarApp,
        TaskbarBackground,
        TaskbarMenu,
        TaskbarMenuWithoutSettings,
        DesktopEmpty,
        QuickLinkDisabled,
    }

    internal static void Run()
    {
        Commands();
        Surfaces();
        Names();
        SearchResultNames();
        ShortcutGroups();
        StartCandidates();
        StartSystemRows();
        SearchTree();
        GenericSearchTree();
        GenericStartRegistration();
        PointSources();
    }

    private const string FixturePackage = "Fictional.Package_123456789abcd!App";

    private static void GenericSearchTree()
    {
        var registration = new RegisteredLaunchApps(() => new CatalogFixture());
        using var reader = new ShellSearchInspection(
            () => new(FixtureShellAutomation()),
            registration
        );
        FixtureGenericSearchApp(1);
        try
        {
            FixtureShellTree(ShellTree.SearchReady);
            var target = TestTarget();
            Check(
                reader.Read(target, includeOtherApps: true).Item?.Identity?.AppId == FixturePackage
            );
            Check(reader.Read(target).Item is null);
            FixtureShellTree(ShellTree.SearchWrongCaption);
            Check(reader.Read(target, includeOtherApps: true).Item is null);
            FixtureShellTree(ShellTree.SearchExternalOverlap);
            Check(reader.Read(target, includeOtherApps: true).Item is null);
            foreach (var card in new[] { ShellTree.SearchRecent, ShellTree.SearchTop })
            {
                FixtureShellTree(card);
                Check(
                    reader.Read(target, includeOtherApps: true).Item
                        is { Identity.AppId: FixturePackage, Right: 60 }
                );
                var outside = target with
                {
                    Point = new() { X = 70, Y = 20 },
                };
                Check(reader.Read(outside, includeOtherApps: true).Item is null);
            }
            FixtureShellTree(ShellTree.SearchRecentSettingsPage);
            Check(reader.Read(target, includeOtherApps: true).Item is null);
        }
        finally
        {
            FixtureGenericSearchApp(0);
        }

        Check(
            ShellSearchApp.GenericCardTitle("Recent, Packaged, App", ShellSearchSection.Recent)
                == "Packaged"
        );
        Check(
            ShellSearchApp.GenericCardTitle("Recent, Packaged, App", ShellSearchSection.TopApps)
                is null
        );
        Check(
            ShellSearchApp.GenericCardTitle("Packaged, App", ShellSearchSection.TopApps)
                == "Packaged"
        );
        Check(ShellSearchApp.GenericCardTitle("Packaged, Web", ShellSearchSection.TopApps) is null);
        using var changes = new ShellSearchChanges();
        string signal = Guid.NewGuid().ToString("N");
        foreach (
            string command in new[]
            {
                "1",
                "1 invalid",
                $"x {signal} generic",
                $"1 {signal} other",
                $"1 {signal} supplement",
                $"1 {signal} generic",
                $"0 {signal}",
            }
        )
            Check(reader.ReadCommand(command, changes).View is null);
    }

    private static void GenericStartRegistration()
    {
        using var registration = new RegisteredLaunchApps(() => new CatalogFixture());
        var id = "P~" + FixturePackage;
        const string markedCaption = "Packaged, 新規";
        var taskbarApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { FixturePackage };
        Check(registration.Start("tile-" + id, "Packaged")?.AppId == FixturePackage);
        Check(registration.Start(id, markedCaption)?.AppId == FixturePackage);
        Check(registration.Start(id, markedCaption, taskbarApps)?.AppId == FixturePackage);
        Check(registration.Start(id, markedCaption, new HashSet<string>()) is null);
        Check(registration.Start("", markedCaption) is null);
        Check(registration.Start(id, "Packaged, 新規 その他") is null);
        Check(registration.Start("W~" + FixturePackage, "Packaged") is null);
        Check(registration.Start(id, "Wrong caption") is null);
    }

    public sealed class CatalogFixture
    {
        public CatalogFixture NameSpace(string _) => this;

        public PackageEntry[] Items() => [new()];

        public PackageEntry? ParseName(string id) => id == FixturePackage ? new() : null;
    }

    public sealed class PackageEntry
    {
        public string Name => "Packaged";
        public string Path => FixturePackage;
        public bool IsFolder => false;

        public string? ExtendedProperty(string key) =>
            key == "System.AppUserModel.ID" ? FixturePackage : null;
    }

    private static void Commands()
    {
        Check(
            ShellLaunchInspection.TryReadCommand(
                "-300 60 StartButton",
                out var point,
                out var source
            )
        );
        Check(point.X == -300 && point.Y == 60 && source == ShellContextSource.StartButton);
        foreach (
            var invalid in new[]
            {
                "",
                "1 2",
                "1 2 Modal",
                "1 y None",
                "x 2 None",
                "1 2 200",
                "1 2 None extra",
            }
        )
            Check(!ShellLaunchInspection.TryReadCommand(invalid, out _, out _));
        Check(ShellLaunchInspection.TryReadCommand("0 0 TaskbarBackground", out _, out source));
        Check(source == ShellContextSource.TaskbarBackground);
    }

    private static void Surfaces()
    {
        const ShellContextSource none = ShellContextSource.None;
        const ShellContextSource start = ShellContextSource.StartButton;
        const ShellContextSource background = ShellContextSource.TaskbarBackground;
        Check(
            ShellLaunchSurfacePolicy.Classify(none, false, null, null) == ShellLaunchSurface.Unknown
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(start, false, "#32768", null)
                == ShellLaunchSurface.Unknown
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(start, true, "#32768", null)
                == ShellLaunchSurface.NativeQuickLink
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(start, true, "WorkerW", null)
                == ShellLaunchSurface.QuickLink
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(none, true, "Shell_TrayWnd", null)
                == ShellLaunchSurface.Taskbar
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(background, true, "Shell_SecondaryTrayWnd", null)
                == ShellLaunchSurface.Taskbar
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(none, true, "Progman", null)
                == ShellLaunchSurface.Desktop
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(background, true, "WorkerW", null)
                == ShellLaunchSurface.Desktop
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(background, true, "#32768", null)
                == ShellLaunchSurface.TaskbarMenu
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(none, true, "#32768", null)
                == ShellLaunchSurface.Unknown
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(background, false, "Shell_TrayWnd", null)
                == ShellLaunchSurface.Unknown
        );

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var startImage = System.IO.Path.Join(
            windows,
            @"SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe"
        );
        var searchImage = System.IO.Path.Join(
            windows,
            @"SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\SearchHost.exe"
        );
        var popupImage = System.IO.Path.Join(windows, @"System32\ShellHost.exe");
        Check(
            ShellLaunchSurfacePolicy.Classify(none, false, null, startImage)
                == ShellLaunchSurface.Start
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(background, false, null, searchImage)
                == ShellLaunchSurface.Search
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(start, false, "#32768", popupImage)
                == ShellLaunchSurface.NativeQuickLink
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(background, false, null, popupImage)
                == ShellLaunchSurface.TaskbarMenu
        );
        Check(
            ShellLaunchSurfacePolicy.Classify(none, false, null, popupImage)
                == ShellLaunchSurface.Unknown
        );
    }

    private static void Names()
    {
        foreach (
            var caption in new[]
            {
                "Settings",
                "設定",
                "File Explorer",
                "エクスプローラー",
                "Task Manager",
                "タスク マネージャー",
                " File Explorer , App",
            }
        )
            Check(ShellLaunchNames.Known(caption));
        foreach (var invalid in new[] { "", "Settings Page", "Open Settings", "File explorer" })
            Check(!ShellLaunchNames.Known(invalid));
        Check(ShellLaunchNames.DeclaredApp(ExplorerId) == StandardApp.Explorer);
        Check(ShellLaunchNames.DeclaredApp("Appid: " + SettingsId) == StandardApp.Settings);
        Check(ShellLaunchNames.DeclaredApp("unregistered") is null);
        Check(ShellLaunchNames.Registered("Settings Page") is null);

        Check(ShellPointInspection.IsTaskManagerCaption("タスク マネージャー"));
        Check(ShellPointInspection.IsTaskManagerCaption("Task Manager"));
        Check(!ShellPointInspection.IsTaskManagerCaption("Task Manager options"));
        Check(ShellPointInspection.IsTaskbarSettingsCaption("タスク バーの設定"));
        Check(ShellPointInspection.IsTaskbarSettingsCaption("タスクバーの設定"));
        Check(ShellPointInspection.IsTaskbarSettingsCaption("Taskbar settings"));
        Check(!ShellPointInspection.IsTaskbarSettingsCaption("Settings"));
    }

    private static void ShortcutGroups()
    {
        Check(ShellLaunchCatalog.NormalizeCaption("  Task Manager  ") == "Task Manager");
        Check(ShellLaunchCatalog.NormalizeCaption("12 - &File Explorer ") == "File Explorer");
        Check(ShellLaunchCatalog.QuickLinkCaption("タスク マネージャー", "タスク マネージャー"));
        Check(ShellLaunchCatalog.QuickLinkCaption("Control Panel", "Settings"));
        Check(ShellLaunchCatalog.QuickLinkCaption("コントロール パネル", "設定"));
        Check(!ShellLaunchCatalog.QuickLinkCaption("Control Panel", "File Explorer"));
        Check(!ShellLaunchCatalog.QuickLinkCaption(null, "Settings"));
        Check(ShellLaunchCatalog.MatchQuickLinkGroup(["a", "b"], n => n == "a") == (true, "a"));
        Check(ShellLaunchCatalog.MatchQuickLinkGroup(["a", "b"], _ => false) == (true, null));
        Check(ShellLaunchCatalog.MatchQuickLinkGroup(["a", "b"], _ => true) == (false, null));
        Check(
            ShellLaunchCatalog.MatchQuickLinkGroup(
                new string[65],
                _ => throw new InvalidOperationException()
            ) == (false, null)
        );
        Check(
            ShellLaunchCatalog.UniqueQuickLink([(true, null), (true, "one"), (true, null)]) == "one"
        );
        Check(ShellLaunchCatalog.UniqueQuickLink([(true, "one"), (true, "two")]) is null);
        Check(ShellLaunchCatalog.UniqueQuickLink([(true, "one"), (false, null)]) is null);
        Check(ShellLaunchCatalog.UniqueQuickLink([]) is null);
    }

    private static void StartCandidates()
    {
        var bounds = new Rect(-2.2, 4.4, 8, 12);
        var point = new System.Windows.Point(-1, 5);
        Check(ShellStartMenuInspection.IsHit(bounds, point));
        Check(!ShellStartMenuInspection.IsHit(Rect.Empty, point));
        Check(!ShellStartMenuInspection.IsHit(new Rect(-2, 5, 0.5, 10), point));
        Check(!ShellStartMenuInspection.IsHit(new Rect(-2, 5, 10, 0.5), point));
        Check(!ShellStartMenuInspection.IsHit(bounds, new(40, 40)));
        Check(
            ShellStartMenuInspection.ToScreenRectangle(bounds) == Rectangle.FromLTRB(-2, 5, 6, 17)
        );
        var entry = new ShellStartMenuInspection.Entry(ExplorerId, "File Explorer", bounds);
        var target = new ShellLaunchTarget(
            new Point { X = -1, Y = 5 },
            Window,
            Owner,
            ShellContextSource.None
        );
        FixtureTargets(Window, Window, Window);
        var hit = Start(target, entry);
        Check(hit.Identified && hit.Stage == ShellReadStage.VerifiedItem);
        Check(
            hit.Item
                is {
                    App: StandardApp.Explorer,
                    Route: StandardAppLaunchRoute.StartClick,
                    DoubleClick: false
                }
        );
        Check(Start(target, entry, entry) is { Item: null, Stage: ShellReadStage.Element });
        Check(Start(target) is { Item: null, Stage: ShellReadStage.Surface });
        Check(
            Start(target, entry with { Id = "" })
                is { Item: null, Stage: ShellReadStage.RecognizedCaption }
        );
        Check(
            Start(target, entry with { Id = "", Caption = "Unrelated" })
                is { Item: null, Stage: ShellReadStage.Element }
        );
        hit = ShellStartMenuInspection.ReadCandidates(
            target,
            [entry with { Id = "" }],
            new(),
            _ => StandardApp.TaskManager
        );
        Check(hit.Item?.App == StandardApp.TaskManager);
        FixtureTargets(Window, Window, 103);
        Check(Start(target, entry) is { Item: null, Stage: ShellReadStage.Element });
        FixtureTargets(Window, Window, Window);
    }

    private static ShellLaunchHit Start(
        ShellLaunchTarget target,
        params ShellStartMenuInspection.Entry[] entries
    ) => ShellStartMenuInspection.ReadCandidates(target, entries, new(), _ => null);

    private static void StartSystemRows()
    {
        var bounds = new Rect(0, 0, 40, 40);
        var view = ShellStartMenuInspection.BuildView(
            (Window, Owner),
            [
                new("P~" + SettingsId, "設定、システム", bounds, IsListItem: true),
                new(
                    "W~" + ExplorerId,
                    "File Explorer, System",
                    new Rect(40, 0, 40, 40),
                    IsListItem: true
                ),
                new(
                    "W~Microsoft.AutoGenerated.{97880E4E-9653-3DA7-99DC-D2454E1F6F2E}",
                    "タスク マネージャー、システム",
                    new Rect(80, 0, 40, 40),
                    IsListItem: true
                ),
                new("tile-P~" + SettingsId, "設定", new Rect(120, 0, 40, 40), IsListItem: true),
                new(
                    "P~" + SettingsId,
                    "設定、システム設定",
                    new Rect(160, 0, 40, 40),
                    IsListItem: true
                ),
                new(
                    "W~" + ExplorerId,
                    "設定、システム",
                    new Rect(200, 0, 40, 40),
                    IsListItem: true
                ),
                new(
                    "P~" + SettingsId + "-copy",
                    "設定、システム",
                    new Rect(240, 0, 40, 40),
                    IsListItem: true
                ),
                new("P~" + SettingsId, "設定、システム", new Rect(280, 0, 40, 40)),
                new("P~" + SettingsId, "設定", new Rect(320, 0, 40, 40), IsListItem: true),
            ],
            (new(), null)
        );
        Check(view.At(new() { X = 5, Y = 5 })?.App == StandardApp.Settings);
        Check(view.At(new() { X = 45, Y = 5 })?.App == StandardApp.Explorer);
        Check(view.At(new() { X = 85, Y = 5 })?.App == StandardApp.TaskManager);
        Check(view.At(new() { X = 125, Y = 5 })?.App == StandardApp.Settings);
        Check(view.Items.Length == 4);
    }

    private static void SearchTree()
    {
        FixtureTargets(Window, Window, Window);
        var reader = new ShellSearchInspection(() => new(FixtureShellAutomation()));
        using (reader)
        {
            FixtureShellTree(ShellTree.SearchReady);
            var hit = reader.Read(TestTarget());
            Check(
                hit.Item
                    is {
                        App: StandardApp.Settings,
                        Route: StandardAppLaunchRoute.SearchClick,
                        DoubleClick: false
                    }
            );
            Check(hit.Stage == ShellReadStage.VerifiedItem);
            FixtureShellTree(ShellTree.SearchUnrelatedBranch);
            Check(reader.Read(TestTarget()).Item?.App == StandardApp.Settings);
            SearchCards(reader);

            foreach (
                var (tree, stage) in new[]
                {
                    (ShellTree.SearchNoWindow, ShellReadStage.Unknown),
                    (ShellTree.SearchWrongOwner, ShellReadStage.Unknown),
                    (ShellTree.SearchOffscreen, ShellReadStage.Element),
                    (ShellTree.SearchOutside, ShellReadStage.Element),
                    (ShellTree.SearchWrongCaption, ShellReadStage.Element),
                    (ShellTree.SearchNonInvokable, ShellReadStage.Element),
                    (ShellTree.SearchDuplicate, ShellReadStage.Element),
                    (ShellTree.SearchBlocked, ShellReadStage.Element),
                    (ShellTree.SearchMixedText, ShellReadStage.Element),
                    (ShellTree.SearchExternalOverlap, ShellReadStage.Element),
                }
            )
            {
                FixtureShellTree(tree);
                Check(reader.Read(TestTarget()) == ShellLaunchHit.Unresolved(stage));
                Check(FixtureTaskbarReferences() == 1);
            }

            FixtureShellTree(ShellTree.SearchReady);
            FixtureTargets(Window, Window, 103);
            Check(
                reader.Read(TestTarget()) == ShellLaunchHit.Unresolved(ShellReadStage.VerifiedItem)
            );
            FixtureTargets(Window, Window, Window);
            FixtureShellTree(ShellTree.SearchBroken);
            try
            {
                reader.Read(TestTarget());
                throw new InvalidOperationException(
                    "A failed provider must not produce a shell target."
                );
            }
            catch (COMException) { }
        }
        Check(FixtureTaskbarReferences() == 0);
    }

    private static void SearchCards(ShellSearchInspection reader)
    {
        foreach (var tree in new[] { ShellTree.SearchRecent, ShellTree.SearchTop })
        {
            FixtureShellTree(tree);
            Check(
                reader.Read(TestTarget()).Item is { App: StandardApp.Settings, Left: 5, Right: 60 }
            );
            Check(
                reader
                    .Read(
                        TestTarget() with
                        {
                            Point = new() { X = 70, Y = 20 },
                        }
                    )
                    .Item
                    is null
            );
            Check(FixtureTaskbarReferences() == 1);
        }
        foreach (
            var tree in new[] { ShellTree.SearchRecentSettingsPage, ShellTree.SearchTopBlocked }
        )
        {
            FixtureShellTree(tree);
            Check(reader.Read(TestTarget()).Item is null);
            Check(FixtureTaskbarReferences() == 1);
        }
        FixtureShellTree(ShellTree.SearchTopProtrusion);
        Check(reader.Read(TestTarget()).Item?.App == StandardApp.Settings);
        Check(
            reader
                .Read(
                    TestTarget() with
                    {
                        Point = new() { X = 50, Y = 20 },
                    }
                )
                .Item
                is null
        );
        Check(
            reader
                .Read(
                    TestTarget() with
                    {
                        Point = new() { X = 65, Y = 20 },
                    }
                )
                .Item?.App == StandardApp.Explorer
        );
        Check(FixtureTaskbarReferences() == 1);
    }

    private static void SearchResultNames()
    {
        Check(
            ShellSearchApp.Identify("設定、システム、1/4", ["設定", "システム"])
                == StandardApp.Settings
        );
        Check(
            ShellSearchApp.Identify("File Explorer, System", ["File Explorer", "System"])
                == StandardApp.Explorer
        );
        Check(
            ShellSearchApp.Identify("Task Manager, System", ["Task Manager", "System"])
                == StandardApp.TaskManager
        );
        Check(ShellSearchApp.Identify("Settings, App", ["Settings"]) is null);
        Check(ShellSearchApp.Identify("Settings, App", ["Settings", "App"]) is null);
        Check(ShellSearchApp.Identify("Settings, App", ["Settings", "System setting"]) is null);
        Check(ShellSearchApp.Identify("Settings, Web", ["Settings", "App"]) is null);
        Check(ShellSearchApp.Identify("Settings, App", ["Settings for Windows", "App"]) is null);
        Check(ShellSearchApp.Identify("Calculator, App", ["Calculator", "App"]) is null);
        Check(
            ShellSearchApp.Identify(
                "ディスプレイの設定、システム設定",
                ["ディスプレイの設定", "システム設定"]
            )
                is null
        );
        Check(
            ShellSearchApp.CardApp("履歴、タスク マネージャー、システム", ShellSearchSection.Recent)
                == StandardApp.TaskManager
        );
        Check(
            ShellSearchApp.CardApp("File Explorer, System", ShellSearchSection.TopApps)
                == StandardApp.Explorer
        );
        Check(ShellSearchApp.CardApp("Settings, Folder", ShellSearchSection.Recent) is null);
        Check(ShellSearchApp.CardApp("Settings, File", ShellSearchSection.Recent) is null);
        Check(
            ShellSearchApp.CardApp("Recent, Settings, System", ShellSearchSection.TopApps) is null
        );
        Check(
            ShellSearchApp.CardApp("File Explorer, Settings, System", ShellSearchSection.Recent)
                is null
        );
        var sameApp = new ShellSearchView(
            (long)Window,
            Owner,
            [
                new(
                    new(0, 0, 40, 40),
                    StandardApp.Settings,
                    new(new Rectangle(2, 2, 36, 36), ShellSearchSection.Recent)
                ),
                new(
                    new(50, 0, 40, 40),
                    StandardApp.Settings,
                    new(new Rectangle(52, 2, 36, 36), ShellSearchSection.TopApps)
                ),
            ]
        );
        Check(sameApp.At(new() { X = 10, Y = 10 }) is { App: StandardApp.Settings, Left: 2 });
        Check(sameApp.At(new() { X = 60, Y = 10 }) is { App: StandardApp.Settings, Left: 52 });
        Check(sameApp.At(new() { X = 50, Y = 10 }) is null);
    }

    private static void PointSources()
    {
        using (var api = new NativeUia.Reference(FixtureShellAutomation()))
        {
            const ShellLaunchSurface taskbar = ShellLaunchSurface.Taskbar;
            const ShellLaunchSurface menu = ShellLaunchSurface.TaskbarMenu;
            const ShellContextSource background = ShellContextSource.TaskbarBackground;
            Check(
                PointRead(api, ShellTree.TaskbarStart, taskbar).Context
                    == ShellContextSource.StartButton
            );
            Check(PointRead(api, ShellTree.TaskbarApp, taskbar) == ShellLaunchHit.Unresolved());
            Check(PointRead(api, ShellTree.TaskbarBackground, taskbar).Context == background);
            var task = PointRead(api, ShellTree.TaskbarMenu, menu, background);
            Check(
                task.Item
                    is {
                        App: StandardApp.TaskManager,
                        Route: StandardAppLaunchRoute.TaskbarContextClick
                    }
            );
            Check(PointRead(api, ShellTree.TaskbarMenu, menu).Item is null);
            Check(
                PointRead(api, ShellTree.TaskbarMenuWithoutSettings, menu, background).Item is null
            );
            Check(
                PointRead(api, ShellTree.DesktopEmpty, ShellLaunchSurface.Desktop)
                    == ShellLaunchHit.Unresolved(ShellReadStage.Surface)
            );
            Check(
                PointRead(api, ShellTree.QuickLinkDisabled, ShellLaunchSurface.QuickLink).Stage
                    == ShellReadStage.RecognizedCaption
            );
            FixtureTargets(Window, Window, 103);
            Check(PointRead(api, ShellTree.TaskbarStart, taskbar) == ShellLaunchHit.Unresolved());
            FixtureTargets(Window, Window, Window);
        }
        Check(FixtureTaskbarReferences() == 0);
    }

    private static ShellLaunchHit PointRead(
        NativeUia.Reference api,
        ShellTree tree,
        ShellLaunchSurface surface,
        ShellContextSource context = ShellContextSource.None
    )
    {
        FixtureShellTree(tree);
        var hit = ShellPointInspection.Read(api.Value, TestTarget(context), surface);
        Check(FixtureTaskbarReferences() == 1);
        return hit;
    }

    private static ShellLaunchTarget TestTarget(
        ShellContextSource context = ShellContextSource.None
    ) => new(new Point { X = 10, Y = 20 }, Window, Owner, context);

    private static void Check(bool result)
    {
        if (!result)
            throw new InvalidOperationException(
                "The Shell inspection fixture did not match its expected result."
            );
    }
}
