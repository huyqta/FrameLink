using FrameLink.App.Infrastructure;
using FrameLink.Core.Models;
using FrameLink.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App.Pages;

/// <summary>
/// Ứng dụng (mục 5.2 + 9.5): lưới thẻ 120×120 (chấm xanh khi đang chạy), chuột phải Mở/Đóng/Yêu thích/Ẩn/
/// Giữ khi Boost/Thêm vào nhóm; tìm kiếm, lọc nhóm, sắp xếp; Scenes một cú bấm.
/// </summary>
public sealed class AppsPage : PageBase
{
    private readonly VariableSizedWrapGrid _grid = new() { Orientation = Orientation.Horizontal, ItemWidth = 132, ItemHeight = 132 };
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "Tìm app", QueryIcon = new SymbolIcon(Symbol.Find), Width = 240 };
    private readonly ComboBox _group = new() { Width = 180 };
    private readonly ComboBox _sort = new() { Width = 200, ItemsSource = new[] { "Tên", "Mở gần đây", "Hay dùng" }, SelectedIndex = 0 };
    private readonly ToggleSwitch _showHidden = new() { OnContent = "Hiện app ẩn", OffContent = "Hiện app ẩn" };
    private readonly StackPanel _scenes = new() { Orientation = Orientation.Horizontal, Spacing = S8 };
    private HashSet<string> _running = new();

    public AppsPage()
    {
        _search.TextChanged += (_, _) => Render();
        _group.SelectionChanged += (_, _) => Render();
        _sort.SelectionChanged += (_, _) => Render();
        _showHidden.Toggled += (_, _) => Render();

        var toolbar = HStack(S12, _search, _group, _sort, _showHidden);
        foreach (var scene in Scenes.Builtin)
        {
            var steps = scene.Value;
            _scenes.Children.Add(Btn(scene.Key, Glyph.Play, async () =>
            {
                await Scenes.RunAsync(RequireSession(), Host.Catalog, steps);
                AppServices.Toast($"Đã chạy Scene \"{scene.Key}\"", "");
            }));
        }

        Content = PageScroll("Ứng dụng", VStack(S16,
                toolbar,
                Section("Scenes", _scenes),
                Section("Ứng dụng trên TV", _grid),
                Caption("Yêu thích, ẩn, đổi tên và nhóm chỉ lưu trong FrameLink, không thay đổi gì trên TV. Samsung không cho gỡ app hay sắp xếp Home qua API.")),
            HStack(S8,
                Btn("Đang chạy?", Glyph.Refresh, RefreshRunningAsync, tooltip: "Kiểm tra app nào đang chạy"),
                Btn("Đồng bộ từ TV", Glyph.Refresh, SyncAsync, accent: true)));
    }

    public override void OnShown()
    {
        LoadGroups();
        Render();
        var s = Session;
        if (s is not null && Host.Apps.List(s.Profile.DeviceId).Count == 0) Ui.Run(SyncAsync);
        else Ui.Run(RefreshRunningAsync);
    }

    private void LoadGroups()
    {
        var sel = _group.SelectedIndex;
        _group.Items.Clear();
        _group.Items.Add(new ComboBoxItem { Content = "Tất cả nhóm", Tag = 0L });
        foreach (var (id, name) in Host.Apps.Groups()) _group.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        _group.SelectedIndex = sel < 0 || sel >= _group.Items.Count ? 0 : sel;
    }

    private async Task SyncAsync()
    {
        var list = await Host.Catalog.SyncAsync(RequireSession());
        AppServices.Toast("Đã đồng bộ", $"{list.Count} ứng dụng.");
        await RefreshRunningAsync();
    }

    private async Task RefreshRunningAsync()
    {
        var s = Session;
        if (s is null || s.State != TvConnectionState.Connected) { Render(); return; }
        _running = (await Host.Catalog.RunningAppsAsync(s)).Select(r => r.AppId).ToHashSet();
        Render();
    }

    private void Render()
    {
        _grid.Children.Clear();
        var s = Session;
        if (s is null) { _grid.Children.Add(Caption("Chưa có TV.")); return; }

        IEnumerable<TvApp> apps = Host.Apps.List(s.Profile.DeviceId, includeHidden: _showHidden.IsOn);
        var q = _search.Text?.Trim();
        if (!string.IsNullOrEmpty(q)) apps = apps.Where(a => a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase));
        if (_group.SelectedItem is ComboBoxItem { Tag: long gid } && gid != 0)
        {
            var ids = Host.Apps.AppIdsInGroup(gid, s.Profile.DeviceId).ToHashSet();
            apps = apps.Where(a => ids.Contains(a.AppId));
        }
        apps = _sort.SelectedIndex switch
        {
            1 => apps.OrderByDescending(a => a.LastLaunched),
            2 => apps.OrderByDescending(a => a.LaunchCount),
            _ => apps.OrderByDescending(a => a.IsFavorite).ThenBy(a => a.DisplayName),
        };
        foreach (var a in apps) _grid.Children.Add(Tile(s, a));
        if (_grid.Children.Count == 0) _grid.Children.Add(Caption("Không có app nào khớp."));
    }

    private Button Tile(TvSession s, TvApp app)
    {
        var running = _running.Contains(app.AppId);
        var initial = new Border
        {
            Width = 56, Height = 56, CornerRadius = new CornerRadius(12),
            Background = Solid(ColorFor(app.Name)),
            Child = new TextBlock { Text = app.DisplayName[..1].ToUpperInvariant(), FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Solid(Microsoft.UI.Colors.White) },
        };
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 10, Height = 10, Fill = Solid(Success), Visibility = running ? Visibility.Visible : Visibility.Collapsed };
        var name = Ui.Text(app.DisplayName, 12, wrap: false);
        name.MaxWidth = 104;
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var head = Ui.Grid("*", "Auto");
        dot.HorizontalAlignment = HorizontalAlignment.Right;
        dot.VerticalAlignment = VerticalAlignment.Top;
        initial.HorizontalAlignment = HorizontalAlignment.Center;
        head.Add(initial, dot);

        var tile = new Button
        {
            Width = 120, Height = 120,
            Content = VStack(S8, head, name, app.IsFavorite ? Icon(Glyph.StarFilled, 12, Solid(FrameGold)) : null),
            Opacity = app.IsHidden ? 0.5 : 1,
        };
        SetTip(tile, $"{app.DisplayName}{(running ? " · đang chạy" : "")}");
        tile.Click += (_, _) => Ui.Run(async () =>
        {
            var via = await Host.Catalog.LaunchAsync(s, app.AppId);
            _running.Add(app.AppId);
            AppServices.Toast($"Đã mở {app.DisplayName}", via == "rest" ? "Model này chặn lệnh WebSocket, đã mở qua REST." : "");
            Render();
        }, tile);

        var menu = new MenuFlyout();
        menu.Items.Add(Item("Mở", Glyph.Play, async () => { await Host.Catalog.LaunchAsync(s, app.AppId); await RefreshRunningAsync(); }));
        menu.Items.Add(Item("Đóng", Glyph.Close, async () => { await Host.Catalog.CloseAsync(s, app.AppId); await RefreshRunningAsync(); }));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Toggle("Yêu thích", app.IsFavorite, v => Host.Catalog.SetFavorite(s, app.AppId, v)));
        menu.Items.Add(Toggle("Ẩn", app.IsHidden, v => Host.Catalog.SetHidden(s, app.AppId, v)));
        menu.Items.Add(Toggle("Giữ khi Boost", app.KeepAlive, v => Host.Catalog.SetKeepAlive(s, app.AppId, v)));
        menu.Items.Add(Item("Đổi tên hiển thị…", Glyph.Edit, () => RenameAsync(s, app)));
        var groups = new MenuFlyoutSubItem { Text = "Thêm vào nhóm" };
        foreach (var (gid, gname) in Host.Apps.Groups())
            groups.Items.Add(Item(gname, null, () => { Host.Apps.AddToGroup(gid, s.Profile.DeviceId, app.AppId); AppServices.Toast("Đã thêm vào nhóm", gname); return Task.CompletedTask; }));
        groups.Items.Add(new MenuFlyoutSeparator());
        groups.Items.Add(Item("Nhóm mới…", Glyph.Add, () => NewGroupAsync(s, app)));
        menu.Items.Add(groups);
        tile.ContextFlyout = menu;
        return tile;
    }

    private static MenuFlyoutItem Item(string text, string? glyph, Func<Task> action)
    {
        var i = new MenuFlyoutItem { Text = text };
        if (glyph is not null) i.Icon = new FontIcon { Glyph = glyph };
        i.Click += (_, _) => Ui.Run(action);
        return i;
    }

    private ToggleMenuFlyoutItem Toggle(string text, bool value, Action<bool> set)
    {
        var i = new ToggleMenuFlyoutItem { Text = text, IsChecked = value };
        i.Click += (_, _) => { set(i.IsChecked); Render(); };
        return i;
    }

    private async Task RenameAsync(TvSession s, TvApp app)
    {
        var box = new TextBox { Text = app.DisplayName };
        var dlg = new ContentDialog { Title = "Đổi tên hiển thị", Content = box, PrimaryButtonText = "Lưu", CloseButtonText = "Huỷ", XamlRoot = XamlRoot, DefaultButton = ContentDialogButton.Primary };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
        {
            Host.Catalog.Rename(s, app.AppId, box.Text.Trim());
            Render();
        }
    }

    private async Task NewGroupAsync(TvSession s, TvApp app)
    {
        var box = new TextBox { PlaceholderText = "Tên nhóm" };
        var dlg = new ContentDialog { Title = "Nhóm mới", Content = box, PrimaryButtonText = "Tạo", CloseButtonText = "Huỷ", XamlRoot = XamlRoot, DefaultButton = ContentDialogButton.Primary };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(box.Text)) return;
        var gid = Host.Apps.AddGroup(box.Text.Trim());
        Host.Apps.AddToGroup(gid, s.Profile.DeviceId, app.AppId);
        LoadGroups();
    }

    /// <summary>Màu nền ổn định theo tên app (thay cho icon khi TV không trả icon).</summary>
    private static Windows.UI.Color ColorFor(string name)
    {
        Windows.UI.Color[] palette =
        {
            Windows.UI.Color.FromArgb(255, 0x0F, 0x6C, 0xBD), Windows.UI.Color.FromArgb(255, 0xC4, 0x2B, 0x1C),
            Windows.UI.Color.FromArgb(255, 0x10, 0x7C, 0x10), Windows.UI.Color.FromArgb(255, 0x88, 0x17, 0x98),
            Windows.UI.Color.FromArgb(255, 0x00, 0x7C, 0x89), Windows.UI.Color.FromArgb(255, 0x9D, 0x5D, 0x00),
            Windows.UI.Color.FromArgb(255, 0x4A, 0x55, 0x68),
        };
        var h = 0;
        foreach (var c in name) h = h * 31 + c;
        return palette[Math.Abs(h % palette.Length)];
    }
}
