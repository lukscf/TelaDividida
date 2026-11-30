using System.Diagnostics;

namespace TelaDividida;

static class Program
{
    const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4;
    const uint VK_F12 = 0x7B;

    public static Icon AppIcon => Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application;

    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        string mode = args.Length > 0 ? args[0] : "";

        switch (mode)
        {
            case "--restore": Layout.Restore(); return 0;
            case "--list": Log.W("list" + Environment.NewLine + Layout.Describe()); return 0;
            case "--watchdog": return Watchdog(int.Parse(args[1]));
            case "--stop": return SplitControl.Stop() ? 0 : 1;
            case "--aviso":
                Log.W("aviso shown");
                MessageBox.Show("A imagem de uma das telas virtuais travou e não voltou, então o Tela Dividida desligou e devolveu a TV ao normal.\n\nPode religar pelo atalho \"Tela Dividida\" quando quiser.",
                    "Tela Dividida desligou", MessageBoxButtons.OK, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
                return 0;
            case "--parsec-test":
                using (var p = ParsecVdd.Open())
                {
                    if (p == null) { Log.W("parsec-test: driver not found"); return 1; }
                    Log.W($"parsec-test: version {p.Version}");
                    p.AddDisplay();
                    Thread.Sleep(4000);
                    Log.W("parsec-test: with display" + Environment.NewLine + Layout.Describe());
                    Thread.Sleep(args.Length > 1 ? int.Parse(args[1]) : 2000);
                }
                Thread.Sleep(1500);
                Log.W("parsec-test: after remove" + Environment.NewLine + Layout.Describe());
                return 0;
            case "--driver": return DriverSetup.Run(int.Parse(args[1]), args[2], args.Length > 3 ? args[3] : null);
            case "--uac": return UacPrompt.Run(args.Length > 1 ? args[1] : "1");
            case "--painel":
                Application.EnableVisualStyles();
                using (var pm = new Mutex(true, @"Local\TelaDividida-painel", out bool firstPanel))
                {
                    if (!firstPanel) { SplitControl.FocusPanel(); return 0; }
                    Application.Run(new PanelForm());
                }
                return 0;
        }
        return RunSplit();
    }

    static int RunSplit()
    {
        using var mutex = new Mutex(true, Config.MutexName, out bool first);
        if (!first) return 0;
        using var stopEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Config.StopEventName);

