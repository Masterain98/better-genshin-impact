using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

/// <summary>
/// 网页云原神本地桥接服务。
/// 作为 127.0.0.1 上的 WebSocket 服务端，等待 Chrome 扩展连接：
/// - 接收扩展推送的二进制画面帧（JPEG/WebP），解码为 Mat 供 BetterGI 任务系统消费；
/// - 接收扩展上报的状态 / 视口 / 心跳等控制消息；
/// - 通过控制通道向扩展下发键鼠输入指令（由 ChromeCdpInputBackend 调用）。
///
/// 扩展端 control 与 frame 均连接到同一个 ws://127.0.0.1:PORT/bridge，
/// 通过 hello 消息的 channel 字段区分。
/// </summary>
public sealed class BrowserBridgeServer : IDisposable
{
    private const int MaxWebSocketMessageBytes = 20 * 1024 * 1024;
    private const int MaxFramePayloadBytes = 16 * 1024 * 1024;

    private static readonly Lazy<BrowserBridgeServer> LazyInstance = new(() => new BrowserBridgeServer());

    public static BrowserBridgeServer Instance => LazyInstance.Value;

    private readonly ILogger<BrowserBridgeServer> _logger = App.GetLogger<BrowserBridgeServer>();

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private readonly object _lifecycleLock = new();
    private CancellationToken _sessionToken = new(true);
    private int _sessionGeneration;
    private string _sessionAuthenticationToken = string.Empty;
    private int _sessionTargetFps = 30;
    private int _sessionLogicalWidth = 1920;
    private int _sessionLogicalHeight = 1080;
    private volatile bool _hasReceivedFrameInSession;

    private readonly object _frameLock = new();
    private Mat? _latestFrame;
    private long _lastFrameTimestamp;

    private volatile WebSocket? _controlSocket;
    private volatile WebSocket? _frameSocket;
    private readonly object _sessionLock = new();
    private readonly object _controlEnqueueLock = new();
    private readonly ConditionalWeakTable<WebSocket, SerializedSocketSender> _socketSenders = new();
    private readonly ConcurrentDictionary<WebSocket, byte> _clientSockets = new();
    private readonly ConcurrentDictionary<int, Task> _clientTasks = new();
    private int _nextClientTaskId;
    private int _controlSequence;

    private sealed record BridgeClientState(
        string Channel,
        string SessionId,
        int Generation,
        int LogicalWidth,
        int LogicalHeight);

    /// <summary>
    /// 将同一 WebSocket 的所有发送串成一条任务链，调用顺序即发送顺序。
    /// </summary>
    private sealed class SerializedSocketSender
    {
        private const int MaxPendingSends = 1024;
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(2);

        private readonly object _lock = new();
        private readonly CancellationToken _sessionToken;
        private Task _tail = Task.CompletedTask;
        private int _pendingCount;

        public SerializedSocketSender(CancellationToken sessionToken)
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

    public string? SessionId { get; private set; }

    public string CaptureState { get; private set; } = "Disconnected";

    public double? LastFps { get; private set; }

    public bool FrameConnected => _frameSocket?.State == WebSocketState.Open;

    public bool ControlConnected => _controlSocket?.State == WebSocketState.Open;

    public bool IsRunning => _listener?.IsListening == true;

    public bool HasReceivedFrameInSession => _hasReceivedFrameInSession;

    public bool HasFrame
    {
        get
        {
            lock (_frameLock)
            {
                return _latestFrame != null;
            }
        }
    }

    public bool HasFreshFrame
    {
        get
        {
            lock (_frameLock)
            {
                return IsFrameFreshUnsafe();
            }
        }
    }

    public TimeSpan FrameAge
    {
        get
        {
            lock (_frameLock)
            {
                return _lastFrameTimestamp == 0
                    ? TimeSpan.MaxValue
                    : Stopwatch.GetElapsedTime(_lastFrameTimestamp);
            }
        }
    }

    private BrowserBridgeServer()
    {
    }

