using System.Text.Json;
using FrameLink.App.Infrastructure;
using FrameLink.Core.Models;
using FrameLink.Core.Services;
using FrameLink.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App.Pages;

/// <summary>
/// Art Studio (mục 5.4 + 9.5): thư viện (trái) → xem trước trên bức tường mô phỏng (giữa) →
/// thuộc tính: matte, crop, độ sáng, slideshow, bộ sưu tập theo giờ (phải). Nút chính "Đặt lên The Frame".
/// </summary>
public sealed class ArtPage : PageBase
{
    private const string RotateRule = "Đổi tranh theo giờ";
    private static readonly string[] MatteTypes = { "none", "modern", "shadowbox", "flexible", "panoramic", "triptych", "mix", "squares" };
    private static readonly string[] MatteColors = { "polar", "neutral", "antique", "warm", "sand", "seafoam", "sage", "burgandy", "navy", "apricot", "byzantine", "lavender", "redorange", "skyblue", "turqoise" };

    private readonly ListView _library = new() { SelectionMode = ListViewSelectionMode.Single, Height = 520 };
    private readonly Image _preview = new() { Stretch = Stretch.UniformToFill };
    private readonly Border _matte = new();
    private readonly ComboBox _matteType = new() { Header = "Kiểu viền (matte)", ItemsSource = MatteTypes, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _matteColor = new() { Header = "Màu viền", ItemsSource = MatteColors, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _anchor = new() { Header = "Vùng crop khi nhập ảnh", ItemsSource = new[] { "Giữa", "Trên", "Dưới", "Trái", "Phải" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Slider _brightness = new() { Header = "Độ sáng Art Mode", Minimum = 1, Maximum = 10, StepFrequency = 1, Value = 5 };
    private readonly ToggleSwitch _artMode = new() { Header = "Art Mode", OnContent = "Bật", OffContent = "Tắt" };
    private readonly NumberBox _slideMinutes = new() { Header = "Slideshow (phút, 0 = tắt)", Minimum = 0, Maximum = 1440, Value = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
    private readonly CheckBox _shuffle = new() { Content = "Trộn ngẫu nhiên" };
    private readonly ComboBox _collections = new() { Header = "Bộ sưu tập", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ToggleSwitch _rotate = new() { Header = "Đổi tranh theo giờ trong ngày", OnContent = "Bật", OffContent = "Tắt" };
    private readonly InfoBar _banner = Banner("Art Studio đang ở chế độ chỉ cục bộ",
        "TV này chưa mở Art Mode API (bị gỡ ở một số firmware 2022, khôi phục qua bản cập nhật 2024). Bạn vẫn quản lý thư viện trên PC; hãy cập nhật firmware TV hoặc dùng SmartThings.",
        InfoBarSeverity.Warning);
    private readonly TextBlock _storage = Caption("");
    private FileSystemWatcher? _watcher;
    private bool _loading;

    public ArtPage()
    {
        _library.SelectionChanged += (_, _) => ShowPreview();
        _matteType.SelectionChanged += (_, _) => UpdateMattePreview();
        _matteColor.SelectionChanged += (_, _) => UpdateMattePreview();
        _brightness.PointerCaptureLost += (_, _) => Ui.Run(SetBrightnessAsync);
        _brightness.KeyUp += (_, _) => Ui.Run(SetBrightnessAsync);
        _artMode.Toggled += (_, _) => { if (!_loading) Ui.Run(SetArtModeAsync); };
        _rotate.Toggled += (_, _) => { if (!_loading) SaveRotateRule(); };

        // ── Trái: thư viện ──
        var left = Section("Thư viện", VStack(S8,
            HStack(S8, Btn("Thêm ảnh", Glyph.Add, AddImagesAsync, accent: true), Btn("Thư mục theo dõi", Glyph.Folder, PickWatchFolderAsync)),
            _anchor, _library, _storage));

        // ── Giữa: bức tường mô phỏng ──
        _matte.Padding = new Thickness(0);
        _matte.Child = _preview;
        var frame = new Border
        {
            Child = _matte,
            BorderThickness = new Thickness(14),
            BorderBrush = Solid(Windows.UI.Color.FromArgb(255, 0x2B, 0x22, 0x1A)), // viền gỗ tối của The Frame
            Width = 576, Height = 324 + 28,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var wall = new Border
        {
            Background = Solid(Windows.UI.Color.FromArgb(255, 0xE9, 0xE2, 0xD6)),
            CornerRadius = new CornerRadius(8), Height = 480,
            Child = frame,
        };
        var place = new Button
        {
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            Content = HStack(S8, Icon(Glyph.Upload), Ui.Text("Đặt lên The Frame", wrap: false)),
            HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(S24, S12, S24, S12),
        };
        place.Click += (_, _) => Ui.Run(PlaceOnTvAsync, place);
        var center = VStack(S16, Section("Xem trước trên tường", wall), place);

        // ── Phải: thuộc tính ──
        var right = VStack(S16,
            Section("Thuộc tính", VStack(S12, _matteType, _matteColor, _brightness, _artMode)),
            Section("Slideshow", VStack(S8, _slideMinutes, _shuffle, Btn("Áp dụng", Glyph.Play, ApplySlideshowAsync))),
            Section("Bộ sưu tập", VStack(S8, _collections,
                HStack(S8, Btn("Thêm ảnh này", Glyph.Add, AddToCollection), Btn("Mới…", Glyph.Add, NewCollectionAsync)),
                _rotate, Caption("Mỗi bộ sưu tập có khung giờ (ví dụ Sáng 06–12h, Tối 18–23h) và độ sáng riêng; FrameLink đổi tranh mỗi 30 phút."))));

        var cols = Ui.Grid("320,*,300", colSpacing: S16);
        cols.Add(left.At(0, 0), center.At(0, 1), right.At(0, 2));
        Content = PageScroll("Art Studio", VStack(S16, _banner, cols), Btn("Ảnh trên TV", Glyph.Art, ShowTvContentAsync));
    }

    public override void OnShown()
    {
        var s = Session;
        _banner.IsOpen = s is not null && !s.Profile.Capabilities.Art;
        LoadLibrary();
        LoadCollections();
        _loading = true;
        _rotate.IsOn = Host.Automations.List().Any(a => a.Name == RotateRule && a.Enabled);
        _loading = false;
        if (s is not null)
        {
            var n = Host.ArtRepo.CountOnTv(s.Profile.DeviceId);
            _storage.Text = $"{n} ảnh FrameLink đã tải lên TV" + (Host.Art.StorageWarning(s) ? " · ⚠ nên dọn ảnh cũ ít hiển thị" : "");
            if (s.Profile.Capabilities.Art) Ui.Run(LoadTvStateAsync);
        }
        StartWatcher(Host.Settings.Get("art_watch_folder"));
    }

    private async Task LoadTvStateAsync()
    {
        var s = Session;
        if (s is null || s.State != TvConnectionState.Connected) return;
        await using var ch = Host.Art.OpenChannel(s);
        _loading = true;
        try
        {
            _artMode.IsOn = await ch.GetArtModeAsync();
            if (await ch.GetBrightnessAsync() is int b) _brightness.Value = Math.Clamp(b, 1, 10);
        }
        finally { _loading = false; }
    }

    private void LoadLibrary()
    {
        var selected = (_library.SelectedItem as FrameworkElement)?.Tag;
        _library.Items.Clear();
        foreach (var item in Host.Art.Library())
        {
            if (!File.Exists(item.LocalPath)) continue;
            var img = new Image { Width = 256, Height = 144, Stretch = Stretch.UniformToFill, Source = new BitmapImage(new Uri(item.LocalPath)) { DecodePixelWidth = 256 } };
            var row = VStack(S4, new Border { CornerRadius = new CornerRadius(4), Child = img }, Caption($"{Path.GetFileName(item.LocalPath)} · {DateTime.Parse(item.AddedAt).ToLocalTime():dd/MM/yyyy}"));
            row.Tag = item;
            _library.Items.Add(row);
            if (selected is ArtItem si && si.Id == item.Id) _library.SelectedItem = row;
        }
        if (_library.SelectedItem is null && _library.Items.Count > 0) _library.SelectedIndex = 0;
    }

    private ArtItem? Selected => (_library.SelectedItem as FrameworkElement)?.Tag as ArtItem;

    private void ShowPreview()
    {
        var item = Selected;
        _preview.Source = item is null ? null : new BitmapImage(new Uri(item.LocalPath));
        if (item?.Matte is { } m && m.Contains('_'))
        {
            var parts = m.Split('_', 2);
            _matteType.SelectedItem = MatteTypes.Contains(parts[0]) ? parts[0] : "none";
            _matteColor.SelectedItem = MatteColors.Contains(parts[1]) ? parts[1] : "polar";
        }
        UpdateMattePreview();
    }

    private string MatteId => (string)_matteType.SelectedItem == "none" ? "none" : $"{_matteType.SelectedItem}_{_matteColor.SelectedItem}";

    /// <summary>Mô phỏng viền matte trên khung xem trước (độ dày + màu gần đúng).</summary>
    private void UpdateMattePreview()
    {
        var type = _matteType.SelectedItem as string ?? "none";
        var thickness = type switch { "none" => 0, "modern" => 40, "shadowbox" => 32, "flexible" => 48, "panoramic" => 28, _ => 36 };
        _matte.Padding = new Thickness(thickness);
        _matte.Background = Solid((_matteColor.SelectedItem as string) switch
        {
            "polar" => Windows.UI.Color.FromArgb(255, 0xF5, 0xF5, 0xF2),
            "neutral" => Windows.UI.Color.FromArgb(255, 0xD9, 0xD4, 0xCB),
            "antique" => Windows.UI.Color.FromArgb(255, 0xE8, 0xDC, 0xC2),
            "warm" => Windows.UI.Color.FromArgb(255, 0xEE, 0xD9, 0xC0),
            "sand" => Windows.UI.Color.FromArgb(255, 0xD8, 0xC3, 0xA0),
            "seafoam" => Windows.UI.Color.FromArgb(255, 0xBF, 0xDB, 0xD0),
            "sage" => Windows.UI.Color.FromArgb(255, 0xB5, 0xC2, 0xA4),
            "burgandy" => Windows.UI.Color.FromArgb(255, 0x6E, 0x22, 0x2C),
            "navy" => Windows.UI.Color.FromArgb(255, 0x23, 0x30, 0x4A),
            "apricot" => Windows.UI.Color.FromArgb(255, 0xF1, 0xB9, 0x8E),
            "byzantine" => Windows.UI.Color.FromArgb(255, 0x7A, 0x3E, 0x7F),
            "lavender" => Windows.UI.Color.FromArgb(255, 0xC9, 0xBF, 0xE0),
            "redorange" => Windows.UI.Color.FromArgb(255, 0xD3, 0x5A, 0x3A),
            "skyblue" => Windows.UI.Color.FromArgb(255, 0x9C, 0xC8, 0xE8),
            _ => Windows.UI.Color.FromArgb(255, 0x5F, 0xB5, 0xB0),
        });
    }

    private async Task AddImagesAsync()
    {
        var picker = new FileOpenPicker { ViewMode = PickerViewMode.Thumbnail, SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var ext in ArtService.SupportedExtensions) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(AppServices.Main));
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;
        var anchor = (CropAnchor)Math.Max(0, _anchor.SelectedIndex);
        var n = 0;
        foreach (var f in files)
        {
            await Host.Art.ImportAsync(f.Path, matte: MatteId, anchor: anchor);
            n++;
        }
        LoadLibrary();
        AppServices.Toast("Đã nhập ảnh", $"{n} ảnh đã được cắt 16:9 và chuẩn hoá 3840×2160.");
    }

    private async Task PickWatchFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(AppServices.Main));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        Host.Settings.Set("art_watch_folder", folder.Path);
        StartWatcher(folder.Path);
        AppServices.Toast("Đang theo dõi thư mục", $"Ảnh mới trong {folder.Path} sẽ tự được nhập.");
    }

    private void StartWatcher(string? folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder) || _watcher?.Path == folder) return;
        _watcher?.Dispose();
        _watcher = Host.Art.WatchFolder(folder, item => AppServices.OnUi(() =>
        {
            LoadLibrary();
            AppServices.Toast("Ảnh mới từ thư mục theo dõi", Path.GetFileName(item.LocalPath), InfoBarSeverity.Informational);
        }));
    }

    private async Task PlaceOnTvAsync()
    {
        var item = Selected ?? throw new InvalidOperationException("Chọn một ảnh trong thư viện trước.");
        var s = RequireSession();
        item.Matte = MatteId;
        var contentId = await Host.Art.ShowOnTvAsync(s, item, true);
        if (MatteId != "none")
        {
            await using var ch = Host.Art.OpenChannel(s);
            try { await ch.ChangeMatteAsync(contentId, MatteId); }
            catch (FrameLink.Core.Protocol.TvException) { AppServices.Toast("Không đổi được viền", "Model này không hỗ trợ kiểu viền đã chọn.", InfoBarSeverity.Warning); }
        }
        AppServices.Toast("Đã đặt lên The Frame", "Ảnh đang hiển thị ở Art Mode.");
        OnShown();
    }

    private async Task SetBrightnessAsync()
    {
        if (_loading) return;
        var s = Session;
        if (s is null || !s.Profile.Capabilities.Art) return;
        await using var ch = Host.Art.OpenChannel(s);
        await ch.SetBrightnessAsync((int)_brightness.Value);
    }

    private async Task SetArtModeAsync()
    {
        await using var ch = Host.Art.OpenChannel(RequireSession());
        await ch.SetArtModeAsync(_artMode.IsOn);
    }

    private async Task ApplySlideshowAsync()
    {
        await using var ch = Host.Art.OpenChannel(RequireSession());
        await ch.SetSlideshowAsync((int)_slideMinutes.Value, _shuffle.IsChecked == true);
        AppServices.Toast("Đã áp dụng slideshow", _slideMinutes.Value <= 0 ? "Đã tắt." : $"Đổi ảnh mỗi {_slideMinutes.Value} phút.");
    }

    private void LoadCollections()
    {
        _collections.Items.Clear();
        foreach (var c in Host.ArtRepo.Collections())
        {
            var sched = c.Schedule is null ? null : JsonSerializer.Deserialize<ArtSchedule>(c.Schedule, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            _collections.Items.Add(new ComboBoxItem
            {
                Content = sched is null ? c.Name : $"{c.Name} ({sched.From}–{sched.To}{(sched.Brightness is int b ? $", sáng {b}" : "")}) · {Host.ArtRepo.ItemsInCollection(c.Id).Count} ảnh",
                Tag = c.Id,
            });
        }
        if (_collections.Items.Count > 0) _collections.SelectedIndex = 0;
    }

    private void AddToCollection()
    {
        if (_collections.SelectedItem is not ComboBoxItem { Tag: long cid }) throw new InvalidOperationException("Tạo một bộ sưu tập trước.");
        var item = Selected ?? throw new InvalidOperationException("Chọn một ảnh trong thư viện trước.");
        Host.ArtRepo.AddToCollection(cid, item.Id);
        LoadCollections();
    }

    private async Task NewCollectionAsync()
    {
        var name = new TextBox { Header = "Tên", PlaceholderText = "Sáng" };
        var from = new TimePicker { Header = "Từ", ClockIdentifier = "24HourClock", SelectedTime = new TimeSpan(6, 0, 0) };
        var to = new TimePicker { Header = "Đến", ClockIdentifier = "24HourClock", SelectedTime = new TimeSpan(12, 0, 0) };
        var bright = new NumberBox { Header = "Độ sáng (1–10, để trống = giữ nguyên)", Minimum = 1, Maximum = 10, Value = double.NaN };
        var dlg = new ContentDialog
        {
            Title = "Bộ sưu tập mới", Content = VStack(S8, name, HStack(S8, from, to), bright),
            PrimaryButtonText = "Tạo", CloseButtonText = "Huỷ", XamlRoot = XamlRoot, DefaultButton = ContentDialogButton.Primary,
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(name.Text)) return;
        var sched = new ArtSchedule(
            (from.SelectedTime ?? TimeSpan.Zero).ToString(@"hh\:mm"),
            (to.SelectedTime ?? TimeSpan.Zero).ToString(@"hh\:mm"),
            double.IsNaN(bright.Value) ? null : (int)bright.Value);
        Host.ArtRepo.AddCollection(name.Text.Trim(), JsonSerializer.Serialize(sched, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        LoadCollections();
    }

    private void SaveRotateRule()
    {
        var r = Host.Automations.List().FirstOrDefault(a => a.Name == RotateRule) ?? new AutomationRecord { Name = RotateRule };
        r.Enabled = _rotate.IsOn;
        r.Trigger = AutomationEngine.Json(new { type = "interval", minutes = 30 });
        r.Actions = AutomationEngine.Json(new[] { new { type = "art.rotate" } });
        Host.Automations.Save(r);
    }

    private async Task ShowTvContentAsync()
    {
        await using var ch = Host.Art.OpenChannel(RequireSession());
        var list = await ch.GetContentListAsync();
        var current = await ch.GetCurrentArtworkAsync();
        var panel = new StackPanel { Spacing = S4 };
        foreach (var c in list)
        {
            var id = c.ContentId;
            var row = Ui.Grid("*,Auto,Auto", colSpacing: S8);
            row.Add(Body($"{id}{(id == current ? "  (đang hiển thị)" : "")} · {c.Matte}").At(0, 0),
                Btn("Hiển thị", null, () => ch.SelectImageAsync(id)).At(0, 1),
                Btn("Xoá", Glyph.Delete, async () => { await ch.DeleteImagesAsync(new[] { id }); Host.ArtRepo.RemoveFromTv(RequireSession().Profile.DeviceId, id); row.Visibility = Visibility.Collapsed; }).At(0, 2));
            panel.Children.Add(row);
        }
        await new ContentDialog
        {
            Title = $"Ảnh trong \"My Photos\" trên TV ({list.Count})",
            Content = new ScrollViewer { Content = panel, MaxHeight = 420 },
            CloseButtonText = "Đóng", XamlRoot = XamlRoot,
        }.ShowAsync();
    }
}
