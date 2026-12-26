# Z-OpenStorm

面向索泰显卡的 Windows 控制中心。首张适配卡为 RTX 2080 Ti 至尊 Plus OC。界面使用 C#、.NET 10 和 WinUI 3，显卡模型由 Direct3D 11 实时渲染。

[下载 Windows x64 预览版](https://github.com/WenqiOfficial/Z-OpenStorm/releases) · [硬件支持](docs/hardware.md) · [实测记录](docs/testing-status.md) · [贡献显卡模型](models/README.md)

![通用三风扇模型](models/front.png)

所有已识别的显卡默认共用一张三风扇模型。侧面、风扇和背板按板卡支持的灯区显示，缺少映射的灯带保持熄灭。上图为灯效示例。

## 使用

完整解压 ZIP，双击 `Z-OpenStorm.exe`。程序自带运行库，最低系统目标为 Windows 10 1809 x64。加上 `--demo` 参数可使用内置的六区灯光快照。

点击顶部读数查看对应趋势。侧栏切页保留各页滚动位置，主页的「风扇控制」直接定位到散热面板。右上角可切换设备方案或收起 3D 模型。模型滚出视野时暂停渲染，收起或最小化时释放场景。

| 页面 | 操作 |
| --- | --- |
| 主页 | 增删、拖动监控和灯光模块，查看温度、频率与转速 |
| 灯光 | 切换待机和负载组，编辑颜色、亮度、效果与方向，应用、撤销或跟随音乐 |
| 性能 | 查看趋势，按驱动能力调整风扇、P0 频率偏移、功耗上限和声学温度目标 |
| 配置 | 选存灯光、性能和散热策略，手动选择或按程序路径和优先级自动切换 |
| 设置 | 切换冰蓝、黑红、浅色或系统主题，管理启动与托盘、模型、采样、备份和诊断 |

### 灯光

- 主页只应用或保存当前灯区。灯光页默认选中实际输出组，主按钮会提交待机和负载两组中所有待应用的灯区。确认前可查看各组数量。
- 「应用并输出」会切换到正在编辑的方案。「预设与输出」中的「仅保存灯效」保留当前输出组。开启「跟随负载」后由显卡状态选择输出组。
- 七种预设色、全彩、自定义颜色与灯效分开选择。亮度为 0% 时选色会把草稿亮度恢复为 100%。随机、循环、彩虹会自动变色。Dance 和 Shine 需要开启「音乐跟随」并播放声音。
- 「整卡灯光」即时生效。「熄灭此区」需要应用。「取消修改」清除所有灯光草稿。「撤销上次灯光写入」回退设备并保留草稿。写入和回读都失败时，可选「重新读取灯光」核对设备，程序不会重复写入。

### 调校与方案

性能页支持滑杆和数值输入。「恢复初值」填回本次检测值，「应用调整」列出变更供确认。每路风扇单独编辑和应用。上下拖动曲线节点调整占空比，拖动中按 Esc 可撤回本次拖动。键盘左右键切换节点，上下键调整 1 个百分点，Page Up / Page Down 调整 5 个百分点。

配置页对照已应用的设置与所选方案。「保存已应用的设置」只记录勾选的项目，保留现有草稿。程序规则会等待选色及灯光、性能、散热草稿处理完毕。自动切换期间手动应用方案会暂停规则，选择「恢复自动」后继续。为游戏和默认方案勾选相同项目，游戏退出时即可按优先级切到下一条命中规则或回到默认方案。

设置和设备快照保存在 `%LOCALAPPDATA%\Z-OpenStorm`。正常退出时程序会请求恢复本次接管的风扇。

硬件控制预览仅开放给已登记的 RTX 2080 Ti 至尊 Plus OC 与 N515C-1007 组合。其他型号保留监测。风扇需要驱动同时提供策略和目标读数。遇到未完成的调校或组合方案，先用状态栏的「核对并恢复…」。已交还驱动的风扇保持自动模式。

## 开发

用支持 `global.json` 所列 SDK 的 Visual Studio 打开 [解决方案](Z-OpenStorm.slnx)。需要 .NET 桌面开发、MSVC x64 和带 FXC 的 Windows SDK。选择 `ZOpenStorm.App`、x64，按 F5。构建会调用 `src/Native/build.cmd` 编译启动器、渲染库和着色器。

```powershell
dotnet build Z-OpenStorm.slnx -c Release
dotnet test tests/ZOpenStorm.Tests -c Release --no-build
dotnet run --project src/ZOpenStorm.Diagnostics -- --output device-report.json
dotnet publish src/ZOpenStorm.App -c Release -p:PublishProfile=win-x64
```

发布包位于 `artifacts/publish`。模型生成工具只在修改内置模型时使用。

核对协议或扫描结果可使用 [离线诊断](docs/hardware.md#离线诊断)。例如 `dotnet run --project src/ZOpenStorm.Diagnostics -- --offline inspect docs/examples/n515c-capture.json` 只解析样本，不枚举设备。

### 离线预览界面

直接打开 `artifacts/layouts` 下的 PNG 即可看上次生成的界面。修改代码后，在仓库根目录运行以下命令刷新预览。默认导出五个页面的 1200 × 800 和 640 × 800 首屏。

```powershell
dotnet build src/ZOpenStorm.App -c Release -p:StormPreview=true -t:PreviewLayouts
```

可在命令末尾追加以下任一参数。

| 参数 | 结果 |
| --- | --- |
| `-p:PreviewPage=performance` | 单页截图。另可选择 `home`、`lighting`、`profiles`、`settings` |
| `-p:PreviewPage=motion` | 在 `artifacts/layouts/motion` 生成整卡到拆解视角的 31 帧画面 |
| `-p:PreviewPage=interaction` | 在独立回放会话中检查编辑、回读失败恢复、方案冲突与连续导航 |

预览进程在隐藏窗口中排版正式版 XAML，使用回放设备和示例调节范围。性能页展示黑红主题，其余页面展示冰蓝主题。3D 使用 Direct3D WARP 离屏渲染同一份 GLB 和着色器。离屏采样只能核对画面与动作轨迹，实机帧时间和硬件响应需要单独测量。
