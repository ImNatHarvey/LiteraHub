using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class StaffSettingsPage : ThemedUserControl
{
    private readonly IProfileService _profile;
    private readonly LibraryConfigurationRepository? _repository;
    private readonly IPermissionService _permissions;
    private readonly Panel _host = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Label _title = new() { Text = "Profile & Settings", UseMnemonic = false, Dock = DockStyle.Top, Height = 46, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _subtitle = new() { Text = "Manage your account and security.", Dock = DockStyle.Top, Height = 28 };
    private readonly CenteredIconButton[] _tabs = { Tab("Account & Security", IconChar.Lock), Tab("Library Configuration", IconChar.Cog), Tab("Database Management", IconChar.Database) };
    private Control? _content;
    private int _selected;
    public event EventHandler? UsernameChanged;
    public bool IsBusy => _content is ProfilePage { IsBusy: true } || _content is LibraryConfigurationPage { IsBusy: true } || _content is DatabaseManagementPage { IsBusy: true };
    private bool OwnerAccess => _repository is not null && _permissions.Can(RolePermission.LibraryConfigurationView);
    public StaffSettingsPage(IProfileService profile, LibraryConfigurationRepository? repository, IPermissionService permissions)
    {
        AutoScroll = false; _host.AutoScroll = false;
        _profile = profile; _repository = repository; _permissions = permissions;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 98)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Space.L, Space.L, Space.L, 0), Margin = Padding.Empty };
        heading.Controls.Add(_subtitle); heading.Controls.Add(_title);
        var strip = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(Space.L, 0, Space.L, 0), Margin = Padding.Empty, WrapContents = false };
        for (int i = 0; i < _tabs.Length; i++) { int index = i; strip.Controls.Add(_tabs[i]); _tabs[i].Click += (_, _) => Switch(index); }
        strip.Resize += (_, _) =>
        {
            int count = OwnerAccess ? 3 : 1;
            int width = Math.Max(1, Math.Min(216, (strip.ClientSize.Width - strip.Padding.Horizontal - count * 8) / count));
            foreach (var tab in _tabs) tab.Width = width;
        };
        root.Controls.Add(heading, 0, 0); root.Controls.Add(strip, 0, 1); root.Controls.Add(_host, 0, 2); Controls.Add(root);
        Switch(0); ApplyTheme();
    }
    private static CenteredIconButton Tab(string text, IconChar icon) => new() { Text = text, IconChar = icon, IconSize = 16, Width = 216, Height = 48, Margin = new Padding(0, 0, 8, 0), Cursor = Cursors.Hand };
    public bool ConfirmLeave() => !IsBusy && (_content is not LibraryConfigurationPage policy || policy.ConfirmLeave());
    private void Switch(int index)
    {
        if ((_content is not null && index == _selected) || !ConfirmLeave() || (index != 0 && !OwnerAccess)) return;
        Control next;
        if (index == 0) { var profile = new ProfilePage(_profile, embedded: true); profile.UsernameChanged += (_, _) => UsernameChanged?.Invoke(this, EventArgs.Empty); next = profile; }
        else if (index == 1) next = new LibraryConfigurationPage(_repository!, _permissions, () => Switch(0), embedded: true);
        else { var page = new DatabaseManagementPage(_repository!); page.Padding = new Padding(Space.L, 0, Space.L, Space.L); next = page; page.Load += async (_, _) => await page.RefreshAsync(); }
        _host.SuspendLayout();
        try { if (_content is not null) { _host.Controls.Remove(_content); _content.Dispose(); } _content = next; _selected = index; next.Dock = DockStyle.Fill; _host.Controls.Add(next); }
        finally { _host.ResumeLayout(true); }
        ApplyTheme();
    }
    protected override void ApplyTheme()
    {
        base.ApplyTheme();
        _title.Font = Theme.Title; _title.ForeColor = Theme.Colors.Text;
        _subtitle.Font = Theme.Caption; _subtitle.ForeColor = Theme.Colors.TextMuted;
        _subtitle.Text = OwnerAccess ? "Manage your account, library policies and database maintenance." : "Manage your account and security.";
        for (int i = 0; i < _tabs.Length; i++) { _tabs[i].Visible = i == 0 || OwnerAccess; _tabs[i].Font = Theme.BodyStrong; SemanticActionStyle.Apply(_tabs[i], i == _selected ? SemanticAction.Accent : SemanticAction.Neutral); }
    }
}
