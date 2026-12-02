using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace PcTelemetry;

internal enum PhoneViewMode { Screen, FrontCamera, RearCamera }

internal sealed class UsbPhoneView : Form
{
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(470, 0),
        Text = "请连接已授权 USB 调试的手机，然后选择要打开的画面。" };
    private readonly FlowLayoutPanel buttons = new() { AutoSize = true, WrapContents = false };
    private readonly Button stop = new() { Text = "关闭画面", AutoSize = true, Enabled = false };
    private readonly Button download = new() { Text = "下载 scrcpy", AutoSize = true };
    private Process? active;
    private Task? completion;
    private bool switching;
    private bool stopping;

    internal static void OpenFromTray()
    {
        // Use the desktop shell's interactive token, so scrcpy and ADB do not inherit Collector's elevation.
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
        dynamic windows = shell.Windows();
        object location = 0, root = 0;
        dynamic desktop = windows.FindWindowSW(ref location, ref root, 8, out int _, 1);
        if (desktop is null) throw new InvalidOperationException("找不到 Windows 桌面，请登录后再打开。");
        desktop.Document.Application.ShellExecute(Path.Combine(AppContext.BaseDirectory, "Collector.exe"),
            "--usb-phone-view", AppContext.BaseDirectory, "open", 1);
    }

    internal static int Run()
    {
        using var instance = new Mutex(true, "Local\\PcTelemetry.UsbPhoneView", out bool created);
        if (!created)
        {
            MessageBox.Show("USB 手机屏幕与相机窗口已打开。请在原窗口中切换画面。", "PC Telemetry");
            return 0;
        }
        ApplicationConfiguration.Initialize();
        using var window = new UsbPhoneView();
        Application.Run(window);
        return 0;
    }

    private UsbPhoneView()
    {
        Text = "PC Telemetry · USB 手机屏幕与相机";
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        ClientSize = new Size(510, 170);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18),
            ColumnCount = 1, RowCount = 3 };
        layout.Controls.Add(buttons);
        layout.Controls.Add(new Label { AutoSize = true, Text = "手机屏幕支持鼠标和键盘操作。相机预览需 Android 12 或更新版本。" });
        layout.Controls.Add(status);
        Controls.Add(layout);

        AddMode("手机屏幕", PhoneViewMode.Screen);
        AddMode("前置相机", PhoneViewMode.FrontCamera);
        AddMode("后置相机", PhoneViewMode.RearCamera);
        buttons.Controls.Add(stop);
        buttons.Controls.Add(download);
        bool installed = ScrcpyPackage.Find() is not null;
        download.Visible = !installed;
        if (!installed) status.Text = "首次使用请点击「下载 scrcpy」。";
        download.Click += async (_, _) => await RunActionAsync(async () =>
        {
            status.Text = "正在从 GitHub 下载并校验 scrcpy…";
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await ScrcpyPackage.InstallAsync(deadline.Token);
            status.Text = "scrcpy 已就绪。请连接已授权 USB 调试的手机，然后选择画面。";
            download.Hide();
        });
        stop.Click += async (_, _) => await RunActionAsync(async () =>
        {
            await StopAsync();
            status.Text = "画面已关闭。";
        });
        FormClosing += async (_, args) =>
        {
            if (args.CloseReason != CloseReason.UserClosing) return;
            if (switching) { args.Cancel = true; return; }
            if (active is null) return;
            args.Cancel = true;
            await RunActionAsync(StopAsync);
            if (active is null) Close();
        };
    }

    private void AddMode(string text, PhoneViewMode mode)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += async (_, _) => await RunActionAsync(() => OpenAsync(mode));
        buttons.Controls.Add(button);
    }

    private async Task RunActionAsync(Func<Task> action)
    {
        if (switching) return;
        switching = true;
        buttons.Enabled = false;
        try { await action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or InvalidOperationException or
            OperationCanceledException or UnauthorizedAccessException or HttpRequestException)
        {
            status.Text = ex is OperationCanceledException ? "操作超时，请检查 USB 连接或下载网络后重试。" : ex.Message;
        }
        finally
        {
            switching = false;
            buttons.Enabled = true;
            stop.Enabled = active is not null;
        }
    }

    private async Task OpenAsync(PhoneViewMode mode)
    {
        var directory = ScrcpyPackage.Find() ?? throw new IOException("请先点击「下载 scrcpy」。");
        var executable = Path.Combine(directory, "scrcpy.exe");
        var adb = Path.Combine(directory, "adb.exe");
        status.Text = "正在检查 USB 连接…";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var usb = new UsbScreenSync((args, token) => UsbScreenSync.RunAdbAsync(adb, args, token));
        using var binding = Registry.CurrentUser.OpenSubKey(UsbScreenSync.PreferenceKey);
        var serial = SelectSerial(binding?.GetValue("Serial") as string, await usb.UsbSerialAsync(deadline.Token));
        await StopAsync();

        var process = Process.Start(BuildStartInfo(executable, adb, serial, mode))
            ?? throw new IOException("未能启动 scrcpy。");
        active = process;
        status.Text = mode switch
        {
            PhoneViewMode.FrontCamera => "前置相机窗口已启动。",
            PhoneViewMode.RearCamera => "后置相机窗口已启动。",
            _ => "手机屏幕窗口已启动。"
        };
        completion = ObserveAsync(process);
    }

    internal static string SelectSerial(string? bound, string? usb)
    {
        if (usb is null) throw new IOException("请用数据线连接一台手机，并在手机上允许 USB 调试。");
        if (!string.IsNullOrEmpty(bound) && !string.Equals(usb, bound, StringComparison.Ordinal))
            throw new IOException("当前 USB 手机与已绑定设备不同。请接回已绑定的手机。");
        return usb;
    }

    internal static ProcessStartInfo BuildStartInfo(string executable, string adb, string serial, PhoneViewMode mode)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(executable)! };
        foreach (var variable in new[] { "ADB_SERVER_SOCKET", "ANDROID_ADB_SERVER_ADDRESS", "ANDROID_ADB_SERVER_PORT",
            "ANDROID_SERIAL", "SCRCPY_SERVER_PATH" })
            start.Environment.Remove(variable);
        start.Environment["ADB"] = adb;
        start.ArgumentList.Add("--serial=" + serial);
        start.ArgumentList.Add("--no-audio");
        if (mode != PhoneViewMode.Screen)
        {
            start.ArgumentList.Add("--video-source=camera");
            start.ArgumentList.Add("--camera-facing=" + (mode == PhoneViewMode.FrontCamera ? "front" : "back"));
            start.ArgumentList.Add("--no-control");
        }
        return start;
    }

    private async Task ObserveAsync(Process process)
    {
        try
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await Task.WhenAll(output, errors, process.WaitForExitAsync());
            if (active != process) return;
            active = null;
            stop.Enabled = false;
            if (stopping || process.ExitCode == 0) status.Text = "画面已关闭。";
            else
            {
                status.Text = "画面已断开或未能启动。请检查 USB 授权、手机型号和 Android 版本。";
                var detail = (await errors + Environment.NewLine + await output).Trim();
                if (detail.Length != 0)
                    MessageBox.Show(this, detail.Length <= 1200 ? detail : detail[^1200..], "scrcpy 运行信息");
            }
        }
        catch (IOException)
        {
            if (active == process)
            {
                active = null;
                stop.Enabled = false;
                status.Text = "与 scrcpy 的连接已断开。";
            }
        }
        finally { process.Dispose(); }
    }

    private async Task StopAsync()
    {
        if (active is not { } process || completion is not { } finished) return;
        stopping = true;
        try
        {
            if (!process.HasExited) process.CloseMainWindow();
            await finished.WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (TimeoutException)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            await finished;
        }
        finally { stopping = false; }
    }
}
