using BetterGenshinImpact.GameTask;
using Fischless.WindowsInput;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

/// <summary>
/// 网页云原神输入模拟器。
/// 实现 Fischless.WindowsInput.IInputSimulator，使 BetterGI 中通过
/// <see cref="BetterGenshinImpact.Core.Simulator.Simulation.SendInput"/> 发出的全部键鼠输入
/// 在网页云原神模式下自动改走 <see cref="ChromeCdpInputBackend"/>（经桥接下发到 Chrome 扩展），
/// 而无需逐个修改各任务脚本。
///
/// 坐标约定：BetterGI 内部鼠标坐标为 0..65535 归一化空间（与 Windows SendInput 绝对坐标一致），
/// 此处换算为本次会话配置的逻辑空间后下发，由扩展端按视口换算为 CDP 坐标。
/// </summary>
public sealed class ChromeCdpInputSimulator : IInputSimulator
{
    public static readonly ChromeCdpInputSimulator Instance = new();

    private readonly ChromeCdpKeyboardSimulator _keyboard;
    private readonly ChromeCdpMouseSimulator _mouse;

    private ChromeCdpInputSimulator()
    {
        _keyboard = new ChromeCdpKeyboardSimulator(this);
        _mouse = new ChromeCdpMouseSimulator(this);
    }

    public IKeyboardSimulator Keyboard => _keyboard;

    public IMouseSimulator Mouse => _mouse;

    public IInputDeviceStateAdaptor InputDeviceState => new WindowsInputDeviceStateAdaptor();

    public void Reset() => _mouse.Reset();
}

internal sealed class ChromeCdpKeyboardSimulator : IKeyboardSimulator
{
    private readonly ChromeCdpInputSimulator _sim;
    private readonly ILogger<ChromeCdpKeyboardSimulator> _logger = App.GetLogger<ChromeCdpKeyboardSimulator>();

    public ChromeCdpKeyboardSimulator(ChromeCdpInputSimulator sim) => _sim = sim;

    public IMouseSimulator Mouse => _sim.Mouse;

    public IKeyboardSimulator KeyDown(User32.VK keyCode)
    {
        SendKey(keyCode, "down");
        return this;
    }

    public IKeyboardSimulator KeyDown(bool? isExtendedKey, User32.VK keyCode)
    {
        SendKey(keyCode, "down");
        return this;
    }

    public IKeyboardSimulator KeyUp(User32.VK keyCode)
    {
        SendKey(keyCode, "up");
        return this;
    }

    public IKeyboardSimulator KeyUp(bool? isExtendedKey, User32.VK keyCode)
    {
        SendKey(keyCode, "up");
        return this;
    }

    public IKeyboardSimulator KeyPress(User32.VK keyCode)
    {
        SendKey(keyCode, "down");
        SendKey(keyCode, "up");
        return this;
    }

    public IKeyboardSimulator KeyPress(bool? isExtendedKey, User32.VK keyCode)
    {
        SendKey(keyCode, "down");
        SendKey(keyCode, "up");
        return this;
    }

    public IKeyboardSimulator KeyPress(params User32.VK[] keyCodes)
    {
        foreach (var k in keyCodes)
        {
            SendKey(k, "down");
            SendKey(k, "up");
        }

        return this;
    }

    public IKeyboardSimulator KeyPress(bool? isExtendedKey, params User32.VK[] keyCodes)
    {
        foreach (var k in keyCodes)
        {
            SendKey(k, "down");
            SendKey(k, "up");
        }

        return this;
    }

    public IKeyboardSimulator ModifiedKeyStroke(IEnumerable<User32.VK> modifierKeyCodes, IEnumerable<User32.VK> keyCodes)
    {
        foreach (var m in modifierKeyCodes) SendKey(m, "down");
        foreach (var k in keyCodes) SendKey(k, "down");
        foreach (var k in keyCodes) SendKey(k, "up");
        foreach (var m in modifierKeyCodes) SendKey(m, "up");
        return this;
    }

