using FontAwesome.Sharp;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Forms;

internal sealed class DatabaseAuthorizationDialog : Form
{
    private readonly ThemedTextField _password = new() { ShowPasswordToggle = true, MaskPassword = true, MaxLength = 72 };
    private readonly CatalogValidationController _validation = new();
    private bool _busy;
    public string Result { get; private set; } = "";
    public DatabaseAuthorizationDialog(string titleText, string message, string action, Func<string, Task<string>> execute, string? confirmation = null)
    {
        var c = Theme.Colors;
        Text = titleText; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        int extra = confirmation is null ? 0 : 100;
        ClientSize = new Size(520, 320 + extra); BackColor = c.Background;
        var title = new Label { Text = titleText, Font = Theme.Title, ForeColor = c.Text, Bounds = new Rectangle(24, 16, 440, 32) };
        Controls.Add(title); ThemedDialogChrome.Attach(this, title, addCloseButton: true);
        var hint = new Label { Text = message, Font = Theme.Body, ForeColor = c.TextMuted, Bounds = new Rectangle(24, 58, 472, confirmation is null ? 70 : 112), UseMnemonic = false };
        var caption = new Label { Text = "System Owner password", Font = Theme.Body, ForeColor = c.Text, Bounds = new Rectangle(24, 138 + (confirmation is null ? 0 : 44), 472, 22) };
        _password.SetBounds(24, 164 + (confirmation is null ? 0 : 44), 472, 40); _password.AccessibleName = "System Owner password";
        var feedback = new Label { Font = Theme.Caption, ForeColor = c.Danger, Bounds = new Rectangle(24, 210 + extra, 472, 38), UseMnemonic = false };
        var cancel = new CenteredIconButton { Text = "Cancel", TextOnly = true, Bounds = new Rectangle(24, 256 + extra, 112, 40), DialogResult = DialogResult.Cancel };
        var confirm = new CenteredIconButton { Text = action, IconChar = IconChar.Database, IconSize = 16, Bounds = new Rectangle(304, 256 + extra, 192, 40), Font = Theme.BodyStrong };
        SemanticActionStyle.Apply(cancel, SemanticAction.Cancel); SemanticActionStyle.Apply(confirm, confirmation is null ? SemanticAction.Accent : SemanticAction.Cancel);
        Controls.AddRange(new Control[] { hint, caption, _password, feedback, cancel, confirm });
        _validation.Register(_password, () => !string.IsNullOrEmpty(_password.Text), "Current password is required.");
        var typed = new ThemedTextField { MaxLength = 16, Visible = confirmation is not null };
        if (confirmation is not null)
        {
            var typedCaption = new Label { Text = "Type " + confirmation + " to confirm", Font = Theme.Caption, ForeColor = c.Text, Bounds = new Rectangle(24, 250, 472, 20) };
            typed.SetBounds(24, 270, 472, 36); typed.AccessibleName = "Typed confirmation";
            Controls.AddRange(new Control[] { typedCaption, typed });
            _validation.Register(typed, () => string.Equals(typed.Text, confirmation, StringComparison.Ordinal), "Type " + confirmation + " exactly.");
            typed.TextChanged += (_, _) =>
            {
                if (!_busy && string.Equals(typed.Text, confirmation, StringComparison.Ordinal))
                {
                    _validation.ClearField(typed);
                    if (!_password.HasValidationError) feedback.Text = "";
                }
            };
        }
        void Error(string text) { _validation.MarkInvalid(_password); caption.ForeColor = c.Danger; feedback.ForeColor = c.Danger; feedback.Text = text; _password.FocusInput(); }
        _password.TextChanged += (_, _) => { if (!_busy) { _validation.ClearField(_password); caption.ForeColor = c.Text; feedback.Text = ""; } };
        confirm.Click += async (_, _) =>
        {
            if (_busy) return;
            if (!_validation.ValidateField(_password)) { Error("Current password is required."); return; }
            if (confirmation is not null && !_validation.ValidateField(typed))
            {
                feedback.ForeColor = c.Danger; feedback.Text = "Type " + confirmation + " exactly."; typed.FocusInput(); return;
            }
            _busy = true; confirm.Enabled = cancel.Enabled = _password.Enabled = typed.Enabled = false;
            feedback.ForeColor = c.TextMuted; feedback.Text = "Working on SQL Server…";
            try { Result = await execute(_password.Text); _password.Text = ""; _busy = false; DialogResult = DialogResult.OK; Close(); }
            catch (LiteraHub.Data.Repositories.LibraryConfigurationRepository.RecoveryRequiredException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex); Result = ex.Message; _busy = false; DialogResult = DialogResult.Abort; Close();
            }
            catch (UnauthorizedAccessException ex) { _busy = false; _password.Enabled = true; _password.Text = ""; Error(ex.Message); }
            catch (InvalidOperationException ex) { System.Diagnostics.Debug.WriteLine(ex); _busy = false; _password.Enabled = true; feedback.ForeColor = c.Danger; feedback.Text = ex.Message; ThemedMessageDialog.ShowAlert(this, "Database Management", ex.Message, true); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); _busy = false; _password.Enabled = true; feedback.ForeColor = c.Danger; feedback.Text = "Operation not confirmed. Check server permissions and backup availability before retrying."; }
            finally { if (!IsDisposed) { _busy = false; confirm.Enabled = cancel.Enabled = _password.Enabled = typed.Enabled = true; } }
        };
        Disposed += (_, _) => { _validation.Dispose(); if (confirmation is null) typed.Dispose(); };
        FormClosing += (_, e) => { if (_busy) e.Cancel = true; };
        CancelButton = cancel; AcceptButton = confirm; Shown += (_, _) => _password.FocusInput();
    }
}
