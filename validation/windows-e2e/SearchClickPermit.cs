// This one-shot permit is shared by the verifier and the isolated test build.
internal static class SearchClickPermit
{
    private static string Name(string scope, nint root, int x, int y) =>
        $"{scope}-search-{root}-{x}-{y}";

    internal static EventWaitHandle? Issue(string scope, nint root, int x, int y)
    {
        var handle = new EventWaitHandle(
            true,
            EventResetMode.AutoReset,
            Name(scope, root, x, y),
            out bool created
        );
        if (created)
            return handle;
        handle.Dispose();
        return null;
    }

    internal static bool Consume(string scope, nint root, int x, int y)
    {
        if (!EventWaitHandle.TryOpenExisting(Name(scope, root, x, y), out var permit))
            return false;
        using (permit)
            return permit.WaitOne(0);
    }

    internal static bool SelfTest()
    {
        var scope = $@"Local\ShortcutExpertE2E-{Guid.NewGuid():N}";
        using var permit = Issue(scope, 11, -200, 400);
        return permit is not null
            && !Consume(scope, 11, -199, 400)
            && !Consume(scope, 12, -200, 400)
            && Consume(scope, 11, -200, 400)
            && !Consume(scope, 11, -200, 400);
    }
}
