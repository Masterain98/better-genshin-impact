using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

/// <summary>
/// 网页云原神输入后端。它是 BGI 侧虚拟鼠标位置的唯一状态源。
/// 坐标使用 BetterGI 当前会话逻辑空间，由扩展端按视口换算为 CDP 输入坐标。
/// </summary>
public sealed class ChromeCdpInputBackend
{
    private readonly ILogger<ChromeCdpInputBackend> _logger = App.GetLogger<ChromeCdpInputBackend>();
    private readonly WebVirtualCursor _cursor = new();

    private Task SendAsync(string type, Dictionary<string, object?> extra) =>
        BrowserBridgeServer.Instance.SendControlAsync(type, extra);

    public (double X, double Y) GetVirtualCursor() => _cursor.Position;

    public void ResetVirtualCursor(double width, double height) => _cursor.Reset(width, height);

    private void UpdateVirtualCursor(double x, double y) => _cursor.Set(x, y);

    public Task KeyEventAsync(string action, string physicalCode, int virtualKey = 0, bool repeat = false)
    {
        return SendAsync("key_event", new Dictionary<string, object?>
        {
            ["action"] = action,
            ["physicalCode"] = physicalCode,
            ["virtualKey"] = virtualKey,
            ["repeat"] = repeat,
        });
    }

    public Task MouseClickAsync(double x, double y, string button = "left", int holdMs = 50, int clickCount = 1)
    {
        UpdateVirtualCursor(x, y);
        return SendAsync("mouse_click", new Dictionary<string, object?>
        {
            ["x"] = x,
            ["y"] = y,
            ["coordinateSpace"] = "bgi-logical",
            ["button"] = button,
            ["holdMs"] = holdMs,
            ["clickCount"] = clickCount,
        });
    }

    public Task MouseMoveAbsoluteAsync(double x, double y)
    {
        UpdateVirtualCursor(x, y);
        return SendAsync("mouse_move_absolute", new Dictionary<string, object?>
        {
            ["x"] = x,
            ["y"] = y,
            ["coordinateSpace"] = "bgi-logical",
        });
    }

    public Task MouseMoveRelativeAsync(double dx, double dy)
    {
        return SendAsync("mouse_move_relative", new Dictionary<string, object?>
        {
            ["dx"] = dx,
            ["dy"] = dy,
        });
    }

