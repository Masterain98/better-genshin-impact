using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.Core.Config;

/// <summary>
/// 网页云原神桥接配置。
/// BetterGI 作为本地 WebSocket 服务端，等待 Chrome 扩展连接并推送画面帧 / 接收输入指令。
/// </summary>
public partial class BrowserBridgeConfig : ObservableObject
{
    /// <summary>
    /// 本地桥接服务监听端口（默认 51888）。
    /// </summary>
    [ObservableProperty]
    private int _port = 51888;

    /// <summary>
    /// 本地桥接服务监听地址。
    /// 127.0.0.1 = 仅本机回环；0.0.0.0 = 全部网卡（服务端内部映射为 * 以符合 http.sys 通配规则）；
    /// 也可填写具体网卡 IPv4 以仅监听该网卡。
    /// </summary>
    [ObservableProperty]
    private string _listenAddress = "127.0.0.1";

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

    /// <summary>
    /// 是否向网页控制台输出逐条键鼠事件和桥接协议调试信息。
    /// </summary>
    [ObservableProperty]
    private bool _enableInputTrace;
}
