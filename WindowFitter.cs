using System.Text;

namespace TelaDividida;

/// <summary>
/// Keeps windows on the TV inside the visible strip: fullscreen (borderless) and maximized windows
/// are resized to the strip, and any window left under the overlay is pulled into the strip.
/// </summary>
public sealed class WindowFitter : IDisposable
{
    readonly Geometry _g;
    readonly IntPtr _self;
    readonly N.WinEventProc _proc;
    readonly List<IntPtr> _hooks = new();
    bool _dragging;
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    { "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "TelaDividida" };

    /// <summary>Screenshot tools: their selection overlay covers each monitor whole and draws a frozen picture of it.
    /// Squeezing it into the real piece shrinks that picture (the whole TV shows up small), so they are left alone.</summary>
    static readonly HashSet<string> SkipProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SnippingTool", "ScreenClippingHost", "ScreenSketch", "ShareX", "Greenshot", "Lightshot",
        "Snagit32", "SnagitCapture", "PowerToys.ScreenRuler", "PowerToys.TextExtractor", "PowerToys.ColorPickerUI",
    };
    readonly Dictionary<uint, bool> _pidSkip = new();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    bool IsCaptureTool(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return false;
        lock (_pidSkip)
        {
            if (_pidSkip.TryGetValue(pid, out bool skip)) return skip;
            try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); skip = SkipProcesses.Contains(p.ProcessName); }
            catch { skip = false; }
            if (_pidSkip.Count > 500) _pidSkip.Clear(); // pids get reused; keep the cache small
            _pidSkip[pid] = skip;
            return skip;
        }
    }

    /// <summary>A notification banner: a CoreWindow of the shell host (ShellExperienceHost).</summary>
    bool IsToast(IntPtr hwnd, string cls)
    {
        if (cls != "Windows.UI.Core.CoreWindow") return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.ProcessName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    public WindowFitter(Geometry g, IntPtr self)
    {
        _g = g; _self = self; _proc = OnEvent;
        uint f = N.WINEVENT_OUTOFCONTEXT | N.WINEVENT_SKIPOWNPROCESS;
        _hooks.Add(N.SetWinEventHook(N.EVENT_SYSTEM_MOVESIZESTART, N.EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _proc, 0, 0, f));
        _hooks.Add(N.SetWinEventHook(N.EVENT_OBJECT_SHOW, N.EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0, f));
        _hooks.Add(N.SetWinEventHook(N.EVENT_OBJECT_LOCATIONCHANGE, N.EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _proc, 0, 0, f));
    }

    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (ev == N.EVENT_SYSTEM_MOVESIZESTART) { _dragging = true; return; }
        if (ev == N.EVENT_SYSTEM_MOVESIZEEND) { _dragging = false; Fit(hwnd); return; }
        if (idObject != 0 || idChild != 0 || _dragging) return;
        Fit(hwnd);
    }

    public void Fit(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero || hwnd == _self) return;
            if (N.GetAncestor(hwnd, 2 /*GA_ROOT*/) != hwnd) return;
            if (!N.IsWindowVisible(hwnd) || N.IsIconic(hwnd)) return;
            if (((long)N.GetWindowLongPtr(hwnd, N.GWL_STYLE) & N.WS_CHILD) != 0) return;
            if (N.DwmGetWindowAttribute(hwnd, N.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return;
            var sb = new StringBuilder(64); N.GetClassName(hwnd, sb, 64);
            if (Skip.Contains(sb.ToString())) return;
            if (N.MonitorFromWindow(hwnd, N.MONITOR_DEFAULTTONEAREST) != _g.TvMon) return;
            if (IsCaptureTool(hwnd)) return;

            N.GetWindowRect(hwnd, out var r);
            if (N.DwmGetWindowAttribute(hwnd, N.DWMWA_EXTENDED_FRAME_BOUNDS, out RECT vis, 16) != 0) vis = r;
            if (r.Width <= 0 || r.Height <= 0) return;

            var s = _g.Real;
            if (vis.Left >= s.Left - 1 && vis.Right <= s.Right + 1 && vis.Top >= s.Top - 1 && vis.Bottom <= s.Bottom + 1) return; // already inside

            bool fullscreen = r.Left <= _g.Tv.Left && r.Top <= _g.Tv.Top && r.Right >= _g.Tv.Right && r.Bottom >= _g.Tv.Bottom;
            uint flags = N.SWP_NOZORDER | N.SWP_NOACTIVATE;
            if (IsToast(hwnd, sb.ToString()))
            {
                // Notification banners (Chrome, Slack...) open at the corner of the whole TV, under the overlay, and slide
                // in by growing: catching one mid-slide and setting its size froze it as a thin sliver. Shift it sideways
                // only, keeping its distance from the right edge, and let the shell finish the animation.
                if (vis.Right <= s.Right + 1) return;
                int dx = _g.Tv.Right - s.Right;
                N.SetWindowPos(hwnd, IntPtr.Zero, r.Left - dx, r.Top, 0, 0, flags | N.SWP_NOSIZE);
                Log.W($"fit toast {vis} -> x={r.Left - dx}");
                return;
            }
            if (fullscreen)
            {
                // SWP_NOSENDCHANGING: browsers in fullscreen (Chrome, Edge) veto size changes in WM_WINDOWPOSCHANGING
                // and snap back to the whole monitor; skipping that message lets them lay out at the real piece's size.
                N.SetWindowPos(hwnd, IntPtr.Zero, s.Left, s.Top, s.Width, s.Height, flags | 0x0400 /*SWP_NOSENDCHANGING*/);
                Log.W($"fit fullscreen {sb} -> real piece {s}");
                return;
            }
            // invisible resize borders: keep the visible frame aligned with the strip
            int padL = vis.Left - r.Left, padR = r.Right - vis.Right;
            int visW = Math.Min(vis.Width, s.Width);
            int x = Math.Clamp(vis.Left, s.Left, s.Right - visW) - padL;
            int padT = vis.Top - r.Top, padB = r.Bottom - vis.Bottom;
            int visH = Math.Min(vis.Height, s.Height);
            int y = Math.Clamp(vis.Top, s.Top, s.Bottom - visH) - padT;
            N.SetWindowPos(hwnd, IntPtr.Zero, x, y, visW + padL + padR, visH + padT + padB, flags);
            Log.W($"fit window {sb} {vis} -> x={x} w={visW}");
        }
        catch (Exception e) { Log.W("fit error: " + e.Message); }
    }

    public void Dispose() { foreach (var h in _hooks) N.UnhookWinEvent(h); }
}
