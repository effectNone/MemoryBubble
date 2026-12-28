using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace MemoryBubble
{
    internal partial class BubbleForm
    {
        private sealed class Particle
        {
            public double a;
            public double v;
            public double r;
            public double dur;
            public double up;
            public DateTime t0;
        }

        private double fxScale = 1.0;
        private double fxGlow = 0.0;
        private bool releasing = false;
        private string fxPhase = "";
        private DateTime fxT0 = DateTime.Now;
        private DateTime fxHoldT0 = DateTime.Now;
        private DateTime fxOutT0 = DateTime.Now;
        private DateTime fxEmitT0 = DateTime.Now;
        private double ringU = 1.0;
        private List<Particle> parts = null;
        private FxJob fxJob = null;
        private bool fxBgDone = true;
        private bool activeResultDone = true;
        private string activeKind = "";
        private double[] activeBefore = null;
        private DateTime activeStartT0 = DateTime.Now;
        private int trimCount = 0;
        private int trimCand = 0;
        private string[] deepSteps = new string[0];
        private bool allowAggressive = false;
        private bool deepKeepGame = true;
        private const double DeepCooldownSec = 10.0;
        private DateTime lastDeep = DateTime.Now.AddMinutes(-10);
        private System.Windows.Forms.Timer animTimer;
        private readonly Random rand = new Random();

        private void SetStatus(string text, double seconds)
        {
            statusText = text;
            statusUntil = DateTime.Now.AddSeconds(seconds);
        }

        private void SetHint(string text)
        {
            if (hintL != null && !hintL.IsDisposed) hintL.Text = text;
        }

        private void DoTrim()
        {
            if (releasing || fxJob != null) return;
            double[] before = HudNative.Mem.Read();
            StartCleanup("trim", 80, before);
        }

        private void DoDeep()
        {
            if (releasing || fxJob != null) return;
            if (!elevated)
            {
                SetStatus("no admin", 3.5);
                SetHint("深度整理需要管理员权限。当前以普通权限运行，请使用\"整理闲置内存\"。");
                UpdateData(true);
                return;
            }
            double span = (DateTime.Now - lastDeep).TotalSeconds;
            if (span < DeepCooldownSec)
            {
                int wait = (int)Math.Ceiling(DeepCooldownSec - span);
                SetStatus("wait " + wait + "s", 2.5);
                SetHint(string.Format(CultureInfo.CurrentCulture, "两次深度整理之间建议间隔 {0:N0} 秒，还需等待约 {1:N0} 秒。", DeepCooldownSec, wait));
                UpdateData(true);
                return;
            }
            lastDeep = DateTime.Now;
            double[] before = HudNative.Mem.Read();
            StartCleanup("deep", 40, before);
        }

        private void StartCleanup(string kind, int minMB, double[] before)
        {
            if (releasing || fxJob != null) return;

            // A cleanup triggered from the context menu must behave like a left click:
            // wake the bubble and slide it back on-screen with full opacity while the effect plays.
            lastAct = DateTime.Now;
            if (collapsed) Go(false); else toFade = 1.0;

            activeKind = kind;
            activeBefore = before;
            activeResultDone = false;
            activeStartT0 = DateTime.Now;

            ProtectionSnapshot snap = ProtectionPolicy.Build(selfPid, lastExternalForegroundPid);
            string[] dynText = new string[snap.Pids.Length];
            for (int i = 0; i < snap.Pids.Length; i++) dynText[i] = snap.Pids[i].ToString(CultureInfo.InvariantCulture);
            string extraText = snap.ExtraNames.Length == 0 ? "-" : string.Join(",", snap.ExtraNames);
            log.Write("protect names=" + snap.Names.Length + " roots=" + snap.RootPids.Length + " dyn=" + string.Join(",", dynText) + " extra=" + extraText);

            if (fxOff)
            {
                fxBgDone = false;
                fxJob = FxJob.Start(kind, minMB, snap.Names, snap.Pids, deepKeepGame, allowAggressive, selfPid);
                log.Write("cleanup kind=" + kind + " effect=off menuOpen=" + menuOpen);
                return;
            }

            releasing = true;
            fxT0 = DateTime.Now;
            fxPhase = "in";
            ringU = 0.0;
            fxScale = 1.0;
            fxGlow = 0.0;
            Canvas = Px;
            int cw = ToInt(Math.Round((double)Px * 2.4));
            if ((cw % 2) != 0) cw++;
            int pad2 = (cw - Px) / 2;
            Canvas = cw;
            ClientSize = new Size(cw, cw);
            Location = new Point(Left - pad2, Top - pad2);
            tx -= pad2;
            ty -= pad2;

            parts = new List<Particle>();
            fxEmit(18);
            fxEmitT0 = DateTime.Now;
            fxBgDone = false;
            fxJob = FxJob.Start(kind, minMB, snap.Names, snap.Pids, deepKeepGame, allowAggressive, selfPid);
            log.Write("cleanup kind=" + kind + " effect=anim menuOpen=" + menuOpen + " at=" + Left + "," + Top + " tx=" + tx);
            Render();
        }

        private void fxEmit(int n)
        {
            if (parts == null) parts = new List<Particle>();
            DateTime nowX = DateTime.Now;
            for (int j = parts.Count - 1; j >= 0; j--)
            {
                if ((nowX - parts[j].t0).TotalSeconds >= parts[j].dur) parts.RemoveAt(j);
            }
            if (parts.Count > 34) return;
            double rmax = (double)Canvas * 0.46;
            for (int i = 0; i < n; i++)
            {
                Particle o = new Particle();
                o.a = (double)rand.Next(0, 6283) / 1000.0;
                o.v = rmax * (0.50 + (double)rand.Next(0, 55) / 100.0);
                o.r = Math.Max(2.6, (double)Px * (0.055 + (double)rand.Next(0, 75) / 1000.0));
                o.dur = 0.62 + (double)rand.Next(0, 50) / 100.0;
                o.up = (double)Px * 0.14 * (double)rand.Next(0, 100) / 100.0;
                o.t0 = nowX.AddMilliseconds(i * 20);
                parts.Add(o);
            }
        }

        private void CaptureJobResult(FxJob job)
        {
            trimCount = job.Ok;
            trimCand = job.Cand;
            deepSteps = job.Steps.ToArray();
            if (!string.IsNullOrEmpty(job.Err)) log.Write("fxwork ERR " + job.Err, true);
        }

        private void CompleteCleanup(bool timedOut)
        {
            if (activeResultDone) return;
            activeResultDone = true;
            string kind = activeKind;
            double[] b = activeBefore;
            double[] after = HudNative.Mem.Read();
            double rec = 0;
            if (b != null && after != null)
            {
                rec = ((b[1] - b[2]) - (after[1] - after[2])) * 1024.0;
                if (rec < 0) rec = 0;
            }
            if (timedOut) SetStatus("timeout", 4.0);
            else SetStatus(string.Format(CultureInfo.CurrentCulture, "+{0:N0} MB", rec), kind == "deep" ? 4.0 : 3.5);
            UpdateData(false);

            if (string.Equals(kind, "deep", StringComparison.Ordinal))
            {
                string detail = string.Join(" ", deepSteps);
                SetHint(string.Format(CultureInfo.CurrentCulture,
                    "深度整理完成，物理内存实际多出租约 {0:N0} MB。没有结束任何进程。明细：{1}", rec, detail));
                log.Write("deep recMB=" + Math.Round(rec, 0).ToString("0", CultureInfo.InvariantCulture) + " " + detail);
            }
            else
            {
                SetHint(string.Format(CultureInfo.CurrentCulture,
                    "已整理 {0}/{1} 个后台程序的闲置内存，物理内存实际多出租约 {2:N0} MB。程序没有被结束。", trimCount, trimCand, rec));
                log.Write("trim ok=" + trimCount + " cand=" + trimCand + " recMB=" + Math.Round(rec, 0).ToString("0", CultureInfo.InvariantCulture));
            }
            activeKind = "";
            activeBefore = null;
        }

        private void FinishRelease()
        {
            if (Canvas != Px)
            {
                int pad2 = (Canvas - Px) / 2;
                ClientSize = new Size(Px, Px);
                Location = new Point(Left + pad2, Top + pad2);
                tx += pad2;
                ty += pad2;
                Canvas = Px;
            }
            fxScale = 1.0;
            fxGlow = 0.0;
            parts = null;
            fxPhase = "";
            fxBgDone = true;
            fxJob = null;
            releasing = false;
            ringU = 1.0;
            activeResultDone = false;
            Render();
        }

        private void ForceFinishTimedOut()
        {
            if (!activeResultDone)
            {
                bool timedOut = false;
                if (fxJob != null)
                {
                    if (fxJob.Done) CaptureJobResult(fxJob);
                    else { log.Write("fxwork timeout", true); timedOut = true; }
                    fxJob = null;
                    fxBgDone = true;
                }
                else timedOut = true;
                CompleteCleanup(timedOut);
            }
            FinishRelease();
        }

        private void AnimTick(object sender, EventArgs e)
        {
            bool dirty = false;
            int x = Left;
            int y = Top;
            int dx = tx - x;
            int dy = ty - y;
            if (Math.Abs(dx) <= 1 && Math.Abs(dy) <= 1)
            {
                if (x != tx || y != ty)
                {
                    Location = new Point(tx, ty);
                    dirty = true;
                }
            }
            else
            {
                Location = new Point(x + (int)Math.Round(dx * 0.30), y + (int)Math.Round(dy * 0.30));
                dirty = true;
            }
            double df = toFade - fade;
            if (Math.Abs(df) > 0.01) { fade = fade + df * 0.25; dirty = true; }
            else if (fade != toFade) { fade = toFade; dirty = true; }

            DateTime now = DateTime.Now;
            if (releasing)
            {
                dirty = true;
                double el = (now - fxT0).TotalMilliseconds;
                if (el > 25000)
                {
                    log.Write("fx watchdog force-finish", true);
                    ForceFinishTimedOut();
                }
                else
                {
                    if (ringU < 1.2) ringU = el / 620.0;
                    if (fxPhase == "in")
                    {
                        double u = el / 180.0;
                        if (u > 1.0) u = 1.0;
                        fxScale = 1.0 + 0.18 * (1.0 - Math.Pow(1.0 - u, 3.0));
                        fxGlow = u;
                        if (u >= 1.0)
                        {
                            fxPhase = "hold";
                            fxHoldT0 = now;
                        }
                    }
                    else if (fxPhase == "hold")
                    {
                        fxScale = 1.18;
                        fxGlow = 1.0;
                        double holdMs = (now - fxHoldT0).TotalMilliseconds;
                        if ((now - fxEmitT0).TotalMilliseconds >= 230)
                        {
                            fxEmit(7);
                            fxEmitT0 = now;
                        }
                        if (fxJob != null && fxJob.Done)
                        {
                            CaptureJobResult(fxJob);
                            fxJob = null;
                            fxBgDone = true;
                        }
                        if (!activeResultDone && holdMs >= 500.0 && (fxBgDone || holdMs >= 9000.0))
                        {
                            bool timedOut = false;
                            if (!fxBgDone)
                            {
                                timedOut = true;
                                log.Write("fxwork timeout", true);
                                fxJob = null;
                                fxBgDone = true;
                            }
                            CompleteCleanup(timedOut);
                            fxPhase = "out";
                            fxOutT0 = now;
                        }
                    }
                    else if (fxPhase == "out")
                    {
                        double u2 = (now - fxOutT0).TotalMilliseconds / 320.0;
                        if (u2 > 1.0) u2 = 1.0;
                        fxScale = 1.18 - 0.18 * (u2 * u2 * (3.0 - 2.0 * u2));
                        fxGlow = 1.0 - u2;
                        if (u2 >= 1.0) FinishRelease();
                    }
                }
            }
            else
            {
                // FxOff: the job runs in the background and is harvested here, so the UI never blocks.
                if (fxJob != null)
                {
                    if (fxJob.Done)
                    {
                        CaptureJobResult(fxJob);
                        fxJob = null;
                        fxBgDone = true;
                        CompleteCleanup(false);
                        dirty = true;
                    }
                    else if ((now - activeStartT0).TotalMilliseconds > 25000)
                    {
                        log.Write("fxwork timeout", true);
                        fxJob = null;
                        fxBgDone = true;
                        SetStatus("timeout", 4.0);
                        activeKind = "";
                        activeBefore = null;
                        activeResultDone = true;
                        UpdateData(false);
                        dirty = true;
                    }
                }
                if (Canvas != Px)
                {
                    int pad0 = (Canvas - Px) / 2;
                    ClientSize = new Size(Px, Px);
                    Location = new Point(Left + pad0, Top + pad0);
                    tx += pad0;
                    ty += pad0;
                    Canvas = Px;
                    fxScale = 1.0;
                    fxGlow = 0.0;
                    parts = null;
                    log.Write("fx self-recover pad=" + pad0);
                    dirty = true;
                }
            }

            // number roll
            double dp = dispPct;
            double tp = pct;
            if (Math.Abs(tp - dp) > 0.4)
            {
                dispPct = dp + (tp - dp) * 0.28;
                dirty = true;
            }
            else if (dp != tp)
            {
                dispPct = tp;
                dirty = true;
            }

            if (dirty) Render();
        }
    }
}
