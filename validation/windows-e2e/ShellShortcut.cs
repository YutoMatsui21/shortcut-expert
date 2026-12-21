using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

// Only a pinned shortcut needs to share the AppUserModelID of the fixture window.
// File.Move without overwrite ensures we never replace an existing Programs entry.
internal sealed class ShellShortcut(ShellFixture app)
{
    private bool copied;
    private bool installed;
    private string Staged => Path.ChangeExtension(app.Executable, "lnk");

    // Same read-only catalog as Get-StartApps. Never activate an AppsFolder entry.
    internal bool Listed()
    {
        dynamic shell = Activator.CreateInstance(
            Type.GetTypeFromProgID("Shell.Application", true)!
        )!;
        try
        {
            foreach (
                dynamic item in shell
                    .NameSpace("shell:::{4234d49b-0245-4df3-b780-3893943456e1}")
                    .Items()
            )
                if (string.Equals((string)item.Name, app.Label, StringComparison.Ordinal))
                    return true;
            return false;
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    internal void Install(bool taskbar)
    {
        File.Copy(Environment.ProcessPath!, app.Executable);
        copied = true;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        try
        {
            dynamic link = shell.CreateShortcut(Staged);
            try
            {
                link.TargetPath = app.Executable;
                link.WorkingDirectory = AppContext.BaseDirectory;
                link.Save();
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
        // Start and Search use an ordinary Programs link to a unique executable.
        if (taskbar)
            SetIdentity();
        File.Move(Staged, app.Link);
        installed = true;
        SHChangeNotify(2, 0x1005, app.Link, 0);
    }

    internal bool Remove()
    {
        if (installed)
        {
            if (!OwnsShortcut())
                return false;
            File.Delete(app.Link);
            SHChangeNotify(4, 0x1005, app.Link, 0);
        }
        if (copied)
        {
            File.Delete(Staged);
            File.Delete(app.Executable);
        }
        return !File.Exists(app.Link) && !File.Exists(app.Executable);
    }

    private bool OwnsShortcut()
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        try
        {
            dynamic link = shell.CreateShortcut(app.Link);
            try
            {
                return string.Equals(
                    (string)link.TargetPath,
                    app.Executable,
                    StringComparison.OrdinalIgnoreCase
                );
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private void SetIdentity()
    {
        var type = Type.GetTypeFromCLSID(new("00021401-0000-0000-C000-000000000046"), true)!;
        var link = (IPersistFile)Activator.CreateInstance(type)!;
        var value = new PropVariant { Type = 31, Text = Marshal.StringToCoTaskMemUni(app.AppId) };
        try
        {
            link.Load(Staged, 2);
            var key = new PropertyKey
            {
                Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                Id = 5,
            };
            var properties = (IPropertyStore)link;
            properties.SetValue(ref key, ref value);
            properties.Commit();
            link.Save(Staged, true);
        }
        finally
        {
            Marshal.FreeCoTaskMem(value.Text);
            Marshal.FinalReleaseComObject(link);
        }
    }

    internal static bool SetWindowIdentity(nint window, string? appId)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(window, ref iid, out var store) != 0 || store is null)
            return false;
        var value = new PropVariant
        {
            Type = appId is null ? (ushort)0 : (ushort)31,
            Text = Marshal.StringToCoTaskMemUni(appId),
        };
        try
        {
            var key = new PropertyKey
            {
                Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                Id = 5,
            };
            store.SetValue(ref key, ref value);
            return true;
        }
        finally
        {
            Marshal.FreeCoTaskMem(value.Text);
            Marshal.ReleaseComObject(store);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(
        nint window,
        ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store
    );

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void SHChangeNotify(int kind, uint flags, string path, nint unused);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        public ushort Type;

        [FieldOffset(8)]
        public nint Text;
    }

    [
        ComImport,
        Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),
        InterfaceType(ComInterfaceType.InterfaceIsIUnknown)
    ]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }
}
