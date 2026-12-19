# Z-OpenStorm 测试状态

截至 2026 年 12 月 3 日，当前发布包为 `0.2.0-alpha.1`。测试使用 Windows 11 x64 和索泰 RTX 2080 Ti 至尊 Plus OC。板卡的 PCI ID 为 `10DE:1E07 / 19DA:2513`，灯控器为 `N515C-1007`。[模块定义](modules.md) · [五页界面规划](interface-plan.md)

## 2026-12-03 · `0.2.0-alpha.1` 五页界面验收

| 项目 | 结果 |
| --- | --- |
| 发布包 | `Z-OpenStorm-0.2.0-alpha.1-win-x64.zip`，71,108,468 字节。SHA-256 `3DC3A72AE3B8010D61E048956243A16867B9DE46E1EBD274B647A2F93C8C8768`。检查解压目录中的 XBF、PRI、图标和许可证。 |
| 构建与自动化测试 | 五个工程均完成 Release 构建，0 警告、0 错误，26 项 MSTest 通过。 |
| 解压后桌面回归 | Windows 11 专业工作站版 x64，Build `26300.9974`。系统自带 Windows PowerShell 5.1 的 UI Automation 通过 57 项检查，覆盖五页切换、侧栏收展、主页模块及顺序持久化、共享灯光草稿、应用与撤销、有效零转速、手动方案保持、程序触发和退出恢复默认、报告预览、托盘唤回与正常退出。 |
| 窄窗口 | 620 DIP 下，主页以单列排列，灯区选择器置于编辑器上方。导航可拉出，菜单按钮与标题的边界无重叠。 |
| 程序规则与文件交互 | 自动切换回归从隔离演示配置加载规则，启动匹配的实际进程并核对颜色回读与退出后的默认方案。规则优先级、停用规则和手动保持有 MSTest 覆盖。UI Automation 已打开「添加程序」的原生文件选择器，锁屏会话中未完成文件提交。文件选取、规则编辑及方案导入导出仍需交互验收。 |
| 命令行诊断 | x64 ABI 自检通过，I²C 64 字节、温度 68 字节、风扇 1704 字节。回放完成六区读取、Logo 调色、输出请求及撤销。 |
| 基准卡采样 | NVIDIA 驱动 `617.42`。北京时间 19:34:59 读回六条灯光记录，GPU 59 °C，双路转速 773 / 0 RPM，驱动占空比 14% / 14%，GPU 占用率 6%，显存约 1244 / 11264 MiB，核心和显存 1950 / 7000 MHz，功耗 91.629 W，P0。 |
| 对照 | 同一 PCI 总线的 `nvidia-smi` 报告 GPU 6%、显存 1244 / 11264 MiB、频率 1950 / 7000 MHz。工具报告的 90.04 W 来自另一次采样。 |

### 最终发布包的实卡灯光事务

在「灯光 → 负载方案 → Logo」将亮度从 100% 减至 99%，应用后立即撤销。每个阶段由独立诊断进程采集六条原始记录。

| 阶段 | 北京时间 | Logo 亮度 | GPU 温度 | 两路转速 |
| --- | --- | ---: | ---: | --- |
| 修改前 | 19:52:42 | 100% | 60 °C | 1064 / 1039 RPM |
| 应用后 | 19:52:51 | 99% | 60 °C | 1087 / 1168 RPM |
| 撤销后 | 19:52:55 | 100% | 60 °C | 0 / 1190 RPM |

应用回读仅有目标亮度字节发生改变。修改前与撤销后的六条原始记录逐字节一致，拼接后的 SHA-256 为 `0909B1719BAB056CE77DE6887E42FC9DFF71304F51FAA3562C8ACDAA4308F5E1`。桌面性能页同时通过实卡温度和双路转速检查。

## 2026-12-03 · `0.1.0-alpha.1` 最终 ZIP 复验