    /// <summary>
    /// 启动桥接监听（幂等）。从 BrowserBridgeConfig 读取端口与 Token。
    /// </summary>
    public void EnsureStarted()
    {
        lock (_lifecycleLock)
        {
            if (_listener?.IsListening == true)
            {
                return;
            }

            var cfg = TaskContext.Instance().Config.BrowserBridgeConfig;
            // HttpListener 前缀不支持 0.0.0.0 字面量，全部网卡统一映射为 http.sys 通配符 *
            var bindHost = string.Equals(cfg.ListenAddress, "0.0.0.0", StringComparison.Ordinal)
                ? "*"
                : cfg.ListenAddress;
            var cts = new CancellationTokenSource();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://{bindHost}:{cfg.Port}/");
            try
            {
                listener.Start();
                var systemInfo = TaskContext.Instance().SystemInfo;
                var generation = unchecked(++_sessionGeneration);
                _listener = listener;
                _cts = cts;
                _sessionToken = cts.Token;
                _sessionAuthenticationToken = cfg.Token;
                _sessionTargetFps = cfg.TargetFps;
                _sessionLogicalWidth = systemInfo.GameScreenSize.Width;
                _sessionLogicalHeight = systemInfo.GameScreenSize.Height;
                _hasReceivedFrameInSession = false;
                WebConsoleHub.Instance.StartSession();
                _listenTask = Task.Run(() => ListenLoopAsync(listener, generation, cts.Token));
                _logger.LogInformation("► Chromium 桥接插件服务已启动: 监听 {ListenAddress}:{Port}，扩展通道 ws://{ListenAddress}:{Port}/bridge，网页控制台 http://{ListenAddress}:{Port}/console", cfg.ListenAddress, cfg.Port, cfg.ListenAddress, cfg.Port, cfg.ListenAddress, cfg.Port);
            }
            catch
            {
                unchecked
                {
                    _sessionGeneration++;
                }

                try
                {
                    listener.Close();
                    cts.Cancel();
                }
                catch
                {
                    // ignore
                }

                cts.Dispose();
                _listener = null;
                _cts = null;
                _listenTask = null;
                _sessionToken = new CancellationToken(true);
                WebConsoleHub.Instance.StopSession();
                throw;
            }
        }
    }

    private async Task ListenLoopAsync(HttpListener listener, int generation, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync();
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "桥接监听异常");
                if (!listener.IsListening)
                {
                    break;
                }

