# 实验记录与采集命令

> 从 `AGENTS.md` 拆出，供需要时查阅。

### 8.4 实验矩阵（当前阻塞项）

4 种启动方式 × 5 次，用 `tools/boot-probe.ps1` 记录：

| 模式 | 记录项 |
|---|---|
| 关机→开机 | 时间、`LinkSpeed`、`MediaConnectionState`、路由器灯、Wi-Fi 状态、`BootType`、是否故障 |
| 重启 | 同上 |
| 睡眠唤醒 | 同上 |
| 休眠唤醒 | 同上 |

判定：
- 若“关机→开机”高概率故障、而“重启”不故障 ⇒ 快速启动根因成立（U2）。
- 若四种模式都故障 ⇒ 与启动路径无关，触发器必须是“开机/唤醒后自检”。
- 若只有唤醒后故障 ⇒ 触发器改为 `Kernel-Power` 唤醒事件。

#### 首轮观测（2026-11-27 16:56–17:05，6 次启动）

| 启动时间 | 事件推导模式 | `BootType` | 关机时 AC | 路由器灯 | 链路 | 判定 |
|---|---|---|---|---|---|---|
| 16:56:41 | 休眠唤醒 | 1 | 插着 | 亮 | 1 Gbps | OK |
| 16:58:16 | 重启 | 0 | 插着 | 亮 | 1 Gbps | OK |
| 16:59:40 | 关机→开机（快速启动） | 1 | **插着** | 灭 | 0 bps | **故障** |
| 17:01:33 | 冷启动 | 0 | 插着 | 灭 | 0 bps | **故障（未恢复）** |
| 17:03:31 | 关机→开机（快速启动） | 1 | **拔掉**（17:02:51 → 17:03:30 插回） | 亮 | 1 Gbps | OK |
| 17:04:40 | 重启 | 0 | 插着 | 亮 | 1 Gbps | OK |

后续样本（17:16–18:03，4 次启动）：17:16、17:20 故障（AC 插着关机）；17:56/17:58/18:03 正常（18:01 拔 AC 关机）。
累计 11 次启动 4 次故障（≈36%），**间歇**；插 AC 关机有故障也有正常，拔 AC 关机 2/2 正常。

要点：
- 插 AC 关机进入现代待机（`Kernel-Power 42/107`），不是 S5；PHY 电源域不断电。
- 快速启动恢复后故障（E19）；随后的冷启动未清除，与 E14“重启可靠”冲突。
- 17:01:33→17:03:31 是否拔插网线未记录；记录器已修复断链速率显示与启动方式自动判定。
- 矩阵必须记录关机时 AC（`Kernel-Power 105` → `AcBeforeBoot`）；数据在 `data/boot-probe.csv`（不公开）。

#### P0 对照实验（进行中）

已把 `HiberbootEnabled` 1 → 0（回滚：改回 `1`），用于回答“插着 AC 时能否真正关机”。

操作：**插着 AC** 关机 → 观察电源指示灯是否熄灭 → 开机 → 打开记录器保存。

| 观察 | 结论 |
|---|---|
| 灯灭 + `BootType=0` + 网口正常 | 快速启动是根因，P0 成立，方案锁定为“关闭快速启动 + 开机自检” |
| 灯亮 + `BootType=0` | 平台/EC 不会断电，软件无法复位 PHY；主路径只能是设备级复位 + 指引“拔 AC 关机” |
| 灯亮 + `BootType=1` | 连冷启动都没发生，问题在 EC，软件只能预防与指引 |

采集方式（开发工具；在 cmd.exe 中**逐行**执行，`#` 开头的是注释，不是命令，不要粘贴）：

```bat
cd /d "E:\rog repair"
powershell -NoProfile -ExecutionPolicy Bypass -File "E:\rog repair\tools\boot-probe.ps1" -Install
REM 按矩阵重启若干次；每次开机后观察路由器端口灯
powershell -NoProfile -ExecutionPolicy Bypass -File "E:\rog repair\tools\boot-probe.ps1" -Report
powershell -NoProfile -ExecutionPolicy Bypass -File "E:\rog repair\tools\boot-probe.ps1" -Uninstall
```

不装任务时也可手动采集：`-Note "shutdown->on"`、`-Note "restart"`、`-Note "sleep-wake"`、`-Note "hibernate-wake"`。
`LastShutdown` 列自动区分上一次是“关机”还是“重启”（解析 1074 事件），用于核对实验分组。

人工标注用 `tools/BootProbe.exe`（GUI）：打开即采集当前状态，选“启动方式 + 路由器灯”，保存到 `data/probe-ui.csv`；与自动记录按 `BootTime` 合并。

---


## 复现附录（采集命令）

```powershell
# 硬件与系统
Get-CimInstance Win32_ComputerSystem | Select Manufacturer, Model
Get-CimInstance Win32_BIOS | Select SMBIOSBIOSVersion, ReleaseDate

# 网卡与链路
Get-NetAdapter | Select Name, InterfaceDescription, DriverVersion, LinkSpeed, Status, MediaConnectionState, PnPDeviceID
Get-NetAdapterAdvancedProperty -Name '以太网' | Select DisplayName, DisplayValue, RegistryKeyword

# 快速启动
(Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power').HiberbootEnabled
powercfg /a

# 启动类型
Get-WinEvent -FilterHashtable @{ LogName='System'; ProviderName='Microsoft-Windows-Kernel-Boot' } -MaxEvents 5 |
  ForEach-Object { [xml]$x = $_.ToXml(); "$($_.TimeCreated) $($_.Id) " + (($x.Event.EventData.Data | % { "$($_.Name)=$($_.'#text')" }) -join ' ') }

# 厂商 WMI 可用性
Get-CimClass -Namespace root\wmi -ClassName AsusAtkWmi_WMNB
Invoke-CimMethod -Namespace root\wmi -ClassName AsusAtkWmi_WMNB -MethodName DSTS -Arguments @{ Device_ID = [uint32]0x00010011 }

# 设备重启
pnputil /restart-device "PCI\VEN_10EC&DEV_8168&SUBSYS_205F1043&REV_15\01000000684CE00000"
```

---

