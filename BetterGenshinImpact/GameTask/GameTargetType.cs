namespace BetterGenshinImpact.GameTask;

/// <summary>
/// 运行目标类型。
/// 用于区分本地原神 / PC 云原神 / 网页云原神，驱动不同的捕获与输入后端。
/// </summary>
public enum GameTargetType
{
    LocalGenshin,
    PcCloudGenshin,
    WebCloudGenshin,
}
