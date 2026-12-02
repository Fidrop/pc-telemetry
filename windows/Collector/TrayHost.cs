using Microsoft.Win32;

namespace PcTelemetry;

public static class TrayHost
{
    public static int Run(string[] args, bool showWindow = false)
    {
        ApplicationConfiguration.Initialize();
        var options = Options.Parse(args) with { Lan = true };
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "Collector.pri")) ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory, "App.xbf")))
            throw new InvalidDataException("缺少 WinUI 界面资源。请重新运行完整安装包，或完整解压便携包。");
        WinRT.ComWrappersSupport.InitializeComWrappers();
        CollectorDesktopApp? app = null;
        Microsoft.UI.Xaml.Application.Start(_ =>
        {
            var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(dispatcher));
            app = new CollectorDesktopApp(options, showWindow);
        });
        using var context = app?.Context;
        if (app?.StartupError is { } error) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        if (context is null) return 1;
        if (context.RestartRequested)
        {
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Collector.exe"))
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory };
            start.ArgumentList.Add("--tray");
            foreach (var argument in args) start.ArgumentList.Add(argument);
            using var child = System.Diagnostics.Process.Start(start);
        }
        return context.ExitCode;
    }
}

public sealed partial class CollectorDesktopApp : Microsoft.UI.Xaml.Application
{
    private readonly Options options;
    private readonly bool showWindow;
    internal CollectorTrayContext? Context { get; private set; }
    internal Exception? StartupError { get; private set; }

    internal CollectorDesktopApp(Options options, bool showWindow)
    {
        this.options = options;
        this.showWindow = showWindow;
        InitializeComponent();
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        try
        {
            Context = new CollectorTrayContext(options);
            Context.ThreadExit += (_, _) => Exit();
            if (showWindow) Context.OpenMainWindow();
        }
        catch (Exception ex)
        {
            StartupError = ex;
            if (Context is { } context) context.ExitThread();
            else Exit();
        }
    }
}

internal sealed class CollectorTrayContext : ApplicationContext
{
    private readonly CollectorRuntime runtime;
    private readonly CancellationTokenSource cancellation = new();
    private readonly NotifyIcon icon;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly ToolStripMenuItem status = new("正在启动");
    private readonly ToolStripMenuItem startup;
    private readonly ToolStripMenuItem usbScreen;
    private readonly Task execution = Task.CompletedTask;
    private readonly StartupRegistration startupRegistration = new(Registry.CurrentUser,
        Path.Combine(AppContext.BaseDirectory, "Collector.exe"));
    private readonly Options options;
    private readonly Icon brandIcon;
    private CollectorMainWindow? mainWindow;
    public int ExitCode { get; private set; }
    public bool RestartRequested { get; private set; }
    private bool driverDialogOpen;

