using System.Runtime.InteropServices;
using PadX.Core;

namespace PadX.Actions;

/// <summary>Owns the Core Audio endpoint volume and enumerator for one slide.</summary>
internal sealed class EndpointVolume : ILevelControl
{
    private readonly IDeviceEnumerator enumerator;
    private readonly IEndpointVolume volume;
    private readonly string endpointId;
    private readonly string endpointName;
    private readonly Action<string>? diagnostic;
    private bool disposed;
    private long? lastWriteLog;
    private string? pendingWriteLog;

    public EndpointVolume(Action<string>? diagnostic)
    {
        this.diagnostic = diagnostic;
        enumerator = (IDeviceEnumerator)new DeviceEnumerator();
        try
        {
            var device = GetDefaultDevice();
            try
            {
                device.GetId(out endpointId);
                endpointName = GetEndpointName(device, endpointId);
                var id = typeof(IEndpointVolume).GUID;
                try
                {
                    device.Activate(in id, 23, 0, out var endpoint);
                    volume = (IEndpointVolume)endpoint;
                }
                catch (COMException ex)
                {
                    throw EndpointError("activate master volume", ex);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
        catch
        {
            Marshal.ReleaseComObject(enumerator);
            throw;
        }
    }

    public int ReadLevel()
    {
        try
        {
            var scalar = ReadScalar();
            string muted;
            try
            {
                volume.GetMute(out var isMuted);
                muted = isMuted.ToString();
            }
            catch (COMException ex)
            {
                muted = $"unknown (0x{ex.HResult:X8})";
            }
            diagnostic?.Invoke(FormattableString.Invariant(
                $"Volume [{endpointName}] (default multimedia render): current={scalar:P2}, muted={muted}"));
            return ToPercent(scalar);
        }
        catch (COMException ex)
        {
            throw EndpointError("read master volume", ex);
        }
    }

    public LevelChange SetLevel(int percent)
    {
        try
        {
            EnsureDefaultEndpoint();
            var before = ReadScalar();
            var requested = (float)LevelReadback.ToScalar(percent);
            if (Math.Abs(before - requested) > LevelReadback.ScalarResolution)
                volume.SetMasterVolumeLevelScalar(requested, 0);

            var after = ReadScalar();
            var observed = LevelReadback.ObserveVolume(before, requested, after);
            if (observed == VolumeReadback.Unchanged)
            {
                // Some endpoints apply the setter asynchronously. Let a final slide update settle as well.
                Thread.Sleep(20);
                after = ReadScalar();
                observed = LevelReadback.ObserveVolume(before, requested, after);
            }
            LogWrite(before, requested, after, observed);
            if (observed == VolumeReadback.Unexpected)
                throw new InvalidOperationException($"Core Audio reported a master-volume change opposite to the requested direction on '{endpointName}'.");
            // A coarse or delayed endpoint can stay at the current step for several small requests.
            // The runner keeps accumulating movement and publishes only actual readback changes.
            return new LevelChange(ToPercent(before), ToPercent(after));
        }
        catch (COMException ex)
        {
            throw EndpointError("set or verify master volume", ex);
        }
    }

    private static int ToPercent(float scalar) => (int)Math.Round(scalar * 100, MidpointRounding.AwayFromZero);

    private void LogWrite(float before, float requested, float after, VolumeReadback observed)
    {
        var now = Environment.TickCount64;
        pendingWriteLog = FormattableString.Invariant(
            $"Volume [{endpointName}]: before={before:P2}, requested={requested:P2}, after={after:P2} ({observed}).");
        if (observed == VolumeReadback.Unexpected || lastWriteLog is null || now - lastWriteLog.Value >= 250)
        {
            diagnostic?.Invoke(pendingWriteLog);
            pendingWriteLog = null;
            lastWriteLog = now;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try
        {
            Marshal.ReleaseComObject(volume);
            if (pendingWriteLog is { } last)
                diagnostic?.Invoke(last);
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private float ReadScalar()
    {
        volume.GetMasterVolumeLevelScalar(out var scalar);
        if (scalar is < 0 or > 1 || !float.IsFinite(scalar))
            throw new InvalidOperationException($"Core Audio reported an invalid master-volume level on '{endpointName}'.");
        return scalar;
    }

    private IDevice GetDefaultDevice()
    {
        try
        {
            const int Render = 0;
            const int Multimedia = 1;
            enumerator.GetDefaultAudioEndpoint(Render, Multimedia, out var device);
            return device;
        }
        catch (COMException ex)
        {
            throw new InvalidOperationException(
                $"Could not open the default multimedia playback endpoint (HRESULT 0x{ex.HResult:X8}). Check Windows Sound output and start a new slide.", ex);
        }
    }

    private void EnsureDefaultEndpoint()
    {
        var current = GetDefaultDevice();
        try
        {
            current.GetId(out var currentId);
            if (!string.Equals(endpointId, currentId, StringComparison.Ordinal))
            {
                var currentName = GetEndpointName(current, currentId);
                throw new InvalidOperationException(
                    $"Default playback changed from '{endpointName}' to '{currentName}'. Start a new slide to use the new endpoint.");
            }
        }
        finally
        {
            Marshal.ReleaseComObject(current);
        }
    }

    private InvalidOperationException EndpointError(string operation, COMException ex) =>
        new($"Could not {operation} on '{endpointName}' (HRESULT 0x{ex.HResult:X8}): {ex.Message}", ex);

    private static string GetEndpointName(IDevice device, string fallback)
    {
        try
        {
            device.OpenPropertyStore(0, out var properties);
            try
            {
                var key = new PropertyKey(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
                properties.GetValue(in key, out var value);
                try
                {
                    return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? fallback : fallback;
                }
                finally
                {
                    PropVariantClear(ref value);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(properties);
            }
        }
        catch (COMException)
        {
            return fallback;
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropertyVariant value);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Format, uint Id);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyVariant
    {
        public ushort Type;
        private ushort reserved1, reserved2, reserved3;
        public nint Pointer;
        private nint tail;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator;

    // The declarations retain native vtable order through the last method used.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, uint stateMask, out nint devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Activate(in Guid iid, uint context, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void OpenPropertyStore(uint access, out IPropertyStore properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(in PropertyKey key, out PropertyVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        void RegisterControlChangeNotify(nint notify);
        void UnregisterControlChangeNotify(nint notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float decibels, nint context);
        void SetMasterVolumeLevelScalar(float scalar, nint context);
        void GetMasterVolumeLevel(out float decibels);
        void GetMasterVolumeLevelScalar(out float scalar);
        void SetChannelVolumeLevel(uint channel, float decibels, nint context);
        void SetChannelVolumeLevelScalar(uint channel, float scalar, nint context);
        void GetChannelVolumeLevel(uint channel, out float decibels);
        void GetChannelVolumeLevelScalar(uint channel, out float scalar);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, nint context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
