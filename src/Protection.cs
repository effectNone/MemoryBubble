using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MemoryBubble
{
    internal sealed class ProtectionSnapshot
    {
        public readonly string[] Names;
        public readonly int[] Pids;
        public readonly string[] ExtraNames;
        public readonly int[] RootPids;

        public ProtectionSnapshot(string[] names, int[] pids, string[] extraNames, int[] rootPids)
        {
            Names = names;
            Pids = pids;
            ExtraNames = extraNames;
            RootPids = rootPids;
        }
    }

    // Builds a fresh protection snapshot for every cleanup:
    //  1) small fixed core list of Windows-critical processes (always protected)
    //  2) built-in default list (games, launchers, shell, tools, drivers)
    //  3) optional user lists: %LOCALAPPDATA%\MemoryBubble\protected.txt and <exe dir>\protected.txt
    //  4) runtime PIDs: current/recent external foreground app, its bounded process tree, full-screen owners
    internal static class ProtectionPolicy
    {
        // Fixed safety floor. These names cannot be removed by user configuration.
        private static readonly string[] CoreNames = new string[]
        {
            "system", "registry", "memory compression", "smss", "csrss", "wininit", "winlogon",
            "services", "lsass", "svchost", "dwm", "fontdrvhost", "audiodg", "wudfhost",
            "msmpeng", "nissrv", "securityhealthservice", "securityservice"
        };

        // The original 62-entry heuristic list, minus the entries moved to CoreNames.
        // Kept as a default (not a complete security boundary); protected.txt extends it without recompiling.
        private static readonly string[] DefaultNames = new string[]
        {
            "helldivers2", "start_protected_game", "crs-handler", "easyanticheat", "eac_server",
            "steam", "steamwebhelper", "steamclient", "steamerrorreporter", "arsenal", "nodepump",
            "windows", "explorer", "searchhost", "searchindexer", "searchprotocolhost", "searchfilterhost",
            "widgets", "widgetservice", "startmenuexperiencehost", "shellexperiencehost",
            "crossdeviceservice", "crossdevice-resume", "ctfmon", "texi", "dmclient", "msteams",
            "msedgewebview2", "nvidia overlay", "nvcontainer", "nvdisplay.container", "nvidiaproxy",
            "nvtelemetry", "obs", "obs64", "qianwen", "qwen", "powershell", "pwsh", "conhost", "cmd",
            "taskhostw", "taskhost", "runtimebroker", "sihclient"
        };

        // Do not climb past shell/system boundaries when walking the foreground process tree.
        private static readonly HashSet<string> ShellBoundary = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "wininit", "winlogon", "services", "svchost", "taskhostw", "taskhost",
            "runtimebroker", "sihclient", "cmd", "powershell", "pwsh", "conhost", "smss", "csrss"
        };

        private sealed class ProcNode
        {
            public int Parent;
            public string Name;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32First(IntPtr snapshot, ref PROCESSENTRY32 entry);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32Next(IntPtr snapshot, ref PROCESSENTRY32 entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr h);

        public static ProtectionSnapshot Build(int selfPid, int recentForegroundPid)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < CoreNames.Length; i++) names.Add(CoreNames[i]);
            for (int i = 0; i < DefaultNames.Length; i++) names.Add(DefaultNames[i]);
            HashSet<string> builtIn = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            HashSet<string> extra = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] paths = GetConfigPaths();
            for (int p = 0; p < paths.Length; p++)
            {
                try
                {
                    if (!File.Exists(paths[p])) continue;
                    string[] lines = File.ReadAllLines(paths[p], Encoding.UTF8);
                    int limit = Math.Min(lines.Length, 5000);
                    for (int i = 0; i < limit; i++)
                    {
                        string n = NormalizeName(lines[i]);
                        if (string.IsNullOrEmpty(n)) continue;
                        if (names.Add(n) && !builtIn.Contains(n)) extra.Add(n);
                    }
                }
                catch { }
            }

            HashSet<int> rootSet = new HashSet<int>();
            int fg = GetForegroundPid();
            if (fg > 4 && fg != selfPid) rootSet.Add(fg);
            if (recentForegroundPid > 4 && recentForegroundPid != selfPid) rootSet.Add(recentForegroundPid);
            int[] fullscreen = GetFullscreenPids(selfPid);
            for (int i = 0; i < fullscreen.Length; i++) if (fullscreen[i] > 4 && fullscreen[i] != selfPid) rootSet.Add(fullscreen[i]);

            Dictionary<int, ProcNode> map = ReadProcessMap();
            Dictionary<int, List<int>> children = new Dictionary<int, List<int>>();
            foreach (KeyValuePair<int, ProcNode> kv in map)
            {
                List<int> list;
                if (!children.TryGetValue(kv.Value.Parent, out list))
                {
                    list = new List<int>();
                    children[kv.Value.Parent] = list;
                }
                list.Add(kv.Key);
            }

            HashSet<int> dynPids = new HashSet<int>();
            foreach (int root in rootSet) AddTree(root, selfPid, names, map, children, dynPids);

            string[] arrNames = new string[names.Count];
            names.CopyTo(arrNames);
            Array.Sort(arrNames, StringComparer.OrdinalIgnoreCase);
            int[] arrPids = new int[dynPids.Count];
            dynPids.CopyTo(arrPids);
            Array.Sort(arrPids);
            string[] arrExtra = new string[extra.Count];
            extra.CopyTo(arrExtra);
            Array.Sort(arrExtra, StringComparer.OrdinalIgnoreCase);
            int[] arrRoots = new int[rootSet.Count];
            rootSet.CopyTo(arrRoots);
            Array.Sort(arrRoots);
            return new ProtectionSnapshot(arrNames, arrPids, arrExtra, arrRoots);
        }

        public static HashSet<string> BuiltInNameSet()
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < CoreNames.Length; i++) set.Add(CoreNames[i]);
            for (int i = 0; i < DefaultNames.Length; i++) set.Add(DefaultNames[i]);
            return set;
        }

        private static string[] GetConfigPaths()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return new string[]
            {
                Path.Combine(exeDir, "protected.txt"),
                Path.Combine(local, "MemoryBubble", "protected.txt")
            };
        }

        private static string NormalizeName(string raw)
        {
            if (raw == null) return null;
            string s = raw.Trim();
            if (s.Length == 0 || s[0] == '#' || s[0] == ';') return null;
            int hash = s.IndexOf('#');
            if (hash >= 0) s = s.Substring(0, hash).Trim();
            if (s.Length >= 2 && ((s[0] == '"' && s[s.Length - 1] == '"') || (s[0] == '\'' && s[s.Length - 1] == '\'')))
                s = s.Substring(1, s.Length - 2).Trim();
            if (s.Length == 0) return null;
            if (s.IndexOf('\\') >= 0 || s.IndexOf('/') >= 0)
            {
                try { s = Path.GetFileName(s); } catch { }
            }
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            s = s.ToLowerInvariant();
            if (s.Length == 0 || s.Length > 260) return null;
            return s;
        }

        private static string NormalizeExeName(string exeFile)
        {
            if (string.IsNullOrEmpty(exeFile)) return "";
            string s = exeFile.Trim();
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            return s.ToLowerInvariant();
        }

        private static int GetForegroundPid()
        {
            try
            {
                IntPtr h = GetForegroundWindow();
                if (h == IntPtr.Zero) return 0;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                return (int)pid;
            }
            catch { return 0; }
        }

        private static int[] GetFullscreenPids(int selfPid)
        {
            List<int> pids = new List<int>();
            try
            {
                EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    try
                    {
                        if (!IsWindowVisible(h) || IsIconic(h)) return true;
                        RECT r;
                        if (!GetWindowRect(h, out r)) return true;
                        uint pid;
                        GetWindowThreadProcessId(h, out pid);
                        if (pid == 0 || (int)pid == selfPid) return true;
                        IntPtr mon = MonitorFromWindow(h, 2); // MONITOR_DEFAULTTONEAREST
                        if (mon == IntPtr.Zero) return true;
                        MONITORINFO mi = new MONITORINFO();
                        mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                        if (!GetMonitorInfo(mon, ref mi)) return true;
                        RECT m = mi.rcMonitor;
                        const int tol = 2;
                        if (r.Left <= m.Left + tol && r.Top <= m.Top + tol && r.Right >= m.Right - tol && r.Bottom >= m.Bottom - tol)
                        {
                            if (!pids.Contains((int)pid)) pids.Add((int)pid);
                        }
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return pids.ToArray();
        }

        private static Dictionary<int, ProcNode> ReadProcessMap()
        {
            Dictionary<int, ProcNode> map = new Dictionary<int, ProcNode>();
            IntPtr snap = IntPtr.Zero;
            try
            {
                snap = CreateToolhelp32Snapshot(0x00000002u, 0); // TH32CS_SNAPPROCESS
                if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
                PROCESSENTRY32 pe = new PROCESSENTRY32();
                pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                if (Process32First(snap, ref pe))
                {
                    do
                    {
                        ProcNode node = new ProcNode();
                        node.Parent = (int)pe.th32ParentProcessID;
                        node.Name = NormalizeExeName(pe.szExeFile);
                        map[(int)pe.th32ProcessID] = node;
                        pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                    } while (Process32Next(snap, ref pe));
                }
            }
            catch { }
            finally
            {
                if (snap != IntPtr.Zero && snap != new IntPtr(-1)) { try { CloseHandle(snap); } catch { } }
            }
            return map;
        }

        private static void AddTree(int root, int selfPid, HashSet<string> protectedNames, Dictionary<int, ProcNode> map, Dictionary<int, List<int>> children, HashSet<int> pids)
        {
            if (root <= 4 || root == selfPid) return;
            ProcNode rootNode;
            // Never expand shell/system or already-protected roots: expanding explorer.exe would protect nearly every app.
            if (map.TryGetValue(root, out rootNode))
            {
                if (ShellBoundary.Contains(rootNode.Name) || protectedNames.Contains(rootNode.Name))
                {
                    pids.Add(root);
                    return;
                }
            }
            List<int> seeds = new List<int>();
            seeds.Add(root);
            pids.Add(root);

            // Climb a few ancestors (launcher/helper chain) unless we reach a system/shell/protected boundary.
            int cur = root;
            for (int depth = 0; depth < 3; depth++)
            {
                ProcNode node;
                if (!map.TryGetValue(cur, out node)) break;
                int par = node.Parent;
                if (par <= 4 || par == selfPid || par == root) break;
                ProcNode pnode;
                if (!map.TryGetValue(par, out pnode)) break;
                if (ShellBoundary.Contains(pnode.Name) || protectedNames.Contains(pnode.Name)) break;
                if (pids.Add(par)) seeds.Add(par);
                cur = par;
            }

            // Protect every descendant of the foreground/launcher processes.
            Stack<int> stack = new Stack<int>();
            for (int i = 0; i < seeds.Count; i++) stack.Push(seeds[i]);
            while (stack.Count > 0)
            {
                int pid = stack.Pop();
                List<int> list;
                if (!children.TryGetValue(pid, out list)) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    int child = list[i];
                    if (child <= 4 || child == selfPid) continue;
                    if (pids.Add(child)) stack.Push(child);
                }
            }
        }
    }
}
