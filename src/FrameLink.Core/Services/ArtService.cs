using System.Security.Cryptography;
using System.Text.Json;
using FrameLink.Core.Connectors;
using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Protocol;
using FrameLink.Core.Security;
using FrameLink.Core.Storage;
using SkiaSharp;

namespace FrameLink.Core.Services;

/// <summary>Neo vùng crop 16:9 khi không chọn vùng thủ công.</summary>
public enum CropAnchor { Center, Top, Bottom, Left, Right }

/// <summary>Vùng crop theo tỉ lệ 0–1 của ảnh gốc.</summary>
public sealed record CropRect(double X, double Y, double Width, double Height);

/// <summary>Khung giờ của một bộ sưu tập: {"from":"06:00","to":"12:00","brightness":6}.</summary>
public sealed record ArtSchedule(string From, string To, int? Brightness = null)
{
    public bool Contains(TimeOnly t)
    {
        var f = TimeOnly.Parse(From); var e = TimeOnly.Parse(To);
        return f <= e ? t >= f && t < e : t >= f || t < e; // hỗ trợ khung qua nửa đêm (22:00–06:00)
    }
}

/// <summary>Art Studio (mục 5.4): thư viện cục bộ, chuẩn hoá ảnh 3840×2160, tải lên The Frame, matte, slideshow.</summary>
public sealed class ArtService(ArtRepository art, ISecretStore secrets, string artDirectory)
{
    public const int TargetWidth = 3840;
    public const int TargetHeight = 2160;
    /// <summary>Ngưỡng cảnh báo dung lượng: số ảnh FrameLink đã tải lên một TV.</summary>
    public const int StorageWarningCount = 300;

