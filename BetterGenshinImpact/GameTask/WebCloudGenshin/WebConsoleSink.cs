using Serilog.Core;
using Serilog.Events;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

/// <summary>
/// Serilog 日志接收器：把 BetterGI 的日志转投到 <see cref="WebConsoleHub"/>，
/// 从而实时推送到网页控制台。该 Sink 在应用启动即注册，但只有在存在网页控制台
/// 客户端（即网页云原神模式且桥接服务运行中）时才会真正产生网络传输。
/// </summary>
public sealed class WebConsoleSink : ILogEventSink
{
    public void Emit(LogEvent logEvent)
    {
        try
        {
            if (logEvent.Level == LogEventLevel.Debug && !WebInputTrace.IsEnabled)
            {
                return;
            }

            var source = string.Empty;
            if (logEvent.Properties.TryGetValue("SourceContext", out var sc) && sc is ScalarValue sv && sv.Value is string s)
            {
                source = s;
            }

            WebConsoleHub.Instance.PushLog(new WebConsoleLogEntry(
                Timestamp: logEvent.Timestamp.UtcDateTime,
                Level: logEvent.Level.ToString(),
                Source: source,
                Message: logEvent.RenderMessage(),
                Exception: logEvent.Exception?.ToString()));
        }
        catch
        {
            // 日志链路不能影响主流程
        }
    }
}
