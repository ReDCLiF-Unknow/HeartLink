using System.Drawing.Drawing2D;
using HeartLink.Hub.Outputs;
using Microsoft.Win32;

namespace HeartLink.Hub.UI;

static class Theme
{
    public static readonly Color Background = Color.FromArgb(0x15, 0x15, 0x1B);
    public static readonly Color Card = Color.FromArgb(0x21, 0x21, 0x2A);
    public static readonly Color CardBorder = Color.FromArgb(0x30, 0x30, 0x3C);
    public static readonly Color Text = Color.FromArgb(0xEE, 0xEE, 0xF3);
    public static readonly Color Muted = Color.FromArgb(0x9C, 0x9C, 0xAB);
    public static readonly Color Heart = Color.FromArgb(0xFF, 0x4D, 0x6D);
    public static readonly Color Ok = Color.FromArgb(0x3D, 0xDC, 0x84);
    public static readonly Color Warn = Color.FromArgb(0xFF, 0xB0, 0x20);
    public static readonly Color Off = Color.FromArgb(0x60, 0x60, 0x6E);
    public static readonly Color Button = Color.FromArgb(0x2E, 0x2E, 0x3A);

    public static Color For(OutputHealth h) => h switch
    {
        OutputHealth.Ok => Ok,
        OutputHealth.Problem => Warn,
        OutputHealth.Off => Off,
        _ => Muted,
    };

    public static Font Font(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI", size, style, GraphicsUnit.Point);

    public static Button MakeButton(string text)
    {
        var b = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            BackColor = Button,
            ForeColor = Text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 2, 8, 2),
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
        };
        b.FlatAppearance.BorderColor = CardBorder;
        return b;
    }

    /// <summary>A heart shape fitted into the given rectangle.</summary>
    public static GraphicsPath HeartPath(RectangleF r)
    {
        var p = new GraphicsPath();
        float x = r.X, y = r.Y, w = r.Width, h = r.Height;
        p.StartFigure();
        p.AddBezier(x + w * 0.5f, y + h * 0.25f, x + w * 0.5f, y, x, y, x, y + h * 0.3f);
        p.AddBezier(x, y + h * 0.3f, x, y + h * 0.6f, x + w * 0.35f, y + h * 0.75f, x + w * 0.5f, y + h);
        p.AddBezier(x + w * 0.5f, y + h, x + w * 0.65f, y + h * 0.75f, x + w, y + h * 0.6f, x + w, y + h * 0.3f);
        p.AddBezier(x + w, y + h * 0.3f, x + w, y, x + w * 0.5f, y, x + w * 0.5f, y + h * 0.25f);
        p.CloseFigure();
        return p;
    }

    public static Icon HeartIcon(Color color, int size = 32)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = HeartPath(new RectangleF(size * 0.06f, size * 0.1f, size * 0.88f, size * 0.8f));
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
        }
        var h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return icon;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);
}

/// <summary>"Start with Windows" through the per-user Run key.</summary>
static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "HeartLink";

    public static void Set(bool enabled)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key, writable: true) ?? Registry.CurrentUser.CreateSubKey(Key);
            if (enabled) k.SetValue(Name, $"\"{Environment.ProcessPath}\" --minimized");
            else if (k.GetValue(Name) != null) k.DeleteValue(Name);
        }
        catch (Exception ex) { Log.Write($"Autostart: {ex.Message}"); }
    }
}
