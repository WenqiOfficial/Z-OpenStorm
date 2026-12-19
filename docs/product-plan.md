# Z-OpenStorm 产品与开发规划

2026 年 12 月 2 日 · 单卡首版开发基线

下一轮 WinUI 左侧导航、五页交互和实施顺序见[桌面界面改版规划](interface-plan.md)。

Z-OpenStorm 采用 C#、.NET 10 LTS 和 WinUI 3，面向 Windows 10 和 Windows 11 x64。首阶段围绕现有的 **索泰 RTX 2080 Ti 至尊 Plus OC（N515C-1007）** 开发和验收。第一个可用版本应能在这张卡上单独把 Logo 调成暖白，点一次撤销恢复原色，也能看到 GPU 温度和各风扇通道的转速。手动调速与温控曲线沿用 FireStorm 的操作方式，预留在同一风扇页。有其他板卡可实测时再扩展设备档案。[测试状态与实卡读数](testing-status.md)

## 一、现有成果如何进入产品

| 已有资产 | 已经知道什么 | 产品中的用途 |
| --- | --- | --- |
| 六套 FireStorm 样本、协议目录与 SKU 矩阵 | 覆盖 GTX 10、20 系专版 EARLY3、RTX 20/GTX 16 共用包和 RTX 30、40、50。EARLY3 对应基准卡使用的 `FireStorm_V3.0.0.001C-47`，Z-ELVES 是其智灵灯效功能名。当前目录有 29 个协议或辅助接口条目、119 条事务记录。 | 为识别器、编解码器和回归用例提供依据。用控制器回读、板卡身份和逐项验证结果决定每张卡可以使用哪些功能。[分类判定](../official_drivers/rgb_reverse/09_classification.md) · [协议目录](../official_drivers/rgb_reverse/catalog/protocols.yaml) · [事务表](../official_drivers/rgb_reverse/catalog/transactions.csv) |
| 目标卡的实测与更正记录 | `10DE:1E07 / 19DA:2513`，实读 `N515C-1007`，测试记录所载 VBIOS 为 `90.02.17.40.1C`，显示驱动为 `617.42`。`0x92/A0` 写 30 字节、读 32 字节，含两组、每组三条记录。负载组中区域 0 对应 Logo，区域 1 对应顶部风扇圈，区域 2 没有连接可控灯珠。待机组的物理映射仍需逐区看灯确认。 | 建立第一个正式设备档案。旧笔记中 `N515C-1000` 和 `0x90` TLV 的目标卡推断已被后来的实测纠正，须纳入反例测试。[板卡档案](../official_drivers/rgb_reverse/catalog/sku_protocols.yaml) · [实卡识别与目视结果](../official_drivers/rgb_reverse/evidence/67_n515c_1007_visual_confirmation.md) · [双组实测](../official_drivers/rgb_reverse/evidence/68_idle_active_record_groups.md) |
| Python 控制器与历史快照 | 已有自动和手动识别、常亮、颜色输入、记录回读、恢复、负载跟随、音频跟随和模拟设备。离线回归、结构自检和研究文档审计均有复跑记录。 | Python 保留为对照实现。把首张卡的真实快照、协议字节、异常响应纳入 C# 测试，在没有显卡的开发机和 CI 上也能运行。[参考控制器](../official_drivers/rgb_reverse/implementation/controller/) · [六条记录的真实快照](../work/scratch/n515c_1007_idle_active_20261115.json) · [回归结果](testing-status.md) |
| 风扇、灯效与其他代际 | 基准卡实读到 GPU 核心温度和两个驱动通道的 RPM。六套 FireStorm 样本的散热控制均指向 NVAPI。通道与实体风扇的对应关系、调速和驱动自动接管还需验证。部分灯效名称也待实物核对。 | 首发按通道显示转速。设备档案逐项登记灯控、风扇监测及以后可开放的控制方式。[风扇矩阵](../official_drivers/rgb_reverse/04_fan_matrix.md) · [灯效分派](../official_drivers/rgb_reverse/evidence/72_n515c_effect_dispatch.md) |

Visual Studio 解决方案已在仓库根目录建立。C# 工程嵌入一份六区快照，测试直接引用本项目的核心与 Windows 后端。厂商程序、固件、反编译输出和代理 DLL 作为本地研究材料。发布包使用项目自己的实现、原创灯区示意图和运行库。[模块定义与实际进度](modules.md)

