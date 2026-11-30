using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

public sealed class ReportsPage : ThemedUserControl
{
    private readonly ReportRepository _repository;
    private readonly IPermissionService _permissions;
    private readonly TableLayoutPanel _root = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(16) };
    private readonly DetailsPageHeader _header = new() { HeadingText = "Reports", AlignBackToRightEdge = true };
    private readonly TableLayoutPanel _catalog = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty };
    private readonly ModuleSummaryCardStrip _summary = new();
    private readonly TableLayoutPanel _toolbar = new() { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
    private readonly ThemedSearchBox _search = new() { Placeholder = "Search title, ISBN, author, category or condition...", Dock = DockStyle.Fill, Margin = new Padding(0, 4, 8, 4) };
    private readonly ThemedStudentsFilterSort _filter = new(false, true);
    private readonly CatalogSortButton _sort = new();
    private readonly CatalogFilterChips _chips = new();
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Panel _results = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly CatalogEmptyState _empty = new();
    private readonly ThemedDataGridView _grid = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, ReadOnlyDisplayMode = true };
    private readonly Label _count = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _pageLabel = new() { Size = new Size(64, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _rowsLabel = new() { Text = "Rows:", Size = new Size(42, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly ThemedFilterDropdown _size = new(new[] { "10", "25", "50", "100" }) { Size = new Size(68, 32) };
    private readonly CenteredIconButton _prev = ButtonOf("‹", 36), _next = ButtonOf("›", 36), _pdf = ButtonOf("Export PDF", 160);
    private readonly Dictionary<CatalogReportKind, CenteredIconButton> _tabs = new();
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private CatalogReportKind _kind;
    private CatalogReportSnapshot? _source, _preview;
    private string[] _groups = Array.Empty<string>();
    private bool _busy, _failed, _canExport;
    private int _page = 1, _sortIndex;
    public bool IsBusy => _busy;
    private int PageSize => new[] { 10, 25, 50, 100 }[_size.SelectedIndex];
    private int PageCount => Math.Max(1, ((_preview?.Rows.Count ?? 0) + PageSize - 1) / PageSize);
    private static CenteredIconButton ButtonOf(string text, int width) => new() { Text = text, TextOnly = true, Size = new Size(width, 32), Cursor = Cursors.Hand };

    public ReportsPage(ReportRepository repository, IPermissionService permissions)
    {
        _repository = repository; _permissions = permissions;
        _header.SubtitleText = "Review catalog summaries and export PDF reports.";
        // Reports is a top-level module, so the shared details header does not need a Back action.
        foreach (var back in _header.Controls.OfType<DetailsPageHeader.DetailsBackButton>()) back.Visible = false;
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 98));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var tabs = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        foreach (var (kind, title, width) in new[] { (CatalogReportKind.AllBooks, "All Books", 140), (CatalogReportKind.ByCategory, "Books per Category", 200), (CatalogReportKind.ByAuthor, "Books per Author", 200), (CatalogReportKind.ByCondition, "Books per Status", 200) })
        {
            var button = ButtonOf(title, width); button.Height = 48; button.Margin = new Padding(0, 4, 8, 4);
            _tabs.Add(kind, button); tabs.Controls.Add(button);
            button.Click += async (_, _) => { if (_busy || _kind == kind) return; _kind = kind; _page = 1; ApplyTheme(); await ReloadAsync(); };
        }
        _catalog.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 0, ModuleSummaryCardStrip.PreferredRowHeight, 56, 36, 0, 60 })
            _catalog.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, h));
        _catalog.RowStyles[0].SizeType = SizeType.Absolute; _catalog.RowStyles[0].Height = 0;
        _summary.Add("Unique Titles", IconChar.BookOpen); _summary.Add("Physical Copies", IconChar.Book); _summary.Add("Standard Available", IconChar.CheckCircle); _summary.Add("Report Rows", IconChar.List);
        _catalog.Controls.Add(_summary, 0, 1); _catalog.Controls.Add(_toolbar, 0, 2); _catalog.Controls.Add(_status, 0, 3);
        _results.Controls.Add(_grid); _results.Controls.Add(_empty); _empty.Visible = false; _catalog.Controls.Add(_results, 0, 4);
        var paging = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 12, 0, 0) };
        paging.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); paging.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); paging.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        right.Controls.AddRange(new Control[] { _next, _pageLabel, _prev, _size, _rowsLabel }); foreach (Control c in right.Controls) c.Margin = new Padding(4, 8, 0, 0);
        paging.Controls.Add(_count, 0, 0); paging.Controls.Add(right, 1, 0); _catalog.Controls.Add(paging, 0, 5);
        _root.Controls.Add(_header, 0, 0); _root.Controls.Add(tabs, 0, 1); _root.Controls.Add(_catalog, 0, 2); Controls.Add(_root);
        _pdf.TextOnly = false; _pdf.IconChar = IconChar.FilePdf; _pdf.IconSize = 16; _pdf.Dock = DockStyle.Fill; _pdf.Margin = new Padding(0, 4, 0, 4);
        InstallToolbar(); Resize += (_, _) => InstallToolbar();
        _filter.ConfigureReportFilters(Array.Empty<string>());
        _sort.Configure(new[] { "Group / Title A–Z", "Title A–Z", "Title Z–A", "ISBN A–Z" }, () => _sortIndex, i => { _sortIndex = i; Changed(); });
        _search.TextChanged += (_, _) => Changed(); _filter.SelectionChanged += (_, _) => Changed(); _size.SelectedIndexChanged += (_, _) => Changed();
        _prev.Click += (_, _) => { if (_page > 1) { _page--; RenderPage(); } }; _next.Click += (_, _) => { if (_page < PageCount) { _page++; RenderPage(); } };
        _pdf.Click += async (_, _) => await ExportAsync();
        _empty.ActionRequested += async (_, _) => { if (_busy) return; if (_failed) await ReloadAsync(); else if (!string.IsNullOrWhiteSpace(_search.Text)) _search.Text = ""; else _filter.ClearFilters(); };
        _tips.SetToolTip(_pdf, "Export all matching report rows to PDF"); _tips.SetToolTip(_prev, "Previous page"); _tips.SetToolTip(_next, "Next page"); _tips.SetToolTip(_size, "Rows per page");
        ConfigureGrid(); ApplyTheme(); UpdateActions();
    }
    private bool? _compact;
    private void InstallToolbar()
    {
        bool compact = ClientSize.Width < 590; if (_compact == compact) return; _compact = compact;
        CatalogToolbarChrome.Install(_catalog, _toolbar, _status, _search, _filter, _pdf, _sort, _chips, compact, true);
        _toolbar.ColumnStyles[3].Width = 160;
        UpdateActions();
    }
    private void ConfigureGrid()
    {
        foreach (var (name, weight) in new[] { ("Group", 115), ("ISBN", 110), ("Book Title", 170), ("Author(s)", 125), ("Category(s)", 115), ("Condition", 90), ("Total", 55), ("Available", 75), ("Status", 65) })
        {
            bool center = name is "Total" or "Available" or "Status";
            var col = new DataGridViewTextBoxColumn { Name = name, HeaderText = name, FillWeight = weight, MinimumWidth = name switch { "ISBN" => 130, "Book Title" => 160, "Group" => 115, "Author(s)" => 100, "Category(s)" => 105, "Condition" => 100, "Total" => 65, "Available" => 90, "Status" => 75, _ => 80 }, SortMode = DataGridViewColumnSortMode.NotSortable };
            col.HeaderCell.Style.Padding = new Padding(4, 0, 4, 0);
            if (center) { col.DefaultCellStyle.Padding = Padding.Empty; col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter; }
            _grid.Columns.Add(col);
        }
        _grid.CellPainting += PaintRecordStatus;
        _grid.CellToolTipTextNeeded += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex >= 0) e.ToolTipText = Convert.ToString(_grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value) ?? ""; };
    }
    private void PaintRecordStatus(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || _grid.Columns[e.ColumnIndex].Name != "Status") return;
        bool active = string.Equals(Convert.ToString(e.Value), "Active", StringComparison.OrdinalIgnoreCase);
        e.PaintBackground(e.CellBounds, false);
        var g = e.Graphics; if (g is null) return;
        int x = e.CellBounds.Left + e.CellBounds.Width / 2, y = e.CellBounds.Top + e.CellBounds.Height / 2;
        var old = g.SmoothingMode; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var pen = new Pen(active ? Theme.Colors.PillGoodText : Theme.Colors.Danger, 2f);
        g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
        if (active) g.DrawLines(pen, new[] { new Point(x - 5, y), new Point(x - 1, y + 4), new Point(x + 6, y - 4) });
        else { g.DrawLine(pen, x - 4, y - 4, x + 4, y + 4); g.DrawLine(pen, x + 4, y - 4, x - 4, y + 4); }
        g.SmoothingMode = old; e.Handled = true;
    }
    protected override async void OnLoad(EventArgs e) { base.OnLoad(e); await ReloadAsync(); }
    private async Task ReloadAsync()
    {
        if (_busy || IsDisposed) return;
        _busy = true; _failed = false; _source = _preview = null; _grid.Rows.Clear(); _empty.Visible = false; _summary.SetLoading(); _status.Text = "Loading records…"; _count.Text = "Showing 0–0 of 0"; _pageLabel.Text = "1 / 1"; CatalogToolbarChrome.ShowChips(_catalog, _chips, Array.Empty<(string, Action)>(), _filter.ClearFilters); UpdateActions();
        try
        {
            _source = await _repository.GenerateAsync(new(_kind, IncludeArchived: true)); if (IsDisposed) return;
            _groups = _kind == CatalogReportKind.AllBooks ? Array.Empty<string>() : _source.Groups.ToArray();
            _filter.ConfigureReportFilters(_groups); _filter.ApplyTheme(); _canExport = _permissions.Can(RolePermission.ReportsExport);
            _header.SubtitleText = $"{_source.Title} · Review and export catalog records.";
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); if (!IsDisposed) { _failed = true; _source = null; _summary.SetUnavailable(); _status.Text = "Unable to load report records."; _empty.Configure(CatalogEmptyKind.LoadFailed, false, "record", "records"); _empty.Visible = true; _empty.BringToFront(); } }
        finally { _busy = false; if (!IsDisposed) { if (_source is not null) Changed(); else UpdateActions(); } }
    }
    private CatalogReportQuery Query() => new(_kind, _search.Text.Trim(), _filter.StatusIndex == 1, _filter.ReportGroupIndex > 0 && _filter.ReportGroupIndex <= _groups.Length ? _groups[_filter.ReportGroupIndex - 1] : null);
    private IEnumerable<CatalogReportRow> Sort(IEnumerable<CatalogReportRow> rows) => _sortIndex switch
    {
        1 => rows.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.BookId),
        2 => rows.OrderByDescending(r => r.Title, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.BookId),
        3 => rows.OrderBy(r => r.Isbn, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.BookId),
        _ => rows.OrderBy(r => r.Group, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.BookId)
    };
    private void Changed()
    {
        if (_busy || _source is null || IsDisposed) return; _page = 1; var q = Query();
        var eligible = _source.Rows.Where(r => q.IncludeArchived || r.Active).ToArray();
        var matching = eligible.Where(r => (q.Group is null || string.Equals(q.Group, r.Group, StringComparison.OrdinalIgnoreCase)) && (q.Search.Length == 0 || new[] { r.Title, r.Isbn, r.Authors, r.Categories, r.Condition, r.Group }.Any(s => s.Contains(q.Search, StringComparison.OrdinalIgnoreCase))));
        _preview = _source with { Query = q, Rows = Sort(matching).ToArray() };
        _summary.SetValues(_preview.UniqueTitles, _preview.TotalCopies, _preview.AvailableCopies, _preview.Rows.Count);
        _status.Text = _preview.Rows.Count == 0 ? "No matching records." : $"{_preview.Rows.Count} of {eligible.Length} records match.";
        var chips = new List<(string Text, Action Remove)>(); if (q.IncludeArchived) chips.Add(("Include archived", _filter.ClearStatus)); if (q.Group is not null) chips.Add(("Group: " + q.Group, _filter.ClearReportGroup));
        CatalogToolbarChrome.ShowChips(_catalog, _chips, chips, _filter.ClearFilters);
        _empty.Visible = _preview.Rows.Count == 0; if (_empty.Visible) { _empty.Configure(eligible.Length == 0 ? CatalogEmptyKind.NoRecords : q.Search.Length > 0 ? CatalogEmptyKind.NoSearchResults : CatalogEmptyKind.NoFilterResults, false, "record", "records", "title, ISBN, author, category or condition"); _empty.BringToFront(); }
        RenderPage();
    }
    private void RenderPage()
    {
        if (IsDisposed) return; _grid.Rows.Clear(); _grid.Columns[0].Visible = _kind != CatalogReportKind.AllBooks;
        _grid.Columns[0].HeaderText = _kind switch { CatalogReportKind.ByCategory => "Category", CatalogReportKind.ByAuthor => "Author", CatalogReportKind.ByCondition => "Condition", _ => "Group" };
        _grid.Columns["Category(s)"].Visible = _kind != CatalogReportKind.ByCategory;
        _grid.Columns["Condition"].Visible = _kind != CatalogReportKind.ByCondition;
        _grid.Columns["Author(s)"].Visible = _kind != CatalogReportKind.ByAuthor;
        int total = _preview?.Rows.Count ?? 0; _page = Math.Clamp(_page, 1, PageCount); int start = (_page - 1) * PageSize;
        if (_preview is not null) foreach (var r in _preview.Rows.Skip(start).Take(PageSize)) _grid.Rows.Add(CatalogReportDocument.Values(r).Cast<object>().ToArray());
        _count.Text = $"Showing {(total == 0 ? 0 : start + 1)}–{Math.Min(start + PageSize, total)} of {total}"; _pageLabel.Text = $"{_page} / {PageCount}"; _grid.ClearRowSelection(); UpdateActions();
    }
    private void UpdateActions()
    {
        foreach (var b in _tabs.Values) b.Enabled = !_busy;
        _search.Enabled = _filter.Enabled = _sort.Enabled = _size.Enabled = !_busy && _source is not null;
        _prev.Enabled = !_busy && _page > 1; _next.Enabled = !_busy && _page < PageCount;
        _pdf.Visible = _canExport; _pdf.Enabled = !_busy && _canExport && _preview is not null && _preview.Rows.Count > 0;
        if (_toolbar.ColumnStyles.Count == 4) _toolbar.ColumnStyles[3].Width = _canExport ? 160 : 0;
    }
    private async Task ExportAsync()
    {
        if (_busy || _preview is null || !_canExport) return;
        using var save = new SaveFileDialog { Filter = "PDF document (*.pdf)|*.pdf", DefaultExt = "pdf", AddExtension = true, OverwritePrompt = true, FileName = $"LiteraHub-{_kind}-{DateTime.Now:yyyyMMdd}.pdf" };
        if (save.ShowDialog(FindForm()) != DialogResult.OK) return;
        var query = Query(); string path = save.FileName; _busy = true; UpdateActions();
        try
        {
            var fresh = await _repository.GenerateAsync(query, ReportOutput.Pdf); if (IsDisposed) return;
            fresh = fresh with { Rows = Sort(fresh.Rows).ToArray() };
            await Task.Run(() => CatalogReportDocument.SavePdf(path, fresh)); if (!IsDisposed) CatalogActionFeedback.Notify(this, "Report exported successfully.");
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); if (!IsDisposed) { if (ex is UnauthorizedAccessException) { _canExport = false; _source = _preview = null; _grid.Rows.Clear(); _summary.SetUnavailable(); _status.Text = "Report access unavailable."; _count.Text = "Showing 0–0 of 0"; _failed = true; _empty.Configure(CatalogEmptyKind.LoadFailed, false, "record", "records"); _empty.Visible = true; _empty.BringToFront(); } ThemedMessageDialog.ShowAlert(FindForm(), "Export PDF", "Unable to export the report. Check your access and destination.", true); } }
        finally { _busy = false; if (!IsDisposed) UpdateActions(); }
    }
    protected override void ApplyTheme()
    {
        base.ApplyTheme(); if (_root is null) return; var c = Theme.Colors; _root.BackColor = _catalog.BackColor = c.Background;
        _status.ForeColor = _count.ForeColor = _rowsLabel.ForeColor = c.TextMuted; _pageLabel.ForeColor = c.Text;
        _status.Font = _rowsLabel.Font = Theme.Caption; _count.Font = _pageLabel.Font = Theme.Body;
        foreach (var pair in _tabs) { pair.Value.Font = Theme.BodyStrong; SemanticActionStyle.Apply(pair.Value, pair.Key == _kind ? SemanticAction.Accent : SemanticAction.Neutral); }
        foreach (var b in new[] { _prev, _next, _pdf }) { b.Font = Theme.BodyStrong; SemanticActionStyle.Apply(b, b == _pdf ? SemanticAction.Accent : SemanticAction.Neutral); }
        _header.ApplyTheme(); _filter.ApplyTheme(); _sort.ApplyTheme(); _size.ApplyTheme(); _grid.ApplyTheme(); _grid.ClearRowSelection();
    }
    protected override void Dispose(bool disposing) { if (disposing) _tips.Dispose(); base.Dispose(disposing); }
}
