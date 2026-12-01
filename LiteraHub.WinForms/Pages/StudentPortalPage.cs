using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using FontAwesome.Sharp;
using LiteraHub.Core.Models;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class StudentPortalPage : ThemedUserControl
{
    private sealed record Row(int Id, string Title, string Reference, string Status, DateTime Date, object Source);

    private readonly string _area;
    private int? _notificationRecordId;
    private readonly StudentPortalInfo _info;
    private readonly StudentPortalRepository _portal;
    private readonly CirculationRepository _circulation;
    private readonly Func<string, Task> _navigate;

    private readonly TableLayoutPanel _list = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(16) };
    private readonly Label _heading = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly CenteredIconButton _allRead = new() { Text = "Mark All Read", TextOnly = true, Cursor = Cursors.Hand, Size = new Size(160, 48), Anchor = AnchorStyles.Top | AnchorStyles.Right };
    private readonly ModuleSummaryCardStrip _summary = new();
    private readonly ThemedSearchBox _search = new() { Dock = DockStyle.Fill, Placeholder = "Search title, reference or status..." };
    private readonly ThemedStudentsFilterSort _filter = new(false, true);
    private readonly CatalogSortButton _sort = new();
    private readonly CatalogFilterChips _chips = new();
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly Label _count = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly Label _pageLabel = new() { Size = new Size(64, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _rowsLabel = new() { Text = "Rows:", Size = new Size(44, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly ThemedFilterDropdown _size = new(new[] { "10", "25", "50", "100" }) { Size = new Size(68, 32) };
    private readonly CenteredIconButton _prev = NavButton("‹", 36), _next = NavButton("›", 36);
    private readonly CenteredIconButton _reload = IconButton(IconChar.RotateRight, "Refresh");
    private readonly ThemedDataGridView _grid = new() { Dock = DockStyle.Fill, ReadOnlyDisplayMode = true };
    private readonly AssociatedBooksGallery _gallery = new() { StudentCatalogMode = true };
    private readonly CatalogEmptyState _empty = new();
    private readonly Panel _results = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };

    private readonly List<Row> _rows = new();
    private LoanEditorPage? _detail;
    private bool _loaded;
    private bool _busy;
    private int _page = 1;
    private int _sortIndex;
    private long[]? _homeValues;
    private string _homeMessage = string.Empty;

    public event EventHandler? NotificationsChanged;
    public bool IsBusy => _busy;

    private int PageSize => new[] { 10, 25, 50, 100 }[Math.Clamp(_size.SelectedIndex, 0, 3)];

    private static CenteredIconButton NavButton(string text, int width) => new() { Text = text, TextOnly = true, Size = new Size(width, 32), Cursor = Cursors.Hand };

    private static CenteredIconButton IconButton(IconChar icon, string accessibleName) => new()
    {
        Text = string.Empty,
        TextOnly = false,
        IconChar = icon,
        IconSize = 16,
        Size = new Size(48, 32),
        Cursor = Cursors.Hand,
        AccessibleName = accessibleName
    };

    private static string Stamp(DateTime? value) => value.HasValue ? value.Value.ToString("MMM dd, yyyy HH:mm", CultureInfo.InvariantCulture) + " UTC" : "—";
    private static string Day(DateTime? value) => value?.ToString("MMM dd, yyyy", CultureInfo.InvariantCulture) ?? "—";
    private static string Money(decimal value) => "₱" + value.ToString("N2", CultureInfo.InvariantCulture);
    private static string Friendly(string value) => value switch { "DueToday" => "Due Today", "PickedUp" => "Picked Up", _ => value };
    private static string Notice(string value) => string.Concat(value.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + c : c.ToString()));

    private string[] Statuses => _area switch
    {
        "browse" => new[] { "All", "Available", "Unavailable" },
        "loans" => new[] { "All", "Borrowed", "Due Today", "Overdue", "Returned" },
        "requests" => new[] { "All", "Pending", "Ready", "Picked Up", "Rejected", "Cancelled", "Expired" },
        "renewals" => new[] { "All", "Pending", "Approved", "Rejected", "Cancelled" },
        "fines" => new[] { "All", "Outstanding", "Settled" },
        _ => new[] { "All", "Unread", "Read" }
    };

    public StudentPortalPage(string area, StudentPortalInfo info, StudentPortalRepository portal, CirculationRepository circulation, Func<string, Task> navigate, int? notificationRecordId = null)
    {
        _area = area;
        _notificationRecordId = notificationRecordId;
        _info = info;
        _portal = portal;
        _circulation = circulation;
        _navigate = navigate;
        _heading.Text = area switch
        {
            "browse" => "Browse Books",
            "loans" => "My Borrowings",
            "requests" => "My Requests",
            "renewals" => "Renewals",
            "fines" => "My Fines",
            "notices" => "Notifications",
            _ => "Home"
        };

        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 60, ModuleSummaryCardStrip.PreferredRowHeight, 56, 36, 0, 60 })
            _list.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, h));

        _list.Controls.Add(BuildHeader(), 0, 0);
        _list.Controls.Add(_summary, 0, 1);

        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
        _list.Controls.Add(toolbar, 0, 2);
        _list.Controls.Add(_status, 0, 3);

        _results.Controls.Add(area == "browse" ? (Control)_gallery : _grid);
        _results.Controls.Add(_empty);
        _empty.Visible = false;
        _list.Controls.Add(_results, 0, 4);
        _list.Controls.Add(BuildFooter(), 0, 5);
        Controls.Add(_list);

        _reload.Dock = DockStyle.Fill;
        _reload.Margin = new Padding(0, 4, 0, 4);
        _search.Margin = new Padding(0, 4, 8, 4);
        CatalogToolbarChrome.Install(_list, toolbar, _status, _search, _filter, _reload, _sort, _chips, false, true);
        toolbar.ColumnStyles[3].Width = 56;
        _filter.ConfigureStatuses(Statuses);
        _sort.Configure(new[] { "Newest First", "Oldest First", "Title A–Z", "Title Z–A" }, () => _sortIndex, index => { _sortIndex = index; Changed(); });

        if (area == "home")
        {
            _summary.Add("Active Loans", IconChar.BookOpen, () => Go("loans"));
            _summary.Add("Due / Overdue", IconChar.Clock, () => Go("loans"));
            _summary.Add("Pending Requests", IconChar.Book, () => Go("requests"));
            _summary.Add("Ready Pickups", IconChar.CheckCircle, () => Go("requests"));
        }
        else
        {
            _summary.Add("Total Records", IconChar.Book, () => _filter.SetStatusIndex(0));
            _summary.Add(Statuses[1], IconChar.Clock, () => _filter.SetStatusIndex(1));
            _summary.Add(Statuses[2], IconChar.CheckCircle, () => _filter.SetStatusIndex(2));
        }

        AddFlexibleColumn("Title", area is "home" or "notices" ? "Notification" : "Book Title", 42, 150);
        AddFlexibleColumn("Reference", "Reference", 25, 110);
        AddFlexibleColumn("Date", "Date", 18, 90, "MMM dd, yyyy");
        AddFixedColumn("Status", "Status", 88);
        AddFixedColumn("Actions", string.Empty, 55);

        _search.TextChanged += (_, _) => Changed();
        _filter.SelectionChanged += (_, _) => Changed();
        _size.SelectedIndexChanged += (_, _) => Changed();
        _prev.Click += (_, _) => { if (_page > 1) { _page--; Render(); } };
        _next.Click += (_, _) => { _page++; Render(); };
        _reload.Click += async (_, _) => await ReloadAsync();
        _allRead.Click += async (_, _) => await MarkAllAsync();
        _empty.ActionRequested += async (_, _) =>
        {
            if (!_loaded) await ReloadAsync();
            else if (_search.Text.Length > 0) _search.Text = string.Empty;
            else ClearAllRecordFilters();
        };

        _grid.CellPainting += PaintGridCell;
        _grid.CellToolTipTextNeeded += ProvideToolTip;
        _grid.CellMouseUp += async (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (_grid.Columns[e.ColumnIndex].Name != "Actions") return;
            if (_grid.Rows[e.RowIndex].DataBoundItem is Row row)
                await OpenAsync(row);
        };
        _grid.DataBindingComplete += (_, _) =>
        {
            _grid.ClearRowSelection();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.DataBoundItem is Row item)
                {
                    row.Cells["Actions"].ToolTipText = "View Details";
                    row.Cells["Status"].ToolTipText = item.Status;
                }
            }
        };

        _gallery.BookActionRequested += async (_, id) =>
        {
            var row = _rows.FirstOrDefault(x => x.Id == id);
            if (row is not null) await OpenAsync(row);
        };

        ApplyTheme();
    }

    private Control BuildHeader()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.Controls.Add(_heading, 0, 0);
        panel.Controls.Add(_allRead, 1, 0);
        _allRead.Visible = _area == "notices";
        return panel;
    }

    private Control BuildFooter()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 12, 0, 0) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));

        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _count.Margin = Padding.Empty;
        _count.Padding = Padding.Empty;
        _count.TextAlign = ContentAlignment.MiddleLeft;
        panel.Controls.Add(_count, 0, 0);

        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
        foreach (Control control in new Control[] { _next, _pageLabel, _prev, _size, _rowsLabel })
        {
            control.Margin = new Padding(4, 8, 0, 0);
            right.Controls.Add(control);
        }
        panel.Controls.Add(right, 1, 0);
        return panel;
    }

    private void AddFlexibleColumn(string name, string title, float weight, int minimumWidth, string? format = null)
    {
        var column = new DataGridViewTextBoxColumn
        {
            Name = name,
            DataPropertyName = name,
            HeaderText = title,
            FillWeight = weight,
            MinimumWidth = minimumWidth,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        if (format is not null)
            column.DefaultCellStyle.Format = format;
        _grid.Columns.Add(column);
    }

    private void AddFixedColumn(string name, string title, int width)
    {
        var column = new DataGridViewTextBoxColumn
        {
            Name = name,
            DataPropertyName = name,
            HeaderText = title,
            Width = width,
            MinimumWidth = width,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        column.HeaderCell.Style.Alignment = column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        column.HeaderCell.Style.Padding = column.DefaultCellStyle.Padding = Padding.Empty;
        _grid.Columns.Add(column);
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        await ReloadAsync();
    }

    private static async Task<List<T>> All<T>(Func<int, int, Task<IReadOnlyList<T>>> read, Func<T, int> key)
    {
        var list = new List<T>();
        var seen = new HashSet<int>();
        for (int page = 1; ; page++)
        {
            var rows = await read(page, 100);
            foreach (var row in rows)
            {
                if (!seen.Add(key(row)))
                    throw new InvalidOperationException("Records changed while loading. Refresh and retry.");
                list.Add(row);
            }
            if (rows.Count < 100)
                return list;
        }
    }

    private async Task<List<LoanRow>> Loans()
    {
        var list = new List<LoanRow>();
        var seen = new HashSet<int>();
        for (int page = 1; ; page++)
        {
            var result = await _circulation.SearchOwnLoansAsync(new LoanQuery(Page: page, PageSize: 100));
            foreach (var row in result.Rows)
            {
                if (!seen.Add(row.BorrowId))
                    throw new InvalidOperationException("Borrowings changed during loading. Refresh and retry.");
                list.Add(row);
            }
            if (result.Page * result.PageSize >= result.TotalMatches)
                return list;
        }
    }

    private async void Go(string key)
    {
        if (!_busy)
            await _navigate(key);
    }

    private async Task ReloadAsync()
    {
        if (_busy || IsDisposed) return;
        _busy = true;
        _loaded = false;
        _summary.SetLoading();
        _status.Text = "Loading records…";
        _count.Text = "Showing 0–0 of 0";
        _empty.Visible = false;
        _results.Enabled = false;
        _reload.Enabled = false;
        _allRead.Enabled = false;
        try
        {
            switch (_area)
            {
                case "browse":
                    _rows.Clear();
                    _rows.AddRange((await _portal.GetBooksAsync()).Select(book => new Row(book.BookId, book.Title, book.Isbn, book.LendableCopies > 0 ? "Available" : "Unavailable", book.CreatedAt, book)));
                    break;
                case "loans":
                    _rows.Clear();
                    _rows.AddRange((await Loans()).Select(loan => new Row(loan.BorrowId, loan.Title, loan.CopyNumber, Friendly(loan.Status), loan.DueDate, loan)));
                    break;
                case "requests":
                    _rows.Clear();
                    _rows.AddRange((await All<BookRequestRow>(_circulation.GetRequestsAsync, x => x.RequestId)).Select(request => new Row(request.RequestId, request.Title, "#" + request.RequestId, Friendly(request.Status), request.SubmittedAt, request)));
                    break;
                case "renewals":
                    _rows.Clear();
                    _rows.AddRange((await All<RenewalRow>(_circulation.GetRenewalsAsync, x => x.RenewalId)).Select(renewal => new Row(renewal.RenewalId, renewal.Title, "Loan #" + renewal.BorrowId, Friendly(renewal.Status), renewal.SubmittedAt, renewal)));
                    break;
                case "fines":
                    _rows.Clear();
                    _rows.AddRange((await All<FineRow>((page, size) => _circulation.GetFinesAsync(null, page, size), x => x.FineId)).Select(fine => new Row(fine.FineId, fine.Title, Money(fine.Balance), fine.Balance > 0 ? "Outstanding" : "Settled", fine.AssessedAt, fine)));
                    break;
                default:
                    if (_area == "home")
                    {
                        var loans = await _circulation.SearchOwnLoansAsync(new LoanQuery(PageSize: 1));
                        var requests = await All<BookRequestRow>(_circulation.GetRequestsAsync, x => x.RequestId);
                        var fines = await All<FineRow>((page, size) => _circulation.GetFinesAsync(null, page, size), x => x.FineId);
                        _homeValues = new[] { loans.Summary.Active, loans.Summary.DueToday + loans.Summary.Overdue, (long)requests.Count(x => x.Status == "Pending"), (long)requests.Count(x => x.Status == "Ready") };
                        _homeMessage = $"Welcome, {_info.FullName} · Outstanding fines: {Money(fines.Sum(x => x.Balance))}";
                    }
                    _rows.Clear();
                    _rows.AddRange((await All<StudentNotificationRow>(_circulation.GetNotificationsAsync, x => x.NotificationId)).Select(notification => new Row(notification.NotificationId, Notice(notification.Kind), "#" + notification.EntityId, notification.ReadAt.HasValue ? "Read" : "Unread", notification.CreatedAt, notification)));
                    break;
            }

            if (await _portal.GetOwnAsync() is null)
                throw new UnauthorizedAccessException("Student session ended.");

            _loaded = true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            if (!IsDisposed)
            {
                _rows.Clear();
                _grid.DataSource = null;
                _gallery.SetBooks(Array.Empty<Book>());
                _summary.SetUnavailable();
                _status.Text = "Unable to load records. Refresh to retry.";
                _count.Text = "Records unavailable";
                _empty.Configure(CatalogEmptyKind.LoadFailed, false, "record", "records");
                _empty.Visible = true;
                _empty.BringToFront();
            }
        }
        finally
        {
            _busy = false;
            if (!IsDisposed)
            {
                _results.Enabled = true;
                _reload.Enabled = true;
                _allRead.Enabled = _loaded && _rows.Count > 0;
                if (_loaded) Render();
            }
        }
    }

    private void ClearNotificationRecordFilter()
    {
        _notificationRecordId = null;
        Changed();
    }

    private void ClearAllRecordFilters()
    {
        _notificationRecordId = null;
        _filter.ClearFilters();
    }

    private void Changed()
    {
        _page = 1;
        if (_loaded && !_busy) Render();
    }

    private void Render()
    {
        if (!_loaded || IsDisposed) return;

        string query = _search.Text.Trim();
        string status = Statuses[_filter.StatusIndex];
        var filtered = _rows.Where(row => (!_notificationRecordId.HasValue || row.Id == _notificationRecordId.Value) && (status == "All" || row.Status == status) && Matches(row, query)).ToList();
        var sorted = (_sortIndex switch
        {
            1 => filtered.OrderBy(x => x.Date).ThenBy(x => x.Id),
            2 => filtered.OrderBy(x => x.Title).ThenBy(x => x.Id),
            3 => filtered.OrderByDescending(x => x.Title).ThenBy(x => x.Id),
            _ => filtered.OrderByDescending(x => x.Date).ThenByDescending(x => x.Id)
        }).ToList();

        int total = sorted.Count;
        int pages = Math.Max(1, (total + PageSize - 1) / PageSize);
        _page = Math.Clamp(_page, 1, pages);
        var visible = sorted.Skip((_page - 1) * PageSize).Take(PageSize).ToList();

        if (_area == "browse") _gallery.SetBooks(visible.Select(x => (Book)x.Source), "No matching books.");
        else _grid.DataSource = visible;

        if (_area == "home") _summary.SetValues(_homeValues ?? new long[4]);
        else
        {
            _summary.SetValues(_rows.Count, _rows.Count(x => x.Status == Statuses[1]), _rows.Count(x => x.Status == Statuses[2]));
            _summary.SetSelected(_filter.StatusIndex <= 2 ? _filter.StatusIndex : -1);
        }

        _status.Text = _area == "home" ? _homeMessage : $"{total} of {_rows.Count} records match.";
        _count.Text = $"Showing {(total == 0 ? 0 : (_page - 1) * PageSize + 1)}–{Math.Min(total, _page * PageSize)} of {total}";
        _pageLabel.Text = $"{_page} / {pages}";
        _prev.Enabled = _page > 1;
        _next.Enabled = _page < pages;

        var chips = new List<(string Text, Action Remove)>();
        if (status != "All") chips.Add(("Status: " + status, _filter.ClearFilters));
        if (_notificationRecordId is int id) chips.Add(($"Notification record: #{id}", ClearNotificationRecordFilter));
        CatalogToolbarChrome.ShowChips(_list, _chips, chips, ClearAllRecordFilters);

        _empty.Visible = total == 0;
        if (total == 0)
        {
            _empty.Configure(_rows.Count == 0 ? CatalogEmptyKind.NoRecords : query.Length > 0 ? CatalogEmptyKind.NoSearchResults : CatalogEmptyKind.NoFilterResults, false, "record", "records");
            _empty.BringToFront();
        }
    }

    private bool Matches(Row row, string query)
    {
        if (query.Length == 0) return true;
        return new[] { row.Title, row.Reference, row.Status, row.Id.ToString(), row.Source is Book book ? book.Authors + " " + string.Join(" ", book.CategoryNames) + " " + book.StatusName : string.Empty }
            .Any(text => text.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private async Task MarkAllAsync()
    {
        if (_busy || !_loaded) return;
        _busy = true;
        _allRead.Enabled = false;
        try
        {
            await _circulation.MarkAllNotificationsReadAsync();
            NotificationsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Error(ex);
        }
        finally
        {
            _busy = false;
            if (!IsDisposed) await ReloadAsync();
        }
    }

    private async Task OpenAsync(Row row)
    {
        if (_busy || _detail is not null || !_loaded) return;
        _busy = true;
        LoanEditorPage? page = null;
        try
        {
            if (await _portal.GetOwnAsync() is null)
                throw new UnauthorizedAccessException("Student session ended.");
            if (IsDisposed) return;

            page = new LoanEditorPage(row.Source switch
            {
                Book => "Book Details",
                LoanRow => "Borrowing Details",
                BookRequestRow => "Request Details",
                RenewalRow => "Renewal Details",
                FineRow => "Fine Details",
                _ => "Notification Details"
            }, row.Title);

            switch (row.Source)
            {
                case Book book:
                    page.AddCard("Book Information", IconChar.Book, new[]
                    {
                        ("Title", book.Title),
                        ("ISBN", book.Isbn),
                        ("Authors", book.Authors),
                        ("Categories", string.Join(", ", book.CategoryNames)),
                        ("Description Remarks", book.Description ?? "—")
                    });
                    page.AddCard("Availability", IconChar.BookOpen, new[]
                    {
                        ("Condition", book.StatusName),
                        ("Standard Copies Available", book.LendableCopies.ToString()),
                        ("Conditional Copies", book.ConditionalLendableCopies.ToString()),
                        ("Request Process", "Staff approval and pickup required")
                    });
                    page.AddCard("Inventory", IconChar.Boxes, new[]
                    {
                        ("Total Copies", book.TotalCopies.ToString()),
                        ("Available Copies", book.AvailableCopies.ToString()),
                        ("Unassessed Copies", book.UnassessedCopies.ToString()),
                        ("Verified Copies", Math.Max(0, book.TotalCopies - book.ProvisionalCopies).ToString())
                    });
                    page.SetAction("Request Book", async () =>
                    {
                        if (!ThemedMessageDialog.Confirm(FindForm(), "Request Book", "Submit a title-level request? This does not issue a loan.", false, "Request Book")) return;
                        await _circulation.SubmitRequestAsync(book.BookId);
                        Complete("Book request submitted.");
                    });
                    break;
                case LoanRow loan:
                    page.AddCard("Borrowing Information", IconChar.Book, new[]
                    {
                        ("Title", loan.Title),
                        ("ISBN", loan.Isbn),
                        ("Copy ID", loan.CopyNumber),
                        ("Status", Friendly(loan.Status))
                    });
                    page.AddCard("Schedule", IconChar.Clock, new[]
                    {
                        ("Borrowed", Day(loan.BorrowDate)),
                        ("Due", Day(loan.DueDate)),
                        ("Returned", Day(loan.ReturnDate)),
                        ("Issue Condition", loan.IssueCondition ?? "—"),
                        ("Return Condition", loan.ReturnCondition ?? "—")
                    });
                    page.AddCard("Condition & Remarks", IconChar.BookOpen, new[]
                    {
                        ("Issue Defects", loan.IssueDefectNotes ?? "—"),
                        ("Return Defects", loan.ReturnDefectNotes ?? "—"),
                        ("Remarks", loan.Remarks ?? "—"),
                        ("Return Remarks", loan.ReturnRemarks ?? "—")
                    });
                    if (loan.Status is "Borrowed" or "DueToday")
                        page.SetAction("Submit Renewal", async () =>
                        {
                            if (!ThemedMessageDialog.Confirm(FindForm(), "Request Renewal", "Submit a renewal request for staff review?", false, "Submit Renewal")) return;
                            await _circulation.SubmitRenewalAsync(loan.BorrowId);
                            Complete("Renewal request submitted.");
                        });
                    break;
                case BookRequestRow request:
                    page.AddCard("Request Information", IconChar.Book, new[]
                    {
                        ("Request ID", request.RequestId.ToString()),
                        ("Title", request.Title),
                        ("Status", Friendly(request.Status)),
                        ("Copy ID", request.CopyId is int copyId ? $"CPY-{copyId:D8}" : "—")
                    });
                    page.AddCard("Schedule", IconChar.Clock, new[]
                    {
                        ("Submitted", Stamp(request.SubmittedAt)),
                        ("Pending Until", Stamp(request.PendingUntil)),
                        ("Pickup Until", Stamp(request.PickupUntil))
                    });
                    page.AddCard("Processing", IconChar.ClipboardCheck, new[]
                    {
                        ("Reviewed", Stamp(request.ReviewedAt)),
                        ("Closed", Stamp(request.ClosedAt)),
                        ("Loan ID", request.BorrowId?.ToString() ?? "—")
                    });
                    if (request.Status is "Pending" or "Ready")
                        page.SetAction("Cancel Request", async () =>
                        {
                            if (!ThemedMessageDialog.Confirm(FindForm(), "Cancel Request", "Leave this request or reservation?", true, "Cancel Request")) return;
                            await _circulation.CancelRequestAsync(request.RequestId);
                            Complete("Request cancelled.");
                        });
                    break;
                case RenewalRow renewal:
                    page.AddCard("Renewal Information", IconChar.Clock, new[]
                    {
                        ("Renewal ID", renewal.RenewalId.ToString()),
                        ("Loan ID", renewal.BorrowId.ToString()),
                        ("Title", renewal.Title),
                        ("Status", Friendly(renewal.Status))
                    });
                    page.AddCard("Dates", IconChar.Calendar, new[]
                    {
                        ("Original Due Date", Day(renewal.OriginalDueDate)),
                        ("Extension Days", renewal.ExtensionDays.ToString()),
                        ("New Due Date", Day(renewal.NewDueDate))
                    });
                    page.AddCard("Review History", IconChar.ClipboardCheck, new[]
                    {
                        ("Submitted", Stamp(renewal.SubmittedAt)),
                        ("Reviewed", Stamp(renewal.ReviewedAt))
                    });
                    break;
                case FineRow fine:
                    var ledger = await _circulation.GetFineLedgerAsync(fine.FineId);
                    if (IsDisposed) { page.Dispose(); return; }
                    page.AddCard("Fine Information", IconChar.Coins, new[]
                    {
                        ("Title", fine.Title),
                        ("Chargeable Days", fine.ChargeableDays.ToString()),
                        ("Assessed On", Stamp(fine.AssessedAt))
                    });
                    page.AddCard("Balance", IconChar.Receipt, new[]
                    {
                        ("Assessed", Money(fine.Amount)),
                        ("Paid", Money(fine.Paid)),
                        ("Waived", Money(fine.Waived)),
                        ("Outstanding", Money(fine.Balance))
                    });
                    page.AddCard("History Summary", IconChar.Clock, new[]
                    {
                        ("Ledger Entries", ledger.Count.ToString()),
                        ("Latest Entry", ledger.Count == 0 ? "No entries recorded" : Stamp(ledger.Max(x => x.CreatedAt))),
                        ("Status", fine.Balance > 0 ? "Outstanding" : "Settled")
                    });
                    if (ledger.Count > 0)
                    {
                        var history = new ThemedDataGridView { ReadOnlyDisplayMode = true, AutoGenerateColumns = false };
                        foreach (var (property, title) in new[] { ("Kind", "Entry"), ("Amount", "Amount"), ("Reason", "Reason / Receipt"), ("CreatedAt", "Date (UTC)") })
                        {
                            var col = new DataGridViewTextBoxColumn { DataPropertyName = property, HeaderText = title, MinimumWidth = 70, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill };
                            if (property == "Amount") col.DefaultCellStyle.Format = "N2";
                            if (property == "CreatedAt") col.DefaultCellStyle.Format = "MMM dd, yyyy HH:mm";
                            history.Columns.Add(col);
                        }
                        history.DataSource = ledger.ToList();
                        page.AddSection("Payment & Waiver History", IconChar.List, history, 210);
                    }
                    break;
                case StudentNotificationRow notice:
                    page.AddCard("Notification", IconChar.Bell, new[]
                    {
                        ("Notice", Notice(notice.Kind)),
                        ("Reference", notice.EntityId.ToString()),
                        ("Received", Stamp(notice.CreatedAt))
                    });
                    page.AddCard("Schedule", IconChar.Clock, new[]
                    {
                        ("Deadline", Day(notice.DeadlineDate)),
                        ("Read", Stamp(notice.ReadAt))
                    });
                    page.AddCard("Status", IconChar.CircleInfo, new[]
                    {
                        ("State", notice.ReadAt.HasValue ? "Read" : "Unread")
                    });
                    if (!notice.ReadAt.HasValue)
                        page.SetAction("Mark Read", async () =>
                        {
                            await _circulation.MarkNotificationReadAsync(notice.NotificationId);
                            NotificationsChanged?.Invoke(this, EventArgs.Empty);
                            Complete("Notification marked read.");
                        });
                    break;
            }

            var editor = page;
            editor.BackRequested += (_, _) => { if (!_busy) CloseDetail(); };
            editor.Execute = async action =>
            {
                if (_busy) return;
                _busy = true;
                editor.SetBusy(true);
                try
                {
                    await action();
                }
                catch (Exception ex)
                {
                    Error(ex);
                }
                finally
                {
                    _busy = false;
                    if (!editor.IsDisposed) editor.SetBusy(false);
                    if (!IsDisposed && _detail is null) await ReloadAsync();
                }
            };
            _detail = editor;
            _list.Visible = false;
            editor.Dock = DockStyle.Fill;
            Controls.Add(editor);
            editor.BringToFront();
        }
        catch (Exception ex)
        {
            page?.Dispose();
            Error(ex);
        }
        finally { _busy = false; }
    }

    private void Complete(string message)
    {
        CloseDetail();
        CatalogActionFeedback.Notify(this, message);
    }

    private void CloseDetail()
    {
        var old = _detail;
        _detail = null;
        _list.Visible = true;
        old?.Dispose();
    }

    private void Error(Exception ex)
    {
        System.Diagnostics.Debug.WriteLine(ex);
        if (!IsDisposed)
            ThemedMessageDialog.ShowAlert(FindForm(), "Student Portal", ex is InvalidOperationException or ArgumentException or UnauthorizedAccessException ? ex.Message : "The operation could not be completed. Refresh to verify its status before retrying.", true);
    }

    private void ProvideToolTip(object? sender, DataGridViewCellToolTipTextNeededEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || _grid.Rows[e.RowIndex].DataBoundItem is not Row row) return;
        e.ToolTipText = _grid.Columns[e.ColumnIndex].Name switch
        {
            "Actions" => "View Details",
            "Status" => row.Status,
            _ => string.Empty
        };
    }

    private void PaintGridCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || _grid.Rows[e.RowIndex].DataBoundItem is not Row row) return;
        string name = _grid.Columns[e.ColumnIndex].Name;
        if (name != "Status" && name != "Actions") return;

        e.PaintBackground(e.CellBounds, false);
        if (e.Graphics is not Graphics g) return;
        var previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color color = name == "Actions" ? Theme.Colors.Accent : StatusColor(row.Status);
        using var pen = new Pen(color, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        int x = e.CellBounds.Left + e.CellBounds.Width / 2;
        int y = e.CellBounds.Top + e.CellBounds.Height / 2;

        if (name == "Actions")
        {
            g.DrawLines(pen, new[] { new Point(x - 4, y - 7), new Point(x + 3, y), new Point(x - 4, y + 7) });
        }
        else
        {
            PaintStatusIcon(g, pen, row.Status, x, y);
        }

        g.SmoothingMode = previous;
        e.Handled = true;
    }

    private static Color StatusColor(string status) => status switch
    {
        "Returned" or "Approved" or "Read" or "Available" or "Settled" or "Picked Up" => Theme.Colors.PillGoodText,
        "Overdue" or "Rejected" or "Cancelled" or "Expired" or "Unavailable" => Theme.Colors.Danger,
        "Ready" => Theme.Colors.Accent,
        "Due Today" or "Pending" or "Outstanding" or "Unread" => Theme.Mode == ThemeMode.Dark ? Color.FromArgb(251, 191, 100) : Color.FromArgb(154, 77, 0),
        _ => Theme.Colors.Accent
    };

    private static void PaintStatusIcon(Graphics g, Pen pen, string status, int x, int y)
    {
        switch (status)
        {
            case "Borrowed":
                g.DrawRectangle(pen, x - 6, y - 8, 12, 16);
                g.DrawLine(pen, x - 3, y + 4, x + 3, y + 4);
                break;
            case "Returned":
            case "Approved":
            case "Read":
            case "Available":
            case "Settled":
            case "Picked Up":
                g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
                g.DrawLines(pen, new[] { new Point(x - 5, y), new Point(x - 1, y + 4), new Point(x + 6, y - 4) });
                break;
            case "Ready":
                g.DrawRectangle(pen, x - 8, y - 8, 16, 16);
                g.DrawLines(pen, new[] { new Point(x - 4, y), new Point(x - 1, y + 3), new Point(x + 5, y - 4) });
                break;
            case "Due Today":
            case "Pending":
            case "Outstanding":
            case "Unread":
                g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
                g.DrawLines(pen, new[] { new Point(x, y - 5), new Point(x, y), new Point(x + 4, y + 2) });
                break;
            case "Overdue":
            case "Rejected":
            case "Cancelled":
            case "Expired":
            case "Unavailable":
                g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
                g.DrawLine(pen, x, y - 4, x, y + 1);
                g.DrawEllipse(pen, x, y + 4, 1, 1);
                break;
            default:
                g.DrawEllipse(pen, x - 9, y - 9, 18, 18);
                break;
        }
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme();
        var c = Theme.Colors;
        _list.BackColor = c.Background;
        _heading.Font = Theme.Title;
        _heading.ForeColor = c.Text;
        _status.ForeColor = _count.ForeColor = _rowsLabel.ForeColor = c.TextMuted;
        _status.Font = _rowsLabel.Font = Theme.Caption;
        _count.Font = _pageLabel.Font = Theme.Body;
        _pageLabel.ForeColor = c.Text;
        _filter.ApplyTheme();
        _sort.ApplyTheme();
        _size.ApplyTheme();
        _grid.ApplyTheme();
        _grid.ClearRowSelection();
        foreach (var button in new[] { _prev, _next })
        {
            button.Font = Theme.BodyStrong;
            SemanticActionStyle.Apply(button, SemanticAction.Neutral);
        }
        _reload.Font = Theme.BodyStrong;
        SemanticActionStyle.Apply(_reload, SemanticAction.Neutral);
        _reload.IconColor = c.Accent;
        _allRead.Font = Theme.BodyStrong;
        SemanticActionStyle.Apply(_allRead, SemanticAction.Neutral);
    }
}