                try
                {
                    await Task.Delay(200, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            var path = ctx.Request.Url?.AbsolutePath ?? "/bridge";

            if (ctx.Request.IsWebSocketRequest)
            {
                if (!IsAllowedOrigin(ctx.Request) ||
                    (path.Equals("/console", StringComparison.OrdinalIgnoreCase) && !IsConsoleAuthorized(ctx.Request)))
                {
                    ctx.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                    ctx.Response.Close();
                    continue;
                }

                try
                {
                    var wsCtx = await ctx.AcceptWebSocketAsync(null);
                    var ws = wsCtx.WebSocket;
                    _socketSenders.GetValue(ws, _ => new SerializedSocketSender(ct));
                    _clientSockets.TryAdd(ws, 0);
                    var taskId = Interlocked.Increment(ref _nextClientTaskId);
                    Task clientTask;
                    if (path.Equals("/console", StringComparison.OrdinalIgnoreCase))
                    {
                        // 网页控制台客户端
                        clientTask = Task.Run(() => HandleConsoleClientAsync(ws, generation, ct));
                    }
                    else
                    {
                        // Chrome 扩展桥接（control / frame 通道）
                        clientTask = Task.Run(() => HandleClientAsync(ws, generation, ct));
                    }

                    _clientTasks[taskId] = clientTask;
                    _ = clientTask.ContinueWith(
                        completedTask =>
                        {
                            _clientTasks.TryRemove(taskId, out _);
                            _clientSockets.TryRemove(ws, out _);
                        },
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
                catch (Exception e)
                {
                    _logger.LogWarning(e, "WebSocket 升级失败");
                    ctx.Response.StatusCode = 500;
                    ctx.Response.Close();
                }
            }
            else if (ctx.Request.HttpMethod == "GET" && IsConsolePageRequest(path))
            {
                if (!IsConsoleAuthorized(ctx.Request))
                {
                    ctx.Response.StatusCode = (int)HttpStatusCode.Unauthorized;
                    ctx.Response.Close();
                    continue;
                }

                // 提供网页云控制台页面
                await ServeConsoleHtmlAsync(ctx, ct);
            }
            else
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
            }
        }
    }

    private bool IsConsoleAuthorized(HttpListenerRequest request)
    {
        return string.IsNullOrEmpty(_sessionAuthenticationToken) ||
               string.Equals(request.QueryString["token"], _sessionAuthenticationToken, StringComparison.Ordinal);
    }

    private static bool IsAllowedOrigin(HttpListenerRequest request)
    {
        var originValue = request.Headers["Origin"];
        if (string.IsNullOrWhiteSpace(originValue))
        {
            return true;
        }

        if (!Uri.TryCreate(originValue, UriKind.Absolute, out var origin))
        {
            return false;
        }

        if (origin.Scheme.Equals("chrome-extension", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var requestUrl = request.Url;
        return requestUrl != null &&
               (origin.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                origin.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
               origin.Host.Equals(requestUrl.Host, StringComparison.OrdinalIgnoreCase) &&
               origin.Port == requestUrl.Port;
    }

    private static bool IsConsolePageRequest(string path)
    {
        return path.Equals("/", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/console", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/index.html", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/console.html", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ServeConsoleHtmlAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            var html = WebConsolePage.Html;
            var bytes = Encoding.UTF8.GetBytes(html);
            var buffer = new ArraySegment<byte>(bytes);
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(buffer, ct);
            ctx.Response.OutputStream.Close();
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "提供网页控制台页面失败");
            try
            {
                ctx.Response.StatusCode = 500;
                ctx.Response.Close();
            }
            catch
            {
                // ignore
            }
        }
    }

    /// <summary>
    /// 处理一个网页控制台 WebSocket 客户端：先补发历史日志，再保持连接并转发实时日志。
    /// 收到关闭或取消令牌触发即视为断开。
    /// </summary>
    private async Task HandleConsoleClientAsync(WebSocket ws, int generation, CancellationToken ct)
    {
        if (generation != Volatile.Read(ref _sessionGeneration) || !WebConsoleHub.Instance.RegisterClient(ws))
        {
            ws.Abort();
            ws.Dispose();
            return;
        }

        await WebConsoleHub.Instance.BroadcastAsync(new { type = "clients", count = WebConsoleHub.Instance.ClientCount });
        try
        {
            await WebConsoleHub.Instance.SendHistoryAsync(ws, ct);

            var buffer = new byte[1024];
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await WebConsoleHub.Instance.CloseClientAsync(ws, WebSocketCloseStatus.NormalClosure, string.Empty);
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常关闭
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "网页控制台客户端处理异常");
        }
        finally
        {
            try
            {
                if (ws.State != WebSocketState.Closed)
                {
                    await WebConsoleHub.Instance.CloseClientAsync(ws, WebSocketCloseStatus.NormalClosure, string.Empty);
                }
            }
            catch
            {
                // ignore
            }

            WebConsoleHub.Instance.UnregisterClient(ws);
            if (generation == Volatile.Read(ref _sessionGeneration))
            {
                await WebConsoleHub.Instance.BroadcastAsync(new { type = "clients", count = WebConsoleHub.Instance.ClientCount });
            }

            ws.Dispose();
        }
    }

    private async Task HandleClientAsync(WebSocket ws, int generation, CancellationToken ct)
    {
        var buffer = new byte[65536];
        using var ms = new MemoryStream();
        BridgeClientState? clientState = null;
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                WebSocketReceiveResult result;
                ms.SetLength(0);
                do
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseSocketAsync(ws, WebSocketCloseStatus.NormalClosure, string.Empty);
                        return;
                    }

                    if (ms.Length + result.Count > MaxWebSocketMessageBytes)
                    {
                        await CloseSocketAsync(ws, WebSocketCloseStatus.MessageTooBig, "MESSAGE_TOO_BIG");
                        return;
                    }

                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    if (clientState is not { Channel: "frame" })
                    {
                        await ClosePolicyViolationAsync(ws, "HELLO_REQUIRED");
                        return;
                    }

                    if (!IsActiveClient(ws, clientState))
                    {
                        return;
                    }

                    OnBinaryFrame(ws, ms.ToArray(), clientState);
                }
                else if (result.MessageType == WebSocketMessageType.Text)
                {
                    var text = Encoding.UTF8.GetString(ms.ToArray());
                    if (clientState == null)
                    {
                        clientState = await AuthenticateClientAsync(ws, text, generation);
                        if (clientState == null)
                        {
                            return;
                        }
                    }
                    else
                    {
                        if (!IsActiveClient(ws, clientState))
                        {
                            return;
                        }

                        await OnTextMessageAsync(ws, text, clientState, ct);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常关闭
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "桥接客户端处理异常");
        }
        finally
        {
            if (generation == Volatile.Read(ref _sessionGeneration))
            {
                lock (_sessionLock)
                {
                    if (ReferenceEquals(_controlSocket, ws))
                    {
                        _controlSocket = null;
                    }

                    if (ReferenceEquals(_frameSocket, ws))
                    {
                        _frameSocket = null;
                        ClearLatestFrame();
                    }

                    if (_controlSocket == null && _frameSocket == null)
                    {
                        SessionId = null;
                    }
                }
            }

            try
            {
                if (ws.State != WebSocketState.Closed)
                {
                    await CloseSocketAsync(ws, WebSocketCloseStatus.NormalClosure, string.Empty);
                }
            }
            catch
            {
                // ignore
            }

            ws.Dispose();
        }
    }