    public IKeyboardSimulator ModifiedKeyStroke(IEnumerable<User32.VK> modifierKeyCodes, User32.VK keyCode)
    {
        return ModifiedKeyStroke(modifierKeyCodes, new[] { keyCode });
    }

    public IKeyboardSimulator ModifiedKeyStroke(User32.VK modifierKey, IEnumerable<User32.VK> keyCodes)
    {
        return ModifiedKeyStroke(new[] { modifierKey }, keyCodes);
    }

    public IKeyboardSimulator ModifiedKeyStroke(User32.VK modifierKeyCode, User32.VK keyCode)
    {
        return ModifiedKeyStroke(new[] { modifierKeyCode }, new[] { keyCode });
    }

    public IKeyboardSimulator TextEntry(string text)
    {
        if (string.IsNullOrEmpty(text)) return this;
        foreach (var c in text)
        {
            var code = VkCodeMapping.CharToCode(c);
            if (code == null)
            {
                _logger.LogWarning("网页云原神输入：暂不支持字符 '{Char}'，已跳过", c);
                continue;
            }

            // 字母大小写需要 Shift；这里做尽力而为映射（大写附加 Shift 修正）
            if (char.IsUpper(c))
            {
                SendKey(User32.VK.VK_SHIFT, "down");
                SendKeyRaw(code, "down");
                SendKeyRaw(code, "up");
                SendKey(User32.VK.VK_SHIFT, "up");
            }
            else
            {
                SendKeyRaw(code, "down");
                SendKeyRaw(code, "up");
            }
        }

        return this;
    }

    public IKeyboardSimulator TextEntry(char character)
    {
        return TextEntry(character.ToString());
    }

    public IKeyboardSimulator Sleep(int millsecondsTimeout)
    {
        Thread.Sleep(millsecondsTimeout);
        return this;
    }

    public IKeyboardSimulator Sleep(TimeSpan timeout)
    {
        Thread.Sleep(timeout);
        return this;
    }

    private void SendKey(User32.VK keyCode, string action)
    {
        var code = VkCodeMapping.VkToPhysicalCode(keyCode);
        SendKeyRaw(code, action, (int)keyCode);
    }

    private void SendKeyRaw(string? code, string action, int virtualKey = 0)
    {
        if (string.IsNullOrEmpty(code))
        {
            _logger.LogWarning("网页云原神输入：虚拟键 {VirtualKey} 无法映射为有效 physicalCode，已跳过", virtualKey);
            return;
        }

        var input = TaskContext.Instance().Input;
        if (!TaskContext.Instance().IsWebCloud || input == null)
        {
            // 非网页模式不应走到这里（Simulation.SendInput 已按模式分流），保险起见忽略。
            return;
        }

        if (WebInputTrace.IsEnabled)
        {
            _logger.LogDebug(
                "网页云原神键盘事件下发：Action={Action}, PhysicalCode={PhysicalCode}, VirtualKey={VirtualKey}",
                action,
                code,
                virtualKey);
        }
        _ = input.KeyEventAsync(action, code, virtualKey);
    }
}

internal sealed class ChromeCdpMouseSimulator : IMouseSimulator
{
    private readonly ChromeCdpInputSimulator _sim;
    private readonly ILogger<ChromeCdpMouseSimulator> _logger = App.GetLogger<ChromeCdpMouseSimulator>();

    public ChromeCdpMouseSimulator(ChromeCdpInputSimulator sim) => _sim = sim;

    public IKeyboardSimulator Keyboard => _sim.Keyboard;

    private ChromeCdpInputBackend? Input
    {
        get
        {
            var ctx = TaskContext.Instance();
            return ctx.IsWebCloud ? ctx.Input : null;
        }
    }

    public IMouseSimulator MoveMouseBy(int pixelDeltaX, int pixelDeltaY)
    {
        if (WebInputTrace.IsEnabled)
        {
            _logger.LogDebug(
                "网页云原神鼠标相对移动下发：DeltaX={DeltaX}, DeltaY={DeltaY}",
                pixelDeltaX,
                pixelDeltaY);
        }
        Input?.MouseMoveRelativeAsync(pixelDeltaX, pixelDeltaY);
        return this;
    }

