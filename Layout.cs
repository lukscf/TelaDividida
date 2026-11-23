using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TelaDividida;

public enum StripSide { Direita, Esquerda, Baixo }

/// <summary>One piece of the TV picture: shown either by the real TV output or by a virtual monitor.</summary>
public sealed class Tile
{
    public string Name = "";   // principal | faixa | faixa1 | faixa2
    public RECT Vis;           // where it is drawn on the TV (TV-local pixels)
    public bool IsReal;
    public RECT Desk;          // desktop rect of its content (virtual monitor, or the real part of the TV)
    public IntPtr Mon;
    public string Device = ""; // GDI name of the monitor that shows it
    public RECT Hidden;        // virtual tiles: desktop rect on the TV covered by its overlay
    public override string ToString() => $"{Name}{(IsReal ? "*" : "")} vis={Vis} desk={Desk}";
}

/// <summary>Part of the TV reserved (AppBar) so maximized windows on the TV fill only the real piece.</summary>
public sealed class Reservation { public int Edge; public RECT Rect; }

public sealed class Geometry
{
    public RECT Tv;
    public IntPtr TvMon;
    public string TvDevice = "";
    public StripSide Side;
    public List<Tile> Tiles = new();
    public List<Reservation> Reservations = new();
    public Tile RealTile => Tiles.First(t => t.IsReal);
    public RECT Real => RealTile.Desk;
    public IEnumerable<Tile> Virtuals => Tiles.Where(t => !t.IsReal);
    public override string ToString() => $"side={Side} tv={Tv} tiles=[{string.Join("; ", Tiles)}]";
}

/// <summary>The pieces for the current config, in TV-local pixels.</summary>
public sealed class Plan
{
    public int W, H;
    public StripSide Side;
    public List<(string Name, RECT Vis)> Pieces = new();
    public string RealName = "";
    public IEnumerable<(string Name, RECT Vis)> VirtualPieces => Pieces.Where(p => p.Name != RealName);
}

public static class Layout
{
    const string VddMatch = "Virtual Display Driver";
    const string AdvKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    static string StateFile => Path.Combine(Log.Dir, "state.txt");
    static string LiveFile => Path.Combine(Log.Dir, "estado.txt");

    public static int Round8(double v) => (int)Math.Round(v / 8.0) * 8;