    /// <summary>
    /// 解析二进制帧头：
    /// magic(uint32) proto(uint16) codec(uint8) flags(uint8) seq(uint32) ts(f64)
    /// width(uint16) height(uint16) vpRev(uint32) sidLen(uint16) sid(utf8) payloadLen(uint32) payload
    /// 固定头 34 字节，之后是 sessionId，再之后 4 字节 payloadLength，最后是 payload。
    /// </summary>
    private bool IsActiveClient(WebSocket ws, BridgeClientState clientState)
    {
        if (clientState.Generation != Volatile.Read(ref _sessionGeneration))
        {
            return false;
        }

        return clientState.Channel == "control"
            ? ReferenceEquals(_controlSocket, ws)
            : ReferenceEquals(_frameSocket, ws);
    }

    private void OnBinaryFrame(WebSocket ws, byte[] data, BridgeClientState clientState)
    {
        if (!IsActiveClient(ws, clientState))
        {
            return;
        }

        if (data.Length < 34)
        {
            return;
        }

        int sidLen = BitConverter.ToUInt16(data, 28);          // 小端
        int headerAndSid = 34 + sidLen;
        if (data.Length < headerAndSid + 4)
        {
            _logger.LogWarning("桥接帧头长度异常，丢弃（data={Data}, sidLen={SidLen}）", data.Length, sidLen);
            return;
        }

        int payloadLen = BitConverter.ToInt32(data, 30 + sidLen); // 小端
        int payloadStart = headerAndSid;
        if (payloadLen <= 0 || payloadLen > MaxFramePayloadBytes || payloadLen > data.Length - payloadStart)
        {
            _logger.LogWarning("桥接帧长度异常，丢弃（data={Data}, payload={Payload}）", data.Length, payloadLen);
            return;
        }

        var frameSessionId = Encoding.UTF8.GetString(data, 30, sidLen);
        if (!string.Equals(frameSessionId, clientState.SessionId, StringComparison.Ordinal))
        {
            _logger.LogWarning("桥接帧 sessionId 与已认证会话不一致，丢弃");
            return;
        }

        byte codec = data[6];
        var payload = new byte[payloadLen];
        Array.Copy(data, payloadStart, payload, 0, payloadLen);

        Mat? mat = null;
        try
        {
            if (codec is 0 or 1) // JPEG 或 WEBP
            {
                mat = Cv2.ImDecode(payload, ImreadModes.Color);
            }
            else
            {
                // H.264 视频路径需 BetterGI 侧 WebCodecs VideoDecoder 支持，当前仅解码 JPEG/WebP。
                _logger.LogWarning("桥接收到暂不支持的编码 codec={Codec}（BetterGI 当前仅解码 JPEG/WebP）", codec);
                return;
            }

            if (mat == null || mat.Empty())
            {
                _logger.LogWarning("桥接帧解码失败");
                return;
            }

            // 统一缩放到配置的逻辑分辨率（默认 1920×1080），保证后续模板识别的坐标系一致。
            if (mat.Width != clientState.LogicalWidth || mat.Height != clientState.LogicalHeight)
            {
                Mat? resized = new Mat();
                try
                {
                    Cv2.Resize(mat, resized, new OpenCvSharp.Size(clientState.LogicalWidth, clientState.LogicalHeight));
                    mat.Dispose();
                    mat = resized;
                    resized = null!;
                }
                finally
                {
                    resized?.Dispose();
                }
            }

            lock (_frameLock)
            {
                if (!IsActiveClient(ws, clientState))
                {
                    return;
                }

                _latestFrame?.Dispose();
                _latestFrame = mat;
                _lastFrameTimestamp = Stopwatch.GetTimestamp();
                _hasReceivedFrameInSession = true;
                mat = null;
            }
        }
        finally
        {
            mat?.Dispose();
        }
    }

