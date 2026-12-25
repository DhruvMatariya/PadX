using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PadX.Input;

internal static unsafe class RawInputNative
{
    private const string User = "user32.dll";

    internal const uint InputMessage = 0x00FF;
    internal const uint DeviceChange = 0x00FE;
    internal const uint Close = 0x0010;
    internal const uint Destroy = 0x0002;
    internal const uint Hid = 2;
    internal const uint InputCommand = 0x10000003;
    internal const uint PreparsedCommand = 0x20000005;
    internal const uint NameCommand = 0x20000007;
    internal const uint InfoCommand = 0x2000000B;
    internal const uint Sink = 0x00000100;
    internal const uint Notify = 0x00002000;
    internal const uint Remove = 0x00000001;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate nint WindowProc(nint window, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WindowClass
    {
        public uint Style;
        public nint Proc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu, Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Registration
    {
        public ushort Page, Usage;
        public uint Flags;
        public nint Window;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Header
    {
        public uint Type, Size;
        public nint Device;
        public nuint WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DeviceListItem
    {
        public nint Device;
        public uint Type;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    internal struct DeviceInfo
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Type;
        [FieldOffset(8)] public uint Vendor;
        [FieldOffset(12)] public uint Product;
        [FieldOffset(16)] public uint Version;
        [FieldOffset(20)] public ushort Page;
        [FieldOffset(22)] public ushort Usage;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern nint GetModuleHandleW(string? moduleName);
    [DllImport(User, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern ushort RegisterClassW(ref WindowClass windowClass);
    [DllImport(User, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern bool UnregisterClassW(string name, nint instance);
    [DllImport(User, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport(User, ExactSpelling = true, SetLastError = true)]
    internal static extern bool DestroyWindow(nint window);
    [DllImport(User, ExactSpelling = true)]
    internal static extern void PostQuitMessage(int exitCode);
    [DllImport(User, ExactSpelling = true, SetLastError = true)]
    internal static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
    [DllImport(User, ExactSpelling = true, SetLastError = true)]
    internal static extern int GetMessageW(out Message message, nint window, uint min, uint max);
    [DllImport(User, ExactSpelling = true)]
    internal static extern nint DispatchMessageW(ref Message message);
    [DllImport(User, ExactSpelling = true)]
    internal static extern nint DefWindowProcW(nint window, uint message, nuint wParam, nint lParam);
    [DllImport(User, ExactSpelling = true, SetLastError = true)]
    internal static extern bool RegisterRawInputDevices(ref Registration devices, uint count, uint size);
    [DllImport(User, ExactSpelling = true, SetLastError = true)]
    internal static extern uint GetRawInputData(nint input, uint command, void* data, ref uint size, uint headerSize);
    [DllImport(User, ExactSpelling = true, SetLastError = true)]
    internal static extern uint GetRawInputDeviceInfoW(nint device, uint command, void* data, ref uint size);
    [DllImport(User, ExactSpelling = true, SetLastError = true)]
    internal static extern uint GetRawInputDeviceList(DeviceListItem* list, ref uint count, uint size);

    internal static Win32Exception Failed(string operation)
    {
        var error = Marshal.GetLastPInvokeError();
        return new Win32Exception(error, $"{operation} failed ({error}): {new Win32Exception(error).Message}");
    }
}
