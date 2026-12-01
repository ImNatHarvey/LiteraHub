using LiteraHub.WinForms.Theming;
using LiteraHub.Core.Models;

namespace LiteraHub.WinForms.Controls;

/// <summary>Shared footer layout. Pages retain their own query, navigation and busy state.</summary>
public sealed class ThemedPaginationFooter : TableLayoutPanel
{
    public const int PreferredHeight = UiMetrics.PaginationHeight;
    public const int ControlHeight = UiMetrics.PaginationControlHeight;
    private const int WideControlsWidth = 300;
    private const int CompactControlsWidth = 266;
    private readonly ToolTip _tips = new();
    private Label? _count, _number, _rows;
    private Button? _previous, _next;
    private ThemedFilterDropdown? _size;
    private FlowLayoutPanel? _strip;
    private bool _compact;

    public ThemedPaginationFooter()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Theme.Changed += ThemeChanged;
    }

    public void Attach(Label count, Button previous, Button next, Label number,
        ThemedFilterDropdown size, Label rows, FlowLayoutPanel? strip = null)
    {
        if (_strip is not null) throw new InvalidOperationException("Footer is already configured.");
        _count = count; _previous = previous; _next = next; _number = number; _size = size; _rows = rows;
        _strip = strip ?? new FlowLayoutPanel();
        SuspendLayout();
        _strip.SuspendLayout();
        try
        {
            ColumnCount = 2; RowCount = 1;
            ColumnStyles.Clear(); RowStyles.Clear();
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, WideControlsWidth));
            RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Padding = new Padding(0, Space.M, 0, 0);
            count.Dock = DockStyle.Fill; count.Margin = Padding.Empty; count.Padding = Padding.Empty;
            count.AutoSize = false; count.AutoEllipsis = true; count.TextAlign = ContentAlignment.MiddleLeft;
            count.UseMnemonic = false;
            _strip.Dock = DockStyle.Fill; _strip.Margin = Padding.Empty; _strip.Padding = Padding.Empty;
            _strip.FlowDirection = FlowDirection.RightToLeft; _strip.WrapContents = false;
            previous.Size = next.Size = new Size(36, ControlHeight);
            number.AutoSize = rows.AutoSize = false;
            number.Size = new Size(64, ControlHeight); rows.Size = new Size(42, ControlHeight);
            number.TextAlign = rows.TextAlign = ContentAlignment.MiddleCenter;
            rows.Text = "Rows:"; size.Size = new Size(68, ControlHeight);
            size.TabIndex = 0; previous.TabIndex = 1; next.TabIndex = 2;
            previous.AccessibleName = "Previous page"; next.AccessibleName = "Next page";
            size.AccessibleName = "Rows per page"; number.AccessibleName = "Current page";
            _tips.SetToolTip(previous, "Previous page"); _tips.SetToolTip(next, "Next page");
            _tips.SetToolTip(size, "Rows per page");
            foreach (Control item in new Control[] { next, number, previous, size, rows })
            {
                item.Margin = new Padding(Space.XS, Space.S, 0, 0);
                _strip.Controls.Add(item);
            }
            Controls.Add(count, 0, 0); Controls.Add(_strip, 1, 0);
            ApplyFooterTheme();
        }
        finally { _strip.ResumeLayout(true); ResumeLayout(true); }
    }

    public static ThemedPaginationFooter Create(Label count, Button previous, Button next,
        Label number, ThemedFilterDropdown size, Label? rows = null)
    {
        var footer = new ThemedPaginationFooter();
        footer.Attach(count, previous, next, number, size, rows ?? new Label());
        return footer;
    }

    public void SetCompact(bool compact)
    {
        if (_strip is null) return;
        _compact = compact;
        float width = compact ? CompactControlsWidth : WideControlsWidth;
        if (ColumnStyles[1].Width != width) ColumnStyles[1].Width = width;
        if (_count is not null) _count.Font = compact ? Theme.Caption : Theme.Body;
    }

    public static string CountText(long total, int page, int pageSize) =>
        PaginationRange.Calculate(total, page, pageSize).DisplayText;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e); ApplyFooterTheme();
    }

    private void ThemeChanged(object? sender, EventArgs e)
    {
        if (IsHandleCreated && !IsDisposed && !Disposing) ApplyFooterTheme();
    }

    private void ApplyFooterTheme()
    {
        if (_strip is null || _count is null || _number is null || _rows is null || _previous is null || _next is null || _size is null) return;
        var c = Theme.Colors;
        BackColor = _strip.BackColor = _count.BackColor = _number.BackColor = _rows.BackColor = c.Background;
        _count.ForeColor = _rows.ForeColor = c.TextMuted; _number.ForeColor = c.Text;
        _count.Font = _compact ? Theme.Caption : Theme.Body; _number.Font = Theme.Body; _rows.Font = Theme.Caption;
        foreach (var button in new[] { _previous, _next })
        {
            button.Font = Theme.BodyStrong; button.Cursor = Cursors.Hand;
            SemanticActionStyle.Apply(button, SemanticAction.Neutral);
        }
        _size.ApplyTheme();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= ThemeChanged; _tips.Dispose(); }
        base.Dispose(disposing);
    }
}
