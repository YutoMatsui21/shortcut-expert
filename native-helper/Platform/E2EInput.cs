#if WINDOWS_E2E
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using static NativeMethods;

internal static class E2EInput
{
    private static nuint marker;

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
        string? desktop = Environment.GetEnvironmentVariable("COACH_E2E_DESKTOP");
        string? tag = Environment.GetEnvironmentVariable("COACH_E2E_INPUT_TAG");
        if (desktop is null || !desktop.StartsWith("ShortcutExpertE2E-", StringComparison.Ordinal))
            return false;
        if (
            !nuint.TryParse(tag, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out marker)
            || marker == 0
        )
            return false;
        nint input = OpenInputDesktop(0, false, 1);
        if (input == 0)
            return false;
        try
        {
            return HasName(input, desktop)
                && HasName(GetThreadDesktop(GetCurrentThreadId()), desktop);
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

    internal static bool TryAdmit(nuint extra, ref uint flags, uint injected, uint lowerIntegrity)
    {
        if (extra == 0 || extra != marker)
            return false;
        if ((flags & (injected | lowerIntegrity)) != injected)
            return false;
        flags &= ~injected;
        return true;
    }

    private static int SelfTest()
    {
        marker = 123;
        return
            TestFlags(LLMHF_INJECTED, LLMHF_LOWER_IL_INJECTED)
            && TestFlags(LLKHF_INJECTED, LLKHF_LOWER_IL_INJECTED)
            ? 0
            : 1;
    }

    private static bool TestFlags(uint injected, uint lowerIntegrity)
    {
        uint flags = injected | 0x80;
        if (TryAdmit(124, ref flags, injected, lowerIntegrity) || flags != (injected | 0x80))
            return false;
        if (!TryAdmit(123, ref flags, injected, lowerIntegrity) || flags != 0x80)
            return false;
        flags = injected | lowerIntegrity;
        if (TryAdmit(123, ref flags, injected, lowerIntegrity))
            return false;
        flags = 0;
        return !TryAdmit(123, ref flags, injected, lowerIntegrity);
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