| 项目 | 结果 |
| --- | --- |
| 发布包 | `Z-OpenStorm-0.1.0-alpha.1-win-x64.zip`，71,057,208 字节。SHA-256 `83E03B0D78745F59A7954510B8E93BC5861809FE27D21DFBB31BB77F704BA66F` |
| 解压后桌面回归 | Windows 11 专业工作站版 x64，Build `26300.9974`。从新的解压目录启动，用系统自带 Windows PowerShell 完成 25 项 UI Automation 检查。包含应用与撤销、预设、输出请求、托盘唤回、双路 RPM、报告预览，以及负载和音乐跟随同时启用时正常退出。 |
| 诊断 ABI 与回放 | I²C 64 字节、温度 68 字节、风扇 1704 字节。回放成功应用、请求输出并撤销。 |
| 实卡诊断 | 北京时间 18:17 只读复验 `N515C-1007`，读回六条记录，报告无采集错误。GPU 59 °C、通道 1 为 **0 RPM**、通道 2 为 **1070 RPM**。回放和实卡报告均包含 `AppVersion` `0.1.0-alpha.1`、系统版别 `ProfessionalWorkstation`、版本 `26H2` 和完整构建号 `26300.9974`。报告中的 `10.0` 是 Windows NT 内核版本。 |
| 构建与自动化测试 | 工作区 .NET SDK `10.0.404` 完成五项目 Release 构建，0 警告、0 错误。C# MSTest 23 项通过。 |