        Log.W("==== start ====");
        // Under a CPU at 100% a normal-priority capture starves and the picture (and the cursor drawn in it) stalls.
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal; } catch (Exception e) { Log.W("priority: " + e.Message); }
        Geometry g;
        ParsecVdd? parsec = null;
        try
        {
            // 3 screens: the second virtual piece is a Parsec display, alive only while we keep pinging it
            var tvSize = Layout.TvSize();
            if (tvSize is { } ts && Layout.MakePlan(ts.w, ts.h).VirtualPieces.Count() > 1)
            {
                parsec = ParsecVdd.Open() ?? throw new InvalidOperationException("Driver da Parsec não encontrado (necessário para 3 telas).");
                if (Layout.ParsecMonitorsPresent() == 0) parsec.AddDisplay();
                var sw = Stopwatch.StartNew();
                while (Layout.ParsecMonitorsPresent() == 0 && sw.ElapsedMilliseconds < 8000) Thread.Sleep(200);
                Log.W($"parsec monitors present: {Layout.ParsecMonitorsPresent()} after {sw.ElapsedMilliseconds} ms");
                Thread.Sleep(500);
            }
            // At login the virtual display driver can come up a few seconds after us: retry before giving up.
            for (int attempt = 1; ; attempt++)
            {
                try { g = Layout.Apply(); break; }
                catch (Exception e) when (attempt < 10)
                {
                    Log.W($"apply attempt {attempt} failed: {e.Message}");
                    Thread.Sleep(3000);
                }
            }
        }
        catch (Exception e)
        {
            Log.W("apply failed: " + e);
            Layout.Restore();
            parsec?.Dispose();
            MessageBox.Show("Não consegui montar as telas:\n\n" + e.Message, "Tela Dividida", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        Log.W("geometry " + g);

        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--watchdog {Environment.ProcessId}") { UseShellExecute = false }); }
        catch (Exception e) { Log.W("watchdog start failed: " + e.Message); }

        Application.ThreadException += (_, e) => Crash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash(e.ExceptionObject as Exception);

        MouseBridge? mouse = null;
        WindowFitter? fitter = null;
        NotifyIcon? tray = null;
        HotkeyWindow? hk = null;
        RegisteredWaitHandle? stopWait = null;
        string? gaveUp = null;
        // one capture window per virtual piece; the first one is the app's main form, the others are owned by it
        var virtuals = g.Virtuals.ToList();
        var overlays = virtuals.Select((t, i) => new OverlayForm(g, t, i < g.Reservations.Count ? g.Reservations[i] : null)).ToList();
        var form = overlays[0];
        try
        {
            form.Load += (_, _) =>
            {
                foreach (var extra in overlays.Skip(1)) { extra.Owner = form; extra.Show(); }
                mouse = new MouseBridge(g);
                try { mouse.SelfTest(); } catch (Exception e) { Log.W("selftest error: " + e.Message); }
                if (Config.FitWindows) fitter = new WindowFitter(g, form.Handle);
                hk = new HotkeyWindow(() => form.Close());
                N.RegisterHotKey(hk.Handle, 1, MOD_CONTROL | MOD_ALT | MOD_SHIFT, VK_F12);
                stopWait = ThreadPool.RegisterWaitForSingleObject(stopEvent, (_, _) =>
                {
                    Log.W("stop requested");
                    try { form.BeginInvoke(form.Close); } catch { }
                }, null, Timeout.Infinite, true);
                tray = new NotifyIcon
                {
                    Icon = AppIcon,
                    Text = $"Tela Dividida: {g.Tiles.Count} telas, faixa {Config.Side.ToString().ToLowerInvariant()}",
                    Visible = true,
                    ContextMenuStrip = new ContextMenuStrip(),
                };
                tray.ContextMenuStrip.Items.Add("Abrir painel", null, (_, _) => SplitControl.OpenPanel());
                tray.ContextMenuStrip.Items.Add("Desligar e voltar à tela normal", null, (_, _) => form.Close());
                tray.DoubleClick += (_, _) => SplitControl.OpenPanel();
                var timer = new System.Windows.Forms.Timer { Interval = 2000 };
                int ticks = 0;
                timer.Tick += (_, _) =>
                {
                    foreach (var o in overlays) o.KeepOnTop();
                    if (++ticks % 5 == 0) Log.W("stats " + string.Join(" | ", overlays.Select(o => o.TakeStats(10))));
                    OverlayForm.SimulateStall = File.Exists(Path.Combine(Log.Dir, "simular-trava"));
                    if (gaveUp != null) return;
                    foreach (var o in overlays)
                    {
                        var why = o.CheckHealth();
                        if (why == null) continue;
                        // The picture of a virtual piece froze and could not be revived: go back to the normal screen.
                        gaveUp = why;
                        Log.W("health: giving up -> " + why);
                        form.BeginInvoke(form.Close);
                        break;
                    }
                };
                timer.Start();
            };
            Application.Run(form);
        }
        finally
        {
            Log.W("shutting down");
            stopWait?.Unregister(null);
            if (hk != null) { N.UnregisterHotKey(hk.Handle, 1); hk.DestroyHandle(); }
            if (tray != null) tray.Visible = false;
            fitter?.Dispose();
            mouse?.Dispose();
            Layout.Restore();
            parsec?.Dispose();
        }
        try { File.WriteAllText(Path.Combine(Log.Dir, $"clean-{Environment.ProcessId}"), ""); } catch { }
        Log.W("==== clean exit ====");
        // Tell the person why the split went away (separate process: this one must exit and free the mutex).
        if (gaveUp != null)
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--aviso") { UseShellExecute = false }); Log.W("aviso launched"); }
            catch (Exception e) { Log.W("aviso launch failed: " + e.Message); }
        return 0;
    }

    static void Crash(Exception? e)
    {
        Log.W("CRASH: " + e);
        Layout.Restore();
        Environment.Exit(2);
    }

    static int Watchdog(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.WaitForExit();
            Thread.Sleep(500);
            var marker = Path.Combine(Log.Dir, $"clean-{pid}");
            if (File.Exists(marker)) { File.Delete(marker); return 0; }
            Log.W("watchdog: main died without clean exit, restoring");
            Layout.Restore();
        }
        catch (ArgumentException) { }
        return 0;
    }

    sealed class HotkeyWindow : NativeWindow
    {
        readonly Action _onHotkey;
        public HotkeyWindow(Action onHotkey) { _onHotkey = onHotkey; CreateHandle(new CreateParams()); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == N.WM_HOTKEY) _onHotkey();
            base.WndProc(ref m);
        }
    }
}

/// <summary>Start/stop the split from outside (panel, tray, command line).</summary>
public static class SplitControl
{
    public static void Start() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false });

    public static bool Stop(int timeoutMs = 15000)
    {
        if (!Config.IsRunning) return true;
        try
        {
            using var ev = EventWaitHandle.OpenExisting(Config.StopEventName);
            ev.Set();
        }
        catch (Exception e) { Log.W("stop signal failed: " + e.Message); }
        var sw = Stopwatch.StartNew();
        while (Config.IsRunning && sw.ElapsedMilliseconds < timeoutMs) Thread.Sleep(200);
        if (!Config.IsRunning) return true;
        // Last resort: kill it; the watchdog brings the screen back.
        foreach (var p in Process.GetProcessesByName("TelaDividida"))
            if (p.Id != Environment.ProcessId && !IsHelper(p)) try { p.Kill(); } catch { }
        Thread.Sleep(2000);
        return !Config.IsRunning;
    }

    static bool IsHelper(Process p)
    {
        try
        {
            using var s = new System.Management.ManagementObjectSearcher($"SELECT CommandLine FROM Win32_Process WHERE ProcessId={p.Id}");
            foreach (var o in s.Get()) { var cl = o["CommandLine"]?.ToString() ?? ""; return cl.Contains("--"); }
        }
        catch { }
        return false;
    }

    public static void Restart() { Stop(); Thread.Sleep(500); Start(); }

    public static void OpenPanel() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--painel") { UseShellExecute = false });

    public static void FocusPanel()
    {
        foreach (var p in Process.GetProcessesByName("TelaDividida"))
            if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle == PanelForm.Title) { SetForegroundWindow(p.MainWindowHandle); ShowWindow(p.MainWindowHandle, 9); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
}
