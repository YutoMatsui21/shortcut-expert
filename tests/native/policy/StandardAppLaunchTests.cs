using ShortcutExpert.Detection;
using static NativeMethods;

internal static partial class Program
{
    private static void CheckStandardAppLaunch()
    {
        CheckShellLaunchClicks();
        Check(
            "dedicated launches require a matching foreground after physical input and release once",
            () =>
            {
                string date = "2026-12-17";
                var launch = new StandardAppLaunchPolicy(() => date);
                launch.Key(VK_LWIN, true, false, false, LaunchModifiers.None, 11, 100);
                launch.Key(0x49, true, false, false, LaunchModifiers.Win, 11, 110);
                Equal(false, launch.CanConfirm(11, 130));
                Equal(false, launch.CanConfirm(22, 109));
                Equal(true, launch.CanConfirm(22, 130));
                Equal<StandardAppLaunchPolicy.Confirmation?>(
                    null,
                    launch.Foreground(22, StandardApp.Settings, 130)
                );
                date = "2026-12-18";
                var confirmed = launch.Key(0x49, false, false, false, LaunchModifiers.Win, 22, 140);
                Equal(StandardApp.Settings, confirmed?.Proof.app);
                Equal(StandardAppLaunchRoute.WinI, confirmed?.Proof.route);
                Equal("2026-12-17", confirmed?.Date);
                Equal(false, launch.CanConfirm(22, 150));
            }
        );

        Check(
            "a late Win+digit result cannot confirm a subsequent Win+E",
            () =>
            {
                var launch = new StandardAppLaunchPolicy();
                launch.Key(VK_LWIN, true, false, false, LaunchModifiers.None, 11, 100);
                launch.Key(0x31, true, false, false, LaunchModifiers.Win, 0, 110);
                launch.Key(0x45, true, false, false, LaunchModifiers.Win, 11, 120);
                launch.Key(0x45, false, false, false, LaunchModifiers.Win, 11, 130);
                Equal<StandardAppLaunchPolicy.Confirmation?>(
                    null,
                    launch.Foreground(22, StandardApp.Explorer, 140)
                );
                launch.Key(0x45, true, false, false, LaunchModifiers.Win, 11, 5500);
                launch.Key(0x45, false, false, false, LaunchModifiers.Win, 11, 5510);
                Equal(
                    StandardApp.Explorer,
                    launch.Foreground(22, StandardApp.Explorer, 5530)?.Proof.app
                );
            }
        );

        Check(
            "launch conflicts, unknown modifiers, repeats and expired results do not count",
            () =>
            {
                var launch = new StandardAppLaunchPolicy();
                launch.Key(0x45, true, false, false, LaunchModifiers.Win, 11, 100);
                Equal(false, launch.CanConfirm(22, 110));
                launch.Key(VK_LWIN, true, false, false, LaunchModifiers.None, 11, 200);
                launch.Key(0x45, true, false, true, LaunchModifiers.Win, 11, 210);
                Equal(false, launch.CanConfirm(22, 230));
                launch.Key(0x45, true, false, false, LaunchModifiers.Win, 11, 300);
                launch.Key(0x45, false, true, false, LaunchModifiers.Win, 11, 320);
                Equal(false, launch.CanConfirm(22, 330));
                launch.Key(VK_LCONTROL, true, false, false, LaunchModifiers.None, 11, 400);
                launch.Key(VK_LSHIFT, true, false, false, LaunchModifiers.Control, 11, 410);
                launch.Key(
                    0x1B,
                    true,
                    false,
                    false,
                    LaunchModifiers.Control | LaunchModifiers.Shift,
                    11,
                    420
                );
                Equal<StandardAppLaunchPolicy.Confirmation?>(
                    null,
                    launch.Key(
                        0x1B,
                        false,
                        false,
                        false,
                        LaunchModifiers.Control | LaunchModifiers.Shift,
                        11,
                        430
                    )
                );
                Equal<StandardAppLaunchPolicy.Confirmation?>(
                    null,
                    launch.Foreground(22, StandardApp.Explorer, 450)
                );
                Equal(false, launch.CanConfirm(23, 5500));
            }
        );

        Check(
            "a preceding shell launch leaves the dedicated key result unconfirmed",
            () =>
            {
                var launch = new StandardAppLaunchPolicy();
                launch.CompetingLaunch(100);
                launch.Key(VK_LWIN, true, false, false, LaunchModifiers.None, 11, 110);
                launch.Key(0x45, true, false, false, LaunchModifiers.Win, 11, 120);
                launch.Key(0x45, false, false, false, LaunchModifiers.Win, 11, 130);
                Equal<StandardAppLaunchPolicy.Confirmation?>(
                    null,
                    launch.Foreground(22, StandardApp.Explorer, 140)
                );
            }
        );
    }

