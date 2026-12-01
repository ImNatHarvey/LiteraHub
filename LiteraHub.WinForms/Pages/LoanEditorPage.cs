using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using FontAwesome.Sharp;
using LiteraHub.Core.Models;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class LoanEditorPage : ThemedUserControl
{
    private readonly DetailsPageHeader _header = new();
    private readonly DetailsActionFooter _footer = new() { UseStudentSizing = true };
    private readonly Button _cancel = new CenteredIconButton { TextOnly = true, Text = "Cancel" }, _action = new CenteredIconButton { TextOnly = true }, _unused1 = new() { Visible = false }, _unused2 = new() { Visible = false };
    private readonly ScrollHost _scroll = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _body = new() { Height = 1, Margin = Padding.Empty };
    private readonly List<(ThemedSectionCard Card, Control Content, int Height, string Heading)> _cards = new();
    private Func<Task>? _actionHandler;
    private bool _arranging, _busy;
    private Func<bool>? _canSubmit;
    private readonly bool _isBorrow;
    private readonly bool _isDetails;
    private readonly bool _isCopyDetails;
    private readonly bool _isCopyInspection;
    private readonly bool _isReturn;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<Func<Task>, Task>? Execute { get; set; }

    public event EventHandler? BackRequested;

    public LoanEditorPage(string title, string subtitle)
    {
        _isBorrow = title is "Borrow Book" or "Select Physical Copy";
        _isDetails = title.EndsWith("Details", StringComparison.Ordinal);
        _isCopyDetails = title == "Copy Details";
        _isCopyInspection = title is "Inspect Copy" or "Add Copy";
        _isReturn = title == "Return Book";

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(16) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 98));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        _header.HeadingText = title;
        _header.SubtitleText = subtitle;
        layout.Controls.Add(_header, 0, 0);
        layout.Controls.Add(_scroll, 0, 1);
        layout.Controls.Add(_footer, 0, 2);
        Controls.Add(layout);

        _scroll.SetContent(_body);
        _body.Resize += (_, _) => Arrange();
        _scroll.Resize += (_, _) => Arrange();
        _footer.Controls.AddRange(new Control[] { _cancel, _unused1, _unused2, _action });
        _action.Visible = false;
        _footer.Configure(_unused1, _unused2, _action, _cancel, () => true);
        _header.BackRequested += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        _cancel.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        _action.Click += async (_, _) => { if (_actionHandler is not null && Execute is not null) await Execute(_actionHandler); };

        if (_isDetails)
            _cancel.Text = "Back";

        ApplyTheme();
    }

    public void SetAction(string text, Func<Task> action)
    {
        if (_action is CenteredIconButton icon)
        {
            icon.TextOnly = false;
            icon.IconChar = IconChar.Book;
            icon.IconSize = 16;
        }
        _action.Text = text;
        _actionHandler = action;
        _action.Visible = true;
        _footer.ArrangeActions();
        ApplyTheme();
    }

    public void SetBusy(bool busy)
    {
        _busy = busy;
        _header.BackEnabled = !busy;
        _cancel.Enabled = !busy;
        _body.Enabled = !busy;
        UpdateAction();
    }

    private void UpdateAction() => _action.Enabled = !_busy && (_canSubmit?.Invoke() ?? true);

    public void RequireSelection(Func<bool> canSubmit, params LoanPicker[] pickers)
    {
        _canSubmit = canSubmit;
        foreach (var picker in pickers)
            picker.ChoiceChanged += (_, _) => UpdateAction();
        UpdateAction();
    }

    public ThemedTextField AddLoanSummary(LoanPicker student, LoanPicker book)
    {
        var panel = new TableLayoutPanel { ColumnCount = 1, RowCount = 5, Margin = Padding.Empty };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 24, 60, 24, 60 })
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var selectedStudent = new Label { Dock = DockStyle.Fill, Tag = "value", Padding = new Padding(8), AutoEllipsis = true };
        var selectedBook = new Label { Dock = DockStyle.Fill, Tag = "value", Padding = new Padding(8), AutoEllipsis = true };
        panel.Controls.Add(new Label { Text = "Selected Student", Dock = DockStyle.Fill }, 0, 0);
        panel.Controls.Add(selectedStudent, 0, 1);
        panel.Controls.Add(new Label { Text = "Selected Book", Dock = DockStyle.Fill }, 0, 2);
        panel.Controls.Add(selectedBook, 0, 3);
        var remarksPanel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var input = new ThemedTextField { Multiline = true, MaxLength = 500, Dock = DockStyle.Fill };
        remarksPanel.Controls.Add(input);
        remarksPanel.Controls.Add(new Label { Text = "Remarks (Optional)", Dock = DockStyle.Top, Height = 26 });
        panel.Controls.Add(remarksPanel, 0, 4);

        void UpdateSummary()
        {
            selectedStudent.Text = student.SelectedText ?? "Not selected";
            selectedBook.Text = book.SelectedText ?? "Not selected";
        }
        student.ChoiceChanged += (_, _) => UpdateSummary();
        book.ChoiceChanged += (_, _) => UpdateSummary();
        UpdateSummary();
        AddSection("Loan Information", IconChar.Book, panel, 270);
        return input;
    }

    public void AddCard(string heading, IconChar icon, IEnumerable<(string Label, string Value)> fields, Action? copyIdAction = null)
    {
        var panel = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.None, Margin = Padding.Empty };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        int row = 0;
        foreach (var field in fields)
        {
            int labelHeight = (_isDetails || _isCopyDetails) ? 21 : 25;
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, labelHeight));
            panel.Controls.Add(new Label { Text = field.Label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row++);

            int height = _isCopyDetails
                ? (field.Label == "Recorded Defects" ? 46 : 40)
                : field.Label.Contains("Remarks") || field.Label.Contains("Description") || field.Label.Contains("History")
                    ? (_isDetails ? 58 : 70)
                    : (_isDetails ? 34 : 40);
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height + 6));

            if (field.Label.Contains("Remarks") || field.Label.Contains("Defects") || field.Label.Contains("Description"))
            {
                var notes = new ThemedTextField { Text = field.Value, ReadOnly = true, Multiline = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
                panel.Controls.Add(notes, 0, row++);
            }
            else
            {
                var value = new Label
                {
                    Text = field.Value,
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(12, 3, 12, 3),
                    Margin = new Padding(0, 0, 0, 6),
                    AutoEllipsis = true,
                    UseMnemonic = false,
                    TabStop = false,
                    Tag = "value"
                };
                value.Paint += (_, e) => { using var pen = new Pen(Theme.Colors.Border); e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, value.Width - 1), Math.Max(0, value.Height - 1)); };
                if (_isCopyDetails && field.Label == "Copy ID" && copyIdAction is not null)
                {
                    var idRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
                    idRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    idRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
                    idRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                    value.Margin = new Padding(0, 0, 6, 6);
                    var copyButton = new CenteredIconButton { Text = "Copy ID", AccessibleName = "Copy physical Copy ID", TextOnly = false, IconChar = IconChar.Copy, IconSize = 16, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
                    SemanticActionStyle.Apply(copyButton, SemanticAction.Neutral);
                    copyButton.Click += (_, _) => copyIdAction();
                    idRow.Controls.Add(value, 0, 0);
                    idRow.Controls.Add(copyButton, 1, 0);
                    panel.Controls.Add(idRow, 0, row++);
                }
                else panel.Controls.Add(value, 0, row++);
            }
        }

        panel.RowCount = row;
        AddSection(heading, icon, panel, panel.RowStyles.Cast<RowStyle>().Sum(s => (int)s.Height));
    }

    public LoanPicker AddPicker(string heading, IconChar icon, IEnumerable<(int Id, string Text)> options, bool showSearch = true)
    {
        var items = options.ToArray();
        var picker = new LoanPicker(items, showSearch);
        AddSection(heading, icon, picker, showSearch ? 175 : Math.Max(120, items.Length * 42 + 8));
        return picker;
    }

    public LoanPicker AddPicker(string heading, IconChar icon, IEnumerable<(int Id, string Title, string Subtitle, int? Available)> options, bool showSearch = true)
    {
        var picker = new LoanPicker(options, showSearch);
        AddSection(heading, icon, picker, showSearch ? 175 : 126);
        return picker;
    }

    public CheckBox AddCopyVerification(LoanPicker picker, IReadOnlyList<PhysicalBookCopy> copies)
    {
        var panel = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
        var info = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = "Select the exact physical Copy ID to continue." };
        var notes = new ThemedTextField { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        var verify = new CheckBox { Dock = DockStyle.Fill, AutoSize = false, Text = "I verified the physical Copy ID and disclosed the recorded condition and defects to the student.", Enabled = false };
        panel.Controls.Add(info, 0, 0);
        panel.Controls.Add(new Label { Text = "Recorded Defects", Dock = DockStyle.Fill }, 0, 1);
        panel.Controls.Add(notes, 0, 2);
        panel.Controls.Add(verify, 0, 3);

        void UpdateCopy()
        {
            var selected = copies.FirstOrDefault(c => c.CopyId == picker.SelectedId);
            verify.Checked = false;
            verify.Enabled = selected is not null;
            info.Text = selected is null ? "Select the exact physical Copy ID to continue." : selected.CopyNumber + " · " + selected.Condition + " · " + selected.Eligibility + (selected.IsProvisional ? "\nLegacy provisional record — verify the actual copy before issuing." : "");
            notes.Text = selected?.DefectNotes ?? "No defects recorded. Inspect the actual copy.";
            verify.Text = selected?.Eligibility == "Conditional"
                ? "I disclosed the defects, confirmed this copy is safe to lend, and the student agrees to borrow it."
                : "I verified the physical Copy ID and disclosed the recorded condition and defects to the student.";
            UpdateAction();
        }
        picker.ChoiceChanged += (_, _) => UpdateCopy();
        verify.CheckedChanged += (_, _) => UpdateAction();
        AddSection("Condition & Acknowledgment", IconChar.CheckCircle, panel, 300);
        UpdateCopy();
        return verify;
    }

    public (ThemedTextField Remarks, ThemedTextField Defects) AddReturnNotes()
    {
        var panel = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var remarks = new ThemedTextField { Multiline = true, MaxLength = 500, Dock = DockStyle.Fill };
        var defects = new ThemedTextField { Multiline = true, MaxLength = 500, Dock = DockStyle.Fill };
        panel.Controls.Add(new Label { Text = "Return Remarks (Optional)", Dock = DockStyle.Fill }, 0, 0);
        panel.Controls.Add(remarks, 0, 1);
        panel.Controls.Add(new Label { Text = "Observed Defects (Optional)", Dock = DockStyle.Fill }, 0, 2);
        panel.Controls.Add(defects, 0, 3);
        AddSection("Return Information", IconChar.Book, panel, 245);
        return (remarks, defects);
    }

    public ThemedTextField AddRemarks()
    {
        var input = new ThemedTextField { Multiline = true, MaxLength = 500 };
        AddSection("Remarks (Optional)", IconChar.Book, input, 80);
        return input;
    }

    internal void AddSection(string heading, IconChar icon, Control content, int height)
    {
        content.Dock = DockStyle.None;
        content.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        var card = new ThemedSectionCard(new Label { Text = heading, UseMnemonic = false }, icon);
        card.AddFields(content);
        _cards.Add((card, content, height, heading));
        _body.Controls.Add(card);
        Arrange();
        ApplyTheme();
    }

    private void Arrange()
    {
        if (_arranging || IsDisposed) return;
        _arranging = true;
        try
        {
            for (int pass = 0; pass < 3; pass++)
            {
                int width = Math.Max(1, _body.ClientSize.Width);
                bool preferThree = _isBorrow || (_isDetails && !_isCopyDetails) || _isReturn;
                var metrics = new ResponsiveSectionLayout(width);
                int cols = preferThree ? Math.Min(metrics.Columns, Math.Max(1, _cards.Count)) : width >= 620 ? 2 : 1;
                int gap = metrics.Gap;
                int cardWidth = Math.Max(1, (width - (cols - 1) * gap) / cols);
                int viewport = Math.Max(0, _scroll.ClientSize.Height);
                int y = 0;

                bool useStackedLastCard = cols == 3 && _cards.Count == 4
                    && _cards[2].Heading == "Choose Action" && _cards[3].Heading == "Remarks (Optional)";
                if (useStackedLastCard)
                {
                    int colHeight = Math.Max(viewport - 2, Math.Max(_cards[0].Height + 64, Math.Max(_cards[1].Height + 64, (_cards[2].Height + 64) + (_cards[3].Height + 64) + gap)));
                    int thirdWidth = Math.Max(1, width - 2 * (cardWidth + gap));
                    int stackBottomHeight = Math.Max(_cards[3].Height + 64, (colHeight - gap) / 2);
                    stackBottomHeight = Math.Min(stackBottomHeight, colHeight - gap - (_cards[2].Height + 64));
                    int stackTopHeight = colHeight - gap - stackBottomHeight;
                    if (stackTopHeight + gap + stackBottomHeight > colHeight)
                        colHeight = stackTopHeight + gap + stackBottomHeight;

                    LayoutCard(_cards[0], 0, y, cardWidth, colHeight, metrics, false);
                    LayoutCard(_cards[1], cardWidth + gap, y, cardWidth, colHeight, metrics, false);
                    LayoutCard(_cards[2], (cardWidth + gap) * 2, y, thirdWidth, stackTopHeight, metrics, true);
                    LayoutCard(_cards[3], (cardWidth + gap) * 2, y + stackTopHeight + gap, thirdWidth, stackBottomHeight, metrics, true);
                    y += colHeight + gap;
                }
                else
                {
                    for (int i = 0; i < _cards.Count; i += cols)
                    {
                        var row = _cards.Skip(i).Take(cols).ToArray();
                        int rowHeight = row.Max(item => item.Height + 64);
                        if (preferThree && _cards.Count <= cols)
                            rowHeight = Math.Max(rowHeight, viewport - 2);
                        else if ((_isCopyDetails || _isCopyInspection) && cols == 2)
                            rowHeight = Math.Max(rowHeight, viewport);
                        else if (_isBorrow && cols == 2 && i == 0)
                            rowHeight = Math.Max(rowHeight, viewport - 180);

                        for (int j = 0; j < row.Length; j++)
                        {
                            var item = row[j];
                            int w = j == row.Length - 1 && row.Length == cols ? width - j * (cardWidth + gap) : cardWidth;
                            int left = j * (cardWidth + gap);
                            if (_isCopyDetails && cols == 2 && row.Length == 2)
                            {
                                int infoWidth = (width - gap) * 40 / 100;
                                left = j == 0 ? 0 : infoWidth + gap;
                                w = j == 0 ? infoWidth : width - left;
                            }
                            if (preferThree && cols == 2 && row.Length == 1)
                                w = width;
                            LayoutCard(item, left, y, w, rowHeight, metrics, false);
                        }
                        y += rowHeight + gap;
                    }
                }

                _body.Height = Math.Max(1, y - gap);
                _scroll.RefreshMetrics();
                if (_body.ClientSize.Width == width)
                    break;
            }
        }
        finally { _arranging = false; }
    }

    private void LayoutCard((ThemedSectionCard Card, Control Content, int Height, string Heading) item, int left, int top, int width, int height, ResponsiveSectionLayout metrics, bool stretchContent)
    {
        item.Card.SetBounds(left, top, width, height);
        int contentTop = item.Card.ArrangeHeading(width, metrics.Padding);
        bool expandContent = stretchContent || item.Content is LoanPicker or ThemedDataGridView or ThemedTextField
            || (_isReturn && item.Heading == "Return Information")
            || (_isBorrow && item.Heading == "Loan Information" && item.Content is TableLayoutPanel && item.Height == 270)
            || _isCopyInspection;
        if (_isCopyDetails && item.Heading == "Copy History")
            expandContent = true;
        item.Content.SetBounds(metrics.Padding, contentTop, Math.Max(1, width - 2 * metrics.Padding), expandContent ? Math.Max(item.Height, height - contentTop - 16) : item.Height);
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme();
        var c = Theme.Colors;
        _body.BackColor = c.Background;
        _header.ApplyTheme();
        _cancel.Font = _action.Font = Theme.BodyStrong;
        SemanticActionStyle.Apply(_cancel, _isDetails ? SemanticAction.Neutral : SemanticAction.Cancel);
        SemanticActionStyle.Apply(_action, SemanticAction.Accent);
        foreach (var item in _cards)
            Style(item.Content);

        void Style(Control control)
        {
            if (control is ThemedUserControl) return;
            if (control is CenteredIconButton button)
            {
                button.Font = Theme.BodyStrong;
                SemanticActionStyle.Apply(button, SemanticAction.Neutral);
                return;
            }
            control.ForeColor = c.Text;
            control.BackColor = control is TextBox || Equals(control.Tag, "value") ? c.SurfaceAlt : c.Surface;
            control.Font = Equals(control.Tag, "value") ? Theme.BodyStrong : Theme.Body;
            foreach (Control child in control.Controls)
                Style(child);
        }
    }
}

