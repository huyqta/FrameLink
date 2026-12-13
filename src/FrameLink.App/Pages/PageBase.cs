using FrameLink.Core.Protocol;
using FrameLink.Core.Services;
using FrameLink.App.Infrastructure;
using Microsoft.UI.Xaml.Controls;

namespace FrameLink.App.Pages;

/// <summary>Lớp cơ sở cho các trang: truy cập phiên TV đang chọn, hook khi trang hiện ra.</summary>
public abstract class PageBase : UserControl
{
    protected static FrameLink.Core.FrameLinkHost Host => AppServices.Host;
    protected static TvSession? Session => Host.GetSession();

    protected static TvSession RequireSession() =>
        Session ?? throw new TvException("Chưa có TV nào được ghép đôi. Vào Cài đặt → Thêm TV.");

    /// <summary>Gọi mỗi khi người dùng chuyển tới trang (làm mới dữ liệu).</summary>
    public virtual void OnShown() { }

    /// <summary>Gọi khi trạng thái kết nối TV thay đổi.</summary>
    public virtual void OnTvStateChanged() { }
}
