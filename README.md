# Z-OpenStorm

面向索泰显卡的 Windows 控制中心。首张适配卡为 RTX 2080 Ti 至尊 Plus OC。界面使用 C#、.NET 10 和 WinUI 3，显卡模型由 Direct3D 11 实时渲染。

[下载 Windows x64 预览版](https://github.com/WenqiOfficial/Z-OpenStorm/releases) · [硬件支持](docs/hardware.md) · [实测记录](docs/testing-status.md) · [贡献显卡模型](models/README.md)

![RTX 2080 Ti 模型正面](models/front.png)

## 使用

完整解压 ZIP，双击 `Z-OpenStorm.exe`。程序自带运行库，最低系统目标为 Windows 10 1809 x64。加上 `--demo` 参数可使用内置的六区灯光快照。

| 页面 | 操作 |
| --- | --- |
| 主页 | 增删、拖动监控和灯光模块，查看温度、频率与转速 |
| 灯光 | 切换待机和负载组，编辑颜色、亮度、效果与方向，应用、撤销或跟随音乐 |
| 性能 | 查看趋势，按驱动能力调整风扇、P0 频率偏移、功耗上限和声学温度目标 |
| 配置 | 保存灯光方案，手动选择或按程序路径和优先级自动切换 |
| 设置 | 切换冰蓝、黑红、浅色或系统主题，管理启动与托盘、模型、采样、备份和诊断 |

设置和设备快照保存在 `%LOCALAPPDATA%\Z-OpenStorm`。退出应用时会请求恢复本次接管的风扇。频率、功耗与声学目标可用「初值」填回本次检测值，再点击「应用」。

## 开发

用支持 `global.json` 所列 SDK 的 Visual Studio 打开 [解决方案](Z-OpenStorm.slnx)。需要 .NET 桌面开发、MSVC x64 和带 FXC 的 Windows SDK。选择 `ZOpenStorm.App`、x64，按 F5。构建会调用 `src/Native/build.cmd` 编译启动器、渲染库和着色器。

```powershell
dotnet build Z-OpenStorm.slnx -c Release
dotnet test tests/ZOpenStorm.Tests -c Release --no-build
dotnet run --project src/ZOpenStorm.Diagnostics -- --output device-report.json
dotnet publish src/ZOpenStorm.App -c Release -p:PublishProfile=win-x64
```

发布包位于 `artifacts/publish`。模型生成工具只在修改内置模型时使用。
