using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Forms;

public sealed class StudentProvisionDialog : Form
{
    private readonly CheckBox _verified = new()
    {
        Text = "I have verified the student's identity and enrollment in person.",
        AutoSize = false
    };
    private readonly Button _save = new() { FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Enabled = false };

    public StudentProvisionDialog(string studentNo, string fullName, bool approval)
    {
        var c = Theme.Colors;
        Text = approval ? "Approve Registration" : "Create Student Account";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(510, 318);
        BackColor = c.Background;
        Font = Theme.Body;
        var title = new Label { Text = Text, Font = Theme.Title, ForeColor = c.Text, Bounds = new Rectangle(24, 16, 420, 38) };
        var identity = new Label
        {
            Text = fullName + "\nStudent ID: " + studentNo,
            UseMnemonic = false,
            ForeColor = c.Text,
            Bounds = new Rectangle(24, 60, 462, 48),
            AutoEllipsis = true
        };
        var hint = new Label
        {
            Text = "A temporary password and recovery passkey will be generated once. Give them only to the verified student. The student will choose their own username and password on first sign-in.",
            ForeColor = c.TextMuted,
            Bounds = new Rectangle(24, 116, 462, 84)
        };
        _verified.ForeColor = c.Text;
        _verified.Bounds = new Rectangle(24, 210, 462, 40);
        _save.Text = approval ? "Approve" : "Create Account";
        _save.Font = Theme.BodyStrong;
        _save.Bounds = new Rectangle(306, 260, 180, 38);
        _save.BackColor = Color.FromArgb(34, 139, 86);
        _save.ForeColor = Color.White;
        _save.FlatAppearance.BorderSize = 0;
        _save.FlatAppearance.MouseOverBackColor = ControlPaint.Light(_save.BackColor, .08f);
        _save.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(_save.BackColor, .12f);
        var cancel = new Button
        {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            FlatStyle = FlatStyle.Flat,
            BackColor = c.Surface,
            ForeColor = c.Text,
            Bounds = new Rectangle(24, 260, 106, 38)
        };
        cancel.FlatAppearance.BorderColor = c.Border;
        cancel.FlatAppearance.MouseOverBackColor = c.SurfaceAlt;
        Controls.AddRange(new Control[] { title, identity, hint, _verified, _save, cancel });
        ThemedDialogChrome.Attach(this, title, addCloseButton: true);
        _verified.CheckedChanged += (_, _) => _save.Enabled = _verified.Checked;
        _save.Click += (_, _) => { if (_verified.Checked) { DialogResult = DialogResult.OK; Close(); } };
        AcceptButton = _save;
        CancelButton = cancel;
    }
}
