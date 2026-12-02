using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using Microsoft.Win32;

namespace PcTelemetry;

internal sealed class UsbScreenSync(Func<string[], CancellationToken, Task<string?>> adb)
{
    internal const string PreferenceKey = @"Software\PcTelemetry\UsbScreen";
    internal const string ShutdownQuery = "*[System[Provider[@Name='User32'] and EventID=1074]]";
    internal const string ModernStandbyQuery = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=506 or EventID=507)]]";

    internal static async Task<int> RunAsync(string executable, bool bind, bool listenOnly)
    {
        using var preference = Registry.CurrentUser.CreateSubKey(PreferenceKey);
        try
        {
            var screen = new UsbScreenSync((arguments, token) => RunAdbAsync(executable, arguments, token));
            // Subscribe before waking. A shutdown request must win even if USB is still enumerating.
            using var stopWake = new CancellationTokenSource();
            using var shutdown = new SemaphoreSlim(0, int.MaxValue);
            using var watcher = new EventLogWatcher(new EventLogQuery("System", PathType.LogName, ShutdownQuery));
            watcher.EventRecordWritten += (_, eventArgs) =>
            {
                using var record = eventArgs.EventRecord;
                if (record is null) return;
                stopWake.Cancel();
                shutdown.Release();
            };
            watcher.Enabled = true;
            var serial = preference.GetValue("Serial") as string;
            if (bind)
            {
                // Give the user time to accept Android's first USB debugging prompt.
                using var enrollment = CancellationTokenSource.CreateLinkedTokenSource(stopWake.Token);
                enrollment.CancelAfter(TimeSpan.FromSeconds(25));
                serial = null;
                try
                {
                    while (serial is null)
                    {
                        var candidate = await screen.UsbSerialAsync(enrollment.Token);
                        if (candidate is not null &&
                            await RunAdbAsync(executable, ["-s", candidate, "get-state"], enrollment.Token) == "device")
                            serial = candidate;
                        else await Task.Delay(1000, enrollment.Token);
                    }
                }
                catch (OperationCanceledException) when (!stopWake.IsCancellationRequested) { }
                if (serial is null)
                    throw new IOException("请用数据线连接一台手机，开启 USB 调试，在手机上允许这台电脑，然后重试。");
                if (!await screen.WakeAsync(serial, stopWake.Token))
                    throw new IOException("手机已识别，但亮屏指令未成功。请检查手机上的 USB 调试授权。");
                preference.SetValue("Serial", serial);
            }
            if (string.IsNullOrEmpty(serial)) return 1;
            using var power = new UsbScreenPower(screen, serial);
            var started = DateTime.UtcNow;
            using var standby = new EventLogWatcher(new EventLogQuery("System", PathType.LogName, ModernStandbyQuery));
            standby.EventRecordWritten += (_, eventArgs) =>
            {
                using var record = eventArgs.EventRecord;
                if (record?.TimeCreated is not { } time) return;
                _ = power.Change(record.Id == 506 ? UsbScreenPowerState.Suspended : UsbScreenPowerState.Awake,
                    time.ToUniversalTime());
            };
            standby.Enabled = true;
            using var suspendResume = new UsbSuspendResumeNotifications(power);
            _ = power.Change(UsbScreenPowerState.Awake, started,
                sendCommand: !bind && !listenOnly && !stopWake.IsCancellationRequested);
            while (true)
            {
                await shutdown.WaitAsync();
                await power.Change(UsbScreenPowerState.ShuttingDown, DateTime.UtcNow);
            }
        }
        catch (OperationCanceledException) { return 0; }
        catch (Exception ex) when (ex is IOException or Win32Exception or EventLogException or UnauthorizedAccessException)
        {
            if (bind) preference.SetValue("Error", ex.Message);
            return 1;
        }

    }

    internal async Task<string?> UsbSerialAsync(CancellationToken token)
    {
        // -d selects a physical USB transport and fails on ambiguous or unauthorized devices.
        var serial = await adb(["-d", "get-serialno"], token);
        return !string.IsNullOrWhiteSpace(serial) && serial != "unknown" && !serial.Any(char.IsWhiteSpace)
            ? serial : null;
    }

    internal async Task<bool> WakeAsync(string serial, CancellationToken token)
    {
        if (await UsbSerialAsync(token) != serial) return false;
        if (await adb(["-s", serial, "shell", "input", "keyevent", "KEYCODE_WAKEUP"], token) is null) return false;
        return await adb(["-s", serial, "shell", "wm", "dismiss-keyguard"], token) is not null;
    }

    internal async Task<bool> SleepAsync(string serial, CancellationToken token)
    {
        return await UsbSerialAsync(token) == serial &&
            await adb(["-s", serial, "shell", "input", "keyevent", "KEYCODE_SLEEP"], token) is not null;
    }

    internal static async Task<int> RunTestAsync(string executable, bool wake, bool allowUnbound)
    {
        try
        {
            using var preference = Registry.CurrentUser.OpenSubKey(PreferenceKey);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var screen = new UsbScreenSync((args, token) => RunAdbAsync(executable, args, token));
            return await screen.TestAsync(preference?.GetValue("Serial") as string, wake, allowUnbound, deadline.Token) ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or OperationCanceledException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    internal async Task<bool> TestAsync(string? serial, bool wake, bool allowUnbound, CancellationToken token)
    {
        if (serial is null && allowUnbound) serial = await UsbSerialAsync(token);
        if (string.IsNullOrEmpty(serial)) return false;
        return wake ? await WakeAsync(serial, token) : await SleepAsync(serial, token);
    }

    internal static async Task<string?> RunAdbAsync(string executable, string[] arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(executable)! };
        foreach (var variable in new[] { "ADB_SERVER_SOCKET", "ANDROID_ADB_SERVER_ADDRESS", "ANDROID_ADB_SERVER_PORT", "ANDROID_SERIAL" })
            start.Environment.Remove(variable);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("无法启动 adb.exe。");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(limit.Token));
            return process.ExitCode == 0 ? (await output).Trim() : null;
        }
        catch (OperationCanceledException)
        {
            // Leave the shared ADB server and other clients alone.
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
