#if WINDOWS_E2E
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static NativeMethods;

internal static class E2EInput
{
    private const string ScopePrefix = @"Local\ShortcutExpertE2E-";
    private static EventWaitHandle? scope;
    private static uint fixtureProcess;
    private static string scopeName = "";
    private static readonly HashSet<uint> pressed = [];

    internal static int? ValidateMode(string mode) =>
        mode switch
        {
            "--e2e-input-self-test" => SelfTest(),
            "--observe" or "--window-validation-consented" or "--close-validation-consented" =>
                Initialize() ? null : 2,
            _ => null,
        };

    private static bool Initialize() => OnDefaultDesktop() && HasIsolatedData() && OpenScope();

    private static bool HasIsolatedData() =>
        Environment.GetEnvironmentVariable("COACH_TEST_DATA_DIR") is { } data
        && Path.IsPathFullyQualified(data);

    private static bool OpenScope()
    {
        string name = Environment.GetEnvironmentVariable("COACH_E2E_SCOPE") ?? "";
        if (!name.StartsWith(ScopePrefix, StringComparison.Ordinal))
            return false;
        if (!Guid.TryParseExact(name[ScopePrefix.Length..], "N", out _))
            return false;
        uint.TryParse(
            Environment.GetEnvironmentVariable("COACH_E2E_FIXTURE_PID"),
            out fixtureProcess
        );
        scopeName = name;
        return fixtureProcess != 0 && EventWaitHandle.TryOpenExisting(name, out scope);
    }

    private static bool OnDefaultDesktop()
    {
        nint input = OpenInputDesktop(0, false, 1);
        if (input == 0)
            return false;
        try
        {
            return IsDefault(input) && IsDefault(GetThreadDesktop(GetCurrentThreadId()));
        }
        finally
        {
            CloseDesktop(input);
        }
    }

    private static bool IsDefault(nint handle)
    {
        var name = new StringBuilder(128);
        return GetUserObjectInformationW(handle, 2, name, 256, out _)
            && name.ToString() == "Default";
    }

    internal static bool TryAdmit(ref MouseData input, nint message)
    {
        uint button = message switch
        {
            0x201 or 0x202 => 1,
            0x204 or 0x205 => 2,
            _ => 0,
        };
        return TryAdmit(
            ref input.Flags,
            new Input
            {
                Extra = input.Extra,
                Token = button,
                Point = input.Point,
                Injected = LLMHF_INJECTED,
                Release = message is 0x202 or 0x205,
            }
        );
    }

    internal static bool TryAdmit(ref KeyData input) =>
        TryAdmit(
            ref input.Flags,
            new Input
            {
                Extra = input.Extra,
                Token = 256 + ModifierKey(input),
                Injected = LLKHF_INJECTED,
                Release = (input.Flags & 0x80) != 0,
            }
        );

    private static uint ModifierKey(KeyData input) =>
        input.Key switch
        {
            0x12 => (input.Flags & 1) != 0 ? 0xA5u : 0xA4u,
            0x10 => input.Scan == 0x36 ? 0xA1u : 0xA0u,
            _ => input.Key,
        };

    private static bool TryAdmit(ref uint flags, Input input)
    {
        if (scope?.WaitOne(0) != true)
        {
            pressed.Clear();
            return false;
        }
        return Admit(ref flags, input);
    }

    private static bool Admit(ref uint flags, Input input)
    {
        if (!input.IsUnmarked(flags))
            return false;
        if (!Track(input))
            return false;
        flags &= ~input.Injected;
        return true;
    }

