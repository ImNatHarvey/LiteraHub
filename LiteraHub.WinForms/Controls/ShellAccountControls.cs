using System.ComponentModel;
using FontAwesome.Sharp;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Controls;

public sealed record HeaderNotice(string Text, Action Open, bool Unread = false);
public sealed record HeaderNoticeSnapshot(int Count, IReadOnlyList<HeaderNotice> Items);

// Shared by both shells. Badges count persisted unread notices.
public sealed class ShellAccountControls : UserControl
{
    private readonly IconButton _profile = Make(IconChar.UserCircle, "Account menu");
    private readonly IconButton _bell = Make(IconChar.Bell, "Notifications");
    private readonly ToolTip _tips = new();
    private readonly ContextMenuStrip _menu = new() { ShowImageMargin = false, ShowCheckMargin = false, AutoSize = true, Padding = new Padding(1, 8, 1, 8) };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15000 };
    private readonly Func<(string Username, string Role)> _identity;
    private readonly Func<Task<HeaderNoticeSnapshot>> _load;
    private readonly Action _openProfile, _logout;
    private readonly Action? _openNotices;
    private readonly Func<Task>? _markAll;
    private readonly string _noticeHeading;
    private bool _refreshAgain;
    private HeaderNoticeSnapshot? _snapshot;
    private bool _busy, _disposed;
    private int _menuWidth = 240;
    private const int MenuInset = 1;
    private const int MenuVerticalInset = 8;
    private const int RowLeft = 14;
    private const int RowRight = 18;
    private const int MenuIconSize = 22;
    private const int IconGap = 12;
    public ShellAccountControls(Func<(string Username, string Role)> identity, Action openProfile, Action logout,
        Func<Task<HeaderNoticeSnapshot>> load, Action? openNotices = null, Func<Task>? markAll = null, string noticeHeading = "Notifications")
    {
        _identity = identity; _openProfile = openProfile; _logout = logout; _load = load; _openNotices = openNotices; _markAll = markAll; _noticeHeading = noticeHeading;
        DoubleBuffered = true; Size = new Size(108, 40); Margin = Padding.Empty; Padding = Padding.Empty;
        _bell.Bounds = new Rectangle(0, 0, 48, 40); _profile.Bounds = new Rectangle(48, 0, 44, 40);
        Controls.AddRange(new Control[] { _profile, _bell });
        foreach (var button in new[] { _profile, _bell })
        {
            button.MouseEnter += (_, _) => { button.IconColor = Theme.Colors.Accent; button.IconSize = 24; };
            button.MouseLeave += (_, _) => { button.IconColor = Theme.Colors.TextMuted; button.IconSize = 22; };
        }
        _tips.SetToolTip(_profile, "Profile & Settings"); _tips.SetToolTip(_bell, "Notifications");
        _profile.Click += (_, _) => OpenProfileMenu();
        _bell.Click += async (_, _) => { await RefreshAsync(); if (!_disposed && !IsDisposed) OpenNoticeMenu(); };
        _bell.Paint += (_, e) => DrawBadge(e.Graphics);
        _timer.Tick += async (_, _) => await RefreshAsync();
        Theme.Changed += ThemeChanged; ApplyTheme();
    }
    private static IconButton Make(IconChar icon, string name) => new()
    {
        IconChar = icon,
        IconSize = 22,
        FlatStyle = FlatStyle.Flat,
        Cursor = Cursors.Hand,
        AccessibleName = name,
        Text = "",
        Margin = Padding.Empty,
        TabStop = true
    };
    public void Start() { if (_disposed) return; _timer.Start(); _ = RefreshAsync(); }
    public async Task RefreshAsync()
    {
        if (_disposed || FindForm()?.WindowState == FormWindowState.Minimized) return;
        if (_busy) { _refreshAgain = true; return; }
        _busy = true;
        try { var result = await _load(); if (!_disposed) _snapshot = result; }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); if (!_disposed) _snapshot = null; }
        finally
        {
            _busy = false;
            if (_refreshAgain && !_disposed) { _refreshAgain = false; _ = RefreshAsync(); }
            if (!_disposed) { _tips.SetToolTip(_bell, _snapshot is null ? "Notifications unavailable" : $"Notifications ({_snapshot.Count})"); _bell.Invalidate(); }
        }
    }
    private void DrawBadge(Graphics g)
    {
        if (_snapshot is not { Count: > 0 } snapshot) return;
        var c = Theme.Colors; var text = snapshot.Count > 99 ? "99+" : snapshot.Count.ToString();
        using var font = new Font(Font.FontFamily, 8f, FontStyle.Bold);
        int width = Math.Max(17, TextRenderer.MeasureText(text, font).Width + 2);
        var rect = new Rectangle(_bell.Width - width - 2, 1, width, 17);
        using var brush = new SolidBrush(c.Accent); g.FillEllipse(brush, rect);
        TextRenderer.DrawText(g, text, font, rect, c.OnAccent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
    private void ResetMenu()
    {
        _menu.Close(); foreach (ToolStripItem item in _menu.Items.Cast<ToolStripItem>().ToArray()) item.Dispose(); _menu.Items.Clear();
        _menu.MinimumSize = Size.Empty; _menu.AutoSize = true;
        _menu.Padding = new Padding(MenuInset, MenuVerticalInset, MenuInset, MenuVerticalInset);
        _menu.Font = Theme.Body; _menu.BackColor = Theme.Colors.Surface; _menu.ForeColor = Theme.Colors.Text; _menu.Renderer = new HeaderMenuRenderer();
    }
    private void Add(string text, Action? action = null, IconChar icon = IconChar.None, bool unread = false, bool noticeRow = false)
    {
        var c = Theme.Colors;
        var item = new ToolStripMenuItem(text.Replace("&", "&&"))
        {
            Enabled = action is not null,
            ForeColor = c.Text,
            Font = Theme.Body,
            AutoSize = false,
            Size = new Size(_menuWidth - MenuInset * 2, action is null ? 36 : 42),
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft,
            Tag = noticeRow ? (object)unread : null
        };
        if (icon != IconChar.None)
        {
            var image = icon.ToBitmap(IconFont.Auto, 22, unread ? c.Accent : c.TextMuted);
            item.Image = image;
            item.Disposed += (_, _) => image.Dispose();
        }
        if (action is not null) item.Click += (_, _) => action();
        _menu.Items.Add(item);
    }
    private void AddSeparator() => _menu.Items.Add(new ToolStripSeparator
    {
        AutoSize = false,
        Size = new Size(_menuWidth - MenuInset * 2, 9),
        Margin = Padding.Empty
    });
    private void ShowMenu(Control anchor)
    {
        // Measure the actual painted text, including bold headings and both insets.
        // Native menu measurement does not know about our custom text rectangle.
        int width = _menuWidth;
        foreach (ToolStripItem item in _menu.Items)
        {
            if (item is ToolStripSeparator) continue;
            using var bold = !item.Enabled || item.Tag is true ? new Font(item.Font, FontStyle.Bold) : null;
            int textWidth = TextRenderer.MeasureText((item.Text ?? string.Empty).Replace("&&", "&"),
                bold ?? item.Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
            int left = RowLeft + (item.Image is null ? 0 : MenuIconSize + IconGap);
            width = Math.Max(width, textWidth + left + RowRight + (item.Tag is true ? 14 : 0) + MenuInset * 2 + 4);
        }
        _menu.SuspendLayout();
        try
        {
            foreach (ToolStripItem item in _menu.Items)
                item.Width = width - MenuInset * 2;
            // Rows span the entire menu interior; text padding stays inside the renderer.
            // Explicit minimum prevents native autosizing from shrinking custom-painted rows.
            // Leave height automatic so every row remains visible without scroll arrows.
            _menu.MinimumSize = new Size(width, 0);
        }
        finally { _menu.ResumeLayout(true); }
        _menu.PerformLayout();
        _menu.Show(anchor, new Point(anchor.Width, anchor.Height), ToolStripDropDownDirection.BelowLeft);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Colors.Border);
        e.Graphics.DrawLine(pen, Width - 7, 8, Width - 7, Height - 8);
    }
    private void OpenProfileMenu()
    {
        _menuWidth = 220; ResetMenu(); var account = _identity(); Add(account.Username + " · " + account.Role, icon: IconChar.UserCircle); AddSeparator();
        Add("Profile & Settings", _openProfile, IconChar.UserCircle); Add("Log out", _logout, IconChar.SignOutAlt); ShowMenu(_profile);
    }
    private void OpenNoticeMenu()
    {
        _menuWidth = 240; ResetMenu(); Add(_noticeHeading, icon: IconChar.Bell); AddSeparator();
        if (_snapshot is null) Add("Notifications unavailable");
        else if (_snapshot.Items.Count == 0) Add("No new notifications");
        else foreach (var notice in _snapshot.Items) Add(notice.Text, notice.Open, notice.Unread ? IconChar.Bell : IconChar.CheckCircle, notice.Unread, true);
        if (_markAll is not null && _snapshot is { Count: > 0 }) { AddSeparator(); Add("Mark All as Read", () => _ = MarkAllAsync(), IconChar.CheckCircle); }
        if (_openNotices is not null) { AddSeparator(); Add("View All Notifications", _openNotices, IconChar.Bell); }
        ShowMenu(_bell);
    }
    private async Task MarkAllAsync()
    {
        if (_disposed || _markAll is null) return;
        try { await _markAll(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); if (!_disposed) LiteraHub.WinForms.Forms.ThemedMessageDialog.ShowAlert(FindForm(), "Notifications", "Unable to mark notifications as read."); }
        finally { if (!_disposed) await RefreshAsync(); }
    }
    private void ThemeChanged(object? sender, EventArgs e) { if (!_disposed) { _menu.Close(); ApplyTheme(); } }
    private void ApplyTheme()
    {
        var c = Theme.Colors; BackColor = c.SurfaceAlt;
        foreach (var button in new[] { _profile, _bell })
        {
            button.BackColor = c.SurfaceAlt; button.ForeColor = c.Text; button.IconColor = c.TextMuted; button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = c.SurfaceAlt; button.FlatAppearance.MouseDownBackColor = c.SurfaceAlt;
        }
        Invalidate(true);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed) { _disposed = true; _timer.Stop(); _timer.Dispose(); _menu.Dispose(); _tips.Dispose(); Theme.Changed -= ThemeChanged; }
        base.Dispose(disposing);
    }
    private sealed class HeaderMenuRenderer : ToolStripProfessionalRenderer
    {
        public HeaderMenuRenderer() : base(new HeaderMenuColors()) { RoundedEdges = false; }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(Theme.Colors.Surface);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var c = Theme.Colors;
            using var brush = new SolidBrush((e.Item.Selected && e.Item.Enabled) || e.Item.Tag is true ? c.AccentSoft : c.Surface);
            e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.Item.Size));
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Theme.Colors.Border);
            e.Graphics.DrawLine(pen, 12, e.Item.Height / 2, Math.Max(12, e.Item.Width - 12), e.Item.Height / 2);
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            // Match the filter popup: paint against the entire row, not the native text gutter.
            var c = Theme.Colors;
            var item = e.Item;
            int h = item.Height;
            if (item.Image is { } image)
                e.Graphics.DrawImage(image, new Rectangle(RowLeft, (h - MenuIconSize) / 2, MenuIconSize, MenuIconSize));
            int left = RowLeft + (item.Image is null ? 0 : MenuIconSize + IconGap);
            using var headingFont = !item.Enabled || item.Tag is true ? new Font(item.Font, FontStyle.Bold) : null;
            TextRenderer.DrawText(e.Graphics, (item.Text ?? string.Empty).Replace("&&", "&"), headingFont ?? item.Font,
                new Rectangle(left, 0, Math.Max(1, item.Width - left - RowRight - (item.Tag is true ? 14 : 0)), h), item.Tag is false ? c.TextMuted : c.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            if (item.Tag is true) { using var dot = new SolidBrush(c.Accent); e.Graphics.FillEllipse(dot, item.Width - RowRight - 7, (h - 7) / 2, 7, 7); }
        }
        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
        {
            // Icons are drawn alongside text above, using the same row center.
        }
    }
    private sealed class HeaderMenuColors : ProfessionalColorTable
    {
        public override Color ImageMarginGradientBegin => Theme.Colors.Surface;
        public override Color ImageMarginGradientMiddle => Theme.Colors.Surface;
        public override Color ImageMarginGradientEnd => Theme.Colors.Surface;
        public override Color ToolStripDropDownBackground => Theme.Colors.Surface;
        public override Color MenuBorder => Theme.Colors.Border;
        public override Color MenuItemBorder => Theme.Colors.Border;
        public override Color MenuItemSelected => Theme.Colors.AccentSoft;
        public override Color MenuItemSelectedGradientBegin => Theme.Colors.AccentSoft;
        public override Color MenuItemSelectedGradientEnd => Theme.Colors.AccentSoft;
        public override Color SeparatorDark => Theme.Colors.Border;
        public override Color SeparatorLight => Theme.Colors.Border;
    }
}
