# 温度哨兵 TempGuard

Windows 桌面常驻托盘的轻量 CPU / GPU 温度监控小工具：实时温度卡片、温度走势曲线、超标提醒与报警记录。C# WinForms，免安装单文件。

## 功能

- **温度卡片**：CPU / GPU 当前温度、本次峰值、占用率，GPU 额外显示显存占用；绿＝正常、黄＝偏高、红＝危险。
- **走势曲线**：CPU（绿）/ GPU（蓝）最近 150 个采样点，右端为最新，量程自动缩放。
- **托盘图标**：温度直接画进托盘图标（上半 CPU、下半 GPU），按系统图标尺寸 1:1 点阵绘制，不缩放；悬停显示 `温度哨兵 CPU xx°C · GPU xx°C`。
- **超标提醒**：越过危险阈值弹出托盘气泡、播放提示音（可关），并写一行报警日志到 `%APPDATA%\TempGuard\alerts.csv`；同一部件报警后锁住，回落到阈值以下 4°C 才重新武装。
- **设置**：CPU / GPU 警告与危险阈值、采样间隔、提示音、开机自启、置顶 / 悬浮。
- **单实例**：互斥量 `TempGuard_SingleInstance_v1`，重复双击只唤出已有窗口。

## 数据源

- **CPU**：`LibreHardwareMonitorLib` 读 Intel MSR，取 `CPU Package`；读不到时取 `Core Max`，再不行回退 ACPI 热区（界面标注“ACPI 估算”）。底层通过 **PawnIO 内核驱动**访问 MSR。
- **GPU**：直接调 NVIDIA `nvml.dll`（System32 自带），不起 `nvidia-smi` 子进程；NVML 不可用时才退回 `nvidia-smi` csv。
- **兜底**：LHM 拿不到时退到 ACPI 热区，仅作保底并标注“ACPI 估算”。

## 构建

无需 Visual Studio，用系统自带的 .NET Framework 4 编译器即可（仅支持 C# 5 语法，不要用字符串插值、`?.`、`??=`、`nameof`、`out var`）：

```powershell
.\build.ps1
```

### 依赖说明

- 编译前需要把 `LibreHardwareMonitorLib.dll` 放到 `lhm\` 目录（可从 LibreHardwareMonitor 源码编译或 Releases 获取）；该第三方二进制未随本仓库上传。
- 运行时需要 **PawnIO 内核驱动**（CPU 温度必需）。程序启动自检设备 `\\.\PawnIO`：未装时弹窗询问，同意后优先用程序目录内的 `PawnIO_setup.exe` 离线包，再走镜像下载；下载或安装失败时程序继续运行，CPU 只显示 ACPI 估算值。
- GPU 温度依赖 NVIDIA 驱动自带的 `nvml.dll`。

## 配置文件

| 文件 | 位置 |
| --- | --- |
| 配置（阈值 / 间隔 / 提示音 / 置顶 / 自启） | `%APPDATA%\TempGuard\settings.json` |
| 报警日志 | `%APPDATA%\TempGuard\alerts.csv` |
| 驱动安装排查日志 | `%TEMP%\TempGuard-pawnio.log`（只记录失败与安装步骤，可随时删） |

删掉 `settings.json` 重启即可恢复默认。

## 目录结构

```
tempguard/
├── build.ps1              # 一键编译脚本
├── README.md
├── .gitignore
├── lhm/                   # LibreHardwareMonitorLib.dll（第三方二进制，不入仓库）
└── src/
    ├── Program.cs         # 硬件采样 / 托盘图标 / 曲线 / 报警 / 主窗口 / 设置窗
    ├── Extras.cs          # PawnIO 驱动检测、询问、自动下载安装
    ├── Installer.cs       # 自解压安装器（路径选择 / 快捷方式 / 卸载登记）
    ├── app.manifest       # requireAdministrator + 每显示器 DPI
    ├── installer.manifest # 安装器清单（asInvoker）
    └── make_installer_icon.ps1  # 图标生成脚本
```

## 已知限制

- **必须管理员运行**：普通权限下 LHM 读不到 MSR，会退回 ACPI 估算（GPU 不受影响）。
- 托盘图标只有 16×16（96 DPI 下的系统尺寸），只放两位 / 三位数字，不带 ° 和 C；精确读数看面板。
- 峰值、曲线是运行期内存数据，重启清零。
- 任务栏只显示 CPU、GPU 两者中较高的那个温度；分项看面板。

## 说明

传感器读数为第三方公开数据，仅供个人参考；驱动与传感器字段可能随时调整，某部件显示异常时先检查 PawnIO 驱动是否加载。