## 二、首版范围与后续版本

| 交付 | 面向用户的能力 | 完成标准 |
| --- | --- | --- |
| 首个实卡 Alpha | 自动识别目标卡，显示 GPU 温度和两路 RPM，读取两套灯光设置。可手动启用负载组并编辑 Logo 与顶部风扇圈，支持常亮、自选颜色、HEX、亮度、单区熄灯、应用和撤销。 | 普通用户权限下能看见两个通道独立刷新。C# 应用可独立完成灯光读、改、核对、恢复。关掉顶部风扇圈后，Logo 仍按原设置显示。 |
| 单卡公开测试版 v0.1 | 增加本地预设、待机与负载方案、手动切换与自动跟随、Shine / Dance 音频律动、托盘及设备诊断。风扇页提供只读监测，诊断中可查看 P-State。 | 待机映射与公开的灯效通过实物复核，验证传感器中断和恢复。同一 x64 发行包在约定的 Windows 10 环境完成启动验收，随包给出已测系统、驱动和功能。 |
| 首发后的风扇控制 | 先在现有基准卡上核对实体通道、固定占空比与恢复自动控制，再评估温控曲线的执行方式。 | 每种模式分别完成响应范围、转速反馈、传感器失效与自动接管验证，再开放相应控件。 |
| 后续兼容版本 | 根据可借到的卡和用户报告扩展 GTX 10 的 legacy、GTX 16 / RTX 20 / 30 的 Turing 或 Spectra，以及 RTX 40 / 50 的块写与提交路径。 | 兼容表按「具体板卡、控制器、驱动版本、已验证功能」发布，逐项记录识别、回读和可见效果。 |
| v1.0 稳定版 | 用同一发行包装配已验证的设备档案，支持版本升级、预设迁移和本机恢复。 | 在公开列出的板卡上复测承诺的灯控、监测与风扇功能。覆盖配置迁移、驱动重启和休眠恢复。多卡选择先用模拟设备回归，实物结果按实际取得的硬件补录。 |

超频、电压、固件升级、旧版局域网控制、外接 HID 和 OpenRGB 集成各自需要独立的使用场景与验证资源，放入后续立项清单。板载动态灯效按区域配置，由固件展开。首张卡的编辑器以区域为最小单位。

## 三、用户界面与操作

**默认打开灯光页。** 单卡用户直接看到显卡型号和一张原创的位置示意图，多卡时型号变为设备选择器。已确认的 Logo 和顶部风扇圈能在图上直接点选，两者也有可用键盘操作的名称按钮。顶部只放能取到的温度与转速，驱动版本、PCI 身份和控制器详情在设备面板查看。

**点选灯区即可调色。** 点 Logo 后出现这个区域的色块、颜色输入、亮度以及适用的效果参数。拖动颜色时只更新图上的预览，「应用」提交一次并核对回读，随后在原位置给出「撤销」。整卡灯光开关放在显卡标题旁，单区开关放在区域编辑器里。整卡已熄灯时可以先编辑草稿。

**「待机 / 负载」选择正在编辑的方案。** 「跟随显卡负载」设在输出控制中，手动切换是独立动作。当前输出组缺少可靠回读，手动操作后可显示「已请求切换到待机」。设置记录核对成功时才显示「已保存」。在待机组完成灯位复核前，诊断视图使用逻辑区域编号。

