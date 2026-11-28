using System.Runtime.CompilerServices;
using FontAwesome.Sharp;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Controls;

public enum SemanticAction { Neutral, Accent, Positive, Danger, Cancel }

/// <summary>Shared action colors; does not own validation, permissions or click handlers.</summary>
public static class SemanticActionStyle
{
    // Match the accepted Approve and Reject buttons, including hover/pressed colors.
    private static readonly Color Positive = Color.FromArgb(34, 139, 86);
    private static readonly Color Danger = Color.FromArgb(173, 57, 57);
    private sealed class State { public SemanticAction Action; }
    private static readonly ConditionalWeakTable<Button, State> States = new();

    public static SemanticAction? Classify(Button button)
    {
        // Existing custom-painted footer buttons have empty Text and an accessible label.
        string label = (string.IsNullOrWhiteSpace(button.Text) ? button.AccessibleName : button.Text)?.Trim() ?? "";
        bool Is(string word) => label.Equals(word, StringComparison.OrdinalIgnoreCase) ||
            label.StartsWith(word + " ", StringComparison.OrdinalIgnoreCase);
        if (Is("Cancel")) return SemanticAction.Cancel;
        if (Is("Reject") || Is("Delete")) return SemanticAction.Danger;
        if (Is("Approve") || Is("Edit") || Is("Restore") || Is("Enable") || Is("Create Account") || Is("Create Student Account"))
            return SemanticAction.Positive;
        if (Is("Archive") || Is("Disable") || Is("Unlock") || Is("Reset Credentials") || Is("Back")) return SemanticAction.Neutral;
        if (Is("Save") || Is("Add") || Is("Go to Profile")) return SemanticAction.Accent;
        return null;
    }

    public static void Apply(Button button, SemanticAction action)
    {
        if (button.IsDisposed || button.Disposing) return;
        var state = States.GetValue(button, b =>
        {
            b.EnabledChanged += OnEnabledChanged;
            return new State();
        });
        state.Action = action;
        ApplyColors(button, action);
    }

    private static void OnEnabledChanged(object? sender, EventArgs e)
    {
        if (sender is Button b && !b.IsDisposed && !b.Disposing && States.TryGetValue(b, out var state))
            ApplyColors(b, state.Action);
    }

    private static void ApplyColors(Button button, SemanticAction action)
    {
        var c = Theme.Colors;
        var background = action switch
        {
            SemanticAction.Positive => Positive,
            SemanticAction.Danger or SemanticAction.Cancel => Danger,
            SemanticAction.Accent => c.Accent,
            _ => c.Surface
        };
        var foreground = action switch
        {
            SemanticAction.Positive or SemanticAction.Danger or SemanticAction.Cancel => Color.White,
            SemanticAction.Accent => c.OnAccent,
            _ => c.Text
        };
        button.UseVisualStyleBackColor = false;
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = button.Enabled ? background : c.SurfaceAlt;
        button.ForeColor = button.Enabled ? foreground : c.TextMuted;
        button.FlatAppearance.BorderSize = action == SemanticAction.Neutral ? 1 : 0;
        button.FlatAppearance.BorderColor = action == SemanticAction.Neutral ? c.Border : button.BackColor;
        button.FlatAppearance.MouseOverBackColor = !button.Enabled ? c.SurfaceAlt :
            action == SemanticAction.Neutral ? c.SurfaceAlt : ControlPaint.Light(background, .08f);
        button.FlatAppearance.MouseDownBackColor = !button.Enabled ? c.SurfaceAlt :
            action == SemanticAction.Neutral ? c.AccentSoft : ControlPaint.Dark(background, .12f);
        if (button is IconButton icon)
            icon.IconColor = !button.Enabled ? c.TextMuted : action == SemanticAction.Neutral ? c.TextMuted : foreground;
        button.Invalidate();
    }

    // Apply only recognized action buttons in shared-chrome dialogs. Leave calendar,
    // copy, navigation, password-visibility, and other unrelated controls untouched.
    public static void ApplyDialogActions(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Button b && Classify(b) is SemanticAction action && action != SemanticAction.Accent)
                Apply(b, action);
            if (child.HasChildren) ApplyDialogActions(child);
        }
    }
}
