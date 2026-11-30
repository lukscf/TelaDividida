using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace TelaDividida;

/// <summary>
/// Borderless window that sits on the left 80% of the TV and shows the virtual monitor,
/// captured with Windows.Graphics.Capture and copied 1:1 into a flip-model swap chain.
/// It is also registered as an AppBar so the TV's work area is only the strip.
/// </summary>
public sealed class OverlayForm : Form
{
    readonly Geometry _g;
    readonly Tile _tile;
    readonly Reservation? _res;
    RECT Hidden => _tile.Hidden;
    ID3D11Device? _device;
    ID3D11DeviceContext? _ctx;
    IDXGISwapChain1? _swap;
    IDirect3DDevice? _winrtDevice;
    GraphicsCaptureItem? _item;
    Direct3D11CaptureFramePool? _pool;
    GraphicsCaptureSession? _session;
    readonly object _gate = new();
    bool _appBar;
    public long Frames;
    public long StatCopyTicks, StatPresentTicks;
    public double StatGapMax;
    TimeSpan _lastRel;
    long _statFrames;

    /// <summary>Frames per second and per-frame cost since the last call (for the log).</summary>
    public string TakeStats(double seconds)
    {
        long f = Frames - _statFrames; _statFrames = Frames;
        double tickMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        string s = $"{_tile.Name}: {f / seconds:F1} fps, copy {(f > 0 ? StatCopyTicks * tickMs / f : 0):F2} ms, present {(f > 0 ? StatPresentTicks * tickMs / f : 0):F2} ms, max gap {StatGapMax:F0} ms, reopens {_reopens}";
        StatCopyTicks = StatPresentTicks = 0; StatGapMax = 0; _reopens = 0;
        return s;
    }

    /// <param name="tile">the virtual piece this window shows</param>
    /// <param name="res">AppBar band this window holds on the TV, if any</param>
    public OverlayForm(Geometry g, Tile tile, Reservation? res)
    {
        _g = g;
        _tile = tile;
        _res = res;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        Text = "TelaDividida";
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= N.WS_EX_TOOLWINDOW | N.WS_EX_NOACTIVATE | N.WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PlaceOverHidden();
        if (_res != null) RegisterAppBar();
        PlaceOverHidden();
        StartCapture();
    }

    public void PlaceOverHidden()
    {
        var h = Hidden;
        N.SetWindowPos(Handle, N.HWND_TOPMOST, h.Left, h.Top, h.Width, h.Height, N.SWP_NOACTIVATE | N.SWP_SHOWWINDOW);
    }

    public void KeepOnTop() => N.SetWindowPos(Handle, N.HWND_TOPMOST, 0, 0, 0, 0, N.SWP_NOACTIVATE | N.SWP_NOMOVE | N.SWP_NOSIZE);

