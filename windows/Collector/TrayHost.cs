using Microsoft.Win32;

namespace PcTelemetry;

public static class TrayHost
{
    public static int Run(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var options = Options.Parse(args) with { Lan = true };
        using var context = new CollectorTrayContext(options);
        Application.Run(context);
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

internal sealed class CollectorTrayContext : ApplicationContext
{
    private readonly CollectorRuntime runtime;
    private readonly CancellationTokenSource cancellation = new();
    private readonly NotifyIcon icon;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly ToolStripMenuItem status = new("正在启动");
    private readonly Task execution = Task.CompletedTask;
    private readonly StartupRegistration startupRegistration = new(Registry.CurrentUser,
        Path.Combine(AppContext.BaseDirectory, "Collector.exe"));
    private Form? pairingForm;
    public int ExitCode { get; private set; }
    public bool RestartRequested { get; private set; }
    private bool driverDialogOpen;

    public CollectorTrayContext(Options options)
    {
        runtime = new CollectorRuntime(options);
        var menu = new ContextMenuStrip();
        status.Enabled = false;
        menu.Items.Add(status);
        menu.Items.Add("打开配对信息", null, (_, _) => ShowPairing(options.Port));
        menu.Items.Add("温度采集驱动", null, (_, _) =>
        {
            if (driverDialogOpen) return;
            if (ShowDriverSetup(options.Directory)) { RestartRequested = true; ExitThread(); }
        });
        var startup = new ToolStripMenuItem("开机自启") { Checked = startupRegistration.Enabled };
        startup.Click += (_, _) =>
        {
            try
            {
                startupRegistration.SetEnabled(!startup.Checked);
                startup.Checked = startupRegistration.Enabled;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                MessageBox.Show("无法修改当前用户的开机自启设置。", "PC Telemetry");
            }
        };
        menu.Items.Add(startup);
        var usbMenu = new ToolStripMenuItem("USB 手机随电脑开关屏");
        var usbScreen = new ToolStripMenuItem("启用开关屏联动");
        usbMenu.DropDownItems.Add(usbScreen);
        menu.Opening += (_, _) =>
        {
            try { usbScreen.Checked = UsbScreenTask.Exists(); }
            catch (Exception ex) { usbScreen.ToolTipText = ex.Message; }
        };
        usbScreen.Click += async (_, _) =>
        {
            usbMenu.Enabled = false;
            try
            {
                if (UsbScreenTask.Exists()) UsbScreenTask.Disable();
                else
                {
                    var adb = ChooseAdb();
                    if (adb is null) return;
                    icon?.ShowBalloonTip(5000, "正在绑定 USB 手机", "请在手机上允许这台电脑进行 USB 调试。", ToolTipIcon.Info);
                    var serial = await UsbScreenTask.EnableAsync(adb);
                    MessageBox.Show($"已绑定 USB 手机 {serial}。开机或从睡眠、休眠唤醒时会亮屏，电脑进入睡眠、休眠、关机或重启时会发送息屏指令。", "PC Telemetry");
                }
                usbScreen.Checked = UsbScreenTask.Exists();
            }
            catch (Exception ex) { MessageBox.Show("无法设置 USB 屏幕联动。\n" + ex.Message, "PC Telemetry"); }
            finally { usbMenu.Enabled = true; }
        };
        usbMenu.DropDownItems.Add(new ToolStripSeparator());
        usbMenu.DropDownItems.Add("测试解锁", null, async (_, _) => await TestUsbScreenAsync(usbMenu, true));
        usbMenu.DropDownItems.Add("测试息屏", null, async (_, _) => await TestUsbScreenAsync(usbMenu, false));
        menu.Items.Add(usbMenu);
        menu.Items.Add("USB 手机屏幕与相机", null, (_, _) =>
        {
            try { UsbPhoneView.OpenFromTray(); }
            catch (Exception ex) { MessageBox.Show("无法打开 USB 手机屏幕与相机。\n" + ex.Message, "PC Telemetry"); }
        });
        menu.Items.Add("移除全部配对", null, (_, _) =>
        {
            if (MessageBox.Show("移除所有手机的配对凭据？", "PC Telemetry",
                MessageBoxButtons.YesNo) == DialogResult.Yes) runtime.Pairing.RevokeAll();
        });
        menu.Items.Add("退出", null, (_, _) => ExitThread());
        icon = new NotifyIcon { Icon = SystemIcons.Application, Text = "PC Telemetry", Visible = true,
            ContextMenuStrip = menu };
        icon.DoubleClick += (_, _) => ShowPairing(options.Port);
        try { UsbScreenTask.RefreshForCurrentCollector(); }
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

    private static async Task TestUsbScreenAsync(ToolStripMenuItem menu, bool wake)
    {
        menu.Enabled = false;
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
        finally { menu.Enabled = true; }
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

    private void ShowPairing(int port)
    {
        if (driverDialogOpen) return;
        if (pairingForm is not null) { pairingForm.Activate(); return; }
        var window = runtime.Pairing.OpenWindow();
        var form = new Form { Text = "PC Telemetry · 首次配对", Width = 700, Height = 420,
            StartPosition = FormStartPosition.CenterScreen, MaximizeBox = false };
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20),
            ColumnCount = 1, RowCount = 6 };
        content.Controls.Add(new Label { Text = "在手机上核对下方完整证书指纹，再输入一次性配对码。",
            AutoSize = true });
        content.Controls.Add(new TextBox { Text = runtime.Identity.Fingerprint, ReadOnly = true,
            Dock = DockStyle.Fill, Multiline = true, Height = 55 });
        content.Controls.Add(new Label { Text = window.Code, Font = new Font(SystemFonts.DefaultFont.FontFamily, 30),
            AutoSize = true });
        var remaining = new Label { AutoSize = true };
        content.Controls.Add(remaining);
        var endpoints = runtime.Addresses.Count == 0 ? "无私有网络地址，当前仅监听127.0.0.1。" :
            string.Join(Environment.NewLine, runtime.Addresses.Select(address => $"wss://{address}:{port}/v1/stream"));
        content.Controls.Add(new TextBox { Text = endpoints, ReadOnly = true, Multiline = true,
            Dock = DockStyle.Fill, Height = 60 });
        content.Controls.Add(new Label { Text = "手机与电脑应处于同一私有局域网。更改网络配置后请重启Collector。",
            AutoSize = true });
        form.Controls.Add(content);
        var countdown = new System.Windows.Forms.Timer { Interval = 1000 };
        countdown.Tick += (_, _) => remaining.Text = runtime.Pairing.WindowActive
            ? $"有效期剩余 {Math.Max(0, (int)(window.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds)} 秒"
            : "配对码已使用、过期或失败次数达到上限。关闭后重新打开可获取新码。";
        countdown.Start();
        form.FormClosed += (_, _) =>
        {
            countdown.Dispose(); runtime.Pairing.CloseWindow(); pairingForm = null;
        };
        pairingForm = form;
        form.Show();
    }

    protected override void ExitThreadCore()
    {
        timer.Stop();
        pairingForm?.Close();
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
        timer.Dispose();
        cancellation.Dispose();
        base.ExitThreadCore();
    }
}
