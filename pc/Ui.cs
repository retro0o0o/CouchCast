using System.Drawing.Drawing2D;

namespace CouchCast;

/// <summary>Colours, icons and small self-drawn controls. No libraries: the icons come from a font that is part of Windows.</summary>
static class Look
{
    public static readonly Color Accent = Color.FromArgb(255, 159, 67), Hot = Color.FromArgb(255, 181, 107), Back = Color.FromArgb(20, 21, 26), Card = Color.FromArgb(31, 33, 41),
        Raised = Color.FromArgb(45, 48, 59), RaisedHot = Color.FromArgb(58, 62, 75), Line = Color.FromArgb(70, 74, 88), Dim = Color.FromArgb(160, 165, 178), Off = Color.FromArgb(98, 103, 116), Good = Color.FromArgb(92, 201, 128);
    public const string Play = "\uE768", Pause = "\uE769", Stop = "\uE71A", Rewind = "\uEB9E", Forward = "\uEB9D", Movie = "\uE8B2", Screen = "\uE7F4", Volume = "\uE767", Note = "\uE8D6", Subs = "\uE7F0", Down = "\uE70D";

    static readonly Dictionary<float, Font> icons = new();
    public static Font Icon(float px) { if (!icons.TryGetValue(px, out var f)) icons[px] = f = new Font("Segoe MDL2 Assets", px, GraphicsUnit.Pixel); return f; }
    public static readonly Font Small = new("Segoe UI", 9), Bold = new("Segoe UI Semibold", 11), Title = new("Segoe UI Semibold", 13);

    public static GraphicsPath Round(RectangleF r, float d)
    {
        d = Math.Min(d, Math.Min(r.Width, r.Height)); var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
    }
    public static void Fill(Graphics g, RectangleF r, float d, Color c) { using var p = Round(r, d); using var b = new SolidBrush(c); g.FillPath(b, p); }
    public static void Text(Graphics g, string s, Font f, Rectangle r, Color c, TextFormatFlags how = TextFormatFlags.HorizontalCenter) =>
        TextRenderer.DrawText(g, s, f, r, c, how | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    public static Label Label(string t, Font f, Color c, ContentAlignment a = ContentAlignment.MiddleLeft) => new() { Text = t, Font = f, ForeColor = c, AutoSize = false, Dock = DockStyle.Fill, TextAlign = a, AutoEllipsis = true, Margin = Padding.Empty, UseMnemonic = false };
}

/// <summary>A rounded panel.</summary>
sealed class CardPanel : Panel
{
    public bool Glow;
    public CardPanel() { DoubleBuffered = true; SetStyle(ControlStyles.ResizeRedraw, true); BackColor = Look.Card; Dock = DockStyle.Fill; Padding = new Padding(10); }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(Parent?.BackColor ?? Look.Back); g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2); Look.Fill(g, r, 24, BackColor);
        if (Glow) { using var p = Look.Round(r, 24); using var pen = new Pen(Look.Accent, 2); g.DrawPath(pen, p); }
    }
}

enum Shape { Normal, Tile, Round }

