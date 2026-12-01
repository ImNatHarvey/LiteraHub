using System.Runtime.InteropServices;
using FontAwesome.Sharp;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Pages;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Forms;

public sealed class StudentShellForm : Form
{
    private readonly ISessionContext _session;
    private readonly IAuthService _auth;
    private readonly IProfileService _profile;
    private readonly StudentPortalRepository _portal;
    private readonly CirculationRepository _circulation;
    private readonly SidebarNav _nav = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TableLayoutPanel _root = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
    private readonly TableLayoutPanel _main = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
    private readonly TableLayoutPanel _topBar = new() { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
    private readonly Panel _host = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly ThemedWindowControls _window = new() { ShowMinimizeButton = true, ShowMaximizeButton = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 0, 4, 0) };
    private readonly ShellAccountControls _accountControls;
    private readonly Label _loading = new() { Dock = DockStyle.Fill, Text = "Loading your library…", TextAlign = ContentAlignment.MiddleCenter };
    private readonly System.Windows.Forms.Timer _sessionTimer = new() { Interval = 3000 };
    private Control? _page;
    private string _key = "home";
    private bool _compact, _fullscreen, _validating, _closing;
    public bool LoggedOut { get; private set; }
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr handle, int msg, IntPtr wParam, IntPtr lParam);

    public StudentShellForm(ISessionContext session, IAuthService auth, IProfileService profile, StudentPortalRepository portal, CirculationRepository circulation)
    {
        if (session.Current is not { } actor || !StudentAccountPolicy.IsStudentRole(actor.RoleName) || actor.StudentId is not > 0)
            throw new UnauthorizedAccessException("Student session required.");
        _session = session; _auth = auth; _profile = profile; _portal = portal; _circulation = circulation;
        Text = "LiteraHub — Student"; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterScreen;
        // Use the branded executable icon for the borderless window and taskbar.
        if (System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath) is { } appIcon)
        {
            Icon = appIcon;
            Disposed += (_, _) => appIcon.Dispose();
        }
        ShowIcon = true;
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; DoubleBuffered = true; MinimizeBox = true; MaximizeBox = false;
        Opacity = 0; // Do not expose partially painted child windows during initial navigation.
        SuspendLayout();
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220)); _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); _main.RowStyles.Add(new RowStyle(SizeType.Absolute, 56)); _main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); _topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); _topBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _accountControls = new ShellAccountControls(() => (_session.Current?.Username ?? "", "Student"),
            () => _ = NavigateAsync("profile"), RequestLogout, LoadHeaderNoticesAsync, () => _ = NavigateAsync("notices"), _circulation.MarkAllNotificationsReadAsync);
        _accountControls.Anchor = AnchorStyles.Right;
        _topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _topBar.Controls.Add(_accountControls, 1, 0);
        _topBar.Controls.Add(_window, 2, 0); _window.Bind(this); _window.MaximizeRequested += (_, _) => ToggleFullscreen();
        _topBar.MouseDown += (_, e) => { if (!_fullscreen && e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); } };
        _topBar.DoubleClick += (_, _) => ToggleFullscreen();
        _main.Controls.Add(_topBar, 0, 0); _main.Controls.Add(_host, 0, 1); _root.Controls.Add(_nav, 0, 0); _root.Controls.Add(_main, 1, 0); Controls.Add(_root);
        _nav.SetItems(new[] { new NavItem("home", "Home", AppIcons.Home), new NavItem("browse", "Browse Books", IconChar.Book), new NavItem("loans", "My Borrowings", IconChar.BookOpen), new NavItem("requests", "My Requests", IconChar.Clock), new NavItem("renewals", "Renewals", IconChar.SyncAlt), new NavItem("fines", "My Fines", IconChar.Coins), new NavItem("notices", "Notifications", IconChar.Bell), new NavItem("profile", "Profile && Settings", IconChar.UserAlt) });
        _nav.HideAccountFooter();
        _nav.SetUser(actor.Username, "Student"); _nav.ItemSelected += async (_, key) => await NavigateAsync(key);
        _nav.ToggleRequested += (_, _) => { _compact = !_compact; ApplyNavigation(); };
        _nav.LogoutRequested += (_, _) => RequestLogout();
        Theme.Changed += ThemeChanged; _sessionTimer.Tick += async (_, _) => await ValidateSessionAsync();
        FormClosing += (_, e) => { if (!_closing && (_page is StudentProfilePage { IsBusy: true } || _page is StudentPortalPage { IsBusy: true })) { e.Cancel = true; return; } if (!_closing && _page is StudentProfilePage profilePage && !profilePage.ConfirmLeave()) { e.Cancel = true; return; } _closing = true; _sessionTimer.Stop(); };
        _host.Controls.Add(_loading); ApplyTheme(); ResumeLayout(true);
    }
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e); ApplyTheme(); RestoreWindow();
    }
    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try { await NavigateAsync("home"); }
        finally
        {
            if (!_closing && !IsDisposed)
            {
                PerformLayout(); _root.PerformLayout(); _main.PerformLayout(); _host.PerformLayout();
                Invalidate(true); Update();
                Opacity = 1;
                Invalidate(true); Update();
                _sessionTimer.Start(); _accountControls.Start();
            }
        }
    }
    private int Px(int value) => (int)Math.Round(value * DeviceDpi / 96f);
    private void ApplyNavigation() { _nav.Compact = _compact; _root.ColumnStyles[0].Width = Px(_compact ? 64 : 220); _main.RowStyles[0].Height = Px(56); }
    private void RestoreWindow() { var work = Screen.FromControl(this).WorkingArea; WindowState = FormWindowState.Normal; ClientSize = new Size(Math.Min(Px(1280), work.Width), Math.Min(Px(720), work.Height)); CenterToScreen(); ApplyNavigation(); }
    private void ToggleFullscreen() { if (_closing) return; SuspendLayout(); try { _fullscreen = !_fullscreen; if (_fullscreen) { var display = Screen.FromControl(this).Bounds; WindowState = FormWindowState.Normal; Bounds = display; ApplyNavigation(); } else RestoreWindow(); _window.SetMaximizedState(_fullscreen); } finally { ResumeLayout(true); } }
    private Task NavigateAsync(string key) => NavigateAsync(key, null, null);

    private async Task NavigateAsync(string key, int? recordId, int? notificationId)
    {
        if (_closing || _validating || (_page is StudentProfilePage { IsBusy: true } || _page is StudentPortalPage { IsBusy: true })) { _nav.SelectItem(_key); return; }
        if (_page is StudentProfilePage currentProfile && !currentProfile.ConfirmLeave()) { _nav.SelectItem(_key); return; }
        _validating = true;
        try
        {
            var before = _session.Current; var info = await _portal.GetOwnAsync();
            if (_closing || IsDisposed) return;
            if (_session.Current != before) { _nav.SelectItem(_key); return; }
            if (info is null) { DenySession(); return; }
            if (notificationId is int noticeId)
            {
                try { await _circulation.MarkNotificationReadAsync(noticeId); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                if (_closing || IsDisposed || _session.Current != before) return;
            }
            Control next;
            if (key == "profile")
            {
                var profilePage = new StudentProfilePage(_profile, _portal);
                profilePage.UsernameChanged += (_, _) => _nav.SetUser(_session.Current?.Username ?? "", "Student"); next = profilePage;
            }
            else if (key == "home") next = new DashboardPage(info, _portal, _circulation, NavigateAsync);
            else { var portalPage = new StudentPortalPage(key, info, _portal, _circulation, async target => await NavigateAsync(target), recordId); portalPage.NotificationsChanged += (_, _) => _ = _accountControls.RefreshAsync(); next = portalPage; }
            _host.SuspendLayout();
            try
            {
                if (_page is not null) { _host.Controls.Remove(_page); _page.Dispose(); }
                _loading.Visible = false; _page = next; next.Dock = DockStyle.Fill; _host.Controls.Add(next); next.BringToFront();
            }
            finally { _host.ResumeLayout(true); }
            _key = key; _nav.SelectItem(key); _nav.SetUser(info.Username, "Student");
            if (notificationId.HasValue) _ = _accountControls.RefreshAsync();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); if (!_closing && !IsDisposed) DenySession(); }
        finally { _validating = false; }
    }
    private async Task ValidateSessionAsync()
    {
        if (_closing || _validating || !Enabled || (_page is StudentProfilePage { IsBusy: true } || _page is StudentPortalPage { IsBusy: true })) return;
        _validating = true;
        try
        {
            var before = _session.Current; var info = await _portal.GetOwnAsync();
            if (_closing || IsDisposed || _session.Current != before) return;
            if (info is null) DenySession();
            else if (_page is StudentHomePage home) home.UpdateInfo(info);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); if (!_closing && !IsDisposed) DenySession(); }
        finally { _validating = false; }
    }
    private void DenySession()
    {
        _sessionTimer.Stop(); _auth.Logout(); _closing = true; LoggedOut = true; _host.Enabled = false;
        Opacity = 1;
        ThemedMessageDialog.ShowAlert(this, "Student Session Ended", "Your account is no longer available or its session has changed. Please sign in again or visit the library.", true); Close();
    }
    private void RequestLogout()
    {
        if (_closing || _validating || _page is StudentProfilePage { IsBusy: true } || _page is StudentPortalPage { IsBusy: true }) return;
        string message = _page is StudentProfilePage { HasUnsavedChanges: true }
            ? "Log out of your student account and discard unsaved personal information changes?"
            : "Log out of your student account?";
        if (ThemedMessageDialog.Confirm(this, "Log out", message, false, "Log out")) EndSession();
    }
    private async Task<HeaderNoticeSnapshot> LoadHeaderNoticesAsync()
    {
        var actor = _session.Current;
        if (_closing || actor is null) return new(0, Array.Empty<HeaderNotice>());
        int count = await _circulation.GetUnreadNotificationCountAsync();
        var rows = await _circulation.GetNotificationsAsync(1, 8);
        if (_closing || IsDisposed || _session.Current != actor) return new(0, Array.Empty<HeaderNotice>());
        var items = rows.Select(x => new HeaderNotice(string.Concat(x.Kind.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + c : c.ToString())),
            () => { if (_session.Current == actor) _ = OpenNotificationAsync(x.Kind, x.EntityId, x.NotificationId); }, !x.ReadAt.HasValue)).ToArray();
        return new(count, items);
    }
    private Task OpenNotificationAsync(string kind, int entityId, int notificationId)
    {
        var target = kind switch
        {
            "ReservationApproved" or "ReservationPickedUp" or "RequestCancelled" or "RequestRejected" or "RequestExpired" or "PickupDueSoon" => "requests",
            "RenewalApproved" or "RenewalRejected" or "RenewalCancelled" => "renewals",
            "LoanDueSoon" or "LoanOverdue" => "loans",
            "FineAssessed" => "fines",
            _ => "notices"
        };
        if (entityId <= 0) target = "notices";
        return NavigateAsync(target, target == "notices" ? notificationId : entityId, notificationId);
    }

    private void EndSession() { _closing = true; _sessionTimer.Stop(); _auth.Logout(); LoggedOut = true; Close(); }
    private void ThemeChanged(object? sender, EventArgs e) { if (!IsDisposed) ApplyTheme(); }
    private void ApplyTheme() { var c = Theme.Colors; BackColor = _root.BackColor = _main.BackColor = _host.BackColor = c.Background; ForeColor = c.Text; _topBar.BackColor = c.SurfaceAlt; _loading.BackColor = c.Background; _loading.ForeColor = c.TextMuted; _window.SetSurfaceColor(c.SurfaceAlt); }
    protected override void Dispose(bool disposing) { if (disposing) { _closing = true; _sessionTimer.Stop(); _sessionTimer.Dispose(); Theme.Changed -= ThemeChanged; } base.Dispose(disposing); }
}
