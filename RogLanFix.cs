using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text;
using System.ServiceProcess;
using System.Threading;

namespace RogLanFix
{
    internal static class Program
    {
        private const string Root = @"C:\ProgramData\RogLanFix";
        private static readonly string LogDir = Path.Combine(Root, "logs");
        private static readonly string ReportDir = Path.Combine(Root, "reports");

        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
            bool fix = false, fixL2 = false, diagnose = false, install = false, uninstall = false, restore = false, force = false, watch = false, status = false, serviceMode = false;
            int budget = 120;

            foreach (string a in args)
            {
                switch (a.ToLowerInvariant())
                {
                    case "--fix": fix = true; break;
                    case "--fix-l2": fixL2 = true; break;
                    case "--diagnose": diagnose = true; break;
                    case "--install": install = true; break;
                    case "--uninstall": uninstall = true; break;
                    case "--restore": restore = true; break;
                    case "--force": force = true; break;
                    case "--assume-cable": force = true; break;
                    case "--watch": watch = true; break;
                    case "--status": status = true; break;
                    case "--service": serviceMode = true; break;
                    case "--help":
                    case "-h":
                    case "/?":
                        Usage();
                        return 0;
                }
            }

            if (args.Length == 0) { Usage(); return 0; }

            if (serviceMode)
            {
                ServiceBase.Run(new RogLanFixService());
                return 0;
            }

            if (status)
            {
                Nic n = GetNic();
                if (n == null) { Console.WriteLine("NO_ADAPTER"); return 2; }
                Console.WriteLine(n.LinkUp ? "LINK_UP " + n.SpeedText : "LINK_DOWN " + n.SpeedText);
                return 0;
            }

            if (!IsAdmin())
            {
                Console.WriteLine("ERROR: 需要管理员权限（右键以管理员身份运行）");
                return 2;
            }

            PurgeOldLogs();

            try
            {
                if (diagnose) return Diagnose();
                if (install) return Install();
                if (uninstall) return Uninstall();
                if (restore) return Restore();
                if (fix || fixL2)
                {
                    using (Mutex repairLock = new Mutex(false, @"Global\RogLanFixRepair"))
                    {
                        if (!repairLock.WaitOne(0))
                        {
                            Console.WriteLine("已有修复在进行，跳过");
                            Log("another repair is running; skip");
                            return 0;
                        }
                        try
                        {
                            return fix ? Fix(force, budget) : FixL2();
                        }
                        finally { repairLock.ReleaseMutex(); }
                    }
                }
                if (watch) return Watch(force);
            }
            catch (Exception ex)
            {
                Log("ERROR " + ex.Message);
                Console.WriteLine("ERROR: " + ex.Message);
                return 2;
            }
            return 0;
        }

        private static void Usage()
        {
            Console.WriteLine("RogLanFix v1.2.3  (ROG 网口故障软件缓解，非硬件修复)");
            Console.WriteLine();
            Console.WriteLine("  --fix              检测并执行修复阶梯（链路正常时不做任何事）");
            Console.WriteLine("  --fix --force      链路正常也执行（会短暂断网，用于验证）");
            Console.WriteLine("  --diagnose         采集诊断快照到 " + ReportDir);
            Console.WriteLine("  --install          注册开机/登录计划任务");
            Console.WriteLine("  --uninstall        删除计划任务");
            Console.WriteLine("  --restore          回滚本工具做过的修改");
            Console.WriteLine("  --watch            常驻监控（需 --assume-cable 声明网线已插）");
            Console.WriteLine();
            Console.WriteLine("日志：" + LogDir);
        }

        // ---------------- fix ladder ----------------

        internal static int Fix(bool force, int budgetSeconds)
        {
            Nic nic = GetNic();
            if (nic == null) { Console.WriteLine("ERROR: 未找到目标网卡"); return 2; }

            Console.WriteLine("网卡   : " + nic.Description);
            Console.WriteLine("状态   : " + nic.StatusText + " / " + nic.SpeedText);
            Log("start nic=" + nic.Description + " " + nic.StatusText + " " + nic.SpeedText);

            if (!nic.Enabled)
            {
                Console.WriteLine("网卡被用户禁用；按用户意图不自动启用");
                Log("nic is administratively disabled; do not touch");
                return 0;
            }

            if (nic.LinkUp && !force)
            {
                Console.WriteLine("链路正常，无需修复（--force 可强制验证）");
                EnsureLease(nic);
                return 0;
            }

            RestoreAuto(nic);

            DateTime deadline = DateTime.Now.AddSeconds(budgetSeconds);
            bool ok = false;
            string step = "";
            if (StepL2(nic)) { ok = true; step = "L2"; }
            else if (L2OnlyMode()) { Log("L2 only mode: L3/L1 skipped"); }
            else if (DateTime.Now < deadline && StepL3(nic)) { ok = true; step = "L3"; }
            else if (DateTime.Now < deadline && StepL1(nic)) { ok = true; step = "L1"; }
            else if (DateTime.Now >= deadline) { Log("budget exceeded " + budgetSeconds + "s"); Console.WriteLine("超时   : 已用尽 " + budgetSeconds + "s 预算"); }

            RestoreAuto(nic);
            EnsureService("WlanSvc");
            EnsureService("NlaSvc");
            if (ok) EnsureLease(nic);
            RestoreWifiRadio();

            if (ok)
            {
                Log("result SUCCESS " + step);
                Console.WriteLine("结果   : " + step + " 成功");
                return 0;
            }

            Log("result FAIL all steps");
            Console.WriteLine("结果   : 全部失败。请拔掉电源适配器后关机再开机，或拔插网线。");
            return 1;
        }

