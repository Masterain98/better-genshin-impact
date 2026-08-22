using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Simulator;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.GameTask.WebCloudGenshin;
using BetterGenshinImpact.Genshin.Settings;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BetterGenshinImpact.Core.Script.Group;

namespace BetterGenshinImpact.GameTask
{
    /// <summary>
    /// 任务上下文
    /// </summary>
    public class TaskContext
    {
        private static TaskContext? _uniqueInstance;
        private static object? InstanceLocker;
        public ScriptGroupProject? CurrentScriptProject { get; set; }

#pragma warning disable CS8618 // 在退出构造函数时，不可为 null 的字段必须包含非 null 值。请考虑声明为可以为 null。

        private TaskContext()
        {
        }

#pragma warning restore CS8618 // 在退出构造函数时，不可为 null 的字段必须包含非 null 值。请考虑声明为可以为 null。

        public static TaskContext Instance()
        {
            return LazyInitializer.EnsureInitialized(ref _uniqueInstance, ref InstanceLocker, () => new TaskContext());
        }

        public void Init(IntPtr hWnd)
        {
            // TaskContext 是进程级单例，必须先清理网页会话状态，再创建依赖当前模式的输入实现。
            TargetType = GameTargetType.LocalGenshin;
            Input = null;
            GameHandle = hWnd;
            PostMessageSimulator = Simulation.PostMessage(GameHandle);
            SystemInfo = new SystemInfo(hWnd);
            DpiScale = DpiHelper.ScaleY;
            //MaskWindowHandle = new WindowInteropHelper(MaskWindow.Instance()).Handle;
            IsInitialized = true;
        }

        /// <summary>
        /// 网页云原神模式初始化：没有真实窗口句柄 / 进程，
        /// 使用标准逻辑分辨率，并准备 CDP 输入后端。
        /// </summary>
        public void InitForWeb()
        {
            GameHandle = IntPtr.Zero;
            PostMessageSimulator = new ChromeCdpPostMessageSimulator(IntPtr.Zero);
            var cfg = Config.BrowserBridgeConfig;
            SystemInfo = new SystemInfo(cfg.LogicalWidth, cfg.LogicalHeight, "WebCloudGenshin");
            DpiScale = DpiHelper.ScaleY;
            TargetType = GameTargetType.WebCloudGenshin;
            Input = new ChromeCdpInputBackend();
            ChromeCdpInputSimulator.Instance.Reset();
            IsInitialized = true;
        }

        public bool IsInitialized { get; set; }

        public IntPtr GameHandle { get; set; }

        public PostMessageSimulator PostMessageSimulator { get; private set; }

        //public IntPtr MaskWindowHandle { get; set; }

        public float DpiScale { get; set; }

        public ISystemInfo SystemInfo { get; set; }

        /// <summary>
        /// 当前运行目标类型（本地原神 / PC 云原神 / 网页云原神）。
        /// </summary>
        public GameTargetType TargetType { get; set; } = GameTargetType.LocalGenshin;

        /// <summary>
        /// 是否为网页云原神后端（决定捕获 / 输入 / 前台检查等行为差异）。
        /// </summary>
        public bool IsWebCloud => TargetType == GameTargetType.WebCloudGenshin;

        /// <summary>
        /// 网页云原神输入后端（仅 WebCloud 模式非空）。
        /// </summary>
        public ChromeCdpInputBackend? Input { get; set; }

        public AllConfig Config
        {
            get
            {
                if (ConfigService.Config == null)
                {
                    throw new Exception("Config未初始化");
                }

                return ConfigService.Config;
            }
        }

        // public SettingsContainer? GameSettings { get; set; }

        /// <summary>
        /// 关联启动原神的时间
        /// 注意 IsInitialized = false 时，这个值就会被设置
        /// </summary>
        public DateTime LinkedStartGenshinTime { get; set; } = DateTime.MinValue;

        public List<string> GetGenshinGameProcessNameList()
        {
            if (IsInitialized)
            {
                return [SystemInfo.GameProcessName];
            }
            else
            {
                List<string> list = ["YuanShen", "GenshinImpact", "Genshin Impact Cloud Game", "Genshin Impact Cloud"];
                try
                {
                    var installPath = Config.GenshinStartConfig.InstallPath;
                    if (!string.IsNullOrEmpty(installPath))
                    {
                        var customName = Path.GetFileNameWithoutExtension(installPath);
                        if (!string.IsNullOrEmpty(customName) && !list.Contains(customName))
                        {
                            // list.Insert(0, customName); // 将用户自定义的进程名放在列表前面，优先匹配
                            list.Add(customName);
                        }
                    }
                }
                catch
                {
                    /* ignore */
                }

                return list;
            }
        }
    }
}
