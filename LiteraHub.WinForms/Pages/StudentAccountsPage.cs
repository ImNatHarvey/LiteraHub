using System.Drawing.Drawing2D;
using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

public sealed class StudentAccountsPage : ThemedUserControl
{
    private readonly StudentAccountRepository _repository;
    private readonly IPermissionService _permissions;
    private readonly DetailsPageHeader _header = new() { AlignBackToRightEdge = true };
    private readonly Panel _titleHost = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 1, 0, 1) };
    private readonly Label _title = new() { Text = "Student Accounts", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly DetailsPageHeader.DetailsBackButton _back = new() { Dock = DockStyle.Right, Width = 92, Text = "Back" };
    private readonly CatalogSortButton _sort = new();
    private readonly ThemedStudentsFilterSort _filter = new(true);
    private readonly CatalogFilterChips _chips = new();
    private readonly TableLayoutPanel _details = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(Space.L), Visible = false };
    private readonly DetailsActionFooter _footer = new() { UseStudentSizing = true };
    private readonly Button _cancel = Make("Cancel", 115), _active = Make("", 210);
    private readonly CenteredIconButton _provision = ActionButton("Create Account", IconChar.UserPlus), _reject = ActionButton("Reject", IconChar.Times), _reset = ActionButton("Reset Credentials", IconChar.Key), _unlock = ActionButton("Unlock Account", IconChar.Unlock);
    private readonly ScrollHost _scroll = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _detailBody = new() { Margin = Padding.Empty, Padding = Padding.Empty };
    private readonly ThemedSectionCard _identityCard = new(new Label { Text = "Student Information" }, IconChar.UserGraduate);
    private readonly ThemedSectionCard _accountCard = new(new Label { Text = "Account Information" }, IconChar.User);
    private readonly ThemedSectionCard _historyCard = new(new Label { Text = "Registration History" }, IconChar.Clock);
    private readonly List<(ThemedSectionCard Card, Label Caption, Label Value)> _fields = new();
    private readonly ScrollHost _historyScroll = new() { Margin = Padding.Empty };
    private readonly Panel _historyBody = new() { Height = 1, Margin = Padding.Empty };
    private int _historyColumns = 1;
    private bool _arrangingHistory;
    private const int DetailFieldStep = 67;
    private readonly CenteredIconButton _copyStudentId = new()
    {
        Text = "Copy ID",
        AccessibleName = "Copy Student ID",
        IconChar = IconChar.Copy,
        IconSize = 16,
        TextOnly = false,
        Visible = false,
        Cursor = Cursors.Hand
    };
    private readonly ThemedFilterDropdown _reason = new(new[] { "Identity Not Verified", "Not Eligible" });
    private readonly Label _reasonLabel = new() { Text = "Rejection Reason" };
    private StudentAccountRow? _detailAccount;
    private bool _detailOpen, _arranging;
    private int _sortIndex;
    private readonly ModuleSummaryCardStrip _summary = new();
    private readonly ThemedDataGridView _grid = new() { Dock = DockStyle.Fill, ReadOnlyDisplayMode = false, Margin = Padding.Empty };
    private readonly Panel _results = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly CatalogEmptyState _empty = new();
    private bool _loadFailed;
    private readonly ThemedSearchBox _search = new() { Dock = DockStyle.Fill, Placeholder = "Search student ID, name, username or status...", Margin = new Padding(0, 4, 8, 4) };
    private readonly TableLayoutPanel _layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(Space.L), Margin = Padding.Empty };
    private readonly TableLayoutPanel _toolbar = new() { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
    private readonly ThemedPaginationFooter _pagination = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 12, 0, 0) };
    private readonly FlowLayoutPanel _paging = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
    private readonly ThemedFilterDropdown _pageSize = new(new[] { "10", "25", "50", "100" }) { Size = new Size(68, 32) };
    private readonly Label _rowsLabel = new() { Text = "Rows:", AutoSize = false, Size = new Size(42, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
    private readonly Label _count = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly Label _pageNumber = new() { Width = 64, Height = 32, TextAlign = ContentAlignment.MiddleCenter };
    private readonly CenteredIconButton _refresh = ActionButton("", IconChar.SyncAlt);
    private readonly ToolTip _refreshTip = new();
    private readonly Button _prev = Make("‹", 36), _next = Make("›", 36);
    private IReadOnlyList<StudentAccountRow> _allAccounts = Array.Empty<StudentAccountRow>();
    private Dictionary<int, StudentRegistrationRow[]> _history = new();
    private int _studentCount;
    private bool _loaded, _busy, _rendering;
    private int _page = 1;
    private int PageSize => new[] { 10, 25, 50, 100 }[_pageSize.SelectedIndex];
    public bool IsBusy => _busy;
    public event EventHandler? BackRequested;

    public StudentAccountsPage(StudentAccountRepository repository, IPermissionService permissions)
    {
        _repository = repository; _permissions = permissions;
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 50, ModuleSummaryCardStrip.PreferredRowHeight, 56, 36, 0, 60 })
            _layout.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, h));
        _titleHost.Controls.Add(_title); _titleHost.Controls.Add(_back); _back.BringToFront();
        _layout.Controls.Add(_titleHost, 0, 0); _layout.Controls.Add(_summary, 0, 1);
        _layout.Controls.Add(_toolbar, 0, 2); _layout.Controls.Add(_status, 0, 3); _results.Controls.Add(_grid); _results.Controls.Add(_empty); _empty.Visible = false;
        _layout.Controls.Add(_results, 0, 4);
        _empty.ActionRequested += async (_, _) =>
        {
            if (_busy) return;
            if (_loadFailed) await ReloadAsync();
            else if (!string.IsNullOrWhiteSpace(_search.Text)) _search.Text = "";
            else _filter.ClearFilters();
        };
        _pagination.Attach(_count, _prev, _next, _pageNumber, _pageSize, _rowsLabel, _paging);
        _layout.Controls.Add(_pagination, 0, 5); Controls.Add(_layout);
        _refresh.Dock = DockStyle.Fill; _refresh.Margin = new Padding(0, 4, 0, 4);
        _refreshTip.SetToolTip(_refresh, "Refresh");
        _sort.Configure(new[] { "Name A–Z", "Name Z–A", "Account ID ↑", "Account ID ↓", "Student ID A–Z", "Student ID Z–A", "Status A–Z" },
            () => _sortIndex, i => { _sortIndex = i; _page = 1; Render(); });
        InstallToolbar();
        _details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _details.RowStyles.Add(new RowStyle(SizeType.Absolute, 98)); _details.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); _details.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        _details.Controls.Add(_header, 0, 0); _details.Controls.Add(_scroll, 0, 1); _details.Controls.Add(_footer, 0, 2);
        _detailBody.Controls.AddRange(new Control[] { _identityCard, _accountCard, _historyCard });
        _scroll.SetContent(_detailBody); _detailBody.Resize += (_, _) => ArrangeDetail();
        _accountCard.AddFields(_reasonLabel, _reason);
        _identityCard.AddFields(_copyStudentId);
        _refreshTip.SetToolTip(_copyStudentId, "Copy Student ID");
        _copyStudentId.Click += (_, _) =>
        {
            if (!CanManage || !HasStudentId || _detailAccount is null) return;
            try { Clipboard.SetText(_detailAccount.StudentNo); CatalogActionFeedback.Notify(this, "Student ID copied to clipboard."); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); ThemedMessageDialog.ShowAlert(FindForm(), "Copy Student ID", "Unable to copy the Student ID. Please try again.", true); }
        };
        _historyCard.AddFields(_historyScroll);
        _historyScroll.UseSurfaceBackground();
        _historyScroll.SetContent(_historyBody);
        _historyBody.Resize += (_, _) => ArrangeHistoryFields();
        _footer.Controls.AddRange(new Control[] { _provision, _reject, _active, _reset, _unlock, _cancel });
        _active.Paint += (_, e) => IconButtonContent.DrawAction(e, _active, 1, _detailAccount?.AccountActive == true ? "Disable Account" : "Enable Account", _detailAccount?.AccountActive == false);
        _cancel.Click += (_, _) => CloseDetail(); Controls.Add(_details);
        _back.Click += (_, _) => { if (!_busy) BackRequested?.Invoke(this, EventArgs.Empty); };
        _summary.Add("Total Students", IconChar.Users, () => _filter.ClearFilters());
        _summary.Add("Active", IconChar.CheckCircle, () => ToggleStatus(1));
        _summary.Add("Pending", IconChar.Clock, () => ToggleStatus(2));
        _summary.Add("No Account", IconChar.UserPlus, () => ToggleStatus(3));
        _header.BackRequested += (_, _) => CloseDetail();
        _refresh.Click += async (_, _) => await ReloadAsync();
        _search.TextChanged += (_, _) => { _page = 1; Render(); };
        _filter.SelectionChanged += (_, _) => { _page = 1; Render(); };
        _grid.CellClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == "Actions") OpenDetail(_grid.Rows[e.RowIndex].DataBoundItem); };
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenDetail(_grid.Rows[e.RowIndex].DataBoundItem); };
        _grid.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && _grid.CurrentRow is { } row) { e.Handled = true; e.SuppressKeyPress = true; OpenDetail(row.DataBoundItem); } };
        _grid.CellMouseEnter += (_, e) => _grid.Cursor = e.RowIndex >= 0 && e.ColumnIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == "Actions" ? Cursors.Hand : Cursors.Default;
        _grid.MouseLeave += (_, _) => _grid.Cursor = Cursors.Default;
        _grid.ShowCellToolTips = true;
        _grid.CellToolTipTextNeeded += (_, e) => {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.RowIndex >= _grid.Rows.Count || _grid.Rows[e.RowIndex].DataBoundItem is not StudentAccountRow row) return;
            e.ToolTipText = _grid.Columns[e.ColumnIndex].Name switch { "Actions" => "View Details", "Status" => StatusText(row), _ => string.Empty };
        };
        _grid.CellFormatting += (_, e) => {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || _grid.Rows[e.RowIndex].DataBoundItem is not StudentAccountRow row) return;
            string column = _grid.Columns[e.ColumnIndex].Name;
            if (column == "Status") { e.Value = StatusText(row); e.FormattingApplied = true; }
            else if (column == "Username" && row.UserId.HasValue && row.MustChangePassword &&
                string.Equals(row.Username, row.StudentNo, StringComparison.OrdinalIgnoreCase))
            { e.Value = "Not Set"; e.FormattingApplied = true; }
        };
        _grid.CellPainting += PaintCell;
        _grid.DataBindingComplete += (_, _) => {
            foreach (DataGridViewRow row in _grid.Rows) if (row.DataBoundItem is StudentAccountRow account)
            {
                row.Cells["Actions"].ToolTipText = "View Details"; row.Cells["Status"].ToolTipText = StatusText(account);
            }
            _grid.ClearRowSelection();
        };
        _pageSize.SelectedIndexChanged += (_, _) => { _page = 1; Render(); };
        _prev.Click += (_, _) => { _page--; Render(); }; _next.Click += (_, _) => { _page++; Render(); };
        _provision.Click += async (_, _) => await ProvisionAsync();
        _reject.Click += async (_, _) => await RejectAsync(_reason.SelectedIndex == 1);
        _active.Click += async (_, _) => await ChangeActiveAsync(); _reset.Click += async (_, _) => await ResetAsync(); _unlock.Click += async (_, _) => await UnlockAsync();
        Resize += (_, _) => { InstallToolbar(); ArrangeDetail(); };
        ConfigureColumns(); RefreshActions(); ApplyTheme();
    }

    protected override async void OnLoad(EventArgs e) { base.OnLoad(e); await ReloadAsync(); }
    private static Button Make(string text, int width) => new() { Text = text, Width = width, Height = 36, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Margin = new Padding(0, 4, 8, 4), UseMnemonic = false };
    private static CenteredIconButton ActionButton(string text, IconChar icon) => new() { Text = text, IconChar = icon, IconFont = IconFont.Solid, IconSize = 18, TextImageRelation = TextImageRelation.ImageBeforeText, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
    private void ToggleStatus(int index) { if (!_busy) _filter.SetStatusIndex(_filter.StatusIndex == index ? 0 : index); }
    private bool? _compactToolbar;
    private void InstallToolbar()
    {
        bool compact = ClientSize.Width < 590;
        if (_compactToolbar == compact) return;
        _compactToolbar = compact;
        CatalogToolbarChrome.Install(_layout, _toolbar, _status, _search, _filter, _refresh, _sort, _chips, compact, true);
        _toolbar.ColumnStyles[3].Width = compact ? 38 : 48;
        _refresh.Text = "";
        _refresh.AccessibleName = "Refresh student accounts";
        _title.Font = compact ? Theme.BodyStrong : Theme.Title;
        _pagination.SetCompact(compact);
    }
    private void ConfigureColumns()
    {
        _grid.Columns.Clear();
        Column("UserId", "Account ID", 12, 92); Column("StudentNo", "Student ID", 23, 110);
        Column("FullName", "Full Name", 35, 140); Column("Username", "Username", 30, 110);
        AddFixed("Status", "Status", 90); AddFixed("Actions", "", 55);
        if (_grid.Columns["Actions"] is DataGridViewColumn actionsColumn)
            actionsColumn.ToolTipText = "View Details";
        _grid.CellBorderStyle = DataGridViewCellBorderStyle.None;
    }
    private void Column(string property, string title, float weight, int minimum)
    {
        var c = new DataGridViewTextBoxColumn { Name = property, DataPropertyName = property, HeaderText = title, FillWeight = weight, MinimumWidth = minimum, SortMode = DataGridViewColumnSortMode.NotSortable };
        c.DefaultCellStyle.NullValue = "—"; _grid.Columns.Add(c);
    }
    private void AddFixed(string name, string title, int width)
    {
        var c = new DataGridViewTextBoxColumn { Name = name, HeaderText = title, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = width, MinimumWidth = width, SortMode = DataGridViewColumnSortMode.NotSortable };
        c.HeaderCell.Style.Alignment = c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        c.HeaderCell.Style.Padding = c.DefaultCellStyle.Padding = Padding.Empty;
        _grid.Columns.Add(c);
    }
    private async Task ReloadAsync()
    {
        if (_busy) return;
        _busy = true; _loaded = false; _loadFailed = false; _empty.Visible = false; _summary.SetLoading(); _status.Text = "Loading student accounts…"; RefreshActions();
        try
        {
            _permissions.Demand(RolePermission.StudentsManageAccounts);
            var accounts = await _repository.GetAccountsAsync();
            var registrations = await _repository.GetRegistrationsAsync();
            if (IsDisposed || Disposing) return;
            // An orphaned historical registration must remain accessible even though
            // there is no student/account left to manage. Negative IDs are UI-only
            // keys for these read-only projections and are never sent to a repository.
            var knownStudentIds = accounts.Select(x => x.StudentId).ToHashSet();
            var list = accounts.ToList();
            _studentCount = accounts.Count;
            _history = registrations.Where(x => x.StudentId.HasValue && knownStudentIds.Contains(x.StudentId.Value))
                .GroupBy(x => x.StudentId!.Value).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.SubmittedAt).ThenByDescending(x => x.RegistrationId).ToArray());
            foreach (var request in registrations.Where(x => !x.StudentId.HasValue || !knownStudentIds.Contains(x.StudentId.Value)))
            {
                int key = -request.RegistrationId;
                _history[key] = new[] { request };
                list.Add(new StudentAccountRow { StudentId = key, StudentNo = request.StudentNo ?? "—", FullName = $"Unlinked Registration #{request.RegistrationId}", StudentActive = false });
            }
            _allAccounts = list;
            _loaded = true;
            _summary.SetValues(accounts.Count, accounts.Count(x => StatusIndex(x) == 1), accounts.Count(x => StatusIndex(x) == 2), accounts.Count(x => StatusIndex(x) == 3));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex.GetType().Name);
            if (!IsDisposed)
            {
                _loadFailed = true; _grid.DataSource = null; _summary.SetUnavailable();
                _status.Text = "Unable to load accounts. Select Retry or Refresh.";
                _count.Text = "Showing —"; _pageNumber.Text = "—";
                _empty.Configure(CatalogEmptyKind.LoadFailed, false, "student account", "student accounts");
                _empty.Visible = true; _empty.BringToFront();
            }
        }
        finally { _busy = false; if (!IsDisposed) { if (_loaded) Render(); else RefreshActions(); } }
    }
    private StudentRegistrationRow[] History(StudentAccountRow row) => _history.TryGetValue(row.StudentId, out var history) ? history : Array.Empty<StudentRegistrationRow>();
    // Five user-facing states. Security flags and historical outcomes are details,
    // not extra filters. An inconsistent or disabled identity is never shown as active.
    private int StatusIndex(StudentAccountRow row)
    {
        if (row.StudentId < 0)
            return History(row).FirstOrDefault()?.Status == "Rejected" ? 5 : 3;
        if (row.UserId.HasValue)
            return row.IsStudentAccount && row.StudentActive && row.AccountActive && row.RoleActive ? 1 : 4;
        if (row.PendingRegistrationId.HasValue) return 2;
        return History(row).FirstOrDefault()?.Status == "Rejected" ? 5 : 3;
    }
    private string StatusText(StudentAccountRow row) => _filter.StatusOptions[StatusIndex(row)];
    private static string SecurityStatus(StudentAccountRow row)
    {
        if (row.StudentId < 0) return "Historical record only";
        if (!row.UserId.HasValue) return "Not Applicable";
        if (!row.IsStudentAccount) return "Identity Conflict — Contact Administrator";
        if (!row.StudentActive) return "Student Record Archived";
        if (!row.RoleActive) return "Student Role Unavailable";
        if (!row.AccountActive) return "Account Disabled";
        if (row.LoginLocked && row.RecoveryLocked) return "Login and Recovery Locked";
        if (row.LoginLocked) return "Login Locked";
        if (row.RecoveryLocked) return "Recovery Locked";
        return "No Lockout";
    }
    private static bool Contains(string? value, string query) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
    private void Render()
    {
        if (!_loaded || IsDisposed || _busy || _rendering) return;
        string q = _search.Text.Trim();
        var rows = _allAccounts.Where(x => (_filter.StatusIndex == 0 || StatusIndex(x) == _filter.StatusIndex) && (q.Length == 0 || Contains(x.StudentNo, q) || Contains(x.FullName, q) || Contains(x.Username, q) || Contains(x.UserId?.ToString(), q) || Contains(StatusText(x), q))).ToList();
        var sorted = _sortIndex switch
        {
            1 => rows.OrderByDescending(x => x.FullName, StringComparer.OrdinalIgnoreCase),
            2 => rows.OrderBy(x => x.UserId is null).ThenBy(x => x.UserId),
            3 => rows.OrderBy(x => x.UserId is null).ThenByDescending(x => x.UserId),
            4 => rows.OrderBy(x => x.StudentNo, StringComparer.OrdinalIgnoreCase),
            5 => rows.OrderByDescending(x => x.StudentNo, StringComparer.OrdinalIgnoreCase),
            6 => rows.OrderBy(x => StatusText(x), StringComparer.OrdinalIgnoreCase),
            _ => rows.OrderBy(x => x.FullName, StringComparer.OrdinalIgnoreCase)
        };
        int total = rows.Count, pages = Math.Max(1, (total + PageSize - 1) / PageSize);
        _page = Math.Clamp(_page, 1, pages);
        _rendering = true;
        try { _grid.DataSource = sorted.ThenBy(x => x.StudentId).Skip((_page - 1) * PageSize).Take(PageSize).ToList(); _grid.ClearRowSelection(); }
        finally { _rendering = false; }
        _status.Text = total == 0 ? "No matching records." : _studentCount == _allAccounts.Count ? $"{total} of {_allAccounts.Count} students match." : $"{total} of {_allAccounts.Count} records match.";
        if (total == 0)
        {
            var kind = _allAccounts.Count == 0 ? CatalogEmptyKind.NoRecords : q.Length > 0
                ? CatalogEmptyKind.NoSearchResults : CatalogEmptyKind.NoFilterResults;
            _empty.Configure(kind, false, "student account", "student accounts", "student ID, name, username or status");
            _empty.Visible = true; _empty.BringToFront();
        }
        else _empty.Visible = false;
        _count.Text = ThemedPaginationFooter.CountText(total, _page, PageSize);
        _pageNumber.Text = $"{_page} / {pages}"; _prev.Enabled = _page > 1; _next.Enabled = _page < pages;
        _summary.SetSelected(_filter.StatusIndex <= 3 ? _filter.StatusIndex : -1);
        var chips = new List<(string Text, Action Remove)>();
        if (_filter.StatusIndex != 0) chips.Add(("Status: " + _filter.StatusOptions[_filter.StatusIndex], _filter.ClearStatus));
        CatalogToolbarChrome.ShowChips(_layout, _chips, chips, _filter.ClearFilters);
        RefreshActions();
    }
    private StudentAccountRow? SelectedAccount => _detailOpen ? _detailAccount : null;
    private bool HasStudentId => _detailAccount is { } account && !string.IsNullOrWhiteSpace(account.StudentNo) && account.StudentNo != "—";
    private StudentAccountRow? ProvisionTarget => SelectedAccount;
    private int? SelectedPending => SelectedAccount is { StudentId: > 0, StudentActive: true, UserId: null } account ? account.PendingRegistrationId : null;
    private bool CanManage => !_busy && _loaded && _permissions.Can(RolePermission.StudentsManageAccounts);
    private bool CanProvisionAccounts => _permissions.Can(RolePermission.StudentsProvisionAccounts);
    private bool CanChangeAccountStatus => _permissions.Can(RolePermission.StudentsChangeAccountStatus);
    private bool CanRecoverAccounts => _permissions.Can(RolePermission.StudentsRecoverAccounts);
    private void RefreshActions()
    {
        bool enabled = CanManage;
        _copyStudentId.Visible = _detailOpen && HasStudentId;
        _copyStudentId.Enabled = enabled && HasStudentId;
        _header.BackEnabled = !_busy; _back.Enabled = !_busy; _cancel.Enabled = !_busy; _refresh.Enabled = !_busy;
        _search.Enabled = _grid.Enabled = _sort.Enabled = _filter.Enabled = _pageSize.Enabled = enabled;
        if (!enabled) _prev.Enabled = _next.Enabled = false;
        var account = SelectedAccount;
        bool pending = SelectedPending.HasValue;
        bool canProvision = enabled && CanProvisionAccounts && account is { StudentId: > 0, StudentActive: true, UserId: null };
        bool canReject = enabled && CanProvisionAccounts && pending;
        bool canToggle = enabled && CanChangeAccountStatus && account is { IsStudentAccount: true } &&
            (account.AccountActive || account.StudentActive && account.RoleActive);
        bool canReset = enabled && CanRecoverAccounts && account is { IsStudentAccount: true, AccountActive: true, StudentActive: true, RoleActive: true };
        bool canUnlock = canReset && (account!.LoginLocked || account.RecoveryLocked);

        // Recompute ALL actions on every detail transition. Do not use Control.Visible
        // to select the footer action: its getter depends on ancestor visibility.
        _provision.Visible = canProvision;
        _reject.Visible = canReject;
        _active.Visible = canToggle;
        _reset.Visible = canReset;
        _unlock.Visible = canUnlock;
        _reason.Visible = _reasonLabel.Visible = canReject;
        _provision.Text = pending ? "Approve" : "Create Account";
        _provision.IconChar = pending ? IconChar.Check : IconChar.UserPlus;
        _active.AccessibleName = account?.AccountActive == true ? "Disable Account" : "Enable Account";
        if (_detailOpen)
        {
            _footer.Configure(pending ? _reject : _unlock, _active,
                canProvision ? _provision : _reset, _cancel, () => false);
            _active.Invalidate();
            _footer.ArrangeActions();
            ArrangeDetail();
        }
    }
    private void PaintCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.Graphics is not Graphics g || _grid.Rows[e.RowIndex].DataBoundItem is not StudentAccountRow row) return;
        var c = Theme.Colors; var b = e.CellBounds;
        using (var fill = new SolidBrush(e.RowIndex % 2 == 0 ? c.Surface : c.SurfaceAlt)) g.FillRectangle(fill, b);
        using (var divider = new Pen(c.Border)) g.DrawLine(divider, b.Left, b.Bottom - 1, b.Right, b.Bottom - 1);
        string column = _grid.Columns[e.ColumnIndex].Name;
        int x = b.Left + b.Width / 2, y = b.Top + b.Height / 2;
        var mode = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
        if (column == "Actions")
        {
            using var pen = new Pen(c.Accent, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[] { new Point(x - 4, y - 7), new Point(x + 3, y), new Point(x - 4, y + 7) });
        }
        else if (column == "Status")
        {
            int state = StatusIndex(row);
            var warning = Theme.Mode == ThemeMode.Dark ? Color.FromArgb(251, 191, 100) : Color.FromArgb(154, 77, 0);
            using var pen = new Pen(state == 1 ? c.PillGoodText : state == 2 ? warning : state is 4 or 5 ? c.Danger : c.TextMuted, 2f);
            g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
            if (state == 1) g.DrawLines(pen, new[] { new Point(x - 5, y), new Point(x - 1, y + 4), new Point(x + 6, y - 4) });
            else if (state == 2) g.DrawLines(pen, new[] { new Point(x, y - 5), new Point(x, y), new Point(x + 4, y + 2) });
            else if (state == 5) { g.DrawLine(pen, x - 4, y - 4, x + 4, y + 4); g.DrawLine(pen, x + 4, y - 4, x - 4, y + 4); }
            else { g.DrawLine(pen, x - 4, y, x + 4, y); if (state == 3) g.DrawLine(pen, x, y - 4, x, y + 4); }
        }
        else e.Paint(b, DataGridViewPaintParts.ContentForeground);
        g.SmoothingMode = mode; e.Handled = true;
    }
    private void OpenDetail(object? row)
    {
        if (!CanManage || _detailOpen || row is not StudentAccountRow account) return;
        _detailAccount = account; _detailOpen = true;
        foreach (var field in _fields) { field.Caption.Dispose(); field.Value.Dispose(); }
        _fields.Clear();
        _header.HeadingText = account.StudentId < 0 ? "Registration History Details" : "Student Account Details";
        _header.SubtitleText = account.StudentId < 0 ? "Historical request without a current student record. Read-only." : "Review the linked student, account status and registration history.";
        AddDetail(_identityCard, "Student ID", account.StudentNo); AddDetail(_identityCard, "Account ID", account.UserId?.ToString());
        AddDetail(_identityCard, "Full Name", account.StudentId < 0 ? "Not Available" : account.FullName); AddDetail(_identityCard, "Student Record", account.StudentId < 0 ? "Not Available" : account.StudentActive ? "Active" : "Archived");
        AddDetail(_accountCard, "Username", account.UserId.HasValue && account.MustChangePassword &&
            string.Equals(account.Username, account.StudentNo, StringComparison.OrdinalIgnoreCase) ? "Set on First Sign In" : account.Username);
        AddDetail(_accountCard, "Status", StatusText(account));
        AddDetail(_accountCard, "Security Status", SecurityStatus(account));
        if (account.IsStudentAccount && !account.AccountActive)
            AddDetail(_accountCard, "Access Restoration", account.DisabledByStudentArchive
                ? "Restores with eligible Student Record" : "Manual Enable Required");
        AddDetail(_accountCard, "Recovery Passkey", account.UserId is null ? "Not Applicable" : account.HasPasskey ? "Configured" : "Not Configured");
        AddDetail(_accountCard, "Password Change", account.UserId is null ? "Not Applicable" : account.MustChangePassword ? "Required" : "Not Required");
        var history = History(account);
        if (history.Length == 0) AddDetail(_historyCard, "Registration Requests", "No Registration History");
        foreach (var request in history)
        {
            AddDetail(_historyCard, $"Request #{request.RegistrationId} — {request.Status}", $"Submitted: {request.SubmittedAt:MMM d, yyyy HH:mm} UTC");
            AddDetail(_historyCard, "Expires (UTC)", request.ExpiresAt.ToString("MMM d, yyyy HH:mm"));
            AddDetail(_historyCard, "Review Decision", request.DecisionCode switch { "IdentityNotVerified" => "Identity Not Verified", "NotEligible" => "Not Eligible", "IdentityVerified" => "Identity Verified", _ => request.DecisionCode ?? "Awaiting Review" });
            AddDetail(_historyCard, "Reviewed (UTC)", request.ReviewedAt?.ToString("MMM d, yyyy HH:mm"));
            AddDetail(_historyCard, "Reviewer Account ID", request.ReviewerUserId?.ToString());
            AddDetail(_historyCard, "Linked Account ID", request.AccountUserId?.ToString());
        }
        _reason.SelectedIndex = 0; _layout.Visible = false; _details.Visible = true; _details.BringToFront();
        // Layout the real viewport after revealing the detail page, then reset its scroll position.
        _details.PerformLayout();
        _scroll.PerformLayout();
        _scroll.RefreshMetrics();
        RefreshActions(); ApplyTheme(); ArrangeDetail();
        _scroll.RefreshMetrics();
        _scroll.ScrollByPixels(-_detailBody.Height);
        _historyScroll.ScrollByPixels(-_historyBody.Height);
        if (IsHandleCreated)
            BeginInvoke((MethodInvoker)(() => {
                if (IsDisposed || Disposing || !_detailOpen) return;
                _scroll.RefreshMetrics(); ArrangeDetail(); _footer.ArrangeActions();
            }));
    }
    private void AddDetail(ThemedSectionCard card, string caption, string? text)
    {
        var label = new Label { Text = caption, AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
        var value = new Label { Text = string.IsNullOrWhiteSpace(text) ? "—" : text, AutoSize = false, UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 3, 12, 3), TabStop = false };
        value.Paint += (_, e) => { using var pen = new Pen(Theme.Colors.Border); e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, value.Width - 1), Math.Max(0, value.Height - 1)); };
        if (card == _historyCard) _historyBody.Controls.AddRange(new Control[] { label, value });
        else card.AddFields(label, value);
        _fields.Add((card, label, value));
        _refreshTip.SetToolTip(value, value.Text);
    }
    private void ArrangeDetail()
    {
        if (!_detailOpen || _arranging || _detailBody.ClientSize.Width < 100) return;
        _arranging = true;
        try
        {
            int w = _detailBody.ClientSize.Width, gap = Space.M;
            int viewportHeight = Math.Max(0, _scroll.ClientSize.Height);
            if (w >= 870)
            {
                int first = (w - 2 * gap) / 3, second = first;
                int third = w - first - second - 2 * gap;
                int identityHeight = ArrangeCard(_identityCard, first, 1);
                int accountHeight = ArrangeCard(_accountCard, second, 1);
                int height = Math.Max(viewportHeight, Math.Max(identityHeight, accountHeight));
                _identityCard.SetBounds(0, 0, first, height);
                _accountCard.SetBounds(first + gap, 0, second, height);
                PlaceHistoryCard(first + second + 2 * gap, 0, third, height, 1);
                _detailBody.Height = height;
            }
            else
            {
                bool two = w >= 580;
                int first = two ? (w - gap) / 2 : w;
                int second = two ? w - gap - first : w;
                int identityHeight = ArrangeCard(_identityCard, first, 1);
                int accountHeight = ArrangeCard(_accountCard, second, 1);
                int historyY = two ? Math.Max(identityHeight, accountHeight) + gap : identityHeight + gap + accountHeight + gap;
                _identityCard.SetBounds(0, 0, first, identityHeight);
                _accountCard.SetBounds(two ? first + gap : 0, two ? 0 : identityHeight + gap, second, accountHeight);
                int historyCols = w >= 680 ? 2 : 1;
                int historyFields = _fields.Count(x => x.Card == _historyCard);
                int historyHeight = Math.Clamp(64 + (historyFields + historyCols - 1) / historyCols * DetailFieldStep, 140, 420);
                PlaceHistoryCard(0, historyY, w, historyHeight, historyCols);
                _detailBody.Height = historyY + historyHeight;
            }
            _footer.ArrangeActions();
        }
        finally { _arranging = false; }
        _scroll.RefreshMetrics();
    }

    private int ArrangeCard(ThemedSectionCard card, int width, int cols)
    {
        int pad = Space.L, gap = Space.M, y = card.ArrangeHeading(width, pad), i = 0;
        int fieldWidth = Math.Max(1, (width - 2 * pad - (cols - 1) * gap) / cols);
        foreach (var field in _fields.Where(x => x.Card == card))
        {
            int x = pad + i % cols * (fieldWidth + gap), top = y + i / cols * DetailFieldStep;
            field.Caption.SetBounds(x, top, fieldWidth, 22);
            if (card == _identityCard && field.Caption.Text == "Student ID" && HasStudentId)
            {
                int buttonWidth = fieldWidth >= 240 ? 92 : 40;
                int valueWidth = Math.Max(1, fieldWidth - buttonWidth - 6);
                field.Value.SetBounds(x, top + 24, valueWidth, 40);
                _copyStudentId.Text = buttonWidth == 40 ? "" : "Copy ID";
                _copyStudentId.SetBounds(field.Value.Right + 6, top + 24, buttonWidth, 40);
                _copyStudentId.BringToFront();
            }
            else field.Value.SetBounds(x, top + 24, fieldWidth, 40);
            i++;
        }
        y += (i + cols - 1) / cols * DetailFieldStep;
        if (card == _accountCard && _reason.Visible)
        {
            _reasonLabel.SetBounds(pad, y, fieldWidth, 22);
            _reason.SetBounds(pad, y + 24, fieldWidth, 40); y += DetailFieldStep;
        }
        return y + pad;
    }

    private void PlaceHistoryCard(int x, int y, int width, int height, int columns)
    {
        int pad = Space.L;
        _historyCard.SetBounds(x, y, width, height);
        int top = _historyCard.ArrangeHeading(width, pad);
        _historyColumns = columns;
        _historyScroll.SetBounds(pad, top, Math.Max(1, width - 2 * pad), Math.Max(1, height - top - pad));
        ArrangeHistoryFields();
    }

    // Long registration histories scroll inside their own card; the surrounding
    // Student and Account cards keep their normal 40px fields and stable footer.
    private void ArrangeHistoryFields()
    {
        if (_arrangingHistory || _historyBody.ClientSize.Width < 1) return;
        _arrangingHistory = true;
        try
        {
            for (int pass = 0; pass < 3; pass++)
            {
                int width = _historyBody.ClientSize.Width, cols = _historyColumns, gap = Space.M;
                int fieldWidth = Math.Max(1, (width - (cols - 1) * gap) / cols), i = 0;
                foreach (var field in _fields.Where(x => x.Card == _historyCard))
                {
                    int x = i % cols * (fieldWidth + gap), top = i / cols * DetailFieldStep;
                    field.Caption.SetBounds(x, top, fieldWidth, 22);
                    field.Value.SetBounds(x, top + 24, fieldWidth, 40);
                    i++;
                }
                _historyBody.Height = Math.Max(1, (i + cols - 1) / cols * DetailFieldStep);
                _historyScroll.RefreshMetrics();
                if (_historyBody.ClientSize.Width == width) break;
            }
        }
        finally { _arrangingHistory = false; }
    }
    private void CloseDetail()
    {
        if (_busy || !_detailOpen) return;
        _detailOpen = false; _detailAccount = null;
        RefreshActions();
        _details.Visible = false; _layout.Visible = true; _layout.BringToFront(); Render();
    }
    private async Task ProvisionAsync()
    {
        if (!CanManage || !CanProvisionAccounts || ProvisionTarget is not { StudentId: > 0, StudentActive: true, UserId: null } target) return;
        int? registrationId = SelectedPending;
        using var dialog = new StudentProvisionDialog(target.StudentNo, target.FullName, registrationId.HasValue);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        await MutateAsync(async () => {
            var credentials = await _repository.ProvisionAsync(target.StudentId, true, registrationId);
            StaffCredentialsDialog.ShowStudentCredentials(FindForm(), target.StudentNo, credentials.TemporaryPassword, credentials.RecoveryPasskey, "Student Account Created");
        });
    }
    private async Task RejectAsync(bool notEligible)
    {
        if (!CanManage || !CanProvisionAccounts || SelectedPending is not int id) return;
        string reason = notEligible ? "student not eligible" : "identity not verified";
        if (!ThemedMessageDialog.Confirm(FindForm(), "Reject Registration", $"Reject request #{id}: {reason}? The review will be retained.", true, "Reject")) return;
        await MutateAsync(() => _repository.RejectAsync(id, notEligible));
    }
    private async Task ChangeActiveAsync()
    {
        if (!CanManage || !CanChangeAccountStatus || SelectedAccount is not { IsStudentAccount: true, UserId: int id } account) return;
        bool active = !account.AccountActive; string action = active ? "Enable" : "Disable";
        if (!ThemedMessageDialog.Confirm(FindForm(), action + " Student Account", active ? $"Enable the linked account for {account.FullName}? Only active students may sign in." : $"Disable software access for {account.FullName}? Existing sessions will end. The student record and borrowing history remain unchanged.", !active, action)) return;
        await MutateAsync(() => _repository.SetActiveAsync(id, active));
    }
    private async Task ResetAsync()
    {
        if (!CanManage || !CanRecoverAccounts || SelectedAccount is not { IsStudentAccount: true, UserId: int id, AccountActive: true, StudentActive: true, RoleActive: true } account) return;
        if (!ThemedMessageDialog.Confirm(FindForm(), "Reset Student Credentials", $"Confirm you have personally verified the identity and enrollment of {account.FullName}. Resetting issues a new temporary password and passkey, invalidates the old credentials and ends existing sessions.", true, "Verified — Reset")) return;
        await MutateAsync(async () => {
            var credentials = await _repository.ResetCredentialsAsync(id, true);
            StaffCredentialsDialog.ShowStudentCredentials(FindForm(), account.StudentNo, credentials.TemporaryPassword, credentials.RecoveryPasskey, "Student Credentials Reset");
        });
    }
    private async Task UnlockAsync()
    {
        if (!CanManage || !CanRecoverAccounts || SelectedAccount is not { IsStudentAccount: true, UserId: int id } account) return;
        if (!ThemedMessageDialog.Confirm(FindForm(), "Unlock Student Account", $"Confirm that you verified {account.FullName}'s identity. Clear login and recovery attempt limits?", false, "Verified — Unlock")) return;
        await MutateAsync(() => _repository.UnlockAsync(id, true));
    }
    private async Task MutateAsync(Func<Task> operation)
    {
        if (_busy) return;
        _busy = true; _status.Text = "Saving changes…"; RefreshActions();
        try
        {
            await operation();
            if (!IsDisposed) CatalogActionFeedback.Notify(this, "Student account updated successfully.");
        }
        catch (UnauthorizedAccessException) { if (!IsDisposed) ThemedMessageDialog.ShowAlert(FindForm(), "Student Accounts", "You no longer have permission for this action.", true); }
        catch (InvalidOperationException ex) { if (!IsDisposed) ThemedMessageDialog.ShowAlert(FindForm(), "Student Accounts", ex.Message, true); }
        catch (ArgumentException ex) { if (!IsDisposed) ThemedMessageDialog.ShowAlert(FindForm(), "Student Accounts", ex.Message, true); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); if (!IsDisposed) ThemedMessageDialog.ShowAlert(FindForm(), "Student Accounts", "The operation could not be completed. Refresh before retrying.", true); }
        finally { _busy = false; }
        if (!IsDisposed) { CloseDetail(); await ReloadAsync(); }
    }
    protected override void ApplyTheme()
    {
        base.ApplyTheme(); var c = Theme.Colors;
        foreach (var p in new Control[] { _layout, _toolbar, _paging, _pagination, _results, _details, _detailBody, _titleHost }) p.BackColor = c.Background;
        _title.Font = _compactToolbar == true ? Theme.BodyStrong : Theme.Title; _title.ForeColor = c.Text;
        _rowsLabel.Font = Theme.Caption; _rowsLabel.ForeColor = c.TextMuted;
        _historyBody.BackColor = c.Surface;
        _copyStudentId.Font = Theme.BodyStrong;
        SemanticActionStyle.Apply(_copyStudentId, SemanticAction.Neutral);
        _reasonLabel.Font = Theme.Body; _reasonLabel.ForeColor = c.Text; _reasonLabel.BackColor = c.Surface;
        foreach (var field in _fields)
        {
            field.Caption.Font = Theme.Body; field.Caption.BackColor = c.Surface; field.Caption.ForeColor = c.Text;
            field.Value.Font = Theme.BodyStrong; field.Value.BackColor = c.SurfaceAlt; field.Value.ForeColor = c.Text; field.Value.Invalidate();
        }
        _status.ForeColor = _count.ForeColor = c.TextMuted; _pageNumber.ForeColor = c.Text;
        _status.Font = Theme.Caption; _count.Font = _compactToolbar == true ? Theme.Caption : Theme.Body; _pageNumber.Font = Theme.Body;
        foreach (Button button in new Button[] { _refresh, _provision, _reject, _active, _reset, _unlock, _prev, _next, _cancel })
        {
            bool primary = button == _provision, danger = button == _reject;
            button.Font = button == _cancel ? Theme.Body : Theme.BodyStrong;
            button.BackColor = primary ? Color.FromArgb(34, 139, 86) : danger ? Color.FromArgb(173, 57, 57) : button == _cancel ? c.SurfaceAlt : c.Surface;
            button.ForeColor = primary || danger ? Color.White : c.Text;
            button.FlatAppearance.BorderSize = primary || danger ? 0 : 1;
            button.FlatAppearance.BorderColor = c.Border;
            button.FlatAppearance.MouseOverBackColor = primary || danger ? ControlPaint.Light(button.BackColor, .08f) : c.SurfaceAlt;
            button.FlatAppearance.MouseDownBackColor = primary || danger ? ControlPaint.Dark(button.BackColor, .12f) : c.AccentSoft;
            if (button == _cancel) button.FlatAppearance.MouseOverBackColor = c.AccentSoft;
            if (button == _active) { button.FlatAppearance.MouseOverBackColor = Color.Empty; button.FlatAppearance.MouseDownBackColor = Color.Empty; }
            if (button is IconButton icon) icon.IconColor = primary || danger ? Color.White : c.Accent;
        }
        _footer.ApplyActionStyles();
        _back.RefreshTheme(); _header.ApplyTheme(); _grid.ApplyTheme(); _grid.CellBorderStyle = DataGridViewCellBorderStyle.None; _filter.ApplyTheme(); _sort.ApplyTheme(); _pageSize.ApplyTheme(); _reason.ApplyTheme();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) _refreshTip.Dispose();
        base.Dispose(disposing);
    }
}