        private static bool StepL2(Nic nic)
        {
            Console.WriteLine("L2 强制重协商 ...");
            Login("L2 start");
            try
            {
                // force 100Mbps Full, then back to Auto; each write restarts the adapter
                string script =
                    "$ErrorActionPreference='Stop';" +
                    "$n = Get-NetAdapter -Name " + PsQuote(nic.Alias) + ";" +
                    "Set-NetAdapterAdvancedProperty -Name $n.Name -RegistryKeyword '*SpeedDuplex' -RegistryValue 4;" +
                    "Start-Sleep -Milliseconds 300;" +
                    "Set-NetAdapterAdvancedProperty -Name $n.Name -RegistryKeyword '*SpeedDuplex' -RegistryValue 0;";
                string outp = RunPs(script, 45);
                if (!string.IsNullOrEmpty(outp)) Log("L2 ps: " + OneLine(outp));
            }
            catch (Exception ex)
            {
                Log("L2 exception: " + ex.Message);
            }
            bool ok = WaitLink(8);
            if (ok)
            {
                try
                {
                    Nic now = GetNic();
                    if (now != null && now.LinkUp && now.Speed > 0 && now.Speed < 1000000000L)
                    {
                        Log("L2 speed " + now.Speed + " bps, re-applying Auto");
                        RunPs(
                            "$n = Get-NetAdapter -Name " + PsQuote(nic.Alias) + ";" +
                            "Set-NetAdapterAdvancedProperty -Name $n.Name -RegistryKeyword '*SpeedDuplex' -RegistryValue 0;",
                            20);
                        ok = WaitLink(5);
                    }
                }
                catch (Exception ex) { Log("L2 speed check: " + ex.Message); }
            }
            Login("L2 " + (ok ? "SUCCESS" : "FAIL"));
            return ok;
        }

        private static bool StepL3(Nic nic)
        {
            Console.WriteLine("L3 NDIS 复位 ...");
            Login("L3 start");
            try
            {
                string d = Run("pnputil.exe", "/disable-device \"" + nic.PnpId + "\"", 30);
                Thread.Sleep(2000);
                string e = Run("pnputil.exe", "/enable-device \"" + nic.PnpId + "\"", 30);
                Log("L3 out: " + OneLine(d) + " | " + OneLine(e));
            }
            catch (Exception ex)
            {
                Log("L3 exception: " + ex.Message);
            }
            bool ok = WaitLink(8);
            Login("L3 " + (ok ? "SUCCESS" : "FAIL"));
            return ok;
        }

        private static bool StepL1(Nic nic)
        {
            Console.WriteLine("L1 设备重启 ...");
            Login("L1 start");
            try
            {
                Run("pnputil.exe", "/restart-device \"" + nic.PnpId + "\"", 60);
            }
            catch (Exception ex)
            {
                Log("L1 exception: " + ex.Message);
            }
            bool ok = WaitLink(10);
            Login("L1 " + (ok ? "SUCCESS" : "FAIL"));
            return ok;
        }

        private static void DisableEnable(int index)
        {
            using (ManagementObject mo = FindAdapterObject(index))
            {
                if (mo == null) throw new Exception("adapter not found");
                mo.InvokeMethod("Disable", null);
            }
            Thread.Sleep(2000);
            using (ManagementObject mo = FindAdapterObject(index))
            {
                if (mo == null) throw new Exception("adapter not found after disable");
                mo.InvokeMethod("Enable", null);
            }
        }

