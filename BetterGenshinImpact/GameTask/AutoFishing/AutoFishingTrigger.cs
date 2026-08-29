using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Simulator;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Model.Area;
using CsTrees;
using CsTrees.Blackboard;
using CsTrees.Composites;
using CsTrees.FluentBuilder;
using Fischless.WindowsInput;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Threading.Tasks;
using Point = OpenCvSharp.Point;

namespace BetterGenshinImpact.GameTask.AutoFishing
{
    public class AutoFishingTrigger : ITaskTrigger
    {
        private readonly ILogger<AutoFishingTrigger> _logger = App.GetLogger<AutoFishingTrigger>();
        private readonly IInputSimulator input = Simulation.SendInput;

        public string Name => "自动钓鱼";
        public bool IsEnabled { get; set; }
        public int Priority => 15;

        /// <summary>
        /// 钓鱼是要独占模式的
        /// 在钓鱼的时候，不应该有其他任务在执行
        /// 在触发器发现正在钓鱼的时候，启用独占模式
        /// </summary>
        public bool IsExclusive { get; set; }

        private CsTrees.Blackboard.Blackboard blackboard;

        /// <summary>
        /// 辣条（误）
        /// </summary>
        private Behaviour BehaviourTreeLaTiao { get; set; }

        public AutoFishingTrigger()
        {
            AutoFishingTaskParam autoFishingTaskParam =
                AutoFishingTaskParam.BuildFromConfig(TaskContext.Instance().Config.AutoFishingConfig);
            IOcrService ocrService = OcrFactory.Paddle;

            this.blackboard = new CsTrees.Blackboard.Blackboard();

            BehaviourTreeLaTiao = TreeBuilder.Create()
                .WithBlackboard(blackboard)
                    .Sequence("出现退出钓鱼按钮就开始钓鱼")
                        .TakeScreenshot("截图", _logger)
                        .Parallel("root", policy: new ParallelPolicy.SuccessOnOne())
                            .CheckFishingUserInterfaceBehaviour("检查是否在钓鱼界面", this)
                            .FailureIsSuccess("拉条循环")
                                .SequenceWithMemory("拉条")
                                    .FishBite("自动提竿", _logger, input, ocrService, cultureInfo: autoFishingTaskParam.GameCultureInfo, stringLocalizer: autoFishingTaskParam.StringLocalizer)
                                    .GetFishBoxArea("等待拉条出现", _logger, false)
                                    .Fishing("钓鱼拉条", _logger, false, input)
                                .End()
                            .End()
                        .End()
                    .End()
                .End()
                .Build();
        }

        public void Init()
        {
            IsEnabled = TaskContext.Instance().Config.AutoFishingConfig.Enabled;
            IsExclusive = false;
        }

        private DateTime _prevExecute = DateTime.MinValue;

        public void OnCapture(CaptureContent content)
        {
            if ((DateTime.Now - _prevExecute).TotalMilliseconds <= 67)
            {
                return;
            }

            _prevExecute = DateTime.Now;

            if (!IsExclusive)
            {
                CheckFishingUserInterface(content.CaptureRectArea, this);
            }
            else
            {
                BehaviourTreeLaTiao.TickOnce();
            }
        }

