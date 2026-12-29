using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using PadX.Input.Processing;
using static PadX.Input.RawInputNative;

namespace PadX.Input;

/// <summary>Receives Windows Precision Touchpad input through a hidden, message-only window.</summary>
public sealed unsafe class RawTouchpadReader
{
    private readonly Action<CaptureEvent> emit;
    private readonly bool includeRaw;
    private readonly Dictionary<nint, DeviceState> devices = [];
    private readonly WindowProc windowProc;
    private ExceptionDispatchInfo? fatal;
    private int nextDeviceId;
    private int packetReports;
    public Action<long, int>? InputMeasured { get; init; }

    /// <param name="emit">Called synchronously on the window thread for capture events.</param>
    /// <param name="includeRaw">Keep raw packet records for capture and replay. Live control needs only decoded events.</param>
    public RawTouchpadReader(Action<CaptureEvent> emit, bool includeRaw = true)
    {
        this.includeRaw = includeRaw;
        this.emit = emit;
        windowProc = OnMessage;
    }

    /// <summary>Registers for touchpad input and runs the message loop on the calling thread.</summary>
    public void Run(CancellationToken cancellationToken) => Run(cancellationToken, null);

    /// <summary>Runs capture and signals successful registration before starting the message loop.</summary>
    public void Run(CancellationToken cancellationToken, Action? onRegistered)
    {
        var instance = GetModuleHandleW(null);
        if (instance == 0)
            throw Failed("GetModuleHandleW");

        var className = $"PadX.RawInput.{Guid.NewGuid():N}";
        var windowClass = new WindowClass
        {
            Instance = instance,
            Name = className,
            Proc = Marshal.GetFunctionPointerForDelegate(windowProc)
        };
        if (RegisterClassW(ref windowClass) == 0)
            throw Failed("RegisterClassW");

        nint window = 0;
        var registered = false;
        try
        {
            window = CreateWindowExW(0, className, "", 0, 0, 0, 0, 0, new nint(-3), 0, instance, 0);
            if (window == 0)
                throw Failed("CreateWindowExW");

            SetRegistration(window, Sink | Notify);
            registered = true;
            using var stop = cancellationToken.Register(() => PostMessageW(window, Close, 0, 0));

            DiscoverAttachedDevices();
            if (devices.Count == 0)
                Diagnostic(DateTimeOffset.UtcNow, null,
                    "No Precision Touchpad HID collection is listed. Use the built-in touchpad in a local Windows session; waiting for input.");

            if (!cancellationToken.IsCancellationRequested)
                onRegistered?.Invoke();

            int result;
            while ((result = GetMessageW(out var message, 0, 0, 0)) > 0)
                DispatchMessageW(ref message);

            if (result < 0)
                throw Failed("GetMessageW");
            fatal?.Throw();
        }
        finally
        {
            // Deregister before destroying the window and always release the native callback.
            if (registered)
            {
                try { SetRegistration(0, Remove); }
                catch (Win32Exception ex) { Console.Error.WriteLine(ex.Message); }
            }
            if (window != 0)
                DestroyWindow(window);
            UnregisterClassW(className, instance);
            GC.KeepAlive(windowProc);
            foreach (var state in devices.Values)
                state.Reader?.Reset("capture stopped");
            devices.Clear();
        }
    }

