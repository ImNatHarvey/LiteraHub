using System.Globalization;
using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

/// <summary>Read-only Home dashboard. All data is obtained through existing authorized services.</summary>
internal sealed class DashboardPage : ThemedUserControl
{
    private sealed record Section(ThemedSectionCard Card, Label Heading, Label Status, ThemedDataGridView Grid, CenteredIconButton Open, Func<Task<string[][]>> Load, string[] Columns);
    private readonly TableLayoutPanel _root = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(16) };
    private readonly Label _heading = new() { Text = "Home", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _date = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true };
    private readonly Label _message = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly ScrollHost _scroll = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _content = new() { Height = 1 };
    private readonly List<Section> _sections = new();
    private readonly List<(ModuleSummaryCard Card, Func<Task<long>> Load)> _metrics = new();
    private readonly List<(ThemedSectionCard Card, Control Body, Func<Task> Load)> _visuals = new();
    private readonly List<(Control Card, int Height, int Span)> _layout = new();
    private readonly Dictionary<Control, string> _titles = new();
    private readonly Dictionary<string, Task<IReadOnlyList<Book>>> _catalog = new();
    private Task<List<LoanRow>>? _loanCache;
    private Task<List<BookRequestRow>>? _requestCache;
    private Task<List<FineRow>>? _fineCache;
    private Task<LoanPage>? _summaryCache;
    private readonly List<(AssociatedBooksGallery Gallery, Func<Task<Book[]>> Load)> _shelves = new();
    private ModuleSummaryCard? _moneyCard;
    private Func<Task<decimal>>? _moneyLoad;

    private readonly ToolTip _tips = new();
    private bool _busy, _arranging;
    private Func<Task<bool>>? _validate;

    private DashboardPage(string subtitle)
    {
        _message.Text = subtitle;
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
        _date.Text = DateTime.UtcNow.AddHours(8).ToString("ddd, MMM dd, yyyy");
        header.Controls.Add(_heading, 0, 0); header.Controls.Add(_date, 1, 0);
        _root.Controls.Add(header, 0, 0); _root.Controls.Add(_message, 0, 1); _root.Controls.Add(_scroll, 0, 2);
        Controls.Add(_root); _scroll.SetContent(_content);
        _scroll.Resize += (_, _) => Arrange(); _content.Resize += (_, _) => Arrange();
        Disposed += (_, _) => _tips.Dispose();
    }

    public DashboardPage(IBookService books, IStudentService students, ICirculationRepository? circulation, IPermissionService permissions, Action<string> navigate)
        : this("Library overview · Select a section to open its module.")
    {
        bool catalog = permissions.Can(RolePermission.BooksView);
        bool loans = circulation != null && permissions.Can(RolePermission.BorrowReturnView);
        Task<IReadOnlyList<Book>> Catalog() => GetCatalog(() => books.GetAllAsync());
        Task<LoanPage> Summary() => _summaryCache ??= circulation!.SearchAsync(new LoanQuery(PageSize: 1));
        Task<List<LoanRow>> History() => _loanCache ??= AllLoans(circulation!.SearchAsync);
        var actual = circulation as CirculationRepository;
        Task<List<BookRequestRow>> Requests() => _requestCache ??= All(actual!.GetRequestsAsync, x => x.RequestId);
        Task<List<FineRow>> Fines() => _fineCache ??= All<FineRow>((p, n) => actual!.GetFinesAsync(null, p, n), x => x.FineId);
        if (catalog)
        {
            Metric("Total Titles", IconChar.Book, () => navigate("books"), async () => (await Catalog()).Count);
            Metric("Available Copies", IconChar.BookOpen, () => navigate("books"), async () => (await Catalog()).Sum(x => (long)x.LendableCopies));
        }
        if (loans)
        {
            Metric("Active Loans", IconChar.SyncAlt, () => navigate("borrow"), async () => (await Summary()).Summary.Active);
            Metric("Overdue Loans", IconChar.Clock, () => navigate("borrow"), async () => (await Summary()).Summary.Overdue);
            if (actual != null)
            {
                Metric("Pending Requests", IconChar.Book, () => navigate("borrow"), async () => (await Requests()).Count(x => x.Status == "Pending"));
                Money("Outstanding Fines", () => navigate("borrow"), async () => (await Fines()).Sum(x => x.Balance));
            }
        }
        if (loans)
            Chart("Borrowing Trends · Last 6 Months", IconChar.ChartBar, async () => Months(await History()), 2);
        if (catalog)
            Chart("Category Distribution · Title Memberships", IconChar.Tags, async () => CategoryCounts(await Catalog()), 1);
        if (catalog || loans)
            Add("Alerts & Attention", IconChar.Bell, new[] { "Item", "Count" }, loans ? "Open Circulation" : "Open Books", () => navigate(loans ? "borrow" : "books"), async () =>
            {
                var rows = new List<string[]>();
                if (catalog) rows.Add(Pair("Low Stock (2 or Fewer)", (await Catalog()).Count(x => x.LendableCopies <= 2)));
                if (loans) { rows.Add(Pair("Overdue Loans", (await Summary()).Summary.Overdue)); rows.Add(Pair("Due Today", (await Summary()).Summary.DueToday)); if (actual != null) rows.Add(Pair("Pending Approvals", (await Requests()).Count(x => x.Status == "Pending"))); }
                return rows.ToArray();
            });
        if (loans)
        {
            Add("Recent Transactions", IconChar.SyncAlt, new[] { "Date", "Type", "Book Title", "Status" }, "View Circulation", () => navigate("borrow"), async () => (await History()).SelectMany(x => x.ReturnDate.HasValue ? new[] { (Date: x.BorrowDate, Type: "Borrow", Loan: x), (Date: x.ReturnDate.Value, Type: "Return", Loan: x) } : new[] { (Date: x.BorrowDate, Type: "Borrow", Loan: x) }).OrderByDescending(x => x.Date).ThenByDescending(x => x.Loan.BorrowId).Take(8).Select(x => new[] { Day(x.Date), x.Type, x.Loan.Title, Friendly(x.Loan.Status) }).ToArray(), 2);
            Add("Top Borrowed Books", IconChar.BookOpen, new[] { "Title", "Loans" }, "View Circulation", () => navigate("borrow"), async () => (await History()).GroupBy(x => x.BookId).OrderByDescending(x => x.Count()).ThenBy(x => x.Key).Take(5).Select(x => Pair(x.First().Title, x.Count())).ToArray());
        }
        var actions = new List<(string Text, Action Open)>();
        if (catalog) actions.Add(("Browse Inventory", () => navigate("books")));
        if (loans) actions.Add(("Manage Circulation", () => navigate("borrow")));
        if (permissions.Can(RolePermission.StudentsView)) actions.Add(("Manage Students", () => navigate("students")));
        if (permissions.Can(RolePermission.AuthorsView)) actions.Add(("Manage Authors", () => navigate("authors")));
        if (permissions.Can(RolePermission.ActivityLogView)) actions.Add(("View Activity Log", () => navigate("activity")));
        else if (permissions.Can(RolePermission.CategoriesView)) actions.Add(("Manage Categories", () => navigate("categories")));
        if (permissions.Can(RolePermission.UsersView)) actions.Add(("Manage Staff Accounts", () => navigate("users")));
        if (actions.Count > 0) QuickActions(actions);
        if (catalog)
            Add("Physical Inventory", IconChar.Book, new[] { "Metric", "Count" }, "Open Books", () => navigate("books"), async () => { var items = await Catalog(); return new[] { Pair("Physical Copies", items.Sum(x => (long)x.TotalCopies)), Pair("Standard Available", items.Sum(x => (long)x.LendableCopies)), Pair("Conditional Available", items.Sum(x => (long)x.ConditionalLendableCopies)), Pair("Unassessed", items.Sum(x => (long)x.UnassessedCopies)) }; });
        if (permissions.Can(RolePermission.StudentsView))
            Metric("Active Students", IconChar.UserAlt, () => navigate("students"), async () => (await students.GetAllAsync()).Count);
        if (_layout.Count == 0 && _metrics.Count == 0) _message.Text = "No dashboard sections are available for your current permissions.";
        FinishLayout(false); ApplyTheme(); Arrange();
    }

    public DashboardPage(StudentPortalInfo info, StudentPortalRepository portal, CirculationRepository circulation, Func<string, Task> navigate)
        : this("Discover your next great read · Explore the library and keep track of your books.")
    {
        _heading.Text = "Welcome back, " + info.FullName;
        _validate = async () => await portal.GetOwnAsync() != null;
        Task<LoanPage> Summary() => _summaryCache ??= circulation.SearchOwnLoansAsync(new LoanQuery(PageSize: 1));
        Task<List<LoanRow>> History() => _loanCache ??= AllLoans(circulation.SearchOwnLoansAsync);
        Task<List<BookRequestRow>> Requests() => _requestCache ??= All(circulation.GetRequestsAsync, x => x.RequestId);
        Task<List<FineRow>> Fines() => _fineCache ??= All<FineRow>((p, n) => circulation.GetFinesAsync(null, p, n), x => x.FineId);
        Task<IReadOnlyList<Book>> Catalog() => GetCatalog(portal.GetBooksAsync);
        void Go(string key) => _ = navigate(key);
        Metric("Active Loans", IconChar.BookOpen, () => Go("loans"), async () => (await Summary()).Summary.Active);
        Metric("Due Today / Overdue", IconChar.Clock, () => Go("loans"), async () => { var a = (await Summary()).Summary; return a.DueToday + a.Overdue; });
        Metric("Ready Pickups", IconChar.CheckCircle, () => Go("requests"), async () => (await Requests()).Count(x => x.Status == "Ready"));
        Metric("Pending Requests", IconChar.Book, () => Go("requests"), async () => (await Requests()).Count(x => x.Status == "Pending"));
        Money("Fines Balance", () => Go("fines"), async () => (await Fines()).Sum(x => x.Balance));
        Shelf("Discover Available Books", async () => {
            var history = await History(); var catalog = await Catalog(); var used = history.Select(x => x.BookId).ToHashSet();
            var preferences = catalog.Where(x => used.Contains(x.BookId)).SelectMany(x => x.CategoryNames).GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
            return catalog.Where(x => x.LendableCopies > 0 && !used.Contains(x.BookId)).OrderByDescending(x => x.CategoryNames.Sum(c => preferences.GetValueOrDefault(c))).ThenByDescending(x => x.CreatedAt).Take(10).ToArray();
        }, () => Go("browse"));
        QuickActions(new() { ("Browse Catalog", () => Go("browse")), ("My Borrowings", () => Go("loans")), ("My Requests & Pickups", () => Go("requests")), ("Renew a Loan", () => Go("renewals")), ("My Fines", () => Go("fines")), ("View Notifications", () => Go("notices")) });
        Add("Upcoming Returns", IconChar.Clock, new[] { "Book Title", "Due Date", "Status" }, "My Borrowings", () => Go("loans"), async () => (await History()).Where(x => x.ReturnDate == null).OrderBy(x => x.DueDate).Take(4).Select(x => new[] { x.Title, Day(x.DueDate), Friendly(x.Status) }).ToArray());
        Chart("My Borrowing Activity · Last 6 Months", IconChar.ChartBar, async () => Months(await History()), 1);
        Chart("Explore Categories", IconChar.Tags, async () => (await Catalog()).SelectMany(x => x.CategoryNames.Distinct()).GroupBy(x => x).OrderByDescending(x => x.Count()).Take(6).Select(x => (x.Key, (long)x.Count())).ToArray(), 1);
        Shelf("New Arrivals", async () => (await Catalog()).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.BookId).Take(10).ToArray(), () => Go("browse"));
        Add("Recent Notifications", IconChar.Bell, new[] { "Notice", "Date", "Status" }, "Notifications", () => Go("notices"), async () => (await circulation.GetNotificationsAsync(1, 8)).Select(x => new[] { string.Concat(x.Kind.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + c : c.ToString())), Day(x.CreatedAt), x.ReadAt.HasValue ? "Read" : "Unread" }).ToArray());
        Add("My Requests & Pickups", IconChar.Book, new[] { "Book Title", "Status", "Pickup Deadline (UTC)" }, "My Requests", () => Go("requests"), async () => (await Requests()).Where(x => x.Status is "Pending" or "Ready").OrderByDescending(x => x.Status == "Ready").Take(4).Select(x => new[] { x.Title, x.Status, x.PickupUntil?.ToString("MMM dd, HH:mm") ?? "—" }).ToArray(), 2);
        FinishLayout(true); ApplyTheme(); Arrange();
    }

    private void FinishLayout(bool student)
    {
        Visual("Discover LiteraHub", IconChar.BookOpen, new LoginCarouselControl(), 300, 1, () => Task.CompletedTask);
        string[] order = student
            ? new[] { "Upcoming Returns", "My Requests & Pickups", "Quick Actions", "Discover Available Books", "New Arrivals", "Recent Notifications", "My Borrowing Activity", "Explore Categories", "Discover LiteraHub" }
            : new[] { "Alerts & Attention", "Recent Transactions", "Quick Actions", "Physical Inventory", "Top Borrowed Books", "Borrowing Trends", "Category Distribution", "Discover LiteraHub" };
        int Rank(Control card) { int n = Array.FindIndex(order, x => _titles[card].StartsWith(x, StringComparison.Ordinal)); return n < 0 ? order.Length : n; }
        var sorted = _layout.OrderBy(x => Rank(x.Card)).ToArray(); _layout.Clear(); _layout.AddRange(sorted);
    }

    private Task<IReadOnlyList<Book>> GetCatalog(Func<Task<IReadOnlyList<Book>>> load)
    { if (!_catalog.TryGetValue("books", out var task)) _catalog["books"] = task = load(); return task; }
    private static async Task<List<LoanRow>> AllLoans(Func<LoanQuery, Task<LoanPage>> load)
    {
        var rows = new List<LoanRow>(); var seen = new HashSet<int>();
        for (int p = 1; ; p++) { var page = await load(new LoanQuery(Page: p, PageSize: 100)); foreach (var row in page.Rows) { if (!seen.Add(row.BorrowId)) throw new InvalidOperationException("Loans changed during loading."); rows.Add(row); } if ((long)page.Page * page.PageSize >= page.TotalMatches || page.Rows.Count == 0) return rows; }
    }
    private static (string, long)[] CategoryCounts(IEnumerable<Book> books)
    {
        var groups = books.SelectMany(x => x.CategoryNames.Distinct()).GroupBy(x => x).Select(x => (Name: x.Key, Count: x.LongCount())).OrderByDescending(x => x.Count).ThenBy(x => x.Name).ToArray();
        var top = groups.Take(5).ToList(); if (groups.Length > 5) top.Add(("Other categories", groups.Skip(5).Sum(x => x.Count))); return top.ToArray();
    }
    private static (string, long)[] Months(IEnumerable<LoanRow> rows)
    {
        var today = DateTime.UtcNow.AddHours(8); var first = new DateTime(today.Year, today.Month, 1).AddMonths(-5);
        return Enumerable.Range(0, 6).Select(i => { var m = first.AddMonths(i); return (m.ToString("MMM yy"), rows.LongCount(x => x.BorrowDate >= m && x.BorrowDate < m.AddMonths(1))); }).ToArray();
    }
    private void Metric(string title, IconChar icon, Action open, Func<Task<long>> load)
    { var card = new ModuleSummaryCard(title, icon, open); _content.Controls.Add(card); _metrics.Add((card, load)); }
    private void Money(string title, Action open, Func<Task<decimal>> load)
    { _moneyCard = new ModuleSummaryCard(title, IconChar.Coins, open); _content.Controls.Add(_moneyCard); _moneyLoad = load; }
    private void Visual(string title, IconChar icon, Control body, int height, int span, Func<Task> load)
    { var card = new ThemedSectionCard(new Label { Text = title, UseMnemonic = false }, icon); body.Dock = DockStyle.None; card.AddFields(body); _content.Controls.Add(card); _visuals.Add((card, body, load)); _layout.Add((card, height, span)); _titles[card] = title; }
    private void Chart(string title, IconChar icon, Func<Task<(string, long)[]>> load, int span)
    { var chart = new DashboardChart(title.Contains("trends", StringComparison.OrdinalIgnoreCase) || title.Contains("activity", StringComparison.OrdinalIgnoreCase) ? 1 : title.Contains("distribution", StringComparison.OrdinalIgnoreCase) ? 2 : 0); Visual(title, icon, chart, 245, span, async () => { var data = await load(); if (!chart.IsDisposed) chart.SetData(data); }); }
    private void Shelf(string title, Func<Task<Book[]>> load, Action open)
    {
        var gallery = new AssociatedBooksGallery { MaximumCardHeight = 220, MaximumCardWidth = 145, DashboardHeading = title, Dock = DockStyle.None };
        gallery.BookRequested += (_, _) => open();
        _content.Controls.Add(gallery); _layout.Add((gallery, 320, 2)); _titles[gallery] = title; _shelves.Add((gallery, load));
    }
    private void QuickActions(List<(string Text, Action Open)> actions)
    {
        var stack = new TableLayoutPanel { ColumnCount = 1, RowCount = actions.Count, Margin = Padding.Empty, Padding = Padding.Empty }; stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var action in actions)
        {
            var icon = action.Text switch
            {
                "Browse Inventory" or "Browse Catalog" => IconChar.BookOpen,
                "Manage Circulation" or "Renew a Loan" => IconChar.SyncAlt,
                "Manage Students" or "Manage Staff Accounts" => IconChar.UserAlt,
                "Manage Authors" => IconChar.Book,
                "Manage Categories" => IconChar.Tags,
                "View Activity Log" => IconChar.List,
                "Library Configuration" => IconChar.Cog,
                "My Borrowings" => IconChar.BookOpen,
                "My Requests & Pickups" => IconChar.Book,
                "My Fines" => IconChar.Coins,
                "Request a Book" => IconChar.Book,
                "View Notifications" => IconChar.Bell,
                _ => IconChar.ArrowRight
            };
            stack.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / actions.Count));
            var button = new CenteredIconButton { Text = action.Text, TextOnly = false, IconChar = icon, IconSize = 16, Height = 40, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty, Cursor = Cursors.Hand, AccessibleName = action.Text };
            button.Click += (_, _) => action.Open(); stack.Controls.Add(button, 0, stack.Controls.Count);
        }
        Visual("Quick Actions", IconChar.Bolt, stack, Math.Max(245, actions.Count * 46 + 64), 1, () => Task.CompletedTask);
    }
    private static string[] Pair(string name, long count) => new[] { name, count.ToString("N0", CultureInfo.InvariantCulture) };
    private static string Day(DateTime date) => date.ToString("MMM dd, yyyy", CultureInfo.InvariantCulture);
    private static string Friendly(string status) => status == "DueToday" ? "Due Today" : status;
    private static async Task<List<T>> All<T>(Func<int, int, Task<IReadOnlyList<T>>> query, Func<T, int> key)
    {
        var all = new List<T>(); var seen = new HashSet<int>();
        for (int p = 1; ; p++)
        {
            var rows = await query(p, 100);
            foreach (var row in rows) { if (!seen.Add(key(row))) throw new InvalidOperationException("Records changed during loading."); all.Add(row); }
            if (rows.Count < 100) return all;
        }
    }
    private void Add(string title, IconChar icon, string[] columns, string action, Action open, Func<Task<string[][]>> load, int span = 1)
    {
        var heading = new Label { Text = title, UseMnemonic = false };
        var card = new ThemedSectionCard(heading, icon);
        var status = new Label { Text = "Loading…", AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        var grid = new ThemedDataGridView { Dock = DockStyle.None, Anchor = AnchorStyles.Top | AnchorStyles.Left, ReadOnlyDisplayMode = true, AutoGenerateColumns = false, Margin = Padding.Empty };
        grid.AllowUserToAddRows = false;
        foreach (string column in columns)
        {
            bool centered = column is "Count" or "Loans" or "Status" or "Type";
            var col = new DataGridViewTextBoxColumn { Name = column, HeaderText = column, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable, MinimumWidth = 60, FillWeight = centered ? 55 : column is "Book Title" or "Title" or "Notice" or "Metric" or "Item" ? 150 : 100 };
            if (centered) { col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter; }
            grid.Columns.Add(col);
        }
        grid.CellPainting += PaintStatus;
        grid.CellToolTipTextNeeded += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex >= 0) e.ToolTipText = Convert.ToString(grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value) ?? ""; };
        var button = new CenteredIconButton { Text = action, TextOnly = false, IconChar = IconChar.ArrowRight, IconSize = 14, Cursor = Cursors.Hand, AccessibleName = action };
        button.Click += (_, _) => open();
        card.AddFields(status, grid, button); _content.Controls.Add(card); _sections.Add(new(card, heading, status, grid, button, load, columns)); _layout.Add((card, 300, span)); _titles[card] = title;
    }
    protected override async void OnLoad(EventArgs e) { base.OnLoad(e); await ReloadAsync(); }
    private async Task ReloadAsync()
    {
        if (_busy || IsDisposed) return; _busy = true;
        _catalog.Clear(); _loanCache = null; _requestCache = null; _fineCache = null; _summaryCache = null;
        foreach (var metric in _metrics) metric.Card.SetValue(null, false);
        _moneyCard?.SetValue(null, false);
        foreach (var visual in _visuals) if (visual.Body is DashboardChart chart) chart.SetMessage("Loading…");
        foreach (var shelf in _shelves) shelf.Gallery.ShowError("Loading…");
        foreach (var section in _sections) { section.Grid.Rows.Clear(); section.Status.Text = "Loading…"; section.Open.Enabled = false; }
        try
        {
            foreach (var metric in _metrics)
            {
                try { var value = await metric.Load(); if (IsDisposed) return; if (_validate != null && !await _validate()) throw new UnauthorizedAccessException(); if (!IsDisposed) metric.Card.SetValue(value, false); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); if (!IsDisposed) metric.Card.SetValue(null, true); }
            }
            if (_moneyCard != null && _moneyLoad != null) { try { var value = await _moneyLoad(); if (IsDisposed) return; if (_validate != null && !await _validate()) throw new UnauthorizedAccessException(); if (!IsDisposed) _moneyCard.SetDisplay("₱" + value.ToString("N2")); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); if (!IsDisposed) _moneyCard.SetValue(null, true); } }
            foreach (var shelf in _shelves)
            {
                try { var books = await shelf.Load(); if (IsDisposed) return; if (_validate != null && !await _validate()) throw new UnauthorizedAccessException(); if (!IsDisposed) shelf.Gallery.SetBooks(books, "No books to display yet."); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); if (IsDisposed) return; shelf.Gallery.ShowError("Unavailable — reopen Home to retry."); }
            }
            foreach (var visual in _visuals)
            {
                try { if (IsDisposed) return; if (_validate != null && !await _validate()) throw new UnauthorizedAccessException(); await visual.Load(); if (IsDisposed) return; if (_validate != null && !await _validate()) throw new UnauthorizedAccessException(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); if (IsDisposed) return; if (visual.Body is DashboardChart chart) chart.SetMessage("Unavailable — reopen Home to retry."); if (visual.Body is AssociatedBooksGallery gallery) gallery.ShowError("Unavailable — reopen Home to retry."); }
            }
            foreach (var section in _sections)
            {
                if (IsDisposed) return;
                try
                {
                    var rows = await section.Load();
                    if (_validate != null && !await _validate()) throw new UnauthorizedAccessException();
                    if (IsDisposed) return;
                    foreach (var row in rows) { int index = section.Grid.Rows.Add(row.Cast<object>().ToArray()); for (int j = 0; j < row.Length; j++) section.Grid.Rows[index].Cells[j].ToolTipText = row[j]; }
                    section.Grid.ClearRowSelection(); section.Status.Text = rows.Length == 0 ? "No records to display." : "Current Records"; section.Open.Enabled = true; Arrange();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex.GetType().Name);
                    if (IsDisposed) return; section.Grid.Rows.Clear(); section.Status.Text = "Unavailable — reopen Home to retry.";
                }
            }
        }
        finally { _busy = false; }
    }
    private int RequiredHeight(Control card, int baseline)
    {
        var section = _sections.FirstOrDefault(x => ReferenceEquals(x.Card, card));
        if (card is AssociatedBooksGallery gallery)
            return gallery.DashboardVisibleRows == 2 ? 540 : 300;
        if (section == null) return baseline;
        return Math.Max(baseline, 150 + section.Grid.ColumnHeadersHeight + section.Grid.Rows.Cast<DataGridViewRow>().Sum(r => r.Height));
    }
    private static void PaintStatus(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (sender is not DataGridView grid || e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].Name != "Status") return;
        string status = Convert.ToString(e.Value) ?? "";
        bool good = status is "Returned" or "Read" or "Approved" or "Picked Up" or "Settled";
        bool ready = status == "Ready", bad = status is "Overdue" or "Rejected" or "Cancelled" or "Expired";
        var c = Theme.Colors; var color = good ? c.PillGoodText : ready || status == "Borrowed" ? c.Accent : bad ? c.Danger : Theme.Mode == ThemeMode.Dark ? Color.FromArgb(251, 191, 100) : Color.FromArgb(154, 77, 0);
        e.PaintBackground(e.CellBounds, false); var g = e.Graphics; if (g == null) return;
        int x = e.CellBounds.Left + e.CellBounds.Width / 2, y = e.CellBounds.Top + e.CellBounds.Height / 2;
        var old = g.SmoothingMode; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 2f);
        if (ready) g.DrawRectangle(pen, x - 8, y - 8, 16, 16); else g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
        if (good || ready) g.DrawLines(pen, new[] { new Point(x - 5, y), new Point(x - 1, y + 4), new Point(x + 5, y - 4) });
        else if (bad) { g.DrawLine(pen, x, y - 5, x, y + 1); g.DrawLine(pen, x, y + 4, x, y + 5); }
        else g.DrawLines(pen, new[] { new Point(x, y - 5), new Point(x, y), new Point(x + 4, y + 2) });
        g.SmoothingMode = old; e.Handled = true;
    }
    private void Arrange()
    {
        if (_arranging || IsDisposed) return; _arranging = true;
        try
        {
            for (int pass = 0; pass < 3; pass++)
            {
                int width = Math.Max(1, _content.ClientSize.Width), gap = 12, pad = 16, y = 0;
                var metrics = _metrics.Select(x => x.Card).ToList(); if (_moneyCard != null) metrics.Add(_moneyCard);
                int capacity = Math.Max(1, (width + gap) / (180 + gap));
                int metricRows = Math.Max(1, (metrics.Count + capacity - 1) / capacity);
                int perRow = Math.Max(1, (metrics.Count + metricRows - 1) / metricRows);
                for (int i = 0; i < metrics.Count; i += perRow) { int count = Math.Min(perRow, metrics.Count - i), usable = Math.Max(1, width - gap * (count - 1)); for (int j = 0; j < count; j++) metrics[i + j].SetBounds(j * gap + j * usable / count, y, Math.Max(1, (j + 1) * usable / count - j * usable / count), 80); y += 80 + gap; }
                int cols = width >= 1050 ? 3 : width >= 650 ? 2 : 1;
                foreach (var shelf in _shelves)
                {
                    bool arrivals = _titles[shelf.Gallery] == "New Arrivals";
                    shelf.Gallery.DashboardVisibleRows = arrivals && _scroll.ClientSize.Height >= 650 ? 2 : 1;
                }
                int usableWidth = Math.Max(1, width - gap * (cols - 1));
                var items = _layout.ToList();
                if (cols == 2 && items.Any(t => _titles[t.Card] == "My Requests & Pickups"))
                {
                    // Compact student layout pairs short utility cards and gives shelves the full width.
                    string[] compactOrder = { "Upcoming Returns", "My Requests & Pickups", "Quick Actions", "Recent Notifications", "Discover Available Books", "New Arrivals", "My Borrowing Activity", "Explore Categories", "Discover LiteraHub" };
                    items = items.OrderBy(t => Array.FindIndex(compactOrder, title => _titles[t.Card].StartsWith(title, StringComparison.Ordinal)) is int rank && rank >= 0 ? rank : compactOrder.Length).ToList();
                    items = items.Select(t => _titles[t.Card] == "My Requests & Pickups" ? (Card: t.Card, Height: t.Height, Span: 1) : _titles[t.Card].StartsWith("My Borrowing Activity", StringComparison.Ordinal) ? (Card: t.Card, Height: t.Height, Span: 2) : t).ToList();
                }
                else if (cols == 2)
                {
                    string[] compactOrder = { "Alerts & Attention", "Quick Actions", "Recent Transactions", "Physical Inventory", "Top Borrowed Books", "Borrowing Trends", "Category Distribution", "Discover LiteraHub" };
                    items = items.OrderBy(t => Array.FindIndex(compactOrder, title => _titles[t.Card].StartsWith(title, StringComparison.Ordinal)) is int rank && rank >= 0 ? rank : compactOrder.Length).ToList();
                }
                if (cols == 3 && !items.Any(t => _titles[t.Card] == "My Requests & Pickups") && items.Any(t => _titles[t.Card].StartsWith("Category Distribution", StringComparison.Ordinal)))
                    items = items.Select(t => _titles[t.Card].StartsWith("Borrowing Trends", StringComparison.Ordinal) ? (Card: t.Card, Height: t.Height, Span: 1) : t).ToList();
                int Span((Control Card, int Height, int Span) item) => Math.Min(cols, item.Span);
                for (int i = 0; i < items.Count;)
                {
                    int start = i, used = 0, height = 0;
                    while (i < items.Count) { int span = Span(items[i]); if (used + span > cols) break; used += span; height = Math.Max(height, RequiredHeight(items[i].Card, items[i].Height)); i++; }
                    if (start == 0 && cols == 2 && i - start == 2 && _titles[items[start].Card] == "Upcoming Returns")
                        height = Math.Max(height, _scroll.ClientSize.Height - y);
                    int col = 0; for (int j = start; j < i; j++)
                    {
                        var item = items[j]; int span = Span(item) + (j == i - 1 && _titles[item.Card] != "Discover LiteraHub" ? cols - used : 0); int x = col * gap + col * usableWidth / cols; int right = (col + span - 1) * gap + (col + span) * usableWidth / cols;
                        int cardHeight = height;
                        item.Card.SetBounds(x, y, Math.Max(1, right - x), cardHeight); col += span;
                    }
                    y += height + gap;
                }
                _content.Height = Math.Max(1, y - gap);
                foreach (var section in _sections) { int w = Math.Max(1, section.Card.Width - 2 * pad), top = section.Card.ArrangeHeading(section.Card.Width, pad); section.Grid.Dock = DockStyle.None; section.Status.SetBounds(pad, top, w, 24); section.Grid.SetBounds(pad, top + 28, w, Math.Max(1, section.Card.Height - top - 28 - 48 - pad)); section.Open.SetBounds(pad, section.Card.Height - pad - 40, w, 40); }
                foreach (var visual in _visuals) { int top = visual.Card.ArrangeHeading(visual.Card.Width, pad); visual.Body.SetBounds(pad, top, Math.Max(1, visual.Card.Width - pad * 2), Math.Max(1, visual.Card.Height - top - pad)); }
                _scroll.RefreshMetrics(); if (_content.ClientSize.Width == width) break;
            }
        }
        finally { _arranging = false; }
    }
    protected override void ApplyTheme()
    {
        base.ApplyTheme(); var c = Theme.Colors; _root.BackColor = _content.BackColor = c.Background;
        _date.Font = Theme.Caption; _date.ForeColor = c.TextMuted; _heading.Font = Theme.Title; _heading.ForeColor = c.Text; _message.Font = Theme.Caption; _message.ForeColor = c.TextMuted;
        foreach (var visual in _visuals) { if (visual.Body is DashboardChart chart) chart.Invalidate(); if (visual.Body is TableLayoutPanel stack) foreach (Control c2 in stack.Controls) if (c2 is Button button) { button.Font = Theme.BodyStrong; SemanticActionStyle.Apply(button, button == stack.Controls[0] ? SemanticAction.Accent : SemanticAction.Neutral); } }
        foreach (var s in _sections) { s.Status.BackColor = c.Surface; s.Status.ForeColor = c.TextMuted; s.Status.Font = Theme.Caption; s.Open.Font = Theme.BodyStrong; SemanticActionStyle.Apply(s.Open, SemanticAction.Accent); s.Grid.ApplyTheme(); }
    }
}

