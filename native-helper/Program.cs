using System.Windows.Forms;
using ShortcutExpert.Detection;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if (args.Length == 2)
            return RunWorker(args[0], args[1]);
        if (args.Length != 1)
            return 2;
#if WINDOWS_E2E
        if (E2EInput.ValidateMode(args[0]) is int exit)
            return exit;
#endif
        return RunObserver(args[0]);
    }

    private static int RunWorker(string mode, string parentArgument)
    {
        if (!int.TryParse(parentArgument, out int parent))
            return 2;
        return mode switch
        {
            "--taskbar-worker" => TaskbarQuery.RunWorker(parent),
            "--taskbar-worker-fixture" => TaskbarQuery.RunWorker(parent, fixture: true),
            "--shell-launch-worker" => ShellLaunchInspection.Run(parent),
            "--start-launch-worker" => ShellStartMenuInspection.Run(parent),
            "--search-launch-worker" => Task.Run(() => ShellSearchInspection.Run(parent))
                .GetAwaiter()
                .GetResult(),
            "--start-catalog-worker" => ShellLaunchCatalog.RunStartWorker(parent),
            "--close-button-worker" => WindowCloseButtonInspection.RunWorker(parent),
            _ => 2,
        };
    }

    private static int RunObserver(string mode)
    {
        switch (mode)
        {
            case "--observe":
                return ObserverHost.Run();
            case "--window-validation-consented":
                return ObserverHost.Run(windowValidation: true);
            case "--close-validation-consented":
                return ObserverHost.Run(closeValidation: true);
            case "--fixture":
                return ObserverHost.Run(fixture: true);
            case "--self-test":
                return ObserverHost.SelfTest();
            case "--taskbar-query-self-test":
                return TaskbarQuery.SelfTest().GetAwaiter().GetResult();
            default:
                Console.Error.WriteLine("Unknown observer mode.");
                return 2;
        }
    }
}
