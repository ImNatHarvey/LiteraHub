using System.Drawing.Drawing2D;
using System.Globalization;
using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class StaffCirculationPage : ThemedUserControl
{
    private enum Area { Requests, Renewals, Fines }
    private sealed record Row(int Id, string Student, string Title, string Reference, string Status, DateTime Date, object Source);
    private readonly IBookRequestRepository _requests;
    private readonly IRenewalRepository _renewals;
    private readonly IFineRepository _fines;
    private readonly IPermissionService _permissions;
    private readonly TableLayoutPanel _list = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(16) };
    private readonly DetailsPageHeader _header = new() { HeadingText = "Manage Circulation", AlignBackToRightEdge = true };
    private ModuleSummaryCardStrip _summary = new();
    private readonly Panel _results = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly CatalogEmptyState _empty = new();
    private readonly ThemedDataGridView _grid = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly ThemedSearchBox _search = new() { Placeholder = "Search ID, student, book or status...", Dock = DockStyle.Fill };
    private readonly ThemedStudentsFilterSort _filter = new(false, true);
    private readonly CatalogSortButton _sort = new();
    private readonly CatalogFilterChips _chips = new();
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _count = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _pageLabel = new() { Size = new Size(64, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _rowsLabel = new() { Text = "Rows:", Size = new Size(42, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly ThemedFilterDropdown _size = new(new[] { "10", "25", "50", "100" }) { Size = new Size(68, 32) };
    private readonly CenteredIconButton _prev = ButtonOf("‹", 36), _next = ButtonOf("›", 36), _reload = ButtonOf("", 48);
    private readonly CenteredIconButton[] _tabs = { ButtonOf("Requests & Reservations", 200), ButtonOf("Renewals", 140), ButtonOf("Fines", 140) };
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private readonly System.Windows.Forms.Timer _hover = new() { Interval = 450 };
    private List<Row> _rows = new();
    private Area _area;
    private bool _busy, _loaded, _failed;
    private int _page = 1, _sortIndex, _hoverRow = -1, _hoverColumn = -1;
    private LoanEditorPage? _editor;
    public bool IsBusy => _busy;
    public event EventHandler? BackRequested;
    private int PageSize => new[] { 10, 25, 50, 100 }[_size.SelectedIndex];
    private static CenteredIconButton ButtonOf(string text, int width) => new() { Text = text, TextOnly = true, Size = new Size(width, 32), Cursor = Cursors.Hand };
    private static string Friendly(string s) => s == "PickedUp" ? "Picked Up" : s;
    private static string Date(DateTime? d) => d?.ToString("MMM dd, yyyy", CultureInfo.InvariantCulture) ?? "—";
    private static string Stamp(DateTime? d) => d.HasValue ? d.Value.ToString("MMM dd, yyyy HH:mm", CultureInfo.InvariantCulture) + " UTC" : "—";
    private static string Money(decimal value) => "₱" + value.ToString("N2", CultureInfo.InvariantCulture);
    private bool CanManageRequests => _permissions.Can(RolePermission.BorrowReturnManageRequests);
    private bool CanReviewRenewals => _permissions.Can(RolePermission.BorrowReturnReviewRenewals);

    public StaffCirculationPage(IBookRequestRepository requests, IRenewalRepository renewals, IFineRepository fines, IPermissionService permissions, string? initialAlert = null)
    {
        _requests = requests; _renewals = renewals; _fines = fines; _permissions = permissions;
        _header.SubtitleText = "Review requests, reservation pickup, renewals and outstanding fines.";
        _header.BackRequested += (_, _) => { if (!_busy) BackRequested?.Invoke(this, EventArgs.Empty); };
        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 98, 56, ModuleSummaryCardStrip.PreferredRowHeight, 56, 36, 0, 60 })
            _list.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, h));
        var tabs = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        for (int i = 0; i < _tabs.Length; i++) { int n = i; _tabs[i].TextOnly = false; _tabs[i].IconSize = 16; _tabs[i].IconChar = i switch { 0 => IconChar.Book, 1 => IconChar.SyncAlt, _ => IconChar.Coins }; _tabs[i].Height = 48; _tabs[i].Margin = new Padding(0, 4, 8, 4); tabs.Controls.Add(_tabs[i]); _tabs[i].Click += async (_, _) => { if (!_busy && _area != (Area)n) { _area = (Area)n; ConfigureArea(); await ReloadAsync(); } }; }
        // The shared toolbar contract expects its status row immediately after the toolbar.
        // A nested catalog layout retains this contract without changing the top-level header/tabs.
        var catalog = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty };
        catalog.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 0, ModuleSummaryCardStrip.PreferredRowHeight, 56, 36, 0, 60 })
            catalog.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, h));
        catalog.RowStyles[0].SizeType = SizeType.Absolute; catalog.RowStyles[0].Height = 0;
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
        _reload.TextOnly = false; _reload.IconChar = IconChar.SyncAlt; _reload.IconSize = 16; _reload.AccessibleName = "Reload circulation records";
        catalog.Controls.Add(_summary, 0, 1); catalog.Controls.Add(toolbar, 0, 2); catalog.Controls.Add(_status, 0, 3);
        _results.Controls.Add(_grid); _results.Controls.Add(_empty); _empty.BringToFront(); catalog.Controls.Add(_results, 0, 4);
        var paging = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 12, 0, 0) };
        paging.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); paging.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); paging.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        right.Controls.AddRange(new Control[] { _next, _pageLabel, _prev, _size, _rowsLabel }); foreach (Control control in right.Controls) control.Margin = new Padding(4, 8, 0, 0);
        paging.Controls.Add(_count, 0, 0); paging.Controls.Add(right, 1, 0); catalog.Controls.Add(paging, 0, 5);
        _list.RowCount = 3; _list.RowStyles.Clear(); _list.RowStyles.Add(new RowStyle(SizeType.Absolute, 98)); _list.RowStyles.Add(new RowStyle(SizeType.Absolute, 56)); _list.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _list.Controls.Add(_header, 0, 0); _list.Controls.Add(tabs, 0, 1); _list.Controls.Add(catalog, 0, 2); Controls.Add(_list);
        void Toolbar() { bool compact = ClientSize.Width < 590; CatalogToolbarChrome.Install(catalog, toolbar, _status, _search, _filter, _reload, _sort, _chips, compact, true); toolbar.ColumnStyles[3].Width = compact ? 38 : 48; }
        _reload.Dock = DockStyle.Fill; _reload.Margin = new Padding(0, 4, 0, 4); _search.Margin = new Padding(0, 4, 8, 4);
        Toolbar(); bool lastCompact = ClientSize.Width < 590; Resize += (_, _) => { bool compact = ClientSize.Width < 590; if (compact != lastCompact) { lastCompact = compact; Toolbar(); } };
        _sort.Configure(new[] { "Newest First", "Oldest First / Queue Order", "Book Title A–Z", "Student ID A–Z" }, () => _sortIndex, i => { _sortIndex = i; Changed(); });
        _search.TextChanged += (_, _) => Changed(); _filter.SelectionChanged += (_, _) => Changed(); _size.SelectedIndexChanged += (_, _) => Changed();
        _prev.Click += (_, _) => { if (_page > 1) { _page--; Render(); } }; _next.Click += (_, _) => { _page++; Render(); }; _reload.Click += async (_, _) => await ReloadAsync();
        _empty.ActionRequested += async (_, _) => { if (_busy) return; if (_failed) await ReloadAsync(); else if (!string.IsNullOrWhiteSpace(_search.Text)) _search.Text = ""; else _filter.ClearFilters(); };
        _grid.ReadOnlyDisplayMode = true; _grid.ShowCellToolTips = false;
        _grid.DataBindingComplete += (_, _) => { _grid.ClearRowSelection(); ClearHover(); }; _grid.CellPainting += PaintCell;
        _grid.CellMouseUp += async (_, e) => { if (e.Button == MouseButtons.Left && e.RowIndex >= 0 && e.ColumnIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == "Actions" && _grid.Rows[e.RowIndex].DataBoundItem is Row row) await OpenDetailsAsync(row); };
        _grid.MouseMove += (_, e) => { var h = _grid.HitTest(e.X, e.Y); if (h.Type != DataGridViewHitTestType.Cell || h.RowIndex < 0 || h.ColumnIndex < 0 || _grid.Columns[h.ColumnIndex].Name is not ("Status" or "Actions")) { ClearHover(); return; } if (h.RowIndex == _hoverRow && h.ColumnIndex == _hoverColumn) return; ClearHover(); _hoverRow = h.RowIndex; _hoverColumn = h.ColumnIndex; _grid.Cursor = _grid.Columns[h.ColumnIndex].Name == "Actions" ? Cursors.Hand : Cursors.Default; _hover.Start(); };
        _grid.MouseLeave += (_, _) => ClearHover(); _grid.Scroll += (_, _) => ClearHover();
        _hover.Tick += (_, _) => { _hover.Stop(); if (_hoverRow < 0 || _hoverRow >= _grid.Rows.Count || _hoverColumn < 0 || _hoverColumn >= _grid.Columns.Count || _grid.Rows[_hoverRow].DataBoundItem is not Row row) return; var p = _grid.PointToClient(Control.MousePosition); var h = _grid.HitTest(p.X, p.Y); if (h.RowIndex != _hoverRow || h.ColumnIndex != _hoverColumn) return; var rect = _grid.GetCellDisplayRectangle(_hoverColumn, _hoverRow, false); _tips.Show(_grid.Columns[_hoverColumn].Name == "Actions" ? "View Details" : row.Status, _grid, rect.Left + rect.Width / 2, rect.Bottom + 3, 2500); };
        _tips.SetToolTip(_reload, "Reload records"); _tips.SetToolTip(_filter, "Filter");
        if (initialAlert == "pending-renewals") _area = Area.Renewals;
        ConfigureArea();
        if (initialAlert is "pending-requests" or "pending-renewals") _filter.SetStatusIndex(1);
        ApplyTheme();
    }
    protected override async void OnLoad(EventArgs e) { base.OnLoad(e); await ReloadAsync(); }
    private string PrimaryStatus => _area == Area.Fines ? "Outstanding" : "Pending";
    private string SecondaryStatus => _area == Area.Requests ? "Ready" : _area == Area.Renewals ? "Approved" : "Settled";
    private void ConfigureArea()
    {
        _loaded = false; _rows.Clear(); _grid.DataSource = null; _page = 1; _sortIndex = 0; _search.Text = "";
        if (_summary.Parent is TableLayoutPanel host)
        {
            host.Controls.Remove(_summary); _summary.Dispose(); _summary = new ModuleSummaryCardStrip();
            _summary.Add("Total Records", IconChar.Book, () => SelectStatus("All"));
            _summary.Add(PrimaryStatus, IconChar.Clock, () => SelectStatus(PrimaryStatus));
            _summary.Add(SecondaryStatus, IconChar.CheckCircle, () => SelectStatus(SecondaryStatus));
            host.Controls.Add(_summary, 0, 1);
        }
        _filter.ConfigureStatuses(_area switch { Area.Requests => new[] { "All", "Pending", "Ready", "Picked Up", "Rejected", "Cancelled", "Expired" }, Area.Renewals => new[] { "All", "Pending", "Approved", "Rejected", "Cancelled" }, _ => new[] { "All", "Outstanding", "Settled" } });
        _grid.Columns.Clear(); AddColumn("Id", _area == Area.Requests ? "Request ID" : _area == Area.Renewals ? "Renewal ID" : "Fine ID", 12, 80); AddColumn("Student", _area == Area.Renewals ? "Student Record ID" : "Student ID", 20, 100); AddColumn("Title", "Book Title", 33, 130); AddColumn("Reference", _area == Area.Requests ? "Copy ID" : _area == Area.Renewals ? "Loan ID" : "Balance", 18, 90); AddColumn("Date", _area == Area.Fines ? "Assessed" : "Submitted", 17, 95, "MMM dd, yyyy"); AddFixed("Status", "Status", 90); AddFixed("Actions", "", 55);
        _header.SubtitleText = _area switch { Area.Requests => "Pending requests form the reservation queue. Ready requests hold a specific copy.", Area.Renewals => "Review pending extensions; the server enforces eligibility and queue priority.", _ => "Review assessed fines and record authorized payments or waivers." };
        ApplyTheme();
    }
    private void AddColumn(string property, string title, float weight, int min, string? format = null) { var c = new DataGridViewTextBoxColumn { Name = property, DataPropertyName = property, HeaderText = title, FillWeight = weight, MinimumWidth = min, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable }; if (format is not null) c.DefaultCellStyle.Format = format; _grid.Columns.Add(c); }
    private void AddFixed(string name, string title, int width) { var c = new DataGridViewTextBoxColumn { Name = name, HeaderText = title, Width = width, MinimumWidth = width, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, SortMode = DataGridViewColumnSortMode.NotSortable }; c.HeaderCell.Style.Alignment = c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; c.HeaderCell.Style.Padding = c.DefaultCellStyle.Padding = Padding.Empty; _grid.Columns.Add(c); }
    private void Changed() { _page = 1; if (_loaded && !_busy) Render(); }
    private void SelectStatus(string status) { if (_busy) return; int i = Array.IndexOf(_filter.StatusOptions, status); if (i >= 0) _filter.SetStatusIndex(_filter.StatusIndex == i ? 0 : i); }
    private static async Task<List<T>> ReadAllAsync<T>(Func<int, int, Task<IReadOnlyList<T>>> read, Func<T, int> key)
    {
        var result = new List<T>(); var seen = new HashSet<int>();
        for (int page = 1; ; page++) { var rows = await read(page, 100); foreach (var row in rows) { if (!seen.Add(key(row))) throw new InvalidOperationException("Records changed during loading. Retry to refresh the list."); result.Add(row); } if (rows.Count < 100) return result; }
    }
    private async Task ReloadAsync()
    {
        if (_busy || IsDisposed || _editor is not null) return; _busy = true; _failed = false; _loaded = false; _empty.Visible = false; _summary.SetLoading(); _status.Text = "Loading records…"; UpdateActions();
        try
        {
            _permissions.Demand(RolePermission.BorrowReturnView);
            _rows = _area switch
            {
                Area.Requests => (await ReadAllAsync<BookRequestRow>(_requests.GetRequestsAsync, x => x.RequestId)).Select(x => new Row(x.RequestId, x.StudentNo, x.Title, x.CopyId.HasValue ? $"CPY-{x.CopyId.Value:D8}" : "—", Friendly(x.Status), x.SubmittedAt, x)).ToList(),
                Area.Renewals => (await ReadAllAsync<RenewalRow>(_renewals.GetRenewalsAsync, x => x.RenewalId)).Select(x => new Row(x.RenewalId, x.StudentId.ToString(), x.Title, x.BorrowId.ToString(), Friendly(x.Status), x.SubmittedAt, x)).ToList(),
                _ => (await ReadAllAsync<FineRow>((p, s) => _fines.GetFinesAsync(null, p, s), x => x.FineId)).Select(x => new Row(x.FineId, x.StudentNo, x.Title, Money(x.Balance), x.Balance > 0 ? "Outstanding" : "Settled", x.AssessedAt, x)).ToList()
            };
            if (IsDisposed) return; _loaded = true;
        }
        catch (Exception ex) { if (!IsDisposed) { _rows.Clear(); _grid.DataSource = null; _failed = true; _summary.SetUnavailable(); _status.Text = "Unable to load circulation records."; _count.Text = "Showing 0–0 of 0"; _pageLabel.Text = "1 / 1"; _empty.Configure(CatalogEmptyKind.LoadFailed, false, "record", "records"); _empty.Visible = true; _empty.BringToFront(); } System.Diagnostics.Debug.WriteLine(ex); }
        finally { _busy = false; if (!IsDisposed) { if (_loaded) Render(); else UpdateActions(); } }
    }
    private void Render()
    {
        if (!_loaded || IsDisposed) return; string q = _search.Text.Trim(); string selected = _filter.StatusOptions[_filter.StatusIndex];
        var filtered = _rows.Where(r => (selected == "All" || r.Status == selected) && (q.Length == 0 || new[] { r.Id.ToString(), r.Student, r.Title, r.Reference, r.Status }.Any(s => s.Contains(q, StringComparison.OrdinalIgnoreCase))));
        var sorted = (_sortIndex switch { 1 => filtered.OrderBy(r => r.Date).ThenBy(r => r.Id), 2 => filtered.OrderBy(r => r.Title).ThenBy(r => r.Id), 3 => filtered.OrderBy(r => r.Student).ThenBy(r => r.Id), _ => filtered.OrderByDescending(r => r.Date).ThenByDescending(r => r.Id) }).ToList();
        int total = sorted.Count, pages = Math.Max(1, (total + PageSize - 1) / PageSize); _page = Math.Clamp(_page, 1, pages); _grid.DataSource = sorted.Skip((_page - 1) * PageSize).Take(PageSize).ToList();
        _summary.SetValues(_rows.Count, _rows.Count(r => r.Status == PrimaryStatus), _rows.Count(r => r.Status == SecondaryStatus)); _summary.SetSelected(selected == "All" ? 0 : selected == PrimaryStatus ? 1 : selected == SecondaryStatus ? 2 : -1);
        _status.Text = total == 0 ? "No matching records." : $"{total} of {_rows.Count} records match."; _count.Text = $"Showing {(total == 0 ? 0 : (_page - 1) * PageSize + 1)}–{Math.Min(total, _page * PageSize)} of {total}"; _pageLabel.Text = $"{_page} / {pages}";
        var chips = new List<(string Text, Action Remove)>(); if (selected != "All") chips.Add(("Status: " + selected, _filter.ClearFilters));
        CatalogToolbarChrome.ShowChips((TableLayoutPanel)_summary.Parent!, _chips, chips, _filter.ClearFilters);
        _empty.Visible = total == 0; if (total == 0) { _empty.Configure(_rows.Count == 0 ? CatalogEmptyKind.NoRecords : q.Length > 0 ? CatalogEmptyKind.NoSearchResults : CatalogEmptyKind.NoFilterResults, false, "record", "records", "ID, student, book or status"); _empty.BringToFront(); }
        UpdateActions(); _prev.Enabled = !_busy && _page > 1; _next.Enabled = !_busy && _page < pages;
    }
    private void UpdateActions() { foreach (var tab in _tabs) tab.Enabled = !_busy; _header.BackEnabled = !_busy; _reload.Enabled = !_busy; _grid.Enabled = !_busy; _filter.Enabled = !_busy; _sort.Enabled = !_busy; _search.Enabled = !_busy; _size.Enabled = !_busy; _prev.Enabled = _next.Enabled = false; }
    private void ClearHover() { _hover.Stop(); _tips.Hide(_grid); _hoverRow = _hoverColumn = -1; if (!IsDisposed) _grid.Cursor = Cursors.Default; }
    private void PaintCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || _grid.Rows[e.RowIndex].DataBoundItem is not Row row) return; string name = _grid.Columns[e.ColumnIndex].Name; if (name is not ("Status" or "Actions")) return;
        e.PaintBackground(e.CellBounds, false); var g = e.Graphics; if (g is null) return; var c = Theme.Colors; int x = e.CellBounds.Left + e.CellBounds.Width / 2, y = e.CellBounds.Top + e.CellBounds.Height / 2;
        bool good = row.Status is "Approved" or "Picked Up" or "Settled";
        bool ready = row.Status == "Ready";
        bool waiting = row.Status is "Pending" or "Outstanding";
        Color waitingColor = Theme.Mode == ThemeMode.Dark ? Color.FromArgb(251, 191, 100) : Color.FromArgb(154, 77, 0);
        Color color = name == "Actions" ? c.Accent : good ? c.PillGoodText : ready ? c.Accent : waiting ? waitingColor : c.Danger;
        var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias; using var pen = new Pen(color, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (name == "Actions") g.DrawLines(pen, new[] { new Point(x - 4, y - 7), new Point(x + 3, y), new Point(x - 4, y + 7) });
        else if (good)
        {
            g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
            g.DrawLines(pen, new[] { new Point(x - 5, y), new Point(x - 1, y + 4), new Point(x + 6, y - 4) });
        }
        else if (ready)
        {
            g.DrawRectangle(pen, x - 8, y - 8, 16, 16);
            g.DrawLines(pen, new[] { new Point(x - 4, y), new Point(x - 1, y + 3), new Point(x + 5, y - 4) });
        }
        else if (waiting)
        {
            g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
            g.DrawLines(pen, new[] { new Point(x, y - 5), new Point(x, y), new Point(x + 4, y + 2) });
        }
        else
        {
            g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
            g.DrawLine(pen, x - 4, y - 4, x + 4, y + 4);
            g.DrawLine(pen, x + 4, y - 4, x - 4, y + 4);
        }
        g.SmoothingMode = old; e.Handled = true;
    }
    private async Task OpenDetailsAsync(Row row)
    {
        if (_busy || _editor is not null) return; _busy = true; UpdateActions(); ClearHover(); LoanEditorPage? page = null;
        try
        {
            _permissions.Demand(RolePermission.BorrowReturnView);
            page = new LoanEditorPage(_area == Area.Requests ? "Request Details" : _area == Area.Renewals ? "Renewal Details" : "Fine Details", $"#{row.Id} · {row.Status}");
            switch (row.Source)
            {
                case BookRequestRow request: BuildRequest(page, request); break;
                case RenewalRow renewal: BuildRenewal(page, renewal); break;
                case FineRow fine: var ledger = await _fines.GetFineLedgerAsync(fine.FineId); if (IsDisposed) { page.Dispose(); return; } BuildFine(page, fine, ledger); break;
            }
            _editor = page; page.Dock = DockStyle.Fill; Controls.Add(page); page.BringToFront(); _list.Visible = false;
            page.BackRequested += (_, _) => { if (!_busy) CloseDetails(); };
            page.Execute = async action => { if (_busy) return; _busy = true; page.SetBusy(true); try { await action(); } catch (Exception ex) { if (!IsDisposed) ShowError(ex); } finally { _busy = false; if (!page.IsDisposed) page.SetBusy(false); if (!IsDisposed && _editor is null) await ReloadAsync(); } };
        }
        catch (Exception ex) { page?.Dispose(); if (!IsDisposed) ShowError(ex); }
        finally { _busy = false; if (!IsDisposed) { if (_editor is null && _loaded) Render(); else UpdateActions(); } }
    }
    private void BuildRequest(LoanEditorPage page, BookRequestRow row)
    {
        page.AddCard("Request Information", IconChar.Book, new[] { ("Request ID", row.RequestId.ToString()), ("Student ID", row.StudentNo), ("Book Title", row.Title), ("Status", Friendly(row.Status)), ("Physical Copy", row.CopyId.HasValue ? $"CPY-{row.CopyId.Value:D8}" : "Not Allocated"), ("Loan ID", row.BorrowId?.ToString() ?? "—") });
        page.AddCard("Schedule", IconChar.Clock, new[] { ("Submitted", Stamp(row.SubmittedAt)), ("Request Deadline", Stamp(row.PendingUntil)), ("Pickup Deadline", Stamp(row.PickupUntil)), ("Reviewed", Stamp(row.ReviewedAt)), ("Closed", Stamp(row.ClosedAt)) });
        if (!CanManageRequests || row.Status is not ("Pending" or "Ready"))
        {
            page.AddCard("Transaction Outcome", IconChar.CheckCircle, new[] { ("Status", Friendly(row.Status)), ("Reviewed", Stamp(row.ReviewedAt)), ("Closed", Stamp(row.ClosedAt)), ("Next Action", row.Status is "Pending" or "Ready" ? "Authorized staff review required" : "No further action") });
            return;
        }
        var choices = new List<(int Id, string Text)>(); bool expired = (row.Status == "Pending" ? row.PendingUntil : row.PickupUntil ?? DateTime.MaxValue) <= DateTime.UtcNow;
        if (expired) choices.Add((5, "Expire Request")); else if (row.Status == "Pending") { choices.Add((1, "Approve / Reserve Copy")); choices.Add((2, "Reject Request")); } else choices.Add((3, "Confirm Pickup")); choices.Add((4, "Cancel Request"));
        var picker = page.AddPicker("Choose Action", IconChar.CheckCircle, choices, showSearch: false); var remarks = row.Status == "Ready" && !expired ? page.AddRemarks() : null;
        page.SetAction("Confirm Action", async () => {
            if (picker.SelectedId is not int action) return; string label = choices.First(c => c.Id == action).Text; string message = action == 3 ? $"Verify the student and physical copy CPY-{row.CopyId:D8} in person before confirming pickup." : $"{label} for request #{row.RequestId}?"; if (!ThemedMessageDialog.Confirm(FindForm(), label, message, action is 2 or 4 or 5, "Confirm")) return;
            switch (action) { case 1: await _requests.ApproveRequestAsync(row.RequestId); break; case 2: await _requests.RejectRequestAsync(row.RequestId); break; case 3: await _requests.PickupAsync(row.RequestId, remarks?.Text); break; case 4: await _requests.CancelRequestAsync(row.RequestId); break; case 5: await _requests.ExpireRequestAsync(row.RequestId); break; }
            Complete("Request updated successfully.");
        }); page.RequireSelection(() => picker.SelectedId.HasValue, picker);
    }
    private void BuildRenewal(LoanEditorPage page, RenewalRow row)
    {
        page.AddCard("Renewal Information", IconChar.Book, new[] { ("Renewal ID", row.RenewalId.ToString()), ("Loan ID", row.BorrowId.ToString()), ("Student Record ID", row.StudentId.ToString()), ("Book Title", row.Title), ("Status", Friendly(row.Status)) });
        page.AddCard("Extension", IconChar.Clock, new[] { ("Original Due Date", Date(row.OriginalDueDate)), ("Extension Days", row.ExtensionDays.ToString()), ("New Due Date", Date(row.NewDueDate)), ("Submitted", Stamp(row.SubmittedAt)), ("Reviewed", Stamp(row.ReviewedAt)) });
        if (!CanReviewRenewals || row.Status != "Pending")
        {
            page.AddCard("Transaction Outcome", IconChar.CheckCircle, new[] { ("Status", Friendly(row.Status)), ("Reviewed", Stamp(row.ReviewedAt)), ("New Due Date", Date(row.NewDueDate)), ("Next Action", row.Status == "Pending" ? "Authorized staff review required" : "No further action") });
            return;
        }
        var picker = page.AddPicker("Choose Action", IconChar.CheckCircle, new[] { (1, "Approve Renewal"), (2, "Reject Renewal") }, showSearch: false);
        page.SetAction("Confirm Action", async () => { if (picker.SelectedId is not int id) return; bool approve = id == 1; if (!ThemedMessageDialog.Confirm(FindForm(), approve ? "Approve Renewal" : "Reject Renewal", $"Review renewal #{row.RenewalId}?", !approve, "Confirm")) return; await _renewals.ReviewRenewalAsync(row.RenewalId, approve); Complete("Renewal reviewed successfully."); }); page.RequireSelection(() => picker.SelectedId.HasValue, picker);
    }
    private void BuildFine(LoanEditorPage page, FineRow row, IReadOnlyList<FineLedgerRow> ledger)
    {
        page.AddCard("Fine Information", IconChar.Book, new[] { ("Fine ID", row.FineId.ToString()), ("Loan ID", row.BorrowId.ToString()), ("Student ID", row.StudentNo), ("Book Title", row.Title), ("Chargeable Days", row.ChargeableDays.ToString()), ("Daily Rate", Money(row.DailyRate)) });
        page.AddCard("Balance", IconChar.CheckCircle, new[] { ("Assessed", Money(row.Amount)), ("Paid", Money(row.Paid)), ("Waived", Money(row.Waived)), ("Outstanding", Money(row.Balance)), ("Assessed Date", Stamp(row.AssessedAt)) });
        var history = new ThemedDataGridView { ReadOnlyDisplayMode = true, AutoGenerateColumns = false };
        foreach (var (property, title) in new[] { ("Kind", "Entry"), ("Amount", "Amount"), ("Reason", "Reason / Receipt"), ("ActorUserId", "Staff ID"), ("CreatedAt", "Date (UTC)") }) { var col = new DataGridViewTextBoxColumn { DataPropertyName = property, HeaderText = title, MinimumWidth = 65, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill }; if (property == "Amount") col.DefaultCellStyle.Format = "N2"; if (property == "CreatedAt") col.DefaultCellStyle.Format = "MMM dd, yyyy HH:mm"; history.Columns.Add(col); }
        history.DataSource = ledger.ToList();
        var choices = new List<(int Id, string Text)>(); if (row.Balance > 0 && _permissions.Can(RolePermission.BorrowReturnRecordPayment)) choices.Add((1, "Record Payment")); if (row.Balance > 0 && _permissions.Can(RolePermission.BorrowReturnWaiveFine)) choices.Add((2, "Record Waiver")); if (choices.Count == 0)
        {
            page.AddCard("Transaction Outcome", IconChar.CheckCircle, new[] { ("Status", row.Balance > 0 ? "Outstanding" : "Settled"), ("Outstanding", Money(row.Balance)), ("Ledger Entries", ledger.Count.ToString()) });
            page.AddSection("Payment & Waiver History", IconChar.Clock, history, 210);
            return;
        }
        var picker = page.AddPicker("Choose Action", IconChar.CheckCircle, choices, showSearch: false);
        var panel = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Margin = Padding.Empty }; panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); foreach (int h in new[] { 24, 40, 24, 40 }) panel.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
        var amount = new ThemedTextField { Dock = DockStyle.Fill, MaxLength = 20 }; var reason = new ThemedTextField { Dock = DockStyle.Fill, MaxLength = 250 };
        panel.Controls.Add(new Label { Text = "Amount (PHP)", Dock = DockStyle.Fill }, 0, 0); panel.Controls.Add(amount, 0, 1); panel.Controls.Add(new Label { Text = "Receipt Reference / Reason", Dock = DockStyle.Fill }, 0, 2); panel.Controls.Add(reason, 0, 3); page.AddSection("Entry Information", IconChar.Book, panel, 138);
        page.AddSection("Payment & Waiver History", IconChar.Clock, history, 210);
        Guid operation = Guid.NewGuid(); FineEntryInput? previous = null;
        page.SetAction("Record Entry", async () => { if (picker.SelectedId is not int id) return; if (!decimal.TryParse(amount.Text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out decimal value) || value <= 0 || decimal.Round(value, 2) != value || value > row.Balance || string.IsNullOrWhiteSpace(reason.Text)) throw new ArgumentException("Enter a positive amount up to the outstanding balance, with at most two decimal places, and a reason or receipt reference."); var input = new FineEntryInput(row.FineId, operation, id == 1 ? FineEntryKind.Payment : FineEntryKind.Waiver, value, reason.Text.Trim()); if (previous is not null && previous != input) throw new InvalidOperationException("An entry was already attempted. Reopen the fine and refresh its ledger before changing the amount or reason."); if (!ThemedMessageDialog.Confirm(FindForm(), id == 1 ? "Record Payment" : "Record Waiver", $"Record {Money(value)} against fine #{row.FineId}?", false, "Confirm")) return; previous = input; await _fines.RecordFineEntryAsync(input); Complete("Fine ledger entry recorded successfully."); }); page.RequireSelection(() => picker.SelectedId.HasValue, picker);
    }
    private void Complete(string message) { CloseDetails(); CatalogActionFeedback.Notify(this, message); }
    private void CloseDetails() { var old = _editor; _editor = null; _list.Visible = true; old?.Dispose(); if (!_busy && _loaded) Render(); }
    private void ShowError(Exception ex) { System.Diagnostics.Debug.WriteLine(ex); ThemedMessageDialog.ShowAlert(FindForm(), "Manage Circulation", ex is UnauthorizedAccessException ? "You do not have permission for this action." : ex is ArgumentException or InvalidOperationException ? ex.Message : "The operation could not be completed. Reopen the record and verify its current status before retrying.", true); }
    protected override void ApplyTheme() { base.ApplyTheme(); var c = Theme.Colors; _list.BackColor = c.Background; _status.ForeColor = _count.ForeColor = _rowsLabel.ForeColor = c.TextMuted; _pageLabel.ForeColor = c.Text; _status.Font = _rowsLabel.Font = Theme.Caption; _count.Font = _pageLabel.Font = Theme.Body; for (int i = 0; i < _tabs.Length; i++) { _tabs[i].Font = Theme.BodyStrong; SemanticActionStyle.Apply(_tabs[i], (int)_area == i ? SemanticAction.Accent : SemanticAction.Neutral); } foreach (var b in new[] { _prev, _next, _reload }) { b.Font = Theme.BodyStrong; SemanticActionStyle.Apply(b, SemanticAction.Neutral); } _header.ApplyTheme(); _filter.ApplyTheme(); _sort.ApplyTheme(); _size.ApplyTheme(); _grid.ApplyTheme(); _grid.ClearRowSelection(); }
    protected override void Dispose(bool disposing) { if (disposing) { _hover.Dispose(); _tips.Dispose(); } base.Dispose(disposing); }
}
