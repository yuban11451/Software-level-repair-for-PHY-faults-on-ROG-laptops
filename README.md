# ROG 网口修复（RogLanFix）

**当前版本：v1.2.0**

> **这是软件缓解，不是硬件修复；不保证在你的机器上有效。**
> 本工具只能在软件层“阻止进入坏状态”或“触发 PHY 重新初始化”，不能修复 PHY、供电或 EC 层的硬件缺陷。
> 不联网、不上传日志、不收集遥测。

针对部分 ROG 笔记本（验证机型：ROG Strix G614JV / Realtek RTL8168）在开机后有线网口不建链的问题：`LinkSpeed=0`、`MediaConnectionState=Disconnected`、对端路由器端口灯灭。

## 现象

- 开机（冷启动 / 重启）后网口不工作，路由器端口灯灭；
- 拔掉所有连接设备、重新插拔网线后可能恢复；
- 重装/更换驱动版本无效；
- Windows 事件日志默认不记录故障。

## 原理

- 故障在 PHY 层：对端收不到链路脉冲，与 Windows 是否“显示连接”无关；
- 软件能做的只有两类动作：
  - **L2 重协商**：`*SpeedDuplex` 100M → Auto，强制 PHY 重新建链；
  - **L3 设备级复位**：`pnputil /disable-device` + `/enable-device`，重跑设备启动序列；
- 开机故障常需多轮复位：本机实测开机路径 **L2 0/5、L3 2/5**，因此服务在启动自检时按 **L3 → L2**，运行期恢复 **L2 → L3**；
- 本机无用户态 EC/WMI 通道，无法“重跑 EC 初始化”，也不修改驱动。

## 限制

- 软件**无法区分**“网线没插”与“PHY 死了”：两者都是 `0 bps` + `Disconnected`；
- 复位可能连带关闭 Wi-Fi 无线电；工具会在修复后检查 `WlanSvc` 与无线电状态；
- 开机故障可能持续 1–3 轮复位（约 30–90 秒）；
- 非 Realtek 网卡不执行 L2 属性写入，只做通用检查；
- 不自动重启、不自动关机、不改 BIOS/EC。

## 用法

| 命令 | 作用 |
|---|---|
| `RogLanFix.exe --diagnose` | 采集快照，输出到 `%ProgramData%\RogLanFix\reports\` |
| `RogLanFix.exe --fix` | 执行修复阶梯；链路正常时不做任何事 |
| `RogLanFix.exe --fix --force` | 强制执行阶梯（验证用） |
| `RogLanFix.exe --fix-l2` | 只执行 L2（供托盘重试使用） |
| `RogLanFix.exe --watch [--assume-cable]` | 常驻监控；未声明 `--assume-cable` 时断链也不动作 |
| `RogLanFix.exe --install` | 安装服务 `RogLanFixSvc`（自动启动）+ 托盘登录任务 |
| `RogLanFix.exe --uninstall` | 删除服务与计划任务 |
| `RogLanFix.exe --restore` | 回滚本工具做过的修改 |

- 服务 `RogLanFixSvc`：SCM 自动启动，启动后立即做一次启动自检（断开则跳过去抖，直接 L3→L2）；**开机 2 分钟内且无 Wi-Fi 时执行一次预防性 L3 复位**（开机时复位网卡）；之后每 2 秒采样，连续断开 4 秒判定故障；**Wi-Fi 已连接时暂停自动修复**（避免有网时复位网卡），Wi-Fi 断开或无网络时恢复；
- 托盘 `RogLanFixTray.exe`：登录启动，仅作 UI（状态 / 双击修复 / 打开控制面板 / 日志目录）；
- 控制台 `RogLanFixCtl.exe`：单文件 WinForms，显示链路、速率、服务与日志尾；支持**开机自启**开关与**卸载**；
- 日志：`%ProgramData%\RogLanFix\logs\`，按天滚动；
- 修复过程有全局互斥（`Global\RogLanFixRepair`），手动与托盘不会并发。

## 安装

运行 `RogLanFixSetup.exe`，点「安装」：

- 复制到 `C:\Program Files\RogLanFix`；
- 注册服务 `RogLanFixSvc`（自动启动）与托盘登录任务；
- 创建开始菜单快捷方式（控制台 / 卸载）；
- 在「设置 → 应用 → 已安装的应用」中登记。

卸载：设置 → 应用 → RogLanFix → 卸载，或运行
`"C:\Program Files\RogLanFix\RogLanFixSetup.exe" /uninstall`。

## 构建

需要 .NET Framework 4.x（系统自带 `csc.exe`），无需 Visual Studio、无需联网：

```bat
build.bat
```

生成 `RogLanFix.exe`、`RogLanFixCtl.exe`、`RogLanFixTray.exe`、`RogLanFixSetup.exe`。

## 回滚

```bat
RogLanFix.exe --uninstall
RogLanFix.exe --restore
```

`--restore` 会删除服务/任务，并确保 `*SpeedDuplex` 回到 `Auto`。

## 免责声明

本项目按“现状”提供，不附带任何明示或暗示的担保。使用本工具可能造成网络短暂中断、网卡复位、Wi-Fi 无线电被关闭等副作用；由此产生的任何后果由使用者自行承担。若故障持续，请拔掉电源适配器后关机再开机，或联系厂商售后。

## 许可证

Apache-2.0，见 [LICENSE](LICENSE)。

## 更多

- 设计、实验与证据：[AGENTS.md](agents.md)、[docs/EVIDENCE.md](docs/EVIDENCE.md)、[docs/EXPERIMENTS.md](docs/EXPERIMENTS.md)
- 术语：[GLOSSARY.md](GLOSSARY.md)
