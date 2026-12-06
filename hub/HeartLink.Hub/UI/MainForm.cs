using System.Diagnostics;
using HeartLink.Core;

namespace HeartLink.Hub.UI;

/// <summary>
/// The one window: live BPM and beating heart on top, a card per output in the middle,
/// pairing, settings and a 60-second graph at the bottom. Lives in the tray when closed.
/// </summary>
sealed class MainForm : Form
{
    readonly HubEngine _engine;
    readonly HeartHeader _header = new() { Dock = DockStyle.Top };
    readonly OutputCard _vrcCard, _discordCard;
    readonly Label _pairAddress = new() { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Font(9) };
    readonly Label _pairCode = new() { AutoSize = true, ForeColor = Theme.Text, Font = Theme.Font(20, FontStyle.Bold) };
    readonly Label _pairNote = new() { AutoSize = false, AutoEllipsis = true, ForeColor = Theme.Muted, Font = Theme.Font(9), Height = 20 };
    readonly Button _devicesButton = Theme.MakeButton("Paired watches");
    readonly BpmGraph _graph = new() { Dock = DockStyle.Top };
    readonly TextBox _chatText = new() { BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Button, ForeColor = Theme.Text, Font = Theme.Font(11), MaxLength = 144 };
    readonly Label _chatPreview = new() { AutoSize = false, AutoEllipsis = true, ForeColor = Theme.Muted, Font = Theme.Font(9), Height = 20 };
    readonly System.Windows.Forms.Timer _chatSave = new() { Interval = 600 };
    readonly NotifyIcon _tray = new();
    readonly ToolTip _tips = new();
    readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 33 };
    readonly Icon _iconLive = Theme.HeartIcon(Theme.Heart), _iconIdle = Theme.HeartIcon(Theme.Off);

    Action _layoutPair = () => { };
    bool _allowShow, _quitting, _trayHintShown;
    int _frame;
    volatile bool _beatPending;

    public MainForm(HubEngine engine, bool startMinimized)
    {
        _engine = engine;
        _allowShow = !startMinimized;

        Text = "HeartLink";
        Icon = _iconLive;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Font(9);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(460, 660);
        ClientSize = new Size(500, 760);
        StartPosition = FormStartPosition.CenterScreen;

        var setup = Theme.MakeButton("Set up");
        setup.Click += (_, _) => OpenSettings();
        _vrcCard = new OutputCard("VRChat");
        _discordCard = new OutputCard("Discord", setup);

        BuildLayout();
        BuildTray();
        SyncToggles();
        WireToggles();

        _engine.Beat += _ => { _header.Pulse(); _beatPending = true; };
        _engine.Pairing.CodeChanged += () => BeginInvokeSafe(UpdatePairing);
        _engine.Pairing.DevicesChanged += () => BeginInvokeSafe(UpdatePairing);
        _uiTimer.Tick += (_, _) => OnUiTick();
        _uiTimer.Start();
        UpdatePairing();
        UpdateStatus();
    }

    // ------------------------------------------------------------------ layout
    void BuildLayout()
    {
        var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 8, 16, 12), BackColor = Theme.Background, AutoScroll = true };
        Controls.Add(root);

        // Footer
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.LeftToRight, BackColor = Theme.Background, Padding = new Padding(0, 6, 0, 0) };
        var settings = Theme.MakeButton("Settings");
        settings.Click += (_, _) => OpenSettings();
        var log = Theme.MakeButton("Open log");
        log.Click += (_, _) => OpenPath(Log.FilePath);
        var reset = Theme.MakeButton("Reset min/max");
        reset.Click += (_, _) => _engine.State.ResetSession();
        var quit = Theme.MakeButton("Quit");
        quit.Click += (_, _) => Quit();
        footer.Controls.AddRange([settings, log, reset, quit]);

        // Pairing card
        var pair = new Panel { Dock = DockStyle.Top, Height = 116, BackColor = Theme.Card, Padding = new Padding(14, 10, 14, 10) };
        var pairTitle = new Label { Text = "Pair a watch", Font = Theme.Font(11, FontStyle.Bold), ForeColor = Theme.Text, AutoSize = true, Location = new Point(14, 9) };
        var newCode = Theme.MakeButton("New code");
        newCode.Click += (_, _) => _engine.Pairing.NewCode();
        _devicesButton.Click += (_, _) => { using var f = new DevicesForm(_engine.Pairing); f.ShowDialog(this); UpdatePairing(); };
        _pairAddress.Location = new Point(14, 34);
        _pairCode.Location = new Point(12, 52);
        _pairNote.Location = new Point(14, 88);
        pair.Controls.AddRange([pairTitle, _pairAddress, _pairCode, _pairNote, newCode, _devicesButton]);
        _layoutPair = () =>
        {
            _devicesButton.Location = new Point(pair.Width - _devicesButton.Width - 14, 10);
            newCode.Location = new Point(pair.Width - newCode.Width - 14, 10 + _devicesButton.Height + 6);
            _pairNote.Width = pair.Width - 28;
        };
        pair.Resize += (_, _) => _layoutPair();
        _devicesButton.SizeChanged += (_, _) => _layoutPair();
        pair.Paint += (_, e) => { using var pen = new Pen(Theme.CardBorder); e.Graphics.DrawRectangle(pen, 0, 0, pair.Width - 1, pair.Height - 1); };

        // Chatbox text card: type the text, /heartrate /min /max are filled in live.
        var chat = new Panel { Dock = DockStyle.Top, Height = 88, BackColor = Theme.Card };
        var chatTitle = new Label { Text = "Chatbox text", Font = Theme.Font(10, FontStyle.Bold), ForeColor = Theme.Text, AutoSize = true, Location = new Point(14, 9) };
        var chatHelp = new Label { Text = TextTemplate.Help, Font = Theme.Font(8.5f), ForeColor = Theme.Muted, AutoSize = true, Location = new Point(120, 11) };
        _chatText.Location = new Point(14, 33);
        _chatPreview.Location = new Point(14, 62);
        chat.Controls.AddRange([chatTitle, chatHelp, _chatText, _chatPreview]);
        chat.Resize += (_, _) =>
        {
            _chatText.Width = chat.Width - 28;
            _chatPreview.Width = chat.Width - 28;
        };
        chat.Paint += (_, e) => { using var pen = new Pen(Theme.CardBorder); e.Graphics.DrawRectangle(pen, 0, 0, chat.Width - 1, chat.Height - 1); };
        _chatText.TextChanged += (_, _) => { _chatSave.Stop(); _chatSave.Start(); UpdateChatPreview(); };
        _chatText.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SaveChatText(); } };
        _chatText.Leave += (_, _) => SaveChatText();
        _chatSave.Tick += (_, _) => SaveChatText();

        _header.Height = 150;
        _graph.Height = 130;

        // Dock=Top stacks in reverse order of adding.
        root.Controls.Add(_graph);
        root.Controls.Add(Spacer(10));
        root.Controls.Add(pair);
        root.Controls.Add(Spacer(10));
        root.Controls.Add(_discordCard);
        root.Controls.Add(Spacer(8));
        root.Controls.Add(chat);
        root.Controls.Add(Spacer(4));
        root.Controls.Add(_vrcCard);
        root.Controls.Add(Spacer(4));
        root.Controls.Add(_header);
        Controls.Add(footer);
        footer.Padding = new Padding(16, 6, 16, 0);
    }

    static Control Spacer(int h) => new Panel { Dock = DockStyle.Top, Height = h, BackColor = Theme.Background };

    void BuildTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open HeartLink", null, (_, _) => ShowFromTray());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Quit());
        _tray.ContextMenuStrip = menu;
        _tray.Icon = _iconIdle;
        _tray.Text = "HeartLink";
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    void SyncToggles()
    {
        var c = _engine.Config;
        _vrcCard.Toggle.Checked = c.VrcEnabled;
        _discordCard.Toggle.Checked = c.DiscordEnabled;
        if (!_chatText.Focused && _chatText.Text != c.ChatboxFormat) _chatText.Text = c.ChatboxFormat;
    }

    void SaveChatText()
    {
        _chatSave.Stop();
        if (_chatText.Text == _engine.Config.ChatboxFormat) return;
        var text = _chatText.Text;
        ChangeConfig(c => c.ChatboxFormat = text);
    }

    void UpdateChatPreview()
    {
        var s = _engine.State.Snapshot();
        var text = TextTemplate.Fill(_chatText.Text, s);
        var preview = s.IsLive ? $"VRChat shows: {text}" : $"VRChat shows (when live): {text}";
        if (_chatPreview.Text != preview) _chatPreview.Text = preview;
    }

    void WireToggles()
    {
        _vrcCard.Toggle.CheckedChanged += (_, _) => ChangeConfig(c => c.VrcEnabled = _vrcCard.Toggle.Checked);
        _discordCard.Toggle.CheckedChanged += (_, _) =>
        {
            ChangeConfig(c => c.DiscordEnabled = _discordCard.Toggle.Checked);
            if (_discordCard.Toggle.Checked && string.IsNullOrWhiteSpace(_engine.Config.DiscordClientId)) OpenSettings();
        };
    }

    void ChangeConfig(Action<AppConfig> change)
    {
        var c = _engine.Config.Clone();
        change(c);
        _engine.ApplyConfig(c);
    }

    // ------------------------------------------------------------------ updates
    void OnUiTick()
    {
        if (_beatPending || _header.Animating)
        {
            _beatPending = false;
            if (Visible) _header.Invalidate();
        }
        _frame++;
        if (_frame % 8 == 0) UpdateStatus();
        if (_frame % 30 == 0 && Visible) _graph.SetSamples(_engine.State.History(_graph.Span));
    }

    void UpdateStatus()
    {
        var s = _engine.State.Snapshot();
        var device = s.DeviceName ?? "Watch";
        bool live = s.IsLive;
        _header.Live = live;
        _header.Bpm = live || s.Status == SignalStatus.Lost ? s.Bpm : null;

        if (_engine.Receiver.Error is string err)
        {
            _header.StatusText = err;
            _header.StatusColor = Theme.Warn;
        }
        else
        {
            (_header.StatusText, _header.StatusColor) = s.Status switch
            {
                SignalStatus.Live => ($"Live from {device}", Theme.Ok),
                SignalStatus.Waiting => ($"{device} connected · waiting for heart rate", Theme.Warn),
                SignalStatus.Lost => ($"Signal lost · no data for {HeartState.LostAfter.TotalSeconds:0} s", Theme.Warn),
                _ => (_engine.Pairing.Devices.Count > 0 ? "Watch not connected · press Start on the watch" : "No watch paired yet · pair one below", Theme.Off),
            };
        }
        var beatMode = !live ? "" : s.HasIbi && _engine.Config.UseIbi ? " · real beat timing (IBI)" : " · steady beat from BPM";
        _header.InfoText = s.SessionMin != null ? $"min {s.SessionMin} · max {s.SessionMax}{beatMode}" : "";
        if (!live || !_header.Animating) _header.Invalidate();

        _vrcCard.SetStatus(_engine.Vrc.Status, Theme.For(_engine.Vrc.Health));
        _discordCard.SetStatus(_engine.Discord.Status, Theme.For(_engine.Discord.Health));
        UpdateChatPreview();

        _tray.Icon = live ? _iconLive : _iconIdle;
        var tip = live ? $"HeartLink · {s.Bpm} BPM" : $"HeartLink · {s.Status switch { SignalStatus.Waiting => "waiting", SignalStatus.Lost => "signal lost", _ => "no watch" }}";
        if (_tray.Text != tip) _tray.Text = tip;
        Text = live ? $"HeartLink · {s.Bpm} BPM" : "HeartLink";
    }

    void UpdatePairing()
    {
        var ips = NetInfo.LocalAddresses();
        var ip = ips.FirstOrDefault() ?? "no network found";
        _pairAddress.Text = $"PC address  {ip}    port {_engine.Receiver.Port}";
        var code = _engine.Pairing.Code;
        _pairCode.Text = $"{code[..3]} {code[3..]}";
        _pairNote.Text = _engine.Discovery.Error
            ?? (_engine.Pairing.IsLockedOut ? "Too many wrong codes · pairing paused for a minute"
                : "On the watch: Pair → pick this PC → enter the code. One-time code.");
        _pairNote.ForeColor = _engine.Discovery.Error != null || _engine.Pairing.IsLockedOut ? Theme.Warn : Theme.Muted;
        _devicesButton.Text = $"Paired watches ({_engine.Pairing.Devices.Count})";
        _tips.SetToolTip(_pairAddress, "All addresses of this PC:\n" + string.Join("\n", ips));
    }

    // ------------------------------------------------------------------ actions
    void OpenSettings()
    {
        using var f = new SettingsForm(_engine.Config.Clone());
        if (f.ShowDialog(this) != DialogResult.OK) { SyncToggles(); return; }
        var old = _engine.Config;
        var c = f.Result;
        _engine.ApplyConfig(c);
        if (c.StartWithWindows != old.StartWithWindows) Autostart.Set(c.StartWithWindows);
        SyncToggles();
        if (c.Port != _engine.Receiver.Port)
            MessageBox.Show(this, "Restart HeartLink to use the new watch port, then pair the watch with the new port.", "HeartLink", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    static void OpenPath(string path)
    {
        try
        {
            if (!File.Exists(path)) Log.Write("Log opened");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "HeartLink"); }
    }

    void ShowFromTray()
    {
        _allowShow = true;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    void Quit()
    {
        _quitting = true;
        Close();
    }

    void BeginInvokeSafe(Action a)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(a);
    }

    // ------------------------------------------------------------------ window plumbing
    protected override void SetVisibleCore(bool value)
    {
        if (!_allowShow)
        {
            value = false;
            if (!IsHandleCreated) CreateHandle();
        }
        base.SetVisibleCore(value);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_quitting && e.CloseReason == CloseReason.UserClosing && _engine.Config.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _tray.ShowBalloonTip(3000, "HeartLink is still running", "It keeps sending your heart rate. Right-click the heart in the tray to quit.", ToolTipIcon.Info);
            }
            return;
        }
        _uiTimer.Stop();
        _tray.Visible = false;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray.Dispose();
            _uiTimer.Dispose();
            _chatSave.Dispose();
            _iconLive.Dispose();
            _iconIdle.Dispose();
        }
        base.Dispose(disposing);
    }
}
