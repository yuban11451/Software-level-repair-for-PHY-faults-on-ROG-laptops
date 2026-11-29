using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.Reflection;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace RogLanFixCtl
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    internal sealed class MainForm : Form
    {
        private const string ServiceName = "RogLanFixSvc";
        private const string LogDir = @"C:\ProgramData\RogLanFix\logs";
        private const string ReportDir = @"C:\ProgramData\RogLanFix\reports";

        private static readonly string ExeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        private static readonly string FixExe = Path.Combine(ExeDir, "RogLanFix.exe");

        private Label linkValue;
        private Label speedValue;
        private Label serviceValue;
        private Label modeValue;
        private Label note;
        private TextBox logBox;
        private Button btnL2;
        private Button btnFull;
        private Button btnDiag;
        private Button btnLogs;
        private Button btnStart;
        private Button btnStop;
        private CheckBox chkAutoStart;
        private Button btnUninstall;
        private bool updatingAuto;
        private System.Windows.Forms.Timer timer;
        private bool busy;
        private volatile bool refreshing;
        private RadioButton rbStandard;
        private RadioButton rbL2Only;
        private bool suppressMode;
        private const string ModeFile = @"C:\ProgramData\RogLanFix\mode.txt";
        private string lastLogTail = "";

        public MainForm()
        {
            Text = "ROG 网口控制台";
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(520, 660);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            Label title = new Label();
            title.Text = "ROG 网口控制台";
            title.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
            title.Location = new Point(16, 12);
            title.Size = new Size(300, 32);
            Controls.Add(title);

            Label sub = new Label();
            sub.Text = "L2 重协商 → L3 设备级复位 · 掉线或降速立即修复";
            sub.ForeColor = Color.Gray;
            sub.Location = new Point(18, 46);
            sub.Size = new Size(480, 22);
            Controls.Add(sub);

            GroupBox gb = new GroupBox();
            gb.Text = "状态";
            gb.Location = new Point(16, 74);
            gb.Size = new Size(488, 122);
            Controls.Add(gb);

            MakeCaption(gb, 14, 24, "链路");
            linkValue = MakeValue(gb, 86, 24, 380);
            MakeCaption(gb, 14, 50, "速率");
            speedValue = MakeValue(gb, 86, 50, 380);
            MakeCaption(gb, 14, 76, "服务");
            serviceValue = MakeValue(gb, 86, 76, 380);
            MakeCaption(gb, 14, 100, "模式");
            modeValue = MakeValue(gb, 86, 100, 380);

            GroupBox gm = new GroupBox();
            gm.Text = "修复方案";
            gm.Location = new Point(16, 204);
            gm.Size = new Size(488, 56);
            Controls.Add(gm);

            rbStandard = new RadioButton();
            rbStandard.Text = "L2 → L3（标准）";
            rbStandard.Location = new Point(12, 22);
            rbStandard.Size = new Size(160, 22);
            rbStandard.CheckedChanged += delegate { OnModeChanged(); };
            gm.Controls.Add(rbStandard);

            rbL2Only = new RadioButton();
            rbL2Only.Text = "L2 only（极速）";
            rbL2Only.Location = new Point(190, 22);
            rbL2Only.Size = new Size(160, 22);
            rbL2Only.CheckedChanged += delegate { OnModeChanged(); };
            gm.Controls.Add(rbL2Only);

            btnL2 = MakeButton("快速修复（L2）", 16, 270, 130, 34);
            btnL2.Click += delegate { RunOp("--fix-l2", "快速修复"); };
            btnFull = MakeButton("完整修复（L2+L3）", 156, 270, 150, 34);
            btnFull.Click += delegate { RunOp("--fix --force", "完整修复"); };

            btnDiag = MakeButton("诊断", 16, 312, 90, 32);
            btnDiag.Click += delegate { RunOp("--diagnose", "诊断"); };
            btnLogs = MakeButton("日志目录", 116, 312, 100, 32);
            btnLogs.Click += delegate { OpenFolder(LogDir); };
            btnStart = MakeButton("启动服务", 226, 312, 100, 32);
            btnStart.Click += delegate { ServiceAction(true); };
            btnStop = MakeButton("停止服务", 336, 312, 100, 32);
            btnStop.Click += delegate { ServiceAction(false); };

            chkAutoStart = new CheckBox();
            chkAutoStart.Text = "开机自启";
            chkAutoStart.Location = new Point(16, 356);
            chkAutoStart.Size = new Size(110, 22);
            chkAutoStart.CheckedChanged += delegate { ToggleAutoStart(); };
            Controls.Add(chkAutoStart);

            btnUninstall = MakeButton("卸载", 416, 352, 88, 32);
            btnUninstall.Click += delegate { ConfirmUninstall(); };

            GroupBox gl = new GroupBox();
            gl.Text = "最近日志";
            gl.Location = new Point(16, 392);
            gl.Size = new Size(488, 194);
            Controls.Add(gl);

            logBox = new TextBox();
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.Font = new Font("Consolas", 8F);
            logBox.BackColor = Color.White;
            logBox.Location = new Point(10, 22);
            logBox.Size = new Size(468, 162);
            gl.Controls.Add(logBox);

            note = new Label();
            note.Text = "就绪";
            note.ForeColor = Color.Gray;
            note.Location = new Point(16, 630);
            note.Size = new Size(488, 22);
            Controls.Add(note);

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 2000;
            timer.Tick += delegate { RefreshAll(); };
            timer.Start();
            Shown += delegate { RefreshAll(); };
        }

        private Label MakeCaption(Control parent, int x, int y, string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.Size = new Size(64, 20);
            l.ForeColor = Color.Gray;
            parent.Controls.Add(l);
            return l;
        }

        private Label MakeValue(Control parent, int x, int y, int w)
        {
            Label l = new Label();
            l.Location = new Point(x, y);
            l.Size = new Size(w, 20);
            parent.Controls.Add(l);
            return l;
        }

        private Button MakeButton(string text, int x, int y, int w, int h)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.FlatStyle = FlatStyle.System;
            Controls.Add(b);
            return b;
        }

        private void SetButtons(bool enabled)
        {
            btnL2.Enabled = enabled;
            btnFull.Enabled = enabled;
            btnDiag.Enabled = enabled;
            btnStart.Enabled = enabled;
            btnStop.Enabled = enabled;
            chkAutoStart.Enabled = enabled;
            btnUninstall.Enabled = enabled;
        }

        private void RefreshAll()
        {
            if (refreshing) return;
            refreshing = true;
            bool skipStatus = busy;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string state = null;
                string speed = "";
                if (!skipStatus)
                {
                    try { state = ReadLinkState(out speed); } catch { }
                }
                string logText = null;
                try { logText = ReadLogTail(); } catch { }
                string svc = GetServiceStatus();

                try
                {
                    if (IsDisposed) { refreshing = false; return; }
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (state != null) ApplyStatus(state, speed);
                        ApplyLog(logText);
                        ApplyService(svc);
                        refreshing = false;
                    });
                }
                catch { refreshing = false; }
            });
        }

        private void ApplyStatus(string state, string speed)
        {
            bool up = state == "up";
            linkValue.Text = up ? "已连接" : (state == "down" ? "断开" : "未知");
            linkValue.ForeColor = up ? Color.FromArgb(0, 128, 0) : Color.FromArgb(190, 30, 30);
            speedValue.Text = speed.Length > 0 ? speed : "-";
        }

        private static string ReadLinkState(out string speedText)
        {
            speedText = "";
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    string desc = ni.Description ?? "";
                    if (desc.IndexOf("Realtek", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (desc.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    long bps = ni.Speed;
                    if (bps >= 1000000000) speedText = (bps / 1000000000) + " Gbps";
                    else if (bps >= 1000000) speedText = (bps / 1000000) + " Mbps";
                    else if (bps > 0) speedText = bps + " bps";

                    return ni.OperationalStatus == OperationalStatus.Up ? "up" : "down";
                }
            }
            catch { }
            return null;
        }

        private void ApplyService(string svc)
        {
            serviceValue.Text = svc;
            serviceValue.ForeColor = svc == "运行中" ? Color.FromArgb(0, 128, 0) : Color.Gray;
            modeValue.Text = svc == "运行中" ? "看门狗自动" : "手动（服务未运行）";
            SyncModeRadios();
            bool? auto = GetServiceAutoStart();
            if (auto.HasValue)
            {
                updatingAuto = true;
                chkAutoStart.Checked = auto.Value;
                updatingAuto = false;
            }
        }

        private static bool? GetServiceAutoStart()
        {
            try
            {
                using (ServiceController sc = new ServiceController(ServiceName))
                    return sc.StartType == ServiceStartMode.Automatic;
            }
            catch { return null; }
        }

        private void ToggleAutoStart()
        {
            if (updatingAuto || busy) return;
            bool want = chkAutoStart.Checked;
            busy = true;
            SetButtons(false);
            note.ForeColor = Color.Gray;
            note.Text = want ? "正在启用开机自启…" : "正在关闭开机自启…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string msg;
                try
                {
                    if (want)
                    {
                        if (GetServiceStatus() == "未安装") msg = RunCapture(FixExe, "--install", 120000).Trim();
                        else
                        {
                            RunCapture("sc.exe", "config " + ServiceName + " start= auto", 15000);
                            msg = "已设为开机自动启动";
                        }
                        RunCapture("schtasks.exe", "/Change /TN RogLanFixTray /ENABLE", 15000);
                    }
                    else
                    {
                        RunCapture("sc.exe", "config " + ServiceName + " start= demand", 15000);
                        RunCapture("schtasks.exe", "/Change /TN RogLanFixTray /DISABLE", 15000);
                        msg = "已关闭开机自启";
                    }
                }
                catch (Exception ex) { msg = ex.Message; }
                BeginInvoke((MethodInvoker)delegate
                {
                    busy = false;
                    SetButtons(true);
                    note.Text = msg;
                    RefreshAll();
                });
            });
        }

        private void ConfirmUninstall()
        {
            if (MessageBox.Show(this, "卸载 RogLanFix？\n\n将删除服务、计划任务与开始菜单快捷方式；日志保留在 " + LogDir + "。",
                "卸载", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try
            {
                string setup = Path.Combine(ExeDir, "RogLanFixSetup.exe");
                if (File.Exists(setup)) Process.Start(setup, "/uninstall");
                else Process.Start(FixExe, "--uninstall");
                note.Text = "已启动卸载";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "卸载失败: " + ex.Message, "卸载", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static string GetServiceStatus()
        {
            try
            {
                using (ServiceController sc = new ServiceController(ServiceName))
                    return sc.Status == ServiceControllerStatus.Running ? "运行中" : sc.Status.ToString();
            }
            catch { return "未安装"; }
        }

        private static string ReadLogTail()
        {
            if (!Directory.Exists(LogDir)) return "";
            string[] files = Directory.GetFiles(LogDir, "fix-*.log");
            if (files.Length == 0) return "";
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            string latest = files[files.Length - 1];

            string text;
            using (FileStream fs = new FileStream(latest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
            {
                text = sr.ReadToEnd();
            }
            if (text.Length > 4000) text = text.Substring(text.Length - 4000);
            return text;
        }

        private void ApplyLog(string text)
        {
            if (text == null || text == lastLogTail) return;
            lastLogTail = text;
            logBox.Text = text;
            logBox.SelectionStart = logBox.TextLength;
            logBox.SelectionLength = 0;
            logBox.ScrollToCaret();
        }

        private void SyncModeRadios()
        {
            if (rbStandard == null || rbL2Only == null) return;
            try
            {
                string v = File.Exists(ModeFile) ? File.ReadAllText(ModeFile).Trim().ToLowerInvariant() : "";
                suppressMode = true;
                if (v == "l2") rbL2Only.Checked = true;
                else rbStandard.Checked = true;
            }
            catch { }
            finally { suppressMode = false; }
        }

        private void OnModeChanged()
        {
            if (suppressMode) return;
            try
            {
                Directory.CreateDirectory(@"C:\ProgramData\RogLanFix");
                File.WriteAllText(ModeFile, rbL2Only.Checked ? "l2" : "l2l3");
                note.ForeColor = Color.Gray;
                note.Text = "修复方案已切换：" + (rbL2Only.Checked ? "L2 only（极速）" : "L2 → L3（标准）");
                RefreshAll();
            }
            catch (Exception ex) { note.Text = "切换失败：" + ex.Message; }
        }

        private void RunOp(string args, string label)
        {
            if (busy) return;
            busy = true;
            SetButtons(false);
            note.ForeColor = Color.Gray;
            note.Text = label + " 执行中…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string result;
                try { result = RunCapture(FixExe, args, 300000); }
                catch (Exception ex) { result = ex.Message; }

                string summary = "完成";
                if (result.IndexOf("已有修复在进行", StringComparison.Ordinal) >= 0) summary = "已有修复在进行";
                else if (result.IndexOf("成功", StringComparison.Ordinal) >= 0) summary = "成功";
                else if (result.IndexOf("失败", StringComparison.Ordinal) >= 0) summary = "失败";
                else if (result.IndexOf("超时", StringComparison.Ordinal) >= 0) summary = "超时";

                BeginInvoke((MethodInvoker)delegate
                {
                    busy = false;
                    SetButtons(true);
                    note.Text = label + "：" + summary;
                    note.ForeColor = summary == "成功" ? Color.FromArgb(0, 128, 0)
                        : (summary == "已有修复在进行" ? Color.Gray : Color.FromArgb(190, 30, 30));
                    RefreshAll();
                });
            });
        }

        private void ServiceAction(bool start)
        {
            if (busy) return;
            busy = true;
            SetButtons(false);
            note.ForeColor = Color.Gray;
            note.Text = start ? "正在启动服务…" : "正在停止服务…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string msg;
                try
                {
                    using (ServiceController sc = new ServiceController(ServiceName))
                    {
                        if (start)
                        {
                            sc.Start();
                            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
                        }
                        else
                        {
                            sc.Stop();
                            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                        }
                    }
                    msg = start ? "服务已启动" : "服务已停止";
                }
                catch (Exception ex) { msg = "服务操作失败：" + ex.Message; }

                BeginInvoke((MethodInvoker)delegate
                {
                    busy = false;
                    SetButtons(true);
                    note.Text = msg;
                    RefreshAll();
                });
            });
        }

        private void OpenFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                Process.Start("explorer.exe", path);
            }
            catch (Exception ex) { note.Text = "打开目录失败：" + ex.Message; }
        }

        private static string RunCapture(string exe, string args, int timeoutMs)
        {
            if (!File.Exists(exe)) return "缺少 RogLanFix.exe";
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.Default;
            psi.StandardErrorEncoding = Encoding.Default;

            StringBuilder o = new StringBuilder();
            StringBuilder e = new StringBuilder();
            using (Process p = new Process())
            {
                p.StartInfo = psi;
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (ev.Data != null) { lock (o) { o.AppendLine(ev.Data); } }
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (ev.Data != null) { lock (e) { e.AppendLine(ev.Data); } }
                };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(2000); } catch { }
                    lock (o) { o.AppendLine("(超时)"); }
                }
                string outp, err;
                lock (o) { outp = o.ToString(); }
                lock (e) { err = e.ToString(); }
                return outp + err;
            }
        }
    }
}