    public static readonly string[] SupportedExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };

    /// <summary>
    /// Nhập một ảnh vào thư viện: crop về 16:9 (giữa ảnh nếu không chỉ định), resize 3840×2160, lưu JPEG q=92.
    /// Ảnh trùng (cùng SHA-256 của file gốc) không nhập lại.
    /// </summary>
    public async Task<ArtItem> ImportAsync(string sourcePath, CropRect? crop = null, string? matte = null, CancellationToken ct = default, CropAnchor anchor = CropAnchor.Center)
    {
        var bytes = await File.ReadAllBytesAsync(sourcePath, ct).ConfigureAwait(false);
        var sha = Convert.ToHexString(SHA256.HashData(bytes));
        if (art.FindBySha(sha) is { } existing) return existing;

        // Giải mã + xoay theo EXIF, crop 16:9, resize 3840×2160 chất lượng cao, mã hoá JPEG q=92.
        using var codec = SKCodec.Create(new SKMemoryStream(bytes)) ?? throw new InvalidDataException("Không đọc được ảnh.");
        using var decoded = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Không giải mã được ảnh.");
        using var src = ApplyExifOrientation(decoded, codec.EncodedOrigin);
        var rect = crop is null ? AnchoredCrop16x9(src.Width, src.Height, anchor) : ToPixels(crop, src.Width, src.Height);

        using var surface = SKSurface.Create(new SKImageInfo(TargetWidth, TargetHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Black);
        using (var image = SKImage.FromBitmap(src))
        {
            surface.Canvas.DrawImage(image,
                SKRect.Create(rect.X, rect.Y, rect.Width, rect.Height),
                SKRect.Create(0, 0, TargetWidth, TargetHeight),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
        }
        using var snapshot = surface.Snapshot();
        using var jpeg = snapshot.Encode(SKEncodedImageFormat.Jpeg, 92);

        Directory.CreateDirectory(artDirectory);
        var dest = Path.Combine(artDirectory, $"{sha[..16]}.jpg");
        await using (var fs = File.Create(dest)) jpeg.SaveTo(fs);
        var (imgW, imgH) = (src.Width, src.Height);

        var item = new ArtItem
        {
            LocalPath = dest,
            Sha256 = sha,
            Width = TargetWidth,
            Height = TargetHeight,
            CropRect = JsonSerializer.Serialize(crop ?? new CropRect(
                (double)rect.X / imgW, (double)rect.Y / imgH, (double)rect.Width / imgW, (double)rect.Height / imgH)),
            Matte = matte,
            AddedAt = Database.Now(),
        };
        item.Id = art.Add(item);
        Log.Info($"Đã nhập ảnh Art {Path.GetFileName(sourcePath)}");
        return item;
    }

    public readonly record struct PixelRect(int X, int Y, int Width, int Height);

    private static SKBitmap ApplyExifOrientation(SKBitmap bmp, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default) return bmp.Copy();
        var rotate90 = origin is SKEncodedOrigin.RightTop or SKEncodedOrigin.LeftBottom or SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightBottom;
        var result = new SKBitmap(rotate90 ? bmp.Height : bmp.Width, rotate90 ? bmp.Width : bmp.Height);
        using var canvas = new SKCanvas(result);
        switch (origin)
        {
            case SKEncodedOrigin.BottomRight: canvas.RotateDegrees(180, bmp.Width / 2f, bmp.Height / 2f); break;
            case SKEncodedOrigin.RightTop: canvas.Translate(result.Width, 0); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.LeftBottom: canvas.Translate(0, result.Height); canvas.RotateDegrees(270); break;
            case SKEncodedOrigin.TopRight: canvas.Scale(-1, 1, bmp.Width / 2f, 0); break;
            case SKEncodedOrigin.BottomLeft: canvas.Scale(1, -1, 0, bmp.Height / 2f); break;
            case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.RightBottom: canvas.Translate(result.Width, result.Height); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
        }
        canvas.DrawBitmap(bmp, 0, 0);
        return result;
    }

    public static PixelRect AnchoredCrop16x9(int w, int h, CropAnchor anchor)
    {
        var c = CenterCrop16x9(w, h);
        return anchor switch
        {
            CropAnchor.Top => c with { Y = 0 },
            CropAnchor.Bottom => c with { Y = h - c.Height },
            CropAnchor.Left => c with { X = 0 },
            CropAnchor.Right => c with { X = w - c.Width },
            _ => c,
        };
    }

    public static PixelRect CenterCrop16x9(int w, int h)
    {
        const double target = 16.0 / 9.0;
        if ((double)w / h > target)
        {
            var nw = (int)Math.Round(h * target);
            return new PixelRect((w - nw) / 2, 0, nw, h);
        }
        var nh = (int)Math.Round(w / target);
        return new PixelRect(0, (h - nh) / 2, w, nh);
    }

    private static PixelRect ToPixels(CropRect c, int w, int h)
    {
        var x = (int)Math.Clamp(c.X * w, 0, w - 1);
        var y = (int)Math.Clamp(c.Y * h, 0, h - 1);
        return new PixelRect(x, y, (int)Math.Clamp(c.Width * w, 1, w - x), (int)Math.Clamp(c.Height * h, 1, h - y));
    }

    public IReadOnlyList<ArtItem> Library() => art.List();

    /// <summary>Mở kênh Art cho phiên TV hiện tại (người gọi chịu trách nhiệm Dispose).</summary>
    public SamsungArtChannel OpenChannel(TvSession session)
    {
        if (session.Connector is not SamsungTvConnector s)
            throw new TvNotSupportedException("Art Mode", "Connector hiện tại không phải Samsung WebSocket.");
        if (!session.Profile.Capabilities.Art)
            throw new TvNotSupportedException("Art Mode API", "Art Studio đang ở chế độ chỉ cục bộ. Cập nhật firmware TV hoặc dùng SmartThings.");
        var token = session.Profile.TokenRef is null ? null : secrets.Get(session.Profile.TokenRef);
        return new SamsungArtChannel(s, token, session.Profile.CertSha256);
    }

    /// <summary>Tải ảnh lên TV (nếu chưa có) rồi hiển thị nó. Trả về content_id trên TV.</summary>
    public async Task<string> ShowOnTvAsync(TvSession session, ArtItem item, bool show = true, CancellationToken ct = default)
    {
        await using var ch = OpenChannel(session);
        var contentId = art.ContentIdOnTv(item.Id, session.Profile.DeviceId);
        if (contentId is null)
        {
            var bytes = await File.ReadAllBytesAsync(item.LocalPath, ct).ConfigureAwait(false);
            contentId = await ch.UploadImageAsync(bytes, "jpg", item.Matte ?? "none", ct).ConfigureAwait(false);
            art.MarkOnTv(item.Id, session.Profile.DeviceId, contentId);
        }
        await ch.SelectImageAsync(contentId, show, ct).ConfigureAwait(false);
        return contentId;
    }

    public bool StorageWarning(TvSession session) => art.CountOnTv(session.Profile.DeviceId) >= StorageWarningCount;

    /// <summary>Chọn bộ sưu tập theo giờ hiện tại (Sáng/Chiều/Tối).</summary>
    public (ArtCollection Collection, ArtSchedule Schedule)? ActiveCollection(TimeOnly now)
    {
        foreach (var c in art.Collections())
        {
            if (string.IsNullOrEmpty(c.Schedule)) continue;
            ArtSchedule? s;
            try { s = JsonSerializer.Deserialize<ArtSchedule>(c.Schedule, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
            catch (JsonException) { continue; }
            if (s is not null && s.Contains(now)) return (c, s);
        }
        return null;
    }

    /// <summary>Đổi tranh theo lịch: chọn ảnh kế tiếp trong bộ sưu tập đang hoạt động, chỉnh độ sáng.</summary>
    public async Task<ArtItem?> RotateAsync(TvSession session, TimeOnly now, CancellationToken ct = default)
    {
        var active = ActiveCollection(now);
        if (active is null) return null;
        var items = art.ItemsInCollection(active.Value.Collection.Id);
        if (items.Count == 0) return null;
        var slot = (int)(DateTime.Now.Ticks / TimeSpan.FromMinutes(30).Ticks % items.Count);
        var item = items[slot];
        await ShowOnTvAsync(session, item, true, ct).ConfigureAwait(false);
        if (active.Value.Schedule.Brightness is int b)
        {
            await using var ch = OpenChannel(session);
            await ch.SetBrightnessAsync(b, ct).ConfigureAwait(false);
        }
        return item;
    }

    /// <summary>Theo dõi một thư mục: ảnh mới tự được nhập vào thư viện.</summary>
    public FileSystemWatcher WatchFolder(string folder, Action<ArtItem>? onImported = null)
    {
        var w = new FileSystemWatcher(folder) { IncludeSubdirectories = false, EnableRaisingEvents = true };
        w.Created += async (_, e) =>
        {
            if (!SupportedExtensions.Contains(Path.GetExtension(e.FullPath).ToLowerInvariant())) return;
            await Task.Delay(1500).ConfigureAwait(false); // đợi file ghi xong (OneDrive đồng bộ)
            try { onImported?.Invoke(await ImportAsync(e.FullPath).ConfigureAwait(false)); }
            catch (Exception ex) { Log.Warn($"Không nhập được {e.Name}: {ex.Message}"); }
        };
        return w;
    }
}
