
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

public sealed class BooksPage : ThemedUserControl
{
    private readonly ModuleSummaryCardStrip _moduleCards = new();
    private readonly IBookService _books;
    private readonly IPermissionService _permissions;

    // Retained for the upcoming editor implementation.
    private readonly ICategoryService _categories;
    private readonly IAuthorCreationService _authors;
    private readonly IBookMetadataService _metadata;

    private readonly Panel _host = new()
    {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty
    };

    private readonly TableLayoutPanel _layout = new()
    {
        Dock = DockStyle.Fill,
        ColumnCount = 1,
        RowCount = 6,
        Margin = Padding.Empty,
        Padding = Padding.Empty
    };

    private readonly TableLayoutPanel _toolbar = new()
    {
        Dock = DockStyle.Fill,
        ColumnCount = 3,
        RowCount = 1,
        Margin = Padding.Empty,
        Padding = Padding.Empty
    };

    private readonly Label _heading = new()
    {
        Text = "Books",
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft
    };

    private readonly ThemedSearchBox _search = new()
    {
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 4, 8, 4)
    };

    private readonly ThemedBooksFilterSort _filter = new()
    {
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 4, 8, 4)
    };

    private readonly Button _addButton = new()
    {
        Text = "+ Add Book",
        Dock = DockStyle.Fill,
        FlatStyle = FlatStyle.Flat,
        Cursor = Cursors.Hand,
        Margin = new Padding(0, 4, 0, 4)
    };

    private readonly CatalogSortButton _sortControl = new();
    private readonly CatalogFilterChips _activeChips = new();

    private readonly Label _status = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true
    };

    private readonly ThemedDataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        ScrollBars = ScrollBars.Vertical
    };

    private readonly CatalogEmptyState _emptyState = new();

    private readonly LoadingHost _loading = new()
    {
        Dock = DockStyle.Fill,
        SkeletonStyle = SkeletonStyle.Rows,
        Margin = Padding.Empty
    };

    private readonly TableLayoutPanel _pagination = new()
    {
        Dock = DockStyle.Fill,
        ColumnCount = 2,
        RowCount = 1,
        Margin = Padding.Empty,
        Padding = Padding.Empty
    };

    private readonly Label _pageInfo = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true
    };

    private readonly FlowLayoutPanel _pageControls = new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.RightToLeft,
        WrapContents = false,
        Margin = Padding.Empty,
        Padding = Padding.Empty
    };

    private readonly Button _previous = new()
    {
        Text = "‹",
        Size = new Size(36, 32),
        FlatStyle = FlatStyle.Flat,
        Cursor = Cursors.Hand
    };

    private readonly Button _next = new()
    {
        Text = "›",
        Size = new Size(36, 32),
        FlatStyle = FlatStyle.Flat,
        Cursor = Cursors.Hand
    };

    private readonly Label _pageNumber = new()
    {
        Size = new Size(64, 32),
        TextAlign = ContentAlignment.MiddleCenter
    };

    private readonly Label _rowsLabel = new()
    {
        Text = "Rows:",
        Size = new Size(42, 32),
        TextAlign = ContentAlignment.MiddleCenter
    };

    private readonly ThemedFilterDropdown _pageSizeFilter =
        new(new[] { "10", "25", "50", "100" })
        {
            Size = new Size(68, 32)
        };

    private readonly ToolTip _actionTooltip = new()
    {
        InitialDelay = 400,
        ReshowDelay = 100,
        AutoPopDelay = 3000,
        ShowAlways = true
    };

    private readonly System.Windows.Forms.Timer _hoverTimer = new()
    {
        Interval = 450
    };

    private List<Book> _allBooks = new();
    private BookEditorPage? _editor;
    private CopyInventoryPage? _copyPage;
    private readonly CopyInventoryRepository? _copyInventory;
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool InventoryOperationInProgress => _copyPage?.IsBusy == true;

    private int _page = 1;
    private int _pageSize = 10;
    private int _filteredCount;
    private int _hoverRow = -1;
    private int _hoverColumn = -1;

    private bool _loadStarted;
    private bool _loadingData;
    private bool _hasLoadedData;
    private bool _loadFailed;
    private bool _compact;
    private bool _layoutInitialized;
    private bool _openingEditor;

    private bool CanManage =>
        _permissions.Can(RolePermission.BooksView);

    private int TotalPages =>
        Math.Max(
            1,
            (_filteredCount + _pageSize - 1) / _pageSize);

    public BooksPage(
        IBookService books,
        ICategoryService categories,
        IAuthorCreationService authors,
        IBookMetadataService metadata,
        IPermissionService permissions, CopyInventoryRepository? copyInventory = null, bool initialLowStock = false)
    {
        _copyInventory = copyInventory;
        _books = books ??
            throw new ArgumentNullException(nameof(books));

        _categories = categories ??
            throw new ArgumentNullException(nameof(categories));

        _authors = authors ??
            throw new ArgumentNullException(nameof(authors));

        _metadata = metadata ??
            throw new ArgumentNullException(nameof(metadata));

        _permissions = permissions ??
            throw new ArgumentNullException(nameof(permissions));

        Dock = DockStyle.Fill;

        BuildLayout();
        ConfigureGrid();

        _loading.SetContent(_grid);
        _loading.Controls.Add(_emptyState);
        _emptyState.BringToFront();
        _emptyState.ActionRequested += async (_, _) =>
        {
            if (_loadingData) return;
            if (_loadFailed)
            {
                await LoadBooksAsync();
                return;
            }
            if (_allBooks.Count == 0)
            {
                if (_permissions.Can(RolePermission.BooksAdd)) await OpenEditorAsync();
            }
            else if (!string.IsNullOrWhiteSpace(_search.Text))
            {
                _search.Text = string.Empty;
            }
            else
            {
                _filter.ClearFilters();
            }
        };

        _search.Placeholder =
            "Search ISBN, title, author, category, status...";

        _filter.Visible = CanManage;
        _addButton.Visible = _permissions.Can(RolePermission.BooksAdd);
        _addButton.AccessibleName = "Add Book";

        _addButton.Click += async (_, _) =>
            await OpenEditorAsync();

        _grid.CellPainting += PaintActionCell;

        // CellMouseUp is used instead of CellContentClick:
        // custom-painted text cells have no button content.
        _grid.CellMouseUp += async (_, e) =>
        {
            if (e.Button != MouseButtons.Left ||
                e.RowIndex < 0 ||
                e.ColumnIndex < 0 ||
                _grid.Columns[e.ColumnIndex].Name != "Actions")
                return;

            await OpenRowEditorAsync(e.RowIndex);
        };

        _grid.MouseMove += HandleGridMouseMove;
        _grid.MouseLeave += (_, _) => ClearActionHover();
        _grid.Scroll += (_, _) => ClearActionHover();

        _grid.ShowCellToolTips = false;
        _hoverTimer.Tick += HandleHoverTimerTick;

        _search.TextChanged += (_, _) =>
        {
            _page = 1;
            FilterBooks();
        };

        _filter.SelectionChanged += (_, _) =>
        {
            _page = 1;
            FilterBooks();
        };

        _pageSizeFilter.SelectedIndexChanged += (_, _) =>
        {
            _pageSize = _pageSizeFilter.SelectedIndex switch
            {
                1 => 25,
                2 => 50,
                3 => 100,
                _ => 10
            };

            _page = 1;
            FilterBooks();
        };

        _previous.Click += (_, _) =>
        {
            if (_loadingData || _page <= 1)
                return;

            _page--;
            FilterBooks();
        };

        _next.Click += (_, _) =>
        {
            if (_loadingData || _page >= TotalPages)
                return;

            _page++;
            FilterBooks();
        };

        _status.Text = "Waiting to load books...";

        Resize += (_, _) => UpdateResponsiveLayout();
        InitializeUnifiedFilters();
        if (initialLowStock) { _filter.SetStatusIndex(1); _filter.SetAvailabilityIndex(3); }
        UpdateResponsiveLayout();
    }

    private void BuildLayout()
    {
        _layout.Padding = new Padding(Space.L);

        _layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100));

        _layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, 50));

        _layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, 56));

        _layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, 36));

        _layout.RowStyles.Add(
            new RowStyle(SizeType.Percent, 100));

        _layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, 60));

        _toolbar.RowStyles.Add(
            new RowStyle(SizeType.Percent, 100));

        _toolbar.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100));

        _toolbar.ColumnStyles.Add(
            new ColumnStyle(SizeType.Absolute, 125));

        _toolbar.ColumnStyles.Add(
            new ColumnStyle(SizeType.Absolute, 160));

        _toolbar.Controls.Add(_search, 0, 0);
        _toolbar.Controls.Add(_filter, 1, 0);
        _toolbar.Controls.Add(_addButton, 2, 0);

        _pagination.Padding = new Padding(0, 12, 0, 0);

        _pagination.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100));

        _pagination.ColumnStyles.Add(
            new ColumnStyle(SizeType.Absolute, 300));

        _pagination.RowStyles.Add(
            new RowStyle(SizeType.Percent, 100));

        foreach (Control control in new Control[]
                 {
                     _previous,
                     _next,
                     _pageNumber,
                     _rowsLabel,
                     _pageSizeFilter
                 })
        {
            control.Margin = new Padding(4, 8, 0, 0);
        }

        _pageControls.Controls.Add(_next);
        _pageControls.Controls.Add(_pageNumber);
        _pageControls.Controls.Add(_previous);
        _pageControls.Controls.Add(_pageSizeFilter);
        _pageControls.Controls.Add(_rowsLabel);

        _pagination.Controls.Add(_pageInfo, 0, 0);
        _pagination.Controls.Add(_pageControls, 1, 0);

        _layout.Controls.Add(_heading, 0, 0);
        _layout.RowStyles.Insert(1, new RowStyle(SizeType.Absolute, ModuleSummaryCardStrip.PreferredRowHeight));
        ConfigureSummaryCards();
        _layout.Controls.Add(_moduleCards, 0, 1);
        _layout.Controls.Add(_toolbar, 0, 2);
        _layout.Controls.Add(_status, 0, 3);
        _layout.Controls.Add(_loading, 0, 4);
        _layout.Controls.Add(_pagination, 0, 5);

        _host.Controls.Add(_layout);
        Controls.Add(_host);
    }

    private void ConfigureGrid()
    {
        _grid.ReadOnlyDisplayMode = true;
        _grid.ReadOnly = true;
        _grid.MultiSelect = false;
        _grid.AutoGenerateColumns = false;

        AddColumn(
            "Title", "Title", nameof(Book.Title), 28, 160);

        AddColumn(
            "Authors", "Author", nameof(Book.Authors), 22, 145);

        AddColumn(
            "Category", "Category",
            nameof(Book.CategoryName), 14, 110);

        AddColumn(
            "ISBN", "ISBN", nameof(Book.Isbn), 16, 125);

        AddColumn(
            "Copies", "Available",
            nameof(Book.LendableCopies), 12, 105);

        AddColumn(
            "Condition", "Condition",
            nameof(Book.StatusName), 14, 120);

        if (CanManage)
        {
            AddColumn(
                "Active", "Status",
                nameof(Book.IsActive), 8, 75);

            // Keep the Status icon immediately to the left of the fixed
            // 55px View Details chevron in all catalog modules.
            var statusColumn = _grid.Columns["Active"]!;
            statusColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            statusColumn.MinimumWidth = 90;
            statusColumn.Width = 90;

            _grid.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "Actions",
                    HeaderText = "",
                    // Keep View Details in a fixed-width rightmost column
                    // so its center does not move across modules.
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                    Width = 55,
                    MinimumWidth = 55,
                    SortMode =
                        DataGridViewColumnSortMode.NotSortable
                });
        }

        foreach (string name in new[]
                 { "Copies", "Active", "Actions" })
        {
            var column = _grid.Columns[name];

            if (column is null)
                continue;

            column.HeaderCell.Style.Alignment =
                DataGridViewContentAlignment.MiddleCenter;

            column.DefaultCellStyle.Alignment =
                DataGridViewContentAlignment.MiddleCenter;

            column.HeaderCell.Style.Padding = Padding.Empty;
            column.DefaultCellStyle.Padding = Padding.Empty;
        }

        _grid.DataBindingComplete += (_, _) =>
            _grid.ClearRowSelection();
    }

    private void AddColumn(
        string name,
        string header,
        string property,
        float weight,
        int minimumWidth)
    {
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = name,
            HeaderText = header,
            DataPropertyName = property,
            FillWeight = weight,
            MinimumWidth = minimumWidth,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
    }

    private void PaintActionCell(
        object? sender,
        DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0)
            return;

        string column = _grid.Columns[e.ColumnIndex].Name;
        if (column != "Actions" && column != "Active")
            return;

        if (_grid.Rows[e.RowIndex].DataBoundItem is not Book book)
            return;

        e.PaintBackground(e.CellBounds, false);

        var graphics = e.Graphics;

        if (graphics is null)
            return;

        var previousMode = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;

        int cx = e.CellBounds.Left + e.CellBounds.Width / 2;
        int cy = e.CellBounds.Top + e.CellBounds.Height / 2;

        if (column == "Active")
        {
            using var statusPen = new Pen(
                book.IsActive ? Theme.Colors.PillGoodText : Theme.Colors.Danger, 2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            graphics.DrawEllipse(statusPen, cx - 9, cy - 9, 18, 18);
            if (book.IsActive)
                graphics.DrawLines(statusPen, new[]
                {
                    new Point(cx - 5, cy),
                    new Point(cx - 1, cy + 4),
                    new Point(cx + 6, cy - 4)
                });
            else
                graphics.DrawLine(statusPen, cx - 4, cy, cx + 4, cy);

            graphics.SmoothingMode = previousMode;
            e.Handled = true;
            return;
        }

        using var pen = new Pen(
            Theme.Colors.Accent, 2.2f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        // Custom chevron icon. No native button or gray highlight.
        graphics.DrawLines(
            pen,
            new[]
            {
                new Point(cx - 4, cy - 7),
                new Point(cx + 3, cy),
                new Point(cx - 4, cy + 7)
            });

        graphics.SmoothingMode = previousMode;
        e.Handled = true;
    }

    private async Task OpenRowEditorAsync(int rowIndex)
    {
        if (!CanManage ||
            _openingEditor ||
            _loadingData ||
            _editor is not null)
            return;

        if (rowIndex < 0 || rowIndex >= _grid.Rows.Count)
            return;

        if (_grid.Rows[rowIndex].DataBoundItem is Book book)
            await OpenEditorAsync(book);
    }

    private void HandleGridMouseMove(
        object? sender,
        MouseEventArgs e)
    {
        if (!CanManage ||
            _loadingData ||
            _openingEditor ||
            _editor is not null)
        {
            ClearActionHover();
            return;
        }

        var hit = _grid.HitTest(e.X, e.Y);

        if (hit.Type != DataGridViewHitTestType.Cell ||
            hit.RowIndex < 0 ||
            hit.ColumnIndex < 0 ||
            (_grid.Columns[hit.ColumnIndex].Name != "Actions" &&
             _grid.Columns[hit.ColumnIndex].Name != "Active"))
        {
            ClearActionHover();
            return;
        }

        _grid.Cursor = _grid.Columns[hit.ColumnIndex].Name == "Actions"
            ? Cursors.Hand : Cursors.Default;

        if (_hoverRow == hit.RowIndex &&
            _hoverColumn == hit.ColumnIndex)
            return;

        _actionTooltip.Hide(_grid);
        _hoverTimer.Stop();

        _hoverRow = hit.RowIndex;
        _hoverColumn = hit.ColumnIndex;

        _hoverTimer.Start();
    }

    private void HandleHoverTimerTick(
        object? sender,
        EventArgs e)
    {
        _hoverTimer.Stop();

        if (_hoverRow < 0 ||
            _hoverColumn < 0 ||
            IsDisposed ||
            Disposing ||
            _openingEditor ||
            _loadingData ||
            _editor is not null)
            return;

        Point mouse = _grid.PointToClient(
            Control.MousePosition);

        var hit = _grid.HitTest(mouse.X, mouse.Y);

        if (hit.RowIndex != _hoverRow ||
            hit.ColumnIndex != _hoverColumn)
            return;

        Rectangle rect = _grid.GetCellDisplayRectangle(
            _hoverColumn,
            _hoverRow,
            false);

        if (_grid.Rows[_hoverRow].DataBoundItem is not Book book)
            return;

        string tooltip = _grid.Columns[_hoverColumn].Name == "Active"
            ? (book.IsActive ? "Active" : "Inactive")
            : "View Details";
        _actionTooltip.Show(
            tooltip,
            _grid,
            rect.Left + rect.Width / 2,
            rect.Bottom + 3,
            2500);
    }

    private void ClearActionHover()
    {
        _hoverTimer.Stop();
        _actionTooltip.Hide(_grid);

        _hoverRow = -1;
        _hoverColumn = -1;

        if (!IsDisposed && !Disposing)
            _grid.Cursor = Cursors.Default;
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        UpdateResponsiveLayout();

        if (_loadStarted)
            return;

        _loadStarted = true;
        await LoadBooksAsync();
    }

    private async Task OpenEditorAsync(Book? selected = null, bool returningFromCopies = false)
    {
        if (!CanManage || (selected is null && !_permissions.Can(RolePermission.BooksAdd)) ||
            (_editor is not null && !returningFromCopies) ||
            (returningFromCopies && (_editor is null || _copyPage is null || selected is null)) ||
            _openingEditor ||
            _loadingData)
            return;

        _openingEditor = true;
        _addButton.Enabled = false;
        ClearActionHover();

        try
        {
            Book? existing = null;

            if (selected is not null)
            {
                existing = await _books.GetByIdAsync(
                    selected.BookId);

                if (IsDisposed || Disposing) return;
                if (existing is null)
                {
                    ThemedMessageDialog.ShowAlert(FindForm(), "LiteraHub", "This book no longer exists.");

                    // A concurrently deleted title cannot be reopened. Only in this
                    // exceptional case return to the catalog.
                    if (returningFromCopies)
                    {
                        var copies = _copyPage;
                        _copyPage = null;
                        if (copies is not null) { _host.Controls.Remove(copies); copies.Dispose(); }
                        HandleBackRequested(_editor, EventArgs.Empty);
                    }
                    await LoadBooksAsync();
                    return;
                }
            }

            if (IsDisposed || Disposing)
                return;

            if (returningFromCopies)
            {
                // Refresh the hidden catalog before swapping views, so its counts are
                // ready when the user later returns to Books. Never reveal it here.
                await LoadBooksAsync();
                if (IsDisposed || Disposing) return;
            }

            var editor = new BookEditorPage(existing);
            editor.Dock = DockStyle.Fill;
            editor.ConfigureServices(
                _categories,
                _metadata,
                _books,
                _permissions.Can(RolePermission.BooksDelete),
                _authors,
                _permissions.Can(RolePermission.AuthorsAdd), _permissions);

            if (existing is not null && _copyInventory is not null)
            {
                editor.ManageCopiesRequested += (_, _) => OpenCopies(existing);
                editor.EnableCopyManagement();
            }
            editor.BackRequested += HandleBackRequested;
            editor.Saved += async (_, _) =>
            {
                HandleBackRequested(editor, EventArgs.Empty);
                await LoadBooksAsync();
            };

            var previousEditor = returningFromCopies ? _editor : null;
            var previousCopies = returningFromCopies ? _copyPage : null;
            _host.SuspendLayout();
            try
            {
                _layout.Visible = false;
                _host.Controls.Add(editor);
                _editor = editor;
                editor.BringToFront();
                if (previousCopies is not null)
                {
                    _copyPage = null;
                    _host.Controls.Remove(previousCopies); previousCopies.Dispose();
                }
                if (previousEditor is not null)
                {
                    previousEditor.BackRequested -= HandleBackRequested;
                    _host.Controls.Remove(previousEditor); previousEditor.Dispose();
                }
            }
            finally { _host.ResumeLayout(true); }
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
            {
                ThemedMessageDialog.ShowAlert(FindForm(), "LiteraHub", "Unable to open book editor: " +
                    ex.Message, true);
            }
        }
        finally
        {
            _openingEditor = false;

            if (!IsDisposed && !Disposing)
                _addButton.Enabled = _permissions.Can(RolePermission.BooksAdd);
        }
    }

    private void OpenCopies(Book book)
    {
        if (_copyPage is not null || _editor is null || _copyInventory is null || !CanManage || _openingEditor) return;
        var page = new CopyInventoryPage(book, _copyInventory, _books, _permissions) { Dock = DockStyle.Fill };
        _copyPage = page;
        page.BackRequested += async (_, _) =>
        {
            if (page.IsBusy || IsDisposed || _openingEditor || !ReferenceEquals(_copyPage, page)) return;
            page.SetNavigationBusy(true);
            try { await OpenEditorAsync(book, returningFromCopies: true); }
            finally { if (!page.IsDisposed) page.SetNavigationBusy(false); }
        };
        _host.SuspendLayout();
        try { _host.Controls.Add(page); page.BringToFront(); _editor.Visible = false; }
        finally { _host.ResumeLayout(true); }
    }

    private void HandleBackRequested(
        object? sender,
        EventArgs e)
    {
        if (_editor is null)
            return;

        _editor.BackRequested -= HandleBackRequested;

        _host.Controls.Remove(_editor);
        _editor.Dispose();
        _editor = null;

        _layout.Visible = true;
        _layout.BringToFront();

        FilterBooks();

        // Restore focus after the Details page closes, never to Search.
        if (!IsDisposed && !Disposing && IsHandleCreated)
        {
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed || Disposing || _editor is not null)
                    return;

                if (_grid.CanFocus && _grid.Focus())
                {
                    _grid.ClearRowSelection();
                    return;
                }

                if (_addButton.CanFocus)
                {
                    _addButton.Focus();
                    return;
                }

                if (_sortControl.CanFocus)
                    _sortControl.Focus();
            }));
        }
    }

    private async Task LoadBooksAsync()
    {
        if (IsDisposed || Disposing || _loadingData)
            return;

        _loadingData = true;
        _moduleCards.SetLoading();
        _loadFailed = false;

        _emptyState.Visible = false;
        _status.Text = "Loading books...";
        _grid.Enabled = false;
        _addButton.Enabled = false;

        UpdatePaginationButtons();

        try
        {
            var books = await _loading.RunAsync(
                () => _books.GetAllAsync(CanManage));

            if (IsDisposed || Disposing)
                return;

            _allBooks = books.ToList();
            UpdateSummaryCards();
            _filter.SetCategories(_allBooks
                .SelectMany(b => b.CategoryNames.Count > 0 ? b.CategoryNames.AsEnumerable() : new[] { b.CategoryName })
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            _hasLoadedData = true;
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing)
                return;

            _loadFailed = true;
            _moduleCards.SetUnavailable();
            System.Diagnostics.Debug.WriteLine("Books load failed: " + ex);
            _status.Text = "Unable to load books. Please retry.";
        }
        finally
        {
            _loadingData = false;

            if (!IsDisposed && !Disposing)
            {
                _grid.Enabled = true;
                _addButton.Enabled = _permissions.Can(RolePermission.BooksAdd);

                if (!_loadFailed)
                    FilterBooks();
                else
                {
                    // Keep errors distinct from empty results and retain a retry action.
                    _emptyState.Configure(CatalogEmptyKind.LoadFailed, false);
                    _emptyState.Visible = true;
                    _emptyState.BringToFront();
                }

                UpdatePaginationButtons();
                _grid.ClearRowSelection();
            }
        }
    }

    private void FilterBooks()
    {
        if (IsDisposed || Disposing || _loadingData || _loadFailed)
            return;

        string query = _search.Text.Trim();

        int activeFilter = CanManage
            ? _filter.StatusIndex
            : 1;

        var filtered = _allBooks.Where(book =>
            (activeFilter == 0 ||
             (activeFilter == 1 && book.IsActive) ||
             (activeFilter == 2 && !book.IsActive)) &&
            (query.Length == 0 ||
             Contains(book.Isbn, query) ||
             Contains(book.Title, query) ||
             Contains(book.Authors, query) ||
             Contains(book.CategoryName, query) ||
             Contains(book.StatusName, query)))
            .ToList();

        if (_filter.ConditionIndex != 0)
        {
            string condition = _filter.GetConditionName();
            filtered = filtered.Where(b =>
                string.Equals(b.StatusName, condition, StringComparison.OrdinalIgnoreCase) ||
                (condition == "Good" && string.Equals(b.StatusName, "Good Condition", StringComparison.OrdinalIgnoreCase))).ToList();
        }

        if (_filter.SelectedCategories.Count > 0)
            filtered = filtered.Where(b =>
                (b.CategoryNames.Count > 0 ? b.CategoryNames.AsEnumerable() : new[] { b.CategoryName })
                .Any(name => _filter.SelectedCategories.Contains(name, StringComparer.OrdinalIgnoreCase))).ToList();

        filtered = _filter.AvailabilityIndex switch
        {
            1 => filtered.Where(b => b.LendableCopies > 0).ToList(),
            2 => filtered.Where(b => b.LendableCopies == 0).ToList(),
            3 => filtered.Where(b => b.IsActive && b.LendableCopies <= 2).ToList(),
            _ => filtered
        };

        filtered = _filter.SortIndex switch
        {
            1 => filtered.OrderByDescending(b => b.Title, StringComparer.OrdinalIgnoreCase).ToList(),
            2 => filtered.OrderByDescending(b => b.CreatedAt).ThenBy(b => b.Title, StringComparer.OrdinalIgnoreCase).ToList(),
            3 => filtered.OrderBy(b => b.CreatedAt).ThenBy(b => b.Title, StringComparer.OrdinalIgnoreCase).ToList(),
            4 => filtered.OrderByDescending(b => b.TotalCopies).ThenBy(b => b.Title, StringComparer.OrdinalIgnoreCase).ToList(),
            5 => filtered.OrderBy(b => b.TotalCopies).ThenBy(b => b.Title, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => filtered.OrderBy(b => b.Title, StringComparer.OrdinalIgnoreCase).ToList()
        };

        RefreshActiveFilterChips();
        _filteredCount = filtered.Count;
        _page = Math.Clamp(_page, 1, TotalPages);

        ClearActionHover();

        _grid.DataSource = filtered
            .Skip((_page - 1) * _pageSize)
            .Take(_pageSize)
            .ToList();

        _grid.ClearRowSelection();

        if (_hasLoadedData && _filteredCount == 0)
        {
            bool noRecords = _allBooks.Count == 0;
            bool hasSearch = !string.IsNullOrWhiteSpace(query);
            var kind = noRecords
                ? CatalogEmptyKind.NoRecords
                : hasSearch
                    ? CatalogEmptyKind.NoSearchResults
                    : CatalogEmptyKind.NoFilterResults;
            _emptyState.Configure(kind, _permissions.Can(RolePermission.BooksAdd));
            _emptyState.Visible = true;
            _emptyState.BringToFront();
        }
        else
        {
            _emptyState.Visible = false;
        }

        _status.Text = _filteredCount == 0
            ? (_allBooks.Count == 0 ? "The catalog has no books yet."
                : "No matching books.")
            : $"{_filteredCount} of {_allBooks.Count} books match.";

        int start = _filteredCount == 0
            ? 0
            : (_page - 1) * _pageSize + 1;

        int end = Math.Min(
            _page * _pageSize, _filteredCount);

        _pageInfo.Text =
            $"Showing {start}–{end} of {_filteredCount}";

        UpdatePaginationButtons();
    }

    private static bool Contains(
        string? source,
        string query)
    {
        return source?.Contains(
            query,
            StringComparison.OrdinalIgnoreCase) ?? false;
    }

    private void UpdatePaginationButtons()
    {
        if (IsDisposed || Disposing)
            return;

        bool ready =
            _hasLoadedData &&
            !_loadFailed &&
            !_loadingData;

        _pageNumber.Text = $"{_page} / {TotalPages}";
        _previous.Enabled = ready && _page > 1;
        _next.Enabled = ready && _page < TotalPages;
        _pageSizeFilter.Enabled = ready;
    }

    private void UpdateResponsiveLayout()
    {
        if (IsDisposed || Disposing)
            return;

        int available = Math.Max(
            100,
            ClientSize.Width - Padding.Horizontal);

        bool compact = available < 550;

        if (_layoutInitialized && _compact == compact)
            return;

        _compact = compact;
        _layoutInitialized = true;

        _toolbar.SuspendLayout();
        _pagination.SuspendLayout();

        try
        {
            // Same toolbar dimensions as CategoriesPage.
            _toolbar.ColumnStyles[1].Width =
                compact ? 108 : 145;

            _toolbar.ColumnStyles[2].Width =
                compact ? 44 : 160;

            _addButton.Text =
                compact ? "+" : "+ Add Book";

            _addButton.Font = compact
                ? new Font("Segoe UI", 18f)
                : Theme.BodyStrong;

            _grid.AutoSizeColumnsMode = compact
                ? DataGridViewAutoSizeColumnsMode.None
                : DataGridViewAutoSizeColumnsMode.Fill;

            if (compact)
            {
                _grid.Columns["Title"]!.Width = 160;
                _grid.Columns["Authors"]!.Width = 145;
                _grid.Columns["Category"]!.Width = 110;
                _grid.Columns["ISBN"]!.Width = 125;
                _grid.Columns["Copies"]!.Width = 110;
                _grid.Columns["Condition"]!.Width = 120;

                if (CanManage)
                {
                    _grid.Columns["Active"]!.Width = 90;
                    _grid.Columns["Actions"]!.Width = 55;
                }
            }

            _pagination.ColumnStyles[1].Width =
                compact ? 245 : 300;

            _pageInfo.Font = compact
                ? Theme.Caption
                : Theme.Body;

            _toolbar.Margin = Padding.Empty;
            _loading.Margin = Padding.Empty;
            _grid.Margin = Padding.Empty;
            _pagination.Margin = Padding.Empty;
            _pageControls.Margin = Padding.Empty;
            _addButton.Margin = new Padding(0, 4, 0, 4);
        }
        finally
        {
            _pagination.ResumeLayout(true);
            _toolbar.ResumeLayout(true);
        }
        ApplyUnifiedToolbar();
    }

    private void InitializeUnifiedFilters()
    {
        _sortControl.Configure(_filter.SortOptions,
            () => _filter.SortIndex, i => _filter.SetSort(i));
        ApplyUnifiedToolbar();
        _filter.SelectionChanged += (_, _) => RefreshActiveFilterChips();
        RefreshActiveFilterChips();
    }

    private void ApplyUnifiedToolbar()
    {
        bool compactToolbar = ClientSize.Width < 590;
        CatalogToolbarChrome.Install(_layout, _toolbar, _status,
            _search, _filter, _addButton, _sortControl, _activeChips,
            compactToolbar, CanManage);
        _addButton.Visible = _permissions.Can(RolePermission.BooksAdd);
        _toolbar.ColumnStyles[3].Width = _permissions.Can(RolePermission.BooksAdd) ? (compactToolbar ? 44 : 160) : 0;
    }

    private void RefreshActiveFilterChips()
    {
        var chips = new List<(string Text, Action Remove)>();
        if (_filter.StatusIndex != 0)
            chips.Add((_filter.StatusIndex == 1 ? "Record: Active" : "Record: Archived", _filter.ClearStatus));
        if (_filter.ConditionIndex != 0)
            chips.Add(("Condition: " + _filter.GetConditionName(), _filter.ClearCondition));
        if (_filter.AvailabilityIndex != 0)
            chips.Add((_filter.AvailabilityIndex switch { 1 => "Available", 2 => "Unavailable", _ => "Low Stock (2 or Fewer)" }, _filter.ClearAvailability));
        foreach (var name in _filter.SelectedCategories.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            string selected = name;
            chips.Add((selected, () => _filter.RemoveCategory(selected)));
        }
        CatalogToolbarChrome.ShowChips(_layout, _activeChips, chips, _filter.ClearFilters);
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme();

        var c = Theme.Colors;

        _host.BackColor = c.Background;
        _layout.BackColor = c.Background;
        _toolbar.BackColor = c.Background;
        _pagination.BackColor = c.Background;
        _pageControls.BackColor = c.Background;

        _heading.BackColor = c.Background;
        _heading.ForeColor = c.Text;
        _heading.Font = Theme.Title;

        _status.BackColor = c.Background;
        _status.ForeColor = c.TextMuted;
        _status.Font = Theme.Caption;

        _pageInfo.BackColor = c.Background;
        _pageInfo.ForeColor = c.TextMuted;
        _pageInfo.Margin = Padding.Empty;
        _pageInfo.Padding = Padding.Empty;
        _pageInfo.TextAlign = ContentAlignment.MiddleLeft;

        _pageNumber.BackColor = c.Background;
        _pageNumber.ForeColor = c.Text;

        _rowsLabel.BackColor = c.Background;
        _rowsLabel.ForeColor = c.TextMuted;

        foreach (var button in new[]
                 { _previous, _next })
        {
            button.BackColor = c.Surface;
            button.ForeColor = c.Text;
            button.Font = Theme.BodyStrong;
            button.FlatAppearance.BorderColor = c.Border;
            button.FlatAppearance.BorderSize = 1;
        }

        _addButton.BackColor = c.Accent;
        _addButton.ForeColor = c.OnAccent;
        _addButton.FlatAppearance.BorderSize = 0;
        _addButton.Font = _compact
            ? new Font("Segoe UI", 18f)
            : Theme.BodyStrong;

        _filter.ApplyTheme();
        _sortControl.ApplyTheme();
        _pageSizeFilter.ApplyTheme();
        _grid.ApplyTheme();

        _grid.ClearRowSelection();
        _grid.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hoverTimer.Stop();
            _hoverTimer.Dispose();
            _actionTooltip.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ConfigureSummaryCards()
    {
        _moduleCards.Add("Total Book Titles", FontAwesome.Sharp.IconChar.Book, CanManage ? (Action)(() => { _filter.SetStatusIndex(0); _filter.SetAvailabilityIndex(0); }) : null);
        _moduleCards.Add("Available Copies", FontAwesome.Sharp.IconChar.Book, CanManage ? (Action)(() => _filter.SetAvailabilityIndex(_filter.AvailabilityIndex == 1 ? 0 : 1)) : null);
        _moduleCards.Add("Active Titles", FontAwesome.Sharp.IconChar.CheckCircle, CanManage ? (Action)(() => _filter.SetStatusIndex(_filter.StatusIndex == 1 ? 0 : 1)) : null);
        _moduleCards.Add("Unavailable Titles", FontAwesome.Sharp.IconChar.Archive, CanManage ? (Action)(() => _filter.SetAvailabilityIndex(_filter.AvailabilityIndex == 2 ? 0 : 2)) : null);
        _filter.SelectionChanged += (_, _) => SyncSummarySelection();
    }

    private void UpdateSummaryCards()
    {
        _moduleCards.SetValues(_allBooks.Count, _allBooks.Sum(x => (long)x.LendableCopies), _allBooks.Count(x => x.IsActive), _allBooks.Count(x => x.LendableCopies == 0));
        SyncSummarySelection();
    }

    private void SyncSummarySelection()
    {
        if (!CanManage) { _moduleCards.SetSelected(); return; }
        var selected = new List<int>();
        if (_filter.StatusIndex == 0 && _filter.AvailabilityIndex == 0) selected.Add(0);
        if (_filter.StatusIndex == 1) selected.Add(2);
        if (_filter.AvailabilityIndex == 1) selected.Add(1);
        if (_filter.AvailabilityIndex == 2) selected.Add(3);
        _moduleCards.SetSelected(selected.ToArray());
    }
}