    private nint OnMessage(nint window, uint message, nuint wParam, nint lParam)
    {
        if (message == Close)
        {
            PostQuitMessage(0);
            return 0;
        }

        try
        {
            if (message == InputMessage)
            {
                var started = InputMeasured == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                packetReports = 0;
                HandleInput(lParam, DateTimeOffset.UtcNow);
                InputMeasured?.Invoke(System.Diagnostics.Stopwatch.GetTimestamp() - started, packetReports);
            }
            else if (message == DeviceChange)
            {
                var now = DateTimeOffset.UtcNow;
                if (wParam == 1)
                {
                    TryDiscover(lParam, now, notify: true);
                }
                else if (wParam == 2 && devices.Remove(lParam, out var state))
                {
                    state.Reader?.Reset("the device was removed");
                    emit(new CaptureEvent("removed", now, state.Id));
                }
                return 0;
            }
        }
        catch (Exception ex)
        {
            // Exceptions must never cross the native window-procedure boundary.
            fatal = ExceptionDispatchInfo.Capture(ex);
            PostQuitMessage(1);
        }

        if (message == InputMessage && (wParam & 0xFF) != 0)
            return 0;
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static void SetRegistration(nint window, uint flags)
    {
        var registration = new Registration
        {
            Page = HidTouchpad.Digitizers, Usage = HidTouchpad.Touchpad, Flags = flags, Window = window
        };
        if (!RegisterRawInputDevices(ref registration, 1, (uint)sizeof(Registration)))
            throw Failed("RegisterRawInputDevices for usage page 0x0D, usage 0x05");
    }

    private void DiscoverAttachedDevices()
    {
        try
        {
            var nativeSize = (uint)sizeof(DeviceListItem);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                uint count = 0;
                if (GetRawInputDeviceList(null, ref count, nativeSize) == uint.MaxValue)
                    throw Failed("GetRawInputDeviceList (size)");
                if (count == 0)
                    return;

                var list = new DeviceListItem[count];
                fixed (DeviceListItem* items = list)
                {
                    var received = GetRawInputDeviceList(items, ref count, nativeSize);
                    if (received == uint.MaxValue)
                    {
                        if (Marshal.GetLastPInvokeError() == 122 && attempt < 2)
                            continue;
                        throw Failed("GetRawInputDeviceList (devices)");
                    }
                    for (var i = 0; i < received; i++)
                    {
                        if (list[i].Type == Hid)
                            TryDiscover(list[i].Device, DateTimeOffset.UtcNow, notify: false);
                    }
                    return;
                }
            }
        }
        catch (Win32Exception ex)
        {
            Diagnostic(DateTimeOffset.UtcNow, null, $"Could not enumerate HID devices. {ex.Message} Listening for input.");
        }
    }

    private DeviceState? TryDiscover(nint handle, DateTimeOffset timestamp, bool notify)
    {
        if (devices.TryGetValue(handle, out var known))
            return known;

        DeviceInfo info = new() { Size = (uint)sizeof(DeviceInfo) };
        var infoSize = info.Size;
        if (GetRawInputDeviceInfoW(handle, InfoCommand, &info, ref infoSize) == uint.MaxValue)
        {
            if (notify)
                Diagnostic(timestamp, null, Failed($"GetRawInputDeviceInfoW for handle 0x{handle:X}").Message);
            return null;
        }
        if (info.Type != Hid || info.Page != HidTouchpad.Digitizers || info.Usage != HidTouchpad.Touchpad)
        {
            if (notify)
                Diagnostic(timestamp, null, $"Ignored device 0x{handle:X} with HID usage 0x{info.Page:X2}/0x{info.Usage:X2}.");
            return null;
        }

        var id = $"touchpad-{++nextDeviceId}";
        string path;
        try { path = ReadDeviceName(handle); }
        catch (Win32Exception ex)
        {
            path = $"raw-handle:0x{handle:X}";
            Diagnostic(timestamp, id, ex.Message);
        }

        TouchpadReportReader? reader = null;
        DeviceLayout? layout = null;
        string? error = null;
        try
        {
            var decoder = new HidTouchpad(ReadPreparsedData(handle));
            reader = new TouchpadReportReader(decoder.Layout,
                message => Diagnostic(DateTimeOffset.UtcNow, id, message), decoder.ReadField);
            layout = decoder.Layout;
        }
        catch (Exception ex) when (ex is InvalidDataException or Win32Exception)
        {
            error = $"Unsupported or unavailable touchpad {info.Vendor:X4}:{info.Product:X4}. {ex.Message} Raw reports will still be logged.";
        }

        var state = new DeviceState(id, reader);
        devices.Add(handle, state);
        emit(new CaptureEvent("device", timestamp, id, Device: new TouchpadDevice(path,
            info.Vendor, info.Product, info.Version, info.Page, info.Usage, layout)));
        if (error is not null)
            Diagnostic(timestamp, id, error);
        return state;
    }

