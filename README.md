<p align="center"><img src="windows/Collector/Assets/PcTelemetry.png" width="80" alt="PC Telemetry 图标"></p>

# PC Telemetry

把 Android 手机变成 Windows 电脑的性能仪表。**Windows Collector** 负责采集和设备管理，**Android Dashboard** 通过局域网实时显示 CPU、GPU、内存、显存和温度。Windows 端也可通过 USB 操作手机屏幕、预览相机，以及联动手机息屏和唤醒。

**最新正式版 [v1.0.2](https://github.com/Fidrop/pc-telemetry/releases/tag/v1.0.2)** · [下载安装](#下载安装) · [界面预览](#界面预览) · [快速上手](#快速上手) · [版本更新](#版本更新)

## 下载安装

| 平台 | 下载 | 使用方式 |
| --- | --- | --- |
| Windows x64 安装版 | [MSI 安装包](https://github.com/Fidrop/pc-telemetry/releases/download/v1.0.2/PC-Telemetry-1.0.2-Windows-x64-Setup.msi) | 安装后从开始菜单打开 **PC Telemetry**。 |
| Windows x64 便携版 | [ZIP 压缩包](https://github.com/Fidrop/pc-telemetry/releases/download/v1.0.2/PC-Telemetry-1.0.2-Windows-x64-Portable.zip) | 完整解压后运行 `Collector.exe`。 |
| Android 手机端 | [APK 安装包](https://github.com/Fidrop/pc-telemetry/releases/download/v1.0.2/PC-Telemetry-1.0.2-release.apk) | 安装后可连接电脑，也可先进入演示模式。 |

电脑端支持 **Windows 10 2004 及以上或 Windows 11**，两者均须为 x64。手机端支持 **Android 10 及以上**。两种 Windows 包都内置运行时、scrcpy 和 ADB，USB 相机预览需要 Android 12 或更新版本。

升级前，请从系统托盘退出正在运行的 Collector。使用同一个 Windows 账户和默认数据目录时，新版可继续使用原配对。手机已安装 v1.0.1 的用户可以继续使用该版本，v1.0.2 的功能更新集中在电脑端。[安装、升级与故障排查](docs/user-guide.md)

## 界面预览

| SPORT · 经典 | HUD · 60 秒趋势 |
| :---: | :---: |
| ![经典双圆仪表，分别显示 CPU 和 GPU 占用及温度](docs/qa/sport-presets/sport-preset-classic.png) | ![HUD 显示 CPU 和 GPU 的 60 秒趋势、温度和内存读数](docs/qa/ui-polish/hud-demo.png) |

| SPORT · 尖锋 | SPORT · 双翼 |
| :---: | :---: |
| ![尖锋布局，以中央 GPU 弧形仪表为主](docs/screenshots/sport-apex.png) | ![双翼布局，CPU 和 GPU 读数分列左右](docs/screenshots/sport-twin-wing.png) |

截图使用演示数据。在手机端左右滑动可切换 SPORT 和 HUD，也可在「设置 → 显示 → SPORT 布局」中选择经典、尖锋或双翼。

## 快速上手

1. **打开电脑端。** 在 Collector 的「设备与配对」页面点击「生成配对码」。
2. **连接同一可信局域网。** 在 Android 端选择「连接新设备」，找到电脑，也可输入 Windows 窗口显示的完整连接地址。
3. **完成配对。** 在手机上核对证书指纹，并输入电脑上的一次性配对码。配对成功后即可查看实时数据。

配对完成后，手机端可从已配对列表断开或重新连接。关闭 Windows 主窗口后，Collector 继续在托盘采集。从托盘右键菜单选择「打开主界面」即可返回。[详细使用说明](docs/user-guide.md)

## 功能

### Windows Collector

- **WinUI 3 主界面**汇总实时采集、设备配对、USB 手机和系统设置。支持从系统托盘继续采集和设置登录自启。
- **USB 投屏与相机**可用鼠标、键盘操作手机，也可切换前置和后置相机。用数据线连接并在手机上允许 USB 调试后，从「USB 手机」打开画面工具。
- **USB 屏幕联动**在开机或唤醒时点亮已绑定的手机，在正常关机、睡眠或休眠时尝试息屏。手机有密码时仍按手机系统的方式解锁。

### Android Dashboard

- **SPORT** 提供三套仪表布局、引擎启动动画、手机电量和数码时钟。拾音条可选开启，音量在手机本地计算。
- **HUD** 显示 CPU 和 GPU 最近 60 秒的使用率趋势。两种模式均可查看实时温度、内存和显存。

采集约每秒更新一次，数据经局域网加密传输。部分硬件需要 PawnIO 才能读取 CPU 温度，设备无法提供的读数会显示为 `N/A`。[传感器、配对和隐私说明](docs/user-guide.md#读数与隐私)

## 版本更新

| 正式版 | 主要更新 |
| --- | --- |
| [v1.0.2](https://github.com/Fidrop/pc-telemetry/releases/tag/v1.0.2) | 发布 WinUI 3 主界面、Windows MSI 和便携 ZIP。内置 USB 投屏与相机预览，加入睡眠、休眠和唤醒联动，并修复 WinUI 资源缺失导致的启动报错。 |
| [v1.0.1](https://github.com/Fidrop/pc-telemetry/releases/tag/v1.0.1) | 加入尖锋和双翼布局，以及基础 USB 屏幕联动和手动解锁、息屏测试。 |
| [v1.0.0](https://github.com/Fidrop/pc-telemetry/releases/tag/v1.0.0) | 首个正式版，提供 SPORT/HUD 仪表、局域网配对与重连、拾音和温度驱动安装引导。 |

遇到问题时，可在 Issue 附上软件版本、设备型号和复现步骤。[已知问题](docs/known-issues.md) · [提交反馈](https://github.com/Fidrop/pc-telemetry/issues) · [全部发布记录](https://github.com/Fidrop/pc-telemetry/releases)

## 从源码构建

Windows 端使用 .NET 8 SDK 和 PowerShell 7。Android 端使用 JDK 17 和 Android SDK 35。在仓库根目录运行对应命令。

```powershell
./scripts/build-windows.ps1 -Test
./scripts/build-android.ps1 -Configuration Release
```

Windows 便携目录由 `scripts/publish-windows.ps1` 生成，MSI 由 `scripts/build-windows-installer.ps1` 生成。[Windows 构建说明](windows/README.md) · [Android 工具链](android/README.md) · [通信协议](protocol/README.md) · [项目交接记录](docs/handoff.md)