internal sealed class LoanPicker : ThemedUserControl
{
    private sealed record Choice(int Id, string Title, string Subtitle, int? Available)
    {
        public string Text => Title + (string.IsNullOrEmpty(Subtitle) ? "" : " · " + Subtitle) + (Available is int count ? $" · {count} available" : "");
        public override string ToString() => Text;
    }

    private readonly bool _twoLines;
    private readonly bool _showSearch;
    private readonly Choice[] _all;
    private readonly ThemedSearchBox _search = new() { Dock = DockStyle.Top, Height = 40, Placeholder = "Search and select..." };
    private readonly Panel _results = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly CatalogEmptyState _empty = new();
    private readonly ThemedDataGridView _options = new() { Dock = DockStyle.Fill, ColumnHeadersVisible = false, Margin = Padding.Empty };
    private Choice? _selected;

    public int? SelectedId => _selected?.Id;
    public string? SelectedText => _selected?.Text;
    public event EventHandler? ChoiceChanged;

    public LoanPicker(IEnumerable<(int Id, string Text)> options, bool showSearch = true)
        : this(options.Select(x => (x.Id, x.Text, string.Empty, (int?)null)), false, showSearch) { }

    public LoanPicker(IEnumerable<(int Id, string Title, string Subtitle, int? Available)> options, bool showSearch = true)
        : this(options, true, showSearch) { }

