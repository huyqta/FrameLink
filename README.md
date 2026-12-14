# FrameLink

Ứng dụng Windows 10/11 điều khiển và chăm sóc **Samsung The Frame** (Tizen) qua mạng LAN, đồng thời quản lý thiết bị Wi-Fi/Bluetooth quanh máy tính. Dữ liệu lưu hoàn toàn trên máy, không cần tài khoản đám mây.

Triển khai theo tài liệu "FrameLink – Thiết kế kỹ thuật và UX/UI".

## Chạy thử trên Windows

Yêu cầu: Windows 10 1809+ / Windows 11, [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`winget install Microsoft.DotNet.SDK.8`).

```powershell
git clone <repo> FrameLink
cd FrameLink
.\build.ps1 -Run          # chạy app ngay (Debug)
.\build.ps1               # chạy test + đóng gói vào .\publish\FrameLink-win-x64\
```

Mở bằng Visual Studio 2022 (workload ".NET desktop development" + "Windows App SDK C# Templates") thì chọn project `FrameLink.App`, nền tảng `x64`, bấm F5.

Trước khi ghép đôi, trên TV nên bật:

- **Cài đặt → Chung → Trình quản lý thiết bị ngoài → Bật bằng thiết bị di động** (để FrameLink bật TV bằng Wake-on-LAN).
- Khi FrameLink kết nối lần đầu, TV hiện hộp thoại "Cho phép?": chọn **Cho phép**. Nếu lỡ bấm Từ chối: **Trình quản lý thiết bị ngoài → Quản lý kết nối thiết bị**, xoá FrameLink khỏi danh sách chặn.

FrameLink tự đọc model, firmware, năm model và các khả năng của TV từ `http://<IP>:8001/api/v2/` khi ghép đôi, nên không cần nhập model bằng tay.

## Nếu app không mở được

Lỗi khởi động được ghi vào `%LOCALAPPDATA%\FrameLink\crash.log` và hiện hộp thoại báo lỗi. Gửi file này khi báo lỗi.

## CLI

`cli\framelink.exe` (nằm trong thư mục con `cli\`, vì Windows coi `framelink.exe` và `FrameLink.exe` là cùng một file) dùng chung database với app, tiện cho Task Scheduler hoặc script:

```text
framelink discover                 Tìm TV trong mạng (SSDP)
framelink pair 192.168.1.20        Ghép đôi + dò khả năng
framelink tv app launch netflix    Mở app
framelink tv art on                Bật Art Mode
framelink tv art upload anh.jpg    Crop 16:9, resize 3840×2160, đặt lên The Frame
framelink tv boost --cold          TV Boost + khởi động lại sạch
framelink lan scan --ping          Quét thiết bị LAN
framelink help                     Toàn bộ lệnh
```

## Cấu trúc

| Thư mục | Nội dung | Mục trong tài liệu |
| --- | --- | --- |
| `src/FrameLink.Core` | Thư viện lõi `net8.0`, đa nền tảng | 2–8 |
| `Core/Protocol`, `Core/Connectors` | WebSocket `samsung.remote.control` (8002), REST `/api/v2` (8001), kênh Art `com.samsung.art-app` + socket tải ảnh; ghim chứng chỉ TLS kiểu trust-on-first-use | 4, 8 |
| `Core/Services/TvSession.cs` | Vòng đời kết nối: ping 10 s, mất 3 lần → backoff 1→2→4→8→30 s, lệnh khi TV tắt → Wake-on-LAN + chờ 20 s | 4.4 |
| `Core/Services` | Ghép đôi + dò khả năng, quản lý app (WS → REST fallback), TV Boost + điểm sức khoẻ, Art Studio, macro, Scenes, quy tắc tự động, sao lưu JSON | 5, 7 |
| `Core/Devices` | Quét LAN (ARP, ping subnet, SSDP, reverse DNS), bảng OUI | 6 |
| `Core/Storage` | SQLite (WAL, khoá ngoại, migration theo `user_version`), schema đúng mục 7 | 7 |
| `src/FrameLink.App` | App WinUI 3 (Windows App SDK 1.8), Mica, NavigationView, 8 trang + onboarding, khay hệ thống, mini remote, hotkey toàn cục, Bluetooth/BLE, Credential Locker | 5.1, 6, 8, 9 |
| `src/FrameLink.Cli` | CLI `framelink` | 5.5 |
| `tests/FrameLink.Core.Tests` | 31 test, chạy trên một **TV Samsung giả lập** (REST + WebSocket + Art + socket upload) | — |

Dữ liệu: `%LOCALAPPDATA%\FrameLink\` (`framelink.db`, `art\`, `logs\`). Token TV nằm trong Windows Credential Locker, không nằm trong database.

## Ghi chú kỹ thuật

- **Giao diện viết bằng C#, không dùng file `.xaml`.** Vẫn là WinUI 3 / Fluent 2 đầy đủ, nhưng nhờ vậy toàn bộ app biên dịch được cả trên Linux/macOS để kiểm lỗi (`tools/check-winui-on-linux.sh`), vì XAML compiler của Windows App SDK chỉ chạy trên Windows. Logic nghiệp vụ nằm ở `FrameLink.Core` và được test; các trang UI gọi trực tiếp các service lõi (code-behind) thay cho ViewModel + binding.
- **Xử lý ảnh** dùng SkiaSharp (MIT). ImageSharp 3.x có lỗ hổng đã công bố, còn 4.x yêu cầu license thương mại cho bản Release.
- **Giao thức không chính thức.** Samsung không công bố API này; FrameLink luôn dò khả năng từng TV (feature detection) và học dần, ví dụ model chặn `ed.apps.launch` thì tự chuyển sang REST và ghi nhớ.

## Trạng thái kiểm thử

- Đã kiểm chứng: lõi + CLI qua 31 test tự động với TV giả lập (ghép đôi, token, từ chối/thu hồi quyền, phím/giữ phím/gõ chữ, danh sách app, mở app WS và fallback REST, đóng app, TV Boost, lịch, Art Mode, tải ảnh, độ sáng, SQLite, sao lưu, Wake-on-LAN, ARP, che log). App WinUI biên dịch sạch, không cảnh báo.
- **Chưa kiểm chứng:** chạy app trên Windows thật và trên một chiếc The Frame thật. Hành vi giao thức thay đổi theo năm model và firmware, nên nên chạy "Giai đoạn 0" của tài liệu trước: `framelink pair <IP>` sẽ in bảng "TV này làm được gì".

## Không làm được (theo thiết kế)

Điều khiển TV qua Bluetooth thuần; đọc RAM/CPU thật của TV (điểm sức khoẻ là ước lượng); gỡ app hoặc đổi giao diện Home của Tizen; chặn thiết bị khỏi Wi-Fi khi không có API router; tự động factory reset.

## Hướng tới điện thoại Samsung (Android)

`FrameLink.Core` là thư viện `net8.0` thuần, không phụ thuộc Windows (SkiaSharp và SQLite đều chạy trên Android). Một app .NET MAUI `net8.0-android` có thể tham chiếu thẳng project này và chỉ cần viết thêm: giao diện, nơi lưu token (Android Keystore) và quyền mạng/Bluetooth.
