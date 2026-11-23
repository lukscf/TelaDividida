using System.Runtime.InteropServices;

namespace TelaDividida;

/// <summary>
/// Per-monitor scaling ("zoom"), the same thing Settings > Display > Scale changes.
/// Uses the DisplayConfig DPI calls that the Settings app uses (relative to the recommended step).
/// </summary>
public static class Dpi
{
    public static readonly int[] Steps = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };
    const uint QDC_ONLY_ACTIVE_PATHS = 2;
    const int PATH_SIZE = 72, MODE_SIZE = 64;
    const int GET_SOURCE_NAME = 1, GET_DPI = -3, SET_DPI = -4;

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, byte[] paths, ref uint numModes, byte[] modes, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(byte[] packet);

    static byte[] Header(int type, int size, long adapter, uint id)
    {
        var b = new byte[size];
        BitConverter.GetBytes(type).CopyTo(b, 0);
        BitConverter.GetBytes(size).CopyTo(b, 4);
        BitConverter.GetBytes(adapter).CopyTo(b, 8);
        BitConverter.GetBytes(id).CopyTo(b, 16);
        return b;
    }

    /// <summary>Finds the DisplayConfig source (adapter LUID + source id) of a GDI device like \\.\DISPLAY6.</summary>
    static (long adapter, uint id)? Source(string gdiName)
    {
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != 0) return null;
        var paths = new byte[np * PATH_SIZE];
        var modes = new byte[nm * MODE_SIZE];
        if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return null;
        for (int i = 0; i < np; i++)
        {
            long adapter = BitConverter.ToInt64(paths, i * PATH_SIZE);
            uint id = BitConverter.ToUInt32(paths, i * PATH_SIZE + 8);
            var pkt = Header(GET_SOURCE_NAME, 20 + 64, adapter, id);
            if (DisplayConfigGetDeviceInfo(pkt) != 0) continue;
            var name = System.Text.Encoding.Unicode.GetString(pkt, 20, 64).TrimEnd('\0');
            if (string.Equals(name, gdiName, StringComparison.OrdinalIgnoreCase)) return (adapter, id);
        }
        return null;
    }

    /// <summary>Current scale in percent, or null if the display is not active.</summary>
    public static int? Get(string gdiName)
    {
        var src = Source(gdiName);
        if (src == null) return null;
        var pkt = Header(GET_DPI, 32, src.Value.adapter, src.Value.id);
        if (DisplayConfigGetDeviceInfo(pkt) != 0) return null;
        int min = BitConverter.ToInt32(pkt, 20), cur = BitConverter.ToInt32(pkt, 24);
        int rec = Math.Abs(min);
        int idx = Math.Clamp(rec + cur, 0, Steps.Length - 1);
        return Steps[idx];
    }

    public static bool Set(string gdiName, int percent)
    {
        var src = Source(gdiName);
        if (src == null) return false;
        var get = Header(GET_DPI, 32, src.Value.adapter, src.Value.id);
        if (DisplayConfigGetDeviceInfo(get) != 0) return false;
        int min = BitConverter.ToInt32(get, 20), max = BitConverter.ToInt32(get, 28);
        int rec = Math.Abs(min);
        int target = Array.IndexOf(Steps, percent);
        if (target < 0) return false;
        int rel = Math.Clamp(target - rec, min, max);
        var set = Header(SET_DPI, 24, src.Value.adapter, src.Value.id);
        BitConverter.GetBytes(rel).CopyTo(set, 20);
        int r = DisplayConfigSetDeviceInfo(set);
        Log.W($"dpi {gdiName} -> {percent}% (rel {rel}) = {r}");
        return r == 0;
    }
}
