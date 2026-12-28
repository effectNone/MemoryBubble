using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace MemoryBubble
{
    internal partial class BubbleForm
    {
        private sealed class ProcRow
        {
            public string Name;
            public List<int> Ids = new List<int>();
            public double WorkingSetSum = 0;
            public double Total = 0;
            public bool HasWin = false;
        }

        private List<ProcRow> CollectTargets()
        {
            Dictionary<string, ProcRow> map = new Dictionary<string, ProcRow>(StringComparer.OrdinalIgnoreCase);
            Process[] procs = Process.GetProcesses();
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                try
                {
                    if (p.Id == selfPid) continue;
                    string name = p.ProcessName;
                    string ln = name.ToLowerInvariant();
                    if (protectSet.Contains(ln)) continue;
                    double ws = (double)p.WorkingSet64 / 1048576.0;
                    if (ws < 80.0) continue;
                    string title = "";
                    try { title = p.MainWindowTitle; } catch { title = ""; }
                    ProcRow row;
                    if (!map.TryGetValue(name, out row))
                    {
                        row = new ProcRow();
                        row.Name = name;
                        map[name] = row;
                    }
                    row.Ids.Add(p.Id);
                    row.WorkingSetSum += ws;
                    if (!string.IsNullOrEmpty(title)) row.HasWin = true;
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            foreach (ProcRow row in map.Values) row.Total = Math.Round(row.WorkingSetSum, 0);
            return map.Values.OrderByDescending(r => r.Total).Take(12).ToList();
        }

        private void RefreshList()
        {
            if (list == null || list.IsDisposed) return;
            data = CollectTargets();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                double sum = 0;
                for (int i = 0; i < data.Count; i++)
                {
                    ProcRow row = data[i];
                    string t = row.Name + "   " + row.Total.ToString("0", CultureInfo.CurrentCulture) + " MB";
                    if (row.Ids.Count > 1) t += "  x" + row.Ids.Count;
                    if (row.HasWin) t += "  [窗口]";
                    list.Items.Add(t);
                    sum += row.Total;
                }
                if (statL != null && !statL.IsDisposed)
                {
                    statL.Text = string.Format(CultureInfo.CurrentCulture, "列出可关闭的后台程序 {0} 项，合计约 {1:N0} MB", data.Count, sum);
                }
            }
            finally { list.EndUpdate(); }
        }

        private void BuildPanel()
        {
            if (panel != null && !panel.IsDisposed)
            {
                panel.Show();
                panel.Activate();
                RefreshList();
                return;
            }

            Form f = new Form();
            f.Text = "内存面板";
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.Manual;
            f.ShowInTaskbar = false;
            f.TopMost = true;
            f.MinimizeBox = false;
            f.MaximizeBox = false;
            f.BackColor = Color.FromArgb(255, 20, 27, 37);
            f.ForeColor = Color.White;
            f.ClientSize = new Size(350, 496);

            Label title = new Label();
            title.Text = "后台程序（可关闭）";
            title.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(255, 232, 240, 250);
            title.SetBounds(14, 12, 320, 24);
            f.Controls.Add(title);

            Label hint = new Label();
            hint.Text = "游戏、启动器、输入法、系统与驱动进程已自动排除，不会出现在列表。带[窗口]的有界面，关闭前想一下有没有没保存的东西。";
            hint.Font = new Font("Microsoft YaHei UI", 8f);
            hint.ForeColor = Color.FromArgb(255, 159, 179, 200);
            hint.SetBounds(14, 40, 322, 44);
            f.Controls.Add(hint);
            hintL = hint;

            CheckedListBox lb = new CheckedListBox();
            lb.CheckOnClick = true;
            lb.BackColor = Color.FromArgb(255, 28, 37, 50);
            lb.ForeColor = Color.White;
            lb.BorderStyle = BorderStyle.None;
            lb.IntegralHeight = false;
            lb.SetBounds(14, 90, 322, 234);
            f.Controls.Add(lb);
            list = lb;

            Label stat = new Label();
            stat.Text = "";
            stat.Font = new Font("Microsoft YaHei UI", 9f);
            stat.ForeColor = Color.FromArgb(255, 200, 214, 232);
            stat.SetBounds(14, 330, 322, 22);
            f.Controls.Add(stat);
            statL = stat;

            Button btnKill = new Button();
            btnKill.Text = "结束选中进程（需确认）";
            btnKill.FlatStyle = FlatStyle.Flat;
            btnKill.BackColor = Color.FromArgb(255, 255, 92, 92);
            btnKill.ForeColor = Color.White;
            btnKill.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            btnKill.SetBounds(14, 362, 214, 32);
            f.Controls.Add(btnKill);
            btnKill.Click += delegate { btnKill.Enabled = false; DoKill(); btnKill.Enabled = true; };

            Button btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.FlatStyle = FlatStyle.Flat;
            btnClose.BackColor = Color.FromArgb(255, 52, 64, 80);
            btnClose.ForeColor = Color.White;
            btnClose.Font = new Font("Microsoft YaHei UI", 9f);
            btnClose.SetBounds(236, 362, 100, 32);
            f.Controls.Add(btnClose);
            btnClose.Click += delegate { f.Hide(); };

            Button btnTrim2 = new Button();
            btnTrim2.Text = "整理闲置内存（不关程序）";
            btnTrim2.FlatStyle = FlatStyle.Flat;
            btnTrim2.BackColor = Color.FromArgb(255, 56, 224, 140);
            btnTrim2.ForeColor = Color.FromArgb(255, 10, 22, 16);
            btnTrim2.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            btnTrim2.SetBounds(14, 402, 322, 32);
            f.Controls.Add(btnTrim2);
            btnTrim2.Click += delegate { btnTrim2.Enabled = false; DoTrim(); btnTrim2.Enabled = true; };

            Label note = new Label();
            note.Text = "Windows 本身会自动调度内存，手动整理只是应急，效果是暂时的。";
            note.Font = new Font("Microsoft YaHei UI", 8f);
            note.ForeColor = Color.FromArgb(255, 120, 140, 165);
            note.SetBounds(14, 442, 322, 34);
            f.Controls.Add(note);

            f.Shown += delegate { RefreshList(); };
            f.FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (!exiting && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    f.Hide();
                }
            };

            Rectangle a = WorkArea();
            int px = a.Right - 350 - 20;
            int py = Top;
            if (py + 496 > a.Bottom) py = a.Bottom - 504;
            if (py < a.Top) py = a.Top + 8;
            f.Location = new Point(px, py);
            panel = f;
            f.Show();
        }

        private void DoKill()
        {
            if (list == null || list.IsDisposed) return;
            List<int> idx = new List<int>();
            foreach (int i in list.CheckedIndices) idx.Add(i);
            if (idx.Count == 0)
            {
                SetHint("先勾选要结束的程序。");
                return;
            }
            List<string> names = new List<string>();
            bool hasBrowser = false;
            for (int k = 0; k < idx.Count; k++)
            {
                int i = idx[k];
                if (i >= data.Count) continue;
                ProcRow row = data[i];
                names.Add(row.Name + " x" + row.Ids.Count);
                string ln = row.Name.ToLowerInvariant();
                if (ln == "chrome" || ln == "msedge" || ln == "firefox") hasBrowser = true;
            }
            if (names.Count == 0) return;
            string msg = "即将结束以下程序（无法保存其未保存内容）：" + Environment.NewLine + Environment.NewLine +
                string.Join(Environment.NewLine, names.Take(10).ToArray());
            if (hasBrowser) msg += Environment.NewLine + Environment.NewLine + "注意：其中包含浏览器，未保存的网页内容/表单会丢失。";
            msg += Environment.NewLine + Environment.NewLine + "确认结束吗？";
            DialogResult r = MessageBox.Show(msg, "确认结束进程",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes)
            {
                SetHint("已取消，未结束任何进程。");
                return;
            }

            double[] before = HudNative.Mem.Read();
            int killed = 0;
            for (int k = 0; k < idx.Count; k++)
            {
                int i = idx[k];
                if (i >= data.Count) continue;
                ProcRow row = data[i];
                for (int j = 0; j < row.Ids.Count; j++)
                {
                    int procId = row.Ids[j];
                    try
                    {
                        Process pr = Process.GetProcessById(procId);
                        try { pr.Kill(); } finally { try { pr.Dispose(); } catch { } }
                        killed++;
                    }
                    catch { }
                }
            }
            System.Threading.Thread.Sleep(900);
            double[] after = HudNative.Mem.Read();
            double rec = 0;
            if (before != null && after != null)
            {
                rec = ((before[1] - before[2]) - (after[1] - after[2])) * 1024.0;
                if (rec < 0) rec = 0;
            }
            RefreshList();
            UpdateData(true);
            SetHint(string.Format(CultureInfo.CurrentCulture, "已结束 {0} 个进程，物理内存实际多出租约 {1:N0} MB。", killed, rec));
        }
    }
}
