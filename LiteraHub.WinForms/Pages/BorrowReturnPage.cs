using System.Drawing.Drawing2D;
using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;
using LiteraHub.Services.Circulation;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

public sealed class BorrowReturnPage : ThemedUserControl
{
    private readonly CirculationService _service;
    private readonly ICirculationRepository _repository;
    private const int ManageButtonWidth = 216;
    private readonly CenteredIconButton _manage = new() { Text = "Manage Circulation", TextOnly = false, IconChar = IconChar.BookOpen, IconSize = 16, Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly IPermissionService _permissions;
    private readonly IStudentService _students;
    private readonly IBookService _books;
    private readonly TableLayoutPanel _list = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(16) };
    private readonly ModuleSummaryCardStrip _summary = new();
    private readonly Panel _results = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly CatalogEmptyState _empty = new();
    private bool _failed;
    private readonly ThemedDataGridView _grid = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly ThemedSearchBox _search = new() { Dock = DockStyle.Fill, Placeholder = "Search loan ID, copy ID, student, title, ISBN or date..." };
    private readonly ThemedStudentsFilterSort _filter = new(false, true);
    private readonly CatalogSortButton _sort = new();
    private readonly CatalogFilterChips _chips = new() { Dock = DockStyle.Fill };
    private readonly Label _title = new() { Text = "Borrow & Return", UseMnemonic = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _count = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _pageLabel = new() { Width = 64, Height = 32, TextAlign = ContentAlignment.MiddleCenter };
    private readonly ThemedFilterDropdown _size = new(new[] { "10", "25", "50", "100" }) { Width = 68, Height = 32 };
    private readonly Button _issue = ButtonOf("+ Borrow Book", 160), _prev = ButtonOf("‹", 36), _next = ButtonOf("›", 36);
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 300 };
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 450 };
    private int _hoverRow = -1, _hoverColumn = -1;
    private int _page = 1, _sortIndex, _total;
    private bool _busy, _reloadPending;
    private Control? _details;
    public bool IsBusy => _busy || _details is StaffCirculationPage { IsBusy: true };
    private int PageSize => new[] { 10, 25, 50, 100 }[_size.SelectedIndex];
    private LoanStatus? Status => _filter.StatusIndex == 0 ? null : (LoanStatus)(_filter.StatusIndex - 1);

    private readonly string? _initialAlert;

    public BorrowReturnPage(ICirculationRepository repository, IPermissionService permissions, IStudentService students, IBookService books, string? initialAlert = null)
    {
        _initialAlert = initialAlert;
        _repository = repository; _service = new(repository, permissions); _permissions = permissions; _students = students; _books = books;
        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 50, ModuleSummaryCardStrip.PreferredRowHeight, 56, 36, 0, 60 })
            _list.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, h));
        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ManageButtonWidth));
        heading.Controls.Add(_title, 0, 0); heading.Controls.Add(_manage, 1, 0);
        _manage.Visible = repository is IBookRequestRepository && repository is IRenewalRepository && repository is IFineRepository && permissions.Can(RolePermission.BorrowReturnView);
        _manage.Click += (_, _) => OpenManagement();
        _list.Controls.Add(heading, 0, 0); _list.Controls.Add(_summary, 0, 1);
        _summary.Add("Active Loans", IconChar.Book);
        _summary.Add("Due Today", IconChar.Clock, () => SelectStatus(2));
        _summary.Add("Overdue", IconChar.ExclamationCircle, () => SelectStatus(3));
        _summary.Add("Returned Today", IconChar.CheckCircle);
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
        if (_issue is CenteredIconButton issueIcon) { issueIcon.TextOnly = false; issueIcon.IconChar = IconChar.Book; issueIcon.IconSize = 16; }
        _issue.AccessibleName = "Borrow Book"; _issue.Dock = DockStyle.Fill; _issue.Margin = new Padding(0, 4, 0, 4);
        _search.Margin = new Padding(0, 4, 8, 4);
        _list.Controls.Add(toolbar, 0, 2); _list.Controls.Add(_status, 0, 3); _results.Controls.Add(_grid); _results.Controls.Add(_empty); _empty.Visible = false; _list.Controls.Add(_results, 0, 4);
        _empty.ActionRequested += async (_, _) => { if (_busy) return; if (_failed) await ReloadAsync(); else if (!string.IsNullOrWhiteSpace(_search.Text)) _search.Text = ""; else _filter.ClearFilters(); };
        var paging = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 12, 0, 0) };
        paging.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        paging.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); paging.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        right.Controls.AddRange(new Control[] { _next, _pageLabel, _prev, _size, new Label { Text = "Rows:", Width = 42, Height = 32, TextAlign = ContentAlignment.MiddleCenter, Font = Theme.Caption } });
        foreach (Control control in right.Controls) control.Margin = new Padding(4, 8, 0, 0);
        _count.Margin = Padding.Empty; _count.Padding = Padding.Empty; _count.TextAlign = ContentAlignment.MiddleLeft;
        paging.Controls.Add(_count, 0, 0); paging.Controls.Add(right, 1, 0); _list.Controls.Add(paging, 0, 5); Controls.Add(_list);
        void InstallToolbar() { bool compact = ClientSize.Width < 590; CatalogToolbarChrome.Install(_list, toolbar, _status, _search, _filter, _issue, _sort, _chips, compact, true); toolbar.ColumnStyles[3].Width = _permissions.Can(RolePermission.BorrowReturnBorrow) ? (compact ? 44 : 160) : 0; heading.ColumnStyles[1].Width = toolbar.ColumnStyles[2].Width + toolbar.ColumnStyles[3].Width; if (heading.ColumnStyles[1].Width < ManageButtonWidth && !_permissions.Can(RolePermission.BorrowReturnBorrow)) heading.ColumnStyles[1].Width = ManageButtonWidth; _manage.Text = compact && _permissions.Can(RolePermission.BorrowReturnBorrow) ? "" : "Manage Circulation"; _manage.AccessibleName = "Manage Circulation"; _issue.Text = compact ? "" : "Borrow Book"; paging.ColumnStyles[1].Width = compact ? 245 : 300; }
        InstallToolbar(); bool wasCompact = ClientSize.Width < 590;
        Resize += (_, _) => { bool compact = ClientSize.Width < 590; if (compact != wasCompact) { wasCompact = compact; InstallToolbar(); } };
        _sort.Configure(new[] { "Newest First", "Oldest First", "Due Date", "Student Name A–Z", "Book Title A–Z" }, () => _sortIndex, i => { _sortIndex = i; Changed(); });
        AddColumn("BorrowId", "Loan ID", 12, 65); AddColumn("StudentName", "Student", 25, 110); AddColumn("Title", "Book Title", 32, 120); AddColumn("BorrowDate", "Borrow Date", 15, 95, "MMM dd, yyyy"); AddColumn("DueDate", "Due Date", 15, 95, "MMM dd, yyyy");
        AddFixed("Status", "Status", 90); AddFixed("Actions", "", 55);
        _grid.ReadOnlyDisplayMode = true; _grid.ShowCellToolTips = false;
        _grid.DataBindingComplete += (_, _) => { _grid.ClearRowSelection(); ClearHover(); };
        _grid.CellPainting += PaintCell;
        // Match Books: the read-only grid suppresses CellMouseDown.
        _grid.CellMouseUp += (_, e) => { if (e.Button == MouseButtons.Left && e.RowIndex >= 0 && e.ColumnIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == "Actions") OpenRow(e.RowIndex); };
        _grid.MouseMove += (_, e) => {
            var hit = _grid.HitTest(e.X, e.Y);
            if (_busy || _details is not null || hit.Type != DataGridViewHitTestType.Cell || hit.RowIndex < 0 || hit.ColumnIndex < 0 || _grid.Columns[hit.ColumnIndex].Name is not ("Actions" or "Status")) { ClearHover(); return; }
            if (_hoverRow == hit.RowIndex && _hoverColumn == hit.ColumnIndex) return;
            ClearHover(); _hoverRow = hit.RowIndex; _hoverColumn = hit.ColumnIndex;
            _grid.Cursor = _grid.Columns[hit.ColumnIndex].Name == "Actions" ? Cursors.Hand : Cursors.Default;
            _hoverTimer.Start();
        };
        _grid.MouseLeave += (_, _) => ClearHover();
        _grid.Scroll += (_, _) => ClearHover();
        _hoverTimer.Tick += (_, _) => {
            _hoverTimer.Stop();
            if (_busy || _details is not null || _hoverRow < 0 || _hoverRow >= _grid.Rows.Count || _hoverColumn < 0 || _hoverColumn >= _grid.Columns.Count) return;
            var point = _grid.PointToClient(Control.MousePosition); var hit = _grid.HitTest(point.X, point.Y);
            if (hit.RowIndex != _hoverRow || hit.ColumnIndex != _hoverColumn || _grid.Rows[_hoverRow].DataBoundItem is not LoanRow row) return;
            var rect = _grid.GetCellDisplayRectangle(_hoverColumn, _hoverRow, false);
            _tips.Show(_grid.Columns[_hoverColumn].Name == "Actions" ? "View Details" : StatusText(row), _grid, rect.Left + rect.Width / 2, rect.Bottom + 3, 2500);
        };
        _search.TextChanged += (_, _) => Changed(); _filter.SelectionChanged += (_, _) => Changed(); _size.SelectedIndexChanged += (_, _) => Changed();
        _prev.Click += async (_, _) => { if (_page > 1) { _page--; await ReloadAsync(); } };
        _next.Click += async (_, _) => { if ((long)_page * PageSize < _total) { _page++; await ReloadAsync(); } };
        _issue.Click += async (_, _) => await OpenIssueAsync();
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await ReloadAsync(); };
        _tips.SetToolTip(_filter, "Filter"); ApplyTheme();
    }
    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (_initialAlert is "pending-requests" or "pending-renewals")
        {
            OpenManagement(_initialAlert);
            if (_details is not null) return;
        }
        if (_initialAlert == "due-today") _filter.SetStatusIndex(2);
        else if (_initialAlert == "overdue") _filter.SetStatusIndex(3);
        _debounce.Stop();
        await ReloadAsync();
    }
    private static Button ButtonOf(string text, int width) => new CenteredIconButton { TextOnly = true, Text = text, Width = width, Height = 32, Margin = new Padding(0, 4, 4, 4), Cursor = Cursors.Hand };
    private void AddColumn(string property, string title, float weight, int min, string? format = null)
    {
        var c = new DataGridViewTextBoxColumn { Name = property, HeaderText = title, DataPropertyName = property, FillWeight = weight, MinimumWidth = min, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable };
        if (format is not null) c.DefaultCellStyle.Format = format; _grid.Columns.Add(c);
    }
    private void ClearHover()
    {
        _hoverTimer.Stop(); _tips.Hide(_grid); _hoverRow = _hoverColumn = -1;
        if (!IsDisposed && !Disposing) _grid.Cursor = Cursors.Default;
    }
    private void AddFixed(string name, string title, int width)
    {
        var column = new DataGridViewTextBoxColumn { Name = name, HeaderText = title, Width = width, MinimumWidth = width, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, SortMode = DataGridViewColumnSortMode.NotSortable };
        column.HeaderCell.Style.Alignment = column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        column.HeaderCell.Style.Padding = column.DefaultCellStyle.Padding = Padding.Empty;
        _grid.Columns.Add(column);
    }
    private static string StatusText(LoanRow row) => row.Status == "DueToday" ? "Due Today" : row.Status;
    private void PaintCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || _grid.Rows[e.RowIndex].DataBoundItem is not LoanRow row) return;
        string name = _grid.Columns[e.ColumnIndex].Name;
        if (name != "Status" && name != "Actions") return;
        e.PaintBackground(e.CellBounds, false);
        var g = e.Graphics; if (g is null) return;
        Color color = name == "Actions" ? Theme.Colors.Accent : row.Status switch { "Returned" => Theme.Colors.PillGoodText, "Overdue" => Theme.Colors.Danger, "DueToday" => Theme.Mode == ThemeMode.Dark ? Color.FromArgb(251, 191, 100) : Color.FromArgb(154, 77, 0), _ => Theme.Colors.Accent };
        var previous = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        int x = e.CellBounds.Left + e.CellBounds.Width / 2, y = e.CellBounds.Top + e.CellBounds.Height / 2;
        if (name == "Actions") g.DrawLines(pen, new[] { new Point(x - 4, y - 7), new Point(x + 3, y), new Point(x - 4, y + 7) });
        else if (row.Status == "Borrowed") { g.DrawRectangle(pen, x - 6, y - 8, 12, 16); g.DrawLine(pen, x - 3, y + 4, x + 3, y + 4); }
        else { g.DrawEllipse(pen, x - 9, y - 9, 18, 18); if (row.Status == "Returned") g.DrawLines(pen, new[] { new Point(x - 5, y), new Point(x - 1, y + 4), new Point(x + 6, y - 4) }); else if (row.Status == "DueToday") g.DrawLines(pen, new[] { new Point(x, y - 5), new Point(x, y), new Point(x + 4, y + 2) }); else { g.DrawLine(pen, x, y - 4, x, y + 1); g.DrawEllipse(pen, x, y + 4, 1, 1); } }
        g.SmoothingMode = previous; e.Handled = true;
    }
    private void SelectStatus(int index) => _filter.SetStatusIndex(_filter.StatusIndex == index ? 0 : index);
    private void Changed() { _page = 1; _debounce.Stop(); _debounce.Start(); }
    private async Task ReloadAsync()
    {
        if (IsDisposed || _details is not null) return;
        if (_busy) { _reloadPending = true; return; }
        _busy = true; _failed = false; _empty.Visible = false; UpdateActions(); _summary.SetLoading(); _status.Text = "Loading transactions…";
        try
        {
            var result = await _service.SearchAsync(new LoanQuery(_search.Text, Status, Page: _page, PageSize: PageSize, Sort: (LoanSort)_sortIndex));
            if (IsDisposed) return;
            _page = result.Page; _total = result.TotalMatches; _grid.DataSource = result.Rows.ToList();
            _summary.SetValues(result.Summary.Active, result.Summary.DueToday, result.Summary.Overdue, result.Summary.ReturnedToday);
            _summary.SetSelected(_filter.StatusIndex is 2 or 3 ? _filter.StatusIndex - 1 : -1);
            _count.Text = _total == 0 ? "Showing 0–0 of 0" : $"Showing {(_page - 1) * PageSize + 1}–{Math.Min(_page * PageSize, _total)} of {_total}";
            _pageLabel.Text = $"{_page} / {Math.Max(1, (int)Math.Ceiling((double)_total / PageSize))}";
            _status.Text = _total == 0 ? "No matching records." : $"{_total} transactions match.";
            if (_total == 0) { _empty.Configure(!string.IsNullOrWhiteSpace(_search.Text) ? CatalogEmptyKind.NoSearchResults : Status is not null ? CatalogEmptyKind.NoFilterResults : CatalogEmptyKind.NoRecords, false, "transaction", "transactions", "loan ID, copy ID, student, title, ISBN or date"); _empty.Visible = true; _empty.BringToFront(); }
            var chips = new List<(string Text, Action Remove)>(); if (Status is not null) chips.Add(("Status: " + _filter.StatusOptions[_filter.StatusIndex], _filter.ClearFilters));
            CatalogToolbarChrome.ShowChips(_list, _chips, chips, _filter.ClearFilters);
        }
        catch (Exception ex) { if (!IsDisposed) { _grid.DataSource = null; _total = 0; _summary.SetUnavailable(); _status.Text = "Unable to load transactions."; _failed = true; _empty.Configure(CatalogEmptyKind.LoadFailed, false, "transaction", "transactions"); _empty.Visible = true; _empty.BringToFront(); _count.Text = "Showing 0–0 of 0"; _pageLabel.Text = "1 / 1"; } System.Diagnostics.Debug.WriteLine(ex); }
        finally { _busy = false; if (!IsDisposed) { UpdateActions(); if (_reloadPending) { _reloadPending = false; _debounce.Start(); } } }
    }
    private void UpdateActions()
    {
        _issue.Visible = _permissions.Can(RolePermission.BorrowReturnBorrow); _issue.Enabled = !_busy; _manage.Enabled = !_busy; _prev.Enabled = !_busy && _page > 1; _next.Enabled = !_busy && (long)_page * PageSize < _total; _grid.Enabled = !_busy;
    }
    private void OpenManagement(string? initialAlert = null)
    {
        if (_busy || _details is not null || !_permissions.Can(RolePermission.BorrowReturnView) ||
            _repository is not IBookRequestRepository requests || _repository is not IRenewalRepository renewals || _repository is not IFineRepository fines) return;
        ClearHover(); _debounce.Stop();
        var page = new StaffCirculationPage(requests, renewals, fines, _permissions, initialAlert);
        _details = page; page.Dock = DockStyle.Fill; Controls.Add(page); page.BringToFront(); _list.Visible = false;
        page.BackRequested += async (_, _) => { if (!page.IsBusy && !IsDisposed) await CloseEditorAsync(); };
    }
    private void OpenRow(int index) { if (!_busy && _details is null && index >= 0 && index < _grid.Rows.Count && _grid.Rows[index].DataBoundItem is LoanRow row) ShowLoan(row); }
    private void ShowLoan(LoanRow row)
    {
        var editor = new LoanEditorPage("Loan Details", $"Loan #{row.BorrowId} · {StatusText(row)}");
        editor.AddCard("Student Information", IconChar.UserGraduate, new[] { ("Student ID", row.StudentNo), ("Full Name", row.StudentName), ("Borrow Remarks", row.Remarks ?? "—"), ("Issue Defects / Remarks", row.IssueDefectNotes ?? "—") });
        editor.AddCard("Book Information", IconChar.Book, new[] { ("Title", row.Title), ("ISBN", row.Isbn), ("Physical Copy", row.CopyNumber), ("Issue Condition", row.IssueCondition is null ? "Not recorded" : row.IssueCondition + (row.IssueConditionProvisional ? " (provisional)" : "") + (row.ConditionalAcknowledgedAt.HasValue ? " · Acknowledged" : "")), ("Return Condition", row.ReturnCondition ?? "—") });
        editor.AddCard("Transaction Information", IconChar.Clock, new[] { ("Loan ID", row.BorrowId.ToString()), ("Status", StatusText(row)), ("Borrow Date", row.BorrowDate.ToString("MMM dd, yyyy")), ("Due Date", row.DueDate.ToString("MMM dd, yyyy")), ("Return Date", row.ReturnDate?.ToString("MMM dd, yyyy") ?? "—"), ("Return Remarks / Defects", (row.ReturnRemarks ?? "—") + (row.ReturnDefectNotes is { Length: > 0 } ? "\nDefects: " + row.ReturnDefectNotes : "")) });
        if (row.Status != "Returned" && _permissions.Can(RolePermission.BorrowReturnReturn)) editor.SetAction("Return Book", async () => { await OpenReturnAsync(row); });
        ShowEditor(editor);
    }
    private async Task OpenIssueAsync(int? selectedStudentId = null, int? selectedBookId = null, string? draftRemarks = null)
    {
        if (_busy || _details is not null) return; _busy = true; UpdateActions();
        try
        {
            var students = await _students.GetAllAsync(); var books = await _books.GetAllAsync(); if (IsDisposed) return;
            var editor = new LoanEditorPage("Borrow Book", "Choose an active student and an available book.");
            var student = editor.AddPicker("Student", IconChar.UserGraduate, students.Where(x => x.IsActive).Select(x => (x.StudentId, $"{x.FirstName} {x.MiddleName} {x.LastName}".Replace("  ", " ").Trim(), x.StudentNo, (int?)null)));
            var book = editor.AddPicker("Book", IconChar.Book, books.Where(x => x.LendableCopies > 0 || x.ConditionalLendableCopies > 0)
                .Select(x => (x.BookId, x.Title, x.Isbn + (x.ConditionalLendableCopies > 0 ? $" · {x.ConditionalLendableCopies} conditional" : ""), (int?)(x.LendableCopies + x.ConditionalLendableCopies))));
            var remarks = editor.AddLoanSummary(student, book);
            editor.SetAction("Select Copy", async () =>
            {
                if (student.SelectedId is not int sid || book.SelectedId is not int bid) throw new InvalidOperationException("Select a student and book from the lists.");
                await OpenCopyIssueAsync(sid, bid, student.SelectedText ?? "", book.SelectedText ?? "", remarks.Text);
            });
            editor.RequireSelection(() => student.SelectedId.HasValue && book.SelectedId.HasValue, student, book);
            if (selectedStudentId is int sid) student.SelectId(sid);
            if (selectedBookId is int bid) book.SelectId(bid);
            remarks.Text = draftRemarks ?? "";
            ShowEditor(editor);
        }
        catch (Exception ex) { if (!IsDisposed) ShowError(ex); }
        finally { _busy = false; if (!IsDisposed) UpdateActions(); }
    }
    private async Task OpenCopyIssueAsync(int studentId, int bookId, string student, string book, string remarks)
    {
        var copies = await _service.GetIssueCopiesAsync(bookId);
        if (IsDisposed) return;
        if (copies.Count == 0) throw new InvalidOperationException("No eligible copy remains. Go back and select another book.");
        var editor = new LoanEditorPage("Select Physical Copy", "Choose and verify the exact copy being issued.");
        editor.AddCard("Loan Information", IconChar.Book, new[] { ("Student", student), ("Book", book), ("Borrow Remarks", string.IsNullOrWhiteSpace(remarks) ? "—" : remarks) });
        var picker = editor.AddPicker("Physical Copy", IconChar.Book, copies.Select(c => (c.CopyId, c.CopyNumber, c.Condition + " · " + c.Eligibility + (c.IsProvisional ? " · Provisional" : ""), (int?)null)));
        var verified = editor.AddCopyVerification(picker, copies);
        editor.SetAction("Borrow Book", async () =>
        {
            var copy = copies.FirstOrDefault(c => c.CopyId == picker.SelectedId);
            if (copy is null || !verified.Checked) throw new InvalidOperationException("Select and verify a physical copy first.");
            await _service.IssueAsync(new(studentId, bookId, remarks, copy.CopyId, copy.Revision, copy.Eligibility == "Conditional"));
            await CloseEditorAsync();
            LiteraHub.WinForms.Forms.ThemedMessageDialog.ShowAlert(FindForm(), "Circulation", $"{copy.CopyNumber} borrowed successfully.", false);
        });
        editor.RequireSelection(() => picker.SelectedId.HasValue && verified.Checked, picker);
        ShowEditor(editor, async () => { await CloseEditorAsync(); if (!IsDisposed) await OpenIssueAsync(studentId, bookId, remarks); });
    }
    private async Task OpenReturnAsync(LoanRow row)
    {
        try
        {
            var conditions = await _books.GetStatusesAsync(); if (IsDisposed) return;
            var editor = new LoanEditorPage("Return Book", $"Loan #{row.BorrowId} · {row.StudentName}");
            editor.AddCard("Loan Information", IconChar.Book, new[] { ("Book Title", row.Title), ("Physical Copy", row.CopyNumber), ("Student ID", row.StudentNo), ("Due Date", row.DueDate.ToString("MMM dd, yyyy")) });
            var condition = editor.AddPicker("Return Condition", IconChar.CheckCircle, conditions.Where(x => x.IsActive).Select(x => (x.Id, x.Name + (x.IsBorrowable ? " · Borrowable" : " · Withhold from lending"))), showSearch: false);
            var notes = editor.AddReturnNotes();
            editor.SetAction("Confirm Return", async () => { if (condition.SelectedId is not int id) throw new InvalidOperationException("Select the actual return condition."); await _service.ReturnAsync(new(row.BorrowId, id, notes.Remarks.Text, notes.Defects.Text)); await CloseEditorAsync(); LiteraHub.WinForms.Forms.ThemedMessageDialog.ShowAlert(FindForm(), "Circulation", "Book returned successfully.", false); });
            editor.RequireSelection(() => condition.SelectedId.HasValue, condition);
            ShowEditor(editor);
        }
        catch (Exception ex) { if (!IsDisposed) ShowError(ex); }
    }
    private void ShowEditor(LoanEditorPage editor, Func<Task>? onBack = null)
    {
        ClearHover(); _details?.Dispose(); _details = editor; _list.Visible = false; editor.Dock = DockStyle.Fill; Controls.Add(editor); editor.BringToFront();
        editor.BackRequested += async (_, _) => { if (!_busy) { if (onBack is null) await CloseEditorAsync(); else await onBack(); } };
        editor.Execute = async action => { if (_busy) return; _busy = true; editor.SetBusy(true); try { await action(); } catch (Exception ex) { if (!IsDisposed) { if (!editor.IsDisposed) editor.SetBusy(false); ShowError(ex); } } finally { _busy = false; if (!editor.IsDisposed) editor.SetBusy(false); if (!IsDisposed && _details is null) await ReloadAsync(); } };
    }
    private async Task CloseEditorAsync() { _details?.Dispose(); _details = null; _list.Visible = true; if (!_busy) await ReloadAsync(); }
    private void ShowError(Exception ex) { System.Diagnostics.Debug.WriteLine(ex); LiteraHub.WinForms.Forms.ThemedMessageDialog.ShowAlert(FindForm(), "Circulation", ex is InvalidOperationException or ArgumentException ? ex.Message : "The operation could not be completed. Reopen the page and retry.", true); }
    protected override void ApplyTheme()
    {
        base.ApplyTheme(); var c = Theme.Colors; _list.BackColor = c.Background; _title.ForeColor = c.Text; _status.ForeColor = _count.ForeColor = c.TextMuted; _pageLabel.ForeColor = c.Text; _title.Font = Theme.Title; _count.AutoEllipsis = true; _status.Font = Theme.Caption; _count.Font = Theme.Body; _pageLabel.Font = Theme.Body;
        foreach (var b in new[] { _issue, _prev, _next }) { b.Font = Theme.BodyStrong; SemanticActionStyle.Apply(b, b == _issue ? SemanticAction.Accent : SemanticAction.Neutral); }
        _manage.Font = Theme.BodyStrong; SemanticActionStyle.Apply(_manage, SemanticAction.Neutral);
        _grid.ApplyTheme(); _grid.ClearRowSelection(); _filter.ApplyTheme(); _size.ApplyTheme(); _sort.ApplyTheme();
    }
    protected override void Dispose(bool disposing) { if (disposing) { _debounce.Dispose(); _hoverTimer.Dispose(); _tips.Dispose(); } base.Dispose(disposing); }
}
