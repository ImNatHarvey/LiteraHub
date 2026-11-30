using FontAwesome.Sharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using LiteraHub.Core.Models;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Controls;

/// <summary>
/// Reusable associated-books gallery for Author/Category Details and the Student Portal catalog.
/// Owns rendering, themed scrollbar, cover cards and session-cached covers;
/// the hosting page owns queries, CRUD, permissions and navigation history.
/// </summary>
public sealed class AssociatedBooksGallery : ThemedUserControl
{
    private const int Gap = 12;
    private const int PreferredRowHeight = 244;
    private const int TitleHeight = 42;
    private const int AccentSpine = 7;

    private const int StudentFrameHeight = 194;
    private const int StudentTitleHeight = 32;
    private const int StudentAvailabilityHeight = 18;
    private const int StudentButtonHeight = 34;
    private const int StudentCardHeight = 302;

    private readonly ThemedSectionCard _section;
    private readonly Label _heading = new()
    {
        TextAlign = ContentAlignment.MiddleLeft,
        UseMnemonic = false,
        Text = "Associated Books"
    };
    private readonly FlowLayoutPanel _gallery = new()
    {
        AutoScroll = false,
        WrapContents = true,
        FlowDirection = FlowDirection.LeftToRight,
        Margin = Padding.Empty,
        Padding = Padding.Empty
    };
    private readonly ScrollHost _scroll = new()
    {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty
    };
    private readonly ToolTip _tips = new();
    private bool _arranging;
    private int _bookCount;
    private readonly ThinScrollBar _shelfBar = new() { Visible = false };
    private int _shelfColumns = 1;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int MaximumCardHeight { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int MaximumCardWidth { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool StudentCatalogMode { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? DashboardHeading { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int DashboardVisibleRows { get; set; } = 1;

    public event EventHandler<int>? BookRequested;
    public event EventHandler<int>? BookActionRequested;

    public AssociatedBooksGallery()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        _section = new ThemedSectionCard(_heading, IconChar.Book);
        _section.Dock = DockStyle.Fill;
        _scroll.Dock = DockStyle.None;
        _scroll.UseSurfaceBackground();
        _scroll.SetContent(_gallery);
        _section.AddFields(_scroll, _shelfBar);
        _shelfBar.ValueChanged += (_, _) => ArrangeCards();
        Controls.Add(_section);
        Resize += (_, _) => ArrangeSection();
        ArrangeSection();
        _scroll.Resize += (_, _) => ArrangeCards();
        _gallery.MouseWheel += (_, e) => ScrollByWheel(e.Delta);
        RefreshAppearance();
    }

    private void ArrangeSection()
    {
        int pad = Width >= 760 ? 20 : 16;
        int top = _section.ArrangeHeading(Math.Max(1, Width), pad);
        _scroll.SetBounds(pad, top, Math.Max(1, Width - 2 * pad - (DashboardHeading != null ? 12 : 0)), Math.Max(1, Height - top - pad));
        _shelfBar.SetBounds(Math.Max(pad, Width - pad - 12), top, 12, Math.Max(1, Height - top - pad));
        ArrangeCards();
    }

    public void ShowBeforeSave() => ShowMessage("Associated Books (available after saving)", "");

    public void ShowError(string message) => ShowMessage("Associated Books", message);

    private void ShowMessage(string heading, string message)
    {
        ClearCards();
        _bookCount = 0;
        _heading.Text = DashboardHeading ?? heading;
        if (!string.IsNullOrEmpty(message))
        {
            _gallery.Controls.Add(new Label
            {
                Text = message,
                AutoSize = true,
                ForeColor = Theme.Colors.TextMuted,
                Font = Theme.Body
            });
        }
        ArrangeCards();
    }

    public void SetBooks(IEnumerable<Book> books, string emptyText = "No associated books.")
    {
        ArgumentNullException.ThrowIfNull(books);
        var items = books.ToArray();
        ClearCards();
        _bookCount = items.Length;
        _shelfBar.SetValue(0);
        _heading.Text = $"{(DashboardHeading ?? (StudentCatalogMode ? "Browse Books" : "Associated Books"))}  ({_bookCount})";

        _gallery.SuspendLayout();
        try
        {
            if (_bookCount == 0)
            {
                _gallery.Controls.Add(new Label
                {
                    Text = emptyText,
                    AutoSize = true,
                    ForeColor = Theme.Colors.TextMuted,
                    Font = Theme.Body
                });
            }
            foreach (var book in items)
            {
                var card = MakeCard(book, out var picture);
                _gallery.Controls.Add(card);
                _ = CatalogCoverCache.LoadIntoAsync(picture, book.CoverPath);
            }
        }
        finally { _gallery.ResumeLayout(true); }
        ArrangeCards();
    }

    private void ClearCards()
    {
        _gallery.SuspendLayout();
        try
        {
            foreach (Control control in _gallery.Controls.Cast<Control>().ToArray())
            {
                foreach (var picture in control.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<PictureBox>()))
                {
                    var oldImage = picture.Image;
                    picture.Image = null;
                    oldImage?.Dispose();
                }
                _gallery.Controls.Remove(control);
                control.Dispose();
            }
        }
        finally { _gallery.ResumeLayout(true); }
    }

    private void ArrangeCards()
    {
        if (_arranging || IsDisposed || Disposing) return;
        _arranging = true;
        try
        {
            int viewportWidth = Math.Max(150, _scroll.ClientSize.Width - 18);
            int viewportHeight = Math.Max(1, _scroll.ClientSize.Height);

            if (!StudentCatalogMode)
            {
                int columns = Math.Max(1, (viewportWidth + Gap) / (170 + Gap));
                int cardWidth = Math.Max(125, (viewportWidth - columns * Gap) / columns);
                if (MaximumCardWidth > 0)
                    cardWidth = Math.Min(MaximumCardWidth, cardWidth);
                cardWidth = Math.Min(cardWidth, 183);
                columns = Math.Max(1, viewportWidth / (cardWidth + Gap));
                int rows = (Math.Max(1, _bookCount) + columns - 1) / columns;
                int cardHeight = Math.Min(241, PreferredRowHeight - Gap);
                if (MaximumCardHeight > 0)
                    cardHeight = Math.Min(MaximumCardHeight, cardHeight);
                bool dashboard = DashboardHeading != null;
                if (dashboard)
                {
                    // Both dashboard shelves use the same column grid, independent of
                    // collection size. Fill the available width instead of capping tiles.
                    viewportWidth = Math.Max(1, _scroll.ClientSize.Width);
                    columns = Math.Max(1, Math.Min(5, viewportWidth / (150 + Gap)));
                    rows = Math.Max(1, Math.Min(DashboardVisibleRows,
                        (Math.Max(1, _bookCount) + columns - 1) / columns));
                    cardWidth = Math.Max(1, viewportWidth / columns - Gap);
                    // A common height keeps Discover and New Arrivals consistent.
                    // Zoom preserves the actual cover aspect ratio inside the frame.
                    int targetHeight = MaximumCardHeight > 0 ? MaximumCardHeight : 220;
                    cardHeight = Math.Max(TitleHeight + 1, Math.Min(targetHeight,
                        viewportHeight / rows - Gap));
                    _shelfColumns = columns * rows;
                    _shelfBar.SetRange(_bookCount, _shelfColumns);
                    _shelfBar.Visible = _shelfBar.CanScroll;
                }
                int rowHeight = cardHeight + Gap;
                int frameHeight = cardHeight - TitleHeight;

                _gallery.SuspendLayout();
                try
                {
                    _gallery.Width = viewportWidth;
                    int index = 0;
                    foreach (var card in _gallery.Controls.OfType<Panel>())
                    {
                        if (dashboard) { card.Visible = index >= _shelfBar.Value && index < _shelfBar.Value + _shelfColumns; index++; }
                        card.Size = new Size(cardWidth, cardHeight);
                        _gallery.SetFlowBreak(card, dashboard && index > _shelfBar.Value && index <= _shelfBar.Value + _shelfColumns && (index - _shelfBar.Value) % columns == 0);
                        var frame = card.Controls.OfType<Panel>().FirstOrDefault(p => Equals(p.Tag, "cover-frame"));
                        if (frame != null)
                        {
                            frame.Bounds = new Rectangle(0, 0, cardWidth, frameHeight);
                            var picture = frame.Controls.OfType<PictureBox>().FirstOrDefault();
                            if (picture != null)
                                picture.Bounds = new Rectangle(AccentSpine, 0, Math.Max(1, cardWidth - AccentSpine), frameHeight);
                        }

                        foreach (var label in card.Controls.OfType<Label>())
                        {
                            if (Equals(label.Tag, "title"))
                                label.Bounds = new Rectangle(0, frameHeight, cardWidth, TitleHeight);
                        }
                    }

                    if (dashboard && _bookCount > 0)
                        _heading.Text = $"{DashboardHeading}  ({_shelfBar.Value + 1}–{Math.Min(_shelfBar.Value + _shelfColumns, _bookCount)} of {_bookCount})";
                    _gallery.Height = _bookCount == 0
                        ? Math.Min(64, Math.Max(1, viewportHeight - 4))
                        : rows * rowHeight;
                }
                finally { _gallery.ResumeLayout(true); }
                _scroll.RefreshMetrics();
                return;
            }

            // Include trailing FlowLayoutPanel margins in every column calculation.
            // Reserve the scrollbar gutter even before it becomes visible.
            // Gallery cards retain book-like proportions; never stretch to fill a tall viewport.
            const int targetCard = 175;
            int columnsStudent = Math.Max(1, viewportWidth / (targetCard + Gap));
            int studentWidth = Math.Max(1, viewportWidth / columnsStudent - Gap);
            int footerHeight = 4 + StudentTitleHeight + StudentAvailabilityHeight + 4 + StudentButtonHeight + 8;
            // Fit two complete rows on tall desktop viewports, one on compact ones.
            // The row budget includes the FlowLayoutPanel's trailing bottom margin.
            // Keep title, availability and action heights unchanged.
            int visibleRows = viewportHeight >= 2 * (footerHeight + Gap + 140) ? 2 : 1;
            int rowBudget = viewportHeight / visibleRows;
            int frameHeightStudent = Math.Max(1, Math.Min(
                (int)Math.Round((studentWidth - AccentSpine) * 1.45),
                rowBudget - footerHeight - Gap));
            int studentHeight = frameHeightStudent + footerHeight;
            int studentRowHeight = studentHeight + Gap;

            _gallery.SuspendLayout();
            try
            {
                _gallery.Width = viewportWidth;
                foreach (var card in _gallery.Controls.OfType<Panel>())
                {
                    card.Size = new Size(studentWidth, studentHeight);
                    var frame = card.Controls.OfType<Panel>().FirstOrDefault(p => Equals(p.Tag, "cover-frame"));
                    if (frame != null)
                    {
                        frame.Bounds = new Rectangle(0, 0, studentWidth, frameHeightStudent);
                        var picture = frame.Controls.OfType<PictureBox>().FirstOrDefault();
                        if (picture != null)
                            picture.Bounds = new Rectangle(AccentSpine, 0, Math.Max(1, studentWidth - AccentSpine), frameHeightStudent);
                    }

                    int contentTop = frameHeightStudent + 4;
                    var title = card.Controls.OfType<Label>().FirstOrDefault(x => Equals(x.Tag, "title"));
                    var availability = card.Controls.OfType<Label>().FirstOrDefault(x => Equals(x.Tag, "availability"));
                    var button = card.Controls.OfType<CenteredIconButton>().FirstOrDefault(x => Equals(x.Tag, "action"));
                    if (title != null)
                        title.Bounds = new Rectangle(8, contentTop, Math.Max(1, studentWidth - 16), StudentTitleHeight);
                    if (availability != null)
                        availability.Bounds = new Rectangle(8, contentTop + StudentTitleHeight, Math.Max(1, studentWidth - 16), StudentAvailabilityHeight);
                    if (button != null)
                        button.Bounds = new Rectangle(8, studentHeight - StudentButtonHeight - 8, Math.Max(1, studentWidth - 16), StudentButtonHeight);
                }

                int rows = (Math.Max(1, _bookCount) + columnsStudent - 1) / columnsStudent;
                _gallery.Height = _bookCount == 0
                    ? Math.Min(64, Math.Max(1, viewportHeight - 4))
                    : rows * studentRowHeight;
            }
            finally { _gallery.ResumeLayout(true); }
            _scroll.RefreshMetrics();
        }
        finally { _arranging = false; }
    }

    private Control MakeCard(Book book, out PictureBox cover)
    {
        return StudentCatalogMode ? MakeStudentCard(book, out cover) : MakeDefaultCard(book, out cover);
    }

    private Control MakeDefaultCard(Book book, out PictureBox cover)
    {
        var c = Theme.Colors;
        var card = new Panel
        {
            Size = new Size(150, 232),
            Margin = new Padding(0, 0, Gap, Gap),
            Cursor = Cursors.Hand,
            BackColor = c.SurfaceAlt
        };
        var frame = new Panel
        {
            Tag = "cover-frame",
            Bounds = new Rectangle(0, 0, 150, 190),
            BackColor = c.AccentSoft,
            Cursor = Cursors.Hand
        };
        frame.Paint += (_, e) =>
        {
            using var brush = new SolidBrush(Theme.Colors.Accent);
            e.Graphics.FillRectangle(brush, 0, 0, Math.Min(AccentSpine, frame.Width), frame.Height);
        };
        cover = new PictureBox
        {
            Bounds = new Rectangle(AccentSpine, 0, 150 - AccentSpine, 190),
            BackColor = c.AccentSoft,
            SizeMode = PictureBoxSizeMode.Zoom,
            Cursor = Cursors.Hand
        };
        frame.Controls.Add(cover);
        var title = new Label
        {
            Tag = "title",
            Bounds = new Rectangle(0, 190, 150, TitleHeight),
            Text = book.Title,
            AutoEllipsis = true,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.Caption,
            BackColor = c.SurfaceAlt,
            ForeColor = c.Text,
            Cursor = Cursors.Hand,
            Padding = new Padding(3, 1, 3, 1)
        };
        card.Controls.AddRange(new Control[] { frame, title });
        foreach (var control in new Control[] { card, frame, cover, title })
        {
            control.Click += (_, _) => BookRequested?.Invoke(this, book.BookId);
            control.MouseWheel += (_, e) => ScrollByWheel(e.Delta);
            _tips.SetToolTip(control, "View Book: " + book.Title);
        }
        return card;
    }

    private Control MakeStudentCard(Book book, out PictureBox cover)
    {
        var c = Theme.Colors;
        var card = new Panel
        {
            Size = new Size(186, StudentCardHeight),
            Margin = new Padding(0, 0, Gap, Gap),
            Cursor = Cursors.Default,
            BackColor = c.SurfaceAlt,
            Tag = book
        };
        var frame = new Panel
        {
            Tag = "cover-frame",
            Bounds = new Rectangle(0, 0, 186, StudentFrameHeight),
            BackColor = c.AccentSoft,
            Cursor = Cursors.Default
        };
        frame.Paint += (_, e) =>
        {
            using var brush = new SolidBrush(Theme.Colors.Accent);
            e.Graphics.FillRectangle(brush, 0, 0, Math.Min(AccentSpine, frame.Width), frame.Height);
        };
        cover = new PictureBox
        {
            Bounds = new Rectangle(AccentSpine, 0, 186 - AccentSpine, StudentFrameHeight),
            BackColor = c.AccentSoft,
            SizeMode = PictureBoxSizeMode.Zoom,
            Cursor = Cursors.Default
        };
        frame.Controls.Add(cover);

        var title = new Label
        {
            Tag = "title",
            Bounds = new Rectangle(8, StudentFrameHeight + 8, 170, StudentTitleHeight),
            Text = book.Title,
            AutoEllipsis = true,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.Caption,
            BackColor = c.SurfaceAlt,
            ForeColor = c.Text,
            Cursor = Cursors.Default,
            UseMnemonic = false
        };
        var availability = new Label
        {
            Tag = "availability",
            Bounds = new Rectangle(8, StudentFrameHeight + 8 + StudentTitleHeight, 170, StudentAvailabilityHeight),
            Text = AvailabilityText(book),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.Caption,
            BackColor = c.SurfaceAlt,
            ForeColor = AvailabilityColor(book),
            Cursor = Cursors.Default,
            UseMnemonic = false
        };
        var action = new CenteredIconButton
        {
            Tag = "action",
            Bounds = new Rectangle(8, StudentCardHeight - StudentButtonHeight - 8, 170, StudentButtonHeight),
            Text = "Request Book",
            TextOnly = true,
            Cursor = Cursors.Hand,
            Margin = Padding.Empty
        };
        SemanticActionStyle.Apply(action, book.LendableCopies > 0 ? SemanticAction.Accent : SemanticAction.Neutral);
        action.Click += (_, _) => BookActionRequested?.Invoke(this, book.BookId);
        action.MouseWheel += (_, e) => ScrollByWheel(e.Delta);

        card.Controls.AddRange(new Control[] { frame, title, availability, action });
        foreach (var control in new Control[] { card, frame, cover, title, availability })
        {
            control.MouseWheel += (_, e) => ScrollByWheel(e.Delta);
            _tips.SetToolTip(control, $"{book.Title} — {book.Authors} — {AvailabilityText(book)}");
        }
        _tips.SetToolTip(action, "Open Book Details to review and request");
        return card;
    }

    private static string Shorten(string value, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length <= max) return value;
        return value[..Math.Max(0, max - 1)].TrimEnd() + "…";
    }

    private static string AvailabilityText(Book book) => book.LendableCopies switch
    {
        0 => "0 Available",
        1 => "1 Available",
        _ => $"{book.LendableCopies} Available"
    };

    private static Color AvailabilityColor(Book book)
    {
        return book.LendableCopies > 0 ? Theme.Colors.PillGoodText : Theme.Colors.Danger;
    }

    private void ScrollByWheel(int delta) { if (DashboardHeading != null) _shelfBar.ScrollBy(delta > 0 ? -_shelfColumns : _shelfColumns); else _scroll.ScrollByPixels(delta > 0 ? -244 : 244); }

    private void RefreshAppearance()
    {
        var c = Theme.Colors;
        BackColor = c.Surface;
        _heading.BackColor = c.Surface;
        _heading.ForeColor = c.Text;
        _heading.Font = Theme.BodyStrong;
        _gallery.BackColor = c.Surface;
        _scroll.BackColor = c.Surface;
        _shelfBar.BackColor = c.Surface; _shelfBar.Invalidate();

        foreach (Control child in _gallery.Controls)
        {
            if (child is not Panel card)
            {
                child.ForeColor = c.TextMuted;
                child.Font = Theme.Body;
                continue;
            }

            card.BackColor = c.SurfaceAlt;
            foreach (var frame in card.Controls.OfType<Panel>())
            {
                frame.BackColor = c.AccentSoft;
                frame.Invalidate();
                foreach (var picture in frame.Controls.OfType<PictureBox>())
                    picture.BackColor = c.AccentSoft;
            }

            foreach (var label in card.Controls.OfType<Label>())
            {
                label.BackColor = c.SurfaceAlt;
                label.ForeColor = Equals(label.Tag, "availability") && card.Tag is Book book
                    ? AvailabilityColor(book)
                    : c.Text;
                label.Font = Theme.Caption;
            }

            foreach (var button in card.Controls.OfType<CenteredIconButton>())
            {
                button.Font = Theme.BodyStrong;
                if (card.Tag is Book book)
                    SemanticActionStyle.Apply(button, book.LendableCopies > 0 ? SemanticAction.Accent : SemanticAction.Neutral);
            }
        }
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme();
        RefreshAppearance();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
            ClearCards();
        }
        base.Dispose(disposing);
    }
}
