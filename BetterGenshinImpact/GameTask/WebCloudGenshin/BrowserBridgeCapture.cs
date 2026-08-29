using BetterGenshinImpact.Helpers;
using Fischless.GameCapture;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

/// <summary>
/// 网页云原神捕获器。
/// 实现 Fischless.GameCapture.IGameCapture，使 BetterGI 任务系统无需改动即可
/// 通过新的「桥接」方式拿到网页云原神的画面：帧由 BrowserBridgeServer 从 Chrome 扩展接收并解码。
/// </summary>
public sealed class BrowserBridgeCapture : IGameCapture
{
    private readonly ILogger<BrowserBridgeCapture> _logger = App.GetLogger<BrowserBridgeCapture>();

    private bool _capturing;

    public bool IsCapturing => _capturing;

    public void Start(nint hWnd, Dictionary<string, object>? settings = null)
    {
        // 网页云原神没有真实窗口句柄；确保本地桥接服务已监听，等待扩展推送画面。
        BrowserBridgeServer.Instance.EnsureStarted();
        _capturing = true;
        _logger.LogInformation("► 网页云原神捕获已启动，等待 Chrome 扩展推送画面帧（端口 {Port}）",
            TaskContext.Instance().Config.BrowserBridgeConfig.Port);
    }

    public GameCaptureFrame? Capture()
    {
        if (!_capturing)
        {
            return null;
        }

        var mat = BrowserBridgeServer.Instance.GetLatestFrame();
        if (mat == null)
        {
            return null;
        }

        // 返回的 Mat 由调用方（GameCaptureFrame）负责 Dispose。
        return new GameCaptureFrame(mat);
    }

    public void Stop()
    {
        _capturing = false;
        _logger.LogInformation("► 网页云原神捕获已停止");
    }

    public void Dispose()
    {
        Stop();
    }
}