        private static void EnsureService(string name)
        {
            try
            {
                using (System.ServiceProcess.ServiceController sc = new System.ServiceProcess.ServiceController(name))
                {
                    if (sc.Status != System.ServiceProcess.ServiceControllerStatus.Running)
                    {
                        sc.Start();
                        sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
                        Log("service " + name + " started");
                        Console.WriteLine("服务   : " + name + " 已启动");
                    }
                }
            }
            catch (Exception ex) { Log("service " + name + " start failed: " + ex.Message); }
        }

        internal static int FixL2()
        {
            Nic nic = GetNic();
            if (nic == null) { Console.WriteLine("ERROR: 未找到目标网卡"); return 2; }
            if (!nic.Enabled) { Console.WriteLine("网卡被用户禁用；不动作"); return 0; }
            Console.WriteLine("网卡   : " + nic.Description);
            Console.WriteLine("状态   : " + nic.StatusText + " / " + nic.SpeedText);
            if (nic.LinkUp) { Console.WriteLine("链路正常，无需修复"); return 0; }

            RestoreAuto(nic);
            bool ok = StepL2(nic);
            RestoreAuto(nic);
            if (ok)
            {
                EnsureLease(nic);
                Console.WriteLine("结果   : L2 成功");
                return 0;
            }
            Console.WriteLine("结果   : L2 失败");
            return 1;
        }

        internal static string ModeValue()
        {
            try
            {
                string p = @"C:\ProgramData\RogLanFix\mode.txt";
                if (File.Exists(p))
                {
                    string v = File.ReadAllText(p).Trim().ToLowerInvariant();
                    if (v == "l2") return "l2";
                }
            }
            catch { }
            return "l2l3";
        }

        internal static bool L2OnlyMode()
        {
            return ModeValue() == "l2";
        }

        internal static int FixWatchdog(out bool l2Failed)
        {
            l2Failed = false;
            Nic nic = GetNic();
            if (nic == null) { Log("watchdog: no adapter"); return 2; }
            if (!nic.Enabled) { Log("watchdog: adapter disabled; skip"); return 0; }
            if (L2OnlyMode())
            {
                bool l2only = StepL2(nic);
                l2Failed = !l2only;
                if (l2only)
                {
                    EnsureLease(nic);
                    Log("watchdog: recovered (L2 only)");
                    return 0;
                }
                Log("watchdog: L2 only failed");
                return 1;
            }

            bool restored = RestoreAuto(nic);
            if (restored && WaitLink(4))
            {
                Nic after = GetNic();
                if (after != null && after.LinkUp && after.Speed >= 900000000L)
                {
                    EnsureLease(nic);
                    Log("watchdog: recovered via Auto restore");
                    return 0;
                }
            }
            RestoreAuto(nic);
            bool l2 = StepL2(nic);
            l2Failed = !l2;
            bool ok;
            if (l2) ok = true;
            else
            {
                Log("watchdog: L2 failed, escalating to L3");
                ok = StepL3(nic);
            }
            RestoreAuto(nic);
            if (ok)
            {
                EnsureLease(nic);
                Log("watchdog: recovered");
                return 0;
            }
            Log("watchdog: L2 and L3 both failed");
            return 1;
        }

        private static void EnsureLease(Nic nic)
        {
            try
            {
                string ip = FirstIpv4(nic.Index);
                if (ip.Length > 0 && !ip.StartsWith("169.254")) return;
                Log("no usable ipv4 (" + ip + "), renewing");
                Console.WriteLine("DHCP   : 无有效地址，尝试续租 ...");
                Run("ipconfig.exe", "/renew \"" + nic.Alias + "\"", 25000);
                Thread.Sleep(1200);
                string after = FirstIpv4(nic.Index);
                Log("lease after renew: " + after);
                Console.WriteLine("DHCP   : " + (after.Length > 0 ? after : "未拿到地址"));
            }
            catch (Exception ex) { Log("lease check failed: " + ex.Message); }
        }

        private static string FirstIpv4(int index)
        {
            try
            {
                using (ManagementObjectSearcher s2 = new ManagementObjectSearcher(
                    "SELECT IPAddress FROM Win32_NetworkAdapterConfiguration WHERE Index=" + index))
                {
                    foreach (ManagementObject o in s2.Get())
                    {
                        string[] ips = o["IPAddress"] as string[];
                        if (ips != null)
                            foreach (string ip in ips)
                                if (ip.IndexOf(':') < 0) return ip;
                    }
                }
            }
            catch { }
            return "";
        }

        internal static void RestoreWifi()
        {
            try { EnsureService("WlanSvc"); } catch (Exception ex) { Log("wifi restore: " + ex.Message); }
            try { RestoreWifiRadio(); } catch (Exception ex) { Log("wifi restore: " + ex.Message); }
        }

