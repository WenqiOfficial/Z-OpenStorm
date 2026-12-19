# Z-OpenStorm

面向索泰显卡的 Windows 控制中心。首张适配卡为 RTX 2080 Ti 至尊 Plus OC。界面使用 C#、.NET 10 和 WinUI 3，显卡模型由 Direct3D 11 实时渲染。

[下载 Windows x64 预览版](https://github.com/WenqiOfficial/Z-OpenStorm/releases) · [硬件支持](docs/hardware.md) · [实测记录](docs/testing-status.md) · [贡献显卡模型](models/README.md)

![通用三风扇模型](models/front.png)

所有已识别的显卡默认共用一张三风扇模型。侧面、风扇和背板按板卡支持的灯区显示，缺少映射的灯带保持熄灭。上图为灯效示例。

## 使用

完整解压 ZIP，双击 `Z-OpenStorm.exe`。程序自带运行库，最低系统目标为 Windows 10 1809 x64。加上 `--demo` 参数可使用内置的六区灯光快照。

点击顶部任一读数查看趋势。右上角可以切换或保存设备方案，箭头按钮可收起 3D 模型并释放渲染资源。

| 页面 | 操作 |
| --- | --- |
| 主页 | 增删、拖动监控和灯光模块，查看温度、频率与转速 |
| 灯光 | 切换待机和负载组，编辑颜色、亮度、效果与方向，应用、撤销或跟随音乐 |
| 性能 | 查看趋势，按驱动能力调整风扇、P0 频率偏移、功耗上限和声学温度目标 |
| 配置 | 选存灯光、性能和散热策略，手动选择或按程序路径和优先级自动切换 |
| 设置 | 切换冰蓝、黑红、浅色或系统主题，管理启动与托盘、模型、采样、备份和诊断 |

灯光页默认选中控制器回报的输出组。切到另一组后，可直接「输出此方案」，修改后可「应用并输出」或在「预设与输出」中「仅保存灯效」。开启「跟随负载」后由显卡状态切换输出。Dance 和 Shine 需要开启「音乐跟随」并播放声音。

配置保存的是已应用的设置。为游戏建立规则时，把日常设置存为默认方案，在两个方案中勾选相同的项目。游戏结束后，程序会按优先级选择下一条命中规则或切回默认方案。每个方案只调整勾选的项目。

设置和设备快照保存在 `%LOCALAPPDATA%\Z-OpenStorm`。退出应用时会请求恢复本次接管的风扇。性能页支持滑杆和数值输入。「恢复初值」填回本次检测值，「应用调整」列出所有变更供确认。灯光或性能有草稿时，程序规则会等待处理。

## 开发

用支持 `global.json` 所列 SDK 的 Visual Studio 打开 [解决方案](Z-OpenStorm.slnx)。需要 .NET 桌面开发、MSVC x64 和带 FXC 的 Windows SDK。选择 `ZOpenStorm.App`、x64，按 F5。构建会调用 `src/Native/build.cmd` 编译启动器、渲染库和着色器。

```powershell
dotnet build Z-OpenStorm.slnx -c Release
dotnet test tests/ZOpenStorm.Tests -c Release --no-build
dotnet run --project src/ZOpenStorm.Diagnostics -- --output device-report.json
dotnet publish src/ZOpenStorm.App -c Release -p:PublishProfile=win-x64
```

发布包位于 `artifacts/publish`。模型生成工具只在修改内置模型时使用。

### 离线预览界面

直接打开 `artifacts/layouts` 下的 PNG 即可看上次生成的界面。修改代码后，在仓库根目录运行以下命令刷新预览。默认导出五个页面的 1200 × 800 和 640 × 800 首屏。

```powershell
dotnet build src/ZOpenStorm.App -c Release -p:StormPreview=true -t:PreviewLayouts
```

只刷新性能页可追加 `-p:PreviewPage=performance`，其余页面可选 `home`、`lighting`、`profiles`、`settings`。

预览进程在隐藏窗口中排版正式版 XAML，使用回放设备和示例调节范围。3D 部分用 Direct3D WARP 离屏渲染同一份 GLB、灯区映射和着色器。性能页展示黑红主题，其余页面展示冰蓝主题。图片用于核对布局和静态画面，动效与实卡响应需在运行时验证。
