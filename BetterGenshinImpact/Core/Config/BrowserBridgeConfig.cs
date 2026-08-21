using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.Core.Config;

/// <summary>
/// 网页云原神桥接配置。
/// BetterGI 作为本地 WebSocket 服务端，等待 Chrome 扩展连接并推送画面帧 / 接收输入指令。
/// </summary>
public partial class BrowserBridgeConfig : ObservableObject
{
    /// <summary>
    /// 本地桥接服务监听端口（仅回环 127.0.0.1）。
    /// </summary>
    [ObservableProperty]
    private int _port = 51888;

    /// <summary>
    /// 一次性连接 Token；为空表示不校验。
    /// </summary>
    [ObservableProperty]
    private string _token = "";

    /// <summary>
    /// BetterGI 期望的标准逻辑画面宽（与扩展协商）。
    /// </summary>
    [ObservableProperty]
    private int _logicalWidth = 1920;

    /// <summary>
    /// BetterGI 期望的标准逻辑画面高。
    /// </summary>
    [ObservableProperty]
    private int _logicalHeight = 1080;

    /// <summary>
    /// 建议目标帧率（与扩展协商，默认 30）。
    /// </summary>
    [ObservableProperty]
    private int _targetFps = 30;

    /// <summary>
    /// JPEG 编码质量（0~1，默认 0.7）。
    /// </summary>
    [ObservableProperty]
    private double _quality = 0.7;
}
