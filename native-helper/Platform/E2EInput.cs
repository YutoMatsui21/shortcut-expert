#if WINDOWS_E2E
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static NativeMethods;

internal static class E2EInput
{
    private static EventWaitHandle? scope;
    private static uint fixtureProcess;

    internal static int? ValidateMode(string mode) =>
        mode switch
        {
            "--e2e-input-self-test" => SelfTest(),
            "--observe" or "--window-validation-consented" or "--close-validation-consented" =>
                Initialize() ? null : 2,
            _ => null,
        };

    private static bool Initialize()
    {
        string? name = Environment.GetEnvironmentVariable("COACH_E2E_SCOPE");
        string? data = Environment.GetEnvironmentVariable("COACH_TEST_DATA_DIR");
        const string prefix = @"Local\ShortcutExpertE2E-";
        if (
            name is null
            || !name.StartsWith(prefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(name[prefix.Length..], "N", out _)
            || data is null
            || !Path.IsPathFullyQualified(data)
            || !uint.TryParse(
                Environment.GetEnvironmentVariable("COACH_E2E_FIXTURE_PID"),
                out fixtureProcess
            )
            || fixtureProcess == 0
        )
            return false;
        nint input = OpenInputDesktop(0, false, 1);
        if (input == 0)
            return false;
        try
        {
            return HasName(input, "Default")
                && HasName(GetThreadDesktop(GetCurrentThreadId()), "Default")
                && EventWaitHandle.TryOpenExisting(name, out scope);
        }
        finally
        {
            CloseDesktop(input);
        }
    }

    private static bool HasName(nint handle, string expected)
    {
        var name = new StringBuilder(128);
        return GetUserObjectInformationW(handle, 2, name, 256, out _)
            && name.ToString() == expected;
    }

    internal static bool TryAdmit(
        nuint extra,
        ref uint flags,
        uint injected,
        uint lowerIntegrity,
        bool release
    )
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint foreground);
        // The window can lose foreground as the tested gesture finishes.
        bool eligible = scope?.WaitOne(0) == true && (release || foreground == fixtureProcess);
        return Admit(extra, ref flags, injected, lowerIntegrity, eligible);
    }

    private static bool Admit(
        nuint extra,
        ref uint flags,
        uint injected,
        uint lowerIntegrity,
        bool eligible
    )
    {
        if (!eligible || extra != 0 || (flags & (injected | lowerIntegrity)) != injected)
            return false;
        flags &= ~injected;
        return true;
    }

    private static int SelfTest()
    {
        return
            TestFlags(LLMHF_INJECTED, LLMHF_LOWER_IL_INJECTED)
            && TestFlags(LLKHF_INJECTED, LLKHF_LOWER_IL_INJECTED)
            ? 0
            : 1;
    }

    private static bool TestFlags(uint injected, uint lowerIntegrity)
    {
        uint flags = injected | 0x80;
        if (Admit(0, ref flags, injected, lowerIntegrity, false) || flags != (injected | 0x80))
            return false;
        if (Admit(42, ref flags, injected, lowerIntegrity, true) || flags != (injected | 0x80))
            return false;
        if (!Admit(0, ref flags, injected, lowerIntegrity, true) || flags != 0x80)
            return false;
        flags = injected | lowerIntegrity;
        if (Admit(0, ref flags, injected, lowerIntegrity, true))
            return false;
        flags = 0;
        return !Admit(0, ref flags, injected, lowerIntegrity, true);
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
        uint size,
        out uint needed
    );
}
#endif
