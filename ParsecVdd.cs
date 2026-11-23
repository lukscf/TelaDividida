using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TelaDividida;

/// <summary>
/// Parsec Virtual Display Driver, used for the second virtual monitor (the VirtualDrivers driver drops to ~3 fps
/// per monitor when it creates two). Displays are added through IOCTLs and only live while we keep pinging the
/// driver, so a dead app never leaves a ghost monitor behind. Protocol as documented by the open-source
/// parsec-vdd project. Custom sizes live in HKLM\SOFTWARE\Parsec\vdd\0..4 (width, height, hz).
/// </summary>
public sealed class ParsecVdd : IDisposable
{
    static readonly Guid InterfaceGuid = new("00b41627-04c4-429e-a26e-0265cf50c8fa"); // read from DeviceClasses after install
    const uint IOCTL_ADD = 0x0022e004, IOCTL_REMOVE = 0x0022a008, IOCTL_UPDATE = 0x0022a00c, IOCTL_VERSION = 0x0022e010;
    public const string AdapterName = "Parsec Virtual Display";
    public const string RegKey = @"SOFTWARE\Parsec\vdd";

    readonly SafeFileHandle _h;
    readonly List<int> _displays = new();
    readonly System.Threading.Timer _keepAlive;
    readonly object _gate = new();

    ParsecVdd(SafeFileHandle h)
    {
        _h = h;
        _keepAlive = new System.Threading.Timer(_ => { try { lock (_gate) Ioctl(IOCTL_UPDATE, null); } catch { } }, null, 0, 100);
    }

    public static bool Installed => DevicePath() != null;

    public static ParsecVdd? Open()
    {
        var path = DevicePath();
        if (path == null) return null;
        var h = CreateFile(path, 0xC0000000 /*GENERIC_READ|WRITE*/, 3, IntPtr.Zero, 3 /*OPEN_EXISTING*/,
            0x80 | 0x20000000 | 0x40000000 | 0x80000000 /*NORMAL|NO_BUFFERING|OVERLAPPED|WRITE_THROUGH*/, IntPtr.Zero);
        if (h.IsInvalid) { Log.W($"parsec: open failed {Marshal.GetLastWin32Error()}"); return null; }
        return new ParsecVdd(h);
    }

    public int Version { get { lock (_gate) return (int)Ioctl(IOCTL_VERSION, null); } }

    public int AddDisplay()
    {
        lock (_gate)
        {
            int idx = (int)Ioctl(IOCTL_ADD, null);
            Ioctl(IOCTL_UPDATE, null);
            _displays.Add(idx);
            Log.W($"parsec: added display {idx}");
            return idx;
        }
    }

    public void RemoveAll()
    {
        lock (_gate)
        {
            foreach (var idx in _displays)
            {
                ushort data = (ushort)(((idx & 0xFF) << 8) | ((idx >> 8) & 0xFF));
                Ioctl(IOCTL_REMOVE, BitConverter.GetBytes(data));
                Log.W($"parsec: removed display {idx}");
            }
            _displays.Clear();
            Ioctl(IOCTL_UPDATE, null);
        }
    }

    public void Dispose()
    {
        try { RemoveAll(); } catch { }
        _keepAlive.Dispose();
        _h.Dispose();
    }

    unsafe uint Ioctl(uint code, byte[]? data)
    {
        var input = new byte[32];
        if (data != null) Array.Copy(data, input, Math.Min(data.Length, 32));
        uint output = 0;
        using var ev = new ManualResetEvent(false);
        var ov = new NativeOverlapped { EventHandle = ev.SafeWaitHandle.DangerousGetHandle() };
        fixed (byte* pin = input)
        {
            if (!DeviceIoControl(_h, code, pin, 32, &output, 4, IntPtr.Zero, &ov) && Marshal.GetLastWin32Error() != 997 /*IO_PENDING*/)
                throw new InvalidOperationException($"parsec ioctl 0x{code:X} failed {Marshal.GetLastWin32Error()}");
            if (!GetOverlappedResultEx(_h, &ov, out _, 5000, false))
                throw new InvalidOperationException($"parsec ioctl 0x{code:X} wait failed {Marshal.GetLastWin32Error()}");
        }
        return output;
    }

    static string? DevicePath()
    {
        var guid = InterfaceGuid;
        IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x2 | 0x10 /*PRESENT|DEVICEINTERFACE*/);
        if (set == new IntPtr(-1)) return null;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, 0, ref data)) return null;
            SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
                if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buf, size, out _, IntPtr.Zero)) return null;
                return Marshal.PtrToStringUni(buf + 4);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr parent, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern unsafe bool DeviceIoControl(SafeFileHandle h, uint code, void* inBuf, int inSize, void* outBuf, int outSize, IntPtr returned, NativeOverlapped* ov);
    [DllImport("kernel32.dll", SetLastError = true)] static extern unsafe bool GetOverlappedResultEx(SafeFileHandle h, NativeOverlapped* ov, out uint transferred, uint ms, bool alertable);
}
