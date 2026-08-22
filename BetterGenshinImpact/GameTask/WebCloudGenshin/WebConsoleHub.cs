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
    string? Exception);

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

    private readonly ConcurrentDictionary<WebSocket, ConsoleClient> _clients = new();

    private readonly ConcurrentQueue<WebConsoleLogEntry> _history = new();

    private const int MaxHistory = 500;

    private volatile bool _enabled;

    private sealed class ConsoleClient
    {
        private readonly object _lock = new();
        private Task _tail = Task.CompletedTask;

        public Task Enqueue(Func<Task> send)
        {
            lock (_lock)
            {
                _tail = _tail.ContinueWith(
                        _ => send(),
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
        foreach (var ws in _clients.Keys)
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
        foreach (var ws in _clients.Keys)
        {
            await TrySendAsync(ws, json);
        }
    }

    public void RegisterClient(WebSocket ws) => _clients[ws] = new ConsoleClient();

    public void UnregisterClient(WebSocket ws) => _clients.TryRemove(ws, out _);

    public Task CloseClientAsync(WebSocket ws, WebSocketCloseStatus status, string reason)
    {
        if (!_clients.TryGetValue(ws, out var client))
        {
            return Task.CompletedTask;
        }

        return client.Enqueue(async () =>
        {
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await ws.CloseAsync(status, reason, CancellationToken.None);
            }
        });
    }

    public void StartSession()
    {
        ClearHistory();
        _enabled = true;
    }

    public void StopSession()
    {
        _enabled = false;
        ClearHistory();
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

        await client.Enqueue(() => SendCoreAsync(ws, json));
    }

    private static async Task SendCoreAsync(WebSocket ws, string json)
    {
        try
        {
            if (ws.State == WebSocketState.Open)
            {
                await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);
            }
        }
        catch
        {
            // 客户端已断开，接收循环会负责清理
        }
    }
}