        private static void RestoreWifiRadio()
        {
            try
            {
                string script = @"$ErrorActionPreference='SilentlyContinue';
Add-Type -AssemblyName System.Runtime.WindowsRuntime;
$null = [Windows.Devices.Radios.Radio, Windows.Devices.Radios, ContentType=WindowsRuntime];
$m = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0];
$t = $m.MakeGenericMethod([System.Collections.Generic.IReadOnlyList[Windows.Devices.Radios.Radio]]).Invoke($null, @([Windows.Devices.Radios.Radio]::GetRadiosAsync()));
$null = $t.Wait(-1);
$w = $t.Result | Where-Object { [string]$_.Kind -eq 'WiFi' } | Select-Object -First 1;
if ($w -and [string]$w.State -eq 'Off') {
  $t2 = $m.MakeGenericMethod([Windows.Devices.Radios.RadioAccessStatus]).Invoke($null, @($w.SetStateAsync([Windows.Devices.Radios.RadioState]::On)));
  $null = $t2.Wait(-1);
  'radio-restored:' + $t2.Result
}";
                string outp = RunPs(script, 30000);
                if (outp.Trim().Length > 0) { Log("wifi-radio: " + OneLine(outp)); Console.WriteLine("Wi-Fi  : 无线电已恢复"); }
            }
            catch (Exception ex) { Log("wifi-radio failed: " + ex.Message); }
        }

        private static bool WaitLink(int seconds)
        {
            for (int i = 0; i < seconds * 2; i++)
            {
                Thread.Sleep(500);
                Nic n = GetNic();
                if (n != null && n.LinkUp) return true;
            }
            return false;
        }

        private static string PsQuote(string value)
        {
            if (value == null) return "''";
            return "'" + value.Replace("'", "''") + "'";
        }

        private static bool RestoreAuto(Nic nic)
        {
            try
            {
                string outp = RunPs(
                    "$n = Get-NetAdapter -Name " + PsQuote(nic.Alias) + ";" +
                    "$p = Get-NetAdapterAdvancedProperty -Name $n.Name -RegistryKeyword '*SpeedDuplex' -ErrorAction SilentlyContinue;" +
                    "if ($p -and ($p.RegistryValue -join '') -ne '0') { Set-NetAdapterAdvancedProperty -Name $n.Name -RegistryKeyword '*SpeedDuplex' -RegistryValue 0; 'restored' }",
                    30);
                if (outp.Trim().Length > 0) { Log("restore-auto: " + OneLine(outp)); Console.WriteLine("已还原 *SpeedDuplex=Auto"); return true; }
            }
            catch (Exception ex) { Log("restore-auto exception: " + ex.Message); }
            return false;
        }

        // ---------------- diagnose ----------------

        private static int Diagnose()
        {
            Directory.CreateDirectory(ReportDir);
            string path = Path.Combine(ReportDir, "diagnose-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("RogLanFix diagnose " + DateTime.Now.ToString("s"));
            sb.AppendLine();
            Nic n = GetNic();
            if (n == null) sb.AppendLine("NIC: not found");
            else
            {
                sb.AppendLine("NIC        : " + n.Description);
                sb.AppendLine("Instance   : " + n.PnpId);
                sb.AppendLine("Status     : " + n.StatusText + "  speed=" + n.SpeedText);
                sb.AppendLine("Driver     : " + DriverVersion(n.PnpId));
            }
            sb.AppendLine("OS         : " + OsText());
            sb.AppendLine("Hiberboot  : " + Hiberboot());
            sb.AppendLine("WlanSvc    : " + ServiceState("WlanSvc"));
            sb.AppendLine("NlaSvc     : " + ServiceState("NlaSvc"));
            sb.AppendLine("BootType   : " + LastBootType());
            sb.AppendLine("Shutdown   : " + LastShutdownAction());
            sb.AppendLine("PCIe parent: " + PcieParent());
            sb.AppendLine("USB devices: " + UsbDeviceCount());
            sb.AppendLine("LastShutdown: " + LastShutdownKind());
            sb.AppendLine();
            sb.AppendLine("Stale IPv4 : " + StaleIpv4());
            sb.AppendLine("Default routes:");
            foreach (string r in DefaultRoutes()) sb.AppendLine("  " + r);
            sb.AppendLine();
            sb.AppendLine("Recent power events:");
            foreach (string e in RecentPowerEvents()) sb.AppendLine("  " + e);

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            Console.WriteLine("报告已写入: " + path);
            Console.WriteLine(sb.ToString());
            return 0;
        }

        // ---------------- install / uninstall / restore ----------------

        private static int Install()
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;

            // migrate away from the old scheduled task
            Run("schtasks.exe", "/Delete /TN \"RogLanFix\" /F", 30);

            Run("sc.exe", "stop RogLanFixSvc", 30);
            Run("sc.exe", "delete RogLanFixSvc", 30);
            Thread.Sleep(1000);

            string ps = "New-Service -Name RogLanFixSvc -BinaryPathName '\"" + exe + "\" --service' " +
                        "-StartupType Automatic -DisplayName 'RogLanFix Service' " +
                        "-Description 'ROG LAN fault software mitigation (auto repair)'";
            string outp = RunPs(ps, 60000);
            if (outp.Trim().Length > 0) Console.WriteLine(outp.Trim());
            Console.WriteLine("已安装服务 RogLanFixSvc（自动启动，SCM 拉起）");

            Run("sc.exe", "start RogLanFixSvc", 60);
            Thread.Sleep(1500);
            Console.WriteLine("服务状态: " + ServiceState("RogLanFixSvc"));

            string tray = Path.Combine(Path.GetDirectoryName(exe), "RogLanFixTray.exe");
            if (File.Exists(tray))
            {
                CreateTask("RogLanFixTray", TrayTaskXml(tray));
                Console.WriteLine("已注册托盘程序 RogLanFixTray（登录时启动，最高权限）");
            }
            else
            {
                Console.WriteLine("未找到 RogLanFixTray.exe，跳过托盘注册");
            }
            return 0;
        }

        private static int Uninstall()
        {
            Console.WriteLine(Run("sc.exe", "stop RogLanFixSvc", 30).Trim());
            Console.WriteLine(Run("sc.exe", "delete RogLanFixSvc", 30).Trim());
            Console.WriteLine(Run("schtasks.exe", "/Delete /TN \"RogLanFixTray\" /F", 30).Trim());
            Console.WriteLine(Run("schtasks.exe", "/Delete /TN \"RogLanFix\" /F", 30).Trim());
            return 0;
        }

        private static void CreateTask(string name, string xml)
        {
            string tmp = Path.Combine(Path.GetTempPath(), name + "-task.xml");
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            string outp = Run("schtasks.exe", "/Create /TN \"" + name + "\" /XML \"" + tmp + "\" /F", 60);
            File.Delete(tmp);
            Console.WriteLine(outp.Trim());
        }

        private static string TrayTaskXml(string trayExe)
        {
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" +
                "<Task version=\"1.3\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n" +
                "  <RegistrationInfo><Description>RogLanFix tray</Description></RegistrationInfo>\n" +
                "  <Triggers><LogonTrigger><Delay>PT10S</Delay></LogonTrigger></Triggers>\n" +
                "  <Principals><Principal id=\"Author\"><UserId>" + Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\n" +
                "  <Settings>\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\n" +
                "  </Settings>\n" +
                "  <Actions Context=\"Author\"><Exec><Command>\"" + Escape(trayExe) + "\"</Command></Exec></Actions>\n" +
                "</Task>\n";
        }

        private static int Restore()
        {
            Uninstall();
            Nic n = GetNic();
            if (n != null) RestoreAuto(n);
            Console.WriteLine("已回滚：计划任务删除、*SpeedDuplex 确保为 Auto");
            return 0;
        }

        private static string TaskXml(string exe)
        {
            string args = "--fix";
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" +
                "<Task version=\"1.3\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n" +
                "  <RegistrationInfo><Description>RogLanFix auto repair</Description></RegistrationInfo>\n" +
                "  <Triggers>\n" +
                "    <BootTrigger><Delay>PT20S</Delay></BootTrigger>\n" +
                "    <LogonTrigger><Delay>PT20S</Delay></LogonTrigger>\n" +
                "  </Triggers>\n" +
                "  <Principals><Principal id=\"Author\"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\n" +
                "  <Settings>\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\n" +
                "    <StartWhenAvailable>true</StartWhenAvailable>\n" +
                "    <ExecutionTimeLimit>PT5M</ExecutionTimeLimit>\n" +
                "  </Settings>\n" +
                "  <Actions Context=\"Author\"><Exec><Command>\"" + Escape(exe) + "\"</Command><Arguments>" + args + "</Arguments></Exec></Actions>\n" +
                "</Task>\n";
        }

        private static int Watch(bool assumeCable)
        {
            Console.WriteLine("watch 模式（Ctrl-C 退出），每 5s 采样");
            int backoffUntil = 0;
            while (true)
            {
                Nic n = GetNic();
                if (n != null && !n.LinkUp && Environment.TickCount >= backoffUntil)
                {
                    if (!assumeCable)
                    {
                        Console.WriteLine("检测到链路断开；未声明 --force（网线已插），跳过");
                        backoffUntil = Environment.TickCount + 60000;
                    }
                    else
                    {
                        Console.WriteLine("检测到故障，执行修复 ...");
                        int rc = Program.Fix(true, 120);
                        if (rc != 0) backoffUntil = Environment.TickCount + 600000;
                    }
                }
                Thread.Sleep(5000);
            }
        }

        // ---------------- WMI / system helpers ----------------

        internal sealed class Nic
        {
            public int Index;
            public string Description;
            public string Alias;
            public string PnpId;
            public bool Enabled = true;
            public int NetStatus;
            public long Speed;
            public bool LinkUp { get { return NetStatus == 2 && Speed > 0; } }
            public string StatusText { get { return NetStatus == 2 ? "Connected" : (NetStatus == 7 ? "Media disconnected" : "Status " + NetStatus); } }
            public string SpeedText { get { return Speed <= 0 ? "0 bps" : (Speed >= 1000000000L ? (Speed / 1000000000.0).ToString("0.##") + " Gbps" : (Speed / 1000000).ToString("0") + " Mbps"); } }
        }

        internal static volatile bool WifiConnected;

        internal static Nic GetNic()
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                "SELECT Index,Description,NetConnectionID,NetEnabled,PNPDeviceID,NetConnectionStatus,Speed FROM Win32_NetworkAdapter WHERE PhysicalAdapter=TRUE"))
            {
                WifiConnected = false;
                Nic best = null;
                foreach (ManagementObject o in s.Get())
                {
                    string desc = Str(o["Description"]);
                    string pnp = Str(o["PNPDeviceID"]);
                    if (pnp.IndexOf("PCI", StringComparison.OrdinalIgnoreCase) != 0) continue;
                    if (desc.IndexOf("Wi-Fi", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("Wireless", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("WLAN", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        int ws = o["NetConnectionStatus"] == null ? 0 : Convert.ToInt32(o["NetConnectionStatus"]);
                        if (ws == 2) WifiConnected = true;
                        continue;
                    }
                    Nic n = new Nic();
                    n.Index = Convert.ToInt32(o["Index"]);
                    n.Description = desc;
                    n.Alias = Str(o["NetConnectionID"]);
                    n.PnpId = pnp;
                    n.NetStatus = o["NetConnectionStatus"] == null ? -1 : Convert.ToInt32(o["NetConnectionStatus"]);
                    int cm = 0;
                    try { cm = Convert.ToInt32(o["ConfigManagerErrorCode"]); } catch { }
                    // CM_PROB_DISABLED (22) or "hardware disabled" (status 5) = user disabled.
                    // NetEnabled is false whenever the media is disconnected, so it is NOT a disable signal.
                    n.Enabled = !(cm == 22 || n.NetStatus == 5);
                    try { n.Speed = Convert.ToInt64(o["Speed"] ?? 0); } catch { n.Speed = 0; }
                    if (n.Speed < 0 || n.Speed > 1000000000000L) n.Speed = 0;
                    if (desc.IndexOf("Realtek", StringComparison.OrdinalIgnoreCase) >= 0) best = n;
                    else if (best == null) best = n;
                }
                return best;
            }
        }

        private static ManagementObject FindAdapterObject(int index)
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                "SELECT Index FROM Win32_NetworkAdapter WHERE Index=" + index))
            {
                foreach (ManagementObject o in s.Get()) return o;
            }
            return null;
        }

        private static string DriverVersion(string pnpId)
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                    "SELECT DriverVersion FROM Win32_PnPSignedDriver WHERE DeviceID='" + pnpId.Replace("\\", "\\\\").Replace("'", "\\'") + "'"))
                {
                    foreach (ManagementObject o in s.Get()) return Str(o["DriverVersion"]);
                }
            }
            catch { }
            return "";
        }

        private static string OsText()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Caption,BuildNumber FROM Win32_OperatingSystem"))
                {
                    foreach (ManagementObject o in s.Get()) return Str(o["Caption"]) + " build " + Str(o["BuildNumber"]);
                }
            }
            catch { }
            return "";
        }

        private static string Hiberboot()
        {
            object v = Microsoft.Win32.Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", null);
            return v == null ? "" : v.ToString();
        }

        private static string ServiceState(string name)
        {
            try
            {
                using (System.ServiceProcess.ServiceController sc = new System.ServiceProcess.ServiceController(name))
                    return sc.Status + "/" + sc.StartType;
            }
            catch { return "missing"; }
        }

        private static string LastBootType()
        {
            try
            {
                string xpath = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and (EventID=27)]]";
                var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, xpath);
                q.ReverseDirection = true;
                using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                {
                    var e = r.ReadEvent();
                    if (e == null) return "unavailable";
                    string xml = e.ToXml();
                    var m = System.Text.RegularExpressions.Regex.Match(xml, "Name=['\"]BootType['\"]>([^<]*)<");
                    return (m.Success ? m.Groups[1].Value : "?") + "@" + (e.TimeCreated.HasValue ? e.TimeCreated.Value.ToLocalTime().ToString("s") : "?");
                }
            }
            catch { return "unavailable"; }
        }

        private static string LastShutdownAction()
        {
            try
            {
                var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName,
                    "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=109)]]");
                q.ReverseDirection = true;
                using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                {
                    var e = r.ReadEvent();
                    if (e == null) return "none";
                    string xml = e.ToXml();
                    var m = System.Text.RegularExpressions.Regex.Match(xml, "Name=['\"]ShutdownActionType['\"]>([^<]*)<");
                    string a = m.Success ? m.Groups[1].Value : "?";
                    string kind = a == "5" ? "restart" : (a == "6" ? "shutdown" : "action-" + a);
                    return kind + "@" + (e.TimeCreated.HasValue ? e.TimeCreated.Value.ToLocalTime().ToString("s") : "?");
                }
            }
            catch { return "unavailable"; }
        }

        private static string PcieParent()
        {
            try
            {
                Nic n = GetNic();
                if (n == null) return "";
                return OneLine(RunPs("(Get-PnpDeviceProperty -InstanceId '" + n.PnpId.Replace("'", "''") + "' -KeyName 'DEVPKEY_Device_Parent' -ErrorAction SilentlyContinue).Data", 15000));
            }
            catch { return ""; }
        }

        private static string UsbDeviceCount()
        {
            try
            {
                int c = 0;
                using (ManagementObjectSearcher s2 = new ManagementObjectSearcher(
                    "SELECT DeviceID FROM Win32_PnPEntity WHERE PNPClass='USB'"))
                    foreach (ManagementObject o in s2.Get()) c++;
                return c.ToString();
            }
            catch { return "?"; }
        }

        private static string LastShutdownKind()
        {
            try
            {
                string xpath = "*[System[Provider[@Name='User32'] and (EventID=1074)]]";
                var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, xpath);
                q.ReverseDirection = true;
                using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                {
                    var e = r.ReadEvent();
                    if (e == null) return "none";
                    string msg = e.FormatDescription() ?? "";
                    string kind = "other";
                    if (msg.IndexOf("\u91CD\u65B0\u542F\u52A8", StringComparison.Ordinal) >= 0) kind = "restart";
                    else if (msg.IndexOf("\u5173\u673A", StringComparison.Ordinal) >= 0 ||
                             msg.IndexOf("\u5173\u95ED\u7535\u6E90", StringComparison.Ordinal) >= 0) kind = "shutdown";
                    return kind + "@" + (e.TimeCreated.HasValue ? e.TimeCreated.Value.ToLocalTime().ToString("s") : "?");
                }
            }
            catch { return "unavailable"; }
        }

        private static IEnumerable<string> DefaultRoutes()
        {
            List<string> list = new List<string>();
            try
            {
                string outp = RunPs("Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' | ForEach-Object { [string]$_.InterfaceIndex + ' -> ' + $_.NextHop }", 20000);
                foreach (string line in outp.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    if (line.Trim().Length > 0) list.Add(line.Trim());
            }
            catch (Exception ex) { list.Add("query failed: " + ex.Message); }
            return list;
        }

        private static IEnumerable<string> RecentPowerEvents()
        {
            List<string> list = new List<string>();
            try
            {
                var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName,
                    "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=42) and TimeCreated[timediff(@SystemTime) <= 86400000]]]");
                q.ReverseDirection = true;
                using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                {
                    int n = 0;
                    for (var e = r.ReadEvent(); e != null && n < 5; e = r.ReadEvent(), n++)
                        list.Add((e.TimeCreated.HasValue ? e.TimeCreated.Value.ToLocalTime().ToString("s") : "?") + " sleep");
                }
            }
            catch { }
            return list;
        }

        private static string StaleIpv4()
        {
            try
            {
                Nic n = GetNic();
                if (n == null) return "";
                return OneLine(RunPs("Get-NetIPAddress -InterfaceAlias " + PsQuote(n.Alias) + " -AddressFamily IPv4 -ErrorAction SilentlyContinue | ForEach-Object { $_.IPAddress + '(' + $_.AddressState + ')' }", 20000));
            }
            catch { return ""; }
        }

        // ---------------- process / logging ----------------

        private static string Run(string exe, string args, int timeoutMs)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.Default;
            psi.StandardErrorEncoding = Encoding.Default;
            using (Process p = Process.Start(psi))
            {
                string outp = p.StandardOutput.ReadToEnd();
                string err = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } }
                string all = (outp + err).Trim();
                int cut = all.IndexOf("#< CLIXML", StringComparison.Ordinal);
                if (cut >= 0) all = all.Substring(0, cut).Trim();
                if (all.Length > 400) all = all.Substring(0, 400);
                return all;
            }
        }

        private static string RunPs(string script, int timeoutMs)
        {
            script = "$ProgressPreference='SilentlyContinue';" + script;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            return Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded, timeoutMs);
        }

        private static void PurgeOldLogs()
        {
            try
            {
                if (!Directory.Exists(LogDir)) return;
                DateTime cutoff = DateTime.Now.AddDays(-30);
                foreach (string f in Directory.GetFiles(LogDir, "fix-*.log"))
                    if (File.GetLastWriteTime(f) < cutoff) File.Delete(f);
            }
            catch { }
        }

        internal static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(LogDir);
                File.AppendAllText(Path.Combine(LogDir, "fix-" + DateTime.Now.ToString("yyyyMMdd") + ".log"),
                    DateTime.Now.ToString("s") + " " + msg + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }

        private static void Login(string msg) { Log(msg); }

        private static string OneLine(string s)
        {
            if (s == null) return "";
            return s.Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static string Str(object o) { return o == null ? "" : o.ToString(); }

        private static string Escape(string s)
        {
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        private static bool IsAdmin()
        {
            try
            {
                return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }


    public sealed class RogLanFixService : ServiceBase
    {
        private Thread worker;
        private volatile bool stopping;

        public RogLanFixService()
        {
            ServiceName = "RogLanFixSvc";
            CanStop = true;
            AutoLog = false;
        }

        protected override void OnStart(string[] args)
        {
            Program.Log("service OnStart");
            worker = new Thread(Loop);
            worker.IsBackground = true;
            worker.Start();
        }

        protected override void OnStop()
        {
            stopping = true;
            Program.Log("service OnStop");
            try { if (worker != null) worker.Join(5000); } catch { }
        }

        private void Loop()
        {
            Program.Log("service loop start (mode=" + Program.ModeValue() + ")");
            DateTime lastAttempt = DateTime.MinValue;
            bool bootCheck = true;
            while (!stopping)
            {
                if (!bootCheck) Thread.Sleep(1000);
                if (stopping) break;
                TryRepair(ref lastAttempt, bootCheck);
                bootCheck = false;
            }
            Program.Log("service loop end");
        }

        private DateTime? downSince;
        private bool wifiPaused;

        private void TryRepair(ref DateTime lastAttempt, bool bootCheck)
        {
            try
            {
                Program.Nic nic = Program.GetNic();
                bool degraded = nic != null && nic.LinkUp && nic.Speed > 0 && nic.Speed < 900000000L;
                if (nic == null || (nic.LinkUp && !degraded))
                {
                    downSince = null;
                    if (bootCheck) Program.Log(nic == null ? "boot check: no adapter" : "boot check: link up");
                    return;
                }

                bool wifi = Program.WifiConnected;
                if (wifi && !degraded)
                {
                    downSince = null;
                    if (!wifiPaused)
                    {
                        Program.Log("watchdog: Wi-Fi connected, repair paused");
                        wifiPaused = true;
                    }
                    return;
                }
                if (wifiPaused)
                {
                    Program.Log("watchdog: Wi-Fi disconnected, watchdog active");
                    wifiPaused = false;
                }

                if (degraded)
                {
                    Program.Log("watchdog: link degraded (" + nic.Speed + " bps), repairing");
                }
                else if (downSince == null)
                {
                    Program.Log("watchdog: link down, repairing now");
                }
                if (downSince == null) downSince = DateTime.UtcNow;
                int downSeconds = (int)(DateTime.UtcNow - downSince.Value).TotalSeconds;

                lastAttempt = DateTime.UtcNow;
                using (Mutex repairLock = new Mutex(false, @"Global\RogLanFixRepair"))
                {
                    if (!repairLock.WaitOne(0))
                    {
                        Program.Log("watchdog: another repair is running; skip");
                        return;
                    }
                    try
                    {
                        Program.Log("watchdog: repair (down " + downSeconds + "s) " + (Program.L2OnlyMode() ? "L2 only" : "L2 then L3"));
                        bool l2Failed;
                        int rc = Program.FixWatchdog(out l2Failed);
                        Program.Log("watchdog: rc=" + rc);
                    }
                    finally { repairLock.ReleaseMutex(); }
                }
            }
            catch (Exception ex)
            {
                Program.Log("watchdog error: " + ex.Message);
            }
        }
    }
}
