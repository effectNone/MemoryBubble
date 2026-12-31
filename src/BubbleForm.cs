using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace MemoryBubble
{
    internal partial class BubbleForm : Form
    {
        private enum EdgeSide { Left, Right, Top, Bottom }

        private readonly Options opt;
        private readonly TraceLog log;
        private readonly bool elevated;
        private int intervalSec;
        private readonly int idleMs;
        private readonly int logicalSize;
        private readonly int startY;
        private readonly int selfPid;
        private readonly string settingsPath;

        private int Px = 78;
        private int Canvas = 78;
        private int mode = 0;
        private readonly List<double> history = new List<double>(1800);
        private bool dragging = false;
        private bool dragMoved = false;
        private int grabX = 0, grabY = 0;
        private int downX = 0, downY = 0;
        private EdgeSide edge = EdgeSide.Right;
        private bool collapsed = false;
        private bool noHide = false;
        private DateTime lastAct = DateTime.Now;
        private int tx = 0, ty = 0;
        private double fade = 1.0;
        private double toFade = 1.0;
        private string statusText = "";
        private DateTime statusUntil = DateTime.MinValue;
        private int pct = 0;
        private double used = 0, free = 0, tot = 0;
        private double dispPct = 0;
        private bool fxOff = false;

        private ToolTip tip;
        private ContextMenuStrip cm;
        private ToolStripMenuItem miTrim, miDeep, miStrategy, miAgg, miKeep, miDisplay, miFx, miOpen, miAdmin;
        private ToolStripMenuItem miMode, miMode0, miMode1, miMode2, miTop, miAuto, miStartup, miRate, miRate1, miRate2, miRate5, miReset, miExit;
        private int lastStartupUiState = -1;
        private StartupChange pendingStartup;
        private Process startupHelper;
        private System.Windows.Forms.Timer startupTimer;
        private DateTime startupExitSeen = DateTime.MinValue;
        private int startupLaunchDone = 0;
        private bool startupLaunchOk = false;
        private bool startupLaunchCanceled = false;
        private string startupLaunchError = null;
        private Process startupLaunchHelper = null;
        private DateTime startupHelperStarted = DateTime.MinValue;
        private bool menuOpen = false;

        private System.Windows.Forms.Timer dataTimer;
        private System.Windows.Forms.Timer idleTimer;
        private System.Windows.Forms.Timer selfTimer;

        // process panel
        private Form panel;
        private CheckedListBox list;
        private Label statL;
        private Label hintL;
        private List<ProcRow> data = new List<ProcRow>();
        private bool exiting = false;

        // foreground / process protection
        private int lastExternalForegroundPid = 0;
        private readonly HashSet<string> protectSet;

        public BubbleForm(Options o, TraceLog l, bool isElevated)
        {
            opt = o;
            log = l;
            elevated = isElevated;

            // Persisted user choices are the baseline for this instance. Defaults come from
            // UserSettings and keep protection ON. Explicit test switches still win below.
            settingsPath = string.IsNullOrEmpty(o.SettingsPath) ? SettingsStore.DefaultPath : Path.GetFullPath(o.SettingsPath);
            UserSettings saved = SettingsStore.Load(settingsPath, log);
            deepKeepGame = saved.ProtectForegroundGames;
            allowAggressive = saved.Aggressive;
            mode = saved.DisplayMode;
            fxOff = !saved.ReleaseEffect;
            noHide = !saved.AutoHide;
            intervalSec = saved.RefreshIntervalSec;
            if (o.IntervalSecSpecified) intervalSec = o.IntervalSec;
            if (o.FxOffSpecified) fxOff = true;

            idleMs = o.IdleMs;
            logicalSize = o.Size;
            startY = o.StartY;
            selfPid = Process.GetCurrentProcess().Id;
            protectSet = ProtectionPolicy.BuiltInNameSet();

            AutoScaleMode = AutoScaleMode.None;
            Text = "RAM";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = saved.TopMost;
            ShowInTaskbar = false;
            BackColor = Color.Black;

            tip = new ToolTip();
            tip.AutoPopDelay = 20000;
            tip.InitialDelay = 200;
            tip.ReshowDelay = 250;

            BuildTimers();
            BuildMenu();
            SampleForeground();
            log.Write("settings path=" + settingsPath + " protect=" + (deepKeepGame ? "on" : "off") +
                " aggressive=" + (allowAggressive ? "on" : "off") + " mode=" + mode +
                " fx=" + (fxOff ? "off" : "on") + " topmost=" + (TopMost ? "on" : "off") +
                " autohide=" + (noHide ? "off" : "on") + " rate=" + intervalSec);
        }

        private void BuildTimers()
        {
            dataTimer = new System.Windows.Forms.Timer();
            dataTimer.Interval = intervalSec * 1000;
            dataTimer.Tick += delegate { SampleForeground(); UpdateData(true); };

            animTimer = new System.Windows.Forms.Timer();
            animTimer.Interval = 33;
            animTimer.Tick += AnimTick;

            idleTimer = new System.Windows.Forms.Timer();
            idleTimer.Interval = 400;
            idleTimer.Tick += IdleTick;

            startupTimer = new System.Windows.Forms.Timer();
            startupTimer.Interval = 180;
            startupTimer.Tick += StartupTick;
        }

        private void IdleTick(object sender, EventArgs e)
        {
            SampleForeground();
            if (noHide) return;
            if (dragging) return;
            if (releasing) return;
            if (fxJob != null) return;
            if (menuOpen || cm.Visible) return;
            if (panel != null && !panel.IsDisposed && panel.Visible) return;
            Point cp = Cursor.Position;
            if (Hit(cp.X, cp.Y)) { Wake(); return; }
            if (!collapsed && (DateTime.Now - lastAct).TotalMilliseconds > idleMs)
            {
                Go(true);
            }
        }

        private Rectangle WorkArea()
        {
            Rectangle sa = Screen.PrimaryScreen.WorkingArea;
            return sa;
        }

        private static int ToInt(double v)
        {
            // PowerShell's [int] cast rounds to nearest even; keep the original formulas visually identical.
            return (int)Math.Round(v, MidpointRounding.ToEven);
        }

        private Point ComputeEdgePos(EdgeSide e, bool hide)
        {
            Rectangle a = WorkArea();
            int w = Px;
            int h = Px;
            int pad = (Canvas - Px) / 2;
            int bx = Left + pad;
            int by = Top + pad;
            int x = bx;
            int y = by;
            int peekL = ToInt(w * 0.40);
            int peekT = ToInt(h * 0.40);
            if (e == EdgeSide.Left)
            {
                if (hide) x = a.Left - w + peekL; else x = a.Left + 6;
            }
            else if (e == EdgeSide.Right)
            {
                if (hide) x = a.Right - peekL; else x = a.Right - w - 6;
            }
            else if (e == EdgeSide.Top)
            {
                if (hide) y = a.Top - h + peekT; else y = a.Top + 6;
            }
            else
            {
                if (hide) y = a.Bottom - peekT; else y = a.Bottom - h - 6;
            }
            if (e == EdgeSide.Left || e == EdgeSide.Right)
            {
                if (y < a.Top) y = a.Top;
                if (y > a.Bottom - h) y = a.Bottom - h;
            }
            else
            {
                if (x < a.Left) x = a.Left;
                if (x > a.Right - w) x = a.Right - w;
            }
            return new Point(x - pad, y - pad);
        }

        private void SnapEdge()
        {
            Rectangle a = WorkArea();
            int pad = (Canvas - Px) / 2;
            int w = Px;
            int h = Px;
            int cx = Left + pad + w / 2;
            int cy = Top + pad + h / 2;
            int dL = Math.Abs(cx - a.Left);
            int dR = Math.Abs(a.Right - cx);
            int dT = Math.Abs(cy - a.Top);
            int dB = Math.Abs(a.Bottom - cy);
            int min = Math.Min(Math.Min(dL, dR), Math.Min(dT, dB));
            if (min == dL) edge = EdgeSide.Left;
            else if (min == dR) edge = EdgeSide.Right;
            else if (min == dT) edge = EdgeSide.Top;
            else edge = EdgeSide.Bottom;
        }

        private void Go(bool hide)
        {
            Point p = ComputeEdgePos(edge, hide);
            tx = p.X;
            ty = p.Y;
            if (hide) toFade = 0.42; else toFade = 1.0;
            collapsed = hide;
        }

        private void Wake()
        {
            lastAct = DateTime.Now;
            if (collapsed) Go(false);
        }

        private bool Hit(int sx, int sy)
        {
            double ccx = (double)Left + Canvas / 2.0;
            double ccy = (double)Top + Canvas / 2.0;
            double dx = (double)sx - ccx;
            double dy = (double)sy - ccy;
            double r = ((double)Px / 2.0) * fxScale + 4.0;
            return ((dx * dx + dy * dy) <= (r * r));
        }

        private void SampleForeground()
        {
            try
            {
                IntPtr h = HudNative.Win.GetForegroundWindow();
                if (h == IntPtr.Zero) return;
                uint pid;
                HudNative.Win.GetWindowThreadProcessId(h, out pid);
                if (pid != 0 && (int)pid != selfPid) lastExternalForegroundPid = (int)pid;
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                double scale;
                using (Graphics g = Graphics.FromHwnd(Handle)) { scale = (double)g.DpiX / 96.0; }
                if (scale < 1) scale = 1;
                Px = (int)Math.Round((double)logicalSize * scale);
                ClientSize = new Size(Px, Px);
                Canvas = Px;
                fxScale = 1.0;
                fxGlow = 0.0;
                ringU = 1.0;
                bool layered = HudNative.Skin.MakeLayered(Handle);
                if (!layered) log.Write("makeLayered ERR hwnd=" + Handle, true);

                Rectangle a0 = WorkArea();
                edge = EdgeSide.Right;
                Location = new Point(0, a0.Top + startY);
                Point p0 = ComputeEdgePos(edge, false);
                Location = p0;
                tx = p0.X;
                ty = p0.Y;
                collapsed = false;
                fade = 1.0;
                toFade = 1.0;

                UpdateData(true);
                dataTimer.Start();
                animTimer.Start();
                idleTimer.Start();
                log.Write("ready px=" + Px + " scale=" + Math.Round(scale, 2).ToString(CultureInfo.InvariantCulture) +
                    " at " + Left + "," + Top + " elevated=" + elevated);
                if (opt.SelfTest)
                {
                    selfTimer = new System.Windows.Forms.Timer();
                    selfTimer.Interval = 4000;
                    selfTimer.Tick += delegate
                    {
                        selfTimer.Stop();
                        if (elevated) DoDeep(); else DoTrim();
                    };
                    selfTimer.Start();
                }
            }
            catch (Exception ex)
            {
                log.Write("shown ERR " + ex.Message, true);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Point cp = Cursor.Position;
            if (!Hit(cp.X, cp.Y)) return;
            Wake();
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                dragMoved = false;
                downX = cp.X;
                downY = cp.Y;
                grabX = cp.X - Left;
                grabY = cp.Y - Top;
            }
            else if (e.Button == MouseButtons.Right)
            {
                SampleForeground();
                Wake();
                try { tip.Hide(this); tip.Active = false; } catch { }
                cm.Show(cp);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            Point cp = Cursor.Position;
            if (!dragMoved)
            {
                if (Math.Abs(cp.X - downX) > 5 || Math.Abs(cp.Y - downY) > 5)
                {
                    dragMoved = true;
                    grabX = cp.X - Left;
                    grabY = cp.Y - Top;
                }
            }
            if (dragMoved)
            {
                int nx = cp.X - grabX;
                int ny = cp.Y - grabY;
                Location = new Point(nx, ny);
                tx = nx;
                ty = ny;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (!dragging) return;
            dragging = false;
            if (dragMoved)
            {
                SnapEdge();
                Go(true);
                lastAct = DateTime.Now;
            }
            else
            {
                Wake();
                if (elevated) DoDeep(); else DoTrim();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            mode = (mode + 1) % 3;
            SaveUserSettings();
            UpdateData(true);
        }

        private void UpdateData(bool render)
        {
            double[] d = HudNative.Mem.Read();
            if (d == null) return;
            pct = (int)Math.Round(d[0], MidpointRounding.ToEven);
            if (!releasing) dispPct = (double)pct;
            tot = d[1];
            free = d[2];
            used = tot - free;

            history.Add((double)pct);
            if (history.Count > 1800) history.RemoveAt(0);
            double peak = 0;
            double sum = 0;
            for (int i = 0; i < history.Count; i++)
            {
                double h = history[i];
                sum += h;
                if (h > peak) peak = h;
            }
            double avg = 0;
            if (history.Count > 0) avg = Math.Round(sum / history.Count, 1);

            if (render) Render();

            CultureInfo ci = CultureInfo.CurrentCulture;
            string text =
                string.Format(ci, "已用 {0:N1}G / 共 {1:N1}G  ({2}%)", used, tot, pct) + "\r\n" +
                string.Format(ci, "页面文件已用 {0:N1}G / {1:N1}G", d[4], d[3]) + "\r\n" +
                string.Format(ci, "峰值 {0:N0}%   均值 {1}%   采样 {2}", peak, avg, history.Count) + "\r\n" +
                "单击=整理内存   拖动=换位吸边   双击=换显示   右键=菜单/进程列表";
            tip.SetToolTip(this, text);
        }

        private static void ConfigureSubMenu(ToolStripMenuItem parent)
        {
            ToolStripDropDownMenu dm = parent.DropDown as ToolStripDropDownMenu;
            if (dm != null)
            {
                dm.ShowCheckMargin = true;
                dm.ShowImageMargin = false;
            }
        }

        private static string ModeShortName(int m)
        {
            if (m == 1) return "已用 GB";
            if (m == 2) return "可用 GB";
            return "占用 %";
        }

        private void SyncKeepUi()
        {
            if (miKeep == null) return;
            miKeep.Checked = deepKeepGame;
            miKeep.Text = "保护游戏与前台程序：" + (deepKeepGame ? "开" : "关");
        }

        private void SyncAggUi()
        {
            if (miAgg == null) return;
            miAgg.Checked = allowAggressive;
            miAgg.Text = "激进档（清空待命/刷脏页）：" + (allowAggressive ? "开" : "关");
        }

        private void SyncFxUi()
        {
            if (miFx == null) return;
            miFx.Checked = !fxOff;
            miFx.Text = "释放动效：" + (fxOff ? "关" : "开");
        }

        private void SyncTopUi()
        {
            if (miTop == null) return;
            miTop.Checked = TopMost;
            miTop.Text = "总在最前：" + (TopMost ? "开" : "关");
        }

        private void SyncAutoUi()
        {
            if (miAuto == null) return;
            miAuto.Checked = !noHide;
            miAuto.Text = "自动收起：" + (noHide ? "关" : "开");
        }

        private void SyncStartupUi()
        {
            if (miStartup == null) return;
            bool on = StartupManager.IsEnabled();
            miStartup.Checked = on;
            int state = on ? 1 : 0;
            if (state != lastStartupUiState)
            {
                lastStartupUiState = state;
                log.Write("startup=" + (on ? "on" : "off"));
            }
            miStartup.Enabled = (pendingStartup == null);
            miStartup.Text = pendingStartup != null ? "开机自启：等待管理员确认…" : ("开机自启：" + (on ? "开" : "关"));
        }

        private void SyncModeUi()
        {
            if (miMode == null) return;
            miMode0.Checked = (mode == 0);
            miMode1.Checked = (mode == 1);
            miMode2.Checked = (mode == 2);
            miMode.Text = "显示模式：" + ModeShortName(mode);
        }

        private void SyncRateUi()
        {
            if (miRate == null || dataTimer == null) return;
            int sec = Math.Max(1, dataTimer.Interval / 1000);
            miRate1.Checked = (sec == 1);
            miRate2.Checked = (sec == 2);
            miRate5.Checked = (sec == 5);
            miRate.Text = "刷新间隔：" + sec + " 秒";
        }

        private void SyncMenuState()
        {
            SyncKeepUi();
            SyncAggUi();
            SyncFxUi();
            SyncTopUi();
            SyncAutoUi();
            SyncStartupUi();
            SyncModeUi();
            SyncRateUi();
        }

        private UserSettings CurrentSettings()
        {
            UserSettings s = new UserSettings();
            s.ProtectForegroundGames = deepKeepGame;
            s.Aggressive = allowAggressive;
            s.DisplayMode = mode;
            s.ReleaseEffect = !fxOff;
            s.TopMost = TopMost;
            s.AutoHide = !noHide;
            s.RefreshIntervalSec = dataTimer != null ? Math.Max(1, dataTimer.Interval / 1000) : intervalSec;
            return s;
        }

        // Called right after every user-visible setting changes. A failed write is logged
        // and reported once in the caller's bubble status; the in-memory choice still applies.
        private bool SaveUserSettings()
        {
            bool ok;
            try { ok = SettingsStore.Save(settingsPath, CurrentSettings(), log); }
            catch (Exception ex) { log.Write("settings save failed: " + ex.Message, true); ok = false; }
            return ok;
        }

        private void ShowMenuStatus(string text, double seconds)
        {
            SetStatus(text, seconds);
            UpdateData(true);
        }

        // Called by a worker thread when Process.Start(Verb=runas) either hands us the elevated
        // helper or fails because the consent prompt was declined / unavailable. The WinForms
        // timer below only reads published fields; all UI updates stay on the UI thread.
        private void BeginStartupLaunch(StartupChange change)
        {
            Interlocked.Exchange(ref startupLaunchDone, 0);
            startupLaunchOk = false;
            startupLaunchCanceled = false;
            startupLaunchError = null;
            startupLaunchHelper = null;
            startupHelperStarted = DateTime.MinValue;
            startupExitSeen = DateTime.MinValue;
            Thread t = new Thread(delegate()
            {
                Process helper = null;
                bool canceled = false;
                bool ok = false;
                string err = null;
                try { ok = StartupManager.LaunchElevation(change, out helper, out canceled, out err); }
                catch (Exception ex) { ok = false; err = ex.Message; }
                startupLaunchHelper = helper;
                startupLaunchCanceled = canceled;
                startupLaunchError = err;
                startupLaunchOk = ok;
                // Publish the helper/error fields before the release store observed by StartupTick.
                Interlocked.Exchange(ref startupLaunchDone, 1);
            });
            t.IsBackground = true;
            t.Start();
        }

        private void StartupTick(object sender, EventArgs e)
        {
            StartupChange change = pendingStartup;
            if (change == null) { try { startupTimer.Stop(); } catch { } return; }
            if (Interlocked.CompareExchange(ref startupLaunchDone, 1, 1) == 0) return;
            if (!startupLaunchOk)
            {
                FinishStartupChange(change.Enable, false, false, startupLaunchError, startupLaunchCanceled, true);
                return;
            }
            if (startupHelper == null)
            {
                startupHelper = startupLaunchHelper;
                startupHelperStarted = DateTime.Now;
                if (startupHelper == null)
                {
                    FinishStartupChange(change.Enable, false, false, "未能获取管理员操作进程", false, true);
                    return;
                }
            }
            bool ok, enabled;
            string err;
            if (StartupManager.TryReadResult(change, out ok, out enabled, out err))
            {
                FinishStartupChange(change.Enable, ok, enabled, err, false, true);
                return;
            }
            bool exited = false;
            try { exited = startupHelper.HasExited; } catch { exited = true; }
            if (exited)
            {
                if (startupExitSeen == DateTime.MinValue) startupExitSeen = DateTime.Now;
                else if ((DateTime.Now - startupExitSeen).TotalMilliseconds >= 900)
                    FinishStartupChange(change.Enable, false, false, "管理员操作未返回结果", false, true);
                return;
            }
            // Enabling can run schtasks create plus, if verification fails, a bounded cleanup
            // (30s each). Leave ample room so a healthy helper is never reported as timed out.
            if ((DateTime.Now - startupHelperStarted).TotalSeconds > 120)
                FinishStartupChange(change.Enable, false, false, "等待管理员操作结果超时", false, true);
        }

        // Single exit point for both the elevated direct path and the limited -> helper path.
        // The menu always reflects the real persisted state; a canceled/failed approval never looks successful.
        private void FinishStartupChange(bool want, bool ok, bool stateFromResult, string error, bool canceled, bool showStatus)
        {
            try { startupTimer.Stop(); } catch { }
            StartupManager.DiscardChange(pendingStartup);
            pendingStartup = null;
            Process h = startupHelper ?? startupLaunchHelper;
            startupHelper = null;
            startupLaunchHelper = null;
            startupExitSeen = DateTime.MinValue;
            if (h != null) { try { h.Dispose(); } catch { } }
            bool finalOn = StartupManager.IsEnabled();
            string line = "startup want=" + (want ? "enable" : "disable") + " ok=" + (ok ? "True" : "False") +
                          " state=" + (finalOn ? "on" : "off");
            if (canceled) line += " canceled=True";
            if (stateFromResult && ok && finalOn != stateFromResult) line += " resultStateMismatch=True";
            if (!string.IsNullOrEmpty(error)) line += " err=" + error;
            log.Write(line, !(ok && !canceled));
            SyncStartupUi();
            if (showStatus)
            {
                string text = canceled ? "开机自启：已取消" : (!ok ? "开机自启：设置失败" : (finalOn ? "开机自启：开" : "开机自启：关"));
                ShowMenuStatus(text, canceled || !ok ? 2.8 : 1.8);
            }
        }

        private void SetDisplayMode(int m)
        {
            mode = m;
            SyncModeUi();
            bool saved = SaveUserSettings();
            UpdateData(true);
            if (!saved) ShowMenuStatus("设置未能保存（详见日志）", 2.8);
        }

        private void SetRefreshInterval(int sec)
        {
            dataTimer.Interval = sec * 1000;
            intervalSec = sec;
            SyncRateUi();
            bool saved = SaveUserSettings();
            ShowMenuStatus("刷新间隔：" + sec + " 秒" + (saved ? "" : "（未保存）"), saved ? 1.6 : 2.8);
        }

        private void RefreshMenuForOpening()
        {
            bool busy = releasing || fxJob != null;
            SyncMenuState();
            bool canEditStrategy = elevated && !busy;
            miKeep.Enabled = canEditStrategy;
            miAgg.Enabled = canEditStrategy;

            miTrim.Enabled = !busy;
            miTrim.Text = busy ? "整理闲置内存（正在整理…）" : "整理闲置内存";
            if (busy)
            {
                miDeep.Enabled = false;
                miDeep.Text = "深度整理内存（正在整理…）";
            }
            else if (!elevated)
            {
                miDeep.Enabled = false;
                miDeep.Text = "深度整理内存（需要管理员权限）";
            }
            else
            {
                double span = (DateTime.Now - lastDeep).TotalSeconds;
                if (span < DeepCooldownSec)
                {
                    int remain = (int)Math.Ceiling(DeepCooldownSec - span);
                    miDeep.Enabled = false;
                    miDeep.Text = "深度整理内存（冷却中，还需 " + remain + " 秒）";
                }
                else
                {
                    miDeep.Enabled = true;
                    miDeep.Text = "深度整理内存";
                }
            }
            miAdmin.Text = elevated ? "管理员权限：已获取（可深度整理）" : "管理员权限：未获取（仅可安全整理）";
        }

        private void BuildMenu()
        {
            cm = new ContextMenuStrip();
            cm.ShowImageMargin = false;

            // ---- immediate actions ----
            miTrim = new ToolStripMenuItem("整理闲置内存");
            miTrim.Click += delegate { DoTrim(); };
            cm.Items.Add(miTrim);

            miDeep = new ToolStripMenuItem("深度整理内存");
            miDeep.Click += delegate { DoDeep(); };
            cm.Items.Add(miDeep);

            cm.Items.Add(new ToolStripSeparator());

            // ---- strategy submenu: options that change how a future deep trim behaves ----
            miStrategy = new ToolStripMenuItem("整理策略");
            miKeep = new ToolStripMenuItem("保护游戏与前台程序：开");
            miKeep.CheckOnClick = true;
            miKeep.Click += delegate
            {
                if (!miKeep.Checked)
                {
                    DialogResult r = MessageBox.Show(
                        "关闭后，下一次深度整理会改为全局裁剪工作集，前台程序和游戏可能出现短暂卡顿。" + Environment.NewLine + Environment.NewLine +
                        "确定关闭保护吗？",
                        "关闭保护确认",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                    if (r != DialogResult.Yes)
                    {
                        deepKeepGame = true;
                        SyncKeepUi();
                        ShowMenuStatus("保护：开（已取消关闭）", 2.0);
                        log.Write("deepKeepGame=True (cancel-off)");
                        return;
                    }
                }
                deepKeepGame = miKeep.Checked;
                SyncKeepUi();
                bool saved = SaveUserSettings();
                ShowMenuStatus((deepKeepGame ? "保护：开" : "保护：关") + (saved ? "" : "（未保存）"), saved ? 2.0 : 2.8);
                log.Write("deepKeepGame=" + deepKeepGame);
            };
            miAgg = new ToolStripMenuItem("激进档（清空待命/刷脏页）：关");
            miAgg.CheckOnClick = true;
            miAgg.Click += delegate
            {
                allowAggressive = miAgg.Checked;
                SyncAggUi();
                bool saved = SaveUserSettings();
                if (allowAggressive)
                {
                    MessageBox.Show(
                        "已开启激进档。" + Environment.NewLine + Environment.NewLine +
                        "这一档会额外清空全部待命缓存并把脏页强制写回磁盘，代价是：" + Environment.NewLine +
                        "· 随后一段时间读写会变慢（预读缓存被丢弃）" + Environment.NewLine +
                        "· 已打开的程序会重新加载内存，可能出现短暂卡顿" + Environment.NewLine +
                        "· 游戏中可能造成掉帧，建议退出游戏后再用" + Environment.NewLine + Environment.NewLine +
                        "不确定就取消勾选，保持默认的安全档。",
                        "激进档已开启",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
                ShowMenuStatus((allowAggressive ? "激进档：开" : "激进档：关") + (saved ? "" : "（未保存）"), saved ? 2.0 : 2.8);
                log.Write("aggressive=" + allowAggressive);
            };
            miStrategy.DropDownItems.Add(miKeep);
            miStrategy.DropDownItems.Add(miAgg);
            ConfigureSubMenu(miStrategy);
            cm.Items.Add(miStrategy);

            // ---- display/behaviour submenu ----
            miDisplay = new ToolStripMenuItem("显示与行为");

            miMode = new ToolStripMenuItem("显示模式：占用 %");
            miMode0 = new ToolStripMenuItem("占用百分比");
            miMode1 = new ToolStripMenuItem("已用内存 (GB)");
            miMode2 = new ToolStripMenuItem("可用内存 (GB)");
            miMode0.Click += delegate { SetDisplayMode(0); };
            miMode1.Click += delegate { SetDisplayMode(1); };
            miMode2.Click += delegate { SetDisplayMode(2); };
            miMode.DropDownItems.Add(miMode0);
            miMode.DropDownItems.Add(miMode1);
            miMode.DropDownItems.Add(miMode2);
            ConfigureSubMenu(miMode);
            miDisplay.DropDownItems.Add(miMode);

            miFx = new ToolStripMenuItem("释放动效：开");
            miFx.CheckOnClick = true;
            miFx.Click += delegate
            {
                fxOff = !miFx.Checked;
                SyncFxUi();
                bool saved = SaveUserSettings();
                ShowMenuStatus((fxOff ? "释放动效：关" : "释放动效：开") + (saved ? "" : "（未保存）"), saved ? 1.8 : 2.8);
                log.Write("fxOff=" + fxOff);
            };
            miDisplay.DropDownItems.Add(miFx);

            miTop = new ToolStripMenuItem("总在最前：开");
            miTop.CheckOnClick = true;
            miTop.Click += delegate
            {
                TopMost = miTop.Checked;
                SyncTopUi();
                bool saved = SaveUserSettings();
                ShowMenuStatus((TopMost ? "总在最前：开" : "总在最前：关") + (saved ? "" : "（未保存）"), saved ? 1.8 : 2.8);
            };
            miDisplay.DropDownItems.Add(miTop);

            miAuto = new ToolStripMenuItem("自动收起：开");
            miAuto.CheckOnClick = true;
            miAuto.Click += delegate
            {
                noHide = !miAuto.Checked;
                SyncAutoUi();
                if (noHide) Go(false);
                bool saved = SaveUserSettings();
                ShowMenuStatus((noHide ? "自动收起：关" : "自动收起：开") + (saved ? "" : "（未保存）"), saved ? 1.8 : 2.8);
            };
            miDisplay.DropDownItems.Add(miAuto);

            miStartup = new ToolStripMenuItem("开机自启：关");
            miStartup.CheckOnClick = true;
            miStartup.Click += delegate
            {
                if (pendingStartup != null) { SyncStartupUi(); return; }
                bool want = miStartup.Checked;
                if (elevated)
                {
                    string directErr;
                    bool directOk = StartupManager.ApplyDirect(want, out directErr);
                    FinishStartupChange(want, directOk, false, directErr, false, true);
                    return;
                }
                StartupChange change;
                string prepErr;
                if (!StartupManager.TryCreateChange(want, out change, out prepErr))
                {
                    log.Write("startup want=" + (want ? "enable" : "disable") + " ok=False err=" + (prepErr ?? ""), true);
                    SyncStartupUi();
                    ShowMenuStatus("开机自启：设置失败", 2.8);
                    return;
                }
                pendingStartup = change;
                startupHelper = null;
                startupExitSeen = DateTime.MinValue;
                log.Write("startup pending want=" + (want ? "enable" : "disable"));
                ShowMenuStatus("开机自启：等待管理员确认", 4.0);
                SyncStartupUi();
                BeginStartupLaunch(change);
                startupTimer.Start();
            };
            miDisplay.DropDownItems.Add(miStartup);

            miRate = new ToolStripMenuItem("刷新间隔：1 秒");
            miRate1 = new ToolStripMenuItem("1 秒");
            miRate2 = new ToolStripMenuItem("2 秒");
            miRate5 = new ToolStripMenuItem("5 秒");
            miRate1.Click += delegate { SetRefreshInterval(1); };
            miRate2.Click += delegate { SetRefreshInterval(2); };
            miRate5.Click += delegate { SetRefreshInterval(5); };
            miRate.DropDownItems.Add(miRate1);
            miRate.DropDownItems.Add(miRate2);
            miRate.DropDownItems.Add(miRate5);
            ConfigureSubMenu(miRate);
            miDisplay.DropDownItems.Add(miRate);

            miDisplay.DropDownItems.Add(new ToolStripSeparator());
            miReset = new ToolStripMenuItem("回到右边缘");
            miReset.Click += delegate
            {
                edge = EdgeSide.Right;
                Go(false);
                ShowMenuStatus("回到右边缘", 1.6);
            };
            miDisplay.DropDownItems.Add(miReset);
            ConfigureSubMenu(miDisplay);
            cm.Items.Add(miDisplay);

            cm.Items.Add(new ToolStripSeparator());
            miOpen = new ToolStripMenuItem("打开进程列表…");
            miOpen.Click += delegate { BuildPanel(); };
            cm.Items.Add(miOpen);
            miAdmin = new ToolStripMenuItem("管理员权限：检测中");
            miAdmin.Enabled = false;
            cm.Items.Add(miAdmin);
            cm.Items.Add(new ToolStripSeparator());
            miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { ExitApplication(); };
            cm.Items.Add(miExit);

            cm.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                RefreshMenuForOpening();
            };
            cm.Opened += delegate
            {
                menuOpen = true;
            };
            cm.Closed += delegate
            {
                menuOpen = false;
                lastAct = DateTime.Now;
                try { tip.Active = true; } catch { }
            };

            SyncMenuState();
        }

        private void ExitApplication()
        {
            if (exiting) return;
            exiting = true;
            try { if (startupTimer != null) startupTimer.Stop(); } catch { }
            try { dataTimer.Stop(); } catch { }
            try { animTimer.Stop(); } catch { }
            try { idleTimer.Stop(); } catch { }
            try { if (selfTimer != null) selfTimer.Stop(); } catch { }
            if (panel != null && !panel.IsDisposed)
            {
                try { panel.Close(); } catch { }
                try { panel.Dispose(); } catch { }
            }
            try { Close(); } catch { }
            Application.Exit();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { if (dataTimer != null) dataTimer.Dispose(); } catch { }
                try { if (animTimer != null) animTimer.Dispose(); } catch { }
                try { if (idleTimer != null) idleTimer.Dispose(); } catch { }
                try { if (selfTimer != null) selfTimer.Dispose(); } catch { }
                try { if (startupTimer != null) { startupTimer.Stop(); startupTimer.Dispose(); startupTimer = null; } } catch { }
                try { StartupManager.DiscardChange(pendingStartup); pendingStartup = null; } catch { }
                try { if (startupHelper != null) { startupHelper.Dispose(); startupHelper = null; } } catch { }
                try { if (startupLaunchHelper != null) { startupLaunchHelper.Dispose(); startupLaunchHelper = null; } } catch { }
                try { if (tip != null) tip.Dispose(); } catch { }
                try { if (cm != null) cm.Dispose(); } catch { }
                try { if (frameBmp != null) { frameBmp.Dispose(); frameBmp = null; } } catch { }
                try { if (famBig != null) { famBig.Dispose(); famBig = null; } } catch { }
                try { if (famSml != null) { famSml.Dispose(); famSml = null; } } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
