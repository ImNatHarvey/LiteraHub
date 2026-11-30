using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Controls;

/// <summary>Theme-aware integer slider with mouse capture and keyboard navigation.</summary>
public sealed class ThemedSlider : Control
{
    private int _minimum, _maximum = 100, _value;
    private bool _dragging, _hover;
    public event EventHandler? ValueChanged;
    [DefaultValue(0)]
    public int Minimum
    {
        get => _minimum;
        set { _minimum = value; if (_maximum < value) _maximum = value; Value = _value; Invalidate(); }
    }
    [DefaultValue(100)]
    public int Maximum
    {
        get => _maximum;
        set { _maximum = Math.Max(_minimum, value); Value = _value; Invalidate(); }
    }
    [DefaultValue(0)]
    public int Value
    {
        get => _value;
        set
        {
            int next = Math.Clamp(value, Minimum, Maximum);
            if (next == _value) return;
            _value = next; Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    [DefaultValue(1)]
    public int SmallChange { get; set; } = 1;
    [DefaultValue(5)]
    public int LargeChange { get; set; } = 5;
    public ThemedSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
        Cursor = Cursors.Hand;
        Height = 40;
    }
    private int Px(int n) => Math.Max(1, (int)Math.Round(n * DeviceDpi / 96.0));
    private int Inset => Math.Min(Math.Max(0, Width / 2), Px(12));
    private int Travel => Math.Max(1, Width - 2 * Inset - 1);
    private void MoveTo(int x)
    {
        double fraction = Math.Clamp((x - Inset) / (double)Travel, 0, 1);
        Value = (int)Math.Round(Minimum + fraction * ((double)Maximum - Minimum));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 2 || Height < 2) return;
        var c = Theme.Colors;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int y = Height / 2, left = Inset, right = Math.Min(Width - 1, left + Travel);
        double fraction = Maximum == Minimum ? 0 : (Value - (double)Minimum) / (Maximum - (double)Minimum);
        int x = Math.Clamp(left + (int)Math.Round((right - left) * fraction), left, right);
        using var track = new Pen(c.Border, Px(5)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var fill = new Pen(Enabled ? c.Accent : c.TextMuted, Px(5)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(track, left, y, right, y);
        if (x > left) g.DrawLine(fill, left, y, x, y);
        int radius = Px(7);
        if (Enabled && (_hover || _dragging || Focused))
        {
            int halo = Px(10);
            using var glow = new SolidBrush(c.AccentSoft);
            g.FillEllipse(glow, x - halo, y - halo, halo * 2, halo * 2);
        }
        using var thumb = new SolidBrush(Enabled ? c.Accent : c.TextMuted);
        g.FillEllipse(thumb, x - radius, y - radius, radius * 2, radius * 2);
        if (Focused && ShowFocusCues)
        {
            using var focus = new Pen(c.Accent) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(focus, 1, 1, Math.Max(0, Width - 3), Math.Max(0, Height - 3));
        }
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Enabled || e.Button != MouseButtons.Left) return;
        Focus(); _dragging = true; Capture = true; MoveTo(e.X); Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    { base.OnMouseMove(e); if (_dragging && Enabled) MoveTo(e.X); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !_dragging) return;
        if (Enabled) MoveTo(e.X);
        _dragging = false; Capture = false; Invalidate();
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    { base.OnMouseCaptureChanged(e); if (!Capture) { _dragging = false; Invalidate(); } }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if (!Enabled) { _dragging = false; Capture = false; } Invalidate(); }
    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled || e.Modifiers != Keys.None) return;
        switch (e.KeyCode)
        {
            case Keys.Left: case Keys.Down: Value -= Math.Max(1, SmallChange); break;
            case Keys.Right: case Keys.Up: Value += Math.Max(1, SmallChange); break;
            case Keys.PageDown: Value -= Math.Max(1, LargeChange); break;
            case Keys.PageUp: Value += Math.Max(1, LargeChange); break;
            case Keys.Home: Value = Minimum; break;
            case Keys.End: Value = Maximum; break;
            default: return;
        }
        e.Handled = true; e.SuppressKeyPress = true;
    }
}
