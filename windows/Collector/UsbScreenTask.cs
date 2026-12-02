using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32;

namespace PcTelemetry;

internal static class UsbScreenTask
{
    private static string Sid => WindowsIdentity.GetCurrent().User!.Value;
    private static string Name => $"PC Telemetry USB Screen {Sid}";
    private const string TaskVersion = "2";

    private static dynamic Scheduler()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        return service;
    }

    private static dynamic TaskFolder() => Scheduler().GetFolder(@"\");

    internal static bool Exists()
    {
        try { return TaskFolder().GetTask(Name) != null; }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070002)) { return false; }
        catch (FileNotFoundException) { return false; }
    }

    internal static string Definition(string sid, string collector, string adb)
    {
        // S4U runs locally under the USB-authorized user's identity, even before interactive logon.
        // The task neither stores a password nor requests an elevated token.
        return $"""
            <Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Version>{TaskVersion}</Version></RegistrationInfo>
              <Triggers>
                <BootTrigger><Enabled>true</Enabled></BootTrigger>
                <LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(sid)}</UserId></LogonTrigger>
              </Triggers>
              <Principals><Principal id="User"><UserId>{SecurityElement.Escape(sid)}</UserId><LogonType>S4U</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
              </Settings>
              <Actions Context="User"><Exec>
                <Command>{SecurityElement.Escape(collector)}</Command>
                <Arguments>--usb-screen-sync "{SecurityElement.Escape(adb)}" "$(Arg0)"</Arguments>
              </Exec></Actions>
            </Task>
            """;
    }

    internal static async Task<string> EnableAsync(string adb)
    {
        var collector = Path.Combine(AppContext.BaseDirectory, "Collector.exe");
        using var preference = Registry.CurrentUser.CreateSubKey(UsbScreenSync.PreferenceKey);
        dynamic folder = TaskFolder();
        dynamic task = folder.RegisterTask(Name, Definition(Sid, collector, adb), 2, Sid, null, 2, null);
        try
        {
            preference.DeleteValue("Error", false);
            preference.DeleteValue("Serial", false);
            // Only this explicit request may bind a phone. Startup triggers can use an existing binding only.
            task.Run("bind");
            for (var i = 0; i < 180; i++)
            {
                await Task.Delay(300);
                if (preference.GetValue("Error") is string error) throw new IOException(error);
                if (preference.GetValue("Serial") is string serial) return serial;
            }
            throw new IOException("Windows 后台任务未能完成绑定。请检查任务计划程序、本地账户权限和 USB 调试授权。");
        }
        catch
        {
            Disable();
            throw;
        }
    }

    internal static void Disable()
    {
        dynamic folder = TaskFolder();
        dynamic task = folder.GetTask(Name);
        task.Enabled = false;
        Stop(task);
        folder.DeleteTask(Name, 0);
        Registry.CurrentUser.DeleteSubKeyTree(UsbScreenSync.PreferenceKey, false);
    }

    internal static void RefreshForCurrentCollector()
    {
        using var preference = Registry.CurrentUser.OpenSubKey(UsbScreenSync.PreferenceKey);
        if (preference?.GetValue("Serial") is not string { Length: > 0 }) return;

        dynamic folder = TaskFolder();
        dynamic task;
        try { task = folder.GetTask(Name); }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070002)) { return; }
        catch (FileNotFoundException) { return; }
        if (!(bool)task.Enabled) return;

        dynamic definition = task.Definition;
        dynamic action = definition.Actions.Item(1);
        var collector = Path.Combine(AppContext.BaseDirectory, "Collector.exe");
        if ((string)definition.RegistrationInfo.Version != TaskVersion ||
            !string.Equals((string)action.Path, collector, StringComparison.OrdinalIgnoreCase))
        {
            action.Path = collector;
            definition.RegistrationInfo.Version = TaskVersion;
            task = folder.RegisterTaskDefinition(Name, definition, 4, Sid, null, 2, null);
            Stop(task);
        }
        if ((int)task.State == 3) task.Run("listen");
    }

    private static void Stop(dynamic task)
    {
        try { task.Stop(0); }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x8004130B)) { } // Already stopped.
    }

    internal static async Task<bool> TestAsync(bool wake, string? unboundAdb)
    {
        // Use the same limited account as the startup task, including for a user-selected adb.exe.
        // A separate on-demand task can run while the shutdown listener is active.
        dynamic scheduler = Scheduler();
        dynamic folder = scheduler.GetFolder(@"\");
        var collector = Path.Combine(AppContext.BaseDirectory, "Collector.exe");
        dynamic definition;
        if (unboundAdb is null) definition = folder.GetTask(Name).Definition;
        else
        {
            definition = scheduler.NewTask(0);
            definition.XmlText = Definition(Sid, collector, unboundAdb);
        }
        ConfigureTestDefinition(definition, collector, wake, unboundAdb is not null);
        var name = $"PC Telemetry USB test {Guid.NewGuid():N}";
        dynamic task = folder.RegisterTaskDefinition(name, definition, 2, Sid, null, 2, null);
        try
        {
            task.Run(null);
            for (var i = 0; i < 140; i++)
            {
                await Task.Delay(250);
                int result = task.LastTaskResult;
                if ((int)task.State == 3 && result != 0x41303) return result == 0;
            }
            task.Stop(0);
            throw new TimeoutException("手机测试超时，请检查 USB 连接和调试授权。");
        }
        finally { folder.DeleteTask(name, 0); }
    }

    internal static void ConfigureTestDefinition(dynamic definition, string collector, bool wake, bool allowUnbound)
    {
        definition.Triggers.Clear();
        definition.Settings.ExecutionTimeLimit = "PT30S";
        dynamic action = definition.Actions.Item(1);
        action.Path = collector; // A saved binding may point at an older portable release.
        const string parameter = "\"$(Arg0)\"";
        string arguments = action.Arguments;
        if (!arguments.EndsWith(parameter, StringComparison.Ordinal))
            throw new InvalidDataException("无法读取 USB 联动配置，请重新绑定手机。");
        action.Arguments = arguments[..^parameter.Length] + (wake ? "test-wake" : "test-sleep") +
            (allowUnbound ? " --allow-unbound" : "");
    }

    internal static string? FindAdb()
    {
        var directories = new List<string> { Path.Combine(AppContext.BaseDirectory, "platform-tools") };
        foreach (var key in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
            if (Environment.GetEnvironmentVariable(key) is { Length: > 0 } sdk)
                directories.Add(Path.Combine(sdk, "platform-tools"));
        directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Android", "Sdk", "platform-tools"));
        directories.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        directories.Add(Path.Combine(AppContext.BaseDirectory, "scrcpy"));
        return directories.Select(dir => dir.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(dir => Path.Combine(dir, "adb.exe")).FirstOrDefault(File.Exists);
    }
}
