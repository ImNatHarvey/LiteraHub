using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class ActivityLogPage : ThemedUserControl
{
    private readonly ActivityLogRepository _repository;
    private readonly IPermissionService _permissions;
    private readonly TableLayoutPanel _list = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(16) };
    private readonly DetailsPageHeader _header = new() { HeadingText = "Activity Log", AlignBackToRightEdge = true };
    private readonly ModuleSummaryCardStrip _summary = new();
    private readonly ThemedSearchBox _search = new() { Placeholder = "Search actor, module, action or reference...", Dock = DockStyle.Fill, Margin = new Padding(0, 4, 8, 4) };
    private readonly ThemedStudentsFilterSort _filter = new(false, true);
    private readonly CatalogSortButton _sort = new();
    private readonly CatalogFilterChips _chips = new();
    private readonly ThemedFilterDropdown _module = new(new[] { "All modules" }), _action = new(new[] { "All actions" });
    private readonly ThemedFilterDropdown _size = new(new[] { "10", "25", "50", "100" }) { Size = new Size(68, 32) };
    private readonly CenteredIconButton _from = ButtonOf("From: Any date", 148), _to = ButtonOf("To: Any date", 148), _reload = ButtonOf("", 48), _prev = ButtonOf("‹", 36), _next = ButtonOf("›", 36);
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, _count = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, _pageLabel = new() { Size = new Size(64, 32), TextAlign = ContentAlignment.MiddleCenter }, _rowsLabel = new() { Text = "Rows:", Size = new Size(42, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly Panel _results = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly ThemedDataGridView _grid = new() { ReadOnlyDisplayMode = true };
    private readonly CatalogEmptyState _empty = new();
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private readonly System.Windows.Forms.Timer _hover = new() { Interval = 450 };
    private int _hoverRow = -1, _hoverColumn = -1;
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 250 };
    private string[] _modules = Array.Empty<string>(), _actions = Array.Empty<string>();
    private DateTime? _start, _end;
    private ActivityResult? _result;
    private int _page = 1, _sortIndex;
    private bool _busy, _pending, _setting, _loaded, _failed;
    private LoanEditorPage? _details;
    private int PageSize => new[] { 10, 25, 50, 100 }[Math.Clamp(_size.SelectedIndex, 0, 3)];
    private long PageCount => Math.Max(1, ((_result?.Totals.Total ?? 0) + PageSize - 1) / PageSize);
    private static CenteredIconButton ButtonOf(string text, int width) => new() { Text = text, TextOnly = true, Size = new Size(width, 32), Cursor = Cursors.Hand };
    public ActivityLogPage(ActivityLogRepository repository, IPermissionService permissions)
    {
        _repository = repository; _permissions = permissions;
        _header.SubtitleText = "Read-only history of library operations and security events.";
        foreach (var back in _header.Controls.OfType<DetailsPageHeader.DetailsBackButton>()) back.Visible = false;
        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 98, 56, ModuleSummaryCardStrip.PreferredRowHeight, 56, 36, 0, 60 }) _list.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, h));
        _list.Controls.Add(_header, 0, 0);
        var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        foreach (var c in new[] { _module, _action }) { c.Dock = DockStyle.None; c.AutoSize = false; c.Padding = Padding.Empty; c.TextAlign = ContentAlignment.MiddleCenter; c.Size = new Size(174, 48); c.Margin = new Padding(0, 4, 8, 4); filters.Controls.Add(c); }
        foreach (var c in new[] { _from, _to }) { c.Height = 48; c.Margin = new Padding(0, 4, 8, 4); c.TextOnly = false; c.IconChar = IconChar.Calendar; c.IconSize = 16; filters.Controls.Add(c); }
        _list.Controls.Add(filters, 0, 1);
        _summary.Add("Total Events", IconChar.List); _summary.Add("Successful", IconChar.CheckCircle); _summary.Add("Failed", IconChar.ExclamationCircle); _summary.Add("Denied", IconChar.Lock);
        _list.Controls.Add(_summary, 0, 2);
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
        _list.Controls.Add(toolbar, 0, 3); _list.Controls.Add(_status, 0, 4);
        _reload.TextOnly = false; _reload.IconChar = IconChar.SyncAlt; _reload.IconSize = 16; _reload.Dock = DockStyle.Fill; _reload.Margin = new Padding(0, 4, 0, 4);
        CatalogToolbarChrome.Install(_list, toolbar, _status, _search, _filter, _reload, _sort, _chips, false, true); toolbar.ColumnStyles[3].Width = 48;
        _results.Controls.Add(_grid); _results.Controls.Add(_empty); _empty.Visible = false; _list.Controls.Add(_results, 0, 5);
        var paging = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 12, 0, 0) };
        paging.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); paging.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); paging.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        right.Controls.AddRange(new Control[] { _next, _pageLabel, _prev, _size, _rowsLabel }); foreach (Control c in right.Controls) c.Margin = new Padding(4, 8, 0, 0);
        paging.Controls.Add(_count, 0, 0); paging.Controls.Add(right, 1, 0); _list.Controls.Add(paging, 0, 6); Controls.Add(_list);
        foreach (var (name, min, weight) in new[] { ("Date & Time", 155, 155), ("Actor", 130, 130), ("Module", 125, 125), ("Action", 160, 180), ("Reference", 85, 85), ("Outcome", 108, 108), ("Actions", 55, 55) })
        { var col = new DataGridViewTextBoxColumn { Name = name, HeaderText = name == "Actions" ? "" : name, MinimumWidth = min, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable }; col.HeaderCell.Style.Padding = new Padding(4, 0, 4, 0); if (name is "Outcome" or "Reference" or "Actions") { col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter; } if (name is "Outcome" or "Actions") { col.AutoSizeMode = DataGridViewAutoSizeColumnMode.None; col.Width = min; col.HeaderCell.Style.Padding = col.DefaultCellStyle.Padding = Padding.Empty; } else col.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; _grid.Columns.Add(col); }
        _filter.ConfigureStatuses(new[] { "All", "Success", "Failed", "Denied", "Unknown" });
        _sort.Configure(new[] { "Newest First", "Oldest First" }, () => _sortIndex, i => { _sortIndex = i; Changed(); });
        _search.TextChanged += (_, _) => Changed(); _filter.SelectionChanged += (_, _) => Changed(); _size.SelectedIndexChanged += (_, _) => Changed(); _module.SelectedIndexChanged += (_, _) => Changed(); _action.SelectedIndexChanged += (_, _) => Changed();
        _from.Click += (_, _) => PickDate(true); _to.Click += (_, _) => PickDate(false);
        _prev.Click += async (_, _) => { if (_page > 1) { _page--; await ReloadAsync(); } }; _next.Click += async (_, _) => { if (_page < PageCount) { _page++; await ReloadAsync(); } }; _reload.Click += async (_, _) => await ReloadAsync();
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await ReloadAsync(); };
        _empty.ActionRequested += async (_, _) => { if (_failed) await ReloadAsync(); else if (_search.Text.Length > 0) _search.Text = ""; else ClearFilters(); };
        _grid.CellPainting += PaintCell;
        _grid.ShowCellToolTips = false;
        _grid.CellMouseUp += async (_, e) => { if (e.Button == MouseButtons.Left && e.RowIndex >= 0 && e.RowIndex < _grid.Rows.Count && e.ColumnIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == "Actions" && _grid.Rows[e.RowIndex].Tag is ActivityRow row) { ClearHover(); await OpenDetailsAsync(row); } };
        _grid.MouseMove += (_, e) => { var h = _grid.HitTest(e.X, e.Y); if (h.Type != DataGridViewHitTestType.Cell || h.RowIndex < 0 || h.ColumnIndex < 0 || _grid.Columns[h.ColumnIndex].Name is not ("Outcome" or "Actions")) { ClearHover(); return; } if (h.RowIndex == _hoverRow && h.ColumnIndex == _hoverColumn) return; ClearHover(); _hoverRow = h.RowIndex; _hoverColumn = h.ColumnIndex; _grid.Cursor = _grid.Columns[h.ColumnIndex].Name == "Actions" ? Cursors.Hand : Cursors.Default; _hover.Start(); };
        _grid.MouseLeave += (_, _) => ClearHover(); _grid.Scroll += (_, _) => ClearHover(); _grid.SizeChanged += (_, _) => ClearHover();
        _hover.Tick += (_, _) => { _hover.Stop(); if (_hoverRow < 0 || _hoverRow >= _grid.Rows.Count || _hoverColumn < 0 || _hoverColumn >= _grid.Columns.Count || _grid.Rows[_hoverRow].Tag is not ActivityRow row) return; var p = _grid.PointToClient(Control.MousePosition); var h = _grid.HitTest(p.X, p.Y); if (h.RowIndex != _hoverRow || h.ColumnIndex != _hoverColumn) return; var rect = _grid.GetCellDisplayRectangle(_hoverColumn, _hoverRow, false); _tips.Show(_grid.Columns[_hoverColumn].Name == "Actions" ? "View Details" : row.Outcome, _grid, rect.Left + rect.Width / 2, rect.Bottom + 3, 2500); };
        _tips.SetToolTip(_reload, "Refresh activity records"); _tips.SetToolTip(_from, "Inclusive starting date"); _tips.SetToolTip(_to, "Inclusive ending date");
        ApplyTheme();
    }
    protected override async void OnLoad(EventArgs e) { base.OnLoad(e); if (!_loaded) { _loaded = true; await ReloadAsync(); } }
    private void Changed() { if (_setting || !_loaded || IsDisposed) return; _page = 1; _pending = true; _debounce.Stop(); _debounce.Start(); }
    private void ClearFilters() { _setting = true; try { _module.SelectedIndex = 0; _action.SelectedIndex = 0; _filter.ClearFilters(); _start = _end = null; DateCaptions(); } finally { _setting = false; } Changed(); }
    private void DateCaptions() { _from.Text = "From: " + (_start?.ToString("MMM dd, yy") ?? "Any date"); _to.Text = "To: " + (_end?.ToString("MMM dd, yy") ?? "Any date"); }
    private void PickDate(bool from) { using var d = new ThemedBirthDateDialog((from ? _start : _end) ?? DateTime.Today, true, from ? null : _start, from ? _end : null); if (d.ShowDialog(FindForm()) != DialogResult.OK) return; if (from) _start = d.SelectedDate; else _end = d.SelectedDate; DateCaptions(); Changed(); }
    private ActivityQuery Query() => new(_search.Text.Trim(), _module.SelectedIndex > 0 && _module.SelectedIndex <= _modules.Length ? _modules[_module.SelectedIndex - 1] : null, _action.SelectedIndex > 0 && _action.SelectedIndex <= _actions.Length ? _actions[_action.SelectedIndex - 1] : null, _filter.StatusIndex > 0 ? _filter.StatusOptions[_filter.StatusIndex] : null, _start, _end, _sortIndex == 1, _page, PageSize);
    private async Task ReloadAsync()
    {
        if (IsDisposed || Disposing) return; if (_busy) { _pending = true; return; }
        _busy = true; _pending = false; _failed = false; _prev.Enabled = _next.Enabled = false; _status.Text = "Loading activity records…"; _empty.Visible = false;
        var query = Query();
        try { var result = await _repository.QueryAsync(query); if (IsDisposed || Disposing) return; if (_pending) return; _result = result; _page = result.Page; Render(query); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); if (!IsDisposed) { _failed = true; _result = null; ClearHover(); _grid.Rows.Clear(); _summary.SetUnavailable(); _status.Text = "Unable to load activity records."; _count.Text = "Showing 0–0 of 0"; _pageLabel.Text = "1 / 1"; _empty.Configure(CatalogEmptyKind.LoadFailed, false, "event", "events"); _empty.Visible = true; _empty.BringToFront(); } }
        finally { _busy = false; if (!IsDisposed && _pending) { _debounce.Stop(); _debounce.Start(); } }
    }
    private void ClearHover() { if (IsDisposed || Disposing) return; _hover.Stop(); _tips.Hide(_grid); _hoverRow = _hoverColumn = -1; _grid.Cursor = Cursors.Default; }
    private void Render(ActivityQuery q)
    {
        if (_result is not { } r) return;
        _setting = true; try { _modules = r.Modules; _actions = r.Actions; SetOptions(_module, "All modules", _modules, q.Module); SetOptions(_action, "All actions", _actions, q.Action); } finally { _setting = false; }
        _summary.SetValues(r.Totals.Total, r.Totals.Success, r.Totals.Failed, r.Totals.Denied);
        ClearHover(); _grid.Rows.Clear(); foreach (var row in r.Rows) { int i = _grid.Rows.Add(row.LocalTime.ToString("MMM dd, yyyy HH:mm"), Actor(row), row.Module, row.Action, row.EntityId?.ToString() ?? "—", row.Outcome, "›"); _grid.Rows[i].Tag = row; }
        _grid.ClearRowSelection(); _status.Text = r.Totals.Total == 0 ? "No matching records." : $"{r.Totals.Total:N0} matching events.";
        long start = (long)(_page - 1) * PageSize; _count.Text = $"Showing {(r.Totals.Total == 0 ? 0 : start + 1)}–{Math.Min(start + PageSize, r.Totals.Total)} of {r.Totals.Total}"; _pageLabel.Text = $"{_page} / {PageCount}"; _prev.Enabled = _page > 1; _next.Enabled = _page < PageCount;
        var chips = new List<(string, Action)>(); if (q.Module is not null) chips.Add(("Module: " + q.Module, () => _module.SelectedIndex = 0)); if (q.Action is not null) chips.Add(("Action: " + q.Action, () => _action.SelectedIndex = 0)); if (q.Outcome is not null) chips.Add(("Outcome: " + q.Outcome, _filter.ClearStatus)); if (q.From.HasValue || q.To.HasValue) chips.Add(($"Dates: {q.From:yyyy-MM-dd} – {q.To:yyyy-MM-dd}", () => { _start = _end = null; DateCaptions(); Changed(); }));
        CatalogToolbarChrome.ShowChips(_list, _chips, chips, ClearFilters);
        _empty.Visible = r.Totals.Total == 0; if (_empty.Visible) { _empty.Configure(q.Search.Length > 0 ? CatalogEmptyKind.NoSearchResults : CatalogEmptyKind.NoFilterResults, false, "event", "events", "actor, module, action or reference"); _empty.BringToFront(); }
    }
    private static string Actor(ActivityRow r) => r.ActorUsername ?? (r.ActorUserId is int id ? $"User #{id}" : "Not recorded");
    private static void SetOptions(ThemedFilterDropdown c, string all, string[] values, string? selected) { c.SetOptions(new[] { all }.Concat(values).ToArray(), selected is null ? 0 : Math.Max(0, Array.IndexOf(values, selected) + 1)); }
    private async Task OpenDetailsAsync(ActivityRow row)
    {
        if (_busy || _pending || _details is not null) return; _busy = true;
        try
        {
            _permissions.Demand(RolePermission.ActivityLogView); await _repository.QueryAsync(new(PageSize: 1)); if (IsDisposed || Disposing || _pending) return;
            var detail = new LoanEditorPage("Activity Details", $"{row.Source} · #{row.AuditId}");
            detail.AddCard("Event Information", IconChar.List, new[] { ("Audit ID", row.AuditId.ToString()), ("Source", row.Source), ("Module", row.Module), ("Action", row.Action), ("Entity ID", row.EntityId?.ToString() ?? "—") });
            detail.AddCard("Actor Information", IconChar.User, new[] { ("Username at event", row.ActorUsername ?? "Not recorded"), ("User ID", row.ActorUserId?.ToString() ?? "Not recorded"), ("Role at event", row.ActorRole ?? "Not recorded") });
            detail.AddCard("Outcome & Time", IconChar.Clock, new[] { ("Outcome", row.Outcome), ("Local time", row.LocalTime.ToString("MMM dd, yyyy HH:mm:ss")), ("UTC time", row.CreatedAt.ToString("MMM dd, yyyy HH:mm:ss") + " UTC"), ("Description", row.Description) });
            _details = detail; detail.Dock = DockStyle.Fill; Controls.Add(detail); detail.BringToFront(); _list.Visible = false; detail.BackRequested += (_, _) => { _details = null; _list.Visible = true; detail.Dispose(); Changed(); };
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); ClearHover(); _grid.Rows.Clear(); _result = null; _summary.SetUnavailable(); _status.Text = "Activity access unavailable."; _failed = true; _empty.Configure(CatalogEmptyKind.LoadFailed, false, "event", "events"); _empty.Visible = true; _empty.BringToFront(); }
        finally { _busy = false; if (!IsDisposed && _pending) { _debounce.Stop(); _debounce.Start(); } }
    }
    private void PaintCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0) return; string name = _grid.Columns[e.ColumnIndex].Name; if (name is not ("Outcome" or "Actions")) return;
        var g = e.Graphics; if (g is null) return; e.PaintBackground(e.CellBounds, false); int x = e.CellBounds.Left + e.CellBounds.Width / 2, y = e.CellBounds.Top + e.CellBounds.Height / 2;
        string value = Convert.ToString(e.Value) ?? ""; var color = name == "Actions" ? Theme.Colors.Accent : value == "Success" ? Theme.Colors.PillGoodText : value is "Failed" or "Denied" ? Theme.Colors.Danger : Theme.Colors.Accent;
        using var pen = new Pen(color, 2) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round }; var old = g.SmoothingMode; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (name == "Actions") g.DrawLines(pen, new[] { new Point(x - 4, y - 7), new Point(x + 3, y), new Point(x - 4, y + 7) }); else { g.DrawEllipse(pen, x - 9, y - 9, 18, 18); if (value == "Success") g.DrawLines(pen, new[] { new Point(x - 5, y), new Point(x - 1, y + 4), new Point(x + 5, y - 4) }); else if (value is "Failed" or "Denied") { g.DrawLine(pen, x, y - 5, x, y + 1); g.DrawLine(pen, x, y + 4, x, y + 5); } else g.DrawLine(pen, x - 4, y, x + 4, y); }
        g.SmoothingMode = old; e.Handled = true;
    }
    protected override void ApplyTheme() { base.ApplyTheme(); if (_list is null) return; _list.BackColor = Theme.Colors.Background; _status.ForeColor = _count.ForeColor = _rowsLabel.ForeColor = Theme.Colors.TextMuted; _pageLabel.ForeColor = Theme.Colors.Text; _status.Font = _rowsLabel.Font = Theme.Caption; _count.Font = _pageLabel.Font = Theme.Body; foreach (var b in new[] { _from, _to, _prev, _next, _reload }) { b.Font = Theme.BodyStrong; SemanticActionStyle.Apply(b, SemanticAction.Neutral); } _header.ApplyTheme(); _module.ApplyTheme(); _action.ApplyTheme(); _size.ApplyTheme(); _filter.ApplyTheme(); _sort.ApplyTheme(); _grid.ApplyTheme(); }
    protected override void Dispose(bool disposing) { if (disposing) { _debounce.Stop(); _debounce.Dispose(); _hover.Stop(); _hover.Dispose(); _tips.Dispose(); } base.Dispose(disposing); }
}