本机已验证 Windows 11，未找到可启动的 Windows 10 测试机或虚拟机。已安装的 Visual Studio 是 Community 2022 `17.13.4`。计划用与 `.NET SDK 10.0.4xx` 配套的 Visual Studio 2026 `18.11 LTSC` 验收 F5、测试资源管理器及 IDE 发布。[微软版本对应表](https://learn.microsoft.com/en-us/dotnet/core/porting/versioning-sdk-msbuild-vs)

## 实测环境

| 项目 | 2026-12-02 的记录 |
| --- | --- |
| 系统 | Windows 11 专业工作站版 x64，26H2，Build `26300.9974` |
| 显卡 | NVIDIA GeForce RTX 2080 Ti，PCI `10DE:1E07`，子系统 `19DA:2513`，本机总线 `00000000:05:00.0` |
| 驱动 / VBIOS | NVIDIA `617.42`，VBIOS `90.02.17.40.1C` |
| 灯控身份 | 历史实卡回读 `N515C-1007`，对应 FireStorm `V3.0.0.001C-47`（EARLY3）。[控制器记录](../official_drivers/rgb_reverse/evidence/67_n515c_1007_visual_confirmation.md) |
| 工具 | 工作区 .NET SDK `10.0.404`、MSBuild `18.9.15`、WinUI `2.7.0`、系统 `nvapi64.dll`。系统另装有 VS Community 2022 和 SDK `8.0.428`。历史对照采用 Python 3.11.9 x64、`nvidia-smi`。 |

## 2026-12-02 · C# 发布版实卡验收

从自包含发布目录启动 WinUI，在「负载方案 → Logo」将亮度从 **100% 调到 99%**，点击应用，随后撤销。每个阶段再由独立的 C# 诊断进程查询设备并回读两组各三条记录。显卡当时使用白色 Dance，测试只更改亮度。下表为北京时间。

| 阶段 | 时间 | Logo 亮度字节 | GPU 温度 | 通道 1 | 通道 2 | 驱动占空比 |
| --- | --- | --- | --- | --- | --- | --- |
| 修改前 | 14:17:36 | `64`（100%） | 63 °C | 942 RPM | 1049 RPM | 27% / 27% |
| 应用后 | 14:17:38 | `63`（99%） | 64 °C | 941 RPM | 1089 RPM | 27% / 27% |
| 撤销后 | 14:17:40 | `64`（100%） | 64 °C | 944 RPM | **0 RPM** | 27% / 27% |

三次均识别到 `10DE:1E07 / 19DA:2513`、`N515C-1007`、驱动 `617.42` 和 P0。将六个原始 32 字节记录按「组、区」顺序拼接后计算 SHA-256，修改前与撤销后均为 `0909B1719BAB056CE77DE6887E42FC9DFF71304F51FAA3562C8ACDAA4308F5E1`，应用后为 `EAD4DD760CC7B5AA56088C27927C17709E2349C5AFA409B63D00890A7CD1CDB1`。本次验收证明原始配置已完整恢复。人眼对颜色、亮度和待机灯位的判断另行登记。

首次查询曾遇到瞬态 `NVAPI -1`。Windows 后端已对身份、记录查询加入有限次数的完整重选与回读。打包验证也发现文件夹发布缺少编译后的 XAML 及 PRI，发布目标现已收集这些资源，并以发布目录中的 EXE 重跑验收。

### 软件与工程验收

| 项目 | 结果 |
| --- | --- |
| Visual Studio 解决方案 | 五个工程还原并构建。Release 构建 0 警告、0 错误。命令行 MSBuild 与原生 EXE 启动已测，VS 2026 内 F5 待测。 |
| C# MSTest | 23 项通过。覆盖真实六区快照、x64 ABI、身份反例、单区熄灯、跨会话撤销、部分失败、外部修改、快照身份、并发、预设、缺失与零 RPM、音频量化及忙时丢弃旧电平。 |
| x64 ABI 与独立诊断 | I²C 结构 64 字节，温度结构 68 字节，风扇结构 1704 字节。真实设备与嵌入式回放均可导出 JSON，`--demo --exercise` 已完成应用和撤销。 |
| WinUI 演示入口 | 从发布目录运行 Windows UI Automation。验证 HEX 草稿、选区、应用、切回、撤销、输出请求、负载和音乐跟随启停、两路 RPM、禁用的风扇控件及报告预览。 |
| WinUI 实卡入口 | 通过窗口提交与撤销上述单刻度修改，独立进程核对六区。风扇页显示 GPU 温度与两个通道。首次修改前的设备备份保存在用户本机。 |

## 复跑桌面验收

在 Windows x64 解压 ZIP。从仓库运行演示验收脚本，也可将脚本与解压目录一并复制到测试机。演示支持系统自带的 Windows PowerShell 5.1。将 `-AppPath` 指向解压后的实际路径。

```powershell
powershell.exe -NoProfile -File ./tools/test-desktop.ps1 -AppPath ./artifacts/publish/0.2.0-alpha.1/win-x64/ZOpenStorm.App.exe
```

实卡验收使用 PowerShell 7，在身份精确匹配的卡上执行一次可逆的 Logo 亮度调整。脚本先查询当前配置，已有待撤销记录或其他灯控窗口时会保留现场。结果目录保存 `before.json`、`applied.json`、`restored.json`。

```powershell
$diag = (Get-ChildItem ./src/ZOpenStorm.Diagnostics/bin -Recurse -Filter ZOpenStorm.Diagnostics.exe |
    Where-Object FullName -Match '[\\/]Release[\\/]' | Select-Object -First 1).FullName
pwsh ./tools/test-desktop.ps1 -VerifyHardwareLogo `
    -AppPath ./artifacts/publish/0.2.0-alpha.1/win-x64/ZOpenStorm.App.exe `
    -DiagnosticsPath $diag -EvidenceDirectory ./artifacts/validation/target-card
```

## 2026-12-02 · 温度与风扇只读采样

用同一物理 GPU 句柄读取核心温度和风扇状态。每次再按 PCI 总线地址调用 `nvidia-smi` 对照温度、目标转速百分比与 P-State。下表时间为北京时间。

| 采样时间 | GPU 核心温度 | 通道 1（RPM） | 通道 2（RPM） | `nvidia-smi` 温度 | `nvidia-smi` 目标转速 | P-State |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| 08:20:08 | 63 °C | 853 | 1041 | 63 °C | 25% | P0 |
| 08:20:10 | 63 °C | 850 | 1113 | 63 °C | 25% | P0 |
| 08:20:11 | 63 °C | 852 | 1175 | 63 °C | 25% | P0 |

- **温度**取自 `NvAPI_GPU_GetThermalSettings` V2。查询全部传感器，再从结果中取 `Target` 为 `NVAPI_THERMAL_TARGET_GPU` 的读数。三次调用均返回 `NVAPI_OK`。[NVIDIA 温度接口](https://docs.nvidia.com/nvapi/group__gputhermal.html)
- **转速**取自 `NvAPI_GPU_ClientFanCoolersGetStatus` V1。三次均返回 `NVAPI_OK` 和两个 `CoolerId`（1、2），表中 RPM 来自各项的 `CurrentRpm`。单值接口 `NvAPI_GPU_GetTachReading` 另测三次，均返回 `-104`，驱动解释为 `NVAPI_NOT_SUPPORTED`。两个通道与实体风扇的位置关系待目视核对。[只读结构与字段定义](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/master/LibreHardwareMonitorLib/Interop/NvApi.cs)
- **百分比**取自 `nvidia-smi` 的 `fan.speed`，表示驱动的目标转速百分比。驱动重连及长期采样仍待验证。[NVIDIA 对百分比的定义](https://docs.nvidia.com/deploy/nvidia-smi/index.html#fan-speed)

同日按下方命令复测，13:19:25 两个通道分别返回 1047 和 914 RPM。13:19:26 调用仍成功，两个通道分别返回 **615 和 0 RPM**，随后 `nvidia-smi` 报告 60 °C、21%、P0。这组结果可作为风扇页保留单通道有效零值的测试输入。实体风扇的停转状态待目视核对。

## 基准卡的其他证据

| 功能 | 验证方式 | 结果与待验证项 |
| --- | --- | --- |
| 双组灯光记录 | 2026-11-14 至 11-15 实卡读写与回读 | `0x92/A0` 写 30 字节、读 32 字节，待机和负载各有三条记录。已有可回放快照。[实卡快照](../work/scratch/n515c_1007_idle_active_20261115.json) |
| 实体灯区 | 2026-11-15 用户目视与回读对照 | 负载组区域 0 为 Logo，区域 1 为顶部风扇圈，区域 2 无可控灯珠。待机组已读出三个逻辑区域，逐区点亮仍待复核。[逐区记录](../official_drivers/rgb_reverse/evidence/68_idle_active_record_groups.md) |
| 负载、音乐跟随 | FireStorm 静态分析、Python 回归、历史实卡音频事务 | 已定位 P-State 与输出组的对应关系。高频音频包络曾在 33 kHz 连续 30 秒完成 2924 次写入，错误数为 0。正式应用的长时间运行、端点切换和退出待测。[负载跟随](../official_drivers/rgb_reverse/evidence/69_pstate_a2_host_polling.md) · [音频事务实测](../official_drivers/rgb_reverse/evidence/74_a3_i2c_speed_root_cause.md) |
| 手动调速、温控曲线 | FireStorm 样本静态分析 | 已有 NVAPI 散热控制接口证据。基准卡上的手动设置、曲线执行、通道对应关系和恢复自动接管均待实测，首版风扇页提供只读监测。[风扇矩阵](../official_drivers/rgb_reverse/04_fan_matrix.md) |
| 其他显卡 | 样本、协议与 SKU 目录 | 项目目前的实卡覆盖为上表所列的一张卡。新增型号时按具体板卡、控制器、驱动及功能登记。[板卡目录](../official_drivers/rgb_reverse/catalog/sku_protocols.yaml) |

## 2026-12-02 · 离线回归

Python 参考实现的 **69 项测试全部通过**，其中 RGB 核心 42 项、音频 19 项、P-State 8 项。CLI 帧与结构布局自检输出 `SELF-TEST OK`，研究文档与目录审计输出 `ERRORS 0`。在仓库根目录可复跑以下命令。

```powershell
python -B -X utf8 -m unittest discover -s official_drivers/rgb_reverse/implementation/controller -p 'test_zotac*.py'
python -B -X utf8 official_drivers/rgb_reverse/implementation/controller/zotac_rgb_cli.py --self-test
python -B -X utf8 work/scratch/audit_rgb_docs.py
```

<details>
<summary>复核基准卡的温度、目标百分比和分通道 RPM</summary>

从仓库根目录运行。第一条命令读取驱动和传感器信息。第二段使用工作区已有的 Python 参考实现加载系统 NVAPI，枚举显卡并查询各通道的转速。

```powershell
nvidia-smi --query-gpu=timestamp,name,pci.bus_id,pci.device_id,pci.sub_device_id,driver_version,vbios_version,temperature.gpu,fan.speed,pstate --format=csv
```

```powershell
Push-Location 'official_drivers/rgb_reverse/implementation/controller'
@'
import ctypes as ct
import os
from pathlib import Path
from zotac_rgb_core import NvApi

class FanReading(ct.Structure):
    _fields_ = [
        ("cooler_id", ct.c_uint32), ("rpm", ct.c_uint32),
        ("min_level", ct.c_uint32), ("max_level", ct.c_uint32),
        ("level", ct.c_uint32), ("reserved", ct.c_uint32 * 8),
    ]

class FanStatus(ct.Structure):
    _fields_ = [
        ("version", ct.c_uint32), ("count", ct.c_uint32),
        ("reserved", ct.c_uint64 * 4), ("fans", FanReading * 32),
    ]

assert ct.sizeof(FanStatus) == 1704
api = NvApi(str(Path(os.environ["SystemRoot"]) / "System32" / "nvapi64.dll"))
api.ensure_initialized()
read_fans = api._resolve(
    0x35AED5E8, [ct.c_void_p, ct.POINTER(FanStatus)],
    "NvAPI_GPU_ClientFanCoolersGetStatus",
)
for handle, name in api.gpus():
    status = FanStatus(version=ct.sizeof(FanStatus) | (1 << 16))
    result = read_fans(handle, ct.byref(status))
    if result != 0 or status.count > len(status.fans):
        raise RuntimeError(f"{name}: status={result}, count={status.count}")
    for fan in status.fans[:status.count]:
        print(f"{name}, CoolerId={fan.cooler_id}, {fan.rpm} RPM")
'@ | python -B -X utf8 -
Pop-Location
```

</details>

## 正式应用的待测矩阵

| 环境或功能 | 当前状态 | 下一次验收 |
| --- | --- | --- |
| Windows 11 x64 + 基准卡 | C# 发布版已完成 Logo 单刻度亮度应用、撤销、六区核对、GPU 温度和双通道 RPM | 以普通用户账户复测，目视核对待机灯位、颜色与动态效果。 |
| Windows 10 Enterprise LTSC 2019 x64，1809 / Build 17763 | 工程最低目标，部署待测 | 在干净系统用普通用户启动自包含 ZIP。运行演示回归，再用实卡入口检查无卡页面、缩放及退出。 |
| Windows 10 22H2 x64，Home/Pro / Build 19045 | 项目兼容目标，部署待测 | 在实际取得的版别上验收同一份 ZIP，记录版别、完整构建号、包版本、SHA-256 和逐项结果。 |
| Windows 10 + 基准卡 | GPU 通路待测 | 待有相应环境，登记该系统实际安装的 NVIDIA 驱动，验证识别、灯光回读、温度和 RPM。 |
| Visual Studio 2026 | 解决方案和发布配置已通过命令行验证，IDE 待测 | 打开 `Z-OpenStorm.slnx`，用 F5 运行演示，运行测试资源管理器，再通过 `win-x64` 配置发布并复验新 ZIP。 |
| WinUI 文件与桌面交互 | 演示规则触发、窄屏和底部导航已测试。原生文件选择后的完整流程、拖动排序、播放端点切换和高对比度待测。 | 在前台会话添加、编辑和排序规则，导出后再导入方案，检查主页拖动及键盘操作、高对比度和多档缩放。 |
| 传感器边界与恢复 | C# 回放已测有效零值、缺失、通道顺序及过期判定，实卡也读到单通道零值 | 实机检查睡眠唤醒、驱动重连和退出时停止采样。 |

Windows App SDK 2.x 将 1809 列为兼容下限。微软的 .NET 10 支持表包含 Windows 10 1809 Enterprise。Windows 10 22H2 Home / Pro 的 Z-OpenStorm 兼容性按发布包实测登记。后续每次复测保留日期、应用或参考实现版本、系统版别与构建号、板卡及驱动、测试方法、逐项结果和证据。[Windows App SDK 支持表](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/support) · [.NET 10 支持表](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md)