    private async Task OnTextMessageAsync(WebSocket ws, string text, BridgeClientState clientState, CancellationToken ct)
    {
        if (!IsActiveClient(ws, clientState))
        {
            return;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (Exception)
        {
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp) || typeProp.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var type = typeProp.GetString();
            if (type == "hello")
            {
                await ClosePolicyViolationAsync(ws, "HELLO_ALREADY_COMPLETED");
                return;
            }

            switch (type)
            {
                case "capture_status":
                    if (clientState.Channel != "frame")
                    {
                        return;
                    }

                    lock (_sessionLock)
                    {
                        if (!IsActiveClient(ws, clientState))
                        {
                            return;
                        }

                        if (root.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.String)
                        {
                            CaptureState = s.GetString()!;
                        }

                        if (root.TryGetProperty("fps", out var f) && f.ValueKind == JsonValueKind.Number)
                        {
                            LastFps = f.GetDouble();
                        }
                    }

                    break;
                case "viewport_changed":
                    if (clientState.Channel != "control")
                    {
                        return;
                    }

                    // 扩展负责坐标转换，这里仅记录用于状态展示。
                    if (root.TryGetProperty("sessionId", out var vpSid) && vpSid.ValueKind == JsonValueKind.String)
                    {
                        if (!string.Equals(vpSid.GetString(), clientState.SessionId, StringComparison.Ordinal))
                        {
                            await ClosePolicyViolationAsync(ws, "SESSION_MISMATCH");
                            return;
                        }
                    }

                    break;
                case "heartbeat":
                    // 扩展主动心跳；BetterGI 侧可在此更新活跃度，当前无需回复。
                    break;
                case "debugger_detached":
                    _logger.LogWarning("桥接报告 debugger_detached：{Reason}",
                        root.TryGetProperty("reason", out var r) ? r.GetString() : string.Empty);
                    lock (_sessionLock)
                    {
                        if (IsActiveClient(ws, clientState))
                        {
                            CaptureState = "DebuggerDetached";
                        }
                    }
                    break;
                case "session_error":
                    _logger.LogWarning("桥接报告 session_error：{Error}",
                        root.TryGetProperty("error", out var e) ? e.GetString() : string.Empty);
                    break;
                default:
                    _logger.LogDebug("桥接收到未处理消息类型: {Type}", type);
                    break;
            }
        }
    }

    private async Task<BridgeClientState?> AuthenticateClientAsync(WebSocket ws, string text, int generation)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            await ClosePolicyViolationAsync(ws, "HELLO_REQUIRED");
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "hello")
            {
                await ClosePolicyViolationAsync(ws, "HELLO_REQUIRED");
                return null;
            }

