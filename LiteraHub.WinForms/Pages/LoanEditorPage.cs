using System.ComponentModel;
using FontAwesome.Sharp;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class LoanEditorPage : ThemedUserControl
{
    private readonly DetailsPageHeader _header = new();
    private readonly DetailsActionFooter _footer = new() { UseStudentSizing = true };
    private readonly Button _cancel = new CenteredIconButton { TextOnly = true, Text = "Cancel" }, _action = new CenteredIconButton { TextOnly = true }, _unused1 = new() { Visible = false }, _unused2 = new() { Visible = false };
    private readonly ScrollHost _scroll = new() { Dock = DockStyle.Fill };
    private readonly Panel _body = new();
    private readonly List<(ThemedSectionCard Card, Control Content, int Height)> _cards = new();
    private Func<Task>? _actionHandler;
    private bool _arranging;
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<Func<Task>, Task>? Execute { get; set; }
    public event EventHandler? BackRequested;
    public LoanEditorPage(string title, string subtitle)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(16) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 98)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        _header.HeadingText = title; _header.SubtitleText = subtitle;
        layout.Controls.Add(_header, 0, 0); layout.Controls.Add(_scroll, 0, 1); layout.Controls.Add(_footer, 0, 2); Controls.Add(layout);
        _scroll.SetContent(_body); _body.Resize += (_, _) => Arrange(); _scroll.Resize += (_, _) => Arrange();
        _footer.Controls.AddRange(new Control[] { _cancel, _unused1, _unused2, _action }); _action.Visible = false;
        _footer.Configure(_unused1, _unused2, _action, _cancel, () => true);
        _header.BackRequested += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        _cancel.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        _action.Click += async (_, _) => { if (_actionHandler is not null && Execute is not null) await Execute(_actionHandler); };
        ApplyTheme();
    }
    public void SetAction(string text, Func<Task> action) { _action.Text = text; _actionHandler = action; _action.Visible = true; _footer.ArrangeActions(); ApplyTheme(); }
    public void SetBusy(bool busy) { _header.BackEnabled = !busy; _action.Enabled = _cancel.Enabled = !busy; _body.Enabled = !busy; }
    public void AddCard(string heading, IconChar icon, IEnumerable<(string Label, string Value)> fields)
    {
        var panel = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.None, Margin = Padding.Empty };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); int row = 0;
        foreach (var field in fields)
        {
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25)); panel.Controls.Add(new Label { Text = field.Label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row++);
            int height = field.Label.Contains("Remarks") ? 70 : 40;
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height + 6));
            var value = new Label { Text = field.Value, Dock = DockStyle.Fill, Padding = new Padding(12, 7, 12, 7), Margin = new Padding(0, 0, 0, 6), AutoEllipsis = true, Tag = "value" };
            value.Paint += (_, e) => { using var pen = new Pen(Theme.Colors.Border); e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, value.Width - 1), Math.Max(0, value.Height - 1)); };
            panel.Controls.Add(value, 0, row++);
        }
        AddSection(heading, icon, panel, panel.RowStyles.Cast<RowStyle>().Sum(s => (int)s.Height));
    }
    public LoanPicker AddPicker(string heading, IconChar icon, IEnumerable<(int Id, string Text)> options)
    {
        var picker = new LoanPicker(options); AddSection(heading, icon, picker, 175); return picker;
    }
    public ThemedTextField AddRemarks()
    {
        var input = new ThemedTextField { Multiline = true, MaxLength = 500 };
        AddSection("Remarks (Optional)", IconChar.Book, input, 80); return input;
    }
    private void AddSection(string heading, IconChar icon, Control content, int height)
    {
        var card = new ThemedSectionCard(new Label { Text = heading }, icon); card.AddFields(content); _cards.Add((card, content, height)); _body.Controls.Add(card); Arrange(); ApplyTheme();
    }
    private void Arrange()
    {
        if (_arranging || IsDisposed) return; _arranging = true;
        try
        {
            int width = Math.Max(1, _body.ClientSize.Width); int cols = width >= 700 ? 2 : 1; int gap = 12; int cardWidth = Math.Max(1, (width - (cols - 1) * gap) / cols);
            int y = 0;
            for (int i = 0; i < _cards.Count; i += cols)
            {
                int rowHeight = 0;
                for (int j = 0; j < cols && i + j < _cards.Count; j++)
                {
                    var item = _cards[i + j]; int h = item.Height + 64; item.Card.SetBounds(j * (cardWidth + gap), y, cardWidth, h); int top = item.Card.ArrangeHeading(cardWidth, 16); item.Content.SetBounds(16, top, Math.Max(1, cardWidth - 32), item.Height); rowHeight = Math.Max(rowHeight, h);
                }
                y += rowHeight + gap;
            }
            _body.Height = Math.Max(1, y);
            _scroll.RefreshMetrics();
        }
        finally { _arranging = false; }
    }
    protected override void ApplyTheme()
    {
        base.ApplyTheme(); var c = Theme.Colors; _body.BackColor = c.Background; _header.ApplyTheme();
        _cancel.Font = _action.Font = Theme.BodyStrong; SemanticActionStyle.Apply(_cancel, SemanticAction.Cancel); SemanticActionStyle.Apply(_action, SemanticAction.Accent);
        foreach (var item in _cards) Style(item.Content);
        void Style(Control control)
        {
            if (control is ThemedUserControl) return;
            control.ForeColor = c.Text; control.BackColor = control is TextBox || Equals(control.Tag, "value") ? c.SurfaceAlt : c.Surface; control.Font = Equals(control.Tag, "value") ? Theme.BodyStrong : Theme.Body;
            foreach (Control child in control.Controls) Style(child);
        }
    }
}

internal sealed class LoanPicker : ThemedUserControl
{
    private sealed record Choice(int Id, string Text) { public override string ToString() => Text; }
    private readonly Choice[] _all;
    private readonly ThemedSearchBox _search = new() { Dock = DockStyle.Top, Height = 40, Placeholder = "Search and select..." };
    private readonly ThemedDataGridView _options = new() { Dock = DockStyle.Fill, ColumnHeadersVisible = false, Margin = Padding.Empty };
    public int? SelectedId => _options.GetSelectedItem<Choice>()?.Id;
    public LoanPicker(IEnumerable<(int Id, string Text)> options)
    {
        _all = options.Select(x => new Choice(x.Id, x.Text)).OrderBy(x => x.Text).ToArray(); _options.Columns.Add(new DataGridViewTextBoxColumn { Name = "Choice", DataPropertyName = "Text", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill }); Controls.Add(_options); Controls.Add(_search); _search.TextChanged += (_, _) => RefreshOptions(); RefreshOptions(); ApplyTheme();
    }
    private void RefreshOptions()
    {
        _options.DataSource = _all.Where(x => x.Text.Contains(_search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        _options.ClearRowSelection();
    }
    protected override void ApplyTheme() { base.ApplyTheme(); _options.ApplyTheme(); }
}
