using BetterGenshinImpact.Core.Simulator;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Model.Area.Converter;
using BetterGenshinImpact.GameTask.WebCloudGenshin;
using BetterGenshinImpact.Helpers;
using Fischless.WindowsInput;
using Microsoft.Extensions.Logging;
using System;
using System.Drawing;
using Fischless.GameCapture;
using OpenCvSharp;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.Model.Area;

/// <summary>
/// 桌面区域类
/// 无缩放的桌面屏幕大小
/// 主要用于点击操作
/// </summary>
public class DesktopRegion : Region
{
    private readonly IMouseSimulator mouse;

    public DesktopRegion(int w, int h, IMouseSimulator? iMouse = null) : base(0, 0, w, h)
    {
        mouse = iMouse ?? Simulation.SendInput.Mouse;
    }

    public DesktopRegion() : base(0, 0, PrimaryScreen.WorkingArea.Width, PrimaryScreen.WorkingArea.Height)
    {
        mouse = Simulation.SendInput.Mouse;
    }

    public DesktopRegion(IMouseSimulator mouse) : base(0, 0, PrimaryScreen.WorkingArea.Width, PrimaryScreen.WorkingArea.Height)
    {
        this.mouse = mouse;
    }

    public void DesktopRegionClick(int x, int y, int w, int h)
    {
        if (mouse == null)
        {
            throw new System.NullReferenceException();
        }

        // 网页云原神模式：把捕获区域坐标换算为逻辑坐标，经由桥接下发点击
        if (RouteWebClick(x + (double)w / 2, y + (double)h / 2))
        {
            return;
        }

        mouse.MoveMouseTo((x + (w * 1d / 2)) * 65535 / Width,
            (y + (h * 1d / 2)) * 65535 / Height).LeftButtonDown().Sleep(50).LeftButtonUp().Sleep(50);
    }

    public void DesktopRegionMove(int x, int y, int w, int h)
    {
        if (mouse == null)
        {
            throw new System.NullReferenceException();
        }

        if (RouteWebMove(x + (double)w / 2, y + (double)h / 2))
        {
            return;
        }

        mouse.MoveMouseTo((x + (w * 1d / 2)) * 65535 / Width,
            (y + (h * 1d / 2)) * 65535 / Height);
    }

    /// <summary>
    /// 静态方法,每次都会重新计算屏幕大小
    /// </summary>
    public static void DesktopRegionClick(double cx, double cy)
    {
        // 网页云原神模式：cx/cy 已由调用方按当前会话逻辑分辨率给出。
        if (RouteWebClick(cx, cy))
        {
            return;
        }

        Simulation.SendInput.Mouse.MoveMouseTo(cx * 65535 * 1d / PrimaryScreen.WorkingArea.Width,
            cy * 65535 * 1d / PrimaryScreen.WorkingArea.Height).LeftButtonDown().Sleep(50).LeftButtonUp().Sleep(50);
    }

    public static void DesktopRegionMove(double cx, double cy)
    {
        if (RouteWebMove(cx, cy))
        {
            return;
        }

        Simulation.SendInput.Mouse.MoveMouseTo(cx * 65535 * 1d / PrimaryScreen.WorkingArea.Width,
            cy * 65535 * 1d / PrimaryScreen.WorkingArea.Height);
    }

    public static void DesktopRegionMoveBy(double dx, double dy)
    {
        var input = TaskContext.Instance().Input;
        if (TaskContext.Instance().IsWebCloud && input != null)
        {
            WaitForWebInput(input.MouseMoveRelativeAsync(dx, dy), "相对移动鼠标");
            return;
        }

        Simulation.SendInput.Mouse.MoveMouseBy((int)dx, (int)dy);
    }

    /// <summary>
    /// 将捕获区域坐标（相对游戏区域）按逻辑比例换算为 BetterGI 逻辑坐标，并经由桥接下发点击。
    /// 返回 true 表示已路由（无需继续本地输入）。
    /// </summary>
    private static bool RouteWebClick(double captureX, double captureY)
    {
        var input = TaskContext.Instance().Input;
        if (!TaskContext.Instance().IsWebCloud || input == null)
        {
            return false;
        }

        // 网页帧已由服务端缩放到本次会话的逻辑分辨率，捕获坐标就是桥接逻辑坐标。
        WaitForWebInput(input.MouseClickAsync(captureX, captureY), "点击鼠标", 100);
        return true;
    }

    private static bool RouteWebMove(double captureX, double captureY)
    {
        var input = TaskContext.Instance().Input;
        if (!TaskContext.Instance().IsWebCloud || input == null)
        {
            return false;
        }

        WaitForWebInput(input.MouseMoveAbsoluteAsync(captureX, captureY), "移动鼠标");
        return true;
    }

    private static void WaitForWebInput(Task sendTask, string operation, int postDelayMs = 0)
    {
        try
        {
            if (!sendTask.Wait(TimeSpan.FromSeconds(2)))
            {
                TaskControl.Logger.LogWarning("网页输入{Operation}发送超时", operation);
            }
        }
        catch (Exception e)
        {
            TaskControl.Logger.LogWarning(e, "网页输入{Operation}发送失败", operation);
        }

        if (postDelayMs > 0)
        {
            Thread.Sleep(postDelayMs);
        }
    }

    public GameCaptureRegion Derive(Mat captureMat, int x, int y)
    {
        return new GameCaptureRegion(captureMat, x, y, this, new TranslationConverter(x, y));
    }
}
