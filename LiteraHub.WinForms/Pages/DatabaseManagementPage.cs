using FontAwesome.Sharp;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class DatabaseManagementPage : ThemedUserControl
{
    private readonly LibraryConfigurationRepository _repository;
    private readonly Label _note = new() { Text = "Create a verified recovery backup. Auto backup runs daily while the System Owner is signed in.", UseMnemonic = false };
    private readonly Label _status = new() { Text = "Choose a backup to verify or test recovery.", UseMnemonic = false };
    private readonly Label _historyNote = new() { Text = "Latest 100 backup history records. A history record does not guarantee that the file still exists or can be restored.", UseMnemonic = false };
    private readonly CenteredIconButton _backup = new() { Text = "Create Backup", IconChar = IconChar.Database, IconSize = 16 };
    private readonly CenteredIconButton _verify = new() { Text = "Verify Backup", IconChar = IconChar.Check, IconSize = 16 };
    private readonly CenteredIconButton _refresh = new() { Text = "", AccessibleName = "Refresh History", IconChar = IconChar.SyncAlt, IconSize = 16 };
    private readonly ThemedDataGridView _grid = new() { Dock = DockStyle.None, ReadOnlyDisplayMode = false };
    private readonly CenteredIconButton _testRestore = new() { Text = "Test Restore", IconChar = IconChar.History, IconSize = 16 };
    private readonly CenteredIconButton _reset = new() { Text = "Factory Reset", IconChar = IconChar.SyncAlt, IconSize = 16 };
    private readonly CenteredIconButton _liveRestore = new() { Text = "Restore Database", IconChar = IconChar.History, IconSize = 16 };
    private readonly CenteredIconButton _autoBackup = new() { Text = "Disable Auto Backup", IconChar = IconChar.SyncAlt, IconSize = 16 };
    private bool _autoEnabled, _stateKnown;
    private readonly Label _restoreNote = new() { Text = "Verify, test or restore the selected backup into LiteraHub.", UseMnemonic = false };
    private readonly Label _resetNote = new() { Text = "Erase LiteraHub, including accounts and history. A verified backup is required. Reopen for first-time setup.", UseMnemonic = false };
    private readonly Label _selection = new() { Text = "No backup selected", UseMnemonic = false, AutoEllipsis = true };
    private readonly ToolTip _tips = new();
    private readonly ThemedSectionCard _actions, _restoreCard, _resetCard;
    private readonly ThemedSectionCard _history;
    private readonly ScrollHost _scroll = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _body = new() { Height = 1 };
    private readonly Label _databaseState = new() { UseMnemonic = false, AutoEllipsis = true, Text = "Loading database status…" };
    private readonly Label _recoveryState = new() { UseMnemonic = false, AutoEllipsis = true };
    private readonly Label _backupState = new() { UseMnemonic = false, AutoEllipsis = true };
    private readonly ThemedSectionCard _stateCard;
    private readonly ThemedFilterDropdown _size = new(new[] { "10", "25", "50", "100" }) { Size = new Size(68, 32) };
    private readonly CenteredIconButton _prev = new() { Text = "‹", TextOnly = true, Size = new Size(36, 32) };
    private readonly CenteredIconButton _next = new() { Text = "›", TextOnly = true, Size = new Size(36, 32) };
    private readonly Label _count = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _pageLabel = new() { Size = new Size(64, 32), TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _rowsLabel = new() { Text = "Rows:", Size = new Size(42, 32), TextAlign = ContentAlignment.MiddleCenter };
    private IReadOnlyList<LibraryConfigurationRepository.BackupEntry> _entries = Array.Empty<LibraryConfigurationRepository.BackupEntry>();
    private int _page = 1;
    private int PageSize => new[] { 10, 25, 50, 100 }[Math.Clamp(_size.SelectedIndex, 0, 3)];
    private int PageCount => Math.Max(1, (_entries.Count + PageSize - 1) / PageSize);
    private bool _arranging;
    public bool IsBusy { get; private set; }
    public event EventHandler? BusyChanged;

    public DatabaseManagementPage(LibraryConfigurationRepository repository)
    {
        _repository = repository;
        Dock = DockStyle.Fill;
        AutoScroll = false;
        _stateCard = new ThemedSectionCard(new Label { Text = "Database Status", UseMnemonic = false }, IconChar.Database);
        _stateCard.AddFields(_databaseState, _recoveryState, _backupState);
        _actions = new ThemedSectionCard(new Label { Text = "Database Backup" }, IconChar.Database);
        _history = new ThemedSectionCard(new Label { Text = "Backup History" }, IconChar.History);
        _restoreCard = new ThemedSectionCard(new Label { Text = "Database Restore" }, IconChar.History);
        _resetCard = new ThemedSectionCard(new Label { Text = "Database Reset" }, IconChar.SyncAlt);
        _actions.AddFields(_note, _backup, _autoBackup);
        _restoreCard.AddFields(_restoreNote, _verify, _testRestore, _liveRestore);
        _resetCard.AddFields(_resetNote, _reset);
        _history.AddFields(_historyNote, _status, _selection, _grid, _refresh);
        _tips.SetToolTip(_refresh, "Refresh History");
        _tips.SetToolTip(_testRestore, "Restore a temporary database and check its schema; never replace the live database.");
        Disposed += (_, _) => _tips.Dispose();
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Created (Server Time)", FillWeight = 28, MinimumWidth = 145, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Backup File", FillWeight = 52, MinimumWidth = 140, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Size (MB)", FillWeight = 20, MinimumWidth = 85, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleCenter } });
        _grid.Columns[2].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 36, MinimumWidth = 36, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 3 || e.Graphics is not Graphics g) return;
            e.Paint(e.CellBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground | DataGridViewPaintParts.Border);
            if (_grid.Rows[e.RowIndex].Selected)
            {
                int x = e.CellBounds.Left + e.CellBounds.Width / 2, y = e.CellBounds.Top + e.CellBounds.Height / 2;
                using var pen = new Pen(Theme.Colors.Accent, 2f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
                g.DrawLines(pen, new[] { new Point(x - 6, y), new Point(x - 2, y + 4), new Point(x + 6, y - 5) });
            }
            e.Handled = true;
        };
        _grid.SelectionChanged += (_, _) => UpdateSelection();
        _grid.ScrollBars = ScrollBars.Vertical;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _body.Controls.AddRange(new Control[] { _stateCard, _actions, _restoreCard, _resetCard, _history });
        _scroll.SetContent(_body);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        var paging = ThemedPaginationFooter.Create(_count, _prev, _next, _pageLabel, _size, _rowsLabel);
        root.Controls.Add(_scroll, 0, 0); root.Controls.Add(paging, 0, 1); Controls.Add(root);
        _size.SelectedIndexChanged += (_, _) => { if (!IsBusy) { _page = 1; RenderHistory(); } };
        _prev.Click += (_, _) => { if (!IsBusy && _page > 1) { _page--; RenderHistory(); } };
        _next.Click += (_, _) => { if (!IsBusy && _page < PageCount) { _page++; RenderHistory(); } };
        _backup.Click += async (_, _) => await BackupAsync();
        _refresh.Click += async (_, _) => await RefreshAsync();
        _verify.Click += async (_, _) => await VerifyAsync();
        _testRestore.Click += async (_, _) => await TestRestoreAsync();
        _reset.Click += async (_, _) => await FactoryResetAsync();
        _liveRestore.Click += async (_, _) => await LiveRestoreAsync();
        _autoBackup.Click += async (_, _) => await ToggleAutomaticBackupAsync();
        _tips.SetToolTip(_autoBackup, "Enable or disable daily automatic backup during System Owner sessions.");
        _body.Resize += (_, _) => Arrange(); _scroll.Resize += (_, _) => Arrange();
        ApplyTheme(); Arrange();
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy; _backup.Enabled = _refresh.Enabled = !busy; _grid.Enabled = !busy; UpdateSelection();
        UpdatePagination();
        BusyChanged?.Invoke(this, EventArgs.Empty);
    }

    private string? SelectedPath => _grid.SelectedRows.Count == 1 ? _grid.SelectedRows[0].Tag as string : null;
    private void UpdateSelection()
    {
        string? path = SelectedPath;
        _verify.Enabled = _testRestore.Enabled = _liveRestore.Enabled = !IsBusy && path is not null;
        _autoBackup.Enabled = !IsBusy && _stateKnown;
        _reset.Enabled = !IsBusy;
        _selection.Text = path is null ? "No backup selected" : "Selected backup: " + path.Replace('\\', '/').Split('/').Last();
        _tips.SetToolTip(_selection, path ?? "Select a backup from the list.");
        _grid.Invalidate();
    }

    public async Task RefreshAsync()
    {
        if (IsBusy || IsDisposed) return;
        SetBusy(true); _entries = Array.Empty<LibraryConfigurationRepository.BackupEntry>(); _page = 1; RenderHistory();
        try { await ReadHistoryAsync(); }
        catch (Exception ex) { if (!IsDisposed) { _historyNote.Text = "Unable to read backup history."; ShowError(ex); } }
        finally { if (!IsDisposed) SetBusy(false); }
    }

    private async Task ReadHistoryAsync()
    {
        var entries = await _repository.GetBackupHistoryAsync();
        if (IsDisposed) return;
        _entries = entries; _page = 1; RenderHistory();
        await ReadStateAsync();
    }

    private async Task ReadStateAsync()
    {
        try
        {
            var state = await _repository.GetDatabaseStateAsync();
            if (IsDisposed) return;
            string schema = state.SchemaVersion == state.ExpectedSchemaVersion ? "Up to date" : "Version mismatch";
            _databaseState.Text = $"Connected: {state.DatabaseName} · Schema V{state.SchemaVersion} / V{state.ExpectedSchemaVersion} · {schema}";
            _recoveryState.Text = state.LastRestore is DateTime restored
                ? $"Last full restore (name history): {restored:MMM dd, yyyy HH:mm} · Backup: {state.RestoredBackupDate?.ToString("MMM dd, yyyy HH:mm") ?? "Unknown"}"
                : "Last full restore: no record in SQL Server name history.";
            string backup = state.LastBackup is DateTime last ? last.ToString("MMM dd, yyyy HH:mm") : "No backup for current database identity";
            string freshness = state.LastBackup is DateTime date && date <= state.ServerNow && state.ServerNow - date < TimeSpan.FromHours(24) ? "Recent (<24h)" : "Backup recommended";
            if (state.LastBackup is DateTime future && future > state.ServerNow) freshness = "Check server clock";
            _autoEnabled = state.AutomaticBackupEnabled; _stateKnown = true;
            _autoBackup.Text = _autoEnabled ? "Disable Auto Backup" : "Enable Auto Backup";
            _backupState.Text = $"Last recorded backup: {backup} · {freshness} · Auto: {(_autoEnabled ? "On (owner session)" : "Off")}";
            string attempt = state.AutomaticAttemptResult switch
            {
                "Failed" => "Failed — check backup permissions and storage",
                "Pending" => "Pending or interrupted — check status",
                "Verified" => "Verified",
                _ => "Not recorded"
            };
            if (state.AutomaticAttemptResult is "Failed" or "Pending")
                _backupState.Text = $"Auto backup: {(_autoEnabled ? "On" : "Off")} · Last attempt: {attempt} · Last recorded backup: {backup}";
            string details = $"Last automatic attempt (UTC): {state.LastAutomaticAttemptUtc?.ToString("MMM dd, yyyy HH:mm") ?? "Not recorded"} · {attempt}\nLast verified automatic backup (UTC): {state.LastAutomaticBackupUtc?.ToString("MMM dd, yyyy HH:mm") ?? "Not recorded"}";
            _tips.SetToolTip(_autoBackup, details);
            _tips.SetToolTip(_databaseState, _databaseState.Text + $"\nSQL Server: {state.ServerName} · Database creation (server time): {state.DatabaseCreated:MMM dd, yyyy HH:mm}");
            _tips.SetToolTip(_recoveryState, _recoveryState.Text + "\nHistory by database name may include older incarnations.");
            _tips.SetToolTip(_backupState, _backupState.Text + "\n" + details);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            if (!IsDisposed) { _stateKnown = false; _databaseState.Text = "Database status unavailable."; _recoveryState.Text = "Restore history unknown."; _backupState.Text = "Backup freshness unknown · Auto backup: unknown"; }
        }
    }

    private void UpdatePagination()
    {
        _count.Text = ThemedPaginationFooter.CountText(_entries.Count, _page, PageSize);
        _pageLabel.Text = $"{_page} / {PageCount}";
        _prev.Enabled = !IsBusy && _page > 1; _next.Enabled = !IsBusy && _page < PageCount; _size.Enabled = !IsBusy;
    }

    private void RenderHistory()
    {
        _page = Math.Clamp(_page, 1, PageCount);
        _grid.Rows.Clear();
        foreach (var entry in _entries.Skip((_page - 1) * PageSize).Take(PageSize))
        {
            string file = entry.ServerPath.Replace('\\', '/').Split('/').Last();
            int row = _grid.Rows.Add(entry.CreatedAt.ToString("MMM dd, yyyy HH:mm"), file, (entry.SizeBytes / 1048576m).ToString("N2"));
            _grid.Rows[row].Cells[1].ToolTipText = entry.ServerPath;
            _grid.Rows[row].Tag = entry.ServerPath;
        }
        _grid.ClearRowSelection(); UpdateSelection();
        _historyNote.Text = _entries.Count == 0 ? "No LiteraHub backup history found on this SQL Server." : $"Latest {_entries.Count} backups (up to 100). History does not guarantee file availability.";
        UpdatePagination();
    }

    private async Task BackupAsync()
    {
        if (IsBusy || IsDisposed) return;
        SetBusy(true);
        try
        {
            using var dialog = new DatabaseAuthorizationDialog("Confirm Database Backup", "Create a full, copy-only backup of the current database?", "Create Backup", _repository.CreateVerifiedBackupAsync);
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            _status.Text = "Backup verified. The file is stored on the SQL Server computer.";
            ThemedMessageDialog.ShowAlert(FindForm(), "Backup Created", "SQL Server verified the backup file:\n" + dialog.Result);
            await ReadHistoryAsync();
        }
        catch (Exception ex) { if (!IsDisposed) ShowError(ex); }
        finally { if (!IsDisposed) SetBusy(false); }
    }

    private async Task VerifyAsync()
    {
        if (IsBusy || IsDisposed) return;
        if (_grid.SelectedRows.Count != 1 || _grid.SelectedRows[0].Tag is not string path)
        { ThemedMessageDialog.ShowAlert(FindForm(), "Restore Points", "Select a backup first."); return; }
        SetBusy(true);
        try
        {
            using var dialog = new DatabaseAuthorizationDialog("Verify Restore Point", "Check that the selected backup is still readable and has valid checksums. This does not restore or replace any records.", "Verify Backup", password => _repository.VerifyExistingBackupAsync(path, password));
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            _status.Text = "Selected restore point verified. No database records were changed.";
            ThemedMessageDialog.ShowAlert(FindForm(), "Restore Point Verified", "The selected backup passed SQL Server verification.");
            await ReadHistoryAsync();
        }
        catch (Exception ex) { if (!IsDisposed) ShowError(ex); }
        finally { if (!IsDisposed) SetBusy(false); }
    }

    private async Task TestRestoreAsync()
    {
        if (IsBusy || IsDisposed || SelectedPath is not string path) return;
        SetBusy(true);
        try
        {
            using var dialog = new DatabaseAuthorizationDialog("Confirm Test Restore", "Restore the selected backup into a temporary database, check its schema and owner, then remove the temporary copy. Your live database will not be replaced.", "Test Restore", password => _repository.TestRestoreAsync(path, password));
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            _status.Text = "Test restore passed. The temporary copy was removed; live records were unchanged.";
            ThemedMessageDialog.ShowAlert(FindForm(), "Test Restore Passed", dialog.Result);
        }
        catch (Exception ex) { if (!IsDisposed) ShowError(ex); }
        finally { if (!IsDisposed) SetBusy(false); }
    }


    private async Task ToggleAutomaticBackupAsync()
    {
        if (IsBusy || IsDisposed || !_stateKnown) return;
        bool enable = !_autoEnabled;
        SetBusy(true);
        try
        {
            string action = enable ? "Enable Auto Backup" : "Disable Auto Backup";
            using var dialog = new DatabaseAuthorizationDialog(action,
                enable ? "Allow verified daily backups while the System Owner is signed in. No password is stored. Backups are retained until manually removed by the SQL administrator." : "Stop future automatic backups. Existing backup files remain intact.", action, password => _repository.SetAutomaticBackupAsync(enable, password));
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            _status.Text = dialog.Result;
            await ReadStateAsync();
        }
        catch (Exception ex) { if (!IsDisposed) ShowError(ex); }
        finally { if (!IsDisposed) SetBusy(false); }
    }

    private void LiveRestoreCoreClose(string title, string message, bool error)
    {
        ThemedMessageDialog.ShowAlert(FindForm(), title, message, error);
    }

    private async Task LiveRestoreAsync()
    {
        if (IsBusy || IsDisposed || SelectedPath is not string path) return;
        SetBusy(true);
        bool close = false;
        try
        {
            using var dialog = new DatabaseAuthorizationDialog("Confirm Database Restore",
                "Replace LiteraHub with the selected backup? Newer records and credentials may be lost. Close all other LiteraHub and SSMS sessions. A verified recovery backup is required. Reopen and sign in with the restored credentials.",
                "Restore Database", password => _repository.RestoreDatabaseAsync(path, password, "RESTORE"), "RESTORE");
            var result = dialog.ShowDialog(FindForm());
            if (result == DialogResult.Abort) { close = true; LiveRestoreCoreClose("Recovery Required", dialog.Result, true); return; }
            if (result != DialogResult.OK) return;
            close = true;
            LiveRestoreCoreClose("Database Restored", "LiteraHub was restored. Reopen the app and sign in with restored credentials. Auto backup is off until enabled again. Recovery backup:\n" + dialog.Result, false);
        }
        catch (Exception ex) { if (!IsDisposed) ShowError(ex); }
        finally
        {
            if (!IsDisposed) SetBusy(false);
            if (close) FindForm()?.Close();
        }
        await Task.CompletedTask;
    }

    private async Task FactoryResetAsync()
    {
        if (IsBusy || IsDisposed) return;
        SetBusy(true);
        bool completed = false;
        try
        {
            using var dialog = new DatabaseAuthorizationDialog("Confirm Factory Reset",
                "This deletes the LiteraHub database, including the System Owner account and all library records. Close all other LiteraHub instances and SSMS connections first. A verified SQL backup is required. Reopen LiteraHub for first-time setup.",
                "Factory Reset", password => _repository.FactoryResetAsync(password, "RESET"), "RESET");
            var result = dialog.ShowDialog(FindForm());
            if (result == DialogResult.Abort)
            {
                completed = true;
                ThemedMessageDialog.ShowAlert(FindForm(), "Recovery Required", dialog.Result, true);
                return;
            }
            if (result != DialogResult.OK) return;
            completed = true;
            ThemedMessageDialog.ShowAlert(FindForm(), "Factory Reset Completed", "LiteraHub was removed. Reopen the application to initialize the same database and set up a new System Owner. Keep this recovery backup safe:\n" + dialog.Result);
        }
        catch (Exception ex) { if (!IsDisposed) ShowError(ex); }
        finally
        {
            if (!IsDisposed) SetBusy(false);
            if (completed) FindForm()?.Close();
        }
    }

    private void ShowError(Exception ex)
    {
        System.Diagnostics.Debug.WriteLine(ex);
        ThemedMessageDialog.ShowAlert(FindForm(), "Database Management", ex is InvalidOperationException or UnauthorizedAccessException ? ex.Message : "SQL Server could not complete the request. Check backup folder access, database permissions and server availability. A backup file may already exist if verification failed.", true);
    }

    private void Arrange()
    {
        if (_arranging || IsDisposed) return; _arranging = true;
        try
        {
            int width = Math.Max(1, _body.ClientSize.Width), pad = 16, gap = 12;
            int columns = width >= 780 ? 3 : 1, cardHeight = 264;
            int stateHeight = 140, cardTop = stateHeight + gap;
            _stateCard.SetBounds(0, 0, width, stateHeight);
            int sy = _stateCard.ArrangeHeading(width, pad), sw = Math.Max(1, width - 2 * pad);
            _databaseState.SetBounds(pad, sy, sw, 26);
            _recoveryState.SetBounds(pad, sy + 28, sw, 26);
            _backupState.SetBounds(pad, sy + 56, sw, 26);
            var cards = new[] { _actions, _restoreCard, _resetCard };
            for (int i = 0; i < cards.Length; i++)
            {
                int col = i % columns, row = i / columns;
                int left = col * (width + gap) / columns, right = (col + 1) * (width + gap) / columns - gap;
                cards[i].SetBounds(left, cardTop + row * (cardHeight + gap), Math.Max(1, right - left), cardHeight);
                cards[i].ArrangeHeading(cards[i].Width, pad);
            }
            int aw = Math.Max(1, _actions.Width - pad * 2), rw = Math.Max(1, _restoreCard.Width - pad * 2), zw = Math.Max(1, _resetCard.Width - pad * 2);
            _note.SetBounds(pad, 48, aw, 76); _autoBackup.SetBounds(pad, cardHeight - pad - 88, aw, 40); _backup.SetBounds(pad, cardHeight - pad - 40, aw, 40);
            _restoreNote.SetBounds(pad, 48, rw, 60);
            _verify.SetBounds(pad, cardHeight - pad - 136, rw, 40); _testRestore.SetBounds(pad, cardHeight - pad - 88, rw, 40); _liveRestore.SetBounds(pad, cardHeight - pad - 40, rw, 40);
            _resetNote.SetBounds(pad, 48, zw, 82); _reset.SetBounds(pad, cardHeight - pad - 40, zw, 40);
            int top = cardTop + ((cards.Length + columns - 1) / columns) * (cardHeight + gap);
            _history.SetBounds(0, top, width, Math.Max(284, _scroll.ClientSize.Height - top));
            int y = _history.ArrangeHeading(width, pad), w = Math.Max(1, width - pad * 2);
            _refresh.SetBounds(Math.Max(pad, width - pad - 36), pad, 36, 32); _refresh.BringToFront();
            _historyNote.SetBounds(pad, y, w, 24);
            _status.SetBounds(pad, y + 26, w, 32);
            _grid.SetBounds(pad, y + 60, w, Math.Max(1, _history.Height - y - 60 - pad - 30));
            _selection.SetBounds(pad, _history.Height - pad - 26, w, 26);
            _verify.BringToFront(); _testRestore.BringToFront(); _liveRestore.BringToFront(); _autoBackup.BringToFront();
            _body.Height = _history.Bottom; _scroll.RefreshMetrics();
            if (_body.ClientSize.Width != width && IsHandleCreated) BeginInvoke(new Action(Arrange));
        }
        finally { _arranging = false; }
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme(); var c = Theme.Colors;
        _body.BackColor = c.Background;
        foreach (var label in new[] { _note, _status, _historyNote, _restoreNote, _resetNote, _selection, _databaseState, _recoveryState, _backupState }) { label.BackColor = c.Surface; label.ForeColor = c.TextMuted; label.Font = Theme.Body; }
        _backup.Font = _refresh.Font = _verify.Font = _testRestore.Font = _reset.Font = _liveRestore.Font = _autoBackup.Font = Theme.BodyStrong;
        _selection.ForeColor = c.Accent;
        _count.Font = _pageLabel.Font = Theme.Body; _rowsLabel.Font = Theme.Caption;
        _count.ForeColor = _rowsLabel.ForeColor = c.TextMuted; _pageLabel.ForeColor = c.Text;
        _prev.Font = _next.Font = Theme.BodyStrong;
        SemanticActionStyle.Apply(_prev, SemanticAction.Neutral); SemanticActionStyle.Apply(_next, SemanticAction.Neutral); _size.ApplyTheme();
        if (_grid.Columns.Count > 2) { _grid.Columns[2].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter; _grid.Columns[2].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
        SemanticActionStyle.Apply(_verify, SemanticAction.Neutral);
        SemanticActionStyle.Apply(_testRestore, SemanticAction.Neutral);
        SemanticActionStyle.Apply(_liveRestore, SemanticAction.Cancel);
        SemanticActionStyle.Apply(_autoBackup, SemanticAction.Neutral);
        SemanticActionStyle.Apply(_reset, SemanticAction.Cancel);
        SemanticActionStyle.Apply(_backup, SemanticAction.Accent); SemanticActionStyle.Apply(_refresh, SemanticAction.Neutral);
    }
}
