using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace MemoryBubble
{
    // Runs memory cleanup on a dedicated background thread. The UI only reads the fields after Done == true.
    internal sealed class FxJob
    {
        public volatile bool Done = false;
        public string Err = "";
        public int Ok = 0;
        public int Cand = 0;
        public readonly List<string> Steps = new List<string>();

        private readonly string kind;
        private readonly int minMB;
        private readonly HashSet<string> protect;
        private readonly HashSet<int> protectedPids;
        private readonly bool keepGame;
        private readonly bool aggressive;
        private readonly int selfPid;

        private FxJob(string kind, int minMB, string[] protect, int[] protectedPids, bool keepGame, bool aggressive, int selfPid)
        {
            this.kind = kind;
            this.minMB = minMB;
            this.protect = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (protect != null) for (int i = 0; i < protect.Length; i++) this.protect.Add(protect[i]);
            this.protectedPids = new HashSet<int>();
            if (protectedPids != null) for (int i = 0; i < protectedPids.Length; i++) this.protectedPids.Add(protectedPids[i]);
            this.keepGame = keepGame;
            this.aggressive = aggressive;
            this.selfPid = selfPid;
        }

        public static FxJob Start(string kind, int minMB, string[] protect, int[] protectedPids, bool keepGame, bool aggressive, int selfPid)
        {
            FxJob job = new FxJob(kind, minMB, protect, protectedPids, keepGame, aggressive, selfPid);
            Thread t = new Thread(job.Run);
            t.IsBackground = true;
            t.Name = "MemoryBubble.Fx";
            t.Start();
            return job;
        }

        private void Run()
        {
            try
            {
                int cnt = 0;
                int cnd = 0;
                bool perProc = !(kind == "deep" && !keepGame);
                if (perProc)
                {
                    Process[] procs = Process.GetProcesses();
                    for (int i = 0; i < procs.Length; i++)
                    {
                        Process p = procs[i];
                        try
                        {
                            int pid = p.Id;
                            if (pid == selfPid) continue;
                            if (protectedPids.Contains(pid)) continue;
                            string pn = p.ProcessName.ToLowerInvariant();
                            if (protect.Contains(pn)) continue;
                            if ((double)p.WorkingSet64 < (double)minMB * 1048576.0) continue;
                            cnd++;
                            if (HudNative.Trim.TrimPid(pid)) cnt++;
                        }
                        catch { }
                        finally { try { p.Dispose(); } catch { } }
                    }
                }
                Ok = cnt;
                Cand = cnd;

                if (kind == "deep")
                {
                    bool priv = HudNative.Deep.EnablePrivs();
                    Steps.Add("privs=" + (priv ? "1" : "0"));
                    if (!priv && Err.Length == 0) Err = "EnablePrivs failed";
                    if (keepGame) Steps.Add("ws=" + cnt + "/" + cnd);
                    else Steps.Add("wsAll=" + HudNative.Deep.MemList(2));
                    Steps.Add("p0=" + HudNative.Deep.MemList(5));
                    Steps.Add("reg=" + HudNative.Deep.RegistryCache());
                    Steps.Add("cmb=" + HudNative.Deep.CombineLists());
                    Steps.Add("cache:" + HudNative.Deep.CacheInfo());
                    if (aggressive)
                    {
                        Steps.Add("stan=" + HudNative.Deep.MemList(4));
                        Steps.Add("mod=" + HudNative.Deep.MemList(3));
                    }
                }
                else
                {
                    Steps.Add("ws=" + cnt + "/" + cnd);
                }
            }
            catch (Exception ex)
            {
                Err = ex.Message;
            }
            Done = true;
        }
    }
}