    private LoanPicker(IEnumerable<(int Id, string Title, string Subtitle, int? Available)> options, bool twoLines, bool showSearch)
    {
        _twoLines = twoLines;
        _showSearch = showSearch;
        _options.RowTemplate.Height = twoLines ? 62 : 42;
        if (!showSearch) _options.ScrollBars = ScrollBars.None;
        _all = options.Select(x => new Choice(x.Id, x.Title, x.Subtitle, x.Available)).OrderBy(x => x.Title).ToArray();
        _options.Columns.Add(new DataGridViewTextBoxColumn { Name = "Choice", DataPropertyName = "Text", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        _results.Controls.Add(_options); _results.Controls.Add(_empty); _empty.Visible = false;
        Controls.Add(_results);
        _empty.ActionRequested += (_, _) => { if (_showSearch) _search.Text = string.Empty; };
        if (_showSearch)
        {
            Controls.Add(_search);
            _search.TextChanged += (_, _) => RefreshOptions();
        }
        _options.ReadOnlyDisplayMode = false;
        _options.DataBindingComplete += (_, _) => { _options.ClearRowSelection(); _options.Invalidate(); };
        _options.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            var hit = _options.HitTest(e.X, e.Y);
            if (hit.Type == DataGridViewHitTestType.Cell && hit.RowIndex >= 0 && _options.Rows[hit.RowIndex].DataBoundItem is Choice choice)
                SelectChoice(choice);
        };
        _options.CellPainting += PaintChoice;
        _options.KeyDown += (_, e) =>
        {
            if ((e.KeyCode is Keys.Enter or Keys.Space) && _options.CurrentRow?.DataBoundItem is Choice choice)
            {
                SelectChoice(choice);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        };
        RefreshOptions();
        ApplyTheme();
    }

    public void SelectId(int id)
    {
        var choice = _all.FirstOrDefault(x => x.Id == id);
        if (choice is not null) SelectChoice(choice);
    }

    private void SelectChoice(Choice choice)
    {
        _selected = choice;
        _options.Invalidate();
        ChoiceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PaintChoice(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.Graphics is not Graphics g || _options.Rows[e.RowIndex].DataBoundItem is not Choice choice) return;
        var c = Theme.Colors;
        bool chosen = _selected?.Id == choice.Id;
        var bounds = e.CellBounds;
        Color rowColor = e.CellStyle?.BackColor ?? c.Surface;
        using var background = new SolidBrush(chosen ? c.AccentSoft : rowColor);
        g.FillRectangle(background, bounds);
        e.Paint(bounds, DataGridViewPaintParts.Border);
        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        if (_twoLines)
        {
            var titleBounds = new Rectangle(bounds.Left + 12, bounds.Top + 5, Math.Max(1, bounds.Width - 44), 26);
            TextRenderer.DrawText(g, choice.Title, Theme.BodyStrong, titleBounds, c.Text, flags);
            int left = bounds.Left + 12, right = bounds.Right - 12;
            if (choice.Available is int count)
            {
                string quantity = $"{count} available";
                int quantityWidth = TextRenderer.MeasureText(g, quantity, Theme.Caption).Width + 4;
                var quantityBounds = new Rectangle(Math.Max(left, right - quantityWidth), bounds.Top + 32, Math.Min(quantityWidth, Math.Max(1, right - left)), 23);
                TextRenderer.DrawText(g, quantity, Theme.Caption, quantityBounds, c.PillGoodText, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                right = quantityBounds.Left - 6;
            }
            if (right > left)
                TextRenderer.DrawText(g, choice.Subtitle, Theme.Caption, new Rectangle(left, bounds.Top + 32, right - left, 23), c.TextMuted, flags);
        }
        else
        {
            var textBounds = new Rectangle(bounds.Left + 12, bounds.Top, Math.Max(1, bounds.Width - 44), bounds.Height);
            TextRenderer.DrawText(g, choice.Title, chosen ? Theme.BodyStrong : Theme.Body, textBounds, c.Text, flags);
        }

        if (chosen)
        {
            int x = bounds.Right - 17, y = bounds.Top + (_twoLines ? 18 : bounds.Height / 2);
            using var pen = new Pen(c.Accent, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[] { new Point(x - 6, y), new Point(x - 2, y + 4), new Point(x + 6, y - 5) });
        }

        if (_options.Focused && _options.CurrentCell?.RowIndex == e.RowIndex)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(bounds, -2, -2), c.Text, chosen ? c.AccentSoft : rowColor);
        e.Handled = true;
    }

    private void RefreshOptions()
    {
        string query = _showSearch ? _search.Text.Trim() : string.Empty;
        _selected = null;
        var matches = _all.Where(x => x.Text.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        _options.DataSource = matches;
        if (matches.Count == 0)
        {
            _empty.Configure(_all.Length == 0 ? CatalogEmptyKind.NoRecords : CatalogEmptyKind.NoSearchResults,
                false, "option", "options", "search term");
            _empty.Visible = true; _empty.BringToFront();
        }
        else _empty.Visible = false;
        _options.ClearRowSelection();
        ChoiceChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme();
        _options.ApplyTheme();
        _options.Invalidate();
    }
}
