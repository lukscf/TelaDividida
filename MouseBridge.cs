using System.Runtime.InteropServices;

namespace TelaDividida;

/// <summary>
/// Moves the cursor in "TV picture" space. Each piece knows where it is drawn on the TV (Vis) and where its
/// content lives on the desktop (Desk). On every move we take the cursor's spot on the TV picture, add the
/// motion, find the piece under the new spot and put the cursor there. Windows' own monitor layout no longer
/// matters for the mouse, so any arrangement of 2 or 3 pieces behaves like the picture you see.
/// The low-level hook reports targets even past the desktop edge (measured), so no direction gets stuck.
/// </summary>
public sealed class MouseBridge : IDisposable
{
    readonly Geometry _g;
    readonly Thread _thread;
    uint _threadId;
    IntPtr _hook;
    N.HookProc? _proc;
    readonly System.Threading.Timer _guard;
    readonly int _w, _h;

    public MouseBridge(Geometry g)
    {
        _g = g;
        _w = g.Tv.Width; _h = g.Tv.Height;
        _thread = new Thread(Run) { IsBackground = true, Name = "mouse-bridge", Priority = ThreadPriority.Highest };
        _thread.Start();
        _guard = new System.Threading.Timer(_ => Guard(), null, 100, 100);
    }

    void Run()
    {
        _threadId = N.GetCurrentThreadId();
        _proc = Hook;
        _hook = N.SetWindowsHookEx(N.WH_MOUSE_LL, _proc, N.GetModuleHandle(null), 0);
        Log.W($"mouse hook {(_hook != IntPtr.Zero ? "ok" : "FAILED " + Marshal.GetLastWin32Error())}");
        while (N.GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        if (_hook != IntPtr.Zero) N.UnhookWindowsHookEx(_hook);
    }

    /// <summary>Desktop point → spot on the TV picture. A point in the TV's hidden area maps to the same spot
    /// (that is where it would be seen); a point elsewhere snaps to the nearest piece.</summary>
    POINT ToVis(POINT p)
    {
        foreach (var t in _g.Tiles)
            if (t.Desk.Contains(p.X, p.Y))
                return new POINT { X = t.Vis.Left + p.X - t.Desk.Left, Y = t.Vis.Top + p.Y - t.Desk.Top };
        if (_g.Tv.Contains(p.X, p.Y))
            return new POINT { X = p.X - _g.Tv.Left, Y = p.Y - _g.Tv.Top };
        Tile best = _g.Tiles[0]; long bestD = long.MaxValue; POINT bestP = default;
        foreach (var t in _g.Tiles)
        {
            int cx = Math.Clamp(p.X, t.Desk.Left, t.Desk.Right - 1), cy = Math.Clamp(p.Y, t.Desk.Top, t.Desk.Bottom - 1);
            long d = (long)(cx - p.X) * (cx - p.X) + (long)(cy - p.Y) * (cy - p.Y);
            if (d < bestD) { bestD = d; best = t; bestP = new POINT { X = cx, Y = cy }; }
        }
        return new POINT { X = best.Vis.Left + bestP.X - best.Desk.Left, Y = best.Vis.Top + bestP.Y - best.Desk.Top };
    }

    /// <summary>Spot on the TV picture → desktop point of the piece drawn there.</summary>
    POINT ToDesk(POINT v)
    {
        v.X = Math.Clamp(v.X, 0, _w - 1); v.Y = Math.Clamp(v.Y, 0, _h - 1);
        foreach (var t in _g.Tiles)
            if (t.Vis.Contains(v.X, v.Y))
                return new POINT { X = t.Desk.Left + v.X - t.Vis.Left, Y = t.Desk.Top + v.Y - t.Vis.Top };
        var r = _g.RealTile; // gaps cannot happen (pieces cover the TV), but stay safe
        return new POINT { X = r.Desk.Left, Y = r.Desk.Top };
    }

    /// <summary>Where the cursor goes for a move from cur to target (the same math the hook uses).</summary>
    public POINT Simulate(POINT cur, POINT target)
    {
        var cv = ToVis(cur);
        return ToDesk(new POINT { X = cv.X + target.X - cur.X, Y = cv.Y + target.Y - cur.Y });
    }

    /// <summary>Checks every border between neighbouring pieces, both ways, and logs the result.</summary>
    public void SelfTest()
    {
        int ok = 0, fail = 0;
        foreach (var a in _g.Tiles)
            foreach (var b in _g.Tiles)
            {
                if (a == b) continue;
                int ovY = Math.Min(a.Vis.Bottom, b.Vis.Bottom) - Math.Max(a.Vis.Top, b.Vis.Top);
                int ovX = Math.Min(a.Vis.Right, b.Vis.Right) - Math.Max(a.Vis.Left, b.Vis.Left);
                (int vx, int vy, int dx, int dy)? s =
                    a.Vis.Right == b.Vis.Left && ovY > 0 ? (a.Vis.Right - 3, Math.Max(a.Vis.Top, b.Vis.Top) + ovY / 2, 10, 0) :
                    a.Vis.Left == b.Vis.Right && ovY > 0 ? (a.Vis.Left + 2, Math.Max(a.Vis.Top, b.Vis.Top) + ovY / 2, -10, 0) :
                    a.Vis.Bottom == b.Vis.Top && ovX > 0 ? (Math.Max(a.Vis.Left, b.Vis.Left) + ovX / 2, a.Vis.Bottom - 3, 0, 10) :
                    a.Vis.Top == b.Vis.Bottom && ovX > 0 ? (Math.Max(a.Vis.Left, b.Vis.Left) + ovX / 2, a.Vis.Top + 2, 0, -10) :
                    null;
                if (s is not { } t) continue;
                var cur = new POINT { X = a.Desk.Left + t.vx - a.Vis.Left, Y = a.Desk.Top + t.vy - a.Vis.Top };
                var target = new POINT { X = cur.X + t.dx, Y = cur.Y + t.dy };
                var got = Simulate(cur, target);
                // expected: same spot on the TV picture, 10 px further, inside b
                var ev = new POINT { X = t.vx + t.dx, Y = t.vy + t.dy };
                var exp = new POINT { X = b.Desk.Left + ev.X - b.Vis.Left, Y = b.Desk.Top + ev.Y - b.Vis.Top };
                bool pass = got.X == exp.X && got.Y == exp.Y && b.Desk.Contains(got.X, got.Y);
                if (pass) ok++; else fail++;
                Log.W($"selftest {a.Name}->{b.Name}: {(pass ? "OK" : "FALHOU")} cur={cur.X},{cur.Y} target={target.X},{target.Y} got={got.X},{got.Y} expected={exp.X},{exp.Y}");
            }
        Log.W($"selftest mouse: {ok} ok, {fail} falhas");
    }

    IntPtr Hook(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && (int)w == N.WM_MOUSEMOVE)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
            N.GetCursorPos(out var cur);
            var cv = ToVis(cur);
            var nv = new POINT { X = cv.X + m.pt.X - cur.X, Y = cv.Y + m.pt.Y - cur.Y };
            var want = ToDesk(nv);
            if (want.X != m.pt.X || want.Y != m.pt.Y)
            {
                N.SetCursorPos(want.X, want.Y);
                return new IntPtr(1);
            }
        }
        return N.CallNextHookEx(_hook, code, w, l);
    }

    void Guard()
    {
        // Something (an app, SetCursorPos, a dialog) may still drop the cursor where nothing is shown.
        if (!N.GetCursorPos(out var p)) return;
        foreach (var t in _g.Tiles) if (t.Desk.Contains(p.X, p.Y)) return;
        var d = ToDesk(ToVis(p));
        N.SetCursorPos(d.X, d.Y);
    }

    public void Dispose()
    {
        _guard.Dispose();
        if (_threadId != 0) N.PostThreadMessage(_threadId, N.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }
}
