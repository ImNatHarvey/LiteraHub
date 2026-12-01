using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Data.Repositories;
using LiteraHub.Services.Students;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

/// <summary>Student-owned profile with the existing student details and account-security editors.</summary>
public sealed class StudentProfilePage : ThemedUserControl
{
    private readonly IProfileService _profile;
    private readonly StudentPortalRepository _portal;
    private readonly Panel _host = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TableLayoutPanel _layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
    private readonly Panel _heading = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(Space.L, Space.L, Space.L, 0) };
    private readonly Label _title = new() { Text = "Profile & Settings", UseMnemonic = false, Dock = DockStyle.Top, Height = 46, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _subtitle = new() { Text = "Manage your personal information, account and security.", Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleLeft };
    private readonly FlowLayoutPanel _tabs = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(Space.L, 0, Space.L, 0), WrapContents = false };
    private readonly CenteredIconButton _personal = Tab("Personal Information", IconChar.UserGraduate);
    private readonly CenteredIconButton _security = Tab("Account & Security", IconChar.Lock);
    private readonly Label _loading = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = "Loading your personal information…" };
    private readonly CenteredIconButton _retry = Tab("Try Again", IconChar.SyncAlt);
    private Control? _content;
    private bool _loadingData, _personalSelected = true, _started;
    public bool IsBusy => _loadingData || _content is StudentDetailsPage { IsBusy: true } || _content is ProfilePage { IsBusy: true };
    public bool HasUnsavedChanges => _content is StudentDetailsPage { IsEditing: true };
    public event EventHandler? UsernameChanged;

    public StudentProfilePage(IProfileService profile, StudentPortalRepository portal)
    {
        _profile = profile; _portal = portal;
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 98));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _heading.Controls.Add(_subtitle); _heading.Controls.Add(_title);
        _tabs.Controls.AddRange(new Control[] { _personal, _security });
        _layout.Controls.Add(_heading, 0, 0); _layout.Controls.Add(_tabs, 0, 1); _layout.Controls.Add(_host, 0, 2);
        Controls.Add(_layout);
        _personal.Click += async (_, _) => { if (!_personalSelected || _content is null) await SwitchAsync(true); };
        _security.Click += async (_, _) => { if (_personalSelected) await SwitchAsync(false); };
        _retry.Click += async (_, _) => await SwitchAsync(true, true);
        Load += async (_, _) => { if (!_started) { _started = true; await SwitchAsync(true, true); } };
        ApplyTheme();
    }

    private static CenteredIconButton Tab(string text, IconChar icon) => new()
    {
        Text = text, IconChar = icon, IconSize = 16, Width = 216, Height = 48,
        FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Margin = new Padding(0, 0, Space.S, 0), UseMnemonic = false
    };

    public bool ConfirmLeave()
    {
        if (IsBusy) return false;
        return !HasUnsavedChanges || ThemedMessageDialog.Confirm(FindForm(), "Discard Changes",
            "Discard your unsaved personal information changes?", true, "Discard");
    }

    private void ReplaceContent(Control? next)
    {
        _host.SuspendLayout();
        try
        {
            if (_content is not null) { _host.Controls.Remove(_content); _content.Dispose(); }
            _host.Controls.Clear(); _content = next;
            if (next is not null) { next.Dock = DockStyle.Fill; _host.Controls.Add(next); }
        }
        finally { _host.ResumeLayout(true); }
    }

    private async Task SwitchAsync(bool personal, bool force = false)
    {
        if (IsDisposed || Disposing || _loadingData || (!force && !ConfirmLeave())) return;
        _loadingData = true; _personalSelected = personal; UpdateTabs();
        try
        {
            if (!personal)
            {
                var account = new ProfilePage(_profile, studentMode: true, embedded: true);
                account.UsernameChanged += (_, _) => UsernameChanged?.Invoke(this, EventArgs.Empty);
                ReplaceContent(account);
                return;
            }
            _loading.Text = "Loading your personal information…";
            ReplaceContent(null); _host.Controls.Add(_loading);
            var student = await _portal.GetOwnDetailsAsync();
            if (IsDisposed || Disposing) return;
            if (student is null) { ShowLoadError("Your student record is unavailable. Sign in again or contact the library."); return; }
            var editor = new StudentDetailsPage(new StudentSelfService(_portal, student), student, false, null, selfService: true);
            // The shared editor raises BackRequested on successful save. Reload a fresh snapshot
            // after its save handler has completed, returning to read-only mode.
            editor.BackRequested += (_, _) =>
            {
                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke((Action)(async () => await SwitchAsync(true, true)));
            };
            ReplaceContent(editor);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex.GetType().Name);
            if (!IsDisposed && !Disposing) ShowLoadError("Unable to load your personal information. Please try again.");
        }
        finally { _loadingData = false; if (!IsDisposed && !Disposing) UpdateTabs(); }
    }

    private void ShowLoadError(string message)
    {
        ReplaceContent(null);
        _loading.Text = message;
        _retry.Dock = DockStyle.Bottom;
        _host.Controls.Add(_loading); _host.Controls.Add(_retry);
    }

    private void UpdateTabs()
    {
        var c = Theme.Colors;
        foreach (var (button, selected) in new[] { (_personal, _personalSelected), (_security, !_personalSelected) })
        {
            button.Enabled = !_loadingData; button.Font = Theme.BodyStrong;
            button.BackColor = selected ? c.Accent : c.Surface;
            button.ForeColor = button.IconColor = selected ? c.OnAccent : c.Text;
            button.FlatAppearance.BorderSize = selected ? 0 : 1;
            button.FlatAppearance.BorderColor = c.Border;
            button.FlatAppearance.MouseOverBackColor = selected ? ControlPaint.Light(c.Accent, .08f) : c.SurfaceAlt;
            button.FlatAppearance.MouseDownBackColor = selected ? ControlPaint.Dark(c.Accent, .08f) : c.AccentSoft;
            button.Invalidate();
        }
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme(); var c = Theme.Colors;
        _layout.BackColor = _host.BackColor = _heading.BackColor = _tabs.BackColor = c.Background;
        _title.Font = Theme.Title; _title.ForeColor = c.Text;
        _subtitle.Font = Theme.Body; _subtitle.ForeColor = c.TextMuted;
        _loading.Font = Theme.Body; _loading.ForeColor = c.TextMuted; _loading.BackColor = c.Background;
        _retry.Font = Theme.BodyStrong; SemanticActionStyle.Apply(_retry, SemanticAction.Neutral);
        UpdateTabs();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _loading.Dispose(); _retry.Dispose(); }
        base.Dispose(disposing);
    }
}
