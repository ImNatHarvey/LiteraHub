using FontAwesome.Sharp;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Forms;

internal sealed class DatabaseAuthorizationDialog : Form
{
    private readonly ThemedTextField _password = new() { ShowPasswordToggle = true, MaskPassword = true, MaxLength = 72 };
    private bool _busy;
    public string Result { get; private set; } = "";
    public DatabaseAuthorizationDialog(string titleText, string message, string action, Func<string, Task<string>> execute)
    {
        var c = Theme.Colors;
        Text = titleText; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        ClientSize = new Size(520, 320); BackColor = c.Background;
        var title = new Label { Text = titleText, Font = Theme.Title, ForeColor = c.Text, Bounds = new Rectangle(24, 16, 440, 32) };
        Controls.Add(title); ThemedDialogChrome.Attach(this, title, addCloseButton: true);
        var hint = new Label { Text = message, Font = Theme.Body, ForeColor = c.TextMuted, Bounds = new Rectangle(24, 58, 472, 70), UseMnemonic = false };
        var caption = new Label { Text = "System Owner password", Font = Theme.Body, ForeColor = c.Text, Bounds = new Rectangle(24, 138, 472, 22) };
        _password.SetBounds(24, 164, 472, 40); _password.AccessibleName = "System Owner password";
        var feedback = new Label { Font = Theme.Caption, ForeColor = c.Danger, Bounds = new Rectangle(24, 210, 472, 38), UseMnemonic = false };
        var cancel = new CenteredIconButton { Text = "Cancel", TextOnly = true, Bounds = new Rectangle(24, 256, 112, 40), DialogResult = DialogResult.Cancel };
        var confirm = new CenteredIconButton { Text = action, IconChar = IconChar.Database, IconSize = 16, Bounds = new Rectangle(304, 256, 192, 40), Font = Theme.BodyStrong };
        SemanticActionStyle.Apply(cancel, SemanticAction.Cancel); SemanticActionStyle.Apply(confirm, SemanticAction.Accent);
        Controls.AddRange(new Control[] { hint, caption, _password, feedback, cancel, confirm });
        void Error(string text) { _password.HasValidationError = true; caption.ForeColor = c.Danger; feedback.ForeColor = c.Danger; feedback.Text = text; _password.FocusInput(); }
        _password.TextChanged += (_, _) => { if (!_busy) { _password.HasValidationError = false; caption.ForeColor = c.Text; feedback.Text = ""; } };
        confirm.Click += async (_, _) =>
        {
            if (_busy) return;
            if (string.IsNullOrEmpty(_password.Text)) { Error("Current password is required."); return; }
            _busy = true; confirm.Enabled = cancel.Enabled = _password.Enabled = false;
            feedback.ForeColor = c.TextMuted; feedback.Text = "Working on SQL Server…";
            try { Result = await execute(_password.Text); _password.Text = ""; _busy = false; DialogResult = DialogResult.OK; Close(); }
            catch (UnauthorizedAccessException ex) { _busy = false; _password.Enabled = true; _password.Text = ""; Error(ex.Message); }
            catch (InvalidOperationException ex) { System.Diagnostics.Debug.WriteLine(ex); _busy = false; _password.Enabled = true; feedback.ForeColor = c.Danger; feedback.Text = ex.Message; ThemedMessageDialog.ShowAlert(this, "Database Management", ex.Message, true); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); _busy = false; _password.Enabled = true; feedback.ForeColor = c.Danger; feedback.Text = "Operation not confirmed. Check server permissions and backup availability before retrying."; }
            finally { if (!IsDisposed) { _busy = false; confirm.Enabled = cancel.Enabled = _password.Enabled = true; } }
        };
        FormClosing += (_, e) => { if (_busy) e.Cancel = true; };
        CancelButton = cancel; AcceptButton = confirm; Shown += (_, _) => _password.FocusInput();
    }
}
