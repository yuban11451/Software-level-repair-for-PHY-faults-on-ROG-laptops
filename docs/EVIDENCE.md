# 证据与排除

> 从 `AGENTS.md` 拆出，供需要时查阅；`AGENTS.md` 只保留结论。

## 2. 已证实（硬证据）

证据等级：**[实测]** = 本机命令输出；**[文档]** = 项目历史结论，未在本轮复测；**[推断]** = 由证据推出，未直接观测。

| # | 事实 | 证据 |
|---|---|---|
| E1 | 故障发生在 PHY 层 | [文档] `LinkSpeed=0`、`MediaConnectionState=Disconnected`、路由器端口灯灭 |
| E2 | 网卡型号与驱动 | [实测] `Realtek PCIe GbE Family Controller`，`PCI\VEN_10EC&DEV_8168&SUBSYS_205F1043&REV_15`，驱动 `10.76.50.2025`（`oem215.inf`，2025-05-14） |
| E3 | Windows 节能项全部关闭 | [实测] `*EEE=0`、`AdvancedEEE=0`、`EnableGreenEthernet=0`、`GigaLite=0`、`AutoDisableGigabit=0`、`PowerSavingMode=0`、`*SpeedDuplex=0(Auto)` |
| E4 | 快速启动处于开启状态 | [实测] `HiberbootEnabled=1`，`hiberfil.sys` 6.71 GB，`powercfg /a` 列出“快速启动” |
| E5 | 启动类型可由 `Kernel-Boot` 事件 27 区分 | [实测] `BootType=0` = 冷启动（16:27 重启后）；`BootType=1` = 从休眠镜像恢复/快速启动（16:38 关机→开机，`LastBootUpTime` 未更新，仍是 16:27:36） |
| E6 | 30 天内系统日志没有网卡故障记录 | [实测] 过滤 `Realtek/rt6/8168/NDIS` 错误：**0 条** |
| E7 | Wi-Fi 侧存在**每日**电源转换失败 | [实测] `NDIS 10317`（Wi-Fi Direct 虚拟适配器 power transition 失败）在 11-21 / 22 / 23 / 24 / 25 / 26 / 27 各至少一次，不是偶发 |
| E8 | ASUS WMI 只声明、不实现 | [实测] 类 `AsusAtkWmi_WMNB`（GUID `{97845ED0-4E6D-11DE-8A39-0800200C9A66}`）声明了 `DSTS`/`DEVS`，但对 `0x10011/0x10013/0x60013/0x10021/0x0` 调用一律返回 `0x8004102f 无效的方法参数` |
| E9 | 没有第二条厂商 WMI 通道 | [实测] `root\wmi` 中不存在 GUID `ABBC0F6F-8EA1-11D1-00A0-C90629100000` 的类 |
| E10 | 没有 ATK 设备通道 | [实测] `Test-Path '\\.\ATKACPI'` = `False`；ASUS 相关服务全部 `Stopped` |
| E11 | `ACPI\ASUS2018` 只是存根 | [实测] 驱动 `3.1.68.0`（`NO_DRV64`），设备栈仅 `\Driver\ACPI` |
| E12 | OS 侧设备重启能力存在 | [实测] `pnputil` 支持 `/restart-device`、`/remove-device`、`/scan-devices`（Windows 26200） |
| E13 | 可离线构建 net48 单文件 | [实测] `csc.exe`（x86/x64）存在，.NET Framework 4.8.1（release `533509`） |
| E14 | 故障态恢复方式的可靠性排序（历史） | [文档] 重启（重跑 EC 初始化）与重插线可靠；OS 侧 NDIS/PNP 复位**时好时坏** |
| E15 | Wi-Fi 无线电状态可由软件控制 | [实测] WinRT `Windows.Devices.Radios.Radio.SetStateAsync` 返回 `Allowed`；`netsh wlan show interfaces` 从 `Hardware On / Software Off` 变为 `Hardware On / Software On`，再关回同样成功 |
| E16 | WLAN 事件日志被禁用 | [实测] `Microsoft-Windows-WLAN-AutoConfig/Operational`：`IsEnabled=False`、`RecordCount=0`（Wi-Fi 故障同样不留痕） |
| E17 | `WlanSvc` 被改成按需启动，开机后不自动运行 | [实测] SCM `7040`：2026-11-26 12:45:11 启动类型 **自动 → 按需**；30 天内无启动失败事件；11-27 16:27 开机时服务 `Stopped`，16:32:56 才因需求启动，期间 Wi-Fi 不可用 |
| E18 | `AtStartup` 触发器不会在快速启动恢复时执行 | [实测] 16:38:09 关机 → 16:38:39 启动（`BootType=1`），任务 `LastRunTime` 仍停在 16:32:13；改为 `AtStartup + AtLogOn` 后手动触发成功 |
| E19 | 首次现场故障样本：**重启未清除故障** | [实测] 16:59:10 关机 → 16:59:40 快速启动恢复（`BT=1`）后 `0 bps`、路由器灯灭；17:01:16 系统关机 → 17:01:33 冷启动（`BT=0`）后仍 `0 bps`；直到 17:03:31 的下一次启动才恢复 |
| E20 | 插着 AC 时“关机”不会进入 S5 | [实测] 16:59:10 `1074 关闭电源` → 16:59:12 `Kernel-Power 42`（`TargetState=6/EffectiveState=5`，即进入现代待机）→ 16:59:40 `BT=1` 恢复；期间无 `Kernel-Power 105`，即 AC 始终在线。用户确认：不拔电源适配器无法完全关机，**关机后电源指示灯保持常亮** |
| E21 | 首个 AC 对照：拔 AC 关机后恢复正常 | [实测] 17:02:51 `Kernel-Power 105 AcOnline=false` → 17:02:52 关机 → 17:03:30 `AcOnline=true` → 17:03:31 启动，链路 `1 Gbps` 正常；全程无人工干预 |
| E22 | 关闭快速启动后故障仍复现 | [实测] `HiberbootEnabled=0`，17:15:39 关机（AC 插着，电源灯常亮）→ 17:16:08 **冷启动**（`BootType=0`）→ `0 bps`、路由器灯灭。快速启动不是根因 |
| E26 | 断链接口的残留地址与默认路由会让系统继续把以太网当主连接 | [实测] 关 Wi-Fi、拔网线后图标仍显示以太网；`Remove-NetIPAddress`（Deprecated）与 `Remove-NetRoute 0.0.0.0/0` 后，以太网不再持有默认路由；清理脚本 `tools/clean-net.ps1` |
| E25 | `NlaSvc` 停止会导致任务栏图标误报“以太网已连接” | [实测] 拔线后适配器 `Disconnected/0 bps`、以太网无有效地址，任务栏仍显示以太网图标；手动 `Start-Service NlaSvc` 后图标立即变回 Wi-Fi；原启动类型 `Manual`，已改 `Auto`（回滚：`sc config NlaSvc start= demand`） |
| E24 | 拔线后仍保留失效地址与默认路由 | [实测] 网线拔出、适配器 `Disconnected/0 bps` 后，`Get-NetIPAddress` 仍显示 `192.168.0.3`（`Deprecated`），`Get-NetRoute 0.0.0.0/0` 仍列出“以太网”条目；任务栏图标实际显示的是 Wi-Fi |
| E33 | `Restart-NetAdapter` 可能把健康链路打进硬故障 | [实测] 19:42 健康 `1 Gbps`；`--fix --force` 执行 R1 `Restart-NetAdapter`，74s FAIL；随后 L2、L3（`pnputil` 禁用/启用两次）均无法恢复，链路持续 `0 bps`，需 AC 断电 |
| E32 | 并发修复会互相干扰 | [实测] 19:16 托盘自动修复与手动修复同时执行 L2（两次 `Set-NetAdapterAdvancedProperty` 交叉），导致状态混乱；已加全局互斥 `Global\RogLanFixRepair` |
| E31 | `Win32_NetworkAdapter.NetEnabled` 不能用来判断“用户禁用” | [实测] 断链状态下 `NetEnabled=False`，但 `Get-NetAdapter AdminStatus=Up`、`ConfigManagerErrorCode=0`；正确判据是 `ConfigManagerErrorCode=22` 或 `NetConnectionStatus=5` |
| E34 | 同一硬故障态下 L3 前两次失败、后续重试成功 | [实测] 19:45/19:46 两次 `pnputil` 禁用/启用均未恢复；20:10 看门狗 L2 FAIL 后再次执行 L3，11s 内恢复 `1 Gbps`，DHCP 续租到 `192.168.0.3` |
| E35 | 重启后同样故障；Realtek 驱动不写事件日志 | [实测] 三次故障开机前 `Kernel-Power` 109 均为 `Power Action Reboot`（22:54:30 / 23:06:54 / 23:16:01），随后 22:55 / 23:07 / 23:16 三次开机链路均断开——`E14` 的“重启可靠”不成立。另：`rt640x64` 无事件清单，System 日志近 2 天 0 条 NIC 事件；`e1dexpress` 不存在；`NDIS/Operational` 未启用 |
| E36 | NDIS 驱动层记录了故障时的媒体断开 | [实测] 开启 `Microsoft-Windows-NDIS/Diagnostic`（默认关闭，1 MB）后：故障开机 13:21:21 → 驱动 init 13:21:25，13:21:28 `10105 MEDIA_DISCONNECT`（PnpFlags `0x4210021`，DevicePowerState 1），复位前无 `10104 MEDIA_CONNECT`；13:21:41 `pnputil` 复位后 13:21:44 才出现 10104。健康开机 13:13:56 init → 13:13:58 出现 10104（无 10105） |
| E37 | 热插拔故障复现及驱动层恢复 | [实测] 3 次拔插：第 1/2 次插回分别 17s/15s 后出现 `10104`；第 3 次插回**无 10104**（E28 复现，服务处于停止状态）。手动 `--fix` 执行 L2→L3 后，13:34:01 出现 `10104`，链路恢复 `1 Gbps`，地址最终 `192.168.0.3` |
| E30 | `pnputil` 设备级复位可恢复 WMI 复位无法恢复的硬故障态 | [实测] 18:56 的硬故障（L2/L3-WMI/L1 全 FAIL）；19:09 执行 `pnputil /disable-device` + `/enable-device`，19:10 链路恢复 `1 Gbps`；19:16 热插拔故障 L2 FAIL（116s）后，19:18 同样用 pnputil 恢复（累计 2/2） |
| E29 | 存在阶梯全部失败的硬故障态 | [实测] 18:56–18:59：L2 65s、L3 50s（`Disable` 报“对象状态无效”）、L1 56s 全部 FAIL，总计 178s；需拔 AC 关机才能恢复 |
| E28 | 开机后再插网线，链路不会自动建立（热插拔失效） | [实测] 开机时网线拔掉、约 1 分钟后再插入，适配器保持 `0 bps / Disconnected`；需要手动 `--fix` 才能恢复。说明故障也可由“热插拔”触发，不限于关机/启动路径 |
| E27 | 第二种故障形态：PHY 已建链而 NDIS 报断链 | [实测] 18:10 故障时路由器端口灯**亮**，适配器仍 `0 bps / Media disconnected`；与“灯灭”的死链是两种形态，说明媒体状态可与 PHY 链路相互独立 |
| E23 | 故障态阶梯实测：L1 无效，L2/L3 各自都能恢复 | [实测] 17:18：L1 `pnputil /restart-device` 报“已成功重启设备”但链路仍 `0 bps`（FAIL），L2 `*SpeedDuplex` 100→Auto 恢复（SUCCESS）；17:21：L2 再次成功；18:07：**L2 FAIL、L1 FAIL，L3 禁用/启用后恢复**（SUCCESS）。累计 L2 5/6、L3 1/1、L1 0/2 |

