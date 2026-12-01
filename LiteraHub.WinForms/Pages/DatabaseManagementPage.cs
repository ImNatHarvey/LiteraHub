using FontAwesome.Sharp;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class DatabaseManagementPage : ThemedUserControl
{
    private readonly LibraryConfigurationRepository _repository;
    private readonly Label _note = new() { Text = "Create a SQL database backup in the server's backup folder. Backups contain private library data; restrict access to the folder.", UseMnemonic = false };
    private readonly Label _status = new() { Text = "Restore and reset are not enabled in this build.", UseMnemonic = false };
    private readonly Label _historyNote = new() { Text = "Latest 100 backup history records. A history record does not guarantee that the file still exists or can be restored.", UseMnemonic = false };
    private readonly CenteredIconButton _backup = new() { Text = "Create Backup", IconChar = IconChar.Database, IconSize = 16 };
    private readonly CenteredIconButton _verify = new() { Text = "Verify Selected", IconChar = IconChar.Check, IconSize = 16 };
    private readonly CenteredIconButton _refresh = new() { Text = "Refresh History", IconChar = IconChar.SyncAlt, IconSize = 16 };
    private readonly ThemedDataGridView _grid = new() { Dock = DockStyle.None, ReadOnlyDisplayMode = false };
    private readonly ThemedSectionCard _actions;
    private readonly ThemedSectionCard _history;
    private readonly ScrollHost _scroll = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _body = new() { Height = 1 };
    private bool _arranging;
    public bool IsBusy { get; private set; }
    public event EventHandler? BusyChanged;

    public DatabaseManagementPage(LibraryConfigurationRepository repository)
    {
        _repository = repository;
        Dock = DockStyle.Fill;
        _actions = new ThemedSectionCard(new Label { Text = "Database Backup" }, IconChar.Database);
        _history = new ThemedSectionCard(new Label { Text = "Backup History" }, IconChar.History);
        _actions.AddFields(_note, _status, _backup, _refresh, _verify);
        _history.AddFields(_historyNote, _grid);
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Created (Server Time)", FillWeight = 28, MinimumWidth = 145, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Backup File", FillWeight = 52, MinimumWidth = 140, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Size (MB)", FillWeight = 20, MinimumWidth = 85, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleCenter } });
        _grid.Columns[2].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _body.Controls.AddRange(new Control[] { _actions, _history });
        _scroll.SetContent(_body); Controls.Add(_scroll);
        _backup.Click += async (_, _) => await BackupAsync();
        _refresh.Click += async (_, _) => await RefreshAsync();
        _verify.Click += async (_, _) => await VerifyAsync();
        _body.Resize += (_, _) => Arrange(); _scroll.Resize += (_, _) => Arrange();
        ApplyTheme(); Arrange();
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy; _backup.Enabled = _refresh.Enabled = _verify.Enabled = !busy;
        BusyChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RefreshAsync()
    {
        if (IsBusy || IsDisposed) return;
        SetBusy(true); _grid.Rows.Clear();
        try { await ReadHistoryAsync(); }
        catch (Exception ex) { if (!IsDisposed) { _historyNote.Text = "Unable to read backup history."; ShowError(ex); } }
        finally { if (!IsDisposed) SetBusy(false); }
    }

    private async Task ReadHistoryAsync()
    {
        var entries = await _repository.GetBackupHistoryAsync();
        if (IsDisposed) return;
        _grid.Rows.Clear();
        foreach (var entry in entries)
        {
            string file = entry.ServerPath.Replace('\\', '/').Split('/').Last();
            int row = _grid.Rows.Add(entry.CreatedAt.ToString("MMM dd, yyyy HH:mm"), file, (entry.SizeBytes / 1048576m).ToString("N2"));
            _grid.Rows[row].Cells[1].ToolTipText = entry.ServerPath;
            _grid.Rows[row].Tag = entry.ServerPath;
        }
        _historyNote.Text = entries.Count == 0 ? "No LiteraHub backup history found on this SQL Server." : $"Showing {entries.Count} recent backups. History does not guarantee file availability.";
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
            int width = Math.Max(1, _body.ClientSize.Width), pad = 16;
            _actions.SetBounds(0, 0, width, 208);
            int y = _actions.ArrangeHeading(width, pad), w = Math.Max(1, width - 2 * pad);
            _note.SetBounds(pad, y, w, 54); _status.SetBounds(pad, y + 58, w, 38);
            int buttonWidth = Math.Max(1, Math.Min(190, (w - 16) / 3));
            _backup.SetBounds(pad, y + 104, buttonWidth, 40); _refresh.SetBounds(pad + buttonWidth + 8, y + 104, buttonWidth, 40);
            _verify.SetBounds(pad + 2 * (buttonWidth + 8), y + 104, buttonWidth, 40);
            _history.SetBounds(0, 220, width, Math.Max(260, _scroll.ClientSize.Height - 220));
            y = _history.ArrangeHeading(width, pad);
            _historyNote.SetBounds(pad, y, w, 44); _grid.SetBounds(pad, y + 48, w, Math.Max(1, _history.Height - y - 48 - pad));
            _body.Height = _history.Bottom; _scroll.RefreshMetrics();
        }
        finally { _arranging = false; }
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme(); var c = Theme.Colors;
        _body.BackColor = c.Background;
        foreach (var label in new[] { _note, _status, _historyNote }) { label.BackColor = c.Surface; label.ForeColor = c.TextMuted; label.Font = Theme.Body; }
        _backup.Font = _refresh.Font = _verify.Font = Theme.BodyStrong;
        if (_grid.Columns.Count > 2) { _grid.Columns[2].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter; _grid.Columns[2].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; }
        SemanticActionStyle.Apply(_verify, SemanticAction.Neutral);
        SemanticActionStyle.Apply(_backup, SemanticAction.Accent); SemanticActionStyle.Apply(_refresh, SemanticAction.Neutral);
    }
}
