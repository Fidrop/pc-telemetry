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

        await CheckPowerTransitionsAsync(check, serial);
        CheckPhoneView(check, serial);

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
        check("New scheduled tasks carry the sleep and resume listener version",
            (string)task.RegistrationInfo.Version == "2");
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

    private static void CheckPhoneView(Action<string, bool> check, string serial)
    {
        check("Phone viewer uses the only USB phone when unbound", UsbPhoneView.SelectSerial(null, serial) == serial);
        foreach (var target in new string?[] { null, "OTHER" })
        {
            try
            {
                UsbPhoneView.SelectSerial(serial, target);
                check("Phone viewer rejects an absent or different USB phone", false);
            }
            catch (IOException) { check("Phone viewer rejects an absent or different USB phone", true); }
        }
        const string path = @"C:\Phone tools\scrcpy.exe";
        const string adb = @"C:\Phone tools\adb.exe";
        var screen = UsbPhoneView.BuildStartInfo(path, adb, serial, PhoneViewMode.Screen);
        check("Screen mirroring enables control and disables audio", screen.ArgumentList.SequenceEqual(new[]
            { "--serial=" + serial, "--no-audio" }) && screen.Environment["ADB"] == adb);
        foreach (var (mode, facing) in new[] { (PhoneViewMode.FrontCamera, "front"), (PhoneViewMode.RearCamera, "back") })
        {
            var camera = UsbPhoneView.BuildStartInfo(path, adb, serial, mode);
            check("Camera opens the requested lens without control or microphone", camera.ArgumentList.SequenceEqual(new[]
                { "--serial=" + serial, "--no-audio", "--video-source=camera", "--camera-facing=" + facing, "--no-control" }));
        }
    }

    private static async Task CheckPowerTransitionsAsync(Action<string, bool> check, string serial)
    {
        var commands = new List<string>();
        var usb = serial;
        var usbMissing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var screen = new UsbScreenSync((args, _) =>
        {
            if (args[0] != "-d")
            {
                commands.Add(args[^1]);
                return Task.FromResult<string?>("");
            }
            if (usb.Length != 0) return Task.FromResult<string?>(usb);
            usbMissing.TrySetResult();
            return Task.FromResult<string?>(null);
        });
        using var power = new UsbScreenPower(screen, serial);
        var now = DateTime.UtcNow;
        using (var registration = new UsbSuspendResumeNotifications(power))
        {
            check("Windows accepts suspend and resume callback registration", true);
        }
        await power.Change(UsbScreenPowerState.Awake, now, sendCommand: false);
        check("Updating the saved listener leaves the phone screen alone", commands.Count == 0);
        await power.Change(UsbScreenPowerState.Suspended, now.AddSeconds(1));
        await power.Change(UsbScreenPowerState.Suspended, now.AddSeconds(2));
        check("Duplicate sleep signals only send one screen-off command", commands.SequenceEqual(new[] { "KEYCODE_SLEEP" }));
        usb = "";
        var resume = power.Change(UsbScreenPowerState.Awake, now.AddSeconds(3));
        await usbMissing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        usb = serial;
        await resume.WaitAsync(TimeSpan.FromSeconds(5));
        await power.Change(UsbScreenPowerState.Suspended, now.AddSeconds(2.5));
        check("Resume retries USB and ignores an older sleep notification", commands.SequenceEqual(new[]
            { "KEYCODE_SLEEP", "KEYCODE_WAKEUP", "dismiss-keyguard" }));

        await power.Change(UsbScreenPowerState.Suspended, now.AddSeconds(4));
        usb = "";
        usbMissing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = power.Change(UsbScreenPowerState.Awake, now.AddSeconds(5));
        await usbMissing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var suspend = power.Change(UsbScreenPowerState.Suspended, now.AddSeconds(6));
        await Task.WhenAll(retry, suspend).WaitAsync(TimeSpan.FromSeconds(5));
        check("A new sleep cancels an outstanding USB wake retry", commands.SequenceEqual(new[]
            { "KEYCODE_SLEEP", "KEYCODE_WAKEUP", "dismiss-keyguard", "KEYCODE_SLEEP" }));
    }
}
