using System.Security.Principal;
using PcTelemetry;

internal static class UsbScreenTests
{
    internal static async Task RunAsync(Action<string, bool> check)
    {
        var calls = new List<string>();
        string? usb = null;
        var wakeSucceeds = true;
        var sync = new UsbScreenSync((args, _) =>
        {
            calls.Add(string.Join(" ", args));
            if (args.SequenceEqual(new[] { "-d", "get-serialno" })) return Task.FromResult(usb);
            return Task.FromResult<string?>(args[^1] == "KEYCODE_WAKEUP" && !wakeSucceeds ? null : "");
        });
        const string serial = "PHONE123";
        foreach (var other in new string?[] { null, "unknown", "OTHER" })
        {
            usb = other;
            calls.Clear();
            bool woke = await sync.WakeAsync(serial, default);
            await sync.SleepAsync(serial, default);
            check("Absent or other USB target receives no screen commands",
                !woke && calls.SequenceEqual(new[] { "-d get-serialno", "-d get-serialno" }));
        }
        usb = serial;
        calls.Clear();
        check("Bound phone wakes and dismisses keyguard", await sync.WakeAsync(serial, default));
        await sync.SleepAsync(serial, default);
        check("USB actions target the bound serial without toggling power or launching an app", calls.SequenceEqual(new[]
        {
            "-d get-serialno", "-s PHONE123 shell input keyevent KEYCODE_WAKEUP", "-s PHONE123 shell wm dismiss-keyguard",
            "-d get-serialno", "-s PHONE123 shell input keyevent KEYCODE_SLEEP"
        }));
        calls.Clear();
        wakeSucceeds = false;
        check("Failed wake can retry without dismissing keyguard", !await sync.WakeAsync(serial, default) && calls.Count == 2);

        calls.Clear();
        check("A missing binding never falls back to another phone",
            !await sync.TestAsync(null, true, false, default) && calls.Count == 0);
        check("Bound screen test respects a failed wake", !await sync.TestAsync(serial, true, false, default));
        usb = "OTHER";
        calls.Clear();
        check("Bound sleep test rejects a different USB phone",
            !await sync.TestAsync(serial, false, false, default) && calls.SequenceEqual(new[] { "-d get-serialno" }));
        calls.Clear();
        check("One-off sleep uses the sole USB phone",
            await sync.TestAsync(null, false, true, default) && calls[^1] == "-s OTHER shell input keyevent KEYCODE_SLEEP");
        wakeSucceeds = true;
        check("One-off wake dismisses keyguard", await sync.TestAsync(null, true, true, default) &&
            calls[^1] == "-s OTHER shell wm dismiss-keyguard");
        var failedSleep = new UsbScreenSync((args, _) => Task.FromResult(args[0] == "-d" ? serial : null));
        check("A rejected sleep command reports failure", !await failedSleep.TestAsync(serial, false, false, default));

        // Let the actual Windows scheduler parse the definition without registering a boot task.
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        scheduler.Connect();
        dynamic task = scheduler.NewTask(0);
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        task.XmlText = UsbScreenTask.Definition(sid, @"C:\PC & tools\Collector.exe", @"C:\Android & tools\adb.exe");
        check("Screen task has boot and logon triggers and can run locally before login",
            (int)task.Triggers.Count == 2 && (int)task.Triggers.Item(1).Type == 8 &&
            (int)task.Triggers.Item(2).Type == 9 && (int)task.Principal.LogonType == 2 &&
            (int)task.Principal.RunLevel == 0 && (string)task.Settings.ExecutionTimeLimit == "PT0S");
        check("Scheduler preserves executable paths and the explicit device-binding argument",
            (string)task.Actions.Item(1).Path == @"C:\PC & tools\Collector.exe" &&
            (string)task.Actions.Item(1).Arguments == "--usb-screen-sync \"C:\\Android & tools\\adb.exe\" \"$(Arg0)\"");
        foreach (var bound in new[] { true, false })
        {
            task.XmlText = UsbScreenTask.Definition(sid, @"C:\Old\Collector.exe", @"C:\Android & tools\adb.exe");
            UsbScreenTask.ConfigureTestDefinition(task, @"C:\New\Collector.exe", wake: bound, allowUnbound: !bound);
            check("Manual task has no startup triggers and uses the current Collector and configured ADB",
                (int)task.Triggers.Count == 0 && (string)task.Settings.ExecutionTimeLimit == "PT30S" &&
                (string)task.Actions.Item(1).Path == @"C:\New\Collector.exe" &&
                (string)task.Actions.Item(1).Arguments == "--usb-screen-sync \"C:\\Android & tools\\adb.exe\" " +
                    (bound ? "test-wake" : "test-sleep --allow-unbound"));
        }
    }
}