**风扇页按通道显示读数。** 首发显示 GPU 温度（°C）以及「通道 1」「通道 2」各自的 RPM。有效零值显示 `0 RPM`，采样中断时读数变为 `—`，辅助技术可读出「暂不可用」。驱动的目标百分比在诊断中单列。读数下方为后续已验证的控制模式预留布局。选择「手动」后可按通道拖动百分比滑块，选择「曲线」（FireStorm 的 Advanced）后可编辑温度与占空比节点，选择「自动」可交还驱动控制。[样本风扇矩阵](../official_drivers/rgb_reverse/04_fan_matrix.md) · [索泰 FireStorm 操作说明](https://www.zotac.com/node/891266?l=en)

**预设放在灯光页，兼容性信息放在设备页。** 用户可以在调好颜色的位置保存或切换命名预设。对于识别出 GPU 但尚缺灯控档案的型号，设备页提供「导出兼容性报告」。报告列出板卡身份、控制器响应、驱动和应用版本以及失败阶段，由用户在本地预览和保存。

**仅在需要跟随时使用托盘。** 普通常亮设置完成即可退出。启用负载或音乐跟随时可选择在托盘运行，托盘提供暂停与完全退出。完全退出时停止采样、轮询和发送。静音、播放设备切换、驱动重启各有对应的可恢复状态。界面跟随系统浅深色、高对比度和减少动画设置，保留键盘焦点，颜色选择同时显示名称或 HEX。布局验收覆盖 100%、150%、200% 缩放。[Windows 无障碍交互](https://learn.microsoft.com/en-us/windows/apps/design/accessibility/accessibility-overview)

## 四、技术选型与工程边界

| 组件 | 建议 | 主要责任 |
| --- | --- | --- |
| `ZOpenStorm.App` | WinUI 3、XAML、C#，原生控件与独立的设备会话 | 窗口、设备图、预设、托盘、可访问性。界面线程处理交互和绘制，设备发现与操作在后台执行。 |
| `ZOpenStorm.Core` | 纯 .NET 10 类库 | 设备身份与能力、灯区、两套灯光方案、操作顺序、帧编解码、回读判定、失败恢复。传感器样本保存时间、GPU 温度、通道 ID、RPM、可选百分比与有效状态。通过接口使用硬件与时钟，支持模拟设备。 |
| `ZOpenStorm.Hardware.Windows` | x64 用户态互操作，通过系统 NVIDIA 驱动加载 `nvapi64.dll`，用 Windows Core Audio 读播放端点峰值 | 枚举物理 GPU、采集传感器、封装 NVAPI 结构与返回值，执行对应设备的 I²C 事务。集中维护 Ex 入口与已验证的驱动适配。 |
| 测试与诊断入口 | 测试工程加一个复用同一核心的开发 CLI | 无卡回放、协议字节对照、ABI 自检、实机只读诊断和导出。手选协议及原始事务留在开发工具，普通界面自动选择适配方式。 |

WinUI 3 提供原生 XAML 控件、Fluent 样式与高 DPI 呈现。工程使用 .NET 10 LTS、SDK `10.0.404`、`Microsoft.WindowsAppSDK.WinUI 2.7.0` 与 Windows SDK BuildTools `10.0.26100.9457`。本机已用工作区内的 SDK 完成构建、发布和原生窗口测试。系统安装的 IDE 是 Visual Studio Community 2022，工程面向支持所选 SDK 的 Visual Studio 2026，IDE 内 F5 单列验收。[WinUI 3](https://learn.microsoft.com/en-us/windows/apps/winui/winui3/) · [.NET 支持周期](https://dotnet.microsoft.com/en-us/platform/support/policy) · [工具链版本对应表](https://learn.microsoft.com/en-us/dotnet/core/porting/versioning-sdk-msbuild-vs)

**Windows 10 x64 是首发目标。** 工程下限定为 Windows 10 1809（Build 17763）。Windows App SDK 2.x 列出 1809，.NET 10 的 Windows 10 支持范围包含 Enterprise LTSC 2019（1809）。WinUI 工程的 `TargetPlatformMinVersion` 和 `SupportedOSPlatformVersion` 对齐到 `10.0.17763.0`，编译可用较新 Windows SDK。较新的系统 API 先检查可用性，Windows 10 使用原生系统画刷。另将 Windows 10 22H2（Build 19045，Home/Pro）列为项目自行验证的兼容目标，微软当前的 .NET 10 客户端支持表仅列 Windows 10 的特定 Enterprise/LTSC 版本。[Windows App SDK 支持表](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/support) · [.NET 10 平台矩阵](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md) · [编译目标与最低运行版本](https://learn.microsoft.com/en-us/dotnet/standard/frameworks#support-older-os-versions)

首个公开测试包采用自包含 x64 ZIP，携带 .NET 和 Windows App SDK 运行组件，复用系统显示驱动。为支持 1809，保留 Windows App SDK 的免注册 WinRT 激活初始化。在干净的 1809 LTSC 和 22H2 环境，以普通用户解压同一份包，验收启动、无卡页面、缩放和退出。显卡识别、灯控和监测按实际的「系统构建 + 驱动 + 板卡」单列记录。稳定发行阶段再根据升级需求决定是否提供签名 MSIX。[自包含部署](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps) · [1809 的启动要求](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/project-properties) · [测试状态](testing-status.md)

### 与硬件交互的四个决定

1. **把每项能力绑定到实物。** 用 PCI 设备及子系统 ID、物理适配器位置、VBIOS 信息和控制器实际回读建立身份。设备档案分别登记记录读写、物理灯区、输出切换、音频及风扇能力。启动先枚举设备，仅对匹配的候选执行已知版本和记录选择事务。目标卡查询需要先发选择帧再读，启动过程只做识别和加载已有设置。驱动重载、睡眠唤醒或切卡后重新绑定设备，再接受修改。
2. **每张卡串行执行完整事务。** 在用户会话中运行一个应用实例，窗口与托盘共用硬件会话。开发 CLI 和应用写入同一张卡时使用同一设备互斥锁。「选择记录 → 等待 → 读取」整体占用设备队列，应用及回读优先于音频更新。排队的音频只保留最新电平。NVAPI 的 x64 结构大小和偏移加入回归测试，尤其是 `NV_I2C_INFO_V3` 的 `0x40` 字节。目标卡使用普通权限已验证的 Ex 路径，原生接口缺失或设备失联时返回能力状态并结束当前操作。[I²C 传输结构](../official_drivers/rgb_reverse/schemas/i2c_transport.md) · [参考实现](../official_drivers/rgb_reverse/implementation/controller/zotac_rgb_core.py)
3. **预设和恢复快照各有用途。** 预设用版本化本地 JSON 保存颜色、效果及适用能力。首次修改前保存本卡六条原始记录、设备身份和时间，每次应用另留受影响记录的修改前状态。单区关闭使用该区的零亮度，整卡开关走独立操作。回读只对协议定义的可比字段做匹配，目标卡的固件会重写 `B2`。多区应用中断时，记录已完成与结果不明的区域，重连后重读并提供针对实际变化的恢复。旧快照可直接用于回放，实卡恢复前另核对来源和板卡身份。快照用于恢复区域配置，输出组等瞬时请求单独记录。[目标卡开关与回读](../official_drivers/rgb_reverse/implementation/controller/test_zotac_rgb_core.py) · [历史快照格式](../work/scratch/n515c_1007_records_20261114.json)
4. **固件渲染灯效，主机提供负载与声音输入。** `B4` 选择要编辑的记录组，`A2` 请求控制器输出哪一组。开启负载跟随后，每秒查询 GPU P-State，P8 选待机，其余有效状态选负载，只有需要切换时才请求。音乐跟随从系统默认播放端点读取峰值，按参考实现约每 10 ms 采样。Shine 改变亮度，Dance 改变尾迹长度。`A3` 是全卡共用的量，使用这两种效果的灯区共享同一音频电平。目标卡高频 `A3` 专用 33 kHz，常规版本和记录操作沿用 100 kHz。识别到 FireStorm 同时运行时提示冲突并暂停自动写入，避免两个程序争用。停止音乐跟随后保留最后成功发送的电平。[负载轮询](../official_drivers/rgb_reverse/evidence/69_pstate_a2_host_polling.md) · [固件效果](../official_drivers/rgb_reverse/evidence/72_n515c_effect_dispatch.md) · [总线速度对照](../official_drivers/rgb_reverse/evidence/74_a3_i2c_speed_root_cause.md) · [Core Audio 峰值 API](https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nf-endpointvolume-iaudiometerinformation-getpeakvalue)

### 风扇监测与控制扩展

Windows 后端通过 `NvAPI_GPU_GetThermalSettings` 读取 GPU 核心温度，在基准卡上通过 `NvAPI_GPU_ClientFanCoolersGetStatus` 读取每个 `CoolerId` 的 `CurrentRpm`。页面按可用通道绑定，同一物理 GPU 的不同视图共享采样。通道消失或驱动重载时使旧样本失效，重新枚举并绑定。目标卡上的单值 `NvAPI_GPU_GetTachReading` 返回 `NVAPI_NOT_SUPPORTED`。[实卡采样与接口对照](testing-status.md)

设备档案分别声明温度读取、转速读取、手动占空比、温控曲线和恢复自动控制。后续的控制命令按 GPU 和通道寻址，曲线节点存温度（°C）和目标占空比（%）。EARLY3 样本已有 NVAPI 散热控制接口证据，手动写入路径、曲线由驱动执行还是主机跟随、各通道支持的范围仍须分别确认。首版监测只依赖读取接口。[FireStorm 风扇矩阵](../official_drivers/rgb_reverse/04_fan_matrix.md)

## 五、开发顺序与验收

以下按一名开发者和现有基准卡估算有效开发日。等待目视反馈、准备 Windows 10 映像和安排实机测试的时间单独计算。

| 阶段 | 交付与验收 | 估算 |
| --- | --- | --- |
| M0 · 可复现工程 | 建解决方案，锁定工具链和 Windows 10 下限，整理精选测试输入。无卡 CI 完成构建与回放，交互式 Windows 会话用真实快照打开 WinUI 页，在干净的 Windows 10 环境首次启动自包含包。 | 2–3 天 |
| M1 · C# 设备读取 | CLI 与 GUI 共用设备枚举、ABI 自检、身份校验、双组读取和只读监测。对照 Python 读取六条记录，在基准卡读到 GPU 温度及两个通道的 RPM。回放通道顺序改变、有效零值、读数丢失与驱动重连。 | 2–3 天 |
| M2 · 第一版可用灯控 | 连通图上选区、预览、应用、回读和撤销。显式请求输出负载组，实测 Logo 改色、顶部风扇圈单独熄灭、重开应用读取原设置。模拟第二条记录写入失败并恢复已改区域。交付内部 Alpha。 | 3–5 天 |
| M3 · 智灵与日常使用 | 补待机组逐区目视确认、预设、手动输出、负载跟随、Shine / Dance 和托盘。验收静音、播放端点切换、睡眠恢复、连续运行及与 FireStorm 共存时的退出路径。 | 4–7 天 |
| M4 · 单卡公开测试版 | 在基准卡验收灯控、风扇监测、设备报告与可访问性。在 1809 LTSC 和 22H2 启动同一发行包，核对无卡状态。发布物附带按系统、驱动和板卡记录的测试清单。 | 3–5 天 |
| M5 · 扩展 | 优先用现有卡验证风扇控制。取得其他板卡后再采集设备身份、快照和目视结果，补相应的兼容条目。 | 随实卡安排 |

上表保留立项时的一人开发估算。到 2026 年 12 月 2 日，单卡 Alpha 已完成实卡灯光修改、撤销、温度与双通道 RPM 验收。余下工作优先做待机灯位目视确认、Windows 10 双版本部署和长时间跟随，再决定公开测试版的发布时间。[当前执行顺序](modules.md) · [验收记录](testing-status.md)

**公开测试前的验收场景**

- **灯光正确性。** 用相同输入对照 Python 和 C# 的记录字节、时序与回读比较规则。实际查看待机与负载下各个已发布灯区，分别验证单区熄灯、整卡开关、关闭软件、重新打开与断电后的实际行为。
- **运行稳定性。** 至少做一次 30 分钟的真实音频跟随，期间切换播放端点、静音并恢复，记录传输错误和恢复时间。再测睡眠唤醒和驱动句柄失效，确认旧队列不会写向重新枚举的另一张卡。只使用静态灯光且监测面板关闭时，应有零次周期性灯控写入。
- **用户体验。** 首次使用者能在没有教程的情况下选中 Logo、应用一种颜色、撤销，键盘也可完成同一任务。能区分「草稿」「记录已保存」「已请求切换」。在模拟器里将设备响应延迟两秒，窗口应仍可操作，用户可以取消等待。传感器无读数时显示不可用，只有返回真实零值才显示 `0 RPM`。
- **只读监测。** 对照同一设备的驱动读数核对温度、两个通道 ID 和 RPM 单位。用模拟设备复现单通道掉线和读数恢复，检查打开、切页、退出的调用记录中风扇设置命令为零。

**后续开放风扇控制的条件。** 在对应驱动和实卡上确认通道与实体风扇、有效调速范围、RPM 和温度反馈，实测切回自动、正常退出、传感器失联与进程异常终止后的接管行为。曲线还要验证跨温度节点后的实际响应和执行方。将测试结果填入对应板卡的能力记录后再开放该模式。[样本风扇矩阵](../official_drivers/rgb_reverse/04_fan_matrix.md) · [测试状态](testing-status.md)