    public CollectorTrayContext(Options options)
    {
        this.options = options;
        runtime = new CollectorRuntime(options);
        var menu = new ContextMenuStrip();
        status.Enabled = false;
        menu.Items.Add(status);
        menu.Items.Add("打开主界面", null, (_, _) => OpenMainWindow());
        menu.Items.Add("打开配对信息", null, (_, _) => OpenMainWindow(startPairing: true));
        menu.Items.Add("温度采集驱动", null, (_, _) => OpenDriverSetup());
        startup = new ToolStripMenuItem("开机自启") { Checked = startupRegistration.Enabled };
        startup.Click += (_, _) => SetStartup(!startup.Checked);
        menu.Items.Add(startup);
        var usbMenu = new ToolStripMenuItem("USB 手机随电脑开关屏");
        usbScreen = new ToolStripMenuItem("启用开关屏联动");
        usbMenu.DropDownItems.Add(usbScreen);
        menu.Opening += (_, _) =>
        {
            try { usbScreen.Checked = UsbScreenTask.Exists(); }
            catch (Exception ex) { usbScreen.ToolTipText = ex.Message; }
        };
        usbScreen.Click += async (_, _) => await ToggleUsbAsync();
        usbMenu.DropDownItems.Add(new ToolStripSeparator());
        usbMenu.DropDownItems.Add("测试解锁", null, async (_, _) => await TestUsbScreenAsync(true));
        usbMenu.DropDownItems.Add("测试息屏", null, async (_, _) => await TestUsbScreenAsync(false));
        menu.Items.Add(usbMenu);
        menu.Items.Add("USB 手机屏幕与相机", null, (_, _) => OpenPhoneView());
        menu.Items.Add("移除全部配对", null, (_, _) => RevokePairings());
        menu.Items.Add("退出", null, (_, _) => ExitThread());
        brandIcon = new Icon(BrandAssets.IconPath);
        icon = new NotifyIcon { Icon = brandIcon, Text = "PC Telemetry", Visible = true,
            ContextMenuStrip = menu };
        icon.DoubleClick += (_, _) => OpenMainWindow();
        try { if (options.Samples == 0) UsbScreenTask.RefreshForCurrentCollector(); }
        catch (Exception ex)
        {
            icon.ShowBalloonTip(6000, "USB 屏幕联动更新失败", ex.Message, ToolTipIcon.Warning);
        }
        var driverPreference = new DriverSetupPreference(options.Directory);
        if (driverPreference.ShouldPrompt(PawnIoStatus.Read())) ShowDriverSetup(options.Directory);
        execution = Task.Run(() => runtime.RunAsync(cancellation.Token));
        timer.Tick += (_, _) =>
        {
            if (options.Samples > 0 && execution.IsCompletedSuccessfully) { ExitThread(); return; }
            if (options.Samples > 0 && execution.IsFaulted) { ExitThread(); return; }
            status.Text = execution.IsFaulted ? "采集服务异常，请退出后重启" :
                $"连接数 {runtime.Telemetry.ConnectionCount} · " +
                (runtime.Addresses.Count > 0 ? "私有局域网" : "仅本机，请检查网络配置文件");
            icon.Text = execution.IsFaulted ? "PC Telemetry · 服务异常" :
                $"PC Telemetry · {runtime.Telemetry.ConnectionCount} connected";
            if (mainWindow?.AppWindow.IsVisible == true) mainWindow.Refresh();
        };
        timer.Start();
    }

    private static string? ChooseAdb()
    {
        if (UsbScreenTask.FindAdb() is { } adb) return adb;
        using var picker = new OpenFileDialog { Title = "选择 Android SDK Platform-Tools 中的 adb.exe",
            Filter = "Android Debug Bridge (adb.exe)|adb.exe", FileName = "adb.exe" };
        return picker.ShowDialog() == DialogResult.OK ? picker.FileName : null;
    }

    private bool usbBusy;
    internal CollectorRuntime Runtime => runtime;
    internal int Port => options.Port;
    internal bool IsFaulted => execution.IsFaulted;
    internal bool StartupEnabled => startup.Checked;
    internal bool UsbEnabled => usbScreen.Checked;
    internal bool UsbBusy => usbBusy;

    internal void OpenMainWindow(bool startPairing = false)
    {
        if (driverDialogOpen) return;
        try { usbScreen.Checked = UsbScreenTask.Exists(); }
        catch (Exception ex) { usbScreen.ToolTipText = ex.Message; }
        mainWindow ??= new CollectorMainWindow(this);
        mainWindow.AppWindow.Show();
        mainWindow.Activate();
        if (startPairing) mainWindow.StartPairing();
        mainWindow.Refresh();
    }

    internal void SetStartup(bool enabled)
    {
        try
        {
            startupRegistration.SetEnabled(enabled);
            startup.Checked = startupRegistration.Enabled;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            MessageBox.Show("无法修改当前用户的开机自启设置。", "PC Telemetry");
        }
        mainWindow?.Refresh();
    }

