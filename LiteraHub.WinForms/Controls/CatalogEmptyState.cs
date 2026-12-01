using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Controls;

public enum CatalogEmptyKind
{
    NoRecords,
    NoSearchResults,
    NoFilterResults,
    LoadFailed
}

/// <summary>
/// Shared, themed empty-result surface for catalog grids. The owning page
/// decides when to show it and handles the requested action.
/// </summary>
public sealed class CatalogEmptyState : ThemedUserControl
{
    private readonly Panel _card = new()
    {
        Margin = Padding.Empty,
        Padding = Padding.Empty
    };
    private readonly Label _glyph = new()
    {
        Text = "⌕",
        TextAlign = ContentAlignment.MiddleCenter,
        AutoSize = false
    };
    private readonly Label _title = new()
    {
        TextAlign = ContentAlignment.MiddleCenter,
        AutoSize = false
    };
    private readonly Label _description = new()
    {
        TextAlign = ContentAlignment.MiddleCenter,
        AutoSize = false
    };
    private readonly Button _action = new()
    {
        FlatStyle = FlatStyle.Flat,
        Cursor = Cursors.Hand,
        Height = UiMetrics.ActionHeight,
        Width = 156,
        TextAlign = ContentAlignment.MiddleCenter
    };

    // Explicit action state: Control.Visible also reflects parent visibility,
    // so it must not be used to calculate layout while the page is hidden.
    private bool _showAction;

    public event EventHandler? ActionRequested;