    public IMouseSimulator MoveMouseTo(double absoluteX, double absoluteY)
    {
        var gameScreenSize = TaskContext.Instance().SystemInfo.GameScreenSize;
        var x = absoluteX / 65535d * gameScreenSize.Width;
        var y = absoluteY / 65535d * gameScreenSize.Height;
        if (WebInputTrace.IsEnabled)
        {
            _logger.LogDebug("网页云原神鼠标绝对移动下发：X={X:F1}, Y={Y:F1}", x, y);
        }
        Input?.MouseMoveAbsoluteAsync(x, y);
        return this;
    }

    public void Reset()
    {
        var gameScreenSize = TaskContext.Instance().SystemInfo.GameScreenSize;
        Input?.ResetVirtualCursor(gameScreenSize.Width, gameScreenSize.Height);
    }

    public IMouseSimulator MoveMouseToPositionOnVirtualDesktop(double absoluteX, double absoluteY)
    {
        return MoveMouseTo(absoluteX, absoluteY);
    }

    public IMouseSimulator LeftButtonDown() => ButtonDown("left");
    public IMouseSimulator LeftButtonUp() => ButtonUp("left");
    public IMouseSimulator LeftButtonClick() => ButtonClick("left", 1);
    public IMouseSimulator LeftButtonDoubleClick() => ButtonClick("left", 2);

    public IMouseSimulator MiddleButtonDown() => ButtonDown("middle");
    public IMouseSimulator MiddleButtonUp() => ButtonUp("middle");
    public IMouseSimulator MiddleButtonClick() => ButtonClick("middle", 1);
    public IMouseSimulator MiddleButtonDoubleClick() => ButtonClick("middle", 2);

    public IMouseSimulator RightButtonDown() => ButtonDown("right");
    public IMouseSimulator RightButtonUp() => ButtonUp("right");
    public IMouseSimulator RightButtonClick() => ButtonClick("right", 1);
    public IMouseSimulator RightButtonDoubleClick() => ButtonClick("right", 2);

    public IMouseSimulator XButtonDown(int buttonId) => ButtonDown(buttonId == 0x0002 ? "forward" : "back");
    public IMouseSimulator XButtonUp(int buttonId) => ButtonUp(buttonId == 0x0002 ? "forward" : "back");
    public IMouseSimulator XButtonClick(int buttonId) => ButtonClick(buttonId == 0x0002 ? "forward" : "back", 1);
    public IMouseSimulator XButtonDoubleClick(int buttonId) => ButtonClick(buttonId == 0x0002 ? "forward" : "back", 2);

    public IMouseSimulator VerticalScroll(int scrollAmountInClicks)
    {
        var input = Input;
        var (x, y) = input?.GetVirtualCursor() ?? (960d, 540d);
        if (WebInputTrace.IsEnabled)
        {
            _logger.LogDebug("网页云原神鼠标垂直滚轮下发：Clicks={Clicks}, X={X:F1}, Y={Y:F1}", scrollAmountInClicks, x, y);
        }
        input?.MouseWheelAsync(0, -scrollAmountInClicks * 120);
        return this;
    }

    public IMouseSimulator HorizontalScroll(int scrollAmountInClicks)
    {
        var input = Input;
        var (x, y) = input?.GetVirtualCursor() ?? (960d, 540d);
        if (WebInputTrace.IsEnabled)
        {
            _logger.LogDebug("网页云原神鼠标水平滚轮下发：Clicks={Clicks}, X={X:F1}, Y={Y:F1}", scrollAmountInClicks, x, y);
        }
        input?.MouseWheelAsync(scrollAmountInClicks * 120, 0);
        return this;
    }

    public IMouseSimulator Sleep(int millsecondsTimeout)
    {
        Thread.Sleep(millsecondsTimeout);
        return this;
    }

    public IMouseSimulator Sleep(TimeSpan timeout)
    {
        Thread.Sleep(timeout);
        return this;
    }

