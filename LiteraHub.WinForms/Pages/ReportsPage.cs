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
    private readonly TableLayoutPanel _root = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(16) };
    private readonly DetailsPageHeader _header = new() { HeadingText = "Reports", AlignBackToRightEdge = true };
    private readonly TableLayoutPanel _catalog = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty };
    private ModuleSummaryCardStrip _summary = new();
    private readonly ThemedFilterDropdown _family = new(new[] { "Catalog Reports", "Operations" });
    private readonly ThemedFilterDropdown _dateBasis = new(new[] { "Borrow date", "Return date" });
    private readonly CenteredIconButton _from = ButtonOf("From: Any date", 160), _to = ButtonOf("To: Any date", 160);
    private DateTime? _fromDate, _toDate;
    private readonly Label _dateLabel = new() { TextAlign = ContentAlignment.MiddleLeft };
    private readonly Panel _dates = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private bool _changingFamily, _dateValid = true;
    private bool _installingToolbar;
    private readonly System.Windows.Forms.Timer _resizeTimer = new() { Interval = 100 };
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
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var tabBar = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var tabs = new FlowLayoutPanel { Dock = DockStyle.None, Margin = Padding.Empty, WrapContents = false };
        _family.Dock = DockStyle.None; _family.AutoSize = false; _family.Padding = Padding.Empty; _family.TextAlign = ContentAlignment.MiddleCenter;
        tabBar.Controls.Add(tabs); tabBar.Controls.Add(_family);
        void ArrangeTabs() { int w = tabBar.ClientSize.Width; tabs.SetBounds(0, 0, Math.Max(0, w - 156), 56); _family.SetBounds(Math.Max(0, w - 148), 4, 148, 48); }
        tabBar.Resize += (_, _) => ArrangeTabs();
        tabBar.HandleCreated += (_, _) => ArrangeTabs();
        foreach (var (kind, title, width) in new[] { (CatalogReportKind.AllBooks, "All Books", 140), (CatalogReportKind.ByCategory, "Books per Category", 200), (CatalogReportKind.ByAuthor, "Books per Author", 200), (CatalogReportKind.ByCondition, "Books per Status", 200), (CatalogReportKind.LoanHistory, "Loan History", 170), (CatalogReportKind.ActiveLoans, "Active & Overdue", 190), (CatalogReportKind.PhysicalInventory, "Physical Inventory", 190), (CatalogReportKind.FinesPayments, "Fines & Payments", 190) })
        {
            var button = ButtonOf(title, width); button.TextOnly = false; button.IconSize = 16;
            button.IconChar = kind switch { CatalogReportKind.AllBooks => IconChar.BookOpen, CatalogReportKind.ByCategory => IconChar.Tags, CatalogReportKind.ByAuthor => IconChar.User, CatalogReportKind.ByCondition => IconChar.CheckCircle, CatalogReportKind.LoanHistory => IconChar.Clock, CatalogReportKind.ActiveLoans => IconChar.Book, CatalogReportKind.PhysicalInventory => IconChar.Book, _ => IconChar.Coins }; button.Height = 48; button.Margin = new Padding(0, 4, 8, 4);
            _tabs.Add(kind, button); tabs.Controls.Add(button);
            button.Click += async (_, _) => { if (_busy || _kind == kind) return; await SelectKindAsync(kind); };
        }
        _catalog.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 0, ModuleSummaryCardStrip.PreferredRowHeight, 56, 36, 0, 60 })
            _catalog.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, h));
        _catalog.RowStyles[0].SizeType = SizeType.Absolute; _catalog.RowStyles[0].Height = 0;
        _catalog.Controls.Add(_summary, 0, 1); _catalog.Controls.Add(_toolbar, 0, 2); _catalog.Controls.Add(_status, 0, 3);
        _results.Controls.Add(_grid); _results.Controls.Add(_empty); _empty.Visible = false; _catalog.Controls.Add(_results, 0, 4);
        var paging = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 12, 0, 0) };
        paging.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); paging.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); paging.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        right.Controls.AddRange(new Control[] { _next, _pageLabel, _prev, _size, _rowsLabel }); foreach (Control c in right.Controls) c.Margin = new Padding(4, 8, 0, 0);
        paging.Controls.Add(_count, 0, 0); paging.Controls.Add(right, 1, 0); _catalog.Controls.Add(paging, 0, 5);
        _dateBasis.Dock = DockStyle.None; _dateBasis.AutoSize = false; _dateBasis.Padding = Padding.Empty; _dateBasis.TextAlign = ContentAlignment.MiddleCenter;
        foreach (var button in new[] { _from, _to }) { button.TextOnly = false; button.IconChar = IconChar.Calendar; button.IconSize = 16; }
        _dates.Controls.AddRange(new Control[] { _dateLabel, _dateBasis, _from, _to });
        void ArrangeDates() { _dateLabel.SetBounds(0, 4, 120, 48); _dateBasis.SetBounds(0, 4, 120, 48); _from.SetBounds(128, 4, 140, 48); _to.SetBounds(276, 4, 140, 48); }
        _dates.Resize += (_, _) => ArrangeDates();
        _dates.HandleCreated += (_, _) => ArrangeDates();
        _dates.VisibleChanged += (_, _) => ArrangeDates();
        _root.Controls.Add(_header, 0, 0); _root.Controls.Add(tabBar, 0, 1); _root.Controls.Add(_catalog, 0, 3); Controls.Add(_root);
        _family.SelectedIndexChanged += async (_, _) => {
            if (_busy || _changingFamily) return;
            var first = _tabs.Keys.FirstOrDefault(k => ReportLayout.IsOperational(k) == (_family.SelectedIndex == 1) && Allowed(k));
            if (_family.SelectedIndex == 1 && !ReportLayout.IsOperational(first)) { _changingFamily = true; _family.SelectedIndex = 0; _changingFamily = false; return; }
            await SelectKindAsync(first);
        };
        _from.Click += (_, _) => PickDate(true); _to.Click += (_, _) => PickDate(false); _dateBasis.SelectedIndexChanged += (_, _) => Changed();
        _tips.SetToolTip(_from, "Start date cannot be after the end date. Use Clear for no lower limit.");
        _tips.SetToolTip(_to, "End date cannot be before the start date. Use Clear for no upper limit.");
        SetReportLayout();
        _grid.CellPainting += PaintRecordStatus;
        _grid.CellToolTipTextNeeded += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex >= 0) e.ToolTipText = Convert.ToString(_grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value) ?? ""; };
        _pdf.TextOnly = false; _pdf.IconChar = IconChar.FilePdf; _pdf.IconSize = 16; _pdf.Dock = DockStyle.Fill; _pdf.Margin = new Padding(0, 4, 0, 4);
        InstallToolbar();
        _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); if (!IsDisposed && !Disposing && ClientSize.Width > 0 && ClientSize.Height > 0 && FindForm()?.WindowState != FormWindowState.Minimized) InstallToolbar(); };
        Resize += (_, _) => { if (IsDisposed || Disposing) return; _resizeTimer.Stop(); _resizeTimer.Start(); };
        _filter.ConfigureReportFilters(Array.Empty<string>());

        _search.TextChanged += (_, _) => Changed(); _filter.SelectionChanged += (_, _) => Changed(); _size.SelectedIndexChanged += (_, _) => Changed();
        _prev.Click += (_, _) => { if (_page > 1) { _page--; RenderPage(); } }; _next.Click += (_, _) => { if (_page < PageCount) { _page++; RenderPage(); } };
        _pdf.Click += async (_, _) => await ExportAsync();
        _empty.ActionRequested += async (_, _) => { if (_busy) return; if (_failed) await ReloadAsync(); else if (!string.IsNullOrWhiteSpace(_search.Text)) _search.Text = ""; else { ClearDates(); _filter.ClearFilters(); } };
        _tips.SetToolTip(_pdf, "Export all matching report rows to PDF"); _tips.SetToolTip(_prev, "Previous page"); _tips.SetToolTip(_next, "Next page"); _tips.SetToolTip(_size, "Rows per page");
        ApplyTheme(); UpdateActions();
    }
    private bool Allowed(CatalogReportKind kind) => ReportLayout.RequiredModule(kind) is not { } required || _permissions.Can(required);
    private async Task SelectKindAsync(CatalogReportKind kind)
    {
        if (!Allowed(kind)) return;
        _busy = true;
        try { _kind = kind; _page = 1; _sortIndex = 0; ClearDates(); _dateBasis.SelectedIndex = 0; _dateValid = true; _search.Text = ""; SetReportLayout(); ApplyTheme(); }
        finally { _busy = false; }
        await ReloadAsync();
    }
    private void SetReportLayout()
    {
        bool operational = ReportLayout.IsOperational(_kind);
        foreach (var pair in _tabs) pair.Value.Visible = ReportLayout.IsOperational(pair.Key) == operational && Allowed(pair.Key);
        _family.Visible = _tabs.Keys.Any(k => ReportLayout.IsOperational(k) && Allowed(k));
        bool hasDates = ReportLayout.HasDates(_kind); _dates.Visible = hasDates; _root.RowStyles[2].Height = 0;
        _dateBasis.Visible = _kind == CatalogReportKind.LoanHistory; _dateLabel.Visible = _kind != CatalogReportKind.LoanHistory;
        _dateLabel.Text = ReportLayout.DateCaption(new(_kind));
        _search.Placeholder = operational ? "Search ID, title, ISBN or status..." : "Search title, ISBN, author, category or condition...";
        _catalog.Controls.Remove(_summary); _summary.Dispose(); _summary = new ModuleSummaryCardStrip();
        var icons = new[] { IconChar.BookOpen, IconChar.Book, IconChar.CheckCircle, IconChar.List };
        var labels = ReportLayout.SummaryLabels(_kind); for (int i = 0; i < labels.Length; i++) _summary.Add(labels[i], icons[i]);
        _catalog.Controls.Add(_summary, 0, 1); _summary.SetLoading();
        _grid.Rows.Clear(); _grid.Columns.Clear(); ConfigureGrid();
        _sort.Configure(new[] { "Group / Title A–Z", "Title A–Z", "Title Z–A", operational ? "Record ID A–Z" : "ISBN A–Z" }, () => _sortIndex, i => { _sortIndex = i; Changed(); });
        if (_toolbar.Controls.Count > 0) { _compact = null; InstallToolbar(); }
    }
    private bool? _compact;
    private bool _datesWrapped;
    private void InstallToolbar()
    {
        if (_installingToolbar || IsDisposed || Disposing || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        bool compact = ClientSize.Width < 590;
        bool hasDates = ReportLayout.HasDates(_kind);
        bool wrapped = hasDates && ClientSize.Width < 880;
        if (_compact == compact && _datesWrapped == wrapped) return;
        _installingToolbar = true;
        _compact = compact; _datesWrapped = wrapped;
        _root.SuspendLayout();
        _catalog.SuspendLayout();
        _toolbar.SuspendLayout();
        try
        {
            // Restore the shared toolbar contract before extending its columns.
            if (_dates.Parent == _toolbar) _toolbar.SetColumnSpan(_dates, 1);
            // Reset the old row topology before the shared installer adds controls.
            _toolbar.Controls.Clear();
            _toolbar.RowStyles.Clear();
            _toolbar.RowCount = 1;
            CatalogToolbarChrome.Install(_catalog, _toolbar, _status, _search, _filter, _pdf, _sort, _chips, compact, true);
            _toolbar.RowStyles.Clear();
            _toolbar.RowCount = wrapped ? 2 : 1;
            _toolbar.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            if (wrapped) _toolbar.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            _catalog.RowStyles[2].Height = wrapped ? 112 : 56;
            if (hasDates && !wrapped)
            {
                _toolbar.Controls.Remove(_pdf);
                _toolbar.ColumnCount = 5;
                _toolbar.ColumnStyles[3].Width = 424;
                _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
                _toolbar.Controls.Add(_dates, 3, 0);
                _toolbar.Controls.Add(_pdf, 4, 0);
            }
            else if (wrapped)
            {
                _toolbar.Controls.Add(_dates, 0, 1);
                _toolbar.SetColumnSpan(_dates, 4);
            }
            _dates.Visible = hasDates;
            UpdateActions();
        }
        finally
        {
            try { _toolbar.ResumeLayout(true); _catalog.ResumeLayout(true); _root.ResumeLayout(true); }
            finally { _installingToolbar = false; }
        }
    }
    private void ConfigureGrid()
    {
        if (ReportLayout.IsOperational(_kind))
        {
            foreach (string name in ReportLayout.Headers(_kind))
            {
                bool center = name != "Book Title";
                int min = name switch { "Book Title" => 170, "Copy ID" => 125, "Student ID" => 130, "ISBN" => 130, "Catalog Status" => 120, "Eligibility" => 100, "Condition" => 100, "Copy State" => 110, "Verified" => 90, "Status" => 90, _ when name.Contains("Date") => 110, _ when name.Contains("PHP") => 115, _ => 80 };
                var col = new DataGridViewTextBoxColumn { Name = name, HeaderText = name, MinimumWidth = min, FillWeight = name == "Book Title" ? 180 : 100, SortMode = DataGridViewColumnSortMode.NotSortable };
                col.HeaderCell.Style.Padding = new Padding(4, 0, 4, 0);
                if (center) { col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter; }
                _grid.Columns.Add(col);
            }
            return;
        }
        foreach (var (name, weight) in new[] { ("Group", 115), ("ISBN", 110), ("Book Title", 170), ("Author(s)", 125), ("Category(s)", 115), ("Condition", 90), ("Total", 55), ("Available", 75), ("Status", 65) })
        {
            bool center = name is "Total" or "Available" or "Status";
            var col = new DataGridViewTextBoxColumn { Name = name, HeaderText = name, FillWeight = weight, MinimumWidth = name switch { "ISBN" => 130, "Book Title" => 160, "Group" => 115, "Author(s)" => 100, "Category(s)" => 105, "Condition" => 100, "Total" => 65, "Available" => 90, "Status" => 75, _ => 80 }, SortMode = DataGridViewColumnSortMode.NotSortable };
            col.HeaderCell.Style.Padding = new Padding(4, 0, 4, 0);
            if (center) { col.DefaultCellStyle.Padding = Padding.Empty; col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter; }
            _grid.Columns.Add(col);
        }

    }
    private void PaintRecordStatus(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || _grid.Columns[e.ColumnIndex].Name is not ("Status" or "Catalog Status" or "Copy State")) return;
        string status = Convert.ToString(e.Value) ?? "";
        bool active = status is "Active" or "Returned" or "Available" or "Settled";
        bool bad = status is "Archived" or "Retired" or "Overdue" or "Unavailable";
        bool pending = status is "Due Today" or "Outstanding" or "Maintenance";
        var color = active ? Theme.Colors.PillGoodText : bad ? Theme.Colors.Danger : pending ? (Theme.Mode == ThemeMode.Dark ? Color.FromArgb(251, 191, 100) : Color.FromArgb(154, 77, 0)) : Theme.Colors.Accent;
        e.PaintBackground(e.CellBounds, false);
        var g = e.Graphics; if (g is null) return;
        int x = e.CellBounds.Left + e.CellBounds.Width / 2, y = e.CellBounds.Top + e.CellBounds.Height / 2;
        var old = g.SmoothingMode; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 2f);
        g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
        if (active) g.DrawLines(pen, new[] { new Point(x - 5, y), new Point(x - 1, y + 4), new Point(x + 6, y - 4) });
        else if (bad) { g.DrawLine(pen, x - 4, y - 4, x + 4, y + 4); g.DrawLine(pen, x + 4, y - 4, x - 4, y + 4); }
        else g.DrawLines(pen, new[] { new Point(x, y - 5), new Point(x, y), new Point(x + 4, y + 2) });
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
            _filter.ConfigureReportFilters(_groups, ReportLayout.IsOperational(_kind)); _filter.ApplyTheme(); _canExport = _permissions.Can(RolePermission.ReportsExport);
            _header.SubtitleText = $"{_source.Title} · Review and export report records.";
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); if (!IsDisposed) { _failed = true; _source = null; _summary.SetUnavailable(); _status.Text = "Unable to load report records."; _empty.Configure(CatalogEmptyKind.LoadFailed, false, "record", "records"); _empty.Visible = true; _empty.BringToFront(); } }
        finally { _busy = false; if (!IsDisposed) { if (_source is not null) Changed(); else UpdateActions(); } }
    }
    private void UpdateDateCaptions()
    {
        _from.Text = "From: " + (_fromDate?.ToString("MMM dd, yy") ?? "Any date");
        _to.Text = "To: " + (_toDate?.ToString("MMM dd, yy") ?? "Any date");
    }
    private void ClearDates() { _fromDate = _toDate = null; UpdateDateCaptions(); Changed(); }
    private void PickDate(bool from)
    {
        if (_busy) return;
        // Keep both ends inclusive; either end may still be cleared.
        using var dialog = new ThemedBirthDateDialog(
            (from ? _fromDate : _toDate) ?? DateTime.Today, true,
            minimumDate: from ? null : _fromDate,
            maximumDate: from ? _toDate : null);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        if (from) _fromDate = dialog.SelectedDate; else _toDate = dialog.SelectedDate;
        UpdateDateCaptions(); Changed();
    }
    private CatalogReportQuery Query()
    {
        bool hasDates = ReportLayout.HasDates(_kind); var from = hasDates ? _fromDate : null; var to = hasDates ? _toDate : null;
        _dateValid = !hasDates || !from.HasValue || !to.HasValue || from <= to;
        return new(_kind, _search.Text.Trim(), ReportLayout.IsOperational(_kind) || _filter.StatusIndex == 1, _filter.ReportGroupIndex > 0 && _filter.ReportGroupIndex <= _groups.Length ? _groups[_filter.ReportGroupIndex - 1] : null, from, to, _kind == CatalogReportKind.LoanHistory && _dateBasis.SelectedIndex == 1);
    }
    private IEnumerable<CatalogReportRow> Sort(IEnumerable<CatalogReportRow> rows) => _sortIndex switch
    {
        1 => rows.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.BookId),
        2 => rows.OrderByDescending(r => r.Title, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.BookId),
        3 => ReportLayout.IsOperational(_kind) ? rows.OrderBy(r => r.Operational!.Id) : rows.OrderBy(r => r.Isbn, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.BookId),
        _ => rows.OrderBy(r => r.Group, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.BookId)
    };
    private void Changed()
    {
        if (_busy || _source is null || IsDisposed) return; _page = 1; var q = Query();
        var eligible = _source.Rows.Where(r => q.IncludeArchived || r.Active).ToArray();
        if (!_dateValid) { _preview = null; _grid.Rows.Clear(); _summary.SetUnavailable(); _status.Text = "From date must not be after To date."; _count.Text = "Showing 0–0 of 0"; _pageLabel.Text = "1 / 1"; _empty.Visible = false; UpdateActions(); return; }
        var matching = eligible.Where(r => ReportLayout.Matches(r, q));
        _preview = _source with { Query = q, Rows = Sort(matching).ToArray() };
        var metrics = ReportLayout.Summary(_preview);
        if (_kind == CatalogReportKind.FinesPayments) { var cards = _summary.Controls.OfType<ModuleSummaryCard>().ToArray(); for (int i = 0; i < metrics.Length; i++) cards[i].SetDisplay("₱" + ReportLayout.FormatMetric(_kind, metrics[i])); }
        else _summary.SetValues(metrics.Select(x => (long)x).ToArray());
        _status.Text = _preview.Rows.Count == 0 ? "No matching records." : $"{_preview.Rows.Count} of {eligible.Length} records match.";
        var chips = new List<(string Text, Action Remove)>(); if (q.IncludeArchived && !ReportLayout.IsOperational(_kind)) chips.Add(("Include archived", _filter.ClearStatus)); if (q.Group is not null) chips.Add(("Group: " + q.Group, _filter.ClearReportGroup));
        if (q.From.HasValue || q.To.HasValue) chips.Add(($"{ReportLayout.DateCaption(q)}: {q.From:yyyy-MM-dd} – {q.To:yyyy-MM-dd}", () => { ClearDates(); }));
        CatalogToolbarChrome.ShowChips(_catalog, _chips, chips, () => { ClearDates(); _filter.ClearFilters(); });
        _empty.Visible = _preview.Rows.Count == 0; if (_empty.Visible) { _empty.Configure(eligible.Length == 0 ? CatalogEmptyKind.NoRecords : q.Search.Length > 0 ? CatalogEmptyKind.NoSearchResults : CatalogEmptyKind.NoFilterResults, false, "record", "records", ReportLayout.IsOperational(_kind) ? "ID, title, ISBN or status" : "title, ISBN, author, category or condition"); _empty.BringToFront(); }
        RenderPage();
    }
    private void RenderPage()
    {
        if (IsDisposed) return; _grid.Rows.Clear(); if (!ReportLayout.IsOperational(_kind))
        {
            _grid.Columns[0].Visible = _kind != CatalogReportKind.AllBooks;
            _grid.Columns[0].HeaderText = _kind switch { CatalogReportKind.ByCategory => "Category", CatalogReportKind.ByAuthor => "Author", CatalogReportKind.ByCondition => "Condition", _ => "Group" };
            if (_grid.Columns["Category(s)"] is { } category) category.Visible = _kind != CatalogReportKind.ByCategory;
            if (_grid.Columns["Condition"] is { } condition) condition.Visible = _kind != CatalogReportKind.ByCondition;
            if (_grid.Columns["Author(s)"] is { } author) author.Visible = _kind != CatalogReportKind.ByAuthor;
        }
        int total = _preview?.Rows.Count ?? 0; _page = Math.Clamp(_page, 1, PageCount); int start = (_page - 1) * PageSize;
        if (_preview is not null) foreach (var r in _preview.Rows.Skip(start).Take(PageSize)) _grid.Rows.Add((r.Operational?.Cells ?? CatalogReportDocument.Values(r)).Cast<object>().ToArray());
        _count.Text = $"Showing {(total == 0 ? 0 : start + 1)}–{Math.Min(start + PageSize, total)} of {total}"; _pageLabel.Text = $"{_page} / {PageCount}"; _grid.ClearRowSelection(); UpdateActions();
    }
    private void UpdateActions()
    {
        foreach (var b in _tabs.Values) b.Enabled = !_busy; _family.Enabled = !_busy; _from.Enabled = _to.Enabled = _dateBasis.Enabled = !_busy && _source is not null;
        _search.Enabled = _filter.Enabled = _sort.Enabled = _size.Enabled = !_busy && _source is not null;
        _prev.Enabled = !_busy && _page > 1; _next.Enabled = !_busy && _page < PageCount;
        _pdf.Visible = _canExport; _pdf.Enabled = !_busy && _dateValid && _canExport && _preview is not null && _preview.Rows.Count > 0;
        if (_toolbar.ColumnStyles.Count >= 4) _toolbar.ColumnStyles[_toolbar.ColumnStyles.Count - 1].Width = _canExport ? 160 : 0;
    }
    private async Task ExportAsync()
    {
        if (_busy || _preview is null || !_canExport || !_dateValid) return;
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
        foreach (var b in new[] { _prev, _next, _pdf, _from, _to }) { b.Font = Theme.BodyStrong; SemanticActionStyle.Apply(b, b == _pdf ? SemanticAction.Accent : SemanticAction.Neutral); }
        _dateLabel.Font = Theme.Caption; _dateLabel.ForeColor = c.TextMuted; _family.ApplyTheme(); _dateBasis.ApplyTheme(); _header.ApplyTheme(); _filter.ApplyTheme(); _sort.ApplyTheme(); _size.ApplyTheme(); _grid.ApplyTheme(); _grid.ClearRowSelection();
    }
    protected override void Dispose(bool disposing) { if (disposing) { _resizeTimer.Stop(); _resizeTimer.Dispose(); _tips.Dispose(); } base.Dispose(disposing); }
}
