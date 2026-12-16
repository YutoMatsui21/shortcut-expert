using System.Security.Cryptography;
using static E2EWin32;

// A successful SendInput call does not prove that a hook passed a press.
// Keep only the currently outstanding keys, including the side of modifiers.
internal sealed class FixtureKeys
{
    private readonly List<int> down = [];
    private readonly HashSet<int> denied = [];
    internal readonly nuint RecoveryTag = NewTag();

    internal static nuint NewTag() =>
        (nuint)BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) | 1;

    internal bool AltHeld => down.Contains(0xA4);
    internal bool Empty => down.Count == 0;
    internal bool WaitingForRejectedRelease => denied.Count != 0;

    internal void External(KeyData packet)
    {
        // When another source touches the same key, its state is no longer ours.
        if (down.Remove(packet.SideKey))
            denied.Add(packet.SideKey);
    }

    internal bool Block(KeyData packet, bool rejected)
    {
        int id = packet.SideKey;
        if (!packet.Released)
            return Press(id, rejected);
        if (denied.Remove(id))
            return true;
        if (!rejected)
            down.Remove(id);
        return rejected;
    }

    private bool Press(int id, bool rejected)
    {
        if (rejected)
            denied.Add(id);
        else if (!down.Contains(id))
            down.Add(id);
        return rejected;
    }

    // The recovery marker is private to this one gesture and never admits
    // injected input to the product. Recheck ownership at the actual hook.
    internal bool IsRecovery(KeyData packet) =>
        packet.Extra == RecoveryTag && packet.Released && (packet.Flags & 0x12) == 0x10;

    internal bool BlockRecovery(KeyData packet) =>
        !IsRecovery(packet) || !down.Remove(packet.SideKey);

    internal bool Release()
    {
        foreach (int key in down.ToArray().Reverse())
        {
            if (!StillPressed(key))
                continue;
            if (!TryRelease(key))
                return false;
        }
        return true;
    }

    private bool StillPressed(int key) => down.Contains(key) && GetAsyncKeyState(key) < 0;

    private bool TryRelease(int key) =>
        InputDesktopName() == "Default" && SendRecoveryRelease(key, RecoveryTag);

    internal static bool TestOwnership()
    {
        var alt = new KeyData { Key = 0x12, Flags = 0x10 };
        var up = alt with { Key = 0xA4, Flags = 0x90 };
        var user = alt with { Key = 0xA4, Flags = 0 };
        var keys = new FixtureKeys();
        keys.Block(alt, false);
        if (!keys.AltHeld || keys.Block(up, false))
            return false;
        keys.External(user);
        return keys.Empty && !keys.AltHeld && TestInterference(alt, user, up);
    }

    private static bool TestInterference(KeyData alt, KeyData user, KeyData up)
    {
        var keys = new FixtureKeys();
        keys.Block(alt, false);
        keys.External(user with { Key = 0xA5 });
        if (!keys.AltHeld)
            return false;
        keys.External(user);
        return keys.Empty
            && keys.Block(up, false)
            && keys.BlockRecovery(up with { Extra = keys.RecoveryTag });
    }
}
