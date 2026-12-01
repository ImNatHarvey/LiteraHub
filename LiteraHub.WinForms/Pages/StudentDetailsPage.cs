using System;
using FontAwesome.Sharp;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;
using LiteraHub.Core.Models;
using LiteraHub.Services.Students;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

/// <summary>In-shell, three-column student details with themed controls.</summary>
public sealed class StudentDetailsPage : ThemedUserControl
{
    private readonly IStudentService _service;
    private readonly Student? _original;
    private readonly bool _canHardDelete;
    private readonly bool _selfService;
    public bool IsBusy => _busy;
    public bool IsEditing => _editing;
    private readonly TableLayoutPanel _layout = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Margin = Padding.Empty, Padding = Padding.Empty };
    private readonly DetailsPageHeader _detailsHeader = new() { Dock = DockStyle.Fill };
    private readonly ScrollHost _scroll = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _surface = new() { Margin = Padding.Empty };
    private readonly DetailsActionFooter _actionFooter = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, UseStudentSizing = true };
    private readonly Button _save = new() { FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Text = "" };
    private readonly Button _archive = new() { FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Text = "" };
    private readonly Button _delete = new() { FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Text = "" };
    private readonly Button _cancel = new() { FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Text = "Cancel", Visible = false };
    private readonly CenteredIconButton _copyStudentId = new()
    {
        Text = "Copy ID",
        AccessibleName = "Copy Student ID",
        IconChar = IconChar.Copy,
        IconSize = 16,
        TextOnly = false,
        Visible = false,
        Cursor = Cursors.Hand
    };
    private readonly AvatarView _avatar = new();
    private readonly Dictionary<string, ThemedTextField> _inputs = new();
    private readonly Dictionary<string, Label> _viewInputs = new();
    private readonly Dictionary<string, (Label Caption, Control Control)> _fields = new();
    private readonly Label _studentHeading = new() { Text = "Student Information" };
    private readonly Label _addressHeading = new() { Text = "Address" };
    private const string NoProvince = "no-province";
    private readonly ThemedPsgcPicker _region = new("Select region");
    private readonly ThemedPsgcPicker _province = new("Select province");
    private readonly ThemedPsgcPicker _city = new("Select city / municipality");
    private readonly ThemedPsgcPicker _barangay = new("Select barangay");
    private readonly Button _upgradeAddress = new() { Text = "Select PSGC address", FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
    private readonly Label _addressPreview = new() { AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.TopLeft, Visible = false };
    private PsgcCatalog? _psgc;
    private bool _usePsgc;
    private readonly Label _contactHeading = new() { Text = "Personal & Contact", UseMnemonic = false };
    private readonly Button _birthDate = new() { FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ThemedFilterDropdown _gender = new(new[] { "Select Gender", "Male", "Female", "Other", "Prefer not to say" })
    {
        TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(12, 0, 8, 0)
    };
    private readonly ToolTip _toolTip = new();
    private readonly Label _viewBirthDate = new() { TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };
    private readonly Label _viewGender = new() { TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };
    private DateTime? _selectedBirthDate;
    private Image? _pendingPhoto;
    private bool _editing;
    private bool _busy;
    private readonly CatalogValidationController _validation = new();
    private bool _validationAttempted;
    private bool _arranging;
    private bool _responsive;
    private ThemedSectionCard _studentCard = null!;
    private ThemedSectionCard _addressCard = null!;
    private ThemedSectionCard _contactCard = null!;

    public event EventHandler? BackRequested;

    private readonly IPermissionService? _permissions;

    public StudentDetailsPage(IStudentService service, Student? student, bool canHardDelete, IPermissionService? permissions, bool selfService = false)
    {
        if (selfService && (student is null || canHardDelete)) throw new ArgumentException("An existing own student record is required.");
        if (!selfService) ArgumentNullException.ThrowIfNull(permissions);
        _selfService = selfService;
        _permissions = permissions;
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _canHardDelete = canHardDelete;
        _original = student;
        _editing = student is null;
        Dock = DockStyle.Fill;
        Padding = new Padding(Space.L, selfService ? 0 : Space.L, 0, Space.L);
        _detailsHeader.AlignBackToRightEdge = true;
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Space.L));
        // Shared header occupies the same 56px title row + 42px subtitle row.
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, selfService ? 0 : 98));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        _layout.Controls.Add(_detailsHeader, 0, 0);
        if (selfService) _detailsHeader.Visible = false;
        _layout.Controls.Add(_scroll, 0, 2);
        _layout.SetColumnSpan(_scroll, 2);
        _layout.Controls.Add(_actionFooter, 0, 3);

        AddInput("StudentNo", "Student ID", 30, student?.StudentNo ?? MakeStudentNumber());
        AddInput("FirstName", "First name", 100, student?.FirstName);
        AddInput("MiddleName", "Middle name (optional)", 100, student?.MiddleName);
        AddInput("LastName", "Last name", 100, student?.LastName);
        AddInput("HouseNo", "House number", 50, student?.HouseNo);
        AddInput("Street", "Street", 150, student?.Street);
        AddInput("Municipality", "Municipality", 100, student?.Municipality);
        AddInput("CityProvince", "City / province", 100, student?.CityProvince);
        AddInput("ZipCode", "ZIP code", 10, student?.ZipCode);
        AddInput("MobileNo", "Mobile number", 30, student?.MobileNo);
        AddInput("LandlineNo", "Landline (optional)", 30, student?.LandlineNo);
        AddInput("Email", "Email address", 150, student?.Email);
        AddSpecial("BirthDate", "Birthdate", _birthDate);
        AddSpecial("Gender", "Gender", _gender);
        AddGeographicField("PsgcRegion", "Region", _region);
        AddGeographicField("PsgcProvince", "Province", _province);
        AddGeographicField("PsgcCity", "City / municipality", _city);
        AddGeographicField("PsgcBarangay", "Barangay", _barangay);
        _usePsgc = student is null || student.RegionCode is not null;
        try { _psgc = PsgcCatalog.Instance; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException) { _psgc = null; }
        InitializeGeography(student);
        _region.SelectionChanged += (_, _) => { LoadProvinces(); SyncAddress(); };
        _province.SelectionChanged += (_, _) => { LoadCities(); SyncAddress(); };
        _city.SelectionChanged += (_, _) => { LoadBarangays(); SyncAddress(); };
        _barangay.SelectionChanged += (_, _) => SyncAddress();
        _upgradeAddress.Click += (_, _) =>
        {
            if (!_editing || _busy || _psgc is null) return;
            _usePsgc = true;
            InitializeGeography(null);
            SyncAddress();
            SetEditing(true);
        };
        foreach (var key in new[] { "HouseNo", "Street", "ZipCode" })
            _inputs[key].TextChanged += (_, _) => UpdateAddressPreview();
        foreach (var view in new[] { _viewBirthDate, _viewGender })
        {
            view.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.Colors.Border);
                e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, view.Width - 1), Math.Max(0, view.Height - 1));
            };
        }
        _selectedBirthDate = student?.BirthDate.Date ?? DateTime.Today.AddYears(-18);
        _gender.SelectedIndex = GenderIndex(student?.Gender);
        UpdateBirthDateCaption();
        _birthDate.Click += (_, _) => OpenBirthDatePicker();

        _studentCard = new ThemedSectionCard(_studentHeading, IconChar.UserGraduate);
        _addressCard = new ThemedSectionCard(_addressHeading, IconChar.Home);
        _contactCard = new ThemedSectionCard(_contactHeading, IconChar.UserAlt);
        _studentCard.AddFields(_avatar, _copyStudentId);
        _toolTip.SetToolTip(_copyStudentId, "Copy Student ID");
        _copyStudentId.Click += (_, _) =>
        {
            if (_busy || _original is null || string.IsNullOrWhiteSpace(_original.StudentNo)) return;
            try { Clipboard.SetText(_original.StudentNo); CatalogActionFeedback.Notify(this, "Student ID copied to clipboard."); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); ThemedMessageDialog.ShowAlert(FindForm(), "Copy Student ID", "Unable to copy the Student ID. Please try again.", danger: true); }
        };
        _contactCard.AddFields(_viewBirthDate, _viewGender);
        foreach (var (key, field) in _fields)
        {
            var card = key switch
            {
                "StudentNo" or "FirstName" or "MiddleName" or "LastName" => _studentCard,
                "HouseNo" or "Street" or "Municipality" or "CityProvince" or "ZipCode" or "PsgcRegion" or "PsgcProvince" or "PsgcCity" or "PsgcBarangay" => _addressCard,
                _ => _contactCard
            };
            card.AddFields(field.Caption, field.Control);
            if (_viewInputs.TryGetValue(key, out var view)) card.AddFields(view);
        }
        _addressCard.AddFields(_upgradeAddress, _addressPreview);
        _surface.Controls.AddRange(new Control[] { _studentCard, _addressCard, _contactCard });
        _actionFooter.Controls.AddRange(new Control[] { _delete, _archive, _save, _cancel });
        _actionFooter.Configure(_delete, _archive, _save, _cancel, () => false);
        _scroll.SetContent(_surface);
        Controls.Add(_layout);
        _toolTip.SetToolTip(_delete, _canHardDelete ? "Permanently delete this unreferenced student" : "Only administrators with HardDelete permission can delete students.");
        _delete.Enabled = _canHardDelete;
        _inputs["StudentNo"].Enabled = false;
        _avatar.Initials = Initials(student);
        if (student is not null)
        {
            try { _avatar.Photo = StudentPhotoStore.Load(student.StudentNo); }
            catch (IOException) { /* Missing/unreadable local photo: show initials. */ }
            catch (ArgumentException) { /* Invalid image cache. */ }
            catch (UnauthorizedAccessException) { /* Local photo access denied. */ }
        }

        _detailsHeader.BackRequested += (_, _) =>
        {
            if (!_busy) BackRequested?.Invoke(this, EventArgs.Empty);
        };

        _save.Click += async (_, _) =>
        {
            if (_busy) return;
            if (!_editing) { SetEditing(true); return; }
            await SaveAsync();
        };
        _cancel.Click += (_, _) => { if (_busy) return; _validation.Clear(); _validationAttempted = false; ResetValidationCaptions(); RestoreOriginal(); SetEditing(false); };
        _archive.Click += async (_, _) => await ToggleActiveAsync();
        _delete.Click += async (_, _) => await DeleteStudentAsync();
        _avatar.EditRequested += (_, _) => SelectPhoto();
        _save.Paint += (_, e) => DrawAction(e, _save, 0);
        _archive.Paint += (_, e) => DrawAction(e, _archive, 1);
        _delete.Paint += (_, e) => DrawAction(e, _delete, 2);
        _inputs["FirstName"].TextChanged += (_, _) => RefreshInitials();
        _inputs["LastName"].TextChanged += (_, _) => RefreshInitials();
        Resize += (_, _) => ArrangeForm();
        _scroll.Resize += (_, _) => ArrangeForm();
        _actionFooter.Resize += (_, _) => PositionFooterButtons();
        ConfigureValidation();
        SetEditing(_editing);
        ApplyTheme();
    }

    private static string MakeStudentNumber()
    {
        // Opaque, collision-resistant candidate; database StudentNo UNIQUE is authoritative.
        return "STU-" + RandomNumberGenerator.GetInt32(100000000, 1000000000).ToString(CultureInfo.InvariantCulture);
    }

    private static string Initials(Student? s) => s is null ? "?" :
        ((s.FirstName.Length > 0 ? s.FirstName[..1] : "") + (s.LastName.Length > 0 ? s.LastName[..1] : "")).ToUpperInvariant();

    private void RefreshInitials()
    {
        string first = _inputs["FirstName"].Text.Trim();
        string last = _inputs["LastName"].Text.Trim();
        _avatar.Initials = (first.Length > 0 ? first[..1] : "") + (last.Length > 0 ? last[..1] : "");
    }

    private void AddInput(string key, string caption, int max, string? value)
    {
        var field = new ThemedTextField { Text = value ?? "", MaxLength = max };
        _inputs.Add(key, field);
        AddSpecial(key, caption, field);
        var view = new Label
        {
            AutoSize = false,
            TabStop = false,
            UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 3, 12, 3),
            Visible = false,
            BorderStyle = BorderStyle.None,
            AutoEllipsis = false
        };
        view.Paint += (_, e) =>
        {
            using var border = new Pen(Theme.Colors.Border);
            e.Graphics.DrawRectangle(border, 0, 0,
                Math.Max(0, view.Width - 1), Math.Max(0, view.Height - 1));
        };
        _viewInputs.Add(key, view);
        _surface.Controls.Add(view);
    }

    private void AddSpecial(string key, string caption, Control field)
    {
        var label = new Label { Text = caption, TextAlign = ContentAlignment.MiddleLeft };
        _fields.Add(key, (label, field));
        _surface.Controls.Add(label);
        _surface.Controls.Add(field);
    }

    private void AddGeographicField(string key, string caption, ThemedPsgcPicker picker)
    {
        AddSpecial(key, caption, picker);
        var view = new Label
        {
            AutoSize = false,
            UseMnemonic = false,
            AutoEllipsis = true,
            TabStop = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 0, 8, 0)
        };
        view.Paint += (_, e) => { using var pen = new Pen(Theme.Colors.Border); e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, view.Width - 1), Math.Max(0, view.Height - 1)); };
        _viewInputs.Add(key, view);
        _surface.Controls.Add(view);
    }

    private string? ProvinceCode => _province.SelectedCode == NoProvince ? null : _province.SelectedCode;
    private void InitializeGeography(Student? student)
    {
        _region.SetOptions(_psgc?.Regions.Select(x => new ThemedPsgcPicker.Option(x.Code, x.Name)) ?? [], student?.RegionCode);
        LoadProvinces(student?.RegionCode is null ? null : student.ProvinceCode ?? NoProvince, student?.CityMunicipalityCode, student?.BarangayCode);
    }
    private void LoadProvinces(string? selected = null, string? city = null, string? barangay = null)
    {
        var options = (_psgc?.Provinces(_region.SelectedCode) ?? []).Select(x => new ThemedPsgcPicker.Option(x.Code, x.Name)).ToList();
        if ((_psgc?.Localities(_region.SelectedCode, null).Count ?? 0) > 0)
            options.Add(new ThemedPsgcPicker.Option(NoProvince, "Not applicable / Independent area"));
        if (options.Count == 1 && options[0].Code == NoProvince) selected = NoProvince;
        _province.SetOptions(options, selected);
        if (options.Count == 1 && options[0].Code == NoProvince) _province.Enabled = false;
        LoadCities(city, barangay);
    }
    private void LoadCities(string? selected = null, string? barangay = null)
    {
        _city.SetOptions(_province.SelectedCode is null ? [] : (_psgc?.Localities(_region.SelectedCode, ProvinceCode) ?? []).Select(x => new ThemedPsgcPicker.Option(x.Code, x.Name)), selected);
        LoadBarangays(barangay);
    }
    private void LoadBarangays(string? selected = null) => _barangay.SetOptions((_psgc?.Barangays(_city.SelectedCode) ?? []).Select(x => new ThemedPsgcPicker.Option(x.Code, _psgc!.BarangayCaption(x))), selected);
    private bool CompleteGeography() => _province.SelectedCode is not null && _psgc is not null && _psgc.TryResolve(_region.SelectedCode, ProvinceCode, _city.SelectedCode, _barangay.SelectedCode, out _);
    private void SyncAddress()
    {
        if (_usePsgc)
        {
            _inputs["Municipality"].Text = _city.SelectedName;
            _inputs["CityProvince"].Text = _province.SelectedCode == NoProvince ? _region.SelectedName : _province.SelectedName;
        }
        foreach (var picker in new[] { _region, _province, _city, _barangay }) _toolTip.SetToolTip(picker, picker.SelectedName);
        UpdateAddressPreview();
        RefreshValidationCaptions();
    }
    private void UpdateAddressPreview()
    {
        // Only reserve space for a real dataset failure, not an address summary.
        _addressPreview.Visible = _usePsgc && _psgc is null;
        _addressPreview.Text = _addressPreview.Visible
            ? "Offline PSGC data is unavailable. Existing records are preserved."
            : string.Empty;
        _toolTip.SetToolTip(_addressPreview, _addressPreview.Text);
        if (IsHandleCreated && _addressCard is not null) ArrangeForm();
    }
    private void UpdateGeographicVisibility()
    {
        foreach (var (key, picker) in new[] { ("PsgcRegion", _region), ("PsgcProvince", _province), ("PsgcCity", _city), ("PsgcBarangay", _barangay) })
        {
            _fields[key].Caption.Visible = _usePsgc;
            picker.Visible = _usePsgc && _editing;
            picker.TabStop = picker.Visible;
            var view = _viewInputs[key];
            view.Visible = _usePsgc && !_editing;
            view.Text = key switch
            {
                "PsgcRegion" => _original?.RegionName ?? "",
                "PsgcProvince" => _original?.ProvinceCode is null ? "Not applicable" : _original?.CityProvince ?? "",
                "PsgcCity" => _original?.Municipality ?? "",
                _ => _original?.BarangayName ?? ""
            };
            _toolTip.SetToolTip(view, view.Text);
        }
        foreach (var key in new[] { "Municipality", "CityProvince" })
        {
            _fields[key].Caption.Visible = !_usePsgc;
            _inputs[key].Visible = false;
            _inputs[key].TabStop = false;
            _viewInputs[key].Visible = !_usePsgc;
            _viewInputs[key].Text = _inputs[key].Text;
        }
        string[] addressTabOrder = _usePsgc
            ? new[] { "PsgcRegion", "PsgcProvince", "PsgcCity", "PsgcBarangay", "HouseNo", "ZipCode", "Street" }
            : new[] { "HouseNo", "Street", "Municipality", "CityProvince", "ZipCode" };
        for (int i = 0; i < addressTabOrder.Length; i++) _fields[addressTabOrder[i]].Control.TabIndex = i;
        _upgradeAddress.TabIndex = addressTabOrder.Length;
        _upgradeAddress.Visible = _editing && !_usePsgc;
        _upgradeAddress.Enabled = _psgc is not null;
        UpdateAddressPreview();
    }

    private void ArrangeForm()
    {
        if (_arranging || IsDisposed || Disposing || _scroll.ClientSize.Width <= 0 || _scroll.ClientSize.Height <= 0) return;
        _arranging = true;
        try
        {
            // Reserve the outer gutter for scrolling without narrowing the cards.
            int gutter = Math.Max(0, _scroll.ClientSize.Width - _actionFooter.ClientSize.Width);
            _scroll.ReservedRightGutter = gutter;
            int width = Math.Max(1, _scroll.ClientSize.Width - gutter);
            int viewport = _scroll.ClientSize.Height;

            int ArrangeCards(int width)
            {
                var layout = new ResponsiveSectionLayout(width);
                _responsive = layout.Columns == 1;
                int pad = layout.Padding;
                int studentWidth = layout.WidthAt(0, 3);
                int addressWidth = layout.WidthAt(1, 3);
                int contactWidth = layout.WidthAt(2, 3);
                int w = Math.Max(1, studentWidth - 2 * pad);
                int step = viewport < 600 ? 67 : 72;
                int a = _studentCard.ArrangeHeading(studentWidth, pad);
                int b = _addressCard.ArrangeHeading(addressWidth, pad);
                int c = _contactCard.ArrangeHeading(contactWidth, pad);
                void Field(string key, ref int top, int xOffset = 0, int? fieldWidth = null, bool compactAddress = false)
                {
                    var field = _fields[key];
                    int fw = fieldWidth ?? w;
                    field.Caption.SetBounds(pad + xOffset, top, fw, compactAddress ? 16 : 19);
                    field.Control.SetBounds(pad + xOffset, top + (compactAddress ? 18 : 24), fw, 40);
                    if (_viewInputs.TryGetValue(key, out var view))
                    {
                        view.Bounds = field.Control.Bounds;
                        if (key == "StudentNo" && _original is not null)
                        {
                            int buttonWidth = fw >= 240 ? 92 : 40;
                            int valueWidth = Math.Max(1, fw - buttonWidth - 6);
                            view.Width = valueWidth;
                            _copyStudentId.Text = buttonWidth == 40 ? "" : "Copy ID";
                            _copyStudentId.SetBounds(view.Right + 6, view.Top, buttonWidth, 40);
                            _copyStudentId.BringToFront();
                        }
                        if (!_editing || key == "StudentNo" || key == "Municipality" || key == "CityProvince") view.BringToFront();
                    }
                    top += compactAddress ? 60 : step;
                }
                int desiredAvatar = width >= 1300 ? 148 : width >= 1150 ? 120 : 78;
                int maxAvatar = viewport - a - pad - 4 * step - 8;
                int avatarSize = Math.Max(1, Math.Min(w, Math.Min(desiredAvatar, Math.Max(78, maxAvatar))));
                _avatar.SetBounds(pad + (w - avatarSize) / 2, a, avatarSize, avatarSize);
                a += avatarSize + 6;
                foreach (var key in new[] { "StudentNo", "FirstName", "MiddleName", "LastName" }) Field(key, ref a);
                w = Math.Max(1, addressWidth - 2 * pad);
                if (_usePsgc)
                {
                    bool denseAddress = viewport < 600;
                    foreach (var key in new[] { "PsgcRegion", "PsgcProvince", "PsgcCity", "PsgcBarangay" })
                        Field(key, ref b, compactAddress: denseAddress);
                    if (w >= 250)
                    {
                        const int fieldGap = 10;
                        int leftWidth = (w - fieldGap) / 2;
                        int sameRow = b;
                        Field("HouseNo", ref sameRow, 0, leftWidth, denseAddress);
                        Field("ZipCode", ref b, leftWidth + fieldGap, w - leftWidth - fieldGap, denseAddress);
                        Field("Street", ref b, compactAddress: denseAddress);
                    }
                    else
                    {
                        foreach (var key in new[] { "HouseNo", "Street", "ZipCode" })
                            Field(key, ref b, compactAddress: denseAddress);
                    }
                }
                else
                {
                    foreach (var key in new[] { "HouseNo", "Street", "Municipality", "CityProvince", "ZipCode" }) Field(key, ref b);
                }
                if (!_usePsgc && _editing) { _upgradeAddress.SetBounds(pad, b, w, 36); b += 44; }
                if (_usePsgc && _psgc is null)
                {
                    _addressPreview.SetBounds(pad, b, w, Math.Max(42, TextRenderer.MeasureText(_addressPreview.Text, _addressPreview.Font, new Size(Math.Max(w, 30), 10000), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height + 4));
                    b += _addressPreview.Height;
                }
                w = Math.Max(1, contactWidth - 2 * pad);
                foreach (var key in new[] { "BirthDate", "Gender", "MobileNo", "LandlineNo", "Email" }) Field(key, ref c);
                _viewBirthDate.Bounds = _birthDate.Bounds;
                _viewGender.Bounds = _gender.Bounds;
                _viewBirthDate.BringToFront();
                _viewGender.BringToFront();
                return layout.Place(new[] { _studentCard, _addressCard, _contactCard },
                    new[] { a + pad, b + pad, c + pad }, viewport);
            }

            int height = ArrangeCards(width);
            int targetHeight = Math.Max(height, viewport);
            if (_surface.Height != targetHeight) _surface.Height = targetHeight;
            _scroll.RefreshMetrics();
            PositionFooterButtons();
            _save.Invalidate(); _archive.Invalidate(); _delete.Invalidate();
        }
        finally { _arranging = false; }
    }

    private void PositionFooterButtons()
    {
        _actionFooter.ArrangeActions();
        // Preserve existing Student edit-mode visibility semantics.
        _cancel.Visible = _original is not null && _editing;
    }

    private void SelectPhoto()
    {
        if (!_editing || _busy) return;
        using var picker = new OpenFileDialog
        {
            Title = "Select Student Photo",
            Filter = "Images (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg",
            CheckFileExists = true,
            Multiselect = false
        };
        if (picker.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            using var stream = File.OpenRead(picker.FileName);
            if (stream.Length > 5_000_000) throw new InvalidOperationException("Maximum photo size is 5 MB.");
            using var image = Image.FromStream(stream, false, true);
            var bitmap = new Bitmap(256, 256);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int square = Math.Min(image.Width, image.Height);
                var crop = new Rectangle((image.Width - square) / 2, (image.Height - square) / 2, square, square);
                g.DrawImage(image, new Rectangle(0, 0, 256, 256), crop, GraphicsUnit.Pixel);
            }
            _pendingPhoto?.Dispose();
            _pendingPhoto = bitmap;
            _avatar.Photo = (Image)bitmap.Clone();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException or UnauthorizedAccessException or InvalidOperationException)
        {
            ThemedMessageDialog.ShowAlert(FindForm(), "Student Photo", "Unable to load image: " + ex.Message, danger: true);
        }
    }

    private void OpenBirthDatePicker()
    {
        if (!_editing || _busy) return;
        using var picker = new ThemedBirthDateDialog(_selectedBirthDate ?? DateTime.Today.AddYears(-18));
        if (picker.ShowDialog(FindForm()) != DialogResult.OK) return;
        _selectedBirthDate = picker.SelectedDate;
        UpdateBirthDateCaption();
    }

    private void UpdateBirthDateCaption() => _birthDate.Text = _selectedBirthDate is DateTime date
        ? "  " + date.ToString("MMMM d, yyyy", CultureInfo.CurrentCulture) + "  ▾" : "  Select birthdate  ▾";

    private static int GenderIndex(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "male" => 1,
        "female" => 2,
        "other" => 3,
        "prefer not to say" => 4,
        _ => 0
    };

    private void SetEditing(bool editing)
    {
        _editing = editing;
        _copyStudentId.Visible = _original is not null;

        // EXACTLY like Book View: the original editor control is hidden and
        // a non-focusable themed value label occupies its place. Never set
        // ThemedTextField.ReadOnly in View mode; its own internal display label
        // obscures the border and caused the broken corner-only rectangles.
        foreach (var (key, field) in _inputs)
        {
            bool displayOnly = !editing || key == "StudentNo";
            field.ReadOnly = false;
            field.Enabled = true;
            field.TabStop = !displayOnly;
            field.Visible = !displayOnly;

            var view = _viewInputs[key];
            view.Text = field.Text;
            view.Visible = displayOnly;
            view.TabStop = false;
            if (displayOnly) view.BringToFront();
        }

        _viewBirthDate.Text = _selectedBirthDate?.ToString("MMMM d, yyyy", CultureInfo.CurrentCulture) ?? "Not specified";
        _viewGender.Text = _gender.SelectedIndex > 0
            ? new[] { "", "Male", "Female", "Other", "Prefer not to say" }[_gender.SelectedIndex]
            : "Not specified";
        _viewBirthDate.Visible = !editing;
        _viewGender.Visible = !editing;
        _birthDate.Visible = editing;
        _gender.Visible = editing;
        _birthDate.Enabled = editing;
        _gender.Enabled = editing;
        if (!editing)
        {
            _viewBirthDate.BringToFront();
            _viewGender.BringToFront();
        }

        UpdateGeographicVisibility();
        _avatar.Editable = editing;
        _toolTip.SetToolTip(_avatar, editing ? "Change student photo" : null);
        _save.AccessibleName = _selfService ? (editing ? "Save Changes" : "Edit Details") : (editing ? "Save Student" : "Edit Student");
        // Match Book Editor: the three action buttons retain their positions
        // and remain visible for an existing record in View and Edit.
        _save.Visible = _selfService || _permissions?.Can(_original is null ? RolePermission.StudentsAdd : RolePermission.StudentsEdit) == true;
        _archive.Visible = !_selfService && _original is not null && _permissions?.Can(RolePermission.StudentsArchiveRestore) == true;
        _archive.AccessibleName = _original?.IsActive == false ? "Restore Student" : "Archive Student";
        _delete.Visible = !_selfService && _original is not null && _canHardDelete;
        _delete.Enabled = _canHardDelete && !_busy;
        _cancel.Visible = _original is not null && editing;
        _detailsHeader.HeadingText = _original is null ? "Add Student" : editing ? "Edit Student" : "Student Details";
        _detailsHeader.SubtitleText = _original is null ? "Register a new student." : editing ? "Update student information." : "Viewing student record.";
        _detailsHeader.BackEnabled = !_busy;
        if (IsHandleCreated)
        {
            ArrangeForm();
            PositionFooterButtons();
        }
        _save.Invalidate();
        _archive.Invalidate();
        _delete.Invalidate();
    }

    private void RestoreOriginal()
    {
        if (_original is null) return;
        foreach (var (key, value) in new Dictionary<string, string?>
        {
            ["StudentNo"] = _original.StudentNo,
            ["FirstName"] = _original.FirstName,
            ["MiddleName"] = _original.MiddleName,
            ["LastName"] = _original.LastName,
            ["HouseNo"] = _original.HouseNo,
            ["Street"] = _original.Street,
            ["Municipality"] = _original.Municipality,
            ["CityProvince"] = _original.CityProvince,
            ["ZipCode"] = _original.ZipCode,
            ["MobileNo"] = _original.MobileNo,
            ["LandlineNo"] = _original.LandlineNo,
            ["Email"] = _original.Email
        }) _inputs[key].Text = value ?? "";
        _usePsgc = _original.RegionCode is not null;
        InitializeGeography(_original);
        _selectedBirthDate = _original.BirthDate.Date;
        UpdateBirthDateCaption();
        _gender.SelectedIndex = GenderIndex(_original.Gender);
        _pendingPhoto?.Dispose(); _pendingPhoto = null;
        try { _avatar.Photo = StudentPhotoStore.Load(_original.StudentNo); }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { _avatar.Photo = null; }
    }

    private StudentInput Collect() => new(
        _inputs["StudentNo"].Text, _inputs["FirstName"].Text, _inputs["MiddleName"].Text,
        _inputs["LastName"].Text, _inputs["HouseNo"].Text, _inputs["Street"].Text,
        _inputs["Municipality"].Text, _inputs["CityProvince"].Text, _inputs["ZipCode"].Text,
        _selectedBirthDate!.Value.Date,
        _gender.SelectedIndex == 0 ? "" : new[] { "", "Male", "Female", "Other", "Prefer not to say" }[_gender.SelectedIndex],
        _inputs["MobileNo"].Text, _inputs["LandlineNo"].Text, _inputs["Email"].Text)
    {
        RegionCode = _usePsgc ? _region.SelectedCode : null,
        ProvinceCode = _usePsgc ? ProvinceCode : null,
        CityMunicipalityCode = _usePsgc ? _city.SelectedCode : null,
        BarangayCode = _usePsgc ? _barangay.SelectedCode : null
    };

    private void ConfigureValidation()
    {
        // Mirror StudentService.Validate required fields. Existing caption rows
        // carry inline warnings without increasing form or horizontal width.
        RegisterText("StudentNo", () => !string.IsNullOrWhiteSpace(_inputs["StudentNo"].Text),
            "Student ID is required.");
        RegisterText("FirstName", () => !string.IsNullOrWhiteSpace(_inputs["FirstName"].Text),
            "First name is required.");
        RegisterText("LastName", () => !string.IsNullOrWhiteSpace(_inputs["LastName"].Text),
            "Last name is required.");

        RegisterText("HouseNo", () => !string.IsNullOrWhiteSpace(_inputs["HouseNo"].Text),
            "House number is required.");
        RegisterText("Street", () => !string.IsNullOrWhiteSpace(_inputs["Street"].Text),
            "Street is required.");
        RegisterText("Municipality", () => _usePsgc || !string.IsNullOrWhiteSpace(_inputs["Municipality"].Text),
            "Municipality is required.");
        RegisterText("CityProvince", () => _usePsgc || !string.IsNullOrWhiteSpace(_inputs["CityProvince"].Text),
            "City/province is required.");
        _validation.Register(_region, () => !_usePsgc || _region.SelectedCode is not null, "Select a region.");
        _validation.Register(_province, () => !_usePsgc || _province.SelectedCode is not null, "Select a province or independent area.");
        _validation.Register(_city, () => !_usePsgc || _city.SelectedCode is not null, "Select a city or municipality.");
        _validation.Register(_barangay, () => !_usePsgc || CompleteGeography(), "Select a valid barangay and complete geographic hierarchy.");
        RegisterText("ZipCode", () => !string.IsNullOrWhiteSpace(_inputs["ZipCode"].Text),
            "ZIP code is required.");

        _validation.Register(_birthDate,
            () => _selectedBirthDate.HasValue &&
                  _selectedBirthDate.Value.Date >= new DateTime(1900, 1, 1) &&
                  _selectedBirthDate.Value.Date <= DateTime.Today,
            "Select a birthdate between 1900 and today.");
        _birthDate.TextChanged += (_, _) => RefreshValidationCaptions();

        _validation.Register(_gender,
            () => _gender.SelectedIndex > 0,
            "Select a gender.");
        _gender.SelectedIndexChanged += (_, _) => RefreshValidationCaptions();

        RegisterText("MobileNo", () => !string.IsNullOrWhiteSpace(_inputs["MobileNo"].Text),
            "Mobile number is required.");
        RegisterText("Email", () =>
        {
            string email = _inputs["Email"].Text.Trim();
            return email.Length > 0 &&
                System.Net.Mail.MailAddress.TryCreate(email, out var parsed) &&
                string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase);
        }, "Enter a valid email address (required).");
        // Middle name and landline remain optional, per StudentService.
    }

    private void RegisterText(string key, Func<bool> predicate, string error)
    {
        var control = _inputs[key];
        _validation.Register(control, predicate, error);
        control.TextChanged += (_, _) => RefreshValidationCaptions();
    }

    private void RefreshValidationCaptions()
    {
        if (!_validationAttempted || IsDisposed || Disposing) return;
        foreach (var (key, label) in new (string Key, string Caption)[]
        {
            ("StudentNo", "Student ID"),
            ("FirstName", "First name"),
            ("LastName", "Last name"),
            ("HouseNo", "House number"),
            ("Street", "Street"),
            ("Municipality", "Municipality"),
            ("CityProvince", "City / province"),
            ("ZipCode", "ZIP code"),
            ("MobileNo", "Mobile number"),
            ("Email", "Email address")
        })
        {
            bool invalid = _inputs[key].HasValidationError;
            string warning = key == "Email" ? "Invalid email" : "Required";
            UpdateValidationCaption(key, label, invalid, warning);
        }

        bool birthInvalid = !_selectedBirthDate.HasValue ||
                            _selectedBirthDate.Value.Date < new DateTime(1900, 1, 1) ||
                            _selectedBirthDate.Value.Date > DateTime.Today;
        UpdateValidationCaption("BirthDate", "Birthdate", birthInvalid, "Invalid date");
        UpdateValidationCaption("Gender", "Gender", _gender.SelectedIndex == 0, "Required");
        UpdateValidationCaption("PsgcRegion", "Region", _usePsgc && _region.SelectedCode is null, "Required");
        UpdateValidationCaption("PsgcProvince", "Province", _usePsgc && _province.SelectedCode is null, "Required");
        UpdateValidationCaption("PsgcCity", "City / municipality", _usePsgc && _city.SelectedCode is null, "Required");
        UpdateValidationCaption("PsgcBarangay", "Barangay", _usePsgc && !CompleteGeography(), "Required");
    }

    private void UpdateValidationCaption(string key, string name, bool invalid, string warning)
    {
        if (!_fields.TryGetValue(key, out var field)) return;
        field.Caption.Text = invalid ? name + " • " + warning : name;
        field.Caption.ForeColor = invalid ? Theme.Colors.Danger : Theme.Colors.Text;
        field.Caption.AutoEllipsis = true;
    }

    private void ResetValidationCaptions()
    {
        foreach (var (key, field) in _fields)
        {
            // Retain the original captions, including optional-field labels.
            string caption = key switch
            {
                "StudentNo" => "Student ID",
                "FirstName" => "First name",
                "MiddleName" => "Middle name (optional)",
                "LastName" => "Last name",
                "HouseNo" => "House number",
                "Street" => "Street",
                "Municipality" => "Municipality",
                "CityProvince" => "City / province",
                "ZipCode" => "ZIP code",
                "PsgcRegion" => "Region",
                "PsgcProvince" => "Province",
                "PsgcCity" => "City / municipality",
                "PsgcBarangay" => "Barangay",
                "BirthDate" => "Birthdate",
                "Gender" => "Gender",
                "MobileNo" => "Mobile number",
                "LandlineNo" => "Landline (optional)",
                "Email" => "Email address",
                _ => field.Caption.Text
            };
            field.Caption.Text = caption;
            field.Caption.ForeColor = Theme.Colors.Text;
        }
    }

    private async Task SaveAsync()
    {
        if (_busy) return;
        _validationAttempted = true;
        if (_validation.Validate().Count > 0)
        {
            RefreshValidationCaptions();
            _validation.ShowSummary(FindForm(), "this student");
            if (!IsDisposed && !Disposing) _validation.FocusFirstInvalid();
            return;
        }
        bool creating = _original is null;
        _busy = true;
        _save.Enabled = false;
        try
        {
            var result = _original is null ? await _service.CreateAsync(Collect()) : await _service.UpdateAsync(_original.StudentId, Collect());
            if (IsDisposed || Disposing) return;
            if (!result.Success)
            {
                ThemedMessageDialog.ShowAlert(FindForm(), "Student Validation", result.Error ?? "Unable to save student.");
                return;
            }
            if (_pendingPhoto is not null)
            {
                try { StudentPhotoStore.Save(_inputs["StudentNo"].Text, _pendingPhoto); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ThemedMessageDialog.ShowAlert(FindForm(), "Student Saved", "Student was saved, but the local photo could not be stored: " + ex.Message);
                }
            }
            _validation.Clear();
            _validationAttempted = false;
            ResetValidationCaptions();
            CatalogActionFeedback.Notify(this,
                _selfService ? "Personal information updated successfully." : creating ? "Student added successfully." : "Student updated successfully.");
            BackRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing) ThemedMessageDialog.ShowAlert(FindForm(), "Students", ex.Message, danger: true);
        }
        finally { _busy = false; if (!IsDisposed && !Disposing) _save.Enabled = true; }
    }

    private async Task ToggleActiveAsync()
    {
        if (_selfService || _original is null || _busy) return;
        bool active = !_original.IsActive;
        if (!ThemedMessageDialog.Confirm(FindForm(), active ? "Restore Student" : "Archive Student",
                active ? "Restore this student record? An account disabled by this record's archival will be enabled if eligible. Other disabled accounts stay disabled."
                    : "Archive this student record? Any currently active linked account will be disabled and existing sessions will end. Borrowing history is retained.", danger: !active,
                confirmText: active ? "Restore" : "Archive")) return;
        _busy = true;
        _archive.Enabled = false;
        try
        {
            var result = await _service.SetActiveAsync(_original.StudentId, active);
            if (IsDisposed || Disposing) return;
            if (result.Success)
            {
                CatalogActionFeedback.Notify(this,
                    active ? "Student restored successfully." : "Student archived successfully.");
                BackRequested?.Invoke(this, EventArgs.Empty);
            }
            else ThemedMessageDialog.ShowAlert(FindForm(), "Student Status", result.Error ?? "Operation failed.", danger: true);
        }
        catch (Exception ex) { if (!IsDisposed && !Disposing) ThemedMessageDialog.ShowAlert(FindForm(), "Student Status", ex.Message, danger: true); }
        finally { _busy = false; if (!IsDisposed && !Disposing) _archive.Enabled = true; }
    }


    private async Task DeleteStudentAsync()
    {
        if (_selfService || _original is null || _busy || !_canHardDelete) return;
        if (!ThemedMessageDialog.Confirm(FindForm(), "Permanently Delete Student",
                $"Permanently delete '{_original.FirstName} {_original.LastName}'?\n\n" +
                "This cannot be undone. Students with borrowing history or linked accounts cannot be deleted.",
                danger: true, confirmText: "Delete")) return;
        _busy = true;
        _delete.Enabled = false;
        _save.Enabled = false;
        _archive.Enabled = false;
        try
        {
            var result = await _service.DeleteAsync(_original.StudentId);
            if (IsDisposed || Disposing) return;
            if (result.Success)
            {
                // Photo cache is intentionally left untouched if local deletion fails;
                // database deletion is authoritative and always happens first.
                StudentPhotoStore.TryDelete(_original.StudentNo);
                CatalogActionFeedback.Notify(this, "Student deleted successfully.");
                BackRequested?.Invoke(this, EventArgs.Empty);
            }
            else
                ThemedMessageDialog.ShowAlert(FindForm(), "Delete Student",
                    result.Error ?? "Unable to delete student.", danger: true);
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
                ThemedMessageDialog.ShowAlert(FindForm(), "Delete Student", ex.Message, danger: true);
        }
        finally
        {
            _busy = false;
            if (!IsDisposed && !Disposing)
            {
                _delete.Enabled = _canHardDelete;
                _save.Enabled = true;
                _archive.Enabled = true;
            }
        }
    }

    // Same button label grouping, colors and icon geometry as BookEditorPage.
    private void DrawAction(PaintEventArgs e, Button button, int kind)
    {
        string label = kind == 0 ? (_selfService ? (_editing ? "Save Changes" : "Edit Details") : (_editing ? "Save Student" : "Edit Student"))
            : kind == 2 ? "Delete Student"
            : (_original?.IsActive == false ? "Restore Student" : "Archive Student");
        if (_responsive && button.Width < 130)
            label = kind == 0 ? (_editing ? "Save" : "Edit")
                : kind == 2 ? "Delete" : (_original?.IsActive == false ? "Restore" : "Archive");

        IconButtonContent.DrawAction(e, button, kind, label, _original?.IsActive == false);
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme();
        var c = Theme.Colors;
        _layout.BackColor = c.Background;
        _detailsHeader.ApplyTheme();
        _copyStudentId.Font = Theme.BodyStrong;
        SemanticActionStyle.Apply(_copyStudentId, SemanticAction.Neutral);
        _surface.BackColor = c.Background;
        _actionFooter.BackColor = c.Background;
        foreach (var section in new[] { _studentHeading, _addressHeading, _contactHeading })
        {
            section.BackColor = c.Surface;
            section.ForeColor = c.Text;
            section.Font = Theme.BodyStrong;
            section.TextAlign = ContentAlignment.MiddleLeft;
        }
        foreach (var field in _fields.Values)
        {
            field.Caption.BackColor = c.Surface;
            field.Caption.ForeColor = c.Text;
            field.Caption.Font = Theme.Body;
        }
        foreach (var value in _viewInputs.Values)
        {
            value.BackColor = c.SurfaceAlt;
            value.ForeColor = c.Text;
            value.Font = Theme.BodyStrong;
            value.Invalidate();
        }
        foreach (var value in new[] { _viewBirthDate, _viewGender })
        {
            value.BackColor = c.SurfaceAlt;
            value.ForeColor = c.Text;
            value.Font = Theme.BodyStrong;
        }
        _birthDate.BackColor = c.SurfaceAlt;
        _birthDate.ForeColor = c.Text;
        _birthDate.Font = Theme.Body;
        _birthDate.FlatAppearance.BorderColor = c.Border;
        _birthDate.FlatAppearance.BorderSize = 1;
        _birthDate.FlatAppearance.MouseOverBackColor = c.AccentSoft;
        _gender.ApplyTheme();
        foreach (var picker in new[] { _region, _province, _city, _barangay }) picker.ApplyTheme();
        _addressPreview.BackColor = c.Surface;
        _addressPreview.ForeColor = c.TextMuted;
        _addressPreview.Font = Theme.Body;
        _upgradeAddress.BackColor = c.SurfaceAlt;
        _upgradeAddress.ForeColor = c.Text;
        _upgradeAddress.Font = Theme.Body;
        _upgradeAddress.FlatAppearance.BorderColor = c.Border;
        _upgradeAddress.FlatAppearance.MouseOverBackColor = c.AccentSoft;
        foreach (var button in new[] { _cancel, _archive })
        {
            button.BackColor = c.SurfaceAlt;
            button.ForeColor = c.Text;
            button.Font = Theme.Body;
            button.FlatAppearance.BorderColor = c.Border;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.MouseOverBackColor = c.AccentSoft;
        }
        // Match BookEditorPage's three action styles and interactive states.
        _save.BackColor = Color.FromArgb(34, 139, 86);
        _save.ForeColor = Color.White;
        _save.Font = Theme.BodyStrong;
        _save.FlatAppearance.BorderSize = 0;
        _save.FlatAppearance.MouseOverBackColor = Color.Empty;
        _save.FlatAppearance.MouseDownBackColor = Color.Empty;

        _archive.BackColor = c.Surface;
        _archive.ForeColor = c.Text;
        _archive.Font = Theme.BodyStrong;
        _archive.FlatAppearance.BorderColor = c.Border;
        _archive.FlatAppearance.BorderSize = 1;
        _archive.FlatAppearance.MouseOverBackColor = Color.Empty;
        _archive.FlatAppearance.MouseDownBackColor = Color.Empty;

        Color deleteRed = Color.FromArgb(255, 143, 137);
        _delete.BackColor = deleteRed;
        _delete.ForeColor = Color.White;
        _delete.Font = Theme.BodyStrong;
        _delete.FlatAppearance.BorderSize = 0;
        _delete.FlatAppearance.MouseOverBackColor = ControlPaint.Dark(deleteRed, 0.12f);
        _delete.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(deleteRed, 0.23f);
        _actionFooter.ApplyActionStyles();
        // Shared DetailsPageHeader refreshes itself when the theme changes.
        _avatar.Invalidate();
        ArrangeForm();
        RefreshValidationCaptions();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _pendingPhoto?.Dispose();
            _toolTip.Dispose();
            _validation.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class AvatarView : Control
    {
        private string _initials = "?";
        private Image? _photo;
        private bool _editable;
        private bool _hover;
        public event EventHandler? EditRequested;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Editable
        {
            get => _editable;
            set
            {
                _editable = value;
                _hover = false;
                TabStop = value;
                AccessibleName = value ? "Change student photo" : "Student photo";
                AccessibleRole = value ? AccessibleRole.PushButton : AccessibleRole.Graphic;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }
        private bool IsInside(Point p)
        {
            var r = AvatarBounds;
            double x = (p.X - r.Left - r.Width / 2.0) / (r.Width / 2.0);
            double y = (p.Y - r.Top - r.Height / 2.0) / (r.Height / 2.0);
            return x * x + y * y <= 1;
        }
        private Rectangle AvatarBounds => new(2, 2, Math.Max(1, Width - 5), Math.Max(1, Height - 5));
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hover = _editable && IsInside(e.Location);
            if (_hover == hover) return;
            _hover = hover;
            Cursor = hover ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = false;
            Cursor = Cursors.Default;
            Invalidate();
        }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (_editable && e.Button == MouseButtons.Left && IsInside(e.Location))
                EditRequested?.Invoke(this, EventArgs.Empty);
        }
        protected override bool IsInputKey(Keys keyData) =>
            _editable && (keyData == Keys.Enter || keyData == Keys.Space) || base.IsInputKey(keyData);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_editable && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space))
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                EditRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Initials { get => _initials; set { _initials = string.IsNullOrWhiteSpace(value) ? "?" : value.ToUpperInvariant(); Invalidate(); } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Image? Photo { get => _photo; set { if (ReferenceEquals(_photo, value)) return; var previous = _photo; _photo = value; previous?.Dispose(); Invalidate(); } }
        public AvatarView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = false;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var c = Theme.Colors;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = AvatarBounds;
            if (_editable && (_hover || Focused))
            {
                // Render the original avatar, then downsample and smoothly upscale
                // it inside the circular clip. The original photo remains untouched.
                using var original = new Bitmap(rect.Width, rect.Height);
                using (var canvas = Graphics.FromImage(original))
                {
                    canvas.SmoothingMode = SmoothingMode.AntiAlias;
                    DrawAvatar(canvas, new Rectangle(Point.Empty, original.Size));
                }
                using var small = new Bitmap(Math.Max(1, rect.Width / 7), Math.Max(1, rect.Height / 7));
                using (var canvas = Graphics.FromImage(small))
                {
                    canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    canvas.DrawImage(original, new Rectangle(Point.Empty, small.Size));
                }
                using var clip = new GraphicsPath();
                clip.AddEllipse(rect);
                var state = g.Save();
                g.SetClip(clip);
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(small, rect);
                using (var shade = new SolidBrush(Color.FromArgb(185, c.Surface)))
                    g.FillEllipse(shade, rect);
                g.Restore(state);

                // Same square-and-pencil geometry as the Save Student action.
                var iconState = g.Save();
                g.TranslateTransform(rect.Left + rect.Width / 2f, rect.Top + rect.Height / 2f);
                float scale = Math.Clamp(rect.Width / 70f, 1f, 1.7f);
                g.ScaleTransform(scale, scale);
                using (var pen = new Pen(c.Text, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, -8, -7, 1, -7);
                    g.DrawLine(pen, -8, -7, -8, 8);
                    g.DrawLine(pen, -8, 8, 7, 8);
                    g.DrawLine(pen, 7, 8, 7, 1);
                    g.DrawLine(pen, -2, 3, 8, -7);
                    g.DrawLine(pen, -3, 5, -2, 3);
                }
                g.Restore(iconState);
            }
            else DrawAvatar(g, rect);
            using var border = new Pen(_editable && Focused ? c.Accent : c.Border, 2f);
            g.DrawEllipse(border, rect);
        }
        private void DrawAvatar(Graphics g, Rectangle rect)
        {
            var c = Theme.Colors;
            using var bg = new SolidBrush(c.AccentSoft);
            g.FillEllipse(bg, rect);
            if (_photo is not null)
            {
                using var clip = new GraphicsPath();
                clip.AddEllipse(rect);
                var state = g.Save();
                g.SetClip(clip);
                g.DrawImage(_photo, rect);
                g.Restore(state);
            }
            else
            {
                using var font = new Font(Theme.Title.FontFamily, Math.Max(12, Height * .3f), FontStyle.Bold);
                using var centered = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap
                };
                using var ink = new SolidBrush(c.Accent);
                g.DrawString(_initials, font, ink, rect, centered);
            }
        }
        protected override void Dispose(bool disposing) { if (disposing) _photo?.Dispose(); base.Dispose(disposing); }
    }

}

/// <summary>Local Windows profile photo cache, not a shared/database attachment.</summary>
internal static class StudentPhotoStore
{
    private static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteraHub", "StudentPhotos");
    private static string PathFor(string studentNo)
    {
        byte[] key = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(studentNo));
        return Path.Combine(DirectoryPath, Convert.ToHexString(key) + ".png");
    }
    public static void TryDelete(string studentNo)
    {
        try { string file = PathFor(studentNo); if (File.Exists(file)) File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    public static Image? Load(string studentNo)
    {
        string path = PathFor(studentNo);
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        using var decoded = Image.FromStream(stream);
        return new Bitmap(decoded);
    }
    public static void Save(string studentNo, Image photo)
    {
        Directory.CreateDirectory(DirectoryPath);
        string path = PathFor(studentNo);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            photo.Save(temporary, System.Drawing.Imaging.ImageFormat.Png);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
