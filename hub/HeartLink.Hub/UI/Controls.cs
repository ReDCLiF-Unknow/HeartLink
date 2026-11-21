using System.Drawing.Drawing2D;
using HeartLink.Core;

namespace HeartLink.Hub.UI;

/// <summary>Top of the window: a heart that beats with the beat clock, the big BPM and the watch status.</summary>
sealed class HeartHeader : Control
{
    long _lastBeatTick = -100_000;
    public int? Bpm { get; set; }
    public string StatusText { get; set; } = "";
    public Color StatusColor { get; set; } = Theme.Muted;
    public string InfoText { get; set; } = "";
    public bool Live { get; set; }

    public HeartHeader()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Background;
    }

    public void Pulse() => Interlocked.Exchange(ref _lastBeatTick, Environment.TickCount64);

    /// <summary>0..1, how far into the beat animation we are (1 = resting).</summary>
    public bool Animating => Environment.TickCount64 - Interlocked.Read(ref _lastBeatTick) < 400;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        float s = DeviceDpi / 96f;

        // Heart: jumps to 118% on the beat and eases back.
        double since = Environment.TickCount64 - Interlocked.Read(ref _lastBeatTick);
        double k = since < 0 ? 0 : Math.Max(0, 1 - since / 320.0);
        float scale = 1f + 0.18f * (float)(k * k);
        float hs = 92 * s * scale;
        var center = new PointF(24 * s + 46 * s, Height / 2f);
        using (var path = Theme.HeartPath(new RectangleF(center.X - hs / 2, center.Y - hs / 2, hs, hs * 0.92f)))
        using (var brush = new SolidBrush(Live ? Theme.Heart : Theme.Off))
            g.FillPath(brush, path);

        float x = 140 * s;
        using var big = Theme.Font(44, FontStyle.Bold);
        using var unit = Theme.Font(14);
        using var small = Theme.Font(10);
        var bpmText = Bpm?.ToString() ?? "--";
        using (var b = new SolidBrush(Live ? Theme.Text : Theme.Muted))
        {
            g.DrawString(bpmText, big, b, x, 14 * s);
            var size = g.MeasureString(bpmText, big);
            g.DrawString("bpm", unit, b, x + size.Width - 6 * s, 14 * s + size.Height - 34 * s);
        }

        float y = 100 * s;
        using (var dot = new SolidBrush(StatusColor))
            g.FillEllipse(dot, x + 2 * s, y + 5 * s, 9 * s, 9 * s);
        using (var b = new SolidBrush(Theme.Text))
            g.DrawString(StatusText, small, b, x + 16 * s, y);
        using (var b = new SolidBrush(Theme.Muted))
            g.DrawString(InfoText, small, b, x + 2 * s, y + 22 * s);
    }
}

/// <summary>A card for one output: title, on/off switch, status line and an optional button.</summary>
sealed class OutputCard : Panel
{
    readonly Label _status;
    public ToggleSwitch Toggle { get; }
    public Color StatusColor { get; set; } = Theme.Muted;

    public OutputCard(string title, Button? action = null)
    {
        BackColor = Theme.Card;
        Padding = new Padding(14, 10, 12, 10);
        Margin = new Padding(0, 0, 0, 8);
        Dock = DockStyle.Top;
        Height = 64;

        var titleLabel = new Label { Text = title, Font = Theme.Font(11, FontStyle.Bold), ForeColor = Theme.Text, AutoSize = true, Location = new Point(30, 9) };
        _status = new Label { Text = "", Font = Theme.Font(9), ForeColor = Theme.Muted, AutoSize = false, AutoEllipsis = true, Location = new Point(30, 34), Height = 20 };
        Toggle = new ToggleSwitch { Anchor = AnchorStyles.Top | AnchorStyles.Right };
        Controls.Add(titleLabel);
        Controls.Add(_status);
        Controls.Add(Toggle);
        if (action != null)
        {
            action.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            Controls.Add(action);
        }
        Resize += (_, _) => LayoutChildren(action);
        LayoutChildren(action);
    }