    private static void CheckGenericShellLaunch()
    {
        Check("an existing foreground ends generic launch tracking", GenericExistingResult);
        Check("a destroyed window does not prove a new launch", GenericDestroyedResult);
        Check(
            "a generic launch requires both creation and foreground and records once",
            GenericNewResult
        );
    }

    private static ShellLaunchItem GenericLaunchItem() =>
        new(
            10,
            7,
            0,
            0,
            20,
            20,
            null,
            StandardAppLaunchRoute.SearchClick,
            false,
            new("Fictional.Package_123456789abcd!App", true)
        );

    private static void GenericExistingResult()
    {
        var item = GenericLaunchItem();
        var click = new ShellLaunchClick();
        var baseline = new TaskbarWindowBaseline(10, [new(15, 8, 1)]);
        click.Down(new(item, 10, 100, "2026-12-17", Baseline: baseline));
        click.Up(item, 120, 500);
        click.Created(15, 8, 110);
        Equal(true, click.ExistingActivation(new(15, null, 125)));
        Equal(false, click.ExistingActivation(new(17, null, 125)));
        click.ObserveForeground(15, 125);
        Equal<ShellLaunchClick.Match?>(
            null,
            click.Foreground(new(15, null, 125, MatchedProcess: 8))
        );
        Equal(false, click.Waiting);
        click.Created(16, 8, 130);
        Equal<ShellLaunchClick.Match?>(
            null,
            click.Foreground(new(16, null, 135, MatchedProcess: 8))
        );
    }

    private static void GenericDestroyedResult()
    {
        var item = GenericLaunchItem();
        var click = new ShellLaunchClick();
        click.Down(new(item, 10, 200, "2026-12-17"));
        click.Up(item, 220, 500);
        click.Created(15, 8, 230);
        click.Destroyed(15);
        click.ObserveForeground(15, 235);
        Equal<ShellLaunchClick.Match?>(
            null,
            click.Foreground(new(15, null, 235, MatchedProcess: 8))
        );
    }

    private static void GenericNewResult()
    {
        var item = GenericLaunchItem();
        var click = new ShellLaunchClick();
        click.Down(new(item, 10, 300, "2026-12-17"));
        click.Up(item, 320, 500);
        Equal<ShellLaunchClick.Match?>(
            null,
            click.Foreground(new(16, null, 325, MatchedProcess: 8))
        );
        Equal(true, click.Waiting);
        click.Created(16, 8, 330);
        Equal<ShellLaunchClick.Match?>(
            null,
            click.Foreground(new(16, null, 331, MatchedProcess: 8))
        );
        click.ObserveForeground(16, 332);
        Equal<ShellLaunchClick.Match?>(
            null,
            click.Foreground(new(16, StandardApp.Settings, 335, MatchedProcess: 8))
        );
        var proof =
            click.Foreground(new(16, null, 340, MatchedProcess: 8))?.Proof as AppLaunchProof;
        Equal(item.Route, proof?.route);
        Equal(StandardAppLaunchResult.NewWindow, proof?.result);
        Equal<ShellLaunchClick.Match?>(
            null,
            click.Foreground(new(16, null, 350, MatchedProcess: 8))
        );
    }

    private static StandardAppLaunchProof? StandardProof(ShellLaunchClick.Match? result) =>
        result?.Proof as StandardAppLaunchProof;

    private static void CheckShellLaunchClicks()
    {
        CheckShellLaunchRoutes();
        CheckShellLaunchDeadline();
        CheckDesktopDoubleClick();
    }

