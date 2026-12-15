// Compiled into the driver and the explicitly enabled test helper only.
// A permit belongs to one observed Shell HWND, key and trial. Only the
// verifier can reach this step after checking the corresponding visible UI.
internal static class OverlayPermit
{
    private static string Name(string scope, nint host, uint key) =>
        $"{scope}-overlay-{host}-{key}";

    internal static bool ValidKey(uint key) => key is 0x1b or 0x36 or 0x34;

    internal static EventWaitHandle? Issue(nint host, int[] events)
    {
        var scope = Environment.GetEnvironmentVariable("COACH_E2E_SCOPE");
        if (string.IsNullOrEmpty(scope) || events is not [var key, var release])
            return null;
        if (!ValidKey((uint)key) || release != -key)
            return null;
        return Create(Name(scope, host, (uint)key));
    }

    private static EventWaitHandle? Create(string name)
    {
        var handle = new EventWaitHandle(true, EventResetMode.AutoReset, name, out bool created);
        if (created)
            return handle;
        handle.Dispose();
        return null;
    }

    internal static bool Consume(string scope, nint host, uint key)
    {
        if (
            !ValidKey(key)
            || !EventWaitHandle.TryOpenExisting(Name(scope, host, key), out var permit)
        )
            return false;
        using (permit)
            return permit.WaitOne(0);
    }

    internal static bool SelfTest()
    {
        var scope = $@"Local\ShortcutExpertE2E-{Guid.NewGuid():N}";
        using var permit = Create(Name(scope, 11, 0x36));
        using var disallowed = Create(Name(scope, 11, 0x30));
        return permit != null
            && !Consume(scope, 11, 0x30)
            && !Consume(scope, 12, 0x36)
            && !Consume(scope, 11, 0x34)
            && Consume(scope, 11, 0x36)
            && !Consume(scope, 11, 0x36);
    }
}