            var channel = root.TryGetProperty("channel", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            var sessionId = root.TryGetProperty("sessionId", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : string.Empty;
            if (channel is not ("control" or "frame") || string.IsNullOrWhiteSpace(sessionId))
            {
                await ClosePolicyViolationAsync(ws, "HELLO_INVALID");
                return null;
            }

            if (generation != Volatile.Read(ref _sessionGeneration))
            {
                await ClosePolicyViolationAsync(ws, "SESSION_EXPIRED");
                return null;
            }

            if (!string.IsNullOrEmpty(_sessionAuthenticationToken))
            {
                var tok = root.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : string.Empty;
                if (tok != _sessionAuthenticationToken)
                {
                    _logger.LogWarning("桥接握手 Token 无效，拒绝连接");
                    await SendJsonAsync(ws, new Dictionary<string, object?>
                    {
                        ["type"] = "hello_ack",
                        ["accepted"] = false,
                        ["error"] = "TOKEN_INVALID",
                    });
                    await ClosePolicyViolationAsync(ws, "TOKEN_INVALID");
                    return null;
                }
            }

            var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";
            var clientState = new BridgeClientState(
                channel,
                sessionId!,
                generation,
                _sessionLogicalWidth,
                _sessionLogicalHeight);
            Task helloAckTask;
            Task startCaptureTask;
            lock (_sessionLock)
            {
                if (generation != _sessionGeneration ||
                    (!string.IsNullOrEmpty(SessionId) &&
                     !string.Equals(SessionId, sessionId, StringComparison.Ordinal) &&
                     (_controlSocket?.State == WebSocketState.Open || _frameSocket?.State == WebSocketState.Open)))
                {
                    return null;
                }

                var existingSocket = channel == "control" ? _controlSocket : _frameSocket;
                if (existingSocket?.State == WebSocketState.Open && !ReferenceEquals(existingSocket, ws))
                {
                    return null;
                }

                helloAckTask = SendJsonAsync(ws, new Dictionary<string, object?>
                {
                    ["type"] = "hello_ack",
                    ["protocolVersion"] = 1,
                    ["bgiVersion"] = version,
                    ["accepted"] = true,
                    ["logicalWidth"] = clientState.LogicalWidth,
                    ["logicalHeight"] = clientState.LogicalHeight,
                    ["targetFps"] = _sessionTargetFps,
                    ["frameCodec"] = "jpeg",
                });
                startCaptureTask = SendJsonAsync(ws, new Dictionary<string, object?>
                {
                    ["type"] = "start_capture",
                    ["sessionId"] = sessionId,
                });

                SessionId = sessionId;
                if (channel == "control")
                {
                    _controlSocket = ws;
                    _controlSequence = 0;
                }
                else
                {
                    ClearLatestFrame();
                    _frameSocket = ws;
                }
            }

            await Task.WhenAll(helloAckTask, startCaptureTask);
            if (!IsActiveClient(ws, clientState))
            {
                return null;
            }

            _logger.LogInformation("► 桥接握手成功：channel={Channel}, sessionId={SessionId}", channel, sessionId);
            return clientState;
        }
    }

    private Task ClosePolicyViolationAsync(WebSocket ws, string reason)
    {
        return CloseSocketAsync(ws, WebSocketCloseStatus.PolicyViolation, reason);
    }

