using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RogLanFixSetup
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool uninstall = args.Length > 0 && args[0].Equals("/uninstall", StringComparison.OrdinalIgnoreCase);
            bool install = args.Length > 0 && args[0].Equals("/install", StringComparison.OrdinalIgnoreCase);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallerForm(uninstall, install));
        }
    }

    internal sealed class InstallerForm : Form
    {
        private const string AppName = "RogLanFix";
        private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RogLanFix";
        private static readonly string TargetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RogLanFix");
        private static readonly string SelfPath = Assembly.GetExecutingAssembly().Location;
        private static readonly string Ver = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        private readonly bool autoUninstall;
        private readonly bool autoInstall;
        private TextBox logBox;
        private Button btnInstall;
        private Button btnUninstall;
        private Button btnExit;
        private Label status;
        private bool busy;

        public InstallerForm(bool uninstall, bool install)
        {
            autoUninstall = uninstall;
            autoInstall = install;
            Text = "RogLanFix 安装程序";
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(560, 380);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            Label title = new Label();
            title.Text = "RogLanFix 网口修复";
            title.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
            title.SetBounds(20, 16, 500, 30);
            Controls.Add(title);

            Label sub = new Label();
            sub.Text = "v" + Ver + " · 软件缓解工具 · 非硬件修复 · 安装到 " + TargetDir;
            sub.SetBounds(20, 48, 520, 20);
            Controls.Add(sub);

            logBox = new TextBox();
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.Font = new Font("Consolas", 8F);
            logBox.SetBounds(20, 78, 520, 230);
            Controls.Add(logBox);

            status = new Label();
            status.Text = "就绪";
            status.SetBounds(20, 316, 260, 20);
            Controls.Add(status);

            btnInstall = new Button();
            btnInstall.Text = "安装";
            btnInstall.SetBounds(300, 312, 75, 28);
            btnInstall.Click += delegate { BeginInstall(); };
            Controls.Add(btnInstall);

            btnUninstall = new Button();
            btnUninstall.Text = "卸载";
            btnUninstall.SetBounds(383, 312, 75, 28);
            btnUninstall.Click += delegate { BeginUninstall(); };
            Controls.Add(btnUninstall);

            btnExit = new Button();
            btnExit.Text = "退出";
            btnExit.SetBounds(466, 312, 75, 28);
            btnExit.Click += delegate { Close(); };
            Controls.Add(btnExit);

            Shown += delegate { if (autoUninstall) BeginUninstall(); else if (autoInstall) BeginInstall(); };
        }

        private void Log(string s)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), s); return; }
            logBox.AppendText(s + Environment.NewLine);
        }

        private void SetBusy(bool b)
        {
            if (InvokeRequired) { BeginInvoke(new Action<bool>(SetBusy), b); return; }
            busy = b;
            btnInstall.Enabled = !b;
            btnUninstall.Enabled = !b;
            btnExit.Enabled = !b;
            status.Text = b ? "处理中…" : "就绪";
        }

        private void BeginInstall()
        {
            if (busy) return;
            SetBusy(true);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { DoInstall(); }
                catch (Exception ex) { Log("错误: " + ex.Message); }
                finally { SetBusy(false); }
            });
        }

        private void BeginUninstall()
        {
            if (busy) return;
            SetBusy(true);
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                try { ok = DoUninstall(); }
                catch (Exception ex) { Log("错误: " + ex.Message); }
                finally
                {
                    SetBusy(false);
                    if (ok) { try { BeginInvoke(new Action(Close)); } catch { } }
                }
            });
        }

        private static bool IsAdmin()
        {
            return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        }

        private void DoInstall()
        {
            if (!IsAdmin()) { Log("需要管理员权限运行"); return; }
            Log("安装 " + AppName + " v" + Ver + " → " + TargetDir);
            StopExisting();
            Directory.CreateDirectory(TargetDir);

            string srcDir = Path.GetDirectoryName(SelfPath);
            string[] files = new string[] { "RogLanFix.exe", "RogLanFixCtl.exe", "RogLanFixTray.exe" };
            foreach (string f in files)
            {
                string dst = Path.Combine(TargetDir, f);
                if (ExtractResource(f, dst)) { Log("释放 " + f); continue; }
                string src = Path.Combine(srcDir, f);
                if (File.Exists(src) && !string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(src, dst, true);
                    Log("复制 " + f);
                }
                else Log("缺少 " + f);
            }
            string selfDst = Path.Combine(TargetDir, "RogLanFixSetup.exe");
            if (!string.Equals(SelfPath, selfDst, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(SelfPath, selfDst, true);
                Log("复制 RogLanFixSetup.exe");
            }

            string fix = Path.Combine(TargetDir, "RogLanFix.exe");
            Log("注册服务与托盘任务…");
            Log(RunProcess(fix, "--install", 120000).Trim());

            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "RogLanFix 控制台.lnk"),
                Path.Combine(TargetDir, "RogLanFixCtl.exe"), "", "RogLanFix 控制面板");
            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "卸载 RogLanFix.lnk"),
                selfDst, "/uninstall", "卸载 RogLanFix");
            Log("已创建开始菜单快捷方式");

            WriteUninstallEntry();
            Log("已写入“应用和功能”条目");
            Log("安装完成。");
        }

        private bool DoUninstall()
        {
            if (!IsAdmin()) { Log("需要管理员权限运行"); return false; }
            Log("卸载 " + AppName + " …");
            string fix = Path.Combine(TargetDir, "RogLanFix.exe");
            if (File.Exists(fix)) Log(RunProcess(fix, "--uninstall", 120000).Trim());
            StopExisting();

            try
            {
                File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "RogLanFix 控制台.lnk"));
                File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "卸载 RogLanFix.lnk"));
            }
            catch { }

            try { Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false); } catch { }

            Log("已删除服务、任务、快捷方式与安装信息");
            if (Directory.Exists(TargetDir))
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"" + TargetDir + "\"");
                    psi.CreateNoWindow = true;
                    psi.UseShellExecute = false;
                    Process.Start(psi);
                    Log("安装目录将在程序退出后删除");
                }
                catch (Exception ex) { Log("删除目录失败: " + ex.Message); }
            }
            Log("卸载完成。");
            return true;
        }

        private static bool ExtractResource(string name, string dst)
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                {
                    if (s == null) return false;
                    using (FileStream f = File.Create(dst)) { s.CopyTo(f); }
                    return true;
                }
            }
            catch { return false; }
        }

        private static void StopExisting()
        {
            try { RunProcess("sc.exe", "stop RogLanFixSvc", 30000); } catch { }
            string[] names = new string[] { "RogLanFixTray", "RogLanFixCtl" };
            foreach (string name in names)
            {
                try
                {
                    foreach (Process p in Process.GetProcessesByName(name))
                    {
                        try { p.Kill(); } catch { }
                    }
                }
                catch { }
            }
            Thread.Sleep(800);
        }

        private static string RunProcess(string exe, string args, int timeoutMs)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                using (Process p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return "超时"; }
                    string all = (o + e).Trim();
                    return all.Length > 0 ? all : ("exit " + p.ExitCode);
                }
            }
            catch (Exception ex) { return "失败: " + ex.Message; }
        }

        private static void CreateShortcut(string lnk, string target, string args, string desc)
        {
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            object sc = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            sc.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            sc.GetType().InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { args });
            sc.GetType().InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
            sc.GetType().InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { desc });
            sc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }

        private static void WriteUninstallEntry()
        {
            using (RegistryKey k = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "RogLanFix 网口修复");
                k.SetValue("DisplayVersion", Ver);
                k.SetValue("Publisher", "RogLanFix Project");
                k.SetValue("InstallLocation", TargetDir);
                k.SetValue("DisplayIcon", Path.Combine(TargetDir, "RogLanFix.exe"));
                k.SetValue("UninstallString", "\"" + Path.Combine(TargetDir, "RogLanFixSetup.exe") + "\" /uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }
    }
}