/// <summary>Every button in the app: plain, large tile with a description, or the round play button.</summary>
class Btn : Button
{
    public Shape Shape; public string Glyph = "", Sub = ""; public bool Active;
    /// <summary>Good news: drawn bright with a green dot, even when it can't be clicked.</summary>
    public bool Good;
    bool hot, down;
    public Btn(string text, string glyph = "", Shape shape = Shape.Normal)
    {
        Text = text; Glyph = glyph; Shape = shape; Dock = DockStyle.Fill; Margin = new Padding(4); Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    /// <summary>Changes the look and redraws only if something is different.</summary>
    public void Set(string text, string glyph, string sub = "", bool active = false)
    {
        if (Text == text && Glyph == glyph && Sub == sub && Active == active) return;
        Text = text; Glyph = glyph; Sub = sub; Active = active; Invalidate();
    }
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(Parent!.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = DeviceDpi / 96f; bool h = hot && Enabled && !down; int S(float v) => (int)(v * k);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        if (Shape == Shape.Round)
        {
            float d = Math.Min(Width, Height) - 2; r = new RectangleF((Width - d) / 2, (Height - d) / 2, d, d);
            Look.Fill(g, r, d, !Enabled ? Look.Raised : h ? Look.Hot : Look.Accent);
            Look.Text(g, Glyph, Look.Icon(S(22)), Rectangle.Round(r), Enabled ? Color.Black : Look.Off);
        }
        else if (Shape == Shape.Tile)
        {
            Look.Fill(g, r, S(24), h ? Look.Raised : Look.Card);
            if (Active) { using var p = Look.Round(r, S(24)); using var pen = new Pen(Look.Accent, 2); g.DrawPath(pen, p); }
            var c = new Rectangle(S(14), (Height - S(44)) / 2, S(44), S(44));
            bool lit = Enabled || Active;
            Look.Fill(g, c, S(22), lit ? h ? Look.Hot : Look.Accent : Look.Raised);
            Look.Text(g, Glyph, Look.Icon(S(20)), c, lit ? Color.Black : Look.Off);
            int x = c.Right + S(12), w = Width - x - S(8), m = Height / 2;
            Look.Text(g, Text, Look.Bold, new Rectangle(x, m - S(23), w, S(24)), lit ? Color.White : Look.Off, TextFormatFlags.Left);
            Look.Text(g, Sub, Look.Small, new Rectangle(x, m + S(2), w, S(18)), lit ? Look.Dim : Look.Off, TextFormatFlags.Left);
        }
        else
        {
            Look.Fill(g, r, S(20), h ? Look.RaisedHot : Look.Raised);
            var c = Enabled || Good ? Color.White : Look.Off;
            int gw = Glyph == "" ? 0 : S(22), tw = Text == "" ? 0 : TextRenderer.MeasureText(g, Text, Font, Size, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
            tw = Math.Min(tw, Width - gw - S(20)); int x = (Width - gw - tw) / 2;
            if (Good) { using var dot = new SolidBrush(Look.Good); float dd = 9 * k; g.FillEllipse(dot, x + 3 * k, (Height - dd) / 2, dd, dd); }
            else if (gw > 0) Look.Text(g, Glyph, Look.Icon(S(15)), new Rectangle(x, 0, S(16), Height), Enabled ? Look.Accent : Look.Off);
            Look.Text(g, Text, Font, new Rectangle(x + gw, 0, tw + 2, Height), c, TextFormatFlags.Left);
        }
        if (Focused && ShowFocusCues) { using var p = Look.Round(new RectangleF(1.5f, 1.5f, Width - 4, Height - 4), Shape == Shape.Round ? Height : S(20)); using var pen = new Pen(Color.White, 1.5f); g.DrawPath(pen, p); }
    }
}

/// <summary>A button that opens a list: used for the TV, the sound track and the subtitles.</summary>
sealed class Pick : Btn
{
    public readonly List<object> Items = new();
    int index = -1; readonly string caption; readonly ContextMenuStrip menu = new() { Renderer = new DarkMenu(), ShowImageMargin = false, ShowCheckMargin = true, Font = new Font("Segoe UI", 10), ForeColor = Color.White };
    public event Action? Picked;
    /// <summary>An optional last entry that does something instead of selecting an item.</summary>
    public string Extra = ""; public event Action? ExtraPicked;
    public bool DroppedDown => menu.Visible;
    public object? SelectedItem => index >= 0 && index < Items.Count ? Items[index] : null;
    public int GetIndex() => index;
    public void SetIndex(int i) { index = i; Refill(); }
    public Pick(string caption, string glyph) : base(caption, glyph) { this.caption = caption; AccessibleName = caption; }
    public void Refill() => Set(SelectedItem?.ToString() is { } s ? caption == "" ? s : caption + ": " + s : caption, Glyph);
    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e); menu.Items.Clear();
        for (int i = 0; i < Items.Count; i++)
        {
            int n = i; menu.Items.Add(new ToolStripMenuItem(Items[i].ToString()!.Replace("&", "&&"), null, (_, _) => { if (n != index) { SetIndex(n); Picked?.Invoke(); } }) { Checked = i == index, ForeColor = Color.White, Padding = new Padding(0, 4, 0, 4) });
        }
        if (Extra != "")
        {
            if (Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem(Extra, null, (_, _) => ExtraPicked?.Invoke()) { ForeColor = Color.White, Padding = new Padding(0, 4, 0, 4) });
        }
        menu.Show(this, new Point(0, Height + 2));
    }
    protected override void Dispose(bool d) { if (d) menu.Dispose(); base.Dispose(d); }

