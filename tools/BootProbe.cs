using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BootProbe
{
    public class ProbeRow
    {
        public string Timestamp { get; set; }
        public string Source { get; set; }
        public string Mode { get; set; }
        public string Led { get; set; }
        public string Note { get; set; }
        public string Model { get; set; }
        public string Bios { get; set; }
        public string OsBuild { get; set; }
        public string BootType { get; set; }
        public string LastShutdown { get; set; }
        public string BootTime { get; set; }
        public int UptimeMin { get; set; }
        public string Hiberboot { get; set; }
        public string Nic { get; set; }
        public string NicId { get; set; }
        public string Driver { get; set; }
        public string LinkSpeed { get; set; }
        public string MediaState { get; set; }
        public int NetStatus { get; set; }
        public string Wifi { get; set; }
        public string WifiSvc { get; set; }
        public string WifiSvcStart { get; set; }
        public string AcNow { get; set; }
        public string AcBeforeBoot { get; set; }
        public string Verdict { get; set; }
    }

    internal static class Sys
    {
        public static string DataDir;
        public static string CsvPath { get { return Path.Combine(DataDir, "probe-ui.csv"); } }

        public static string FormatBps(long bps)
        {
            if (bps <= 0) return "0 bps";
            if (bps >= 1000000000L) return (bps / 1000000000.0).ToString("0.##") + " Gbps";
            if (bps >= 1000000L) return (bps / 1000000).ToString("0") + " Mbps";
            return bps + " bps";
        }

        public static string StatusText(int code)
        {
            switch (code)
            {
                case 0: return "Disconnected";
                case 1: return "Connecting";
                case 2: return "Connected";
                case 3: return "Disconnecting";
                case 4: return "Hardware not present";
                case 5: return "Hardware disabled";
                case 6: return "Hardware malfunction";
                case 7: return "Media disconnected";
                case 8: return "Authenticating";
                case 9: return "Authentication succeeded";
                case 10: return "Authentication failed";
                case 11: return "Invalid address";
                case 12: return "Credentials required";
                default: return "Unknown(" + code + ")";
            }
        }

        public static string GetLastAcChange(DateTime bootTime)
        {
            try
            {
                string xpath = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=105)]]";
                EventLogQuery q = new EventLogQuery("System", PathType.LogName, xpath);
                q.ReverseDirection = true;
                using (EventLogReader r = new EventLogReader(q))
                {
                    EventRecord e = r.ReadEvent();
                    if (e == null || !e.TimeCreated.HasValue) return "none";
                    DateTime t = e.TimeCreated.Value.ToLocalTime();
                    if (t > bootTime) return "after-boot";
                    string xml = e.ToXml();
                    Match m = Regex.Match(xml, "Name=['\"]AcOnline['\"]>([^<]*)<");
                    string v = m.Success ? m.Groups[1].Value : "?";
                    return (v == "true" ? "ac" : "battery") + "@" + t.ToString("yyyy-MM-ddTHH:mm:ss");
                }
            }
            catch { return "unavailable"; }
        }

        public static string GetBootInfo(out DateTime bootTime)
        {
            bootTime = DateTime.MinValue;
            try
            {
                string xpath = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and (EventID=27)]]";
                EventLogQuery q = new EventLogQuery("System", PathType.LogName, xpath);
                q.ReverseDirection = true;
                using (EventLogReader r = new EventLogReader(q))
                {
                    EventRecord e = r.ReadEvent();
                    if (e == null) return "unavailable";
                    if (e.TimeCreated.HasValue) bootTime = e.TimeCreated.Value.ToLocalTime();
                    string xml = e.ToXml();
                    Match m = Regex.Match(xml, "Name=['\"]BootType['\"]>([^<]*)<");
                    string val = m.Success ? m.Groups[1].Value : "?";
                    string ts = bootTime == DateTime.MinValue ? "?" : bootTime.ToString("yyyy-MM-ddTHH:mm:ss");
                    return val + "@" + ts;
                }
            }
            catch { return "unavailable"; }
        }

        private static void GetLast1074(out string kind, out DateTime stamp)
        {
            kind = "none";
            stamp = DateTime.MinValue;
            try
            {
                string xpath = "*[System[Provider[@Name='User32'] and (EventID=1074)]]";
                EventLogQuery q = new EventLogQuery("System", PathType.LogName, xpath);
                q.ReverseDirection = true;
                using (EventLogReader r = new EventLogReader(q))
                {
                    EventRecord e = r.ReadEvent();
                    if (e == null || !e.TimeCreated.HasValue) return;
                    stamp = e.TimeCreated.Value.ToLocalTime();
                    string msg = e.FormatDescription() ?? "";
                    if (msg.IndexOf("\u91CD\u65B0\u542F\u52A8", StringComparison.Ordinal) >= 0 ||
                        msg.IndexOf("restart", StringComparison.OrdinalIgnoreCase) >= 0) kind = "restart";
                    else if (msg.IndexOf("\u5173\u673A", StringComparison.Ordinal) >= 0 ||
                             msg.IndexOf("\u5173\u95ED\u7535\u6E90", StringComparison.Ordinal) >= 0 ||
                             msg.IndexOf("shut", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             msg.IndexOf("power off", StringComparison.OrdinalIgnoreCase) >= 0) kind = "shutdown";
                    else kind = "other";
                }
            }
            catch { kind = "unavailable"; }
        }

        public static string GetLastShutdown(DateTime bootTime)
        {
            string kind;
            DateTime stamp;
            GetLast1074(out kind, out stamp);
            if (kind == "none" || kind == "unavailable") return kind;
            if (stamp == DateTime.MinValue) return "unknown";
            if (stamp > bootTime) return "unknown";
            return kind + "@" + stamp.ToString("yyyy-MM-ddTHH:mm:ss");
        }

        private static DateTime? GetEventTime(string provider, int id)
        {
            try
            {
                string xpath = "*[System[Provider[@Name='" + provider + "'] and (EventID=" + id + ")]]";
                EventLogQuery q = new EventLogQuery("System", PathType.LogName, xpath);
                q.ReverseDirection = true;
                using (EventLogReader r = new EventLogReader(q))
                {
                    EventRecord e = r.ReadEvent();
                    if (e == null || !e.TimeCreated.HasValue) return null;
                    return e.TimeCreated.Value.ToLocalTime();
                }
            }
            catch { return null; }
        }

        // Event-derived boot mode. Kernel-General 13 (OS shutting down) precedes a restart;
        // a clean power-off logs 1074 then Kernel-Power 42, and the next boot is BT=1 (hybrid).
        public static string DetectMode(DateTime bootTime, string bootType)
        {
            try
            {
                string bt = (bootType ?? "").Split('@')[0];
                DateTime? sd = GetEventTime("Microsoft-Windows-Kernel-General", 13);
                if (sd.HasValue)
                {
                    double d = (bootTime - sd.Value).TotalSeconds;
                    if (d >= 0 && d <= 180) return "restart";
                }
                if (bt == "2") return "sleep-wake";
                if (bt == "1")
                {
                    string kind;
                    DateTime off;
                    GetLast1074(out kind, out off);
                    if (kind == "shutdown" && off != DateTime.MinValue)
                    {
                        double m = (bootTime - off).TotalMinutes;
                        if (m >= 0 && m <= 10) return "shutdown->on";
                    }
                    return "hibernate-wake";
                }
            }
            catch { }
            return "cold-boot";
        }

        public static string ModeText(string mode)
        {
            switch (mode)
            {
                case "shutdown->on": return "\u5173\u673A\u2192\u5F00\u673A";
                case "restart": return "\u91CD\u542F";
                case "sleep-wake": return "\u7761\u7720\u5524\u9192";
                case "hibernate-wake": return "\u4F11\u7720\u5524\u9192";
                case "cold-boot": return "\u51B7\u542F\u52A8/\u5F3A\u5236\u65AD\u7535";
                default: return "\u4E0D\u786E\u5B9A";
            }
        }

        public static ProbeRow Capture(string mode, string led, string note)
        {
            ProbeRow r = CaptureOnce(mode, led, note);
            if (string.IsNullOrEmpty(r.Nic))
            {
                System.Threading.Thread.Sleep(600);
                ProbeRow again = CaptureOnce(mode, led, note);
                if (!string.IsNullOrEmpty(again.Nic)) return again;
            }
            return r;
        }

        private static ProbeRow CaptureOnce(string mode, string led, string note)
        {
            ProbeRow r = new ProbeRow();
            r.Timestamp = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
            r.Source = "ui";
            r.Mode = mode;
            r.Led = led;
            r.Note = note;

            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Model FROM Win32_ComputerSystem"))
                foreach (ManagementObject o in s.Get())
                    r.Model = Str(o["Model"]);
            }
            catch { r.Model = "?"; }

            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS"))
                foreach (ManagementObject o in s.Get())
                    r.Bios = Str(o["SMBIOSBIOSVersion"]);
            }
            catch { r.Bios = "?"; }

            DateTime bootTime = DateTime.MinValue;
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT BuildNumber,LastBootUpTime FROM Win32_OperatingSystem"))
                foreach (ManagementObject o in s.Get())
                {
                    r.OsBuild = Str(o["BuildNumber"]);
                    bootTime = ManagementDateTimeConverter.ToDateTime(Str(o["LastBootUpTime"]));
                }
            }
            catch { }

            DateTime eventBoot;
            r.BootType = GetBootInfo(out eventBoot);
            if (eventBoot != DateTime.MinValue) bootTime = eventBoot;

            if (bootTime != DateTime.MinValue)
            {
                r.BootTime = bootTime.ToString("yyyy-MM-ddTHH:mm:ss");
                r.UptimeMin = (int)(DateTime.Now - bootTime).TotalMinutes;
                r.LastShutdown = GetLastShutdown(bootTime);
            }
            else
            {
                r.LastShutdown = "unknown";
            }

            try
            {
                object hb = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", null);
                r.Hiberboot = hb == null ? "" : hb.ToString();
            }
            catch { }

            try
            {
                string q = "SELECT Name,NetConnectionStatus,Speed,PNPDeviceID,NetConnectionID,AdapterTypeId,PhysicalAdapter,Description FROM Win32_NetworkAdapter WHERE PhysicalAdapter=TRUE";
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(q))
                {
                    ManagementObject best = null;
                    foreach (ManagementObject o in s.Get())
                    {
                        string desc = Str(o["Description"]);
                        if (desc.IndexOf("Wi-Fi", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            desc.IndexOf("Wireless", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            desc.IndexOf("WLAN", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        int at = 0;
                        try { at = Convert.ToInt32(o["AdapterTypeId"]); } catch { }
                        if (at != 0) continue;
                        string pnp = Str(o["PNPDeviceID"]);
                        if (pnp.IndexOf("PCI", StringComparison.OrdinalIgnoreCase) != 0) continue;
                        if (desc.IndexOf("Realtek", StringComparison.OrdinalIgnoreCase) >= 0) { best = o; break; }
                        if (best == null) best = o;
                    }
                    if (best != null)
                    {
                        r.Nic = Str(best["Description"]);
                        r.NicId = Str(best["PNPDeviceID"]);
                        r.NetStatus = best["NetConnectionStatus"] == null ? -1 : Convert.ToInt32(best["NetConnectionStatus"]);
                        r.MediaState = StatusText(r.NetStatus);
                        long sp = 0;
                        try { sp = Convert.ToInt64(best["Speed"] ?? 0); } catch { }
                        if (r.NetStatus != 2 || sp < 0 || sp > 1000000000000L) sp = 0;
                        r.LinkSpeed = FormatBps(sp);
                        r.Verdict = (r.NetStatus == 2 && sp > 0) ? "LINK_OK" : "SUSPECT";

                        try
                        {
                            using (ManagementObjectSearcher ds = new ManagementObjectSearcher(
                                "SELECT DriverVersion FROM Win32_PnPSignedDriver WHERE DeviceID='" + r.NicId.Replace("\\", "\\\\").Replace("'", "\\'") + "'"))
                            foreach (ManagementObject d in ds.Get())
                                r.Driver = Str(d["DriverVersion"]);
                        }
                        catch { }
                    }
                }
            }
            catch { }

            if (string.IsNullOrEmpty(r.Nic)) r.Verdict = "NO_ADAPTER";

            try
            {
                string q = "SELECT Name,NetConnectionStatus,Speed FROM Win32_NetworkAdapter WHERE PhysicalAdapter=TRUE AND (Description LIKE '%Wi-Fi%' OR Description LIKE '%Wireless%' OR Description LIKE '%WLAN%')";
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(q))
                foreach (ManagementObject o in s.Get())
                {
                    r.Wifi = Str(o["Name"]) + " / " + StatusText(o["NetConnectionStatus"] == null ? -1 : Convert.ToInt32(o["NetConnectionStatus"]));
                    break;
                }
            }
            catch { }

            try
            {
                System.Windows.Forms.PowerStatus ps = SystemInformation.PowerStatus;
                bool online = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                r.AcNow = online ? "ac" : "battery";
            }
            catch { r.AcNow = ""; }
            r.AcBeforeBoot = GetLastAcChange(bootTime);

            try
            {
                using (ServiceController sc = new ServiceController("WlanSvc"))
                {
                    r.WifiSvc = sc.Status.ToString();
                    r.WifiSvcStart = sc.StartType.ToString();
                }
            }
            catch { r.WifiSvc = "missing"; r.WifiSvcStart = "missing"; }

            return r;
        }

        private static string Str(object o)
        {
            return o == null ? "" : o.ToString();
        }

        // ---------- CSV ----------

        private static readonly string[] Header = new string[] {
            "Timestamp","Source","Mode","Led","Note","Model","Bios","OsBuild","BootType","LastShutdown",
            "BootTime","UptimeMin","Hiberboot","Nic","NicId","Driver","LinkSpeed","MediaState","NetStatus",
            "Wifi","WifiSvc","WifiSvcStart","AcNow","AcBeforeBoot","Verdict"
        };

        public static void EnsureDir()
        {
            if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
        }

        public static void Append(ProbeRow r)
        {
            EnsureDir();
            bool exists = File.Exists(CsvPath);
            StringBuilder sb = new StringBuilder();
            if (!exists) sb.AppendLine(string.Join(",", Header));
            string[] vals = new string[] {
                r.Timestamp, r.Source, r.Mode, r.Led, r.Note, r.Model, r.Bios, r.OsBuild, r.BootType, r.LastShutdown,
                r.BootTime, r.UptimeMin.ToString(), r.Hiberboot, r.Nic, r.NicId, r.Driver, r.LinkSpeed, r.MediaState,
                r.NetStatus.ToString(), r.Wifi, r.WifiSvc, r.WifiSvcStart, r.AcNow, r.AcBeforeBoot, r.Verdict
            };
            for (int i = 0; i < vals.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Escape(vals[i]));
            }
            sb.AppendLine();
            UTF8Encoding enc = new UTF8Encoding(!exists);
            File.AppendAllText(CsvPath, sb.ToString(), enc);
        }

        private static string Escape(string v)
        {
            if (v == null) return "";
            bool need = v.IndexOf(',') >= 0 || v.IndexOf('"') >= 0 || v.IndexOf('\n') >= 0 || v.IndexOf('\r') >= 0;
            if (!need) return v;
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }

        public static List<ProbeRow> LoadRows()
        {
            List<ProbeRow> list = new List<ProbeRow>();
            if (!File.Exists(CsvPath)) return list;
            string[] lines = File.ReadAllLines(CsvPath, Encoding.UTF8);
            for (int i = 1; i < lines.Length; i++)
            {
                string[] f = SplitCsv(lines[i]);
                if (f.Length < 6) continue;
                ProbeRow r = new ProbeRow();
                r.Timestamp = Fld(f, 0); r.Source = Fld(f, 1); r.Mode = Fld(f, 2); r.Led = Fld(f, 3); r.Note = Fld(f, 4);
                r.Model = Fld(f, 5); r.Bios = Fld(f, 6); r.OsBuild = Fld(f, 7); r.BootType = Fld(f, 8); r.LastShutdown = Fld(f, 9);
                r.BootTime = Fld(f, 10);
                int n; int.TryParse(Fld(f, 11), out n); r.UptimeMin = n;
                r.Hiberboot = Fld(f, 12); r.Nic = Fld(f, 13); r.NicId = Fld(f, 14); r.Driver = Fld(f, 15);
                r.LinkSpeed = Fld(f, 16); r.MediaState = Fld(f, 17);
                int.TryParse(Fld(f, 18), out n); r.NetStatus = n;
                r.Wifi = Fld(f, 19); r.WifiSvc = Fld(f, 20); r.WifiSvcStart = Fld(f, 21);
                r.AcNow = Fld(f, 22); r.AcBeforeBoot = Fld(f, 23); r.Verdict = Fld(f, 24);
                list.Add(r);
            }
            return list;
        }

        private static string Fld(string[] f, int i)
        {
            return i < f.Length ? f[i] : "";
        }

        private static string[] SplitCsv(string line)
        {
            List<string> parts = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool inQ = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQ)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                        else inQ = false;
                    }
                    else cur.Append(c);
                }
                else
                {
                    if (c == '"') inQ = true;
                    else if (c == ',') { parts.Add(cur.ToString()); cur.Length = 0; }
                    else cur.Append(c);
                }
            }
            parts.Add(cur.ToString());
            return parts.ToArray();
        }
    }

    public class ProbeForm : Form
    {
        private TextBox txtState;
        private RadioButton rbShutdown, rbRestart, rbSleep, rbHibernate, rbCold, rbUnknown;
        private RadioButton rbLedOn, rbLedOff, rbLedUnseen;
        private TextBox txtNote;
        private Label lblStatus;
        private Label lblPath;
        private DataGridView grid;
        private Button btnSave, btnRefresh, btnOpen;
        private List<ProbeRow> rows;
        private ProbeRow current;

        public ProbeForm()
        {
            Text = "ROG 网口实验记录器";
            AutoScaleMode = AutoScaleMode.Font;
            AutoScaleDimensions = new SizeF(7F, 15F);
            Width = 900;
            Height = 840;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9f);
            MinimumSize = new Size(760, 620);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 7;
            root.Padding = new Padding(8, 8, 8, 14);
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 258));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 90));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            Controls.Add(root);

            GroupBox gbState = new GroupBox();
            gbState.Text = "当前状态（自动采集）";
            gbState.Dock = DockStyle.Fill;
            txtState = new TextBox();
            txtState.Multiline = true;
            txtState.ReadOnly = true;
            txtState.ScrollBars = ScrollBars.Both;
            txtState.WordWrap = false;
            txtState.Dock = DockStyle.Fill;
            txtState.Font = new Font("Consolas", 9f);
            gbState.Controls.Add(txtState);
            root.Controls.Add(gbState, 0, 0);

            GroupBox gbMode = new GroupBox();
            gbMode.Text = "本次启动方式";
            gbMode.Dock = DockStyle.Fill;
            FlowLayoutPanel fpMode = new FlowLayoutPanel();
            fpMode.Dock = DockStyle.Fill;
            fpMode.Padding = new Padding(6);
            rbShutdown = MakeRadio("关机→开机", "shutdown->on");
            rbRestart = MakeRadio("重启", "restart");
            rbSleep = MakeRadio("睡眠唤醒", "sleep-wake");
            rbHibernate = MakeRadio("休眠唤醒", "hibernate-wake");
            rbCold = MakeRadio("冷启动/强制断电", "cold-boot");
            rbUnknown = MakeRadio("不确定", "unknown");
            rbUnknown.Checked = true;
            fpMode.Controls.AddRange(new Control[] { rbShutdown, rbRestart, rbSleep, rbHibernate, rbCold, rbUnknown });
            gbMode.Controls.Add(fpMode);
            root.Controls.Add(gbMode, 0, 1);

            GroupBox gbLed = new GroupBox();
            gbLed.Text = "路由器网口灯";
            gbLed.Dock = DockStyle.Fill;
            FlowLayoutPanel fpLed = new FlowLayoutPanel();
            fpLed.Dock = DockStyle.Fill;
            fpLed.Padding = new Padding(6);
            rbLedOn = new RadioButton(); rbLedOn.Text = "亮（有链路）"; rbLedOn.Tag = "on"; rbLedOn.AutoSize = true; rbLedOn.Margin = new Padding(10, 6, 10, 6);
            rbLedOff = new RadioButton(); rbLedOff.Text = "灭（无链路）"; rbLedOff.Tag = "off"; rbLedOff.AutoSize = true; rbLedOff.Margin = new Padding(10, 6, 10, 6);
            rbLedUnseen = new RadioButton(); rbLedUnseen.Text = "未看"; rbLedUnseen.Tag = "unseen"; rbLedUnseen.AutoSize = true; rbLedUnseen.Margin = new Padding(10, 6, 10, 6);
            rbLedUnseen.Checked = true;
            fpLed.Controls.AddRange(new Control[] { rbLedOn, rbLedOff, rbLedUnseen });
            gbLed.Controls.Add(fpLed);
            root.Controls.Add(gbLed, 0, 2);

            Panel pnlNote = new Panel();
            pnlNote.Dock = DockStyle.Fill;
            pnlNote.Padding = new Padding(2);
            Label lblNote = new Label();
            lblNote.Text = "备注";
            lblNote.Dock = DockStyle.Left;
            lblNote.Width = 56;
            lblNote.TextAlign = ContentAlignment.MiddleLeft;
            txtNote = new TextBox();
            txtNote.Dock = DockStyle.Fill;
            btnSave = new Button(); btnSave.Text = "保存记录"; btnSave.Dock = DockStyle.Right; btnSave.Width = 120;
            btnSave.Click += delegate { SaveRow(); };
            btnRefresh = new Button(); btnRefresh.Text = "刷新"; btnRefresh.Dock = DockStyle.Right; btnRefresh.Width = 80;
            btnRefresh.Click += delegate { RefreshSnapshot(); };
            btnOpen = new Button(); btnOpen.Text = "打开目录"; btnOpen.Dock = DockStyle.Right; btnOpen.Width = 100;
            btnOpen.Click += delegate { OpenDataDir(); };
            pnlNote.Controls.Add(txtNote);
            pnlNote.Controls.Add(lblNote);
            pnlNote.Controls.Add(btnOpen);
            pnlNote.Controls.Add(btnRefresh);
            pnlNote.Controls.Add(btnSave);
            root.Controls.Add(pnlNote, 0, 3);

            Panel pnlGrid = new Panel();
            pnlGrid.Dock = DockStyle.Fill;
            Label lblGrid = new Label();
            lblGrid.Text = "历史记录（按 BootTime 去重）";
            lblGrid.Dock = DockStyle.Top;
            lblGrid.Height = 20;
            grid = new DataGridView();
            grid.Dock = DockStyle.Fill;
            grid.ReadOnly = true;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.AutoGenerateColumns = true;
            grid.RowHeadersVisible = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.DataBindingComplete += delegate { StyleGrid(); };
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            grid.RowTemplate.Height = 24;
            pnlGrid.Controls.Add(grid);
            pnlGrid.Controls.Add(lblGrid);
            root.Controls.Add(pnlGrid, 0, 4);

            lblPath = new Label();
            lblPath.Dock = DockStyle.Fill;
            lblPath.TextAlign = ContentAlignment.MiddleLeft;
            lblPath.ForeColor = Color.Gray;
            lblPath.Text = "数据文件：" + Sys.CsvPath;
            root.Controls.Add(lblPath, 0, 5);

            lblStatus = new Label();
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Text = "";
            root.Controls.Add(lblStatus, 0, 6);

            Load += delegate { RefreshSnapshot(); ReloadGrid(); };
            Shown += delegate { txtNote.Focus(); };
            AcceptButton = btnSave;
        }

        private RadioButton MakeRadio(string text, string tag)
        {
            RadioButton rb = new RadioButton();
            rb.Text = text;
            rb.Tag = tag;
            rb.AutoSize = true;
            rb.Margin = new Padding(10, 6, 10, 6);
            return rb;
        }

        private string SelectedMode()
        {
            if (rbShutdown.Checked) return "shutdown->on";
            if (rbRestart.Checked) return "restart";
            if (rbSleep.Checked) return "sleep-wake";
            if (rbHibernate.Checked) return "hibernate-wake";
            if (rbCold.Checked) return "cold-boot";
            return "unknown";
        }

        private string SelectedLed()
        {
            if (rbLedOn.Checked) return "on";
            if (rbLedOff.Checked) return "off";
            return "unseen";
        }

        private void RefreshSnapshot()
        {
            try
            {
                ProbeRow r = Sys.Capture(SelectedMode(), SelectedLed(), "");
                current = r;
                DateTime bootStamp;
                string autoMode = "unknown";
                if (DateTime.TryParseExact(r.BootTime, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out bootStamp))
                    autoMode = Sys.DetectMode(bootStamp, r.BootType);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("启动时间 : " + r.BootTime + "   已运行 " + r.UptimeMin + " 分钟");
                sb.AppendLine("启动方式 : " + Sys.ModeText(autoMode) + "   (按事件自动判定，可手动改)");
                sb.AppendLine("BootType : " + r.BootType + "   上次关机 : " + r.LastShutdown);
                sb.AppendLine("网卡      : " + r.Nic);
                sb.AppendLine("链路      : " + r.LinkSpeed + "   " + r.MediaState + " (code " + r.NetStatus + ")");
                sb.AppendLine("驱动      : " + r.Driver + "   判定 : " + r.Verdict);
                sb.AppendLine("Wi-Fi     : " + r.Wifi + "   WlanSvc=" + r.WifiSvc + "/" + r.WifiSvcStart);
                sb.AppendLine("电源      : 当前=" + r.AcNow + "   关机前最后变更=" + r.AcBeforeBoot);
                sb.AppendLine("快速启动  : " + r.Hiberboot);
                txtState.Text = sb.ToString();

                rbShutdown.Checked = autoMode == "shutdown->on";
                rbRestart.Checked = autoMode == "restart";
                rbSleep.Checked = autoMode == "sleep-wake";
                rbHibernate.Checked = autoMode == "hibernate-wake";
                rbCold.Checked = autoMode == "cold-boot";
                rbUnknown.Checked = autoMode == "unknown";
            }
            catch (Exception ex)
            {
                txtState.Text = "采集失败: " + ex.Message;
            }
        }

        private static ProbeRow Copy(ProbeRow src)
        {
            ProbeRow r = new ProbeRow();
            r.Timestamp = src.Timestamp;
            r.Source = src.Source;
            r.Mode = src.Mode;
            r.Led = src.Led;
            r.Note = src.Note;
            r.Model = src.Model;
            r.Bios = src.Bios;
            r.OsBuild = src.OsBuild;
            r.BootType = src.BootType;
            r.LastShutdown = src.LastShutdown;
            r.BootTime = src.BootTime;
            r.UptimeMin = src.UptimeMin;
            r.Hiberboot = src.Hiberboot;
            r.Nic = src.Nic;
            r.NicId = src.NicId;
            r.Driver = src.Driver;
            r.LinkSpeed = src.LinkSpeed;
            r.MediaState = src.MediaState;
            r.NetStatus = src.NetStatus;
            r.Wifi = src.Wifi;
            r.WifiSvc = src.WifiSvc;
            r.WifiSvcStart = src.WifiSvcStart;
            r.AcNow = src.AcNow;
            r.AcBeforeBoot = src.AcBeforeBoot;
            r.Verdict = src.Verdict;
            return r;
        }

        private void SaveRow()
        {
            try
            {
                ProbeRow r;
                if (current == null)
                {
                    r = Sys.Capture(SelectedMode(), SelectedLed(), txtNote.Text.Trim());
                }
                else
                {
                    r = Copy(current);
                    r.Mode = SelectedMode();
                    r.Led = SelectedLed();
                    r.Note = txtNote.Text.Trim();
                    r.Timestamp = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
                }
                if (SelectedMode() != "sleep-wake" && rows != null && rows.Any(x => x.BootTime == r.BootTime))
                {
                    DialogResult a = MessageBox.Show("本次启动（" + r.BootTime + "）已经记录过，仍要再记一条吗？",
                        "重复记录", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (a != DialogResult.Yes) return;
                }
                Sys.Append(r);
                txtNote.Text = "";
                ReloadGrid();
                lblStatus.Text = "已保存：" + r.Mode + " / LED=" + r.Led + " / " + r.Verdict + "   (" + DateTime.Now.ToString("HH:mm:ss") + ")";
            }
            catch (Exception ex)
            {
                MessageBox.Show("保存失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ReloadGrid()
        {
            rows = Sys.LoadRows();
            grid.DataSource = null;
            grid.DataSource = rows;
            lblStatus.Text = "共 " + rows.Count + " 条记录。";
        }

        private void StyleGrid()
        {
            if (grid.Columns.Count == 0) return;
            foreach (DataGridViewColumn c in grid.Columns)
            {
                if (c.Name == "Mode" || c.Name == "Led" || c.Name == "BootType" || c.Name == "LastShutdown"
                    || c.Name == "LinkSpeed" || c.Name == "MediaState" || c.Name == "Verdict")
                    c.Visible = true;
                else if (c.Name == "Timestamp" || c.Name == "Note")
                    c.Visible = true;
                else
                    c.Visible = false;
            }
            foreach (DataGridViewRow row in grid.Rows)
            {
                ProbeRow pr = row.DataBoundItem as ProbeRow;
                if (pr == null) continue;
                if (pr.Verdict == "LINK_OK")
                    row.DefaultCellStyle.BackColor = Color.FromArgb(232, 255, 232);
                else
                    row.DefaultCellStyle.BackColor = Color.FromArgb(255, 232, 232);
            }
        }

        private void OpenDataDir()
        {
            Sys.EnsureDir();
            Process.Start("explorer.exe", Sys.DataDir);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            string dataDir = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..\\data"));
            string mode = "unknown", led = "unseen", note = "";
            bool record = false;

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--record": record = true; break;
                    case "--mode": if (i + 1 < args.Length) mode = args[++i]; break;
                    case "--led": if (i + 1 < args.Length) led = args[++i]; break;
                    case "--note": if (i + 1 < args.Length) note = args[++i]; break;
                    case "--data-dir": if (i + 1 < args.Length) dataDir = Path.GetFullPath(args[++i]); break;
                }
            }

            Sys.DataDir = dataDir;

            if (record)
            {
                ProbeRow r = Sys.Capture(mode, led, note);
                Sys.Append(r);
                Environment.Exit(0);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ProbeForm());
        }
    }
}