// Small theme-aware chart. Uses actual counts, including zero months.
internal sealed class DashboardChart : Control
{
    private (string Label, long Count)[] _data = Array.Empty<(string, long)>();
    private string _message = "Loading…";
    private readonly int _mode;
    public DashboardChart(int mode) { _mode = mode; DoubleBuffered = true; ResizeRedraw = true; }
    public void SetData((string, long)[] data) { _data = data; _message = "No records to display."; Invalidate(); }
    public void SetMessage(string text) { _data = Array.Empty<(string, long)>(); _message = text; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); var c = Theme.Colors; e.Graphics.Clear(c.Surface);
        if (_data.Length == 0) { TextRenderer.DrawText(e.Graphics, _message, Theme.Body, ClientRectangle, c.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); return; }
        if (_mode == 1 && Width >= 220 && Height >= 100) { PaintTrend(e); return; }
        if (_mode == 2 && Width >= 270 && Height >= 110 && _data.Sum(x => x.Count) > 0) { PaintDonut(e); return; }
        int labelWidth = Math.Min(135, Math.Max(70, Width / 3)), countWidth = 45, barWidth = Math.Max(1, Width - labelWidth - countWidth - 12), rowHeight = Math.Max(1, Height / _data.Length); long max = Math.Max(1, _data.Max(x => x.Count));
        using var track = new SolidBrush(c.SurfaceAlt); using var bar = new SolidBrush(c.Accent);
        for (int i = 0; i < _data.Length; i++) { var item = _data[i]; int y = i * rowHeight; int h = Math.Max(1, Math.Min(12, rowHeight - 4)); int top = y + (rowHeight - h) / 2; TextRenderer.DrawText(e.Graphics, item.Label, Theme.Caption, new Rectangle(0, y, labelWidth - 4, rowHeight), c.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix); e.Graphics.FillRectangle(track, labelWidth, top, barWidth, h); if (item.Count > 0) e.Graphics.FillRectangle(bar, labelWidth, top, Math.Max(1, (int)(barWidth * (double)item.Count / max)), h); TextRenderer.DrawText(e.Graphics, item.Count.ToString("N0"), Theme.Caption, new Rectangle(labelWidth + barWidth + 4, y, countWidth, rowHeight), c.Text, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine); }
    }
    private void PaintTrend(PaintEventArgs e)
    {
        var c = Theme.Colors; var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int left = 42, right = Math.Max(left + 1, Width - 22), top = 12, bottom = Math.Max(top + 1, Height - 30); long max = Math.Max(4, ((Math.Max(1, _data.Max(x => x.Count)) + 3) / 4) * 4);
        using var grid = new Pen(c.Border); using var pen = new Pen(c.Accent, 2.5f); using var shade = new SolidBrush(Color.FromArgb(44, c.Accent)); using var dot = new SolidBrush(c.Accent);
        for (int i = 0; i <= 4; i++) { int y = bottom - (bottom - top) * i / 4; g.DrawLine(grid, left, y, right, y); TextRenderer.DrawText(g, (max * i / 4).ToString("N0"), Theme.Caption, new Rectangle(0, y - 9, left - 4, 18), c.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine); }
        var points = _data.Select((x, i) => new PointF(left + (right - left) * (float)i / Math.Max(1, _data.Length - 1), bottom - (bottom - top) * (float)((double)x.Count / max))).ToArray();
        if (points.Length > 1) { var area = points.Concat(new[] { new PointF(points[^1].X, bottom), new PointF(points[0].X, bottom) }).ToArray(); g.FillPolygon(shade, area); g.DrawLines(pen, points); }
        for (int i = 0; i < points.Length; i++) { var point = points[i]; g.FillEllipse(dot, point.X - 3, point.Y - 3, 6, 6); int w = Math.Max(30, (right - left) / Math.Max(1, _data.Length - 1)); TextRenderer.DrawText(g, _data[i].Label, Theme.Caption, new Rectangle((int)point.X - w / 2, bottom + 5, w, 20), c.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis); }
    }
    private void PaintDonut(PaintEventArgs e)
    {
        var c = Theme.Colors; var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        long total = _data.Sum(x => x.Count);
        const int padding = 4, gap = 12, swatch = 10;
        int leftWidth = Width * 48 / 100;
        int size = Math.Max(1, Math.Min(Height - 8, leftWidth - padding * 2));
        var bounds = new Rectangle((leftWidth - size) / 2, (Height - size) / 2, size, size);
        float start = -90;
        Color[] palette = { c.Accent, c.PillGoodText, Color.FromArgb(218, 163, 74), c.TextMuted, Color.FromArgb(147, 124, 205), c.Danger, Color.FromArgb(95, 167, 174) };
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        int legendX = leftWidth + gap;
        int legendRight = Width - padding;
        int percentWidth = _data.Max(x => TextRenderer.MeasureText(g, ((double)x.Count / total).ToString("P0"), Theme.Caption).Width) + 4;
        int nameX = legendX + swatch + 6;
        int percentX = legendRight - percentWidth;
        int row = Math.Max(1, Height / _data.Length);
        int legendTop = (Height - row * _data.Length) / 2;
        for (int i = 0; i < _data.Length; i++)
        {
            float sweep = (float)(360d * _data[i].Count / total);
            using var brush = new SolidBrush(palette[i % palette.Length]);
            if (sweep > 0) g.FillPie(brush, bounds, start, sweep);
            start += sweep;
            int y = legendTop + i * row;
            int marker = Math.Min(swatch, row);
            g.FillRectangle(brush, legendX, y + (row - marker) / 2, marker, marker);
            TextRenderer.DrawText(g, _data[i].Label, Theme.Caption,
                new Rectangle(nameX, y, Math.Max(1, percentX - nameX - 4), row), c.Text,
                flags | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, ((double)_data[i].Count / total).ToString("P0"), Theme.Caption,
                new Rectangle(percentX, y, percentWidth, row), c.Text,
                flags | TextFormatFlags.Right);
        }
        int inset = size / 4; using var hole = new SolidBrush(c.Surface); g.FillEllipse(hole, Rectangle.Inflate(bounds, -inset, -inset)); TextRenderer.DrawText(g, total.ToString("N0"), Theme.BodyStrong, Rectangle.Inflate(bounds, -inset, -inset), c.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

}