    public CatalogEmptyState()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Padding = Padding.Empty;
        Visible = false;
        AccessibleName = "Catalog empty results";
        _card.Paint += PaintCardBorder;
        _card.Controls.AddRange(new Control[]
        {
            _glyph, _title, _description, _action
        });
        Controls.Add(_card);
        Resize += (_, _) => ArrangeCard();
        VisibleChanged += (_, _) => { if (Visible) ArrangeCard(); };
        _card.Resize += (_, _) => ArrangeContents();
        _action.Click += (_, _) => ActionRequested?.Invoke(this, EventArgs.Empty);
        Configure(CatalogEmptyKind.NoRecords, false);
    }

    public void Configure(CatalogEmptyKind kind, bool allowAdd,
        string itemSingular = "book", string itemPlural = "books",
        string searchFields = "title, ISBN, author, or keyword")
    {
        switch (kind)
        {
            case CatalogEmptyKind.NoRecords:
                _glyph.Text = "▤";
                _title.Text = "No " + itemPlural + " yet";
                _description.Text = allowAdd
                    ? "Get started by adding your first " + itemSingular + "."
                    : char.ToUpperInvariant(itemPlural[0]) + itemPlural.Substring(1) + " will appear here after they are added.";
                _action.Text = "Add " + char.ToUpperInvariant(itemSingular[0]) + itemSingular.Substring(1);
                _showAction = allowAdd;
                break;
            case CatalogEmptyKind.LoadFailed:
                _glyph.Text = "!";
                _title.Text = "Unable to load " + itemPlural;
                _description.Text = "Something went wrong while loading. Please try again.";
                _action.Text = "Retry";
                _showAction = true;
                break;
            case CatalogEmptyKind.NoSearchResults:
                _glyph.Text = "⌕";
                _title.Text = "No " + itemPlural + " found";
                _description.Text = "Try a different " + searchFields + ".";
                _action.Text = "Clear Search";
                _showAction = true;
                break;
            default:
                _glyph.Text = "≡";
                _title.Text = "No " + itemPlural + " match your filters";
                _description.Text = "Adjust or clear the selected filters to see more " + itemPlural + ".";
                _action.Text = "Clear Filters";
                _showAction = true;
                break;
        }

        _action.Visible = _showAction;
        AccessibleDescription = _title.Text + ". " + _description.Text;
        ArrangeCard();
    }

    private void ArrangeCard()
    {
        if (IsDisposed || Disposing) return;
        int w = Math.Min(480, Math.Max(0, ClientSize.Width - 24));
        int h = Math.Min(242, Math.Max(0, ClientSize.Height - 24));
        _card.SetBounds(Math.Max(0, (ClientSize.Width - w) / 2),
            Math.Max(0, (ClientSize.Height - h) / 2), w, h);
        ArrangeContents();
    }

    private void ArrangeContents()
    {
        if (_card.ClientSize.Width < 1 || _card.ClientSize.Height < 1) return;
        int width = _card.ClientSize.Width;
        int height = _card.ClientSize.Height;
        // Center the complete content block, reducing only gaps and glyph height in compact cards.
        int buttonHeight = _showAction ? UiMetrics.ActionHeight : 0;
        int inner = Math.Max(0, height - 24);
        int titleHeight = 30, descriptionHeight = 44;
        int glyphHeight = Math.Clamp(inner - (_showAction ? 118 : 74), 12, 48);
        // Small embedded pickers and short result areas need a compact presentation.
        // Preserve the standard button height; remove the decorative glyph first.
        if (inner < glyphHeight + titleHeight + descriptionHeight + buttonHeight)
        {
            glyphHeight = 0;
            inner = Math.Max(0, height - 8);
            titleHeight = Math.Min(28, Math.Max(0, inner - buttonHeight));
            descriptionHeight = Math.Min(44, Math.Max(0, inner - titleHeight - buttonHeight - 4));
        }
        if (height < buttonHeight + 24 && _showAction)
        {
            titleHeight = 0; descriptionHeight = 0; glyphHeight = 0;
            buttonHeight = Math.Min(UiMetrics.ActionHeight, height);
        }
        int count = (glyphHeight > 0 ? 1 : 0) + (titleHeight > 0 ? 1 : 0)
            + (descriptionHeight > 0 ? 1 : 0) + (buttonHeight > 0 ? 1 : 0);
        int content = glyphHeight + titleHeight + descriptionHeight + buttonHeight;
        int gap = Math.Clamp((inner - content) / Math.Max(1, count - 1), 0, Space.S);
        int block = content + gap * Math.Max(0, count - 1);
        int top = Math.Max(0, (height - block) / 2);
        _glyph.Visible = glyphHeight > 0;
        _title.Visible = titleHeight > 0;
        _description.Visible = descriptionHeight >= 20;
        if (glyphHeight > 0) { _glyph.SetBounds(16, top, Math.Max(0, width - 32), glyphHeight); top += glyphHeight + gap; }
        if (titleHeight > 0) { _title.SetBounds(12, top, Math.Max(0, width - 24), titleHeight); top += titleHeight + gap; }
        if (descriptionHeight > 0) { _description.SetBounds(16, top, Math.Max(0, width - 32), descriptionHeight); top += descriptionHeight + gap; }
        int buttonWidth = Math.Min(156, Math.Max(0, width - 24));
        _action.SetBounds((width - buttonWidth) / 2, top, buttonWidth, buttonHeight);
        _card.Invalidate();
    }

    private void PaintCardBorder(object? sender, PaintEventArgs e)
    {
        if (_card.Width < 2 || _card.Height < 2) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Theme.Colors.Border, 1f);
        using var path = Gfx.RoundedRect(new RectangleF(0.5f, 0.5f,
            _card.Width - 1.5f, _card.Height - 1.5f), 10);
        e.Graphics.DrawPath(pen, path);
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme();
        var c = Theme.Colors;
        BackColor = c.Background;
        _card.BackColor = c.Surface;
        _glyph.BackColor = c.Surface;
        _glyph.ForeColor = c.Accent;
        _glyph.Font = Theme.Display;
        _title.BackColor = c.Surface;
        _title.ForeColor = c.Text;
        _title.Font = Theme.Title;
        _description.BackColor = c.Surface;
        _description.ForeColor = c.TextMuted;
        _description.Font = Theme.Body;
        _action.BackColor = c.Accent;
        _action.ForeColor = c.OnAccent;
        _action.Font = Theme.BodyStrong;
        _action.FlatAppearance.BorderSize = 0;
        _action.FlatAppearance.MouseOverBackColor = c.AccentSoft;
        _action.FlatAppearance.MouseDownBackColor = c.AccentSoft;
        _card.Invalidate();
    }
}