    private static void CheckShellLaunchRoutes()
    {
        var routes = new[]
        {
            StandardAppLaunchRoute.StartClick,
            StandardAppLaunchRoute.SearchClick,
            StandardAppLaunchRoute.StartContextClick,
            StandardAppLaunchRoute.TaskbarContextClick,
            StandardAppLaunchRoute.DesktopShortcut,
        };
        foreach (var route in routes)
            Check(
                $"shell launch {route} proves both input and matching foreground",
                () =>
                {
                    var app =
                        route == StandardAppLaunchRoute.TaskbarContextClick
                            ? StandardApp.TaskManager
                            : StandardApp.Settings;
                    var item = new ShellLaunchItem(
                        10,
                        7,
                        0,
                        0,
                        20,
                        20,
                        app,
                        route,
                        route == StandardAppLaunchRoute.DesktopShortcut
                    );
                    var click = new ShellLaunchClick();
                    click.Down(new(item, 10, 100, "2026-12-17"));
                    Equal<ShellLaunchClick.Match?>(null, click.Foreground(new(15, app, 110)));
                    click.Up(item, 120, 500);
                    if (item.DoubleClick)
                    {
                        Equal<ShellLaunchClick.Match?>(null, click.Foreground(new(15, app, 130)));
                        click.Down(new(item, 10, 200, "2026-12-17"));
                        click.Up(item, 220, 500);
                    }
                    Equal<ShellLaunchClick.Match?>(null, click.Foreground(new(10, app, 230)));
                    Equal<ShellLaunchClick.Match?>(
                        null,
                        click.Foreground(new(15, StandardApp.Explorer, 240))
                    );
                    var result = click.Foreground(new(15, app, 250));
                    Equal(route, StandardProof(result)?.route);
                    Equal(app, StandardProof(result)?.app);
                    Equal<ShellLaunchClick.Match?>(null, click.Foreground(new(15, app, 260)));
                }
            );
    }

    private static void CheckShellLaunchDeadline()
    {
        Check(
            "shell click expires and rejects a different target on release",
            () =>
            {
                var click = new ShellLaunchClick();
                var item = new ShellLaunchItem(
                    10,
                    7,
                    0,
                    0,
                    20,
                    20,
                    StandardApp.Explorer,
                    StandardAppLaunchRoute.SearchClick,
                    false
                );
                click.Down(new(item, 10, 100, "2026-12-17"));
                click.Up(item with { App = StandardApp.Settings }, 110, 500);
                Equal<ShellLaunchClick.Match?>(
                    null,
                    click.Foreground(new(15, StandardApp.Explorer, 120))
                );
                click.Down(new(item, 10, 200, "2026-12-17"));
                click.Up(item, 210, 500);
                Equal(
                    StandardApp.Explorer,
                    StandardProof(click.Foreground(new(15, StandardApp.Explorer, 5200)))?.app
                );
                click.Down(new(item, 10, 200, "2026-12-17"));
                click.Up(item, 210, 500);
                Equal<ShellLaunchClick.Match?>(
                    null,
                    click.Foreground(new(15, StandardApp.Explorer, 5201))
                );
                var fromStart = item with { Route = StandardAppLaunchRoute.StartClick };
                click.Down(new(fromStart, 10, 200, "2026-12-17"));
                click.Up(fromStart, 210, 500);
                Equal(
                    StandardApp.Explorer,
                    StandardProof(click.Foreground(new(15, StandardApp.Explorer, 5200)))?.app
                );
                click.Down(new(fromStart, 10, 200, "2026-12-17"));
                click.Up(fromStart, 210, 500);
                Equal<ShellLaunchClick.Match?>(
                    null,
                    click.Foreground(new(15, StandardApp.Explorer, 5201))
                );
                var fromContext = item with { Route = StandardAppLaunchRoute.StartContextClick };
                click.Down(new(fromContext, 10, 200, "2026-12-17"));
                click.Up(fromContext, 210, 500);
                Equal<ShellLaunchClick.Match?>(
                    null,
                    click.Foreground(new(15, StandardApp.Explorer, 2701))
                );
            }
        );
    }

    private static void CheckDesktopDoubleClick()
    {
        Check(
            "desktop double click compares the two presses and their screen positions",
            () =>
            {
                var item = new ShellLaunchItem(
                    10,
                    7,
                    0,
                    0,
                    20,
                    20,
                    StandardApp.Explorer,
                    StandardAppLaunchRoute.DesktopShortcut,
                    true
                );
                var click = new ShellLaunchClick();
                click.Down(new(item, 10, 100, "2026-12-17", new() { X = 5, Y = 5 }));
                click.Up(item, 120, 500);
                click.Down(new(item, 10, 300, "2026-12-17", new() { X = 6, Y = 6 }));
                click.Up(item, 750, 500);
                Equal(
                    StandardApp.Explorer,
                    StandardProof(click.Foreground(new(15, StandardApp.Explorer, 760)))?.app
                );

                click.Down(new(item, 10, 900, "2026-12-17", new() { X = 5, Y = 5 }));
                click.Up(item, 920, 500);
                click.Down(new(item, 10, 1000, "2026-12-17", new() { X = 12, Y = 5 }));
                click.Up(item, 1020, 500);
                Equal<ShellLaunchClick.Match?>(
                    null,
                    click.Foreground(new(15, StandardApp.Explorer, 1040))
                );
            }
        );
    }
}
