// Authorized research only: no hooks, input injection, names, titles or screenshots.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;
using Accessibility;

class SnapLayoutProbe
{
    delegate bool EnumProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr window, StringBuilder text, int count);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr window, uint command);

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left,
            Top,
            Right,
            Bottom;
    }

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll")]
    static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(
        IntPtr window,
        uint objectId,
        ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out object accessible
    );

    [DllImport("oleacc.dll")]
    static extern int AccessibleChildren(
        IAccessible accessible,
        int start,
        int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children,
        out int obtained
    );

    [DllImport("oleacc.dll")]
    static extern int WindowFromAccessibleObject(IAccessible accessible, out IntPtr window);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OsVersion
    {
        public uint Size,
            Major,
            Minor,
            Build,
            Platform;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string ServicePack;
    }

    [DllImport("ntdll.dll", CharSet = CharSet.Unicode)]
    static extern int RtlGetVersion(ref OsVersion version);

    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static string FailureStage = "arguments";
    static readonly HashSet<string> Hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "ShellHost",
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "ApplicationFrameHost",
    };

    static void Emit(object value)
    {
        Console.WriteLine(Json.Serialize(value));
        Console.Out.Flush();
    }

    static string Role(string id)
    {
        return id.IndexOf("Snap", StringComparison.OrdinalIgnoreCase) >= 0
            ? "snap-hypothesis"
            : "unclassified";
    }

    static string ClassCategory(string name)
    {
        switch (name)
        {
            case "XamlExplorerHostIslandWindow":
            case "Windows.UI.Core.CoreWindow":
            case "Shell_TrayWnd":
            case "Shell_SecondaryTrayWnd":
            case "tooltips_class32":
                return name;
            default:
                return "other-shell-class";
        }
    }

    static bool OwnerMatches(Root root, FixtureWindow target)
    {
        IntPtr window = root.Window;
        for (int i = 0; i < 8 && window != IntPtr.Zero; i++)
        {
            window = GetWindow(window, 4);
            if (window != IntPtr.Zero && window == target.Handle)
                return true;
        }
        return false;
    }

    class Pending
    {
        public AutomationElement Element;
        public int Depth,
            Parent;

        public Pending(AutomationElement e, int d, int p)
        {
            Element = e;
            Depth = d;
            Parent = p;
        }
    }

    sealed class Root
    {
        public IntPtr Window;
        public uint Process;
        public int Index;
    }

    enum ProviderKind
    {
        Uia,
        Msaa,
    }

    struct TraversalSummary
    {
        public ProviderKind Kind;
        public int Excluded;
    }

    abstract class ProviderTraversal<TNode>
    {
        protected readonly Root target;
        protected readonly Queue<TNode> queue = new Queue<TNode>();
        protected int nodes,
            failures;
        protected bool limited;
        readonly int limit;

        protected ProviderTraversal(Root target, int limit)
        {
            this.target = target;
            this.limit = limit;
        }

        public void Run()
        {
            while (queue.Count > 0 && nodes < limit)
            {
                var item = queue.Dequeue();
                int index = nodes++;
                try
                {
                    Visit(item, index);
                }
                catch
                {
                    failures++;
                }
            }
            EmitEnd();
        }

        protected void Report(TraversalSummary summary)
        {
            bool uia = summary.Kind == ProviderKind.Uia;
            var record = new System.Collections.Specialized.OrderedDictionary
            {
                { "kind", uia ? "uia-end" : "msaa-end" },
                { "root", target.Index },
            };
            if (!uia)
                record.Add("available", true);
            record.Add("nodes", nodes);
            record.Add("failures", failures);
            if (uia)
                record.Add("excluded", summary.Excluded);
            record.Add("limited", limited);
            bool complete = failures == 0 && summary.Excluded == 0 && !limited && queue.Count == 0;
            record.Add("completed", complete);
            Emit(record);
        }

        protected abstract void Visit(TNode item, int index);
        protected abstract void EmitEnd();
    }

    sealed class UiaScan : ProviderTraversal<Pending>
    {
        const int Limit = 256;
        readonly TreeWalker walker;
        int excluded;

        public UiaScan(Root target)
            : base(target, Limit)
        {
            queue.Enqueue(new Pending(AutomationElement.FromHandle(target.Window), 0, -1));
            walker = TreeWalker.RawViewWalker;
        }

        protected override void Visit(Pending item, int index)
        {
            var current = item.Element.Current;
            if (current.ProcessId != (int)target.Process)
            {
                excluded++;
                return;
            }
            Emit(
                new
                {
                    kind = "uia-node",
                    root = target.Index,
                    index = index,
                    parent = item.Parent,
                    depth = item.Depth,
                    controlType = current.ControlType.Id,
                    role = Role(current.AutomationId ?? ""),
                    offscreen = current.IsOffscreen,
                }
            );
            VisitChildren(item, index);
        }

        void VisitChildren(Pending item, int index)
        {
            if (item.Depth >= 8 || AtLimit())
            {
                limited = true;
                return;
            }
            var child = walker.GetFirstChild(item.Element);
            while (child != null)
            {
                if (AtLimit())
                {
                    limited = true;
                    break;
                }
                queue.Enqueue(new Pending(child, item.Depth + 1, index));
                if (AtLimit())
                {
                    limited = true;
                    break;
                }
                child = walker.GetNextSibling(child);
            }
        }

        bool AtLimit()
        {
            return nodes + queue.Count >= Limit;
        }

        protected override void EmitEnd()
        {
            Report(new TraversalSummary { Kind = ProviderKind.Uia, Excluded = excluded });
        }
    }

    static void Msaa(Root target)
    {
        Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        object value;
        int hr = AccessibleObjectFromWindow(target.Window, 0xFFFFFFFC, ref iid, out value);
        var accessible = value as IAccessible;
        if (hr < 0 || accessible == null)
        {
            Emit(
                new
                {
                    kind = "msaa-end",
                    root = target.Index,
                    available = false,
                    completed = false,
                }
            );
            return;
        }
        new MsaaScan(target, accessible).Run();
    }

    sealed class MsaaNode
    {
        public IAccessible Accessible;
        public object ChildId;
        public int Depth,
            Index,
            Parent;
    }

    sealed class MsaaScan : ProviderTraversal<MsaaNode>
    {
        const int Limit = 128;

        public MsaaScan(Root target, IAccessible accessible)
            : base(target, Limit)
        {
            queue.Enqueue(
                new MsaaNode
                {
                    Accessible = accessible,
                    ChildId = 0,
                    Parent = -1,
                }
            );
        }

        bool IsSameProcess(IAccessible accessible)
        {
            IntPtr window;
            if (WindowFromAccessibleObject(accessible, out window) < 0 || window == IntPtr.Zero)
                return false;
            uint process;
            return GetWindowThreadProcessId(window, out process) != 0 && process == target.Process;
        }

        protected override void Visit(MsaaNode item, int index)
        {
            item.Index = index;
            if (!IsSameProcess(item.Accessible))
            {
                failures++;
                return;
            }
            object role = item.Accessible.get_accRole(item.ChildId),
                state = item.Accessible.get_accState(item.ChildId);
            bool full = item.ChildId is int && (int)item.ChildId == 0;
            int count = full ? item.Accessible.accChildCount : 0;
            Emit(
                new
                {
                    kind = "msaa-node",
                    root = target.Index,
                    index = item.Index,
                    parent = item.Parent,
                    depth = item.Depth,
                    role = role is int ? (int)role : -1,
                    state = state is int ? (int)state : -1,
                    childCount = count,
                }
            );
            if (count > 0)
                VisitChildren(item, count);
        }

        void VisitChildren(MsaaNode item, int count)
        {
            if (item.Depth >= 6)
            {
                limited = true;
                return;
            }
            int take = Math.Min(count, Limit - nodes - queue.Count);
            if (take < count)
                limited = true;
            if (take <= 0)
                return;
            var children = new object[take];
            int obtained;
            int result = AccessibleChildren(item.Accessible, 0, take, children, out obtained);
            if (result < 0 || obtained != take)
                failures++;
            for (int i = 0; i < Math.Max(0, Math.Min(obtained, take)); i++)
                AddChild(item, children[i]);
        }

        void AddChild(MsaaNode item, object value)
        {
            var child = value as IAccessible;
            if (child != null)
                queue.Enqueue(
                    new MsaaNode
                    {
                        Accessible = child,
                        ChildId = 0,
                        Depth = item.Depth + 1,
                        Parent = item.Index,
                    }
                );
            else if (value is int)
                queue.Enqueue(
                    new MsaaNode
                    {
                        Accessible = item.Accessible,
                        ChildId = value,
                        Depth = item.Depth + 1,
                        Parent = item.Index,
                    }
                );
            else
                failures++;
        }

        protected override void EmitEnd()
        {
            Report(new TraversalSummary { Kind = ProviderKind.Msaa });
        }
    }

    sealed class SnapshotRequest
    {
        public int TargetPid;
        public bool XamlOnly;
    }

    sealed class FixtureWindow
    {
        public IntPtr Handle;
        public SnapshotRequest Request;
    }

    static void PointHosts(FixtureWindow target)
    {
        IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
        if (previous == IntPtr.Zero)
        {
            Emit(new { kind = "point-failure", stage = "dpi-context" });
            return;
        }
        try
        {
            Rect rect;
            if (!GetWindowRect(target.Handle, out rect))
            {
                Emit(new { kind = "point-failure", stage = "target-bounds" });
                return;
            }
            EmitPointProviders(target, rect);
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
        }
    }

    private static void EmitPointProviders(FixtureWindow target, Rect rect)
    {
        for (int index = 0; index < 3; index++)
        {
            var point = new System.Windows.Point(
                rect.Right - 80 - index * 100,
                rect.Top + 100 + index * 40
            );
            new PointScan(target, index).Run(point);
        }
    }

    sealed class PointScan
    {
        readonly FixtureWindow target;
        readonly int point;
        int depth;

        public PointScan(FixtureWindow target, int point)
        {
            this.target = target;
            this.point = point;
        }

        public void Run(System.Windows.Point location)
        {
            try
            {
                var element = AutomationElement.FromPoint(location);
                for (depth = 0; depth < 8 && element != null; depth++)
                {
                    if (!EmitPointHost(element))
                        break;
                    if (depth < 7)
                        element = TreeWalker.RawViewWalker.GetParent(element);
                }
            }
            catch
            {
                Emit(
                    new
                    {
                        kind = "point-failure",
                        point = point,
                        stage = "provider",
                    }
                );
            }
        }

        bool EmitPointHost(AutomationElement element)
        {
            int pid = element.Current.ProcessId;
            if (pid == target.Request.TargetPid)
                return Exclude(Exclusion.Fixture);
            if (pid <= 0)
                return Exclude(Exclusion.NoProcess);
            using (var process = Process.GetProcessById(pid))
            {
                if (!Hosts.Contains(process.ProcessName))
                    return Exclude(Exclusion.OutsideShell);
                EmitProvider(element, process);
                return true;
            }
        }

        enum Exclusion
        {
            Fixture,
            NoProcess,
            OutsideShell,
        }

        bool Exclude(Exclusion exclusion)
        {
            string reason =
                exclusion == Exclusion.Fixture ? "fixture"
                : exclusion == Exclusion.NoProcess ? "no-process"
                : "outside-shell-scope";
            Emit(
                new
                {
                    kind = "point-exclusion",
                    point = point,
                    depth = depth,
                    reason = reason,
                }
            );
            return false;
        }

        void EmitProvider(AutomationElement element, Process process)
        {
            var current = element.Current;
            Emit(
                new
                {
                    kind = "point-host",
                    point = point,
                    depth = depth,
                    host = process.ProcessName,
                    hostClass = ClassCategory(current.ClassName),
                    controlType = current.ControlType.Id,
                    role = Role(current.AutomationId ?? ""),
                    offscreen = current.IsOffscreen,
                }
            );
        }
    }

    static void Snapshot(SnapshotRequest request)
    {
        FixtureWindow target = ReadFixtureWindow(request);
        EmitOsVersion(target);
        if (request.XamlOnly)
        {
            FailureStage = "point-provider";
            PointHosts(target);
        }
        FailureStage = "shell-enumeration";
        new ShellScan(target).Run();
    }

    static FixtureWindow ReadFixtureWindow(SnapshotRequest request)
    {
        FailureStage = "target-process";
        IntPtr target;
        using (var process = Process.GetProcessById(request.TargetPid))
        {
            if (
                !String.Equals(
                    process.MainModule.FileName,
                    Process.GetCurrentProcess().MainModule.FileName,
                    StringComparison.OrdinalIgnoreCase
                )
            )
                throw new Exception("Target is not this probe");
            FailureStage = "target-window";
            target = process.MainWindowHandle;
        }
        if (target == IntPtr.Zero)
            throw new Exception("Target unavailable");
        return new FixtureWindow { Handle = target, Request = request };
    }

    sealed class ShellScan
    {
        readonly FixtureWindow target;
        int roots,
            failures;
        bool limited;

        public ShellScan(FixtureWindow target)
        {
            this.target = target;
        }

        public void Run()
        {
            bool enumerated = EnumWindows(
                (window, ignored) =>
                {
                    ScanWindow(new Root { Window = window });
                    return true;
                },
                IntPtr.Zero
            );
            // Enumeration completion does not imply either provider tree is complete or a selector exists.
            Emit(
                new
                {
                    kind = "snapshot-end",
                    roots = roots,
                    failures = failures,
                    limited = limited,
                    enumerationCompleted = enumerated && failures == 0 && !limited,
                    verdict = "unknown",
                    selectorVerified = false,
                    originMeasured = false,
                }
            );
        }

        void ScanWindow(Root root)
        {
            try
            {
                uint pid;
                if (GetWindowThreadProcessId(root.Window, out pid) == 0 || pid == 0)
                    throw new Exception("PID unavailable");
                using (var process = Process.GetProcessById((int)pid))
                    if (!Hosts.Contains(process.ProcessName))
                        return;
                if (!IsWindowVisible(root.Window))
                    return;
                root.Process = pid;
                VisitRoot(root);
            }
            catch
            {
                failures++;
            }
        }

        void VisitRoot(Root root)
        {
            if (roots >= 24)
            {
                limited = true;
                return;
            }
            var text = new StringBuilder(256);
            if (GetClassName(root.Window, text, text.Capacity) == 0)
                throw new Exception("Class unavailable");
            string name = text.ToString();
            if (target.Request.XamlOnly && !xamlClasses.Contains(name))
                return;
            root.Index = roots++;
            Emit(
                new
                {
                    kind = "root",
                    root = root.Index,
                    hostClass = ClassCategory(name),
                    ownerMatchesTarget = OwnerMatches(root, target),
                }
            );
            ReadProviders(root);
        }

        static readonly HashSet<string> xamlClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "XamlExplorerHostIslandWindow",
            "Windows.UI.Core.CoreWindow",
        };
    }

    static void ReadProviders(Root target)
    {
        try
        {
            new UiaScan(target).Run();
        }
        catch
        {
            Emit(
                new
                {
                    kind = "uia-end",
                    root = target.Index,
                    completed = false,
                }
            );
        }
        try
        {
            Msaa(target);
        }
        catch
        {
            Emit(
                new
                {
                    kind = "msaa-end",
                    root = target.Index,
                    available = false,
                    completed = false,
                }
            );
        }
    }

    private static void EmitOsVersion(FixtureWindow target)
    {
        FailureStage = "os-version";
        var version = new OsVersion();
        version.Size = (uint)Marshal.SizeOf(typeof(OsVersion));
        if (RtlGetVersion(ref version) != 0)
            throw new Exception("OS unavailable");
        Emit(
            new
            {
                kind = "session",
                osBuild = version.Build,
                targetForeground = GetForegroundWindow() == target.Handle,
                inputHooks = false,
                keysSent = false,
                namesRead = false,
                selectorVerified = false,
                originMeasured = false,
            }
        );
    }

    static bool TrySnapshotRequest(string[] args, out SnapshotRequest request)
    {
        request = null;
        if (args.Length != 2)
            return false;
        bool snapshot = args[0] == "--snapshot" || args[0] == "--snapshot-xaml";
        int targetPid;
        if (!snapshot || !int.TryParse(args[1], out targetPid))
            return false;
        request = new SnapshotRequest
        {
            TargetPid = targetPid,
            XamlOnly = args[0] == "--snapshot-xaml",
        };
        return true;
    }

    static readonly Dictionary<string, Action> singleCommands = new Dictionary<string, Action>(
        StringComparer.Ordinal
    )
    {
        { "--self-test", SelfTest },
        { "--target", RunTarget },
    };

    static void SelfTest()
    {
        if (Role("SnapLayout") != "snap-hypothesis")
            throw new Exception("Boundary failed");
        if (Role("private") != "unclassified")
            throw new Exception("Boundary failed");
        if (ClassCategory("private") != "other-shell-class")
            throw new Exception("Boundary failed");
        Emit(
            new
            {
                kind = "self-test",
                result = "PASS",
                liveObservation = false,
            }
        );
    }

    static void RunTarget()
    {
        Application.EnableVisualStyles();
        var form = new Form
        {
            Text = "Snap Layout Research — isolated target",
            Width = 900,
            Height = 650,
        };
        form.Shown += delegate
        {
            Emit(new { kind = "target-ready" });
        };
        form.Controls.Add(
            new Label
            {
                Dock = DockStyle.Fill,
                Text =
                    "Issue #5 / isolated target\r\nHover the standard maximize button, move away, then Win+Z and Esc.\r\nNo input hooks or product data. Close this window to finish.",
                Padding = new Padding(24),
            }
        );
        Application.Run(form);
    }

    static int RunSnapshot(SnapshotRequest request)
    {
        bool failed = false;
        var worker = new Thread(
            delegate()
            {
                try
                {
                    Snapshot(request);
                }
                catch
                {
                    failed = true;
                    Emit(new { kind = "worker-failure", stage = FailureStage });
                }
            }
        );
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        worker.Join();
        return failed ? 1 : 0;
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 1)
            {
                Action command;
                if (!singleCommands.TryGetValue(args[0], out command))
                    return 2;
                command();
                return 0;
            }
            SnapshotRequest request;
            if (!TrySnapshotRequest(args, out request))
                return 2;
            return RunSnapshot(request);
        }
        catch
        {
            Emit(new { kind = "worker-failure", stage = FailureStage });
            return 1;
        }
    }
}