> E6 的含义：**默认日志**不记录故障；但 `Microsoft-Windows-NDIS/Diagnostic`（默认关闭）能记录驱动层媒体事件 10104/10105（E36），需事先开启。工具仍应自己记录状态变化。

---

## 3. 已排除（负结果，不要再试）

| 路径 | 为什么排除 |
|---|---|
| Windows 节能/EEE/Green/GigaLite/ASPM | 全部关闭仍复现（E3 + 历史结论） |
| 更换驱动版本 | 两版均复现（历史结论） |
| ASUS WMI `DSTS`/`DEVS` 电源域 | 方法存在但调用一律 `0x8004102f`（E8） |
| GUID `ABBC0F6F` 的 ASUS WMI | 本机不存在该类（E9） |
| `\\.\ATKACPI` 直写 EC | 设备对象不存在，且需装 ATK 驱动（E10） |
| 通过 `ACPI\ASUS2018` 间接控制 | 存根设备，无功能驱动（E11） |
| 仅用默认事件日志反推故障 | 默认 System/Operational 0 条（E6/E35）；需显式开启 `NDIS/Diagnostic` 才有驱动层媒体事件（E36） |
| 改写 Realtek 驱动 / 自研网卡驱动 | `pnputil /restart-device` 已重跑设备启动序列仍时好时坏（E14）⇒ 驱动层能执行的复位已被证不足；真正的 PHY 断电在 EC 电源域，NIC 驱动无权访问；公开发行还需 EV 证书 + 微软签名，改闭源驱动有许可问题。难度 8–9/10，预期收益≈0 |

**推论 [推断]**：本项目不可能实现“软件重跑 EC 初始化”。任何声称能做到的设计都是编造。

---

