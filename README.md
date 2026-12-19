# Z-OpenStorm

面向索泰显卡的 Windows 原生灯光与性能监测工具。当前 Alpha 使用 C#、.NET 10 和 WinUI 3，首张实测设备为 RTX 2080 Ti 至尊 Plus OC（N515C-1007）。

[桌面界面设计](docs/interface-plan.md) · [模块定义](docs/modules.md) · [实卡测试与兼容状态](docs/testing-status.md)

## 在 Visual Studio 中运行

1. 使用 Visual Studio 2026，安装 .NET 桌面开发工具和 `global.json` 指定的 SDK。Visual Studio `18.11 LTSC` 与项目使用的 `.NET SDK 10.0.4xx` 是微软列出的配套组合。打开根目录的 `Z-OpenStorm.slnx`。[微软版本对应表](https://learn.microsoft.com/en-us/dotnet/core/porting/versioning-sdk-msbuild-vs)
2. 将 `ZOpenStorm.App` 设为启动项目，选择 `Debug / x64`。`Z-OpenStorm` 配置连接实际显卡，`Z-OpenStorm · 演示设备` 配置载入随项目提供的六条记录。按 **F5** 运行。
3. 在「测试资源管理器」运行 `ZOpenStorm.Tests`。在应用项目的「发布」中选择 `win-x64` 配置，`artifacts/publish` 会生成版本化 ZIP 和对应版本下可运行的 `win-x64` 目录。

## 当前功能

- **主页**可增删、排序 GPU 占用率、风扇转速、显卡详情和灯效调整模块。
- **灯光**提供双组灯区选择、颜色和亮度预览、效果、整卡开关、输出跟随、单区预设、应用与撤销。
- **性能**显示占用率、显存、频率、功耗、温度趋势和各通道 RPM。自动、手动和曲线控制入口按实卡验证进度开放。
- **配置**可保存和手动应用整套灯光，或按指定程序的运行状态切换。
- **设置**集中管理主题、启动、托盘、采样频率、音频端点、设备重检、诊断与恢复。

## 命令行复核

```powershell
dotnet build Z-OpenStorm.slnx -c Release
dotnet test Z-OpenStorm.slnx -c Release --no-build
dotnet run --project src/ZOpenStorm.Diagnostics -- --abi
dotnet run --project src/ZOpenStorm.Diagnostics -- --demo --exercise
dotnet run --project src/ZOpenStorm.Diagnostics -- --output device-report.json
dotnet publish src/ZOpenStorm.App -c Release -p:PublishProfile=win-x64
pwsh ./tools/test-desktop.ps1 -AppPath ./artifacts/publish/0.2.0-alpha.1/win-x64/ZOpenStorm.App.exe
```

发布包面向 Windows x64。Windows 10 最低目标为 1809（Build 17763），已实测的系统、板卡、功能及待验收项见[测试记录](docs/testing-status.md)。
