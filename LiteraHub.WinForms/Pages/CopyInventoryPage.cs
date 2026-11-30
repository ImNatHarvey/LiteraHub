using System.Drawing.Drawing2D;
using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class CopyInventoryPage : ThemedUserControl
{
    private readonly Book _book;
    private readonly CopyInventoryRepository _repository;
    private readonly IBookService _books;
    private readonly IPermissionService _permissions;
    private readonly TableLayoutPanel _list = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(16) };
    private readonly DetailsPageHeader _header = new() { HeadingText = "Manage Copies", AlignBackToRightEdge = true };
    private readonly ModuleSummaryCardStrip _summary = new();
    private readonly Panel _resultsHost = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly CatalogEmptyState _emptyState = new();
    private bool _hasLoadedCopies, _loadFailed;
    private readonly ThemedDataGridView _grid = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly ThemedSearchBox _search = new() { Dock = DockStyle.Fill, Placeholder = "Search Copy ID, condition, eligibility or defects...", Margin = new Padding(0, 4, 8, 4) };
    private static readonly string[] States = { "All", "Available", "Borrowed", "Reserved", "Unavailable", "Maintenance", "Retired" };
    private readonly CatalogFilterChips _chips = new();
    private readonly ThemedStudentsFilterSort _filter = new(false, false, true) { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 8, 4) };
    private readonly CatalogSortButton _sort = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 8, 4) };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _count = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, AutoSize = false };
    private readonly Label _pageLabel = new() { Size = new Size(64, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _rowsLabel = new() { Text = "Rows:", Size = new Size(42, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly ThemedFilterDropdown _size = new(new[] { "10", "25", "50", "100" }) { Size = new Size(68, 32) };
    private readonly CenteredIconButton _add = new() { Text = "Add Copy", TextOnly = false, IconChar = IconChar.Book, IconSize = 16, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
    private readonly Button _prev = new CenteredIconButton { Text = "‹", TextOnly = true, Size = new Size(36, 32) };
    private readonly Button _next = new CenteredIconButton { Text = "›", TextOnly = true, Size = new Size(36, 32) };
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private readonly System.Windows.Forms.Timer _hover = new() { Interval = 450 };
    private IReadOnlyList<PhysicalBookCopy> _copies = Array.Empty<PhysicalBookCopy>();
    private LoanEditorPage? _editor;
    private bool _busy, _loaded;
    private int _page = 1, _sortIndex, _hoverRow = -1, _hoverColumn = -1;
    private int PageSize => new[] { 10, 25, 50, 100 }[_size.SelectedIndex];
    private bool CanAdd => _book.IsActive && _permissions.Can(RolePermission.BooksAddCopy);
    private bool CanInspect(PhysicalBookCopy copy) => _book.IsActive && _permissions.Can(RolePermission.BooksInspectCopy) && copy.State is not ("Borrowed" or "Reserved" or "Retired");
    public bool IsBusy => _busy;
    public event EventHandler? BackRequested;

    public CopyInventoryPage(Book book, CopyInventoryRepository repository, IBookService books, IPermissionService permissions)
    {
        _book = book; _repository = repository; _books = books; _permissions = permissions;
        _header.SubtitleText = book.Title;
        _header.BackRequested += (_, _) => { if (!_busy) BackRequested?.Invoke(this, EventArgs.Empty); };
        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 98, ModuleSummaryCardStrip.PreferredRowHeight, 56, 36, 0, 60 })
            _list.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        _summary.Add("Total Copies", IconChar.Book, () => SelectState(0));
        _summary.Add("Available", IconChar.CheckCircle, () => SelectState(1));
        _summary.Add("Borrowed", IconChar.BookOpen, () => SelectState(2));
        _summary.Add("Reserved", IconChar.Clock, () => SelectState(3));
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150)); toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56)); toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, CanAdd ? 160 : 0));
        toolbar.Controls.Add(_search, 0, 0); toolbar.Controls.Add(_filter, 1, 0); toolbar.Controls.Add(_sort, 2, 0); toolbar.Controls.Add(_add, 3, 0);
        _add.Visible = CanAdd;
        _list.Controls.Add(_header, 0, 0); _list.Controls.Add(_summary, 0, 1); _list.Controls.Add(toolbar, 0, 2); _list.Controls.Add(_status, 0, 3); _resultsHost.Controls.Add(_grid); _resultsHost.Controls.Add(_emptyState);
        _emptyState.BringToFront();
        _list.Controls.Add(_resultsHost, 0, 4);
        _emptyState.ActionRequested += async (_, _) =>
        {
            if (_busy || IsDisposed) return;
            if (_loadFailed) { await ReloadAsync(); return; }
            if (!_hasLoadedCopies) return;
            if (_copies.Count == 0) { if (CanAdd) await OpenInspectionAsync(null); }
            else if (!string.IsNullOrWhiteSpace(_search.Text)) _search.Text = string.Empty;
            else _filter.ClearFilters();
        };
        var pagination = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 12, 0, 0) };
        pagination.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        pagination.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); pagination.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        right.Controls.AddRange(new Control[] { _next, _pageLabel, _prev, _size, _rowsLabel });
        foreach (Control control in right.Controls) control.Margin = new Padding(4, 8, 0, 0);
        _count.Margin = Padding.Empty; _count.Padding = Padding.Empty;
        pagination.Controls.Add(_count, 0, 0); pagination.Controls.Add(right, 1, 0); _list.Controls.Add(pagination, 0, 5); Controls.Add(_list);
        AddColumn(nameof(PhysicalBookCopy.CopyNumber), "Copy ID", 25, 120);
        AddColumn(nameof(PhysicalBookCopy.Condition), "Condition", 20, 90);
        AddColumn(nameof(PhysicalBookCopy.Eligibility), "Eligibility", 20, 100);
        AddFixedColumn(nameof(PhysicalBookCopy.IsProvisional), "Verified", 92);
        AddFixedColumn(nameof(PhysicalBookCopy.State), "Status", 90);
        var action = new DataGridViewTextBoxColumn { Name = "Actions", HeaderText = "", Width = 55, MinimumWidth = 55, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, SortMode = DataGridViewColumnSortMode.NotSortable };
        _grid.Columns.Add(action); _grid.ReadOnlyDisplayMode = true; _grid.ShowCellToolTips = false;
        _grid.DataBindingComplete += (_, _) => { _grid.ClearRowSelection(); ClearHover(); };
        _grid.CellFormatting += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == nameof(PhysicalBookCopy.Eligibility) && e.Value is string label) { e.Value = FriendlyEligibility(label); e.FormattingApplied = true; } if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == nameof(PhysicalBookCopy.IsProvisional) && e.Value is bool v) { e.Value = v ? "No" : "Yes"; e.FormattingApplied = true; } };
        _grid.CellPainting += PaintCopyCell;
        _grid.CellMouseUp += async (_, e) => { if (e.Button == MouseButtons.Left && e.RowIndex >= 0 && e.ColumnIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == "Actions" && _grid.Rows[e.RowIndex].DataBoundItem is PhysicalBookCopy copy) await OpenDetailsAsync(copy); };
        _grid.MouseMove += (_, e) => {
            var hit = _grid.HitTest(e.X, e.Y);
            if (hit.Type != DataGridViewHitTestType.Cell || hit.RowIndex < 0 || hit.ColumnIndex < 0) { ClearHover(); return; }
            if (_hoverRow == hit.RowIndex && _hoverColumn == hit.ColumnIndex) return;
            ClearHover(); _hoverRow = hit.RowIndex; _hoverColumn = hit.ColumnIndex;
            _grid.Cursor = _grid.Columns[hit.ColumnIndex].Name == "Actions" ? Cursors.Hand : Cursors.Default; _hover.Start();
        };
        _hover.Tick += (_, _) => {
            _hover.Stop(); if (_hoverRow < 0 || _hoverRow >= _grid.Rows.Count || _hoverColumn < 0 || _hoverColumn >= _grid.Columns.Count) return;
            var p = _grid.PointToClient(Control.MousePosition); var h = _grid.HitTest(p.X, p.Y); if (h.RowIndex != _hoverRow || h.ColumnIndex != _hoverColumn) return;
            var rect = _grid.GetCellDisplayRectangle(_hoverColumn, _hoverRow, false);
            var cell = _grid.Rows[_hoverRow].Cells[_hoverColumn];
            var name = _grid.Columns[_hoverColumn].Name;
            var copy = _grid.Rows[_hoverRow].DataBoundItem as PhysicalBookCopy;
            var message = name switch
            {
                "Actions" => "View Details",
                nameof(PhysicalBookCopy.State) => copy?.State,
                nameof(PhysicalBookCopy.IsProvisional) => copy?.IsProvisional == true
                    ? "Not verified — inspect and label this physical copy."
                    : "Verified — physical copy inspected and confirmed.",
                _ => Convert.ToString(cell.FormattedValue)
            };
            if (!string.IsNullOrWhiteSpace(message)) _tips.Show(message, _grid, rect.Left + rect.Width / 2, rect.Bottom + 3, 2500);
        };
        _grid.MouseLeave += (_, _) => ClearHover(); _grid.Scroll += (_, _) => ClearHover();
        _sort.Configure(new[] { "Copy ID ↑", "Copy ID ↓", "Condition A–Z", "Status A–Z" }, () => _sortIndex, i => { _sortIndex = i; Changed(); });
        _search.TextChanged += (_, _) => Changed(); _filter.SelectionChanged += (_, _) => Changed(); _size.SelectedIndexChanged += (_, _) => Changed();
        _prev.Click += (_, _) => { if (_page > 1) { _page--; RenderRows(); } }; _next.Click += (_, _) => { _page++; RenderRows(); };
        void InstallToolbar() { bool compact = ClientSize.Width < 590; CatalogToolbarChrome.Install(_list, toolbar, _status, _search, _filter, _add, _sort, _chips, compact, true); toolbar.ColumnStyles[3].Width = CanAdd ? (compact ? 44 : 160) : 0; _add.Text = compact ? "" : "Add Copy"; pagination.ColumnStyles[1].Width = compact ? 245 : 300; }
        InstallToolbar(); bool wasCompact = ClientSize.Width < 590; Resize += (_, _) => { bool compact = ClientSize.Width < 590; if (compact != wasCompact) { wasCompact = compact; InstallToolbar(); } };
        _tips.SetToolTip(_filter, "Filter");
        _add.Click += async (_, _) => await OpenInspectionAsync(null);
        ApplyTheme();
    }
    protected override async void OnLoad(EventArgs e) { base.OnLoad(e); if (!_loaded) { _loaded = true; await ReloadAsync(); } }
    private void AddColumn(string property, string caption, float weight, int min) => _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = property, DataPropertyName = property, HeaderText = caption, FillWeight = weight, MinimumWidth = min, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable });
    private void AddFixedColumn(string property, string caption, int width)
    {
        var column = new DataGridViewTextBoxColumn
        {
            Name = property,
            DataPropertyName = property,
            HeaderText = caption,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            Width = width,
            MinimumWidth = width,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        column.HeaderCell.Style.Alignment = column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        column.HeaderCell.Style.Padding = column.DefaultCellStyle.Padding = Padding.Empty;
        _grid.Columns.Add(column);
    }

    private void PaintCopyCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.Graphics is not Graphics g ||
            _grid.Rows[e.RowIndex].DataBoundItem is not PhysicalBookCopy copy) return;
        string name = _grid.Columns[e.ColumnIndex].Name;
        if (name != "Actions" && name != nameof(PhysicalBookCopy.State)) return;
        e.PaintBackground(e.CellBounds, false);
        e.Paint(e.CellBounds, DataGridViewPaintParts.Border);
        var c = Theme.Colors;
        Color warning = Theme.Mode == ThemeMode.Dark ? Color.FromArgb(251, 191, 100) : Color.FromArgb(154, 77, 0);
        Color color = name == "Actions" ? c.Accent : copy.State switch
        {
            "Available" => c.PillGoodText,
            "Borrowed" => c.Accent,
            "Reserved" or "Maintenance" => warning,
            "Unavailable" => c.Danger,
            _ => c.TextMuted
        };
        var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        int x = e.CellBounds.Left + e.CellBounds.Width / 2, y = e.CellBounds.Top + e.CellBounds.Height / 2;
        if (name == "Actions")
            g.DrawLines(pen, new[] { new Point(x - 4, y - 7), new Point(x + 3, y), new Point(x - 4, y + 7) });
        else if (copy.State == "Borrowed")
        {
            g.DrawRectangle(pen, x - 6, y - 8, 12, 16); g.DrawLine(pen, x - 3, y + 4, x + 3, y + 4);
        }
        else
        {
            g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
            switch (copy.State)
            {
                case "Available": g.DrawLines(pen, new[] { new Point(x - 5, y), new Point(x - 1, y + 4), new Point(x + 6, y - 4) }); break;
                case "Reserved": g.DrawLines(pen, new[] { new Point(x, y - 5), new Point(x, y), new Point(x + 4, y + 2) }); break;
                case "Maintenance": g.DrawLine(pen, x, y - 4, x, y + 1); g.DrawEllipse(pen, x, y + 4, 1, 1); break;
                case "Retired": g.DrawLine(pen, x - 4, y - 4, x + 4, y + 4); g.DrawLine(pen, x + 4, y - 4, x - 4, y + 4); break;
                default: g.DrawLine(pen, x - 4, y, x + 4, y); break;
            }
        }
        g.SmoothingMode = old; e.Handled = true;
    }

    private void ClearHover() { _hover.Stop(); _tips.Hide(_grid); _hoverRow = _hoverColumn = -1; if (!IsDisposed) _grid.Cursor = Cursors.Default; }
    private void SelectState(int index) { _filter.SetStatusIndex(index); }
    private void Changed() { _page = 1; RenderRows(); }
    private void RenderRows()
    {
        if (IsDisposed) return;
        string q = _search.Text.Trim();
        IEnumerable<PhysicalBookCopy> matches = _copies.Where(x => (_filter.StatusIndex == 0 || x.State == States[_filter.StatusIndex]) && (q.Length == 0 || new[] { x.CopyNumber, x.Condition, x.State, x.Eligibility, x.DefectNotes ?? "" }.Any(v => v.Contains(q, StringComparison.OrdinalIgnoreCase))));
        matches = _sortIndex switch { 1 => matches.OrderByDescending(x => x.CopyId), 2 => matches.OrderBy(x => x.Condition).ThenBy(x => x.CopyId), 3 => matches.OrderBy(x => x.State).ThenBy(x => x.CopyId), _ => matches.OrderBy(x => x.CopyId) };
        var rows = matches.ToList(); int pages = Math.Max(1, (rows.Count + PageSize - 1) / PageSize); _page = Math.Clamp(_page, 1, pages);
        _grid.DataSource = rows.Skip((_page - 1) * PageSize).Take(PageSize).ToList(); _grid.ClearRowSelection();
        _count.Text = rows.Count == 0 ? "Showing 0–0 of 0" : $"Showing {(_page - 1) * PageSize + 1}–{Math.Min(_page * PageSize, rows.Count)} of {rows.Count}";
        _status.Text = $"{rows.Count} of {_copies.Count} copy records match. Unavailable / maintenance: {_copies.Count(x => x.State is "Unavailable" or "Maintenance")}; retired: {_copies.Count(x => x.State == "Retired")}.";
        bool showEmpty = _loadFailed || (_hasLoadedCopies && rows.Count == 0);
        _grid.Visible = !showEmpty;
        if (showEmpty)
        {
            var kind = _loadFailed ? CatalogEmptyKind.LoadFailed : _copies.Count == 0
                ? CatalogEmptyKind.NoRecords : q.Length > 0
                    ? CatalogEmptyKind.NoSearchResults : CatalogEmptyKind.NoFilterResults;
            _emptyState.Configure(kind, CanAdd, "copy", "copies", "Copy ID, condition, eligibility or defect description");
            _emptyState.Visible = true;
            _emptyState.BringToFront();
            _status.Text = _loadFailed ? "Unable to load copies." : _copies.Count == 0
                ? "This book has no copy records yet." : "No matching copies.";
        }
        else _emptyState.Visible = false;
        _pageLabel.Text = $"{_page} / {pages}"; _prev.Enabled = !_busy && _page > 1; _next.Enabled = !_busy && _page < pages;
        _summary.SetSelected(_filter.StatusIndex <= 3 ? _filter.StatusIndex : -1);
        var chips = new List<(string Text, Action Remove)>(); if (_filter.StatusIndex != 0) chips.Add(("Status: " + States[_filter.StatusIndex], _filter.ClearFilters));
        CatalogToolbarChrome.ShowChips(_list, _chips, chips, _filter.ClearFilters);
    }
    internal void SetNavigationBusy(bool value) { if (!IsDisposed) Busy(value); }
    private void Busy(bool value) { _busy = value; _header.BackEnabled = !value; _add.Enabled = !value && CanAdd; _grid.Enabled = !value; _editor?.SetBusy(value); }
    private async Task ReloadAsync()
    {
        if (IsDisposed || _busy) return; Busy(true); _summary.SetLoading();
        _hasLoadedCopies = false; _loadFailed = false; _emptyState.Visible = false; _grid.Visible = true;
        try { _copies = await _repository.GetCopiesAsync(_book.BookId); if (IsDisposed) return; _hasLoadedCopies = true; _summary.SetValues(_copies.Count(x => x.State != "Retired"), _copies.Count(x => x.State == "Available"), _copies.Count(x => x.State == "Borrowed"), _copies.Count(x => x.State == "Reserved")); RenderRows(); }
        catch (Exception ex) { if (!IsDisposed) { _copies = Array.Empty<PhysicalBookCopy>(); _loadFailed = true; RenderRows(); _summary.SetUnavailable(); ShowError(ex); } }
        finally { if (!IsDisposed) { Busy(false); _prev.Enabled = _page > 1; _next.Enabled = _pageLabel.Text != "1 / 1" && _pageLabel.Text.Split('/')[0].Trim() != _pageLabel.Text.Split('/').Last().Trim(); } }
    }
    private void ShowEditor(LoanEditorPage page, Func<Task> back)
    {
        ClearHover(); _editor?.Dispose(); _editor = page; _list.Visible = false; page.Dock = DockStyle.Fill; Controls.Add(page); page.BringToFront();
        page.BackRequested += async (_, _) => { if (!_busy) await back(); };
        page.Execute = async action => { if (_busy || IsDisposed) return; Busy(true); try { await action(); } catch (Exception ex) { if (!IsDisposed) ShowError(ex); } finally { if (!IsDisposed) { Busy(false); if (_editor is null) await ReloadAsync(); } } };
    }
    private Task BackToListAsync() { _editor?.Dispose(); _editor = null; _list.Visible = true; return ReloadAsync(); }
    private async Task OpenDetailsAsync(PhysicalBookCopy copy)
    {
        if (_busy || IsDisposed) return; Busy(true);
        try
        {
            var history = await _repository.GetHistoryAsync(_book.BookId, copy.CopyId); if (IsDisposed) return;
            var page = new LoanEditorPage("Copy Details", _book.Title + " · " + copy.CopyNumber);
            page.AddCard("Copy Information", IconChar.Book, new[] { ("Copy ID", copy.CopyNumber), ("Physical Condition", copy.Condition), ("Lending Eligibility", FriendlyEligibility(copy.Eligibility)), ("Status", copy.State), ("Verified", copy.IsProvisional ? "No — inspect and label this copy" : "Yes"), ("Recorded Defects", copy.DefectNotes ?? "—") }, () => { try { Clipboard.SetText(copy.CopyNumber); CatalogActionFeedback.Notify(this, "Copy ID copied to clipboard."); } catch (Exception ex) { ShowError(ex); } });
            var historyGrid = new ThemedDataGridView { Dock = DockStyle.None, Margin = Padding.Empty, ReadOnlyDisplayMode = true, ShowCellToolTips = true };
            void Col(string p, string t, float weight, int min) => historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                DataPropertyName = p,
                Name = p,
                HeaderText = t,
                FillWeight = weight,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                MinimumWidth = min,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            Col(nameof(BookCopyHistoryRow.Kind), "Event", 32, 100);
            Col(nameof(BookCopyHistoryRow.Condition), "Condition", 19, 78);
            Col(nameof(BookCopyHistoryRow.State), "Status", 20, 78);
            Col(nameof(BookCopyHistoryRow.CreatedAt), "Date (UTC)", 29, 116);
            if (historyGrid.Columns[nameof(BookCopyHistoryRow.CreatedAt)] is DataGridViewColumn dateColumn)
                dateColumn.DefaultCellStyle.Format = "MMM dd, yyyy";
            historyGrid.CellFormatting += (_, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && historyGrid.Columns[e.ColumnIndex].Name == nameof(BookCopyHistoryRow.Kind) && e.Value is string kind)
                {
                    e.Value = System.Text.RegularExpressions.Regex.Replace(kind, "(?<=[a-z])(?=[A-Z])", " "); e.FormattingApplied = true;
                }
            };
            historyGrid.DataBindingComplete += (_, _) => historyGrid.ClearRowSelection();
            historyGrid.DataSource = history.ToList(); historyGrid.ClearRowSelection();
            page.AddSection("Copy History", IconChar.Clock, historyGrid, 310);
            if (CanInspect(copy)) page.SetAction("Inspect Copy", () => OpenInspectionAsync(copy, true));
            ShowEditor(page, BackToListAsync);
        }
        catch (Exception ex) { if (!IsDisposed) ShowError(ex); }
        finally { if (!IsDisposed) Busy(false); }
    }
    private async Task OpenInspectionAsync(PhysicalBookCopy? copy, bool fromEditor = false)
    {
        if ((!fromEditor && _busy) || IsDisposed || (copy is null ? !CanAdd : !CanInspect(copy))) return;
        if (!fromEditor) Busy(true);
        try
        {
            var options = (await _books.GetStatusesAsync()).Where(x => x.IsActive).ToList(); if (IsDisposed) return;
            var names = new[] { "Unassessed" }.Concat(options.Select(x => x.Name)).ToArray();
            var allStates = copy is null ? new[] { "Unavailable", "Available", "Maintenance" } : new[] { "Unavailable", "Available", "Maintenance", "Retired" };
            string[] stateOptions = allStates;
            var condition = new ThemedFilterDropdown(names) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
            var state = new ThemedFilterDropdown(stateOptions) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
            var eligibility = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Tag = "value", Padding = new Padding(12, 3, 12, 3), Margin = new Padding(0, 0, 0, 6) };
            eligibility.Paint += (_, e) => { using var pen = new Pen(Theme.Colors.Border); e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, eligibility.Width - 1), Math.Max(0, eligibility.Height - 1)); };
            var notes = new ThemedTextField { Text = copy?.DefectNotes ?? "", Multiline = true, MaxLength = 500 };
            if (copy is not null) condition.SelectedIndex = Math.Max(0, options.FindIndex(x => x.Id == copy.ConditionStatusId) + 1);
            else { int good = options.FindIndex(x => x.Name == "Good"); if (good >= 0) condition.SelectedIndex = good + 1; }
            bool IsStandard() => condition.SelectedIndex > 0 && options[condition.SelectedIndex - 1].IsBorrowable;
            bool IsPoor() => condition.SelectedIndex > 0 && options[condition.SelectedIndex - 1].Name == "Poor";
            string DerivedEligibility() => stateOptions[state.SelectedIndex] != "Available" ? "Blocked" : IsStandard() ? "Standard" : IsPoor() ? "Conditional" : "Blocked";
            var explanation = new Label { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, 4), UseMnemonic = false };
            void UpdateEligibility()
            {
                string value = DerivedEligibility();
                eligibility.Text = FriendlyEligibility(value);
                explanation.Text = value == "Conditional" ? "Conditional: defect notes and an enabled lending policy are required."
                    : value == "Standard" ? "This copy can be borrowed normally."
                    : "This copy cannot be borrowed in its current state.";
            }
            void RefreshStateOptions(string preferred)
            {
                stateOptions = allStates.Where(x => x != "Available" || IsStandard() || IsPoor()).ToArray();
                int index = Array.IndexOf(stateOptions, preferred);
                state.SetOptions(stateOptions, index >= 0 ? index : 0);
                UpdateEligibility();
            }
            condition.SelectedIndexChanged += (_, _) => RefreshStateOptions(IsStandard() ? "Available" : "Unavailable");
            state.SelectedIndexChanged += (_, _) => UpdateEligibility();
            RefreshStateOptions(copy?.State ?? (IsStandard() ? "Available" : "Unavailable"));
            var form = new TableLayoutPanel { ColumnCount = 1, RowCount = 7, Margin = Padding.Empty };
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            // 40px actual controls, plus the standard six-pixel trailing field gap.
            foreach (int h in new[] { 24, 46, 24, 46, 24, 46 }) form.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            form.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Label Caption(string text) => new() { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
            form.Controls.Add(Caption("Physical Condition"), 0, 0); form.Controls.Add(condition, 0, 1);
            form.Controls.Add(Caption("Inventory Status"), 0, 2); form.Controls.Add(state, 0, 3);
            form.Controls.Add(Caption("Lending Eligibility (Automatic)"), 0, 4); form.Controls.Add(eligibility, 0, 5);
            form.Controls.Add(explanation, 0, 6);
            var page = new LoanEditorPage(copy is null ? "Add Copy" : "Inspect Copy", _book.Title + (copy is null ? "" : " · " + copy.CopyNumber));
            page.AddSection("Inspection & Eligibility", IconChar.Book, form, 280); page.AddSection("Recorded Defects", IconChar.Book, notes, 280);
            page.SetAction(copy is null ? "Add Copy" : "Save Inspection", async () => {
                string targetState = stateOptions[state.SelectedIndex], targetEligibility = DerivedEligibility();
                if (targetState == "Available" && targetEligibility == "Blocked") throw new InvalidOperationException("Choose Unavailable or Maintenance for this condition.");
                if (targetEligibility == "Conditional" && string.IsNullOrWhiteSpace(notes.Text)) throw new InvalidOperationException("Describe the defects before allowing conditional borrowing.");
                if (targetState == "Retired" && !ThemedMessageDialog.Confirm(FindForm(), "Retire Copy", "Retire this physical copy permanently? Its identifier and history will be retained.", danger: true, confirmText: "Retire")) return;
                if (!ThemedMessageDialog.Confirm(FindForm(), "Confirm Inspection", "Confirm that you inspected the actual physical copy and the recorded condition and defects are accurate.", danger: false, confirmText: "Confirm")) return;
                var input = new CopyInspectionInput(condition.SelectedIndex == 0 ? null : options[condition.SelectedIndex - 1].Id, targetState, targetEligibility, string.IsNullOrWhiteSpace(notes.Text) ? null : notes.Text.Trim());
                if (copy is null) await _repository.AddCopyAsync(_book.BookId, input); else await _repository.InspectCopyAsync(_book.BookId, copy.CopyId, copy.Revision, input);
                if (IsDisposed) return; await BackToListAsync(); CatalogActionFeedback.Notify(this, copy is null ? "Copy added successfully." : "Inspection saved successfully.");
            });
            // Canceling an inspection returns to the same copy; adding a new copy returns to the list.
            if (copy is null) ShowEditor(page, BackToListAsync);
            else ShowEditor(page, () => OpenDetailsAsync(copy));
        }
        catch (Exception ex) { if (!IsDisposed) ShowError(ex); }
        finally { if (!fromEditor && !IsDisposed) Busy(false); }
    }
    private static string FriendlyEligibility(string value) => value switch { "Blocked" => "Not Borrowable", "Standard" => "Standard", "Conditional" => "Conditional", _ => value };
    private void ShowError(Exception ex) { System.Diagnostics.Debug.WriteLine(ex); ThemedMessageDialog.ShowAlert(FindForm(), "Inventory", ex is InvalidOperationException or ArgumentException ? ex.Message : "The inventory operation could not be completed. Reopen the page and try again.", true); }
    protected override void ApplyTheme() { base.ApplyTheme(); var c = Theme.Colors; _list.BackColor = _resultsHost.BackColor = c.Background; _header.ApplyTheme(); _status.ForeColor = _count.ForeColor = _rowsLabel.ForeColor = c.TextMuted; _pageLabel.ForeColor = c.Text; _status.Font = Theme.Caption; _count.Font = _pageLabel.Font = Theme.Body; _rowsLabel.Font = Theme.Caption; foreach (var b in new Button[] { _prev, _next, _add }) { b.Font = Theme.BodyStrong; SemanticActionStyle.Apply(b, b == _add ? SemanticAction.Accent : SemanticAction.Neutral); } _grid.ApplyTheme(); _filter.ApplyTheme(); _size.ApplyTheme(); _sort.ApplyTheme(); }
    protected override void Dispose(bool disposing) { if (disposing) { _hover.Dispose(); _tips.Dispose(); } base.Dispose(disposing); }
}
