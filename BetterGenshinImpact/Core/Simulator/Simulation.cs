using Fischless.WindowsInput;
using System;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.WebCloudGenshin;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;

namespace BetterGenshinImpact.Core.Simulator;

public class Simulation
{
    /// <summary>
    /// BetterGI 统一的输入入口。
    /// 网页云原神模式下返回 <see cref="ChromeCdpInputSimulator"/>，把所有键鼠操作改走 Chrome 桥接；
    /// 其余模式返回真实的 Windows InputSimulator。
    /// 大多数任务脚本都通过本属性下发输入，因此无需逐个修改即可在网页模式下工作。
    /// </summary>
    public static IInputSimulator SendInput =>
        TaskContext.Instance().IsWebCloud ? ChromeCdpInputSimulator.Instance : RealSendInput;

    private static readonly InputSimulator RealSendInput = new();

    public static MouseEventSimulator MouseEvent { get; } = new();

    public static PostMessageSimulator PostMessage(IntPtr hWnd)
    {
        var context = TaskContext.Instance();
        return context.IsWebCloud
            ? context.PostMessageSimulator
            : new PostMessageSimulator(hWnd);
    }

    public static void ReleaseAllKey()
    {
        if (TaskContext.Instance().IsWebCloud)
        {
            try
            {
                var releaseTask = TaskContext.Instance().Input?.ReleaseAllAsync();
                if (releaseTask != null && !releaseTask.Wait(TimeSpan.FromMilliseconds(500)))
                {
                    TaskControl.Logger.LogWarning("释放网页输入状态超时，释放命令仍在后台排队");
                }
            }
            catch (Exception e)
            {
                TaskControl.Logger.LogDebug(e, "释放网页输入状态失败");
            }

            return;
        }

        foreach (User32.VK key in Enum.GetValues(typeof(User32.VK)))
        {
            // 检查键是否被按下
            if (IsKeyDown(key)) // 强制转换 VK 枚举为 int
            {
                TaskControl.Logger.LogDebug($"解除{key}的按下状态.");
                SendInput.Keyboard.KeyUp(key);
            }
        }
		SendInput.Mouse.LeftButtonUp();
        SendInput.Mouse.RightButtonUp();
        SendInput.Mouse.MiddleButtonUp();
    }

    public static bool IsKeyDown(User32.VK key)
    {
        // 获取按键状态
        var state = User32.GetAsyncKeyState((int)key);

        // 检查高位是否为 1（表示按键被按下）
        return (state & 0x8000) != 0;
    }
}