    void RegisterAppBar()
    {
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Handle, uCallbackMessage = 0x8000 + 77 };
        N.SHAppBarMessage(N.ABM_NEW, ref abd);
        abd.uEdge = _res!.Edge;
        abd.rc = _res.Rect;
        N.SHAppBarMessage(N.ABM_QUERYPOS, ref abd);
        abd.rc = _res.Rect; // we want exactly this area, whatever the shell suggested
        N.SHAppBarMessage(N.ABM_SETPOS, ref abd);
        _appBar = true;
        var mi = N.MonitorInfo(_g.TvMon);
        Log.W($"appbar registered; tv work area now {mi.rcWork}");
    }

    void UnregisterAppBar()
    {
        if (!_appBar) return;
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Handle };
        N.SHAppBarMessage(N.ABM_REMOVE, ref abd);
        _appBar = false;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int WindowsCreateString(string s, int len, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int WindowsDeleteString(IntPtr hstring);

    static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    static readonly Guid IID_GraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    static unsafe GraphicsCaptureItem ItemForMonitor(IntPtr hmon)
    {
        const string cls = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(cls, cls.Length, out var hs));
        try
        {
            var iid = IID_IGraphicsCaptureItemInterop;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hs, ref iid, out var interop));
            try
            {
                // vtable: IUnknown(3), CreateForWindow(3), CreateForMonitor(4)
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(*(void***)interop + 4));
                var itemIid = IID_GraphicsCaptureItem;
                IntPtr itemPtr;
                Marshal.ThrowExceptionForHR(fn(interop, hmon, &itemIid, &itemPtr));
                var item = GraphicsCaptureItem.FromAbi(itemPtr);
                Marshal.Release(itemPtr);
                return item;
            }
            finally { Marshal.Release(interop); }
        }
        finally { WindowsDeleteString(hs); }
    }

    static unsafe ID3D11Texture2D TextureFromSurface(IDirect3DSurface surface)
    {
        IntPtr abi = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        try
        {
            var iid = IID_IDirect3DDxgiInterfaceAccess;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(abi, ref iid, out var access));
            try
            {
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(*(void***)access + 3));
                var tid = IID_ID3D11Texture2D;
                IntPtr tex;
                Marshal.ThrowExceptionForHR(fn(access, &tid, &tex));
                return new ID3D11Texture2D(tex);
            }
            finally { Marshal.Release(access); }
        }
        finally { Marshal.Release(abi); }
    }

    void StartCapture()
    {
        var levels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out _device, out _ctx).CheckError();
        using (var mt = _device!.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);

        using (var dxgiDevice = _device.QueryInterface<IDXGIDevice>())
        {
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var p));
            _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(p);
            Marshal.Release(p);

            using var adapter = dxgiDevice.GetAdapter();
            using var factory = adapter.GetParent<IDXGIFactory2>();
            Log.W($"gpu: {adapter.Description.Description}");
            var desc = new SwapChainDescription1
            {
                Width = (uint)Hidden.Width,
                Height = (uint)Hidden.Height,
                Format = Format.B8G8R8A8_UNorm,
                BufferCount = 2,
                BufferUsage = Usage.RenderTargetOutput,
                SwapEffect = SwapEffect.FlipDiscard,
                SampleDescription = new SampleDescription(1, 0),
                Scaling = Scaling.Stretch,
                AlphaMode = AlphaMode.Ignore,
            };
            _swap = factory.CreateSwapChainForHwnd(_device, Handle, desc);
            factory.MakeWindowAssociation(Handle, WindowAssociationFlags.IgnoreAll);
        }

        _item = ItemForMonitor(_tile.Mon);
        Log.W($"capture item {_item.DisplayName} {_item.Size.Width}x{_item.Size.Height}");
        OpenSession();
    }

    void OpenSession()
    {
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _item!.Size);
        _pool.FrameArrived += OnFrame;
        _session = _pool.CreateCaptureSession(_item);
        _session.IsCursorCaptureEnabled = true;
        try { _session.IsBorderRequired = false; } catch (Exception e) { Log.W("border flag: " + e.Message); }
        _lastFrameAt = Environment.TickCount64;
        _session.StartCapture();
    }

    // ---- capture health ----
    // Windows only sends a frame when something changes, so silence alone is not a failure. A fresh capture session
    // always delivers one frame right away, so after a quiet spell we reopen the session: a frame means "just idle",
    // no frame means the capture died. If it stays dead, or a frame callback hangs, the split is turned off so the
    // TV goes back to normal instead of showing a frozen picture (the cursor lives in that picture).
    const long QuietMs = 5000, HungMs = 5000;
    const int MaxFailedReopens = 3;
    long _lastFrameAt = Environment.TickCount64, _inFrameSince;
    int _failedReopens, _reopens;
    /// <summary>Test switch: drop every frame, as if the capture had died.</summary>
    public static bool SimulateStall;

    /// <summary>Called every 2 s from the UI thread. Returns a reason when the split must be turned off.</summary>
    public string? CheckHealth()
    {
        long now = Environment.TickCount64;
        long inFrame = Interlocked.Read(ref _inFrameSince);
        if (inFrame != 0 && now - inFrame > HungMs) return $"{_tile.Name}: quadro travado há {(now - inFrame) / 1000} s";
        if (now - Interlocked.Read(ref _lastFrameAt) < QuietMs) { _failedReopens = 0; return null; }
        if (_failedReopens >= MaxFailedReopens) return $"{_tile.Name}: captura parada, {MaxFailedReopens} reaberturas sem imagem";
        _failedReopens++;
        _reopens++;
        if (!Monitor.TryEnter(_gate, 1000)) return $"{_tile.Name}: captura presa (lock)";
        try
        {
            _session?.Dispose(); _session = null;
            _pool?.Dispose(); _pool = null;
            if (_item == null || _item.Size.Width <= 0) _item = ItemForMonitor(_tile.Mon);
            OpenSession();
            _lastFrameAt = now - QuietMs; // only a real frame proves it is alive
        }
        catch (Exception e) { Log.W($"{_tile.Name}: reopen failed: {e.Message}"); }
        finally { Monitor.Exit(_gate); }
        return null;
    }

    void OnFrame(Direct3D11CaptureFramePool sender, object args)
    {
        Interlocked.Exchange(ref _inFrameSince, Environment.TickCount64);
        try
        {
            if (SimulateStall) { using var _ = sender.TryGetNextFrame(); return; }
            Interlocked.Exchange(ref _lastFrameAt, Environment.TickCount64);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            using var frame = sender.TryGetNextFrame();
            if (frame == null) return;
            lock (_gate)
            {
                if (_swap == null || _ctx == null) return;
                using var src = TextureFromSurface(frame.Surface);
                using var back = _swap.GetBuffer<ID3D11Texture2D>(0);
                int w = Math.Min(frame.ContentSize.Width, Hidden.Width);
                int h = Math.Min(frame.ContentSize.Height, Hidden.Height);
                _ctx.CopySubresourceRegion(back, 0, 0, 0, 0, src, 0, new Vortice.Mathematics.Box(0, 0, 0, w, h, 1));
                long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                _swap.Present(0, PresentFlags.None);
                long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
                Frames++;
                StatCopyTicks += t1 - t0;
                StatPresentTicks += t2 - t1;
                var rel = frame.SystemRelativeTime;
                if (_lastRel != TimeSpan.Zero) StatGapMax = Math.Max(StatGapMax, (rel - _lastRel).TotalMilliseconds);
                _lastRel = rel;
            }
            if (frame.ContentSize.Width != _item!.Size.Width || frame.ContentSize.Height != _item.Size.Height)
                sender.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, frame.ContentSize);
        }
        catch (Exception e) { Log.W("frame error: " + e.Message); }
        finally { Interlocked.Exchange(ref _inFrameSince, 0); }
    }

    protected override void OnPaintBackground(PaintEventArgs e) { /* swap chain owns the pixels */ }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // A hung frame callback holds the gate: skip the cleanup rather than hang the shutdown (the process exits anyway).
        if (Monitor.TryEnter(_gate, 1000))
        {
            try
            {
                _session?.Dispose(); _session = null;
                _pool?.Dispose(); _pool = null;
                _swap?.Dispose(); _swap = null;
                _ctx?.Dispose(); _ctx = null;
                _device?.Dispose(); _device = null;
            }
            finally { Monitor.Exit(_gate); }
        }
        else Log.W($"{_tile.Name}: cleanup skipped, frame callback stuck");
        UnregisterAppBar();
        base.OnFormClosed(e);
    }
}