        /// <summary>
        /// 钓鱼有3种场景
        /// 1. 未抛竿 BaitButtonRo存在 &amp;&amp; WaitBiteButtonRo不存在
        /// 2. 抛竿后未拉条 WaitBiteButtonRo存在 &amp;&amp; BaitButtonRo不存在
        /// 3. 上钩拉条
        ///
        /// 新AI钓鱼
        /// 前提：必须要正面面对鱼塘，没有识别到鱼的时候不会自动抛竿
        /// 1. 观察周围环境，判断鱼塘位置，视角对上鱼塘位置中心
        /// 2. 根据第一步的观察结果，提前选择鱼饵
        /// </summary>
        [Obsolete]
        private (int, int) MoveMouseToFish(Rect rect1, Rect rect2)
        {
            int minDistance;

            Point c1, c2;
            c1.X = rect1.X + (rect1.Width / 2);
            c1.Y = rect1.Y + (rect1.Height / 2);
            c2.X = rect2.X + (rect2.Width / 2);
            c2.Y = rect2.Y + (rect2.Height / 2);

            var dx = Math.Abs(c2.X - c1.X);
            var dy = Math.Abs(c2.Y - c1.Y);

            if (dx < (rect1.Width + rect2.Width) / 2 && dy >= (rect1.Height + rect2.Height) / 2)
            {
                minDistance = dy - ((rect1.Height + rect2.Height) / 2);
                var moveY = minDistance >= 100 ? 50 : 5;

                if (c1.Y > c2.Y)
                {
                    moveY = -moveY;
                }

                Simulation.SendInput.Mouse.MoveMouseBy(0, moveY);
                return (0, minDistance);
            }
            else if (dx >= (rect1.Width + rect2.Width) / 2 && dy < (rect1.Height + rect2.Height) / 2)
            {
                minDistance = dx - ((rect1.Width + rect2.Width) / 2);
                var moveX = minDistance >= 100 ? 50 : 10;

                if (c1.X > c2.X)
                {
                    moveX = -moveX;
                }

                Simulation.SendInput.Mouse.MoveMouseBy(moveX, 0);
                return (minDistance, 0);
            }
            else if (dx >= (rect1.Width + rect2.Width) / 2 && dy >= (rect1.Height + rect2.Height) / 2)
            {
                var dpX = dx - ((rect1.Width + rect2.Width) / 2);
                var dpY = dy - ((rect1.Height + rect2.Height) / 2);
                var moveX = dpX >= 100 ? 50 : 10;
                var moveY = dpY >= 100 ? 50 : 5;

                if (c1.Y > c2.Y)
                {
                    moveY = -moveY;
                }

                if (c1.X > c2.X)
                {
                    moveX = -moveX;
                }

                Simulation.SendInput.Mouse.MoveMouseBy(moveX, moveY);
                return (dpX, dpY);
            }
            else
            {
                minDistance = -1;
                return (0, 0);
            }
        }

        public void Sleep(int millisecondsTimeout)
        {
            TaskControl.Sleep(millisecondsTimeout);
        }

        /// <summary>
        /// 检查是否在钓鱼界面
        /// 方法是找右下角的退出钓鱼按钮
        /// 进入钓鱼界面时该触发器进入独占模式
        /// </summary>
        internal static Status CheckFishingUserInterface(ImageRegion imageRegion, AutoFishingTrigger autoFishingTrigger)
        {
            var prevIsExclusive = autoFishingTrigger.IsExclusive;
            autoFishingTrigger.IsExclusive = !imageRegion.Find(RecognitionAssets.Get("AutoFishing", "ExitFishingButton", imageRegion)).IsEmpty();
            if (autoFishingTrigger.IsExclusive)
            {
                if (autoFishingTrigger.IsEnabled && !prevIsExclusive)
                {
                    autoFishingTrigger._logger.LogInformation("→ {Text}", "半自动钓鱼，启动！");
                }

                return Status.Running;
            }

            if (prevIsExclusive)
            {
                autoFishingTrigger._logger.LogInformation("← {Text}", "退出钓鱼界面");
            }

            return Status.Failure;
        }
    }

    public partial class CheckFishingUserInterfaceBehaviour : Behaviour, IScreenshotBehaviour
    {
        private readonly AutoFishingTrigger _autoFishingTrigger;

        [BlackboardKey(Access = Access.Read)]
        public BehaviourKeyAccess<ImageRegion> Screenshot { get; private set; } = null!;

        public CheckFishingUserInterfaceBehaviour(string name, AutoFishingTrigger autoFishingTrigger) : base(name)
        {
            _autoFishingTrigger = autoFishingTrigger;
        }

        protected async override Task<Status> Update()
        {
            return AutoFishingTrigger.CheckFishingUserInterface(Screenshot.Get(), _autoFishingTrigger);
        }
    }
}
