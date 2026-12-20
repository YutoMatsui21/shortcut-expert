using System.IO;
using System.Runtime.InteropServices;
using ShortcutExpert.Detection;
using static NativeMethods;

namespace ShortcutExpert.Tests;

internal static partial class Program
{
    internal const string FixturePackage = "Fictional.Package_123456789abcd!App";

    [LibraryImport(Library)]
    private static partial void FixtureNewAppWindow(int ready);

    private static void RegisteredLaunchFixtures()
    {
        var first = Directory.CreateTempSubdirectory("coach-launch-");
        var second = Directory.CreateTempSubdirectory("coach-launch-");
        try
        {
            string image = Environment.ProcessPath!;
            CreateLaunchFixtureLinks(first.FullName, second.FullName, image);
            var links = new DesktopLaunchLinks([first.FullName, second.FullName]);
            using var apps = new RegisteredLaunchApps(() => RegisteredFixture(image), links);
            AssertRegisteredLaunches(apps, image);
            CheckDesktopFixtureLinks(links, image);
        }
        finally
        {
            RemoveLaunchFixtureLinks(first);
            RemoveLaunchFixtureLinks(second);
        }
    }

    private static void CreateLaunchFixtureLinks(string first, string second, string image)
    {
        var scripts = LaunchShellLink.Create("WScript.Shell");
        try
        {
            SaveLaunchLink(scripts, Path.Join(first, "Direct.lnk"), image, "");
            SaveLaunchLink(scripts, Path.Join(first, "Content.lnk"), image, "document.txt");
            SaveLaunchLink(scripts, Path.Join(first, "Duplicate.lnk"), image, "");
            SaveLaunchLink(scripts, Path.Join(second, "Duplicate.lnk"), image, "");
        }
        finally
        {
            LaunchShellLink.Release(scripts);
        }
    }

    private static void SaveLaunchLink(dynamic scripts, string path, string image, string arguments)
    {
        object link = scripts.CreateShortcut(path);
        try
        {
            dynamic shortcut = link;
            shortcut.TargetPath = image;
            shortcut.Arguments = arguments;
            shortcut.Save();
        }
        finally
        {
            LaunchShellLink.Release(link);
        }
    }

    private static void RemoveLaunchFixtureLinks(DirectoryInfo directory)
    {
        foreach (string name in new[] { "Direct.lnk", "Content.lnk", "Duplicate.lnk" })
            File.Delete(Path.Join(directory.FullName, name));
        directory.Delete();
    }

    private static void CheckDesktopFixtureLinks(DesktopLaunchLinks links, string image)
    {
        Equal(true, links.OpensApp("Direct", image));
        Equal(false, links.OpensApp("Direct", @"C:\Different.exe"));
        Equal(false, links.OpensApp("Content", image));
        Equal(false, links.OpensApp("Duplicate", image));
        Equal(false, links.OpensApp("Unregistered", image));
    }

    private static ShellCatalogFixture RegisteredFixture(string image) =>
        new([
            new("Packaged", FixturePackage),
            new("Direct", "direct-id", image),
            new("Content", "content-id", image),
            new("Ambiguous", FixturePackage.Replace("Fictional", "First")),
            new("Ambiguous", FixturePackage.Replace("Fictional", "Second")),
            new("Folder", "folder-id", image, IsFolder: true),
            new("Forged", "forged-id", image, RegisteredId: "unrelated-id"),
        ]);

    private static void AssertRegisteredLaunches(RegisteredLaunchApps apps, string image)
    {
        var package = new LaunchIdentity(FixturePackage.ToUpperInvariant(), true);
        var desktop = new LaunchIdentity(image.ToUpperInvariant(), false);
        Equal(package, apps.Start("tile-P~" + FixturePackage, "Packaged"));
        Equal(package, apps.Search("Packaged"));
        Equal(desktop, apps.Start("W~direct-id", "Direct, App"));
        Equal(desktop, apps.Search("Direct"));
        Equal<LaunchIdentity?>(null, apps.Start("W~" + FixturePackage, "Packaged"));
        Equal<LaunchIdentity?>(null, apps.Start("W~direct-id", "Not Direct"));
        Equal<LaunchIdentity?>(null, apps.Start("W~forged-id", "Forged"));
        Equal<LaunchIdentity?>(null, apps.Start("Unknown", "Direct"));
        foreach (string label in new[] { "Ambiguous", "Content", "Folder", "Settings", "Missing" })
            Equal<LaunchIdentity?>(null, apps.Search(label));
    }

    private static void WindowLaunchIdentities()
    {
        var package = new LaunchIdentity(FixturePackage, true);
        var image = new LaunchIdentity(
            Path.Join(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"Fictional\Example.exe"
            ),
            false
        );
        FixtureNewAppWindow(1);
        Equal(true, LaunchIdentityWindow.Matches(723, image));
        Equal(false, LaunchIdentityWindow.Matches(710, image));
        Equal(false, LaunchIdentityWindow.Matches(StartSurface, package));
        Equal(true, LaunchIdentityWindow.Matches(723, package));
        Equal(true, LaunchIdentityWindow.Matches(713, package));
        Equal(false, LaunchIdentityWindow.Matches(713, package with { Value = "other-package" }));
        Equal(false, LaunchIdentityWindow.Matches(721, package));
        Equal(false, LaunchIdentityWindow.Matches(717, package));
        FixtureNewAppWindow(0);
    }