    public async Task<WebInputAcknowledgement> MouseMoveRelativeAndWaitAsync(
        double dx,
        double dy,
        CancellationToken cancellationToken = default)
    {
        var bridge = BrowserBridgeServer.Instance;
        if (!bridge.SupportsControlCapability(WebInputCapabilities.ForegroundRelativeInputV1))
        {
            throw new WebInputException("当前 Chrome 扩展不支持已确认的前台视角输入，请升级到 0.1.7 或更高版本");
        }

        var extra = new Dictionary<string, object?>
        {
            ["dx"] = dx,
            ["dy"] = dy,
        };
        if (bridge.ViewportRevision > 0)
        {
            extra["viewportRevision"] = bridge.ViewportRevision;
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var acknowledgement = await bridge.SendControlAndWaitForAckAsync(
            "mouse_move_relative",
            extra,
            TimeSpan.FromSeconds(1),
            cancellationToken).ConfigureAwait(false);

        if (WebInputTrace.IsEnabled)
        {
            _logger.LogDebug(
                "网页视角输入回执：Sequence={Sequence}，Status={Status}，Requested=({RequestedX},{RequestedY})，Observed=({ObservedX},{ObservedY})，Anchor=({AnchorX},{AnchorY})，Frame={TargetFrameId}，Target={TargetSource}，Focused={Focused}，Visibility={Visibility}，PointerLocked={PointerLocked}，ElapsedMs={ElapsedMs}",
                acknowledgement.Sequence,
                acknowledgement.Status,
                acknowledgement.RequestedDeltaX ?? dx,
                acknowledgement.RequestedDeltaY ?? dy,
                acknowledgement.ObservedDeltaX,
                acknowledgement.ObservedDeltaY,
                acknowledgement.AnchorX,
                acknowledgement.AnchorY,
                acknowledgement.TargetFrameId,
                acknowledgement.TargetSource,
                acknowledgement.DocumentFocused,
                acknowledgement.VisibilityState,
                acknowledgement.PointerLocked,
                stopwatch.ElapsedMilliseconds);
        }

        if (acknowledgement.Status != WebInputStatus.Completed)
        {
            throw new WebInputException(
                DescribeRelativeInputError(acknowledgement.Error),
                acknowledgement.Status,
                acknowledgement.Sequence);
        }

        if (acknowledgement.ObservedDeltaX is not { } observedX ||
            acknowledgement.ObservedDeltaY is not { } observedY ||
            acknowledgement.RequestedDeltaX is not { } requestedX ||
            acknowledgement.RequestedDeltaY is not { } requestedY ||
            Math.Abs(observedX - requestedX) > 0.001 ||
            Math.Abs(observedY - requestedY) > 0.001)
        {
            throw new WebInputException(
                "Chrome 扩展未确认游戏页面读取到精确视角位移",
                WebInputStatus.Failed,
                acknowledgement.Sequence);
        }

        return acknowledgement;
    }

    private static string DescribeRelativeInputError(string? error) => error switch
    {
        "foreground_required" => "网页云原神必须保持为 Chrome 前台标签页，且 Chrome 窗口必须处于焦点状态",
        "relative_target_unavailable" => "Chrome 扩展未找到网页云原神的实际游戏画面元素",
        "relative_event_not_observed" => "可信鼠标事件未到达网页云原神的实际游戏目标",
        "relative_delta_mismatch" => "网页云原神读取到的视角位移与 BetterGI 请求不一致",
        "relative_context_navigated" => "网页云原神 frame 在视角输入过程中发生了导航或重建",
        _ => $"网页云原神视角输入失败：{error ?? "未知错误"}",
    };

    /// <summary>原子拖拽，并等待扩展确认已经释放鼠标。</summary>
    public async Task<WebInputAcknowledgement> MouseDragAsync(
        double fromX,
        double fromY,
        double toX,
        double toY,
        IReadOnlyList<WebInputPoint>? points = null,
        int durationMs = 400,
        int steps = 20,
        CancellationToken cancellationToken = default)
    {
        UpdateVirtualCursor(fromX, fromY);
        var extra = new Dictionary<string, object?>
        {
            ["from"] = new Dictionary<string, double> { ["x"] = fromX, ["y"] = fromY },
            ["to"] = new Dictionary<string, double> { ["x"] = toX, ["y"] = toY },
            ["durationMs"] = durationMs,
            ["steps"] = steps,
            ["coordinateSpace"] = "bgi-logical",
        };
        if (points is { Count: > 0 })
        {
            extra["points"] = points.Select(point => new Dictionary<string, double>
            {
                ["x"] = point.X,
                ["y"] = point.Y,
            }).ToArray();
        }

        var viewportRevision = BrowserBridgeServer.Instance.ViewportRevision;
        if (viewportRevision > 0)
        {
            extra["viewportRevision"] = viewportRevision;
        }

        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(durationMs + 2_000, 3_000, 10_000));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var acknowledgement = await BrowserBridgeServer.Instance.SendControlAndWaitForAckAsync(
            "mouse_drag", extra, timeout, cancellationToken).ConfigureAwait(false);

        if (acknowledgement.FinalX is { } finalX && acknowledgement.FinalY is { } finalY)
        {
            UpdateVirtualCursor(finalX, finalY);
        }
        else if (acknowledgement.Status == WebInputStatus.Completed)
        {
            UpdateVirtualCursor(toX, toY);
        }

        if (WebInputTrace.IsEnabled)
        {
            _logger.LogDebug(
                "网页地图原子拖拽回执：Sequence={Sequence}，Status={Status}，ViewportRevision={ViewportRevision}，ElapsedMs={ElapsedMs}，Final=({FinalX},{FinalY})",
                acknowledgement.Sequence,
                acknowledgement.Status,
                acknowledgement.ViewportRevision,
                stopwatch.ElapsedMilliseconds,
                acknowledgement.FinalX,
                acknowledgement.FinalY);
        }

        if (acknowledgement.Status != WebInputStatus.Completed)
        {
            throw new WebInputException(
                $"网页地图拖拽未完成：{acknowledgement.Error ?? acknowledgement.Status.ToString()}",
                acknowledgement.Status,
                acknowledgement.Sequence);
        }

        return acknowledgement;
    }

    public Task MouseWheelAsync(double deltaX, double deltaY, double x, double y)
    {
        UpdateVirtualCursor(x, y);
        return SendAsync("mouse_wheel", new Dictionary<string, object?>
        {
            ["deltaX"] = deltaX,
            ["deltaY"] = deltaY,
            ["x"] = x,
            ["y"] = y,
            ["coordinateSpace"] = "bgi-logical",
        });
    }

    public Task MouseWheelAsync(double deltaX, double deltaY)
    {
        var (x, y) = GetVirtualCursor();
        return MouseWheelAsync(deltaX, deltaY, x, y);
    }

    public Task MouseDownAsync(double x, double y, string button = "left")
    {
        UpdateVirtualCursor(x, y);
        return SendAsync("mouse_down", new Dictionary<string, object?>
        {
            ["x"] = x,
            ["y"] = y,
            ["coordinateSpace"] = "bgi-logical",
            ["button"] = button,
        });
    }

    public Task MouseDownAsync(string button = "left")
    {
        var (x, y) = GetVirtualCursor();
        return MouseDownAsync(x, y, button);
    }

    public Task MouseUpAsync(string button, double x, double y)
    {
        UpdateVirtualCursor(x, y);
        return SendAsync("mouse_up", new Dictionary<string, object?>
        {
            ["x"] = x,
            ["y"] = y,
            ["coordinateSpace"] = "bgi-logical",
            ["button"] = button,
        });
    }

    public Task MouseUpAsync(string button = "left")
    {
        var (x, y) = GetVirtualCursor();
        return MouseUpAsync(button, x, y);
    }

    public Task ReleaseAllAsync() => SendAsync("release_all", new Dictionary<string, object?>());
}
