using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace TelaDividida;

/// <summary>Control panel: layout of the pieces (with preview), which one is real, sizes, zoom and options.</summary>
public sealed class PanelForm : Form
{
    public const string Title = "Tela Dividida";

    static readonly Color Bg = Color.FromArgb(18, 20, 26);
    static readonly Color Card = Color.FromArgb(28, 31, 40);
    static readonly Color Line = Color.FromArgb(48, 52, 64);
    static readonly Color Fg = Color.FromArgb(236, 238, 243);
    static readonly Color Muted = Color.FromArgb(150, 156, 172);
    static readonly Color Accent = Color.FromArgb(64, 132, 255);
    static readonly Color Ok = Color.FromArgb(56, 200, 120);
    static readonly Color Off = Color.FromArgb(120, 126, 140);
    static readonly Color Warn = Color.FromArgb(232, 92, 92);
    static readonly Color RealFill = Color.FromArgb(28, 78, 58);
    static readonly Color VirtFill = Color.FromArgb(34, 52, 92);
    static readonly Color OffFill = Color.FromArgb(36, 40, 50);

    readonly Label _status = new();
    readonly Panel _preview = new DoubleBufferedPanel();
    readonly List<Button> _sideButtons = new();
    readonly CheckBox _splitStrip = new();
    readonly TrackBar _stripSlider = new();
    readonly Label _stripLabel = new();
    readonly List<Button> _realButtons = new();
    readonly TrackBar _slider = new();
    readonly Label _splitLabel = new();
    readonly List<Button> _presetButtons = new();
    readonly Button _power = new();
    readonly Button _restart = new();
    readonly List<(Label label, List<Button> buttons)> _zoomRows = new();
    readonly CheckBox _startup = new();
    readonly CheckBox _fit = new();
    readonly CheckBox _uac = new();
    readonly Label _hint = new();
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 1000 };
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 900 };
    static readonly int[] ZoomSteps = { 100, 125, 150, 175, 200 };

    bool _busy, _running, _syncing;
    int _split = Config.Split, _stripSplit = Config.StripSplit;
    StripSide _side = Config.Side;
    bool _stripIsSplit = Config.SplitStrip;
    RealPart _real = Config.Real;
    Action? _pending;
    Dictionary<string, int?> _zoom = new();
    int _tick;

    public PanelForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Title;
        Icon = Program.AppIcon;
        BackColor = Bg;
        ForeColor = Fg;
        Font = new Font("Segoe UI", 10f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 700);
        Build();
        ResumeLayout(false);
        PerformLayout();
        Refresh_();
        _poll.Tick += (_, _) => Refresh_();
        _poll.Start();
        _debounce.Tick += (_, _) => { _debounce.Stop(); var p = _pending; _pending = null; p?.Invoke(); };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, 4);
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);

    // ---------- layout ----------

    void Build()
    {
        const int L = 24, R = 396, W = 340;

        Controls.Add(new Label { Text = "Tela Dividida", Font = new Font("Segoe UI Semibold", 17f), AutoSize = true, Location = new Point(L - 2, 16) });
        _status.AutoSize = false;
        _status.Size = new Size(200, 28);
        _status.Location = new Point(R + W - 200, 22);
        _status.TextAlign = ContentAlignment.MiddleRight;
        _status.Font = new Font("Segoe UI Semibold", 10f);
        Controls.Add(_status);

        // ----- left column: the layout -----
        int y = 68;
        _preview.Location = new Point(L, y);
        _preview.Size = new Size(W, 192);
        _preview.Paint += PaintPreview;
        Controls.Add(_preview);
        y += 204;

        Controls.Add(Caption("Onde fica a faixa", L, y)); y += 24;
        var sides = new[] { (StripSide.Esquerda, "Esquerda"), (StripSide.Direita, "Direita"), (StripSide.Baixo, "Embaixo") };
        int sw = (W - 2 * 8) / 3;
        for (int i = 0; i < sides.Length; i++)
        {
            var (side, label) = sides[i];
            var b = FlatButton(label, new Rectangle(L + i * (sw + 8), y, sw, 34));
            b.Tag = side;
            b.Click += (_, _) => { if (_busy || _side == side) return; _side = side; Config.Side = side; Changed("Mudando a faixa…"); };
            _sideButtons.Add(b);
            Controls.Add(b);
        }
        y += 46;

        Check(_splitStrip, "Dividir a faixa em duas (3 telas)", L, y, _stripIsSplit, v =>
        {
            _stripIsSplit = v; Config.SplitStrip = v;
            if (!v && _real == RealPart.Faixa1) { _real = RealPart.Faixa2; Config.Real = _real; }
            Changed(v ? "Dividindo a faixa…" : "Juntando a faixa…");
        });
        y += 30;
        _stripLabel.AutoSize = false; _stripLabel.Size = new Size(W, 20); _stripLabel.Location = new Point(L + 22, y);
        _stripLabel.ForeColor = Muted; _stripLabel.Font = new Font("Segoe UI", 9f);
        Controls.Add(_stripLabel);
        y += 20;
        Slider(_stripSlider, 10, 90, _stripSplit, L + 16, y, W - 16, v =>
        {
            _stripSplit = v; _preview.Invalidate(); UpdateLabels();
            Debounced(() => { Config.StripSplit = _stripSplit; Changed("Ajustando a faixa…"); });
        });
        y += 46;

        Controls.Add(Caption("Monitor real (imagem direta, Netflix funciona)", L, y)); y += 24;
        int rw = (W - 2 * 8) / 3;
        foreach (var (part, i) in new[] { (RealPart.Principal, 0), (RealPart.Faixa1, 1), (RealPart.Faixa2, 2) })
        {
            var b = FlatButton("", new Rectangle(L + i * (rw + 8), y, rw, 34));
            b.Tag = part;
            b.Font = new Font("Segoe UI", 9f);
            b.Click += (_, _) =>
            {
                var p = (RealPart)b.Tag!; // the middle button means "faixa" when the strip is whole
                if (_busy || _real == p) return;
                _real = p; Config.Real = p; Changed("Trocando o monitor real…");
            };
            _realButtons.Add(b);
            Controls.Add(b);
        }
        y += 48;

        Controls.Add(Caption("Tamanho do principal", L, y));
        _splitLabel.AutoSize = false; _splitLabel.Size = new Size(120, 20); _splitLabel.Location = new Point(L + W - 120, y - 2);
        _splitLabel.TextAlign = ContentAlignment.MiddleRight; _splitLabel.Font = new Font("Segoe UI Semibold", 10f);
        Controls.Add(_splitLabel);
        y += 22;
        Slider(_slider, Config.MinSplit, Config.MaxSplit, _split, L - 6, y, W + 12, v =>
        {
            _split = v; _preview.Invalidate(); UpdateLabels();
            Debounced(() => { Config.Split = _split; Changed($"Mudando para {_split}/{100 - _split}…"); });
        });
        y += 44;
        int bw = (W - 4 * 6) / 5;
        for (int i = 0; i < Config.Splits.Length; i++)
        {
            int pct = Config.Splits[i];
            var b = FlatButton($"{pct}/{100 - pct}", new Rectangle(L + i * (bw + 6), y, bw, 30));
            b.Tag = pct;
            b.Font = new Font("Segoe UI", 8.5f);
            b.Click += (_, _) =>
            {
                if (_busy || pct == _split) return;
                _debounce.Stop(); _pending = null;
                _split = pct; Sync(() => _slider.Value = pct);
                Config.Split = pct; Changed($"Mudando para {pct}/{100 - pct}…");
            };
            _presetButtons.Add(b);
            Controls.Add(b);
        }

        // ----- right column: control, zoom, options -----
        y = 68;
        _power.Bounds = new Rectangle(R, y, (W - 10) * 2 / 3, 46);
        StyleButton(_power, Accent, Color.White);
        _power.Font = new Font("Segoe UI Semibold", 11f);
        _power.Click += (_, _) => Run(_running ? "Desligando…" : "Ligando…", () =>
        {
            if (_running) { SplitControl.Stop(); return; }
            if (!DriverSetup.UpToDate && !DriverSetup.RunElevated()) { NotifyDriverDeclined(); return; }
            SplitControl.Start(); WaitRunning();
        });
        Controls.Add(_power);
        _restart.Bounds = new Rectangle(_power.Right + 10, y, W - _power.Width - 10, 46);
        StyleButton(_restart, Card, Fg);
        _restart.Text = "Reiniciar";
        _restart.Click += (_, _) => Run("Reiniciando…", () => { SplitControl.Restart(); WaitRunning(); });
        Controls.Add(_restart);
        y += 64;

        Controls.Add(Caption("Zoom de cada tela", R, y)); y += 24;
        for (int r = 0; r < 3; r++)
        {
            var label = new Label { AutoSize = false, Size = new Size(84, 32), Location = new Point(R, y), TextAlign = ContentAlignment.MiddleLeft, ForeColor = Fg, Font = new Font("Segoe UI", 9f) };
            Controls.Add(label);
            var buttons = new List<Button>();
            int zx = R + 86, zw = (W - 86 - 4 * 4) / 5;
            int row = r;
            for (int i = 0; i < ZoomSteps.Length; i++)
            {
                int pct = ZoomSteps[i];
                var b = FlatButton($"{pct}%", new Rectangle(zx + i * (zw + 4), y, zw, 32));
                b.Tag = pct;
                b.Font = new Font("Segoe UI", 8.5f);
                b.Click += (_, _) => SetZoom(row, pct);
                buttons.Add(b);
                Controls.Add(b);
            }
            _zoomRows.Add((label, buttons));
            y += 38;
        }
        y += 14;

        Controls.Add(Caption("Opções", R, y)); y += 24;
        Check(_startup, "Ligar sozinho com o Windows", R, y, Config.StartWithWindows, v => Config.StartWithWindows = v);
        y += 30;
        Check(_fit, "Encaixar janelas e tela cheia na parte real", R, y, Config.FitWindows, v =>
        {
            Config.FitWindows = v;
            if (_running) Run("Aplicando…", () => { SplitControl.Restart(); WaitRunning(); });
        });
        y += 30;
        Check(_uac, "Avisos de administrador visíveis na TV", R, y, UacPrompt.OnNormalDesktop, v =>
            Run("Pedindo permissão…", () =>
            {
                bool wasRunning = Config.IsRunning;
                if (!UacPrompt.Set(v))
                    BeginInvoke(() => MessageBox.Show(this, "A opção não mudou: o aviso de administrador foi recusado.", Title));
                if (wasRunning) WaitRunning();
            }));
        y += 44;

        Controls.Add(Caption("Atalhos", R, y)); y += 24;
        Controls.Add(LinkButton("Configurações de Tela do Windows", R, y, () => Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true })));
        y += 28;
        Controls.Add(LinkButton("Pasta de configuração e log", R, y, () => Process.Start(new ProcessStartInfo("explorer.exe", Log.Dir) { UseShellExecute = true })));
        y += 28;
        var emergency = LinkButton("Emergência: TV de volta ao normal", R, y, () => Run("Restaurando…", () => { SplitControl.Stop(5000); TelaDividida.Layout.Restore(); }));
        emergency.ForeColor = Warn;
        Controls.Add(emergency);
        y += 40;

        _hint.AutoSize = false;
        _hint.Location = new Point(R, y);
        _hint.Size = new Size(W, 110);
        _hint.ForeColor = Muted;
        _hint.Font = new Font("Segoe UI", 9f);
        Controls.Add(_hint);
    }

    static Label Caption(string text, int x, int y) =>
        new() { Text = text.ToUpperInvariant(), AutoSize = true, Location = new Point(x, y), ForeColor = Muted, Font = new Font("Segoe UI Semibold", 8.5f) };

    Button FlatButton(string text, Rectangle r)
    {
        var b = new Button { Text = text, Bounds = r };
        StyleButton(b, Card, Fg);
        return b;
    }

    static void StyleButton(Button b, Color back, Color fore)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderColor = Line;
        b.FlatAppearance.BorderSize = 1;
        b.BackColor = back;
        b.ForeColor = fore;
        b.Cursor = Cursors.Hand;
        b.UseVisualStyleBackColor = false;
    }

    void Check(CheckBox c, string text, int x, int y, bool value, Action<bool> onChange)
    {
        c.Text = text; c.AutoSize = true; c.Location = new Point(x, y); c.Checked = value; c.ForeColor = Fg; c.Cursor = Cursors.Hand;
        c.CheckedChanged += (_, _) => { if (!_syncing && !_busy) onChange(c.Checked); };
        Controls.Add(c);
    }

    void Slider(TrackBar t, int min, int max, int value, int x, int y, int w, Action<int> onChange)
    {
        t.Minimum = min; t.Maximum = max; t.TickFrequency = 5; t.SmallChange = 1; t.LargeChange = 5;
        t.Value = Math.Clamp(value, min, max);
        t.Location = new Point(x, y); t.Size = new Size(w, 40); t.BackColor = Bg;
        t.ValueChanged += (_, _) => { if (!_syncing && !_busy) onChange(t.Value); };
        Controls.Add(t);
    }

    static Label LinkButton(string text, int x, int y, Action onClick)
    {
        var l = new Label { Text = text + "  ›", AutoSize = true, Location = new Point(x, y), ForeColor = Accent, Cursor = Cursors.Hand };
        l.Click += (_, _) => onClick();
        return l;
    }

    void Sync(Action a) { _syncing = true; try { a(); } finally { _syncing = false; } }

    void Debounced(Action a) { _pending = a; _debounce.Stop(); _debounce.Start(); }

    // ---------- actions ----------

    /// <summary>Config already saved: make sure the driver can do it (one admin prompt when needed), then restart if on.</summary>
    void Changed(string label)
    {
        _preview.Invalidate();
        bool needDriver = !DriverSetup.UpToDate;
        if (!_running && !needDriver) { Refresh_(); return; }
        if (!_running) { Refresh_(); return; } // the driver is updated when the user turns it on
        Run(needDriver ? "Cadastrando no driver…" : label, () =>
        {
            if (needDriver && !DriverSetup.RunElevated()) { NotifyDriverDeclined(); return; }
            SplitControl.Restart();
            WaitRunning();
        });
    }

    void NotifyDriverDeclined() => BeginInvoke(() => MessageBox.Show(this,
        "Sem a permissão de administrador o driver não recebe as resoluções desta divisão. Aceite o aviso ou volte para a divisão anterior.", Title));

    static void WaitRunning()
    {
        var sw = Stopwatch.StartNew();
        while (!Config.IsRunning && sw.ElapsedMilliseconds < 15000) Thread.Sleep(200);
        Thread.Sleep(2500); // let the screen settle before re-enabling the panel
    }

    void Run(string label, Action work)
    {
        if (_busy) return;
        _busy = true;
        Refresh_(label);
        Task.Run(() =>
        {
            try { work(); }
            catch (Exception e) { Log.W("panel action failed: " + e); }
        }).ContinueWith(_ => BeginInvoke(() => { _busy = false; Refresh_(); }));
    }

    // ---------- zoom ----------

    List<(string piece, string label)> ZoomPieces()
    {
        if (!_stripIsSplit) return new() { ("principal", "Principal"), ("faixa", "Faixa") };
        bool stacked = _side == StripSide.Baixo;
        return new() { ("principal", "Principal"), ("faixa1", stacked ? "Faixa esq." : "Faixa cima"), ("faixa2", stacked ? "Faixa dir." : "Faixa baixo") };
    }

    string? DeviceFor(string piece)
    {
        var live = TelaDividida.Layout.LiveDevices();
        if (live.TryGetValue(piece, out var d)) return d;
        return _running ? null : TelaDividida.Layout.TvDeviceName; // off: everything is the TV
    }

    void ReadZoom()
    {
        _zoom = ZoomPieces().ToDictionary(p => p.piece, p => DeviceFor(p.piece) is { } d ? Dpi.Get(d) : (int?)null);
    }

    void SetZoom(int row, int pct)
    {
        var pieces = ZoomPieces();
        if (row >= pieces.Count) return;
        var dev = DeviceFor(pieces[row].piece);
        if (dev == null) return;
        if (Dpi.Set(dev, pct)) ReadZoom();
        PaintZoom();
    }

    void PaintZoom()
    {
        var pieces = ZoomPieces();
        for (int r = 0; r < _zoomRows.Count; r++)
        {
            var (label, buttons) = _zoomRows[r];
            bool visible = r < pieces.Count;
            label.Visible = visible;
            foreach (var b in buttons) b.Visible = visible;
            if (!visible) continue;
            label.Text = pieces[r].label;
            int? cur = _zoom.TryGetValue(pieces[r].piece, out var z) ? z : null;
            foreach (var b in buttons)
            {
                bool sel = cur == (int)b.Tag!;
                b.BackColor = sel ? Accent : Card;
                b.ForeColor = sel ? Color.White : (cur != null ? Fg : Muted);
                b.FlatAppearance.BorderColor = sel ? Accent : Line;
                b.Enabled = cur != null && !_busy;
            }
        }
    }

    // ---------- refresh ----------

    void UpdateLabels()
    {
        _splitLabel.Text = $"{_split}/{100 - _split}";
        bool stacked = _side == StripSide.Baixo;
        _stripLabel.Text = stacked
            ? $"Parte da esquerda: {_stripSplit}%   ·   da direita: {100 - _stripSplit}%"
            : $"Parte de cima: {_stripSplit}%   ·   de baixo: {100 - _stripSplit}%";
        var names = stacked ? new[] { "Principal", "Faixa esq.", "Faixa dir." } : new[] { "Principal", "Faixa cima", "Faixa baixo" };
        if (!_stripIsSplit) names = new[] { "Principal", "Faixa", "" };
        for (int i = 0; i < _realButtons.Count; i++) _realButtons[i].Text = names[i];
        _hint.Text = "Ctrl+Alt+Shift+F12 desliga a qualquer momento. Vídeo com proteção (Netflix e afins) só toca no monitor real."
            + (_stripIsSplit ? "\n\nCom a faixa dividida, mudar tamanhos pede a permissão de administrador (o driver recebe os tamanhos exatos)." : "")
            + (!_real.Equals(RealPart.Principal) && !UacPrompt.OnNormalDesktop ? "\n\nCom o principal virtual, avisos de administrador ficam invisíveis. Marque \"Avisos de administrador visíveis na TV\" ou desligue para aceitá-los." : "");
    }

    void PaintButtons(List<Button> list, Func<Button, bool> selected)
    {
        foreach (var b in list)
        {
            bool sel = selected(b);
            b.BackColor = sel ? Accent : Card;
            b.ForeColor = sel ? Color.White : Fg;
            b.FlatAppearance.BorderColor = sel ? Accent : Line;
            b.Enabled = !_busy;
        }
    }

    void Refresh_(string? busyLabel = null)
    {
        _running = Config.IsRunning;
        if (_busy) { if (busyLabel != null) { _status.Text = busyLabel; _status.ForeColor = Accent; } }
        else { _status.Text = _running ? "● Ligada" : "○ Desligada"; _status.ForeColor = _running ? Ok : Off; }

        _power.Text = _running ? "Desligar" : "Ligar telas divididas";
        _power.BackColor = _running ? Card : Accent;
        _power.ForeColor = _running ? Fg : Color.White;
        _power.Enabled = !_busy;
        _restart.Enabled = _running && !_busy;

        PaintButtons(_sideButtons, b => (StripSide)b.Tag! == _side);
        var effectiveReal = !_stripIsSplit && _real == RealPart.Faixa1 ? RealPart.Faixa2 : _real;
        PaintButtons(_realButtons, b => (RealPart)b.Tag! == effectiveReal);
        _realButtons[2].Visible = _stripIsSplit;
        if (!_stripIsSplit) _realButtons[1].Tag = RealPart.Faixa2; else _realButtons[1].Tag = RealPart.Faixa1;
        PaintButtons(_realButtons, b => (RealPart)b.Tag! == effectiveReal);
        PaintButtons(_presetButtons, b => (int)b.Tag! == _split);

        _stripSlider.Enabled = _stripIsSplit && !_busy;
        _stripLabel.Visible = _stripIsSplit;
        _slider.Enabled = !_busy;
        _splitStrip.Enabled = !_busy;
        if (_pending == null)
            Sync(() =>
            {
                if (_slider.Value != _split) _slider.Value = _split;
                if (_stripSlider.Value != _stripSplit) _stripSlider.Value = _stripSplit;
                _startup.Checked = Config.StartWithWindows;
                _uac.Checked = UacPrompt.OnNormalDesktop;
            });
        _uac.Enabled = !_busy;
        UpdateLabels();
        if (_tick++ % 3 == 0 || busyLabel != null) ReadZoom();
        PaintZoom();
        _preview.Invalidate();
    }

    // ---------- preview ----------

    void PaintPreview(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Bg);
        int tvH = _preview.Height - 8, tvW = (int)(tvH * 16 / 9.0);
        if (tvW > _preview.Width - 2) { tvW = _preview.Width - 2; tvH = (int)(tvW * 9 / 16.0); }
        var tv = new Rectangle((_preview.Width - tvW) / 2, 0, tvW, tvH);
        using (var bezel = new SolidBrush(Color.FromArgb(8, 9, 12))) g.FillRectangle(bezel, tv);
        using (var border = new Pen(Line, 2)) g.DrawRectangle(border, tv);
        var inner = Rectangle.Inflate(tv, -5, -5);

        // same math as the app, on a 4096x2160 TV scaled into the preview (uses the values being edited)
        const int W = 4096, H = 2160;
        double s = _split / 100.0, q = _stripSplit / 100.0;
        Rectangle main, strip;
        switch (_side)
        {
            case StripSide.Direita: { int mw = (int)(W * s); main = new(0, 0, mw, H); strip = new(mw, 0, W - mw, H); break; }
            case StripSide.Esquerda: { int mw = (int)(W * s); strip = new(0, 0, W - mw, H); main = new(W - mw, 0, mw, H); break; }
            default: { int mh = (int)(H * s); main = new(0, 0, W, mh); strip = new(0, mh, W, H - mh); break; }
        }
        var pieces = new List<(string name, Rectangle r, string label)> { ("principal", main, $"{_split}%\nprincipal") };
        if (!_stripIsSplit) pieces.Add(("faixa", strip, $"{100 - _split}%\nfaixa"));
        else if (_side != StripSide.Baixo)
        {
            int th = (int)(H * q);
            pieces.Add(("faixa1", new(strip.X, 0, strip.Width, th), "cima"));
            pieces.Add(("faixa2", new(strip.X, th, strip.Width, H - th), "baixo"));
        }
        else
        {
            int tw = (int)(W * q);
            pieces.Add(("faixa1", new(0, strip.Y, tw, strip.Height), "esq."));
            pieces.Add(("faixa2", new(tw, strip.Y, W - tw, strip.Height), "dir."));
        }
        string realName = _real == RealPart.Principal ? "principal" : !_stripIsSplit ? "faixa" : _real == RealPart.Faixa1 ? "faixa1" : "faixa2";

        using var big = new Font("Segoe UI Semibold", 10.5f);
        using var small = new Font("Segoe UI", 8f);
        var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var fg = new SolidBrush(Fg);
        foreach (var (name, r, label) in pieces)
        {
            var px = new Rectangle(
                inner.Left + (int)((long)r.X * inner.Width / W) + 1,
                inner.Top + (int)((long)r.Y * inner.Height / H) + 1,
                (int)((long)r.Width * inner.Width / W) - 2,
                (int)((long)r.Height * inner.Height / H) - 2);
            bool isReal = name == realName;
            using (var b = new SolidBrush(!_running ? OffFill : isReal ? RealFill : VirtFill)) g.FillRectangle(b, px);
            if (isReal) using (var p = new Pen(Ok, 2)) g.DrawRectangle(p, px);
            string text = label + (isReal ? "\nreal" : "");
            g.DrawString(text, px.Width > 80 && px.Height > 50 ? big : small, fg, px, center);
        }
    }

    sealed class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel() { DoubleBuffered = true; ResizeRedraw = true; }
    }
}
