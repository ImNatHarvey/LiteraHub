using System.Globalization;
using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class LibraryConfigurationPage : ThemedUserControl
{
    private sealed record Field(LibraryPolicyField Policy, Label Caption, Control Input, Label View, ThemedSlider? Slider, Label? Help);
    private readonly LibraryConfigurationRepository _repository;
    private readonly IPermissionService _permissions;
    private readonly DetailsPageHeader _header = new() { AlignBackToRightEdge = true };
    private readonly DetailsActionFooter _footer = new() { UseStudentSizing = true };
    private readonly CenteredIconButton _primary = new() { Text = "Edit", IconChar = IconChar.Edit, IconSize = 16 };
    private readonly CenteredIconButton _cancel = new() { Text = "Cancel", TextOnly = true };
    private readonly CenteredIconButton _preset = new() { Text = "Use Preset", IconChar = IconChar.Cog, IconSize = 16 };
    private readonly Button _unused = new() { Visible = false };
    private readonly ScrollHost _scroll = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _body = new() { Margin = Padding.Empty, Height = 1 };
    private readonly List<(ThemedSectionCard Card, List<Field> Fields, Label Note)> _cards = new();
    private readonly Dictionary<string, Field> _fields = new(StringComparer.Ordinal);
    private Dictionary<string, string>? _baseline;
    private bool _arranging, _busy, _editing, _sync;
    private readonly DatabaseManagementPage _database;
    private readonly CenteredIconButton _policiesTab = new() { Text = "Library Policies", IconChar = IconChar.Cog, IconSize = 16, Width = 200, Height = 48, Margin = new Padding(0, 0, 8, 0) };
    private readonly CenteredIconButton _databaseTab = new() { Text = "Database Management", IconChar = IconChar.Database, IconSize = 16, Width = 220, Height = 48, Margin = Padding.Empty };
    private bool _showDatabase;
    public bool IsBusy => _busy || _database.IsBusy;

    public LibraryConfigurationPage(LibraryConfigurationRepository repository, IPermissionService permissions, Action back, bool embedded = false)
    {
        AutoScroll = false; _repository = repository; _permissions = permissions; _database = new DatabaseManagementPage(repository);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = embedded ? new Padding(16, 0, 16, 16) : new Padding(16), ColumnCount = 1, RowCount = 4 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, embedded ? 0 : 98)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, embedded ? 0 : 60)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        _header.HeadingText = "Library Configuration"; _header.SubtitleText = "Loading institutional circulation policies…";
        var tabs = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        tabs.Controls.AddRange(new Control[] { _policiesTab, _databaseTab });
        var content = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        content.Controls.Add(_database); content.Controls.Add(_scroll); _database.Visible = false;
        root.Controls.Add(_header, 0, 0); root.Controls.Add(tabs, 0, 1); root.Controls.Add(content, 0, 2); root.Controls.Add(_footer, 0, 3); Controls.Add(root);
        if (embedded) { _header.Visible = false; tabs.Visible = false; }
        _database.BusyChanged += (_, _) => { _policiesTab.Enabled = _databaseTab.Enabled = !IsBusy; _header.BackEnabled = !IsBusy; };
        _policiesTab.Click += (_, _) => SelectTab(false);
        _databaseTab.Click += (_, _) => SelectTab(true);
        void SelectTab(bool database)
        {
            if (IsBusy || _showDatabase == database || !ConfirmDiscard()) return;
            if (_editing && _baseline != null) { SetValues(_baseline); _editing = false; UpdateState(); }
            _showDatabase = database;
            _scroll.Visible = !database; _database.Visible = database; _footer.Visible = !database;
            root.RowStyles[3].Height = database ? 0 : 60;
            _header.SubtitleText = database ? "Database maintenance · System Owner only." : "Institutional policies · System Owner only. Select Edit to make changes.";
            ApplyTheme();
            if (database) _ = _database.RefreshAsync(); else Arrange();
        }
        _scroll.SetContent(_body);
        _footer.Controls.AddRange(new Control[] { _primary, _cancel, _preset, _unused });
        _footer.Configure(_unused, _preset, _primary, _cancel, () => false);
        _header.BackRequested += (_, _) => { if (!IsBusy && ConfirmDiscard()) back(); };
        _cancel.Click += (_, _) => { if (!_busy && _baseline != null) { SetValues(_baseline); _editing = false; UpdateState(); } };
        _primary.Click += async (_, _) => { if (_busy) return; if (_baseline == null) { await LoadAsync(); return; } if (!_editing) { _editing = true; UpdateState(); } else await SaveAsync(); };
        _preset.Click += (_, _) => ApplyPreset();
        foreach (var group in LibraryPolicy.Fields.GroupBy(f => f.Group))
        {
            var icon = group.Key switch { "Borrowing & Inventory" => IconChar.BookOpen, "Requests & Renewals" => IconChar.SyncAlt, _ => IconChar.Coins };
            var card = new ThemedSectionCard(new Label { Text = group.Key, UseMnemonic = false }, icon);
            var fields = new List<Field>();
            foreach (var policy in group)
            {
                var caption = new Label { Text = FriendlyLabel(policy), TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
                Control input = policy.Toggle ? new ThemedFilterDropdown(new[] { "No", "Yes" }) : new ThemedTextField { MaxLength = 20 };
                input.AccessibleName = FriendlyLabel(policy);
                var view = new Label { AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 8, 0), TabStop = false };
                view.Paint += (_, e) => { using var pen = new Pen(Theme.Colors.Border); e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, view.Width - 1), Math.Max(0, view.Height - 1)); };
                ThemedSlider? slider = null;
                // Integer policies have convenient common ranges. Exact input remains available
                // for every allowed value, including values above the usual slider range.
                if (!policy.Toggle && !IsMoney(policy.Key))
                {
                    int minimum = policy.Key == "FineGraceDays" ? 0 : 1;
                    int maximum = policy.Key switch { "LoanDays" => 30, "MaxActiveLoans" => 10, "RequestPendingDays" => 30, "ReservationPickupHours" => 168, "MaxRenewals" => 5, "RenewalDays" => 30, _ => 30 };
                    slider = new ThemedSlider { Minimum = minimum, Maximum = maximum, SmallChange = 1, LargeChange = 1, AccessibleName = policy.Label + " slider" };
                }
                var help = policy.Toggle ? new Label { Text = PolicyHelp(policy.Key), UseMnemonic = false, TextAlign = ContentAlignment.TopLeft } : null;
                var field = new Field(policy, caption, input, view, slider, help);
                if (slider != null && input is ThemedTextField text)
                {
                    slider.ValueChanged += (_, _) => { if (!_sync && _editing) { _sync = true; try { text.Text = slider.Value.ToString(CultureInfo.InvariantCulture); } finally { _sync = false; } } };
                    text.TextChanged += (_, _) => SyncSlider(field);
                }
                fields.Add(field); _fields.Add(policy.Key, field); card.AddFields(caption, input, view);
                if (slider != null) card.AddFields(slider);
                if (help != null) card.AddFields(help);
            }
            string noteText = group.Key switch
            {
                "Borrowing & Inventory" => "Existing loan deadlines stay unchanged.",
                "Requests & Renewals" => "Existing request and pickup deadlines stay unchanged.",
                _ => "Fine rates apply to new loans. A zero rate or cap disables fines."
            };
            var note = new Label { Text = noteText, UseMnemonic = false, TextAlign = ContentAlignment.TopLeft };
            card.AddFields(note); _cards.Add((card, fields, note)); _body.Controls.Add(card);
        }
        _body.Resize += (_, _) => Arrange(); _scroll.Resize += (_, _) => Arrange();
        UpdateState(); ApplyTheme(); Arrange();
    }
    private static string FriendlyLabel(LibraryPolicyField field) => field.Key switch
    {
        "BlockOverdueBorrowing" => "Block borrowing if books are overdue?",
        "ConditionalLendingEnabled" => "Allow borrowing of worn books?",
        "AutoAllocateReservations" => "Auto-reserve books in queue order?",
        "FineBlockOutstanding" => "Block borrowing if fines are unpaid?",
        _ => field.Label
    };
    private static string PolicyHelp(string key) => key switch
    {
        "BlockOverdueBorrowing" => "Yes: return overdue books before new loans or reservations.",
        "ConditionalLendingEnabled" => "Yes: only assessed, safe copies with student consent.",
        "AutoAllocateReservations" => "Yes: reserve for eligible students in order while staff maintenance runs.",
        "FineBlockOutstanding" => "Yes: settle outstanding fines before borrowing.",
        _ => string.Empty
    };
    private static bool IsMoney(string key) => key is "FineDailyRate" or "FineCap";
    private void SyncSlider(Field field)
    {
        if (_sync || field.Slider is not ThemedSlider slider || field.Input is not ThemedTextField input) return;
        int limit = field.Policy.Maximum > 0 ? field.Policy.Maximum : 3650;
        if (!int.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < slider.Minimum || value > limit) return;
        _sync = true;
        try { if (value > slider.Maximum) slider.Maximum = value; slider.Value = value; }
        finally { _sync = false; }
    }
    public bool ConfirmLeave() => !IsBusy && ConfirmDiscard();
    private bool ConfirmDiscard() => !_editing || ThemedMessageDialog.Confirm(FindForm(), "Discard Changes", "Leave without saving changes to library policies?", false, "Discard");
    private void SetValues(IReadOnlyDictionary<string, string> values)
    {
        foreach (var field in _fields.Values)
        {
            string value = values[field.Policy.Key];
            if (field.Input is ThemedFilterDropdown dropdown) dropdown.SetOptions(new[] { "No", "Yes", "Invalid — select a value" }, value == "0" ? 0 : value == "1" ? 1 : 2);
            else ((ThemedTextField)field.Input).Text = value;
            SyncSlider(field);
            field.View.Text = field.Policy.Toggle ? (value == "0" ? "No" : value == "1" ? "Yes" : "Invalid setting") : IsMoney(field.Policy.Key) && decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal money) ? "₱" + money.ToString("0.00", CultureInfo.InvariantCulture) : value;
        }
    }
    private void ApplyPreset()
    {
        if (!_editing || _busy || !_permissions.Can(RolePermission.LibraryConfigurationEdit)) return;
        if (!ThemedMessageDialog.Confirm(FindForm(), "Use Suggested Preset", "Fill in a suggested starting policy: 7-day loans, 3 books, 48-hour pickup, one 7-day renewal, and ₱5 per overdue day after 1 grace day (₱100 cap). Review before saving. This is not an official school policy.", false, "Use Preset")) return;
        SetValues(new Dictionary<string, string>(StringComparer.Ordinal) { ["LoanDays"] = "7", ["MaxActiveLoans"] = "3", ["ConditionalLendingEnabled"] = "0", ["RequestPendingDays"] = "7", ["ReservationPickupHours"] = "48", ["MaxRenewals"] = "1", ["RenewalDays"] = "7", ["AutoAllocateReservations"] = "0", ["FineDailyRate"] = "5.00", ["FineGraceDays"] = "1", ["FineCap"] = "100.00", ["FineBlockOutstanding"] = "0", ["BlockOverdueBorrowing"] = "1" });
    }
    protected override async void OnLoad(EventArgs e) { base.OnLoad(e); await LoadAsync(); }
    private void UpdateState()
    {
        bool editAllowed = _baseline != null && _permissions.Can(RolePermission.LibraryConfigurationEdit);
        _header.BackEnabled = !IsBusy; _policiesTab.Enabled = _databaseTab.Enabled = !IsBusy;
        _primary.Text = _baseline == null ? "Retry" : _editing ? "Save Changes" : "Edit";
        _primary.IconChar = _baseline == null ? IconChar.SyncAlt : _editing ? IconChar.Save : IconChar.Edit;
        _primary.Visible = _baseline == null || editAllowed; _primary.Enabled = !_busy;
        _preset.Visible = _editing && editAllowed; _preset.Enabled = !_busy;
        _cancel.Visible = _editing; _cancel.Enabled = !_busy;
        foreach (var field in _fields.Values)
        {
            bool editable = _editing && editAllowed;
            field.View.Visible = !editable; field.Input.Visible = editable; field.Input.Enabled = editable && !_busy;
            if (field.Slider != null) { field.Slider.Visible = editable; field.Slider.Enabled = editable && !_busy; }
        }
        _footer.ArrangeActions(); ApplyTheme(); Arrange();
    }
    private async Task LoadAsync()
    {
        if (_busy || IsDisposed) return; _busy = true; _editing = false; _baseline = null; UpdateState();
        try
        {
            var values = await _repository.GetAsync(); if (IsDisposed) return;
            SetValues(values); _baseline = values;
            _header.SubtitleText = "Institutional policies · System Owner only. Select Edit to make changes.";
        }
        catch (Exception ex) { if (!IsDisposed) { _header.SubtitleText = "Unable to load policies. Select Retry."; Error(ex); } }
        finally { if (!IsDisposed) { _busy = false; UpdateState(); } }
    }
    private async Task SaveAsync()
    {
        if (_busy || !_editing || _baseline == null || !_permissions.Can(RolePermission.LibraryConfigurationEdit)) return;
        try
        {
            var values = _fields.ToDictionary(x => x.Key, x => x.Value.Input is ThemedFilterDropdown dropdown ? dropdown.SelectedIndex.ToString(CultureInfo.InvariantCulture) : ((ThemedTextField)x.Value.Input).Text, StringComparer.Ordinal);
            var validated = LibraryPolicy.Validate(values);
            if (!ThemedMessageDialog.Confirm(FindForm(), "Save Library Policies", "Apply these institutional policies? Existing loan deadlines and assessed fines are not rewritten.", false, "Save")) return;
            _busy = true; UpdateState(); bool changed = await _repository.SaveAsync(_baseline, validated);
            if (IsDisposed) return;
            _busy = false; await LoadAsync();
            if (!IsDisposed && _baseline != null) CatalogActionFeedback.Notify(this, changed ? "Library policies saved." : "No policy changes required.");
        }
        catch (Exception ex) { if (!IsDisposed) Error(ex); }
        finally { if (!IsDisposed) { _busy = false; UpdateState(); } }
    }
    private void Error(Exception ex)
    {
        System.Diagnostics.Debug.WriteLine(ex);
        ThemedMessageDialog.ShowAlert(FindForm(), "Library Configuration", ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException ? ex.Message : "Unable to complete the operation. Reopen the module to verify current settings before retrying.", true);
    }
    private void Arrange()
    {
        if (_arranging || IsDisposed) return; _arranging = true;
        try
        {
            for (int pass = 0; pass < 3; pass++)
            {
                int width = Math.Max(1, _body.ClientSize.Width); var metrics = new ResponsiveSectionLayout(width, minimumCardWidth: 300);
                var heights = _cards.Select(c => metrics.Padding * 2 + 32 + c.Fields.Count * 65 + c.Fields.Count(f => f.Help != null) * 34 + 40).ToArray();
                _body.Height = metrics.Place(_cards.Select(c => c.Card).ToArray(), heights, _scroll.ClientSize.Height);
                foreach (var item in _cards)
                {
                    int pad = metrics.Padding, w = Math.Max(1, item.Card.Width - 2 * pad), y = item.Card.ArrangeHeading(item.Card.Width, pad);
                    foreach (var field in item.Fields)
                    {
                        field.Caption.SetBounds(pad, y, w, 21); field.View.SetBounds(pad, y + 21, w, 40);
                        if (field.Slider != null && w >= 180) { field.Slider.Visible = _editing && field.Input.Visible; int inputWidth = 84; field.Slider.SetBounds(pad, y + 21, w - inputWidth - 8, 40); field.Input.SetBounds(pad + w - inputWidth, y + 21, inputWidth, 40); }
                        else { field.Input.SetBounds(pad, y + 21, w, 40); if (field.Slider != null) field.Slider.Visible = false; }
                        y += 65;
                        if (field.Help != null) { field.Help.SetBounds(pad, y - 2, w, 34); y += 34; }
                    }
                    item.Note.SetBounds(pad, y + 4, w, 36);
                }
                _scroll.RefreshMetrics(); if (_body.ClientSize.Width == width) break;
            }
        }
        finally { _arranging = false; }
    }
    protected override void ApplyTheme()
    {
        base.ApplyTheme();
        _policiesTab.Font = _databaseTab.Font = Theme.BodyStrong;
        SemanticActionStyle.Apply(_policiesTab, _showDatabase ? SemanticAction.Neutral : SemanticAction.Accent);
        SemanticActionStyle.Apply(_databaseTab, _showDatabase ? SemanticAction.Accent : SemanticAction.Neutral); var c = Theme.Colors; _body.BackColor = c.Background; _header.ApplyTheme();
        foreach (var item in _cards)
        {
            foreach (var field in item.Fields) { field.Caption.Font = Theme.Body; field.Caption.ForeColor = c.Text; field.Caption.BackColor = c.Surface; field.View.Font = Theme.BodyStrong; field.View.BackColor = c.SurfaceAlt; field.View.ForeColor = c.Text; if (field.Help != null) { field.Help.Font = Theme.Caption; field.Help.ForeColor = c.TextMuted; field.Help.BackColor = c.Surface; } if (field.Slider != null) { field.Slider.BackColor = c.Surface; field.Slider.Invalidate(); } }
            item.Note.Font = Theme.Caption; item.Note.ForeColor = c.TextMuted; item.Note.BackColor = c.Surface;
        }
        _primary.Font = _cancel.Font = _preset.Font = Theme.BodyStrong;
        SemanticActionStyle.Apply(_primary, _baseline == null ? SemanticAction.Neutral : _editing ? SemanticAction.Accent : SemanticAction.Positive);
        SemanticActionStyle.Apply(_cancel, SemanticAction.Cancel); SemanticActionStyle.Apply(_preset, SemanticAction.Neutral);
    }
}