    public static List<DISPLAY_DEVICE> Adapters()
    {
        var list = new List<DISPLAY_DEVICE>();
        for (int i = 0; ; i++)
        {
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!N.EnumDisplayDevices(null, i, ref dd, 0)) break;
            list.Add(dd);
        }
        return list;
    }

    public static string Describe()
    {
        var lines = new List<string>();
        foreach (var d in Adapters())
        {
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            bool cur = N.EnumDisplaySettings(d.DeviceName, N.ENUM_CURRENT_SETTINGS, ref dm);
            lines.Add($"{d.DeviceName} | {d.DeviceString} | flags=0x{d.StateFlags:X} | " + (cur ? $"{dm.dmPelsWidth}x{dm.dmPelsHeight}@{dm.dmDisplayFrequency} pos {dm.dmPositionX},{dm.dmPositionY}" : "off"));
        }
        return string.Join(Environment.NewLine, lines);
    }

    static bool IsVdd(DISPLAY_DEVICE d) => d.DeviceString.Contains(VddMatch, StringComparison.OrdinalIgnoreCase);
    static bool IsParsec(DISPLAY_DEVICE d) => d.DeviceString.Contains(ParsecVdd.AdapterName, StringComparison.OrdinalIgnoreCase);
    static bool IsVirtual(DISPLAY_DEVICE d) => IsVdd(d) || IsParsec(d);
    static bool Attached(DISPLAY_DEVICE d) => (d.StateFlags & N.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0;

    /// <summary>Virtual monitors that are really there (a monitor is connected to the output), in a stable order.
    /// Old outputs from before a driver restart stay listed but have no monitor.</summary>
    static List<DISPLAY_DEVICE> Vdds() => Adapters().Where(d => IsVdd(d) && HasMonitor(d.DeviceName)).ToList();

    /// <summary>Monitors we can use for virtual pieces: the VirtualDrivers one first (fast with a single monitor),
    /// then Parsec displays the app added for the second piece.</summary>
    static List<DISPLAY_DEVICE> VirtualOutputs() =>
        Vdds().Take(1).Concat(Adapters().Where(d => IsParsec(d) && HasMonitor(d.DeviceName))).ToList();

    public static int ParsecMonitorsPresent() => Adapters().Count(d => IsParsec(d) && HasMonitor(d.DeviceName));

    static bool HasMonitor(string dev)
    {
        var mon = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        return N.EnumDisplayDevices(dev, 0, ref mon, 0);
    }

    static DISPLAY_DEVICE? FindTv()
    {
        var all = Adapters().Where(d => Attached(d) && !IsVirtual(d)).ToList();
        var nv = all.Where(d => d.DeviceString.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)).ToList();
        if (nv.Count > 0) return nv[0];
        return all.Count > 0 ? all[0] : null;
    }

    public static string? TvDeviceName => FindTv()?.DeviceName;

    /// <summary>Real TV resolution (current mode).</summary>
    public static (int w, int h)? TvSize()
    {
        var t = FindTv();
        if (t == null) return null;
        var dm = Current(t.Value.DeviceName);
        return (dm.dmPelsWidth, dm.dmPelsHeight);
    }

    /// <summary>Which monitor shows each piece while the split is on (written by the running app).</summary>
    public static Dictionary<string, string> LiveDevices()
    {
        var d = new Dictionary<string, string>();
        try
        {
            if (Config.IsRunning && File.Exists(LiveFile))
                foreach (var l in File.ReadAllLines(LiveFile))
                {
                    int i = l.IndexOf('=');
                    if (i > 0) d[l[..i]] = l[(i + 1)..];
                }
        }
        catch { }
        return d;
    }

    public static Plan MakePlan(int W, int H)
    {
        var side = Config.Side;
        double share = Config.Split / 100.0;
        bool split = Config.SplitStrip;
        double q = Config.StripSplit / 100.0;
        var real = Config.Real;

        RECT main, strip;
        switch (side)
        {
            case StripSide.Direita: { int mw = Round8(W * share); main = new RECT(0, 0, mw, H); strip = new RECT(mw, 0, W, H); break; }
            case StripSide.Esquerda: { int mw = Round8(W * share); strip = new RECT(0, 0, W - mw, H); main = new RECT(W - mw, 0, W, H); break; }
            default: { int mh = Round8(H * share); main = new RECT(0, 0, W, mh); strip = new RECT(0, mh, W, H); break; }
        }
        var plan = new Plan { W = W, H = H, Side = side };
        plan.Pieces.Add(("principal", main));
        if (!split) plan.Pieces.Add(("faixa", strip));
        else if (side != StripSide.Baixo)
        {
            int th = Round8(H * q);
            plan.Pieces.Add(("faixa1", new RECT(strip.Left, 0, strip.Right, th)));
            plan.Pieces.Add(("faixa2", new RECT(strip.Left, th, strip.Right, H)));
        }
        else
        {
            int tw = Round8(W * q);
            plan.Pieces.Add(("faixa1", new RECT(0, strip.Top, tw, H)));
            plan.Pieces.Add(("faixa2", new RECT(tw, strip.Top, W, H)));
        }
        plan.RealName = real == RealPart.Principal ? "principal" : !split ? "faixa" : real == RealPart.Faixa1 ? "faixa1" : "faixa2";
        return plan;
    }

    /// <summary>Unsplit strip: every virtual size for splits 50..90% of one family (the driver holds ~42 resolutions).</summary>
    public static List<(int w, int h)> FamilySizes(int tvW, int tvH, bool stacked, bool mainReal)
    {
        var set = new SortedSet<(int, int)>();
        for (int p = Config.MinSplit; p <= Config.MaxSplit; p++)
        {
            if (!stacked) { int mw = Round8(tvW * p / 100.0); set.Add((mainReal ? tvW - mw : mw, tvH)); }
            else { int mh = Round8(tvH * p / 100.0); set.Add((tvW, mainReal ? tvH - mh : mh)); }
        }
        return set.ToList();
    }

    static DEVMODE Current(string dev)
    {
        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        if (!N.EnumDisplaySettings(dev, N.ENUM_CURRENT_SETTINGS, ref dm))
            N.EnumDisplaySettings(dev, N.ENUM_REGISTRY_SETTINGS, ref dm);
        return dm;
    }

    static int Set(string dev, DEVMODE dm, int extraFlags)
    {
        dm.dmSize = (short)Marshal.SizeOf<DEVMODE>();
        int r = N.ChangeDisplaySettingsEx(dev, ref dm, IntPtr.Zero, N.CDS_UPDATEREGISTRY | N.CDS_NORESET | extraFlags, IntPtr.Zero);
        Log.W($"ChangeDisplaySettingsEx {dev} {dm.dmPelsWidth}x{dm.dmPelsHeight} pos {dm.dmPositionX},{dm.dmPositionY} flags={extraFlags} -> {r}");
        return r;
    }

    static void Commit()
    {
        int r = N.ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        Log.W($"commit -> {r}");
    }

    static void Detach(string dev)
    {
        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>(), dmDeviceName = dev };
        dm.dmFields = N.DM_POSITION | N.DM_PELSWIDTH | N.DM_PELSHEIGHT;
        Set(dev, dm, 0);
    }

    sealed record Placement(string Device, int W, int H, POINT Pos);

    static void Arrange(string tvDev, DEVMODE tvMode, POINT tvPos, List<Placement> virtuals, string primaryDevice, IEnumerable<string> detach)
    {
        // always re-assert the TV's own mode: a topology reset may have changed it (seen: 4096 -> 3840)
        var tv = Current(tvDev);
        tv.dmPelsWidth = tvMode.dmPelsWidth; tv.dmPelsHeight = tvMode.dmPelsHeight;
        tv.dmDisplayFrequency = tvMode.dmDisplayFrequency; tv.dmBitsPerPel = tvMode.dmBitsPerPel;
        tv.dmPositionX = tvPos.X; tv.dmPositionY = tvPos.Y;
        tv.dmFields = N.DM_POSITION | N.DM_PELSWIDTH | N.DM_PELSHEIGHT | N.DM_DISPLAYFREQUENCY | 0x40000 /*DM_BITSPERPEL*/;

        var modes = virtuals.Select(p =>
        {
            var v = Current(p.Device);
            v.dmPelsWidth = p.W; v.dmPelsHeight = p.H; v.dmDisplayFrequency = 60;
            v.dmPositionX = p.Pos.X; v.dmPositionY = p.Pos.Y;
            v.dmFields = N.DM_POSITION | N.DM_PELSWIDTH | N.DM_PELSHEIGHT | N.DM_DISPLAYFREQUENCY;
            return (p.Device, Mode: v);
        }).ToList();

        // the primary goes first (at 0,0), then everything around it
        if (primaryDevice == tvDev) Set(tvDev, tv, N.CDS_SET_PRIMARY);
        foreach (var m in modes.Where(m => m.Device == primaryDevice)) Set(m.Device, m.Mode, N.CDS_SET_PRIMARY);
        if (primaryDevice != tvDev) Set(tvDev, tv, 0);
        foreach (var m in modes.Where(m => m.Device != primaryDevice)) Set(m.Device, m.Mode, 0);
        foreach (var d in detach) Detach(d);
        Commit();
    }

    /// <summary>Turns on the virtual monitors and places them around the TV so each piece lands where it is drawn.</summary>
    public static Geometry Apply()
    {
        Log.W("apply: before" + Environment.NewLine + Describe());
        var tvDev = FindTv() ?? throw new InvalidOperationException("TV não encontrada.");
        var tvMode = Current(tvDev.DeviceName);
        int W = tvMode.dmPelsWidth, H = tvMode.dmPelsHeight;
        var plan = MakePlan(W, H);
        var vparts = plan.VirtualPieces.ToList();

        // biggest virtual piece on the VirtualDrivers monitor, the other one on a Parsec display
        vparts = vparts.OrderByDescending(p => (long)p.Vis.Width * p.Vis.Height).ToList();
        var vdds = VirtualOutputs();
        if (vdds.Count < vparts.Count)
            throw new InvalidOperationException($"Esta divisão precisa de {vparts.Count} monitores virtuais e só há {vdds.Count}. O driver da Parsec está instalado?");

        // virtual piece positions with the TV at (0,0): just outside the TV edge nearest to where the piece is drawn
        var rel = new List<(string Name, RECT Vis, string Device, POINT Pos)>();
        for (int i = 0; i < vparts.Count; i++)
        {
            var (name, vis) = vparts[i];
            bool isMain = name == "principal";
            POINT pos = plan.Side switch
            {
                StripSide.Direita => isMain ? new POINT { X = -vis.Width, Y = vis.Top } : new POINT { X = W, Y = vis.Top },
                StripSide.Esquerda => isMain ? new POINT { X = W, Y = vis.Top } : new POINT { X = -vis.Width, Y = vis.Top },
                _ => isMain ? new POINT { X = vis.Left, Y = -vis.Height } : new POINT { X = vis.Left, Y = H },
            };
            rel.Add((name, vis, vdds[i].DeviceName, pos));
        }
        // the taskbar lives on the monitor that shows the principal piece; the primary must sit at (0,0)
        var mainVirtual = rel.FirstOrDefault(r => r.Name == "principal");
        bool tvPrimary = mainVirtual.Device == null;
        POINT origin = tvPrimary ? new POINT() : mainVirtual.Pos;
        POINT Shift(POINT p) => new() { X = p.X - origin.X, Y = p.Y - origin.Y };
        var placements = rel.Select(r => new Placement(r.Device, r.Vis.Width, r.Vis.Height, Shift(r.Pos))).ToList();
        string primary = tvPrimary ? tvDev.DeviceName : mainVirtual.Device!;
        var used = rel.Select(r => r.Device).ToHashSet();
        var extra = Adapters().Where(d => IsVirtual(d) && Attached(d) && !used.Contains(d.DeviceName)).Select(d => d.DeviceName).ToList();

        SaveState();
        Arrange(tvDev.DeviceName, tvMode, Shift(new POINT()), placements, primary, extra);

        if (placements.Any(p => !Adapters().Any(d => d.DeviceName == p.Device && Attached(d))))
        {
            Log.W("virtual not attached, forcing extend topology");
            N.SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, N.SDC_TOPOLOGY_EXTEND | N.SDC_APPLY);
            Thread.Sleep(1500);
            Arrange(tvDev.DeviceName, tvMode, Shift(new POINT()), placements, primary, extra);
        }

        Thread.Sleep(800);
        Log.W("apply: after" + Environment.NewLine + Describe());

        var tNow = Current(tvDev.DeviceName);
        var g = new Geometry
        {
            Side = plan.Side,
            TvDevice = tvDev.DeviceName,
            Tv = new RECT(tNow.dmPositionX, tNow.dmPositionY, tNow.dmPositionX + tNow.dmPelsWidth, tNow.dmPositionY + tNow.dmPelsHeight),
        };
        RECT OnTv(RECT local) => new(g.Tv.Left + local.Left, g.Tv.Top + local.Top, g.Tv.Left + local.Right, g.Tv.Top + local.Bottom);

        foreach (var (name, vis) in plan.Pieces)
        {
            var t = new Tile { Name = name, Vis = vis, IsReal = name == plan.RealName };
            if (t.IsReal) { t.Desk = OnTv(vis); t.Device = g.TvDevice; }
            else
            {
                var r = rel.First(x => x.Name == name);
                var m = Current(r.Device);
                t.Device = r.Device;
                t.Desk = new RECT(m.dmPositionX, m.dmPositionY, m.dmPositionX + m.dmPelsWidth, m.dmPositionY + m.dmPelsHeight);
                t.Hidden = OnTv(vis);
                if (t.Desk.Width != vis.Width || t.Desk.Height != vis.Height)
                    throw new InvalidOperationException($"O monitor virtual da {name} ficou em {t.Desk.Width}x{t.Desk.Height} e não em {vis.Width}x{vis.Height}. Abra o painel e aplique de novo para cadastrar no driver.");
            }
            t.Mon = N.MonitorAt(t.Desk.Left + 10, t.Desk.Top + 10);
            g.Tiles.Add(t);
        }
        if (g.Tv.Width != W || g.Tv.Height != H) throw new InvalidOperationException("A TV mudou de resolução durante a montagem.");
        g.TvMon = g.RealTile.Mon;

        // AppBar reservations: the hidden area, as edge bands (the second one stacks inside what the first left)
        int EdgeOf(RECT r) => r.Top == 0 && r.Bottom == H ? (r.Left == 0 ? 0 : 2) : (r.Top == 0 ? 1 : 3);
        var mainPiece = plan.Pieces[0].Vis;
        if (plan.Pieces.Count == 2)
            g.Reservations.Add(new Reservation { Edge = EdgeOf(plan.VirtualPieces.First().Vis), Rect = OnTv(plan.VirtualPieces.First().Vis) });
        else if (plan.RealName == "principal")
        {
            var s1 = plan.Pieces[1].Vis; var s2 = plan.Pieces[2].Vis;
            var strip = new RECT(Math.Min(s1.Left, s2.Left), Math.Min(s1.Top, s2.Top), Math.Max(s1.Right, s2.Right), Math.Max(s1.Bottom, s2.Bottom));
            g.Reservations.Add(new Reservation { Edge = EdgeOf(strip), Rect = OnTv(strip) });
        }
        else
        {
            g.Reservations.Add(new Reservation { Edge = EdgeOf(mainPiece), Rect = OnTv(mainPiece) });
            var other = plan.Pieces.First(p => p.Name != "principal" && p.Name != plan.RealName);
            int edge = plan.Side == StripSide.Baixo ? (other.Name == "faixa1" ? 0 : 2) : (other.Name == "faixa1" ? 1 : 3);
            g.Reservations.Add(new Reservation { Edge = edge, Rect = OnTv(other.Vis) });
        }

        try { File.WriteAllLines(LiveFile, g.Tiles.Select(t => $"{t.Name}={t.Device}")); } catch { }
        SetSecondaryTaskbar(false);
        return g;
    }

    /// <summary>Back to normal: TV alone and primary, virtual monitors off. Safe to call many times.</summary>
    public static void Restore()
    {
        try
        {
            Log.W("restore: before" + Environment.NewLine + Describe());
            var tvDev = FindTv();
            if (tvDev is { } t)
            {
                var tv = Current(t.DeviceName);
                tv.dmPositionX = 0; tv.dmPositionY = 0; tv.dmFields = N.DM_POSITION;
                Set(t.DeviceName, tv, N.CDS_SET_PRIMARY);
            }
            foreach (var v in Adapters().Where(d => IsVirtual(d) && Attached(d))) Detach(v.DeviceName);
            Commit();
            RestoreState();
            try { File.Delete(LiveFile); } catch { }
            Log.W("restore: after" + Environment.NewLine + Describe());
        }
        catch (Exception e) { Log.W("restore failed: " + e); }
    }

    static void SaveState()
    {
        if (File.Exists(StateFile)) return; // keep the very first original value
        using var k = Registry.CurrentUser.OpenSubKey(AdvKey);
        var val = k?.GetValue("MMTaskbarEnabled");
        Directory.CreateDirectory(Log.Dir);
        File.WriteAllText(StateFile, val is int i ? i.ToString() : "unset");
    }

    static void RestoreState()
    {
        if (!File.Exists(StateFile)) return;
        var s = File.ReadAllText(StateFile).Trim();
        using (var k = Registry.CurrentUser.CreateSubKey(AdvKey))
        {
            if (s == "unset") k.DeleteValue("MMTaskbarEnabled", false);
            else k.SetValue("MMTaskbarEnabled", int.Parse(s), RegistryValueKind.DWord);
        }
        BroadcastTray();
        File.Delete(StateFile);
    }

    static void SetSecondaryTaskbar(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(AdvKey);
        k.SetValue("MMTaskbarEnabled", on ? 1 : 0, RegistryValueKind.DWord);
        BroadcastTray();
    }

    static void BroadcastTray() =>
        N.SendMessageTimeout(new IntPtr(0xffff), 0x1A, IntPtr.Zero, "TraySettings", 2, 2000, out _);
}