    private static void StartSupplementalLayout()
    {
        var app = new LaunchIdentity(FixturePackage, true);
        var generic = new ShellLaunchItem(
            StartSurface,
            (uint)StartSurface,
            120,
            0,
            160,
            40,
            null,
            StandardAppLaunchRoute.StartClick,
            false,
            app
        );
        var standardView = StartView() with { Layout = "layout-1" };
        var supplemental = new StartMenuLaunchView(StartSurface, [generic]) { Layout = "layout-1" };
        long at = 0;
        var menu = StartObserver();
        menu.Open(StartSurface);
        at = 100;
        menu.Poll();
        menu.Poll();
        var genericPoint = new NativeMethods.Point { X = 140, Y = 10 };
        Equal(app, menu.Hit(StartSurface, genericPoint)?.Item?.Identity);
        menu.Move(StartSurface, new() { X = 10, Y = 10 });
        menu.Move(StartSurface, genericPoint);
        Equal(app, menu.Hit(StartSurface, genericPoint)?.Item?.Identity);

        standardView = standardView with { Layout = "layout-2" };
        menu.Poll();
        menu.Poll();
        Equal<ShellLaunchHit?>(null, menu.Hit(StartSurface, genericPoint));
        menu.Stop();

        StartMenuLaunchObserver StartObserver()
        {
            var observer = new StartMenuLaunchObserver(
                _ => Task.FromResult<StartMenuLaunchView?>(standardView),
                () => at,
                null,
                _ => Task.FromResult<StartMenuLaunchView?>(supplemental)
            );
            observer.Start();
            return observer;
        }
    }

    private static void GenericShellResult(bool activatedExisting)
    {
        const nint target = 723;
        var capture = LaunchCapture();
        long clock = 100;
        var view = new StartMenuLaunchView(
            StartSurface,
            [
                new(
                    StartSurface,
                    (uint)StartSurface,
                    0,
                    0,
                    30,
                    30,
                    null,
                    StandardAppLaunchRoute.StartClick,
                    false,
                    new(FixturePackage, true)
                ),
            ]
        );
        using var observer = new ShellMouseLaunchObserver(
            capture.Session,
            capture.Sink,
            now: () => clock,
            readStart: _ => Task.FromResult<StartMenuLaunchView?>(view)
        );
        FixtureTargets(StartSurface, StartSurface, StartSurface);
        FixturePointer(10, 10);
        FixtureNewAppWindow(0);
        try
        {
            observer.Start(1);
            clock = 200;
            observer.Poll();
            observer.Poll();
            IssueGenericClick(observer);
            FixtureNewAppWindow(1);
            FixtureTargets(target, target, target);
            clock = 250;
            if (activatedExisting)
                observer.WindowEvent(LaunchEvent(EVENT_SYSTEM_FOREGROUND, SettingsTarget, 225));
            observer.WindowEvent(LaunchEvent(EVENT_OBJECT_CREATE, target, 230));
            observer.WindowEvent(LaunchEvent(EVENT_SYSTEM_FOREGROUND, target, 240));
            observer.ConfirmActive();
            if (activatedExisting)
                Equal(0, capture.Output.Count);
            else
                RequireGenericProof(capture.Output);
        }
        finally
        {
            FixtureNewAppWindow(0);
        }
    }

    private static void IssueGenericClick(ShellMouseLaunchObserver observer)
    {
        var mouse = new MouseData
        {
            Point = new() { X = 10, Y = 10 },
            Time = 205,
        };
        Equal(true, observer.Mouse(WM_LBUTTONDOWN, mouse));
        mouse.Time = 210;
        Equal(true, observer.Mouse(WM_LBUTTONUP, mouse));
        Equal(true, observer.Waiting);
        Equal(false, observer.WaitingForStandard);
    }

    private static Observer.WindowEvent LaunchEvent(uint kind, nint window, uint at) =>
        new(kind, window, (OBJID_WINDOW, CHILDID_SELF), (1, at));

    private static void RequireGenericProof(List<object> output)
    {
        var candidate = (CandidateEnvelope)output.Single();
        var proof = (AppLaunchProof)
            ((IndependentResultsEvidence)candidate.evidence).results.Single();
        Equal(StandardAppLaunchRoute.StartClick, proof.route);
        Equal(StandardAppLaunchResult.NewWindow, proof.result);
    }

    internal sealed record ShellCatalogFixture(RegisteredAppFixture[] Entries)
    {
        public ShellCatalogFixture NameSpace(string name) => this;

        public RegisteredAppFixture[] Items() => Entries;

        public RegisteredAppFixture? ParseName(string id) =>
            Entries.SingleOrDefault(app => app.Path == id);
    }

    internal sealed record RegisteredAppFixture(
        string Name,
        string Path,
        string? Image = null,
        bool IsFolder = false,
        string? RegisteredId = null
    )
    {
        public string? ExtendedProperty(string name) =>
            name switch
            {
                "System.AppUserModel.ID" => RegisteredId ?? Path,
                "System.Link.TargetParsingPath" => Image,
                _ => null,
            };
    }
}
