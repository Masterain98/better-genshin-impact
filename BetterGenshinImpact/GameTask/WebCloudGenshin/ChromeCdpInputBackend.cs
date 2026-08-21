using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

/// <summary>
/// 网页云原神输入后端。
/// 通过 BrowserBridgeServer 向 Chrome 扩展下发键鼠输入指令；
/// 坐标使用 BetterGI 逻辑空间（1920×1080），由扩展端按视口换算为 CDP 输入坐标。
/// </summary>
public sealed class ChromeCdpInputBackend
{
    private readonly ILogger<ChromeCdpInputBackend> _logger = App.GetLogger<ChromeCdpInputBackend>();

    private int _sequence;

    private Task SendAsync(string type, Dictionary<string, object?> extra)
    {
        var msg = new Dictionary<string, object?>
        {
            ["type"] = type,
            ["sessionId"] = BrowserBridgeServer.Instance.SessionId,
            ["sequence"] = Interlocked.Increment(ref _sequence),
        };

        foreach (var kv in extra)
        {
            msg[kv.Key] = kv.Value;
        }

        return BrowserBridgeServer.Instance.SendControlAsync(msg);
    }

    /// <summary>键盘事件。physicalCode 如 "KeyW"，virtualKey 为 Windows VK（可为 0）。</summary>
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

    /// <summary>绝对点击。x/y 为 BetterGI 逻辑坐标（1920×1080）。</summary>
    public Task MouseClickAsync(double x, double y, string button = "left", int holdMs = 50, int clickCount = 1)
    {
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

    /// <summary>绝对移动（不按键）。</summary>
    public Task MouseMoveAbsoluteAsync(double x, double y)
    {
        return SendAsync("mouse_move_absolute", new Dictionary<string, object?>
        {
            ["x"] = x,
            ["y"] = y,
            ["coordinateSpace"] = "bgi-logical",
        });
    }

    /// <summary>相对移动（视角控制）。dx/dy 为逻辑像素增量。</summary>
    public Task MouseMoveRelativeAsync(double dx, double dy)
    {
        return SendAsync("mouse_move_relative", new Dictionary<string, object?>
        {
            ["dx"] = dx,
            ["dy"] = dy,
        });
    }

    /// <summary>拖拽。</summary>
    public Task MouseDragAsync(double fromX, double fromY, double toX, double toY, int durationMs = 400, int steps = 20)
    {
        return SendAsync("mouse_drag", new Dictionary<string, object?>
        {
            ["from"] = new Dictionary<string, double> { ["x"] = fromX, ["y"] = fromY },
            ["to"] = new Dictionary<string, double> { ["x"] = toX, ["y"] = toY },
            ["durationMs"] = durationMs,
            ["steps"] = steps,
            ["coordinateSpace"] = "bgi-logical",
        });
    }

    /// <summary>滚轮。</summary>
    public Task MouseWheelAsync(double deltaX, double deltaY, double x = 960, double y = 540)
    {
        return SendAsync("mouse_wheel", new Dictionary<string, object?>
        {
            ["deltaX"] = deltaX,
            ["deltaY"] = deltaY,
            ["x"] = x,
            ["y"] = y,
            ["coordinateSpace"] = "bgi-logical",
        });
    }

    /// <summary>按下并保持指定鼠标按钮。</summary>
    public Task MouseDownAsync(double x, double y, string button = "left")
    {
        return SendAsync("mouse_down", new Dictionary<string, object?>
        {
            ["x"] = x,
            ["y"] = y,
            ["coordinateSpace"] = "bgi-logical",
            ["button"] = button,
        });
    }

    /// <summary>释放指定鼠标按钮。</summary>
    public Task MouseUpAsync(string button, double x = 960, double y = 540)
    {
        return SendAsync("mouse_up", new Dictionary<string, object?>
        {
            ["x"] = x,
            ["y"] = y,
            ["coordinateSpace"] = "bgi-logical",
            ["button"] = button,
        });
    }

    /// <summary>幂等释放所有按键与鼠标按钮。</summary>
    public Task ReleaseAllAsync()
    {
        return SendAsync("release_all", new Dictionary<string, object?>());
    }
}
