using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using FrameLink.Core.Logging;

namespace FrameLink.Core.Protocol;

/// <summary>
/// Bọc ClientWebSocket cho một kênh của TV (remote control hoặc art-app).
/// - Vòng nhận chạy nền, ghép các frame thành một thông điệp JSON.
/// - Cho phép "chờ" một thông điệp thoả điều kiện (đăng ký trước khi gửi để không lỡ phản hồi).
/// - Kiểm tra chứng chỉ tự ký của TV theo kiểu trust-on-first-use thay vì tắt hẳn TLS.
/// </summary>
public sealed class TvChannel : IAsyncDisposable
{
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly List<(Func<JsonElement, bool> Match, TaskCompletionSource<JsonElement> Tcs)> _waiters = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _receiveLoop;

    /// <summary>Vân tay SHA-256 của chứng chỉ TV nhận được trong lần bắt tay này.</summary>
    public string? ObservedCertSha256 { get; private set; }

    public event Action<JsonElement>? MessageReceived;
    public event Action<Exception?>? Closed;

    public bool IsOpen => _ws.State == WebSocketState.Open;

    /// <param name="pinnedCertSha256">null = lần đầu (chấp nhận và ghi lại vân tay); khác null = phải khớp.</param>
    public async Task ConnectAsync(Uri uri, string? pinnedCertSha256, CancellationToken ct)
    {
        _ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        if (uri.Scheme == "wss")
        {
            _ws.Options.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
            {
                if (cert is null) return false;
                // Chứng chỉ của TV là tự ký nên luôn có lỗi chain/name; thay vào đó ta ghim vân tay.
                var fp = Convert.ToHexString(SHA256.HashData(cert.GetRawCertData()));
                ObservedCertSha256 = fp;
                if (pinnedCertSha256 is null) return true;
                return string.Equals(fp, pinnedCertSha256, StringComparison.OrdinalIgnoreCase);
            };
        }

        try
        {
            await _ws.ConnectAsync(uri, ct).ConfigureAwait(false);
        }
        catch (WebSocketException) when (pinnedCertSha256 is not null && ObservedCertSha256 is not null &&
                                         !string.Equals(ObservedCertSha256, pinnedCertSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new TvCertificateMismatchException(pinnedCertSha256, ObservedCertSha256);
        }

        _receiveLoop = Task.Run(ReceiveLoopAsync);
    }

    public async Task SendAsync(object payload, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(payload);
        var bytes = Encoding.UTF8.GetBytes(json);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
        Log.Debug($"WS → {Log.Redact(json)}");
    }

    /// <summary>
    /// Đăng ký chờ một thông điệp. Gọi TRƯỚC khi gửi request, rồi await task trả về.
    /// </summary>
    public Task<JsonElement> Expect(Func<JsonElement, bool> match, TimeSpan timeout, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entry = (match, tcs);
        lock (_waiters) _waiters.Add(entry);

        var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        timeoutCts.CancelAfter(timeout);
        var reg = timeoutCts.Token.Register(() =>
        {
            lock (_waiters) _waiters.Remove(entry);
            tcs.TrySetException(new TimeoutException("TV không phản hồi kịp thời."));
        });
        tcs.Task.ContinueWith(_ => { reg.Dispose(); timeoutCts.Dispose(); }, TaskScheduler.Default);
        return tcs.Task;
    }

    public static bool IsEvent(JsonElement msg, string evt) =>
        msg.ValueKind == JsonValueKind.Object &&
        msg.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String && e.GetString() == evt;

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();
        Exception? error = null;
        try
        {
            while (!_cts.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await _ws.ReceiveAsync(buffer, _cts.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                JsonElement msg;
                try
                {
                    using var doc = JsonDocument.Parse(ms.ToArray());
                    msg = doc.RootElement.Clone();
                }
                catch (JsonException)
                {
                    continue; // bỏ qua frame không phải JSON
                }
                Log.Debug($"WS ← {Log.Redact(msg.GetRawText())}");
                Dispatch(msg);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            error = ex;
            Log.Warn($"Kênh WebSocket đóng: {ex.Message}");
        }
        finally
        {
            lock (_waiters)
            {
                foreach (var w in _waiters) w.Tcs.TrySetException(new TvException("Kết nối tới TV bị đóng.", error));
                _waiters.Clear();
            }
            Closed?.Invoke(error);
        }
    }

    private void Dispatch(JsonElement msg)
    {
        List<TaskCompletionSource<JsonElement>> hit = new();
        lock (_waiters)
        {
            for (var i = _waiters.Count - 1; i >= 0; i--)
            {
                bool ok;
                try { ok = _waiters[i].Match(msg); } catch { ok = false; }
                if (!ok) continue;
                hit.Add(_waiters[i].Tcs);
                _waiters.RemoveAt(i);
            }
        }
        foreach (var t in hit) t.TrySetResult(msg);
        MessageReceived?.Invoke(msg);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_ws.State == WebSocketState.Open)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", closeCts.Token).ConfigureAwait(false);
            }
        }
        catch { /* TV có thể đã đóng trước */ }
        _cts.Cancel();
        if (_receiveLoop is not null)
        {
            try { await _receiveLoop.ConfigureAwait(false); } catch { }
        }
        _ws.Dispose();
        _cts.Dispose();
    }
}
