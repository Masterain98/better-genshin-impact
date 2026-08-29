using System;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

/// <summary>
/// 一条待展示在网页控制台上的日志记录。
/// </summary>
public sealed record WebConsoleLogEntry(
    DateTime Timestamp,
    string Level,
    string Source,
    string Message,
    string? Exception,
    long Sequence = 0);

/// <summary>
/// 网页控制台中心：维护所有已连接的网页控制台 WebSocket 客户端，
/// 并缓存近期日志（环形缓冲），使新连接的客户端也能拉取到历史日志。
///
/// 与 <see cref="BrowserBridgeServer"/> 解耦：BGI 的 Serilog 日志经
/// <see cref="WebConsoleSink"/> 推送到此处；服务启动后才会有客户端连接，
/// 因此仅在「网页云原神模式 + BGI 运行中」才有实际传输。
/// </summary>
public sealed class WebConsoleHub
{
    private static readonly Lazy<WebConsoleHub> LazyInstance = new(() => new WebConsoleHub());

    public static WebConsoleHub Instance => LazyInstance.Value;

    private ConcurrentDictionary<WebSocket, ConsoleClient> _clients = new();

    private readonly ConcurrentQueue<WebConsoleLogEntry> _history = new();
    private readonly object _sessionLock = new();
    private CancellationTokenSource? _sessionCts;

    private const int MaxHistory = 5000;
    private long _nextSequence;

    private volatile bool _enabled;

    private sealed class ConsoleClient
    {
        private const int MaxPendingSends = 1024;
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(2);

        private readonly object _lock = new();
        private readonly CancellationToken _sessionToken;
        private Task _tail = Task.CompletedTask;
        private int _pendingCount;

        public ConsoleClient(CancellationToken sessionToken)
        {
            _sessionToken = sessionToken;
        }

        public Task Enqueue(Func<CancellationToken, Task> send)
        {
            lock (_lock)
            {
                if (_sessionToken.IsCancellationRequested || _pendingCount >= MaxPendingSends)
                {
                    return Task.CompletedTask;
                }

                _pendingCount++;
                _tail = _tail.ContinueWith(
                        async _ =>
                        {
                            try
                            {
                                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_sessionToken);
                                timeoutCts.CancelAfter(SendTimeout);
                                await send(timeoutCts.Token);
                            }
                            finally
                            {
                                Interlocked.Decrement(ref _pendingCount);
                            }
                        },
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default)
                    .Unwrap();
                return _tail;
            }
        }
    }

    public int ClientCount => _clients.Count;

    public bool HasClients => !_clients.IsEmpty;

    private WebConsoleHub()
    {
    }

    /// <summary>
    /// 推送一条日志：写入历史缓冲，并广播给所有已连接的网页控制台客户端。
    /// </summary>
    public void PushLog(WebConsoleLogEntry entry)
    {
        if (!_enabled)
        {
            return;
        }

        entry = entry with { Sequence = Interlocked.Increment(ref _nextSequence) };
        _history.Enqueue(entry);
        while (_history.Count > MaxHistory && _history.TryDequeue(out _))
        {
            // 仅保留最近 MaxHistory 条，避免内存无限增长
        }

        if (_clients.IsEmpty)
        {
            return;
        }

        var json = JsonSerializer.Serialize(new { type = "log", entry });
        var clients = _clients;
        foreach (var ws in clients.Keys)
        {
            _ = TrySendAsync(ws, json);
        }
    }

    /// <summary>
    /// 向单个新连接的客户端补发历史日志快照。
    /// </summary>
    public async Task SendHistoryAsync(WebSocket ws, CancellationToken ct)
    {
        foreach (var entry in _history)
        {
            if (ct.IsCancellationRequested)
            {
                break;
            }

            var json = JsonSerializer.Serialize(new { type = "log", entry });
            if (ws.State != WebSocketState.Open)
            {
                break;
            }

            await TrySendAsync(ws, json);
        }
    }

    /// <summary>
    /// 向所有客户端广播一条控制消息（如 server_shutdown）。
    /// </summary>
    public async Task BroadcastAsync(object message)
    {
        var json = JsonSerializer.Serialize(message);
        var clients = _clients;
        foreach (var ws in clients.Keys)
        {
            await TrySendAsync(ws, json);
        }
    }

    public Task SendAsync(WebSocket ws, object message) =>
        TrySendAsync(ws, JsonSerializer.Serialize(message));

    public bool RegisterClient(WebSocket ws)
    {
        lock (_sessionLock)
        {
            if (!_enabled || _sessionCts == null)
            {
                return false;
            }

            _clients[ws] = new ConsoleClient(_sessionCts.Token);
            return true;
        }
    }

    public void UnregisterClient(WebSocket ws) => _clients.TryRemove(ws, out _);

    public Task CloseClientAsync(WebSocket ws, WebSocketCloseStatus status, string reason)
    {
        if (!_clients.TryGetValue(ws, out var client))
        {
            return Task.CompletedTask;
        }

        return client.Enqueue(async ct =>
        {
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await ws.CloseAsync(status, reason, ct);
            }
        });
    }

    public void StartSession()
    {
        StopSession();
        lock (_sessionLock)
        {
            ClearHistory();
            Interlocked.Exchange(ref _nextSequence, 0);
            _sessionCts = new CancellationTokenSource();
            _clients = new ConcurrentDictionary<WebSocket, ConsoleClient>();
            _enabled = true;
        }
    }

    public void StopSession()
    {
        ConcurrentDictionary<WebSocket, ConsoleClient> clients;
        CancellationTokenSource? sessionCts;
        lock (_sessionLock)
        {
            _enabled = false;
            clients = _clients;
            _clients = new ConcurrentDictionary<WebSocket, ConsoleClient>();
            sessionCts = _sessionCts;
            _sessionCts = null;
            ClearHistory();
        }

        try
        {
            sessionCts?.Cancel();
        }
        catch
        {
        }

        foreach (var ws in clients.Keys)
        {
            try
            {
                ws.Abort();
                ws.Dispose();
            }
            catch
            {
            }
        }

        sessionCts?.Dispose();
    }

    private void ClearHistory()
    {
        while (_history.TryDequeue(out _))
        {
        }
    }

    private async Task TrySendAsync(WebSocket ws, string json)
    {
        if (!_clients.TryGetValue(ws, out var client))
        {
            return;
        }

        await client.Enqueue(ct => SendCoreAsync(ws, json, ct));
    }

    private static async Task SendCoreAsync(WebSocket ws, string json, CancellationToken ct)
    {
        try
        {
            if (ws.State == WebSocketState.Open)
            {
                await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // 客户端已断开，接收循环会负责清理
        }
    }
}
