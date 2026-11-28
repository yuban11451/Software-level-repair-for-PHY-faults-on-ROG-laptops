using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace RogLanFixTray
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayContext());
        }
    }

    internal sealed class TrayContext : ApplicationContext
    {
        private readonly NotifyIcon icon;
        private readonly ToolStripMenuItem statusItem;
        private readonly ToolStripMenuItem fixItem;
        private readonly System.Windows.Forms.Timer timer;
        private bool busy;
        private bool linkUp;
        private int autoAttempts;
        private DateTime lastAuto = DateTime.MinValue;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        public TrayContext()
        {
            statusItem = new ToolStripMenuItem("状态：检测中…") { Enabled = false };
            fixItem = new ToolStripMenuItem("修复网口");
            fixItem.Click += delegate { RunFix(); };

            ToolStripMenuItem panelItem = new ToolStripMenuItem("打开控制面板");
            panelItem.Click += delegate
            {
                try
                {
                    IntPtr h = FindWindow(null, "ROG 网口控制台");
                    if (h != IntPtr.Zero)
                    {
                        ShowWindow(h, 9);
                        SetForegroundWindow(h);
                    }
                    else
                    {
                        Process.Start(ExePath("RogLanFixCtl.exe"));
                    }
                }
                catch { }
            };

            ToolStripMenuItem logItem = new ToolStripMenuItem("打开日志目录");
            logItem.Click += delegate
            {
                Directory.CreateDirectory(@"C:\ProgramData\RogLanFix\logs");
                Process.Start("explorer.exe", @"C:\ProgramData\RogLanFix\logs");
            };

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { ExitThread(); };

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add(statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(fixItem);
            menu.Items.Add(panelItem);
            menu.Items.Add(logItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            icon = new NotifyIcon();
            icon.Icon = SystemIcons.Application;
            icon.Text = "RogLanFix";
            icon.ContextMenuStrip = menu;
            icon.Visible = true;
            icon.DoubleClick += delegate { RunFix(); };

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 10000;
            timer.Tick += delegate { UpdateStatus(); AutoCheck(); };
            timer.Start();
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            try
            {
                string state = File.Exists(ExePath("RogLanFix.exe"))
                    ? RunCapture(ExePath("RogLanFix.exe"), "--status", 8000).Trim()
                    : "";
                bool up = state.Contains("LINK_UP");
                linkUp = up;
                statusItem.Text = up ? "状态：链路正常" : "状态：网口断开";
                icon.Text = up ? "RogLanFix：链路正常" : "RogLanFix：网口断开（双击修复）";
            }
            catch
            {
                statusItem.Text = "状态：未知";
            }
        }

        private static bool ServiceRunning()
        {
            try
            {
                using (System.ServiceProcess.ServiceController sc = new System.ServiceProcess.ServiceController("RogLanFixSvc"))
                    return sc.Status == System.ServiceProcess.ServiceControllerStatus.Running;
            }
            catch { return false; }
        }

        private void AutoCheck()
        {
            if (ServiceRunning()) return;
            if (linkUp) { autoAttempts = 0; return; }
            if (busy) return;
            if ((DateTime.UtcNow - lastAuto).TotalMinutes < 5) return;
            lastAuto = DateTime.UtcNow;
            autoAttempts++;
            busy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string result = "";
                string args = autoAttempts >= 2 ? "--fix" : "--fix-l2";
                try { result = RunCapture(ExePath("RogLanFix.exe"), args, 240000); }
                catch (Exception ex) { result = ex.Message; }
                busy = false;
                bool success = result.Contains("成功");
                bool attempted = success || result.Contains("失败") || result.Contains("超时");
                if (success)
                {
                    autoAttempts = 0;
                    icon.ShowBalloonTip(4000, "RogLanFix", "自动修复成功", ToolTipIcon.Info);
                }
                else if (!attempted)
                {
                    // no-op (link already up / adapter disabled): do not consume retries
                    autoAttempts = Math.Max(0, autoAttempts - 1);
                    lastAuto = DateTime.MinValue;
                }
                UpdateStatus();
            });
        }

        private void RunFix()
        {
            if (busy) return;
            autoAttempts = 0;
            lastAuto = DateTime.UtcNow;
            busy = true;
            fixItem.Enabled = false;
            fixItem.Text = "修复中…";
            icon.ShowBalloonTip(3000, "RogLanFix", "正在执行修复阶梯…", ToolTipIcon.Info);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string result;
                try
                {
                    result = RunCapture(ExePath("RogLanFix.exe"), "--fix", 240000);
                }
                catch (Exception ex) { result = "失败: " + ex.Message; }
                busy = false;
                fixItem.Text = "修复网口";
                fixItem.Enabled = true;
                UpdateStatus();
                string msg = result.Contains("成功") ? "修复成功" : "修复失败，请拔电源适配器后关机再开机";
                icon.ShowBalloonTip(5000, "RogLanFix", msg, result.Contains("成功") ? ToolTipIcon.Info : ToolTipIcon.Warning);
            });
        }

        private static string ExePath(string name)
        {
            string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            return Path.Combine(dir, name);
        }

        private static string RunCapture(string exe, string args, int timeoutMs)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = System.Text.Encoding.Default;
            psi.StandardErrorEncoding = System.Text.Encoding.Default;
            using (Process p = Process.Start(psi))
            {
                string outp = p.StandardOutput.ReadToEnd();
                string err = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } }
                return (outp + err);
            }
        }
    }
}
