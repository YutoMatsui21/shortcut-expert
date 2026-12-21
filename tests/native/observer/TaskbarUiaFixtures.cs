using System.Runtime.InteropServices;
using ShortcutExpert.Detection;

namespace ShortcutExpert.Tests;

internal static partial class Program
{
    private enum TrayLayout
    {
        Normal,
        FractionalShift,
        Duplicate,
        Overlap,
        Offscreen,
        Overflow,
        InvalidRect,
        WrongClass,
        BadArray,
        NoButtons,
        HiddenTray,
        VerticalTray,
        SearchOpener,
        HiddenOpener,
        InvalidOpener,
    }

    [LibraryImport(Library)]
    private static partial void FixtureTaskbarLayout(TrayLayout layout);

    [LibraryImport(Library)]
    private static partial int FixtureTaskbarReferences();

    [LibraryImport(Library)]
    private static partial nint FixtureTaskbarAutomation();

    private static void TaskbarUiaFixtures()
    {
        using (var client = new NativeUia.Reference(FixtureTaskbarAutomation()))
        {
            var baseline = ReadTray(client.Value, TrayLayout.Normal);
            Equal<string?>(null, baseline.Error);
            Equal(620L, baseline.Root);
            Equal(10.25, baseline.X);
            Equal(2, baseline.Items.Length);
            Equal("Appid: fixture-a", baseline.Items[0].Id);
            Equal(35.25, baseline.Items[0].X);
            Equal("Appid: fixture-b", baseline.Items[1].Id);
            Equal("StartButton", baseline.MenuOpeners.Single().Id);
            Equal(true, baseline.IsMenuOpener(new() { X = 20, Y = 20 }));
            Equal(false, baseline.IsMenuOpener(new() { X = 40, Y = 20 }));
            var search = ReadTray(client.Value, TrayLayout.SearchOpener);
            Equal("SearchButton", search.MenuOpeners.Single().Id);
            Equal(true, baseline.Same(search));
            Equal(0, ReadTray(client.Value, TrayLayout.HiddenOpener).MenuOpeners.Length);
            var unusableOpener = ReadTray(client.Value, TrayLayout.InvalidOpener);
            Equal(0, unusableOpener.MenuOpeners.Length);
            Equal(true, baseline.Same(unusableOpener));
            Equal(99.5, baseline.Items[1].X);
            Equal(true, baseline.Same(ReadTray(client.Value, TrayLayout.Normal)));
            var shifted = ReadTray(client.Value, TrayLayout.FractionalShift);
            Equal(35.5, shifted.Items[0].X);
            Equal(false, baseline.Same(shifted));
            for (
                TrayLayout layout = TrayLayout.Duplicate;
                layout <= TrayLayout.VerticalTray;
                layout++
            )
            {
                var invalid = ReadTray(client.Value, layout);
                Equal("unknown", invalid.Error);
                Equal(0, invalid.Items.Length);
            }
        }
        Equal(0, FixtureTaskbarReferences());
    }

    private static TaskbarSnapshot ReadTray(nint client, TrayLayout layout)
    {
        FixtureTaskbarLayout(layout);
        var result = TaskbarInspection.Read(client);
        // Only the long-lived automation client can survive a successful or rejected snapshot.
        Equal(1, FixtureTaskbarReferences());
        return result;
    }
}