    internal void OpenDriverSetup()
    {
        if (!driverDialogOpen && ShowDriverSetup(options.Directory))
        {
            RestartRequested = true;
            ExitThread();
        }
        mainWindow?.RefreshSettings();
    }

    internal void OpenPhoneView()
    {
        try { UsbPhoneView.OpenFromTray(); }
        catch (Exception ex) { MessageBox.Show("无法打开 USB 手机屏幕与相机。\n" + ex.Message, "PC Telemetry"); }
    }

    internal void RevokePairings()
    {
        if (MessageBox.Show("移除所有手机的配对凭据？", "PC Telemetry",
            MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        runtime.Pairing.RevokeAll();
        mainWindow?.EndPairing();
    }

    internal async Task ToggleUsbAsync()
    {
        if (usbBusy) return;
        usbBusy = true;
        mainWindow?.Refresh();
        try
        {
            if (UsbScreenTask.Exists()) UsbScreenTask.Disable();
            else
            {
                var adb = ChooseAdb();
                if (adb is null) return;
                icon.ShowBalloonTip(5000, "正在绑定 USB 手机", "请在手机上允许这台电脑进行 USB 调试。", ToolTipIcon.Info);
                var serial = await UsbScreenTask.EnableAsync(adb);
                MessageBox.Show($"已绑定 USB 手机 {serial}。电脑开机或唤醒时会亮屏，睡眠、休眠或关机时会息屏。", "PC Telemetry");
            }
            usbScreen.Checked = UsbScreenTask.Exists();
        }
        catch (Exception ex) { MessageBox.Show("无法设置 USB 屏幕联动。\n" + ex.Message, "PC Telemetry"); }
        finally { usbBusy = false; mainWindow?.Refresh(); }
    }

    internal async Task TestUsbScreenAsync(bool wake)
    {
        if (usbBusy) return;
        usbBusy = true;
        mainWindow?.Refresh();
        var title = wake ? "测试解锁" : "测试息屏";
        try
        {
            var bound = UsbScreenTask.Exists();
            var adb = bound ? null : ChooseAdb();
            if (!bound && adb is null) return;
            bool sent = await UsbScreenTask.TestAsync(wake, adb);
            var message = sent
                ? (wake ? "已发送亮屏和解锁指令，请查看手机。有密码时仍需在手机上验证。" : "已发送息屏指令，请查看手机屏幕。")
                : (bound ? "请确认只连接了已绑定的手机，并检查 USB 调试授权。" : "请用数据线连接一台手机，并在手机上允许 USB 调试。");
            MessageBox.Show(sent ? message : "测试未成功。" + message, title);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, title); }
        finally { usbBusy = false; mainWindow?.Refresh(); }
    }

    private bool ShowDriverSetup(string directory)
    {
        driverDialogOpen = true;
        if (icon.ContextMenuStrip is { } menu) menu.Enabled = false;
        try
        {
            using var dialog = new DriverSetupDialog();
            var result = dialog.ShowDialog();
            if (result != DialogResult.OK)
            {
                try { new DriverSetupPreference(directory).Defer(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Console.Error.WriteLine("Could not save driver setup preference."); }
            }
            return result == DialogResult.OK;
        }
        finally
        {
            driverDialogOpen = false;
            if (icon.ContextMenuStrip is { } restoredMenu) restoredMenu.Enabled = true;
        }
    }

    protected override void ExitThreadCore()
    {
        timer.Stop();
        mainWindow?.CloseForExit();
        cancellation.Cancel();
        try { execution.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ExitCode = 1;
            Console.Error.WriteLine($"Collector service failed: {ex.GetType().Name}: {ex.Message}");
        }
        runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
        icon.Visible = false;
        icon.Dispose();
        brandIcon.Dispose();
        timer.Dispose();
        cancellation.Dispose();
        base.ExitThreadCore();
    }
}