    sealed class DarkMenu() : ToolStripProfessionalRenderer(new Colors())
    {
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) => Look.Text(e.Graphics, "\uE73E", Look.Icon(13), e.ImageRectangle, Look.Accent);
        sealed class Colors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Look.Raised; public override Color ImageMarginGradientBegin => Look.Raised; public override Color ImageMarginGradientMiddle => Look.Raised; public override Color ImageMarginGradientEnd => Look.Raised;
            public override Color MenuItemSelected => Look.RaisedHot; public override Color MenuItemBorder => Look.RaisedHot; public override Color MenuBorder => Look.Line; public override Color SeparatorDark => Look.Line; public override Color SeparatorLight => Look.Raised;
        }
    }
}

/// <summary>An on/off switch with its text.</summary>
sealed class Switch : CheckBox
{
    public Switch(string t) { Text = t; Dock = DockStyle.Fill; Cursor = Cursors.Hand; Margin = Padding.Empty; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(Parent!.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias; float k = DeviceDpi / 96f, h = 20 * k, w = 38 * k, y = (Height - h) / 2;
        Look.Fill(g, new RectangleF(1, y, w, h), h, Checked ? Look.Accent : Look.Line);
        using var b = new SolidBrush(Checked ? Color.Black : Color.White); float d = h - 6 * k; g.FillEllipse(b, Checked ? 1 + w - d - 3 * k : 1 + 3 * k, y + 3 * k, d, d);
        Look.Text(g, Text, Look.Small, new Rectangle((int)(w + 12 * k), 0, Width - (int)(w + 12 * k), Height), Focused && ShowFocusCues ? Color.White : Look.Dim, TextFormatFlags.Left);
    }
}

/// <summary>A bar you can click or drag: used for the movie position and the volume.</summary>
sealed class Bar : Control
{
    double val; bool drag, hot;
    public event Action<double>? Picked;
    public bool Live;   // report while dragging, not only on release
    public Func<double, string>? Hint;   // text shown above the pointer
    int mouse = -1;
    public bool Dragging => drag;
    public Bar() { DoubleBuffered = true; SetStyle(ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false); Cursor = Cursors.Hand; Dock = DockStyle.Fill; Margin = Padding.Empty; }
    public void SetValue(double v) { v = Math.Clamp(v, 0, 1); if (drag || Math.Abs(v - val) * Width < 0.3) return; val = v; Invalidate(); }
    float R => 7 * DeviceDpi / 96f;
    double Of(int x) => Math.Clamp((x - R) / Math.Max(1, Width - 2 * R), 0, 1);
    void At(int x) { val = Of(x); Invalidate(); if (Live) Picked?.Invoke(val); }
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; mouse = -1; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button != MouseButtons.Left) return; drag = true; At(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { mouse = e.X; if (drag) At(e.X); else if (Hint != null) Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { if (drag) { drag = false; Picked?.Invoke(val); } }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; float k = DeviceDpi / 96f, t = (hot || drag ? 6 : 4) * k, w = Width - 2 * R, x = R + (float)(w * val), y = Hint != null ? Height - R - 2 * k : Height / 2f;
        Look.Fill(g, new RectangleF(R, y - t / 2, w, t), t, Look.Line);
        if (!Enabled) return;
        if (x - R > 1) Look.Fill(g, new RectangleF(R, y - t / 2, x - R, t), t, Look.Accent);
        float d = (hot || drag ? 14 : 10) * k; using var b = new SolidBrush(Color.White); g.FillEllipse(b, x - d / 2, y - d / 2, d, d);
        if (Hint != null && mouse >= 0) { int hw = (int)(60 * k); Look.Text(g, Hint(Of(mouse)), Look.Small, new Rectangle(Math.Clamp(mouse - hw / 2, 0, Math.Max(0, Width - hw)), 0, hw, (int)(16 * k)), Color.White); }
    }
}
