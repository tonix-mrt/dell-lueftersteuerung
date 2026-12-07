using System.Drawing;

namespace DellLuefter;

public sealed class MainForm : Form
{
    // ---------------------------------------------------------------- Zustand
    private readonly AppConfig _cfg = AppConfig.Load();
    private readonly DellBios _bios = new();
    private readonly Sensors _sensors = new();
    private readonly List<string> _keys = new();       // auswählbare Profile (BIOS-Werte + Leise+)
    private readonly Queue<int> _loadSamples = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };
    private readonly string _logFile = Path.Combine(AppConfig.Dir, "DellLuefter.log");

    private Guid _originalPlan = PowerPlan.BalancedGuid;
    private string? _currentBios;
    private string _currentKey = Profiles.Standard;
    private DateTime _lastWrite = DateTime.MinValue;
    private bool? _lastOnAc;
    private bool _highState;
    private bool _sampling;
    private bool _applying;
    private int _failCount;
    private bool _reallyExit;

    // ---------------------------------------------------------------- Steuerelemente
    private readonly Font _bold = new("Segoe UI", 9F, FontStyle.Bold);
    private Label _lblProfile = null!, _lblTemp = null!, _lblTempSrc = null!, _lblFans = null!,
                  _lblOtherTemps = null!, _lblLoad = null!, _lblPower = null!;
    private FlowLayoutPanel _flowProfiles = null!;
    private TextBox _txtPw = null!, _log = null!;
    private ComboBox _cbManualBios = null!, _cbBattery = null!, _cbAc = null!, _cbHigh = null!;
    private TrackBar _trkCpu = null!;
    private Label _lblCpuVal = null!;
    private CheckBox _chkManualTurbo = null!, _chkAuto = null!, _chkHeatBat = null!, _chkQpTurbo = null!, _chkRestore = null!;
    private NumericUpDown _numTemp = null!, _numHyst = null!, _numLoad = null!, _numWin = null!, _numInt = null!, _numQpCpu = null!;
    private readonly NotifyIcon _tray = new();
    private ToolStripMenuItem _miStatus = null!, _miProfiles = null!, _miAuto = null!, _miAutostart = null!;
    private CheckBox _chkAutostart = null!, _chkCloseToTray = null!;
    private bool _suppressAutostart, _ready, _initStarted, _startHidden;
    private readonly bool _initHidden;
    private SensorSnapshot? _lastSnap;
    private RegisteredWaitHandle? _showWait;

    public MainForm(bool startHidden = false, EventWaitHandle? showEvent = null)
    {
        _startHidden = _initHidden = startHidden;
        BuildUi();
        Load += (_, _) => StartInit();
        FormClosing += OnClosing;
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized && _cfg.MinimizeToTray) Hide(); };
        _timer.Tick += async (_, _) => await TickAsync();
        _tray.Visible = true;   // Symbol im Infobereich ist immer sichtbar

        // Zweiter Programmstart -> dieses Fenster anzeigen
        if (showEvent != null)
            _showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) =>
            {
                if (IsHandleCreated) BeginInvoke(RestoreFromTray);
            }, null, Timeout.Infinite, false);
    }

    /// <summary>Start mit --tray: Fenster-Handle erzeugen, aber nicht anzeigen.</summary>
    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden)
        {
            _startHidden = false;
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
            StartInit();
            return;
        }
        base.SetVisibleCore(value);
    }

    private void StartInit()
    {
        if (_initStarted) return;
        _initStarted = true;
        BeginInvoke(new Action(async () => await InitAsync()));
    }

    // ================================================================ UI-Aufbau
    private void BuildUi()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Dell Lüftersteuerung – Pro 16 Plus";
        Font = new Font("Segoe UI", 9F);
        ClientSize = new Size(640, 860);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcon.Large;

        // --- Status
        var gbS = Group("Status", 10, 8, 620, 168);
        Row(gbS, "Aktives Profil:", 22, out _lblProfile);
        Row(gbS, "Temperatur:", 44, out _lblTemp);
        Row(gbS, "Quelle:", 66, out _lblTempSrc);
        _lblTempSrc.Font = Font;
        Row(gbS, "Lüfter:", 88, out _lblFans);
        Row(gbS, "Weitere Sensoren:", 110, out _lblOtherTemps);
        _lblOtherTemps.Font = Font;
        Row(gbS, "CPU-Last / Strom:", 132, out _lblLoad);
        _lblPower = _lblLoad; // gemeinsame Zeile

        // --- Profile
        var gbP = Group("Profil wählen", 10, 182, 620, 110);
        _flowProfiles = new FlowLayoutPanel { Location = new Point(8, 20), Size = new Size(604, 42) };
        gbP.Controls.Add(_flowProfiles);
        gbP.Controls.Add(Lbl("BIOS-Admin-Passwort:", 12, 76, 140));
        _txtPw = new TextBox { Location = new Point(155, 73), Size = new Size(170, 23), UseSystemPasswordChar = true };
        gbP.Controls.Add(_txtPw);
        var lblPwHint = Lbl("", 335, 76, 280);
        lblPwHint.Name = "pwhint";
        gbP.Controls.Add(lblPwHint);

        // --- Manuell
        var gbM = Group("Manuelle Steuerung", 10, 298, 620, 120);
        gbM.Controls.Add(Lbl("BIOS-Profil:", 12, 26, 90));
        _cbManualBios = Combo(105, 23);
        gbM.Controls.Add(_cbManualBios);
        _chkManualTurbo = new CheckBox { Text = "Turbo Boost", Location = new Point(300, 24), Size = new Size(120, 22), Checked = _cfg.ManualTurbo };
        gbM.Controls.Add(_chkManualTurbo);
        gbM.Controls.Add(Lbl("Max. CPU-Leistung:", 12, 62, 120));
        _trkCpu = new TrackBar { Location = new Point(130, 54), Size = new Size(330, 45), Minimum = 20, Maximum = 100, TickFrequency = 10, SmallChange = 5, LargeChange = 10, Value = Math.Clamp(_cfg.ManualMaxCpu, 20, 100) };
        _lblCpuVal = Lbl($"{_trkCpu.Value} %", 465, 62, 50);
        _lblCpuVal.Font = _bold;
        _trkCpu.ValueChanged += (_, _) => _lblCpuVal.Text = $"{_trkCpu.Value} %";
        gbM.Controls.Add(_trkCpu);
        gbM.Controls.Add(_lblCpuVal);
        var btnManual = new Button { Text = "Anwenden", Location = new Point(520, 56), Size = new Size(90, 30) };
        btnManual.Click += async (_, _) => await ApplyManualAsync();
        gbM.Controls.Add(btnManual);
        gbM.Controls.Add(Lbl("Weniger CPU-Leistung = weniger Abwärme = leisere Lüfter. Die Drehzahl selbst regelt das BIOS.", 12, 94, 600));

        // --- Automatik
        var gbA = Group("Automatik", 10, 424, 620, 262);
        _chkAuto = new CheckBox { Text = "Automatik aktiv", Font = _bold, Location = new Point(12, 22), Size = new Size(200, 22) };
        gbA.Controls.Add(_chkAuto);
        gbA.Controls.Add(Lbl("Akkubetrieb:", 12, 54, 200));           _cbBattery = Combo(230, 51); gbA.Controls.Add(_cbBattery);
        gbA.Controls.Add(Lbl("Netzteil (normal):", 12, 82, 200));     _cbAc = Combo(230, 79);      gbA.Controls.Add(_cbAc);
        gbA.Controls.Add(Lbl("Bei Hitze / hoher Last:", 12, 110, 200)); _cbHigh = Combo(230, 107);   gbA.Controls.Add(_cbHigh);

        gbA.Controls.Add(Lbl("Hitze ab (°C):", 12, 142, 95));    _numTemp = Num(110, 139, 50, 100, _cfg.TempHigh);       gbA.Controls.Add(_numTemp);
        gbA.Controls.Add(Lbl("Hysterese (K):", 195, 142, 95));   _numHyst = Num(290, 139, 2, 30, _cfg.TempHysteresis);   gbA.Controls.Add(_numHyst);
        gbA.Controls.Add(Lbl("Min. Abstand (min):", 380, 142, 120)); _numInt = Num(505, 139, 1, 60, _cfg.MinIntervalMin); gbA.Controls.Add(_numInt);
        gbA.Controls.Add(Lbl("Last ab (%):", 12, 170, 95));      _numLoad = Num(110, 167, 20, 100, _cfg.LoadHigh);       gbA.Controls.Add(_numLoad);
        gbA.Controls.Add(Lbl("Mittel über (s):", 195, 170, 95)); _numWin = Num(290, 167, 6, 300, _cfg.LoadWindowSec);    gbA.Controls.Add(_numWin);

        gbA.Controls.Add(Lbl("Leise+: max. CPU (%):", 12, 202, 140)); _numQpCpu = Num(155, 199, 20, 100, _cfg.QuietPlusMaxCpu); gbA.Controls.Add(_numQpCpu);
        _chkQpTurbo = new CheckBox { Text = "Leise+: Turbo erlauben", Location = new Point(245, 200), Size = new Size(180, 22), Checked = _cfg.QuietPlusTurbo };
        gbA.Controls.Add(_chkQpTurbo);
        _chkHeatBat = new CheckBox { Text = "Hitze-/Last-Regel auch im Akkubetrieb", Location = new Point(12, 228), Size = new Size(280, 22), Checked = _cfg.HeatRuleOnBattery };
        gbA.Controls.Add(_chkHeatBat);
        _chkRestore = new CheckBox { Text = "Beim Beenden Original-Energieplan", Location = new Point(300, 228), Size = new Size(310, 22), Checked = _cfg.RestorePlanOnExit };
        gbA.Controls.Add(_chkRestore);

        // --- Hintergrundbetrieb
        var gbB = Group("Hintergrundbetrieb", 10, 690, 620, 50);
        _chkAutostart = new CheckBox { Text = "Mit Windows starten (Adminrechte, ohne UAC-Abfrage)", Location = new Point(12, 20), Size = new Size(345, 22) };
        gbB.Controls.Add(_chkAutostart);
        _chkCloseToTray = new CheckBox { Text = "Schließen → im Infobereich weiterlaufen", Location = new Point(362, 20), Size = new Size(250, 22), Checked = _cfg.CloseToTray };
        gbB.Controls.Add(_chkCloseToTray);

        // --- Log + Buttons
        _log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Location = new Point(10, 746), Size = new Size(620, 70), Font = new Font("Consolas", 8.5F) };
        Controls.Add(_log);
        var btnDiag = new Button { Text = "Sensor-Diagnose speichern", Location = new Point(10, 822), Size = new Size(190, 30) };
        btnDiag.Click += (_, _) => SaveDiagnose();
        Controls.Add(btnDiag);
        var btnStd = new Button { Text = "Original-Energieplan", Location = new Point(210, 822), Size = new Size(160, 30) };
        btnStd.Click += async (_, _) => await ApplyProfileAsync(Profiles.Standard, "manuell", disableAuto: true);
        Controls.Add(btnStd);
        var btnExit = new Button { Text = "Beenden", Location = new Point(540, 822), Size = new Size(90, 30) };
        btnExit.Click += (_, _) => { _reallyExit = true; Close(); };
        Controls.Add(btnExit);

        // --- Kopfbereich mit Logo (alle bisherigen Elemente nach unten schieben)
        const int headerH = 72;
        foreach (Control c in Controls) c.Top += headerH;
        ClientSize = new Size(ClientSize.Width, ClientSize.Height + headerH);
        var header = new Panel { Location = new Point(0, 0), Size = new Size(ClientSize.Width, headerH - 8), BackColor = Color.FromArgb(14, 40, 82) };
        var pic = new PictureBox { Image = AppIcon.Logo, SizeMode = PictureBoxSizeMode.Zoom, Location = new Point(14, 8), Size = new Size(48, 48), BackColor = Color.Transparent };
        var title = new Label { Text = "Dell Lüftersteuerung", ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 14F), Location = new Point(72, 8), AutoSize = true, BackColor = Color.Transparent };
        var sub = new Label { Text = $"Pro 16 Plus · Thermalprofile, Leise+ und Automatik · v{Application.ProductVersion.Split('+')[0]}", ForeColor = Color.FromArgb(190, 215, 240), Location = new Point(74, 38), AutoSize = true, BackColor = Color.Transparent };
        header.Controls.Add(pic); header.Controls.Add(title); header.Controls.Add(sub);
        Controls.Add(header);

        // --- Tray
        _tray.Icon = AppIcon.Small;
        _tray.Text = "Dell Lüftersteuerung";
        var menu = new ContextMenuStrip();
        _miStatus = new ToolStripMenuItem("Dell Lüftersteuerung – startet …") { Enabled = false };
        _miProfiles = new ToolStripMenuItem("Profil");
        _miAuto = new ToolStripMenuItem("Automatik");
        _miAuto.Click += (_, _) => _chkAuto.Checked = !_chkAuto.Checked;
        _miAutostart = new ToolStripMenuItem("Mit Windows starten (Admin)");
        _miAutostart.Click += (_, _) => _chkAutostart.Checked = !_chkAutostart.Checked;
        var miOpen = new ToolStripMenuItem("Öffnen", null, (_, _) => RestoreFromTray()) { Font = new Font(menu.Font, FontStyle.Bold) };
        var miExit = new ToolStripMenuItem("Beenden", null, (_, _) => { _reallyExit = true; Close(); });
        menu.Items.AddRange(new ToolStripItem[] { _miStatus, new ToolStripSeparator(), _miProfiles, _miAuto, _miAutostart, new ToolStripSeparator(), miOpen, miExit });
        menu.Opening += (_, _) => RefreshTrayMenu();
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => RestoreFromTray();

        ResumeLayout(false);
    }

    private void RestoreFromTray()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    private void RefreshTrayMenu()
    {
        _miProfiles.Enabled = _miAuto.Enabled = _miAutostart.Enabled = _ready;
        _miAuto.Checked = _chkAuto.Checked;
        _miAutostart.Checked = _chkAutostart.Checked;
        foreach (ToolStripMenuItem mi in _miProfiles.DropDownItems.OfType<ToolStripMenuItem>())
            mi.Checked = (string?)mi.Tag == _currentKey;
        _miStatus.Text = StatusLine();
    }

    private string StatusLine()
    {
        if (!_ready) return "Dell Lüftersteuerung – startet …";
        var t = _lastSnap?.CpuTemp != null ? $" · {_lastSnap.CpuTemp:0} °C" : "";
        var l = _avgLoad != null ? $" · Last {_avgLoad} %" : "";
        return $"{Profiles.Display(_currentKey)}{t}{l}{(_chkAuto.Checked ? " · Auto" : "")}";
    }

    private GroupBox Group(string text, int x, int y, int w, int h)
    {
        var g = new GroupBox { Text = text, Location = new Point(x, y), Size = new Size(w, h) };
        Controls.Add(g);
        return g;
    }
    private static Label Lbl(string text, int x, int y, int w) =>
        new() { Text = text, Location = new Point(x, y), Size = new Size(w, 20), AutoEllipsis = true };
    private void Row(GroupBox g, string caption, int y, out Label value)
    {
        g.Controls.Add(Lbl(caption, 12, y, 130));
        value = Lbl("–", 150, y, 460);
        value.Font = _bold;
        g.Controls.Add(value);
    }
    private static ComboBox Combo(int x, int y) =>
        new() { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(x, y), Size = new Size(180, 23) };
    private static NumericUpDown Num(int x, int y, int min, int max, int val) =>
        new() { Location = new Point(x, y), Size = new Size(65, 23), Minimum = min, Maximum = max, Value = Math.Clamp(val, min, max) };

    // ================================================================ Start
    private async Task InitAsync()
    {
        Log(_initHidden ? "Starte im Infobereich …" : "Starte …");
        await Task.Run(() => { _bios.Initialize(); _sensors.Initialize(); });

        if (_bios.Available)
        {
            _currentBios = await Task.Run(() => _bios.ReadCurrent());
            Log($"BIOS: {_bios.AttributeName} = {_currentBios}; möglich: {string.Join(", ", _bios.PossibleValues)}");
            _keys.AddRange(_bios.PossibleValues);
        }
        else
        {
            Log("BIOS-Profile nicht verfügbar: " + _bios.Error + " – nur Leise+/Energieplan-Funktionen aktiv.");
            _keys.Add(Profiles.Standard);
        }
        _keys.Add(Profiles.QuietPlus);
        Log(_sensors.DdvInfo);

        var pwHint = Controls.Find("pwhint", true).FirstOrDefault() as Label;
        if (_bios.PasswordSet) { if (pwHint != null) { pwHint.Text = "BIOS-Passwort gesetzt – erforderlich"; pwHint.ForeColor = Color.DarkRed; } }
        else { _txtPw.Enabled = false; if (pwHint != null) pwHint.Text = "kein BIOS-Passwort gesetzt"; }

        // Original-Energieplan merken
        var active = await Task.Run(PowerPlan.GetActive);
        if (active != null && active != PowerPlan.QuietPlusGuid) _originalPlan = active.Value;
        else if (Guid.TryParse(_cfg.OriginalPlanGuid, out var g)) _originalPlan = g;
        _cfg.OriginalPlanGuid = _originalPlan.ToString();
        _currentKey = active == PowerPlan.QuietPlusGuid ? Profiles.Manual : (_currentBios ?? Profiles.Standard);

        // Profil-Buttons + Tray-Untermenü
        foreach (var k in _keys)
        {
            var b = new Button { Text = Profiles.Display(k), Tag = k, Size = new Size(112, 34) };
            b.Click += async (s, _) => await ApplyProfileAsync((string)((Button)s!).Tag!, "manuell", disableAuto: true);
            _flowProfiles.Controls.Add(b);
            var mi = new ToolStripMenuItem(Profiles.Display(k)) { Tag = k };
            mi.Click += async (s, _) => await ApplyProfileAsync((string)((ToolStripMenuItem)s!).Tag!, "Infobereich", disableAuto: true);
            _miProfiles.DropDownItems.Add(mi);
        }

        // Hintergrundbetrieb
        var (autoOn, autoCmd) = await Task.Run(() => (Autostart.IsEnabled(), Autostart.RegisteredCommand()));
        SetAutostartCheck(autoOn);
        if (autoOn && autoCmd != null && !File.Exists(autoCmd))
            Log($"Hinweis: Autostart-Aufgabe zeigt auf fehlende Datei {autoCmd} – Autostart aus- und wieder einschalten.");
        else if (autoOn && !Autostart.RunningFromInstallDir)
            Log("Hinweis: Autostart startet die installierte Kopie unter " + Autostart.InstallDir + ". Nach einem Update Autostart einmal aus- und einschalten, um sie zu ersetzen.");
        _chkAutostart.CheckedChanged += async (_, _) => { if (!_suppressAutostart) await SetAutostartAsync(_chkAutostart.Checked); };
        _chkCloseToTray.CheckedChanged += (_, _) => SaveUiConfig();
        // Combos
        foreach (var v in _bios.PossibleValues) _cbManualBios.Items.Add(Profiles.Display(v));
        _cbManualBios.Enabled = _bios.Available;
        SelectCombo(_cbManualBios, _bios.PossibleValues.ToList(), _cfg.ManualBiosProfile);
        foreach (var c in new[] { _cbBattery, _cbAc, _cbHigh })
            foreach (var k in _keys) c.Items.Add(Profiles.Display(k));
        SelectCombo(_cbBattery, _keys, _cfg.ProfileBattery);
        SelectCombo(_cbAc, _keys, _cfg.ProfileAcNormal);
        SelectCombo(_cbHigh, _keys, _cfg.ProfileHigh);

        _chkAuto.Checked = _cfg.AutoEnabled;
        _chkAuto.CheckedChanged += (_, _) =>
        {
            if (_chkAuto.Checked) { Log("Automatik aktiviert."); _lastWrite = DateTime.MinValue; _failCount = 0; }
            else Log("Automatik deaktiviert.");
            SaveUiConfig();
        };
        foreach (var c in new[] { _cbBattery, _cbAc, _cbHigh, _cbManualBios }) c.SelectedIndexChanged += (_, _) => SaveUiConfig();
        foreach (var n in new[] { _numTemp, _numHyst, _numLoad, _numWin, _numInt, _numQpCpu }) n.ValueChanged += (_, _) => SaveUiConfig();
        foreach (var k in new[] { _chkHeatBat, _chkQpTurbo, _chkRestore, _chkManualTurbo }) k.CheckedChanged += (_, _) => SaveUiConfig();

        UpdateProfileLabel();
        _ready = true;
        await TickAsync();
        _timer.Start();
    }

    private void SetAutostartCheck(bool on)
    {
        _suppressAutostart = true;
        _chkAutostart.Checked = on;
        _suppressAutostart = false;
    }

    private async Task SetAutostartAsync(bool on)
    {
        _chkAutostart.Enabled = false;
        try
        {
            var (ok, msg) = await Task.Run(() => on ? Autostart.Enable() : Autostart.Disable());
            Log(msg);
            if (!ok)
            {
                if (Visible) MessageBox.Show(this, msg, "Autostart", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else _tray.ShowBalloonTip(5000, "Autostart", msg.Length > 250 ? msg[..250] : msg, ToolTipIcon.Warning);
            }
            SetAutostartCheck(await Task.Run(Autostart.IsEnabled));
        }
        finally { _chkAutostart.Enabled = true; }
    }

    private static void SelectCombo(ComboBox c, List<string> keys, string? key)
    {
        int i = key == null ? -1 : keys.IndexOf(key);
        if (i >= 0) c.SelectedIndex = i; else if (c.Items.Count > 0) c.SelectedIndex = 0;
    }
    private string? ComboKey(ComboBox c) => c.SelectedIndex >= 0 && c.SelectedIndex < _keys.Count ? _keys[c.SelectedIndex] : null;

    // ================================================================ Messzyklus + Automatik
    private async Task TickAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var s = await Task.Run(_sensors.Read);
            _lastSnap = s;
            UpdateStatus(s);
            if (!_applying) await RunAutomaticAsync(s);
        }
        catch (Exception ex) { Log("Fehler im Messzyklus: " + ex.Message); }
        finally { _sampling = false; }
    }

    private int? _avgLoad;
    private void UpdateStatus(SensorSnapshot s)
    {
        if (s.CpuLoad != null)
        {
            _loadSamples.Enqueue(s.CpuLoad.Value);
            int max = Math.Max(1, (int)_numWin.Value / (_timer.Interval / 1000));
            while (_loadSamples.Count > max) _loadSamples.Dequeue();
        }
        _avgLoad = _loadSamples.Count > 0 ? (int)Math.Round(_loadSamples.Average()) : null;

        _lblTemp.Text = s.CpuTemp != null ? $"{s.CpuTemp:0.#} °C" : "nicht verfügbar (nur Last-Regel aktiv)";
        _lblTempSrc.Text = s.TempSource;
        _lblFans.Text = s.Fans.Count > 0 ? string.Join("   ", s.Fans.Select(f => $"{f.Name}: {f.Rpm} U/min")) : "Drehzahl nicht auslesbar";
        var other = s.Temps.Select(t => $"{t.Name} {t.Celsius}°").ToList();
        if (s.BatteryTemp != null) other.Add($"Akku {s.BatteryTemp:0.#}°");
        _lblOtherTemps.Text = other.Count > 0 ? string.Join("  ", other) : "–";
        _lblPower.Text = $"{(s.CpuLoad?.ToString() ?? "?")} % (Ø {_avgLoad?.ToString() ?? "?"} %)   ·   {(s.OnAc ? "Netzteil" : "Akku")}";

        string tip = $"Dell Lüfter: {Profiles.Display(_currentKey)}" + (s.CpuTemp != null ? $", {s.CpuTemp:0}°C" : "");
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    private async Task RunAutomaticAsync(SensorSnapshot s)
    {
        int tHigh = (int)_numTemp.Value, tHyst = (int)_numHyst.Value, lHigh = (int)_numLoad.Value;
        bool hot = s.CpuTemp != null && s.CpuTemp >= tHigh;
        bool loaded = _avgLoad != null && _avgLoad >= lHigh;
        bool coolOk = s.CpuTemp == null || s.CpuTemp <= tHigh - tHyst;
        bool loadOk = _avgLoad == null || _avgLoad <= lHigh - 20;

        if (!_highState && (hot || loaded))
        {
            _highState = true;
            if (_chkAuto.Checked) Log($"Hitze/Last erkannt (Temp {s.CpuTemp:0.#}, Ø-Last {_avgLoad} %).");
        }
        else if (_highState && coolOk && loadOk)
        {
            _highState = false;
            if (_chkAuto.Checked) Log("Hitze/Last wieder normal.");
        }

        bool powerChanged = _lastOnAc != null && _lastOnAc != s.OnAc;
        if (powerChanged) Log($"Stromquelle: {(s.OnAc ? "Netzteil" : "Akku")}");
        _lastOnAc = s.OnAc;

        if (!_chkAuto.Checked) return;

        string? target; string why;
        if (s.OnAc)
        {
            if (_highState) { target = ComboKey(_cbHigh); why = "Netzteil, Hitze/Last"; }
            else { target = ComboKey(_cbAc); why = "Netzteil"; }
        }
        else
        {
            if (_highState && _chkHeatBat.Checked) { target = ComboKey(_cbHigh); why = "Akku, Hitze/Last"; }
            else { target = ComboKey(_cbBattery); why = "Akku"; }
        }
        if (target == null || target == _currentKey) return;

        // BIOS-Schreibzugriffe begrenzen (NVRAM schonen)
        var minGap = powerChanged ? TimeSpan.FromSeconds(20) : TimeSpan.FromMinutes((int)_numInt.Value);
        if (DateTime.Now - _lastWrite < minGap) return;

        await ApplyProfileAsync(target, "Automatik: " + why, disableAuto: false);
    }

    // ================================================================ Anwenden
    private async Task<bool> ApplyProfileAsync(string key, string reason, bool disableAuto)
    {
        if (_applying) return false;
        if (disableAuto && _chkAuto.Checked) { _chkAuto.Checked = false; Log("Automatik deaktiviert (manuelle Auswahl)."); }
        _applying = true;
        try
        {
            string? biosTarget = key == Profiles.QuietPlus ? "Quiet" : key;
            if (!await SetBiosIfNeededAsync(biosTarget)) return false;

            string? err;
            if (key == Profiles.QuietPlus)
            {
                int cpu = (int)_numQpCpu.Value; bool turbo = _chkQpTurbo.Checked;
                err = await Task.Run(() => PowerPlan.EnsureQuietPlus(_originalPlan) ?? PowerPlan.ApplyLimits(cpu, turbo));
                if (err == null) Log($"Leise+: CPU max. {cpu} %, Turbo {(turbo ? "an" : "aus")}.");
            }
            else
            {
                err = await Task.Run(() => PowerPlan.GetActive() == PowerPlan.QuietPlusGuid ? PowerPlan.Activate(_originalPlan) : null);
            }
            if (err != null) { Log(err); return false; }

            _currentKey = key;
            _failCount = 0;
            UpdateProfileLabel();
            Log($"Profil → {Profiles.Display(key)}  ({reason})");
            return true;
        }
        catch (Exception ex) { Log("Fehler: " + ex.Message); return false; }
        finally { _applying = false; }
    }

    private async Task ApplyManualAsync()
    {
        if (_applying) return;
        if (_chkAuto.Checked) { _chkAuto.Checked = false; Log("Automatik deaktiviert (manuelle Steuerung)."); }
        _applying = true;
        try
        {
            string? bios = _bios.Available && _cbManualBios.SelectedIndex >= 0 ? _bios.PossibleValues[_cbManualBios.SelectedIndex] : null;
            if (!await SetBiosIfNeededAsync(bios)) return;
            int cpu = _trkCpu.Value; bool turbo = _chkManualTurbo.Checked;
            var err = await Task.Run(() => PowerPlan.EnsureQuietPlus(_originalPlan) ?? PowerPlan.ApplyLimits(cpu, turbo));
            if (err != null) { Log(err); return; }
            _currentKey = Profiles.Manual;
            _cfg.ManualMaxCpu = cpu;
            SaveUiConfig();
            UpdateProfileLabel();
            Log($"Manuell: BIOS {Profiles.Display(bios ?? "–")}, CPU max. {cpu} %, Turbo {(turbo ? "an" : "aus")}.");
        }
        catch (Exception ex) { Log("Fehler: " + ex.Message); }
        finally { _applying = false; }
    }

    /// <summary>Schreibt das BIOS nur, wenn sich der Wert ändert.</summary>
    private async Task<bool> SetBiosIfNeededAsync(string? value)
    {
        if (!_bios.Available || value == null || !_bios.PossibleValues.Contains(value)) return true;
        if (value == _currentBios) return true;
        if (_bios.PasswordSet && string.IsNullOrEmpty(_txtPw.Text))
        {
            Log("BIOS-Admin-Passwort erforderlich, aber nicht eingegeben.");
            return false;
        }
        string pw = _txtPw.Text;
        int st = await Task.Run(() => _bios.Set(value, pw));
        _lastWrite = DateTime.Now;
        if (st != 0)
        {
            Log("BIOS hat abgelehnt: " + DellBios.StatusText(st));
            if (++_failCount >= 3 && _chkAuto.Checked) { _chkAuto.Checked = false; Log("Automatik nach 3 Fehlversuchen deaktiviert."); }
            return false;
        }
        _currentBios = value;
        return true;
    }

    private void UpdateProfileLabel()
    {
        string bios = _currentBios != null ? $"BIOS: {Profiles.Display(_currentBios)}" : "BIOS: –";
        _lblProfile.Text = $"{Profiles.Display(_currentKey)}   ({bios})";
    }

    // ================================================================ Sonstiges
    private async void SaveDiagnose()
    {
        try
        {
            Log("Diagnose läuft …");
            var diag = await Task.Run(_sensors.Diagnose);
            var text = diag
                       + $"\r\nBIOS: verfügbar={_bios.Available}, Attribut={_bios.AttributeName}, Werte={string.Join(",", _bios.PossibleValues)}, Passwort={_bios.PasswordSet}, Fehler={_bios.Error}\r\n";
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "DellLuefter-Diagnose.txt");
            File.WriteAllText(path, text);
            Log("Diagnose gespeichert: " + path);
        }
        catch (Exception ex) { Log("Diagnose fehlgeschlagen: " + ex.Message); }
    }

    private void SaveUiConfig()
    {
        _cfg.AutoEnabled = _chkAuto.Checked;
        _cfg.ProfileBattery = ComboKey(_cbBattery) ?? _cfg.ProfileBattery;
        _cfg.ProfileAcNormal = ComboKey(_cbAc) ?? _cfg.ProfileAcNormal;
        _cfg.ProfileHigh = ComboKey(_cbHigh) ?? _cfg.ProfileHigh;
        if (_bios.Available && _cbManualBios.SelectedIndex >= 0) _cfg.ManualBiosProfile = _bios.PossibleValues[_cbManualBios.SelectedIndex];
        _cfg.ManualTurbo = _chkManualTurbo.Checked;
        _cfg.TempHigh = (int)_numTemp.Value;
        _cfg.TempHysteresis = (int)_numHyst.Value;
        _cfg.LoadHigh = (int)_numLoad.Value;
        _cfg.LoadWindowSec = (int)_numWin.Value;
        _cfg.MinIntervalMin = (int)_numInt.Value;
        _cfg.QuietPlusMaxCpu = (int)_numQpCpu.Value;
        _cfg.QuietPlusTurbo = _chkQpTurbo.Checked;
        _cfg.HeatRuleOnBattery = _chkHeatBat.Checked;
        _cfg.RestorePlanOnExit = _chkRestore.Checked;
        _cfg.CloseToTray = _chkCloseToTray.Checked;
        _cfg.Save();
    }

    private void Log(string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}";
        if (InvokeRequired) { BeginInvoke(() => Log(msg)); return; }
        _log.AppendText(line + Environment.NewLine);
        try { Directory.CreateDirectory(AppConfig.Dir); File.AppendAllText(_logFile, line + Environment.NewLine); } catch { }
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        // Schließen-Kreuz -> weiter im Infobereich (Beenden nur über Menü/Button)
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing && _chkCloseToTray.Checked)
        {
            e.Cancel = true;
            Hide();
            if (!_cfg.TrayHintShown)
            {
                _tray.ShowBalloonTip(3000, "Dell Lüftersteuerung", "Läuft im Infobereich weiter. Beenden über Rechtsklick auf das Symbol.", ToolTipIcon.Info);
                _cfg.TrayHintShown = true;
                _cfg.Save();
            }
            return;
        }
        _timer.Stop();
        _showWait?.Unregister(null);
        if (_ready) SaveUiConfig();
        if (_chkRestore.Checked && PowerPlan.GetActive() == PowerPlan.QuietPlusGuid)
            PowerPlan.Activate(_originalPlan);
        _tray.Visible = false;
        _tray.Dispose();
        _sensors.Dispose();
    }
}
