using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PcTelemetry;

internal enum UsbScreenPowerState { Awake, Suspended, ShuttingDown }

internal sealed class UsbScreenPower(UsbScreenSync screen, string serial) : IDisposable
{
    private readonly object sync = new();
    private UsbScreenPowerState? state;
    private DateTime latestEvent = DateTime.MinValue;
    private CancellationTokenSource? cancellation;
    private Task operation = Task.CompletedTask;
    private bool disposed;

    internal Task Change(UsbScreenPowerState next, DateTime time, bool sendCommand = true)
    {
        lock (sync)
        {
            if (disposed || time < latestEvent) return Task.CompletedTask;
            latestEvent = time;
            if (state == UsbScreenPowerState.ShuttingDown && next == UsbScreenPowerState.Suspended) return operation;
            if (next == state && next != UsbScreenPowerState.ShuttingDown) return operation;
            state = next;
            var previous = operation;
            var previousCancellation = cancellation;
            previousCancellation?.Cancel();
            var current = new CancellationTokenSource(next switch
            {
                UsbScreenPowerState.Suspended => TimeSpan.FromMilliseconds(1500),
                UsbScreenPowerState.ShuttingDown => TimeSpan.FromSeconds(4),
                _ => TimeSpan.FromMinutes(2)
            });
            cancellation = current;
            operation = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                previousCancellation?.Dispose();
                if (sendCommand) await ApplyAsync(next, current.Token).ConfigureAwait(false);
            });
            return operation;
        }
    }

    private async Task ApplyAsync(UsbScreenPowerState next, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (next == UsbScreenPowerState.Awake)
            {
                while (!await screen.WakeAsync(serial, token).ConfigureAwait(false))
                    await Task.Delay(2000, token).ConfigureAwait(false);
            }
            else await screen.SleepAsync(serial, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine($"USB screen command failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            if (cancellation is not { } active) return;
            cancellation = null;
            active.Cancel();
            _ = operation.ContinueWith(_ => active.Dispose(), TaskScheduler.Default);
        }
    }
}

// The scheduled task can run before logon and has no interactive window.
internal sealed class UsbSuspendResumeNotifications : IDisposable
{
    private const uint DeviceNotifyCallback = 2;
    private const uint Suspend = 0x0004;
    private const uint ResumeAutomatic = 0x0012;
    private readonly Callback callback;
    private readonly nint registration;

    internal UsbSuspendResumeNotifications(UsbScreenPower power)
    {
        callback = (_, type, _) =>
        {
            if (type == Suspend)
            {
                // Windows gives applications about two seconds before suspension.
                power.Change(UsbScreenPowerState.Suspended, DateTime.UtcNow).Wait(1600);
            }
            else if (type == ResumeAutomatic)
                _ = power.Change(UsbScreenPowerState.Awake, DateTime.UtcNow);
            return 0;
        };
        var parameters = new SubscribeParameters { Callback = callback };
        var result = PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, ref parameters, out registration);
        if (result != 0) throw new Win32Exception((int)result);
    }

    public void Dispose()
    {
        PowerUnregisterSuspendResumeNotification(registration);
        GC.KeepAlive(callback);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint Callback(nint context, uint type, nint setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct SubscribeParameters
    {
        internal Callback Callback;
        internal nint Context;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerRegisterSuspendResumeNotification(uint flags,
        ref SubscribeParameters recipient, out nint registrationHandle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerUnregisterSuspendResumeNotification(nint registrationHandle);
}
