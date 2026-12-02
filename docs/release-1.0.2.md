## PC Telemetry 1.0.2

- **WinUI 3 主界面**集中显示采集状态、设备配对、USB 手机和系统设置。关闭窗口后继续采集，可从系统托盘选择「打开主界面」。
- **USB 手机画面**支持鼠标和键盘操作手机屏幕，也可在独立窗口切换前后摄。Windows 两种包均内置 scrcpy 和 ADB。相机预览需要 Android 12 或更新版本。
- **USB 屏幕联动**新增睡眠、现代待机、休眠及唤醒。电脑唤醒后会等待 USB 恢复。手机有密码时，亮屏后仍需在手机上验证。
- 修复 Windows 安装或解压后因缺少 WinUI 资源而出现的「找不到元素」启动报错。

### 下载与升级

- **Windows MSI 安装版**适用于 Windows 10 2004 或更高版本及 Windows 11 x64。安装后从开始菜单打开 PC Telemetry，可直接覆盖同系列旧安装版。
- **Windows 便携 ZIP**解压后运行 `Collector.exe`。从旧便携版迁移前，请先退出旧 Collector。使用原来的 Windows 账户和默认数据目录即可继续使用手机配对。
- **Android APK**适用于 Android 10 及以上。版本号更新为 1.0.2，沿用既有 Android 签名。

[使用说明](https://github.com/Fidrop/pc-telemetry/blob/v1.0.2/docs/user-guide.md) · [已知问题](https://github.com/Fidrop/pc-telemetry/blob/v1.0.2/docs/known-issues.md)
