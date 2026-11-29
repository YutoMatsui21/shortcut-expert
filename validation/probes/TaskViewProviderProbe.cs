// Research only. No input hooks, injected keys, Name/title reads, or product counts.
// Run in a disposable process: a UIA provider call can block indefinitely.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Automation;

class TaskViewProviderProbe
{
    delegate bool EnumProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr window, StringBuilder name, int length);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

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

    const int MaxRoots = 24,
        MaxNodes = 256,
        MaxDepth = 8;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static readonly HashSet<string> ShellProcesses = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "explorer",
        "ShellHost",
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "ApplicationFrameHost",
    };
    static readonly HashSet<string> AllowedClasses = new HashSet<string>(StringComparer.Ordinal)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "MultitaskingViewFrame",
        "XamlExplorerHostIslandWindow",
        "Windows.UI.Core.CoreWindow",
    };

    // Persist a fixed directory category, never a discovered executable basename.
    // This is a location check, not a trust/signature check or a Shell selector.
    static string SystemHostCategory(string windows, string executable)
    {
        string file = Path.GetFullPath(executable);
        foreach (string folder in new[] { "System32", "SystemApps" })
        {
            string prefix =
                Path.Combine(Path.GetFullPath(windows), folder) + Path.DirectorySeparatorChar;
            if (file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return "windows-" + folder.ToLowerInvariant();
        }
        return "outside-system-directories";
    }

    static string SystemHostCategory(Process process)
    {
        try
        {
            return SystemHostCategory(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                process.MainModule.FileName
            );
        }
        catch { }
        return "metadata-unavailable";
    }

    static void Emit(object value)
    {
        Console.WriteLine(Json.Serialize(value));
        Console.Out.Flush();
    }

    // These are search hints, never a verified Task View selector.
    static string Role(string id)
    {
        if (id == "TaskViewButton")
            return "entrance-button";
        if (
            id.IndexOf("TaskView", StringComparison.OrdinalIgnoreCase) >= 0
            || id.IndexOf("Multitasking", StringComparison.OrdinalIgnoreCase) >= 0
        )
            return "body-hypothesis";
        return "unclassified";
    }

    static string Verdict(bool complete, int hypotheses)
    {
        return complete && hypotheses > 0 ? "candidate-only" : "unknown";
    }

    sealed class SnapshotResult
    {
        public int Roots,
            Excluded,
            Failures;
        public bool Limit,
            Enumerated,
            TreesComplete = true;

        public bool Complete
        {
            get { return Enumerated && Roots > 0 && Failures == 0 && !Limit && TreesComplete; }
        }

        public void EmitResult()
        {
            Emit(
                new
                {
                    kind = "snapshot-end",
                    roots = Roots,
                    excludedRoots = Excluded,
                    rootFailures = Failures,
                    completed = Complete,
                    enumerationSucceeded = Enumerated,
                    rootLimitReached = Limit,
                    verdict = "unknown",
                    selectorVerified = false,
                    originMeasured = false,
                }
            );
        }
    }

    static void SelfTest()
    {
        VerifyRoles();
        VerifyVerdicts();
        VerifyCompletion();
        VerifyHostPaths();
        Emit(
            new
            {
                kind = "self-test",
                result = "PASS",
                liveObservation = false,
            }
        );
    }

    static void VerifyRoles()
    {
        Verify(Role("TaskViewButton") == "entrance-button");
        Verify(Role("TaskViewRoot") == "body-hypothesis");
        Verify(Role("arbitrary-private-id") == "unclassified");
    }

    static void VerifyVerdicts()
    {
        Verify(Verdict(true, 0) == "unknown");
        Verify(Verdict(false, 1) == "unknown");
        Verify(Verdict(true, 1) == "candidate-only");
    }

    static void VerifyCompletion()
    {
        foreach (
            var result in new SnapshotResult[]
            {
                new SnapshotResult { Roots = 1 },
                new SnapshotResult { Enumerated = true },
                new SnapshotResult
                {
                    Enumerated = true,
                    Roots = 1,
                    Failures = 1,
                },
                new SnapshotResult
                {
                    Enumerated = true,
                    Roots = 1,
                    Limit = true,
                },
                new SnapshotResult
                {
                    Enumerated = true,
                    Roots = 1,
                    TreesComplete = false,
                },
            }
        )
            Verify(!result.Complete);
        Verify(new SnapshotResult { Enumerated = true, Roots = 1 }.Complete);
    }

    static void Verify(bool condition)
    {
        if (!condition)
            throw new Exception("Research evidence boundary failed");
    }

    static void VerifyHostPaths()
    {
        Verify(
            SystemHostCategory(@"C:\Windows", @"C:\Windows\System32\fixture.exe")
                == "windows-system32"
        );
        Verify(
            SystemHostCategory(@"C:\Windows", @"C:\Windows\SystemApps\fixture.exe")
                == "windows-systemapps"
        );
        Verify(
            SystemHostCategory(@"C:\Windows", @"C:\Windows\System32-other\fixture.exe")
                == "outside-system-directories"
        );
        Verify(
            SystemHostCategory(@"C:\Windows", @"C:\Windows\System32\..\Temp\fixture.exe")
                == "outside-system-directories"
        );
    }

    sealed class Pending
    {
        public AutomationElement Element;
        public int Depth,
            Parent,
            Index;
    }

    sealed class Host
    {
        public IntPtr Window;
        public string Category;
        public int Index;
        public uint Process;
    }

    sealed class ProviderScan
    {
        readonly Host host;
        readonly Queue<Pending> queue = new Queue<Pending>();
        readonly TreeWalker walker;
        int nodes,
            failures,
            hypotheses,
            excluded;
        bool truncated;

        public ProviderScan(Host host)
        {
            this.host = host;
            queue.Enqueue(
                new Pending { Element = AutomationElement.FromHandle(host.Window), Parent = -1 }
            );
            walker = TreeWalker.RawViewWalker;
        }

        public bool Run()
        {
            while (queue.Count > 0 && nodes < MaxNodes)
            {
                var item = queue.Dequeue();
                item.Index = nodes++;
                try
                {
                    Visit(item);
                }
                catch
                {
                    RecordReadFailure(item);
                }
            }
            return Report();
        }

        void RecordReadFailure(Pending pending)
        {
            failures++;
            Emit(
                new
                {
                    kind = "read-failure",
                    root = host.Index,
                    index = pending.Index,
                }
            );
        }

        void Visit(Pending pending)
        {
            var current = pending.Element.Current;
            // A tree crossing into another process is not explored.
            if (current.ProcessId != (int)host.Process)
            {
                excluded++;
                Emit(
                    new
                    {
                        kind = "excluded-node",
                        root = host.Index,
                        index = pending.Index,
                        reason = "different-process",
                    }
                );
                return;
            }
            string role = Role(current.AutomationId ?? "");
            bool offscreen = current.IsOffscreen;
            if (role == "body-hypothesis" && !offscreen)
                hypotheses++;
            Emit(
                new
                {
                    kind = "node",
                    root = host.Index,
                    index = pending.Index,
                    parent = pending.Parent,
                    depth = pending.Depth,
                    controlType = current.ControlType.Id,
                    role = role,
                    offscreen = offscreen,
                }
            );
            VisitChildren(pending);
        }

        void VisitChildren(Pending pending)
        {
            if (pending.Depth >= MaxDepth || AtLimit())
            {
                truncated = true;
                return;
            }
            var child = walker.GetFirstChild(pending.Element);
            while (child != null)
            {
                if (AtLimit())
                {
                    truncated = true;
                    break;
                }
                queue.Enqueue(
                    new Pending
                    {
                        Element = child,
                        Depth = pending.Depth + 1,
                        Parent = pending.Index,
                    }
                );
                if (AtLimit())
                {
                    truncated = true;
                    break;
                }
                child = walker.GetNextSibling(child);
            }
        }

        bool AtLimit()
        {
            return nodes + queue.Count >= MaxNodes;
        }

        bool Report()
        {
            bool complete = failures == 0 && excluded == 0 && !truncated && queue.Count == 0;
            Emit(
                new
                {
                    kind = "root-result",
                    root = host.Index,
                    hostClass = host.Category,
                    nodes = nodes,
                    readFailures = failures,
                    truncated = truncated,
                    excludedNodes = excluded,
                    queueRemaining = queue.Count,
                    hypotheses = hypotheses,
                    verdict = Verdict(complete, hypotheses),
                    selectorVerified = false,
                    originMeasured = false,
                }
            );
            return complete;
        }
    }

    static void Snapshot()
    {
        EmitSnapshotHeader();
        var result = new SnapshotResult();
        result.Enumerated = EnumWindows(
            (window, parameter) =>
            {
                ScanWindow(window, result);
                return true;
            },
            IntPtr.Zero
        );
        result.EmitResult();
    }

    static void ScanWindow(IntPtr window, SnapshotResult result)
    {
        try
        {
            uint pid;
            if (GetWindowThreadProcessId(window, out pid) == 0 || pid == 0)
                throw new Exception("PID unavailable");
            using (var process = Process.GetProcessById((int)pid))
                if (!IsExplorer(process))
                    return;
            InspectExplorerWindow(window, pid, result);
        }
        catch
        {
            result.Failures++;
            Emit(new { kind = "root-failure" });
        }
    }

    static bool IsExplorer(Process process)
    {
        return String.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
    }

    static void InspectExplorerWindow(IntPtr window, uint pid, SnapshotResult result)
    {
        var text = new StringBuilder(256);
        if (GetClassName(window, text, text.Capacity) == 0)
            throw new Exception("Class unavailable");
        string cls = text.ToString();
        if (!AllowedClasses.Contains(cls))
        {
            result.Excluded++;
            return;
        }
        if (result.Roots >= MaxRoots)
        {
            result.Limit = true;
            return;
        }
        int index = result.Roots++;
        Emit(
            new
            {
                kind = "root",
                root = index,
                hostClass = cls,
                visible = IsWindowVisible(window),
            }
        );
        var host = new Host
        {
            Window = window,
            Category = cls,
            Index = index,
            Process = pid,
        };
        result.TreesComplete = new ProviderScan(host).Run() && result.TreesComplete;
    }

    private static void EmitSnapshotHeader()
    {
        var version = new OsVersion();
        version.Size = (uint)Marshal.SizeOf(typeof(OsVersion));
        if (RtlGetVersion(ref version) != 0)
            throw new Exception("OS version unavailable");
        Emit(
            new
            {
                kind = "session",
                osBuild = version.Build,
                maxRoots = MaxRoots,
                maxNodesPerRoot = MaxNodes,
                maxDepth = MaxDepth,
                inputHooks = false,
                keysSent = false,
                namesRead = false,
                rawAutomationIdsSaved = false,
                selectorVerified = false,
                originMeasured = false,
            }
        );
    }

    // Discovery is limited to desktop direct children and five named Shell hosts.
    // Only ProcessId is read before checking the host; no app content is traversed.
    static void DiscoverHosts()
    {
        int count = 0,
            excluded = 0,
            failures = 0;
        var walker = TreeWalker.RawViewWalker;
        var child = walker.GetFirstChild(AutomationElement.RootElement);
        while (child != null && count < 128)
        {
            count++;
            try
            {
                int pid = child.Current.ProcessId;
                using (var process = Process.GetProcessById(pid))
                {
                    string host = process.ProcessName;
                    if (ShellProcesses.Contains(host))
                        Emit(
                            new
                            {
                                kind = "host-candidate",
                                host = host,
                                hostClass = child.Current.ClassName,
                                offscreen = child.Current.IsOffscreen,
                                selectorVerified = false,
                                originMeasured = false,
                            }
                        );
                    else
                        excluded++;
                }
            }
            catch
            {
                failures++;
                Emit(new { kind = "host-read-failure" });
            }
            if (count >= 128)
                break;
            child = walker.GetNextSibling(child);
        }
        Emit(
            new
            {
                kind = "snapshot-end",
                roots = count,
                excludedRoots = excluded,
                rootFailures = failures,
                completed = failures == 0 && count > 0 && count < 128,
                rootLimitReached = count >= 128,
                verdict = "unknown",
                selectorVerified = false,
                originMeasured = false,
            }
        );
    }

    // Sample one fixed physical point, not the user's cursor. Read no app names/content.
    // Ancestors outside the Shell whitelist expose only an exclusion marker.
    static void PointHost()
    {
        IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
        if (previous == IntPtr.Zero)
            throw new Exception("DPI context unavailable");
        try
        {
            ScanPointAncestors(ScreenCenter());
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
        }
    }

    static AutomationElement ScreenCenter()
    {
        int width = GetSystemMetrics(0),
            height = GetSystemMetrics(1);
        if (width <= 0 || height <= 0)
            throw new Exception("Primary display unavailable");
        return AutomationElement.FromPoint(new System.Windows.Point(width / 2, height / 2));
    }

    static void ScanPointAncestors(AutomationElement element)
    {
        bool reachedRoot = false;
        int nodes = 0,
            excluded = 0;
        while (element != null && nodes <= MaxDepth)
        {
            int index = nodes++;
            int pid = element.Current.ProcessId;
            if (pid == 0)
            {
                reachedRoot = true;
                break;
            }
            using (var process = Process.GetProcessById(pid))
                if (!EmitPointNode(new Pending { Element = element, Depth = index }, process))
                    excluded++;
            if (nodes > MaxDepth)
                break;
            element = TreeWalker.RawViewWalker.GetParent(element);
            if (element == null)
                reachedRoot = true;
        }
        Emit(
            new
            {
                kind = "snapshot-end",
                roots = nodes,
                excludedRoots = excluded,
                completed = reachedRoot && excluded == 0,
                rootLimitReached = !reachedRoot,
                verdict = "unknown",
                selectorVerified = false,
                originMeasured = false,
            }
        );
    }

    static bool EmitPointNode(Pending node, Process process)
    {
        string host = process.ProcessName;
        if (ShellProcesses.Contains(host))
        {
            var current = node.Element.Current;
            Emit(
                new
                {
                    kind = "point-host",
                    depth = node.Depth,
                    host = host,
                    hostClass = current.ClassName,
                    controlType = current.ControlType.Id,
                    role = Role(current.AutomationId ?? ""),
                    offscreen = current.IsOffscreen,
                    selectorVerified = false,
                    originMeasured = false,
                }
            );
            return true;
        }
        else
        {
            Emit(
                new
                {
                    kind = "point-exclusion",
                    depth = node.Depth,
                    reason = "outside-shell-scope",
                    systemHostCategory = SystemHostCategory(process),
                }
            );
            return false;
        }
    }

    static readonly Dictionary<string, Action> modes = new Dictionary<string, Action>(
        StringComparer.Ordinal
    )
    {
        { "--self-test", SelfTest },
        { "--snapshot", Snapshot },
        { "--discover-hosts", DiscoverHosts },
        { "--point-host", PointHost },
    };

    [MTAThread]
    static int Main(string[] args)
    {
        try
        {
            Action run;
            if (args.Length == 1 && modes.TryGetValue(args[0], out run))
            {
                run();
                return 0;
            }
            Console.Error.WriteLine(
                "Use --self-test (offline), --snapshot, --discover-hosts or --point-host (authorized live research only)."
            );
            return 2;
        }
        catch
        {
            Console.Error.WriteLine("PROBE_FAILED");
            return 1;
        }
    }
}