    private static bool Track(Input input)
    {
        // The validated gesture may release after the fixture loses foreground.
        if (input.Release)
            return pressed.Remove(input.Token);
        nint window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out uint foreground);
        bool expected =
            foreground == fixtureProcess || IsShellContinuation(input, window, foreground);
        return expected && (input.Token == 0 || pressed.Add(input.Token));
    }

    private readonly record struct ShellHost(nint Window, string Class);

    private static bool IsShellContinuation(Input input, nint window, uint process)
    {
        if (process == 0)
            return false;
        if (
            input.Injected == LLMHF_INJECTED
            && input.Token == 1
            && pressed.Count == 0
            && PermittedShellClick(input, window)
        )
            return true;
        GetWindowThreadProcessId(GetShellWindow(), out uint shell);
        if (shell != process)
            return false;
        var name = new StringBuilder(80);
        GetClassNameW(window, name, name.Capacity);
        var host = new ShellHost(window, name.ToString());
        return IsSwitcherContinuation(input, host) || IsOverlayContinuation(input, host);
    }

    private static bool PermittedShellClick(Input input, nint foreground)
    {
        nint target = GetAncestor(WindowFromPhysicalPoint(input.Point), GA_ROOT);
        bool search = ShortcutExpert.Detection.ShellSearchLaunchObserver.IsSearch(foreground);
        if (
            !(search && target == foreground)
            && !(
                (search || target == foreground)
                && ShortcutExpert.Detection.StartMenuLaunchObserver.VisibleStart(target)
            )
        )
            return false;
        return SearchClickPermit.Consume(scopeName, target, input.Point.X, input.Point.Y);
    }

    private static bool IsOverlayContinuation(Input input, ShellHost host)
    {
        if (host.Class != "XamlExplorerHostIslandWindow" || pressed.Count != 0)
            return false;
        return input.Token >= 256
            && OverlayPermit.Consume(scopeName, host.Window, input.Token - 256);
    }

    private static bool IsSwitcherContinuation(Input input, ShellHost host)
    {
        const uint LeftAlt = 256 + 0xA4;
        const uint Tab = 256 + 9;
        const uint Escape = 256 + 0x1B;
        if (input.Token is not (Tab or Escape) || !pressed.Contains(LeftAlt))
            return false;
        return host.Class
            is "MultitaskingViewFrame"
                or "XamlExplorerHostIslandWindow"
                or "ForegroundStaging";
    }

    private static int SelfTest() =>
        TestAdmission(LLMHF_INJECTED)
        && TestAdmission(LLKHF_INJECTED)
        && TestModifierIdentities()
        && OverlayPermit.SelfTest()
        && SearchClickPermit.SelfTest()
            ? 0
            : 1;

    private static bool TestModifierIdentities() =>
        ModifierKey(new KeyData { Key = 0x12 }) == ModifierKey(new KeyData { Key = 0xA4 })
        && ModifierKey(new KeyData { Key = 0xA4 }) != ModifierKey(new KeyData { Key = 0xA5 })
        && ModifierKey(new KeyData { Key = 0xA0 }) != ModifierKey(new KeyData { Key = 0xA1 });

    private static bool TestAdmission(uint injected)
    {
        var release = new Input
        {
            Token = 1,
            Injected = injected,
            Release = true,
        };
        uint flags = injected | 0x80;
        if (Admit(ref flags, release))
            return false;
        pressed.Add(release.Token);
        if (Admit(ref flags, release with { Extra = 42 }))
            return false;
        uint lowerIntegrity = flags | 2;
        if (Admit(ref lowerIntegrity, release))
            return false;
        return Admit(ref flags, release) && flags == 0x80 && pressed.Count == 0;
    }

    private readonly struct Input
    {
        internal nuint Extra { get; init; }
        internal uint Token { get; init; }
        internal uint Injected { get; init; }
        internal bool Release { get; init; }
        internal NativeMethods.Point Point { get; init; }

        internal bool IsUnmarked(uint flags) => Extra == 0 && (flags & (Injected | 2)) == Injected;
    }

    [DllImport("user32.dll")]
    private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("user32.dll")]
    private static extern nint GetThreadDesktop(uint thread);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(
        nint handle,
        int index,
        StringBuilder name,
        int length,
        out int needed
    );
}
#endif
