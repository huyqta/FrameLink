using FrameLink.App.Infrastructure;
using FrameLink.Core.Protocol;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App.Popups;

/// <summary>Mini remote 300×420 nổi trên khay (mục 9.5): D-pad, âm lượng, Art, 4 app yêu thích; tự ẩn khi mất focus.</summary>
public sealed class MiniRemoteWindow : Window
{
    private readonly StackPanel _favs = new() { Orientation = Orientation.Horizontal, Spacing = S4, HorizontalAlignment = HorizontalAlignment.Center };

    public MiniRemoteWindow()
    {
        Title = "FrameLink mini remote";
        SystemBackdrop = new DesktopAcrylicBackdrop();
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsAlwaysOnTop = true;
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.SetBorderAndTitleBar(true, false);
        }
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Resize(new global::Windows.Graphics.SizeInt32(300, 420));

        var dpad = Ui.Grid("56,56,56", "56,56,56", S4, S4);
        dpad.HorizontalAlignment = HorizontalAlignment.Center;
        dpad.Add(K(Glyph.Up, "Lên", SamsungKeys.Up).At(0, 1), K(Glyph.Left, "Trái", SamsungKeys.Left).At(1, 0),
            K(Glyph.Ok, "OK", SamsungKeys.Enter).At(1, 1), K(Glyph.Right, "Phải", SamsungKeys.Right).At(1, 2),
            K(Glyph.Down, "Xuống", SamsungKeys.Down).At(2, 1));
        var row1 = HStack(S8, K(Glyph.Power, "Nguồn / Art Mode", SamsungKeys.Power), K(Glyph.Back, "Quay lại", SamsungKeys.Back), K(Glyph.Home, "Home", SamsungKeys.Home));
        var row2 = HStack(S8, K(Glyph.VolDown, "Âm lượng −", SamsungKeys.VolumeDown), K(Glyph.Mute, "Tắt tiếng", SamsungKeys.Mute), K(Glyph.VolUp, "Âm lượng +", SamsungKeys.VolumeUp));
        row1.HorizontalAlignment = row2.HorizontalAlignment = HorizontalAlignment.Center;

        Content = new Grid
        {
            Padding = new Thickness(S16),
            Children = { VStack(S12, Strong("FrameLink"), row1, dpad, row2, _favs) },
        };

        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) AppWindow.Hide();
        };
    }

    private static Button K(string glyph, string name, string key) =>
        IconBtn(glyph, name, () => AppServices.Host.GetSession() is { } s ? s.RunAsync((c, t) => c.SendKeyAsync(key, t)) : Task.CompletedTask, 48);

    /// <summary>Hiện ở góc dưới phải vùng làm việc (cạnh khay hệ thống).</summary>
    public void ShowNearTray()
    {
        RefreshFavorites();
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var size = AppWindow.Size;
        AppWindow.Move(new global::Windows.Graphics.PointInt32(area.X + area.Width - size.Width - 12, area.Y + area.Height - size.Height - 12));
        AppWindow.Show();
        Activate();
    }

    private void RefreshFavorites()
    {
        _favs.Children.Clear();
        var s = AppServices.Host.GetSession();
        if (s is null) return;
        foreach (var a in AppServices.Host.Apps.List(s.Profile.DeviceId).Where(a => a.IsFavorite).Take(4))
        {
            var app = a;
            var b = new Button { Content = Ui.Text(app.DisplayName, 12, wrap: false), MaxWidth = 64 };
            b.Click += (_, _) => Ui.Run(() => AppServices.Host.Catalog.LaunchAsync(s, app.AppId));
            _favs.Children.Add(b);
        }
    }
}