    private Task CloseSocketAsync(WebSocket ws, WebSocketCloseStatus status, string reason)
    {
        var sender = _socketSenders.GetValue(ws, _ => new SerializedSocketSender(_sessionToken));
        return sender.Enqueue(async ct =>
        {
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await ws.CloseAsync(status, reason, ct);
            }
        });
    }

    /// <summary>
    /// 向控制通道下发一条输入/控制消息（由 ChromeCdpInputBackend 调用）。
    /// </summary>
    public async Task SendControlAsync(object message)
    {
        var ws = _controlSocket;
        if (ws == null || ws.State != WebSocketState.Open)
        {
            _logger.LogWarning("桥接控制通道未连接，无法下发输入指令");
            return;
        }

        await SendJsonAsync(ws, message);
    }

    /// <summary>
    /// 按严格入队顺序为输入消息分配 sequence，避免并发调用时序号与实际上行顺序倒置。
    /// </summary>
    public Task SendControlAsync(string type, Dictionary<string, object?> extra)
    {
        lock (_controlEnqueueLock)
        {
            var message = new Dictionary<string, object?>
            {
                ["type"] = type,
                ["sessionId"] = SessionId,
                ["sequence"] = ++_controlSequence,
            };

            foreach (var (key, value) in extra)
            {
                message[key] = value;
            }

            return SendControlAsync(message);
        }
    }

    private Task SendJsonAsync(WebSocket ws, object message)
    {
        string json;
        try
        {
            json = JsonSerializer.Serialize(message);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "桥接消息序列化失败");
            return Task.CompletedTask;
        }

        var sender = _socketSenders.GetValue(ws, _ => new SerializedSocketSender(_sessionToken));
        return sender.Enqueue(ct => SendJsonCoreAsync(ws, json, ct));
    }

    private async Task SendJsonCoreAsync(WebSocket ws, string json, CancellationToken ct)
    {
        try
        {
            if (ws.State != WebSocketState.Open)
            {
                return;
            }

            var bytes = Encoding.UTF8.GetBytes(json);
            await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "桥接发送失败");
        }
    }

    /// <summary>
    /// 取出最新一帧的副本（调用方负责 Dispose）。无帧时返回 null。
    /// </summary>
    public Mat? GetLatestFrame()
    {
        lock (_frameLock)
        {
            return IsFrameFreshUnsafe() ? _latestFrame!.Clone() : null;
        }
    }

    private bool IsFrameFreshUnsafe()
    {
        if (_latestFrame == null || _lastFrameTimestamp == 0)
        {
            return false;
        }

        var targetFps = Math.Max(1, _sessionTargetFps);
        var maxAge = TimeSpan.FromSeconds(Math.Max(2d, 3d / targetFps));
        return Stopwatch.GetElapsedTime(_lastFrameTimestamp) <= maxAge;
    }

    private void ClearLatestFrame()
    {
        lock (_frameLock)
        {
            _latestFrame?.Dispose();
            _latestFrame = null;
            _lastFrameTimestamp = 0;
        }
    }

    /// <summary>
    /// 当前桥接会话的取消令牌。各模块可观测此令牌以获知「网页云原神会话已结束 / 进入关闭状态」。
    /// 仅在 <see cref="EnsureStarted"/> 之后有效；停止后变为已取消状态。
    /// </summary>
    public CancellationToken SessionToken => _sessionToken;

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            StopCore();
        }
    }

    private void StopCore()
    {
        unchecked
        {
            _sessionGeneration++;
        }

        var sessionCts = _cts;
        var listener = _listener;
        var listenTask = _listenTask;
        try
        {
            listener?.Stop();
            listenTask?.Wait(500);
        }
        catch
        {
            // ignore
        }

        var clientSockets = new List<WebSocket>(_clientSockets.Keys);
        var clientTasks = new List<Task>(_clientTasks.Values);
        var pendingSends = new List<Task>();
        var releaseTask = TaskContext.Instance().Input?.ReleaseAllAsync();
        if (releaseTask != null)
        {
            pendingSends.Add(releaseTask);
        }

        // 通知 Chrome 扩展进入关闭状态（停止推送画面 / 释放资源）。
        try
        {
            if (_controlSocket?.State == WebSocketState.Open)
            {
                pendingSends.Add(SendControlAsync(new Dictionary<string, object?>
                {
                    ["type"] = "shutdown_session",
                    ["reason"] = "bgi_stop",
                }));
            }
        }
        catch
        {
            // ignore
        }

        // 通知网页控制台客户端服务即将停止。
        try
        {
            pendingSends.Add(WebConsoleHub.Instance.BroadcastAsync(new { type = "server_shutdown" }));
        }
        catch
        {
            // ignore
        }

        try
        {
            Task.WaitAll(pendingSends.ToArray(), 500);
        }
        catch
        {
            // 停止流程不因客户端断开而失败
        }

        try
        {
            sessionCts?.Cancel();
        }
        catch
        {
            // ignore
        }

        WebConsoleHub.Instance.StopSession();

        foreach (var socket in clientSockets)
        {
            try
            {
                socket.Abort();
            }
            catch
            {
                // ignore
            }
        }

        try
        {
            listener?.Close();
        }
        catch
        {
            // ignore
        }

        if (listenTask != null)
        {
            clientTasks.Add(listenTask);
        }

        try
        {
            Task.WaitAll(clientTasks.ToArray(), 2_000);
        }
        catch
        {
            // ignore
        }

        foreach (var socket in clientSockets)
        {
            try
            {
                socket.Dispose();
            }
            catch
            {
                // ignore
            }
        }

        _clientSockets.Clear();
        _clientTasks.Clear();
        _listener = null;
        _listenTask = null;
        sessionCts?.Dispose();
        _cts = null;
        _sessionAuthenticationToken = string.Empty;
        _controlSocket = null;
        _frameSocket = null;
        SessionId = null;
        CaptureState = "Disconnected";
        LastFps = null;
        _hasReceivedFrameInSession = false;
        ClearLatestFrame();
    }

    public void Dispose()
    {
        Stop();
        GC.SuppressFinalize(this);
    }
}
