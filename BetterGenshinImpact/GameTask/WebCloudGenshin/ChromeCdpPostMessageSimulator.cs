using BetterGenshinImpact.Core.Simulator;
using BetterGenshinImpact.GameTask;
using System;
using System.Threading;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

/// <summary>
/// 网页云原神后台输入模拟器。
/// 重写 <see cref="PostMessageSimulator"/> 的全部公共方法，把后台键鼠输入改走
/// <see cref="ChromeCdpInputBackend"/>（经桥接下发到 Chrome 扩展）。
/// 网页云原神没有真实窗口，PostMessage 无意义，因此这些“后台”输入与“前台”输入一样都走 CDP。
///
/// 坐标约定：与 <see cref="ChromeCdpInputSimulator"/> 一致，按当前会话逻辑空间下发。
/// </summary>
public sealed class ChromeCdpPostMessageSimulator : PostMessageSimulator
{
    public ChromeCdpPostMessageSimulator(System.IntPtr hWnd) : base(hWnd)
    {
    }

    private ChromeCdpInputBackend? Input
    {
        get
        {
            var ctx = TaskContext.Instance();
            return ctx.IsWebCloud ? ctx.Input : null;
        }
    }

    public override PostMessageSimulator LeftButtonClick(int x, int y)
    {
        Input?.MouseClickAsync(ClampX(x), ClampY(y), "left", holdMs: 100, clickCount: 1);
        return this;
    }

    public override PostMessageSimulator LeftButtonClickBackground(int x, int y)
    {
        Input?.MouseClickAsync(ClampX(x), ClampY(y), "left", holdMs: 100, clickCount: 1);
        return this;
    }

    public override PostMessageSimulator LeftButtonClick()
    {
        Input?.MouseClickAsync(16, 16, "left", holdMs: 100, clickCount: 1);
        return this;
    }

    public override PostMessageSimulator LeftButtonClickBackground()
    {
        Input?.MouseClickAsync(16, 16, "left", holdMs: 100, clickCount: 1);
        return this;
    }

    public override PostMessageSimulator LeftButtonDown()
    {
        Input?.MouseDownAsync(16, 16, "left");
        return this;
    }

    public override PostMessageSimulator LeftButtonUp()
    {
        Input?.MouseUpAsync("left", 16, 16);
        return this;
    }

    public override PostMessageSimulator RightButtonDown()
    {
        Input?.MouseDownAsync(16, 16, "right");
        return this;
    }

    public override PostMessageSimulator RightButtonUp()
    {
        Input?.MouseUpAsync("right", 16, 16);
        return this;
    }

    public override PostMessageSimulator RightButtonClick()
    {
        Input?.MouseClickAsync(16, 16, "right", holdMs: 100, clickCount: 1);
        return this;
    }

    public override PostMessageSimulator KeyPress(User32.VK vk)
    {
        SendKey(vk, "down");
        SendKey(vk, "up");
        return this;
    }

    public override PostMessageSimulator KeyPress(User32.VK vk, int ms)
    {
        SendKey(vk, "down");
        Thread.Sleep(ms);
        SendKey(vk, "up");
        return this;
    }

    public override PostMessageSimulator LongKeyPress(User32.VK vk)
    {
        SendKey(vk, "down");
        Thread.Sleep(1000);
        SendKey(vk, "up");
        return this;
    }

    public override PostMessageSimulator KeyDown(User32.VK vk)
    {
        SendKey(vk, "down");
        return this;
    }

    public override PostMessageSimulator KeyUp(User32.VK vk)
    {
        SendKey(vk, "up");
        return this;
    }

    public override PostMessageSimulator KeyPressBackground(User32.VK vk)
    {
        SendKey(vk, "down");
        SendKey(vk, "up");
        return this;
    }

    public override PostMessageSimulator KeyDownBackground(User32.VK vk)
    {
        SendKey(vk, "down");
        return this;
    }

    public override PostMessageSimulator KeyUpBackground(User32.VK vk)
    {
        SendKey(vk, "up");
        return this;
    }

    public override PostMessageSimulator Sleep(int ms)
    {
        Thread.Sleep(ms);
        return this;
    }

    private void SendKey(User32.VK vk, string action)
    {
        var input = Input;
        if (input == null) return;
        _ = input.KeyEventAsync(action, VkCodeMapping.VkToPhysicalCode(vk), (int)vk);
    }

    private static double ClampX(int x)
    {
        var max = Math.Max(0, TaskContext.Instance().SystemInfo.GameScreenSize.Width - 1);
        return Math.Clamp(x, 0, max);
    }

    private static double ClampY(int y)
    {
        var max = Math.Max(0, TaskContext.Instance().SystemInfo.GameScreenSize.Height - 1);
        return Math.Clamp(y, 0, max);
    }
}
