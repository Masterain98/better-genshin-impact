using BetterGenshinImpact.Core.Simulator;
using BetterGenshinImpact.GameTask.Common.Map;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.WebCloudGenshin;
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoPathing;

public class CameraRotateTask(CancellationToken ct)
{
    private readonly double _dpi = TaskContext.Instance().DpiScale;

    /// <summary>
    /// 向目标角度旋转
    /// </summary>
    /// <param name="targetOrientation"></param>
    /// <param name="imageRegion"></param>
    /// <returns></returns>
    public float RotateToApproach(float targetOrientation, ImageRegion imageRegion)
    {
        var (diff, mouseDelta) = CalculateRotation(targetOrientation, imageRegion);
        if (mouseDelta != 0)
        {
            Simulation.SendInput.Mouse.MoveMouseBy(mouseDelta, 0);
        }
        return diff;
    }

    public async Task<float> RotateToApproachAsync(float targetOrientation, ImageRegion imageRegion)
    {
        if (!TaskContext.Instance().IsWebCloud)
        {
            return RotateToApproach(targetOrientation, imageRegion);
        }

        var (diff, mouseDelta) = CalculateRotation(targetOrientation, imageRegion);
        if (mouseDelta == 0)
        {
            return diff;
        }

        var input = TaskContext.Instance().Input
                    ?? throw new WebInputException("网页云原神输入后端尚未初始化");
        var bridge = BrowserBridgeServer.Instance;
        var frameSequence = bridge.LatestFrameSequence;
        await input.MouseMoveRelativeAndWaitAsync(mouseDelta, 0, ct).ConfigureAwait(false);
        if (!await bridge.WaitForFrameAfterAsync(frameSequence, TimeSpan.FromMilliseconds(750), ct).ConfigureAwait(false))
        {
            throw new WebInputException("网页视角输入已确认，但未在 750ms 内收到更新后的云原神画面帧");
        }

        return diff;
    }

    private (float Diff, int MouseDelta) CalculateRotation(float targetOrientation, ImageRegion imageRegion)
    {
        var currentOrientation = CameraOrientation.Compute(imageRegion.SrcMat);
        var diff = (currentOrientation - targetOrientation + 180) % 360 - 180;
        diff += diff < -180 ? 360 : 0;
        if (diff == 0)
        {
            return (diff, 0);
        }

        double controlRatio = 1;
        if (Math.Abs(diff) > 90)
        {
            controlRatio = 4;
        }
        else if (Math.Abs(diff) > 30)
        {
            controlRatio = 3;
        }
        else if (Math.Abs(diff) > 5)
        {
            controlRatio = 2;
        }

        return (diff, (int)Math.Round(-controlRatio * diff * _dpi));
    }

    /// <summary>
    /// 转动视角到目标角度
    /// </summary>
    /// <param name="targetOrientation">目标角度</param>
    /// <param name="maxDiff">最大误差</param>
    /// <param name="maxTryTimes">最大尝试次数（超时时间）</param>
    /// <returns></returns>
    public async Task<bool> WaitUntilRotatedTo(int targetOrientation, int maxDiff, int maxTryTimes = 50)
    {
        bool isSuccessful = false;
        int count = 0;
        var progressGuard = new CameraRotationProgressGuard();
        while (!ct.IsCancellationRequested)
        {
            using var screen = CaptureToRectArea();
            var diff = await RotateToApproachAsync(targetOrientation, screen).ConfigureAwait(false);
            var absoluteDiff = Math.Abs(diff);
            if (absoluteDiff < maxDiff)
            {
                isSuccessful = true;
                break;
            }

            if (TaskContext.Instance().IsWebCloud && progressGuard.Observe(absoluteDiff))
            {
                throw new WebInputException(
                    $"camera_not_consuming_relative_input：连续 5 张新画面未观察到视角向目标收敛（当前偏差 {absoluteDiff:F1}°）");
            }

            if (count > maxTryTimes)
            {
                Logger.LogWarning("视角转动到目标角度超时，停止转动");
                break;
            }

            if (!TaskContext.Instance().IsWebCloud)
            {
                await Delay(50, ct);
            }
            count++;
        }
        return isSuccessful;
    }
}

internal sealed class CameraRotationProgressGuard(int maxNoProgressFrames = 5, double minimumImprovement = 0.5)
{
    private double? _previousAbsoluteDiff;
    private int _consecutiveNoProgressFrames;

    public bool Observe(double absoluteDiff)
    {
        if (_previousAbsoluteDiff is { } previous)
        {
            _consecutiveNoProgressFrames = absoluteDiff >= previous - minimumImprovement
                ? _consecutiveNoProgressFrames + 1
                : 0;
        }

        _previousAbsoluteDiff = absoluteDiff;
        return _consecutiveNoProgressFrames >= maxNoProgressFrames;
    }
}