    void LayoutChildren(Button? action)
    {
        float s = DeviceDpi / 96f;
        Toggle.Location = new Point(Width - Toggle.Width - (int)(14 * s), (Height - Toggle.Height) / 2);
        int right = Toggle.Left - (int)(10 * s);
        if (action != null)
        {
            action.Location = new Point(right - action.Width, (Height - action.Height) / 2);
            right = action.Left - (int)(8 * s);
        }
        _status.Width = Math.Max(40, right - _status.Left);
    }

    public void SetStatus(string text, Color color)
    {
        if (_status.Text != text) _status.Text = text;
        if (StatusColor != color) { StatusColor = color; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        using var b = new SolidBrush(StatusColor);
        g.FillEllipse(b, 13 * s, 14 * s, 9 * s, 9 * s);
        using var pen = new Pen(Theme.CardBorder);
        g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>A simple flat on/off switch.</summary>
sealed class ToggleSwitch : Control
{
    bool _on;
    public event EventHandler? CheckedChanged;

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Size = new Size(44, 24);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
        TabStop = true;
    }

    public bool Checked
    {
        get => _on;
        set
        {
            if (_on == value) return;
            _on = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnClick(EventArgs e)
    {
        Checked = !Checked;
        base.OnClick(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter) Checked = !Checked;
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(1, 1, Width - 3, Height - 3);
        using var track = new GraphicsPath();
        float d = r.Height;
        track.AddArc(r.X, r.Y, d, d, 90, 180);
        track.AddArc(r.Right - d, r.Y, d, d, 270, 180);
        track.CloseFigure();
        using (var b = new SolidBrush(_on ? Theme.Heart : Theme.Off)) g.FillPath(b, track);
        float knob = d - 6;
        float kx = _on ? r.Right - knob - 3 : r.X + 3;
        using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, kx, r.Y + 3, knob, knob);
        if (Focused)
        {
            using var pen = new Pen(Theme.Text) { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, track);
        }
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}

/// <summary>A 60-second BPM line graph.</summary>
sealed class BpmGraph : Control
{
    HeartSample[] _samples = [];
    public TimeSpan Span { get; set; } = TimeSpan.FromSeconds(60);

    public BpmGraph()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
    }

    public void SetSamples(HeartSample[] samples)
    {
        _samples = samples;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        using var small = Theme.Font(8);
        using var muted = new SolidBrush(Theme.Muted);
        using var border = new Pen(Theme.CardBorder);
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

        var plot = new RectangleF(34 * s, 10 * s, Width - 46 * s, Height - 26 * s);
        g.DrawString("last 60 s", small, muted, plot.Right - 50 * s, plot.Bottom + 1 * s);

        if (_samples.Length == 0)
        {
            g.DrawString("No heart rate yet", small, muted, plot.X, plot.Y + plot.Height / 2 - 7 * s);
            return;
        }

        int lo = _samples.Min(x => x.Bpm), hi = _samples.Max(x => x.Bpm);
        lo = (lo - 5) / 10 * 10;
        hi = (hi + 14) / 10 * 10;
        if (hi - lo < 20) hi = lo + 20;

        using var grid = new Pen(Theme.CardBorder) { DashStyle = DashStyle.Dot };
        foreach (var v in new[] { lo, (lo + hi) / 2, hi })
        {
            float y = plot.Bottom - (v - lo) / (float)(hi - lo) * plot.Height;
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            g.DrawString(v.ToString(), small, muted, 4 * s, y - 7 * s);
        }

        var end = DateTime.UtcNow;
        var pts = _samples
            .Select(x => new PointF(
                plot.Right - (float)((end - x.Utc).TotalSeconds / Span.TotalSeconds) * plot.Width,
                plot.Bottom - (x.Bpm - lo) / (float)(hi - lo) * plot.Height))
            .Where(p => p.X >= plot.Left - 1)
            .ToArray();
        if (pts.Length >= 2)
        {
            using var pen = new Pen(Theme.Heart, 2 * s) { LineJoin = LineJoin.Round };
            g.DrawLines(pen, pts);
        }
        else if (pts.Length == 1)
        {
            using var b = new SolidBrush(Theme.Heart);
            g.FillEllipse(b, pts[0].X - 3, pts[0].Y - 3, 6, 6);
        }
    }
}