    private static string ReadDeviceName(nint handle)
    {
        uint chars = 0;
        if (GetRawInputDeviceInfoW(handle, NameCommand, null, ref chars) == uint.MaxValue)
            throw Failed("GetRawInputDeviceInfoW (name size)");

        var name = new char[chars];
        fixed (char* buffer = name)
        {
            if (GetRawInputDeviceInfoW(handle, NameCommand, buffer, ref chars) == uint.MaxValue)
                throw Failed("GetRawInputDeviceInfoW (name)");
        }
        var end = Array.IndexOf(name, '\0');
        return new string(name, 0, end < 0 ? name.Length : end);
    }

    private static byte[] ReadPreparsedData(nint handle)
    {
        uint size = 0;
        if (GetRawInputDeviceInfoW(handle, PreparsedCommand, null, ref size) == uint.MaxValue)
            throw Failed("GetRawInputDeviceInfoW (preparsed size)");
        if (size == 0)
            throw new InvalidDataException("The device returned no HID preparsed data.");

        var bytes = new byte[size];
        fixed (byte* buffer = bytes)
        {
            var copied = GetRawInputDeviceInfoW(handle, PreparsedCommand, buffer, ref size);
            if (copied == uint.MaxValue)
                throw Failed("GetRawInputDeviceInfoW (preparsed data)");
            if (copied == 0 || copied > bytes.Length)
                throw new InvalidDataException("The device returned an invalid HID preparsed-data length.");
        }
        return bytes;
    }

    private void HandleInput(nint input, DateTimeOffset timestamp)
    {
        DeviceState? state = null;
        try
        {
            uint size = 0;
            var headerSize = (uint)sizeof(Header);
            if (GetRawInputData(input, InputCommand, null, ref size, headerSize) == uint.MaxValue)
                throw Failed("GetRawInputData (size)");
            if (size < headerSize || size > int.MaxValue)
                throw new InvalidDataException($"Unexpected RAWINPUT size {size}.");

            var buffer = new byte[size];
            fixed (byte* bytes = buffer)
            {
                var copied = GetRawInputData(input, InputCommand, bytes, ref size, headerSize);
                if (copied == uint.MaxValue)
                    throw Failed("GetRawInputData (payload)");
                if (copied < headerSize || copied > buffer.Length)
                    throw new InvalidDataException($"Unexpected RAWINPUT payload length {copied}.");

                var header = (Header*)bytes;
                if (header->Type != Hid)
                    return;

                state = TryDiscover(header->Device, timestamp, notify: true);
                if (state is null)
                    return;
                if (header->Size > copied || header->Size < headerSize + 8)
                    throw new InvalidDataException($"Unexpected RAWINPUT HID header size {header->Size}.");

                var hid = (uint*)(bytes + headerSize);
                var length = hid[0];
                var count = hid[1];
                if (length == 0 || count == 0 || (ulong)length * count > header->Size - headerSize - 8)
                    throw new InvalidDataException($"Invalid RAWHID dimensions: {count} reports of {length} bytes.");

                packetReports = (int)count;
                var reports = new ReadOnlySpan<byte>(hid + 2, (int)(length * count));
                for (var index = 0; index < count; index++)
                {
                    var report = reports.Slice(index * (int)length, (int)length).ToArray();
                    if (includeRaw)
                        emit(new CaptureEvent("raw", timestamp, state.Id,
                            Report: new RawHidReport(index, (int)count, (int)length, report)));
                    if (state.Reader?.Process(timestamp, report) is { } frame)
                        emit(new CaptureEvent("frame", frame.Timestamp, state.Id, Frame: frame));
                }
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException)
        {
            if (state is null)
            {
                foreach (var device in devices.Values)
                    device.Reader?.Reset("a RAWINPUT packet could not be associated with a device");
            }
            else
            {
                state.Reader?.Reset("a RAWINPUT packet was lost");
            }
            emit(new CaptureEvent("loss", timestamp, state?.Id, Message: ex.Message));
        }
    }

    private void Diagnostic(DateTimeOffset timestamp, string? deviceId, string message) =>
        emit(new CaptureEvent("diagnostic", timestamp, deviceId, Message: message));

    private sealed record DeviceState(string Id, TouchpadReportReader? Reader);
}
