using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VersoPdf.E2E;

// Kills a process tree leaves first, root last. Killing VersoPDF while its WebView2 processes (which own child windows inside its
// window) are still alive leaks session GPU memory charged to csrss.exe until sign-out. Every process of the tree is
// suspended first, top-down: the app never sees its browser die (the kill stays abrupt for it), and no parent can start a process
// (the WebView2 browser restarts a dead GPU process) that the kill would miss. Snapshots are repeated until nothing new appears.
internal static class ProcessTree
{
    const int MaxPasses = 10;

    public static void Kill(Process root)
    {
        if (root.HasExited) return;
        List<int> survivors;
        try
        {
            Suspend(root);
            var frozen = new HashSet<int>();
            for (var pass = 0; pass < MaxPasses; pass++)
            {
                var found = false;
                foreach (var p in DescendantsTopDown(root.Id))
                {
                    using (p)
                    {
                        if (frozen.Add(p.Id))
                        {
                            found = true;
                            Suspend(p);
                        }
                    }
                }
                if (!found) break;
            }
            survivors = KillDescendants(root.Id);
        }
        finally
        {
            try
            {
                root.Kill();
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }   // already gone
        }
        root.WaitForExit(5000);
        if (survivors.Count > 0)
            throw new TimeoutException($"ProcessTree: descendants of {root.Id} still alive after {MaxPasses} passes: {string.Join(", ", survivors)}");
    }

    // Kills leaves first, then snapshots again, until the root has no descendant left. Returns the ones that would not die.
    static List<int> KillDescendants(int rootId)
    {
        for (var pass = 0; pass < MaxPasses; pass++)
        {
            var tree = DescendantsTopDown(rootId);
            if (tree.Count == 0) return [];
            tree.Reverse();   // top-down reversed: every process before its parent
            foreach (var p in tree)
            {
                using (p)
                {
                    try
                    {
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
        }
        var left = DescendantsTopDown(rootId);
        var ids = left.Select(p => p.Id).ToList();
        foreach (var p in left) p.Dispose();
        return ids;
    }

    static void Suspend(Process p)
    {
        try
        {
            _ = NtSuspendProcess(p.Handle);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }   // already gone
    }

    // Each process before its children. A process whose recorded parent id was reused by an unrelated process is excluded by start
    // time; visited guards against cycles of reused ids.
    static List<Process> DescendantsTopDown(int rootId)
    {
        var all = Snapshot();
        var result = new List<Process>();
        var visited = new HashSet<int> { rootId };
        void Walk(int parentId, DateTime parentStart)
        {
            foreach (var (id, parent) in all)
            {
                if (parent != parentId || !visited.Add(id)) continue;
                Process child;
                try
                {
                    child = Process.GetProcessById(id);
                    if (child.StartTime < parentStart)
                    {
                        child.Dispose();
                        continue;
                    }
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    continue;
                }
                result.Add(child);
                Walk(id, child.StartTime);
            }
        }
        DateTime rootStart;
        try
        {
            using var root = Process.GetProcessById(rootId);
            rootStart = root.StartTime;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return result;
        }
        Walk(rootId, rootStart);
        return result;
    }

    static List<(int Id, int Parent)> Snapshot()
    {
        var list = new List<(int, int)>();
        var snap = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == new IntPtr(-1)) throw new InvalidOperationException($"CreateToolhelp32Snapshot failed ({Marshal.GetLastWin32Error()})");
        try
        {
            var e = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e)) list.Add(((int)e.ProcessId, (int)e.ParentProcessId));
        }
        finally
        {
            CloseHandle(snap);
        }
        return list;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    static extern int NtSuspendProcess(IntPtr processHandle);
}