    private IMouseSimulator ButtonClick(string button, int clickCount)
    {
        var input = Input;
        var (x, y) = input?.GetVirtualCursor() ?? (960d, 540d);
        if (WebInputTrace.IsEnabled)
        {
            _logger.LogDebug(
                "网页云原神鼠标点击下发：X={X:F1}, Y={Y:F1}, Button={Button}, ClickCount={ClickCount}",
                x, y, button, clickCount);
        }
        input?.MouseClickAsync(x, y, button, holdMs: 50, clickCount);
        return this;
    }

    private IMouseSimulator ButtonDown(string button)
    {
        var input = Input;
        var (x, y) = input?.GetVirtualCursor() ?? (960d, 540d);
        if (WebInputTrace.IsEnabled)
        {
            _logger.LogDebug("网页云原神鼠标按下下发：X={X:F1}, Y={Y:F1}, Button={Button}", x, y, button);
        }
        input?.MouseDownAsync(button);
        return this;
    }

    private IMouseSimulator ButtonUp(string button)
    {
        var input = Input;
        var (x, y) = input?.GetVirtualCursor() ?? (960d, 540d);
        if (WebInputTrace.IsEnabled)
        {
            _logger.LogDebug("网页云原神鼠标释放下发：X={X:F1}, Y={Y:F1}, Button={Button}", x, y, button);
        }
        input?.MouseUpAsync(button);
        return this;
    }
}

/// <summary>
/// Windows 虚拟键码（User32.VK）与 KeyboardEvent.code 的映射辅助。
/// 直接基于数值计算，避免依赖具体枚举成员命名。
/// </summary>
internal static class VkCodeMapping
{
    public static string VkToPhysicalCode(User32.VK vk)
    {
        var v = (int)vk;
        if (v is >= 0x41 and <= 0x5A) return "Key" + (char)v;          // A-Z
        if (v is >= 0x30 and <= 0x39) return "Digit" + (char)v;        // 0-9（主键盘）
        if (v is >= 0x60 and <= 0x69) return "Numpad" + (v - 0x60);    // 小键盘 0-9
        if (v is >= 0x70 and <= 0x7B) return "F" + (v - 0x70 + 1);     // F1-F12

        return v switch
        {
            0x20 => "Space",
            0x0D => "Enter",
            0x1B => "Escape",
            0x09 => "Tab",
            0x08 => "Backspace",
            0x10 => "ShiftLeft",
            0xA0 => "ShiftLeft",
            0xA1 => "ShiftRight",
            0x11 => "ControlLeft",
            0xA2 => "ControlLeft",
            0xA3 => "ControlRight",
            0x12 => "AltLeft",
            0xA4 => "AltLeft",
            0xA5 => "AltRight",
            0x25 => "ArrowLeft",
            0x26 => "ArrowUp",
            0x27 => "ArrowRight",
            0x28 => "ArrowDown",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x24 => "Home",
            0x23 => "End",
            0x2E => "Delete",
            0x2D => "Insert",
            0x14 => "CapsLock",
            0x90 => "NumLock",
            0x91 => "ScrollLock",
            0xBA => "Semicolon",
            0xBB => "Equal",
            0xBC => "Comma",
            0xBD => "Minus",
            0xBE => "Period",
            0xBF => "Slash",
            0xC0 => "Backquote",
            0xDB => "BracketLeft",
            0xDC => "Backslash",
            0xDD => "BracketRight",
            0xDE => "Quote",
            0x6A => "NumpadMultiply",
            0x6B => "NumpadAdd",
            0x6D => "NumpadSubtract",
            0x6E => "NumpadDecimal",
            0x6F => "NumpadDivide",
            _ => string.Empty,
        };
    }

    public static string? CharToCode(char c)
    {
        if (c is >= 'A' and <= 'Z') return "Key" + c;
        if (c is >= 'a' and <= 'z') return "Key" + char.ToUpperInvariant(c);
        if (c is >= '0' and <= '9') return "Digit" + c;
        return c switch
        {
            ' ' => "Space",
            '\n' or '\r' => "Enter",
            '\t' => "Tab",
            _ => null,
        };
    }
}
