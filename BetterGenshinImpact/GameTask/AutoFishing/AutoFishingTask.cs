using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.Core.Simulator;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.GetGridIcons;
using CsTrees;
using CsTrees.Composites;
using CsTrees.FluentBuilder;
using Fischless.WindowsInput;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.AutoFishing
{
    public class AutoFishingTask : ISoloTask
    {
        private readonly ILogger _logger = App.GetLogger<AutoFishingTask>();
        private readonly IInputSimulator input = Simulation.SendInput;
        public string Name => "钓鱼独立任务";

        private CancellationToken _ct;

        private readonly AutoFishingTaskParam param;

        private readonly BgiYoloPredictor _predictor =
            App.ServiceProvider.GetRequiredService<BgiOnnxFactory>().CreateYoloPredictor(BgiOnnxModel.BgiFish);

        public AutoFishingTask(AutoFishingTaskParam param)
        {
            this.param = param;
        }

        public async Task Start(CancellationToken ct)
        {
            this._ct = ct;

            IOcrService ocrService = OcrFactory.Paddle;
            using InferenceSession session = GridIconsAccuracyTestTask.LoadModel(out Dictionary<string, float[]> prototypes);

            CsTrees.Blackboard.Blackboard blackboard = new CsTrees.Blackboard.Blackboard();

            // @formatter:off
            var root = TreeBuilder.Create()
                .WithBlackboard(blackboard)
                    .Sequence("钓鱼并确保完成后退出钓鱼模式")
                        .OneShot(@"\")
                            .SetSleep("设置sleep方法", Sleep)
                        .End()
                        .TakeScreenshot("截图", _logger)
                        .Parallel("在整体超时时间内钓鱼", policy: new ParallelPolicy.SuccessOnOne())
                            .SequenceWithMemory("调整视角并钓鱼")
                                .MoveViewpointDown("调整视角至俯视", _logger, input)
                                .Parallel("找鱼20秒", policy: new ParallelPolicy.SuccessOnOne())
                                    .TurnAround("转圈圈调整视角", _logger, input, _predictor)
                                    .FindFishTimeout("找到鱼", 20, _logger)
                                .End()
                                .EnterFishingMode("进入钓鱼模式", _logger, input, session, prototypes, cultureInfo: param.GameCultureInfo, stringLocalizer: param.StringLocalizer)
                                .SuccessIsRunning(@"\")
                                    .Sequence("一直钓鱼直到没鱼")
                                        .FailureIsSuccess(@"\")
                                            .SequenceWithMemory("从找鱼开始")
                                                .MoveViewpointDown("调整视角至俯视", _logger, input)
                                                .Parallel("找鱼10秒", policy: new ParallelPolicy.SuccessOnOne())
                                                    .FailureIsSuccess("找鱼 + 初始状态确认")
                                                        .SequenceWithMemory("-")
                                                            .CheckInitalState("初始状态确认", _logger, input)
                                                            .GetFishpond("检测鱼群", _logger, _predictor)
                                                        .End()
                                                    .End()
                                                    .FindFishTimeout("确认初始状态和找到鱼", 10, _logger)
                                                .End()
                                                .ChooseBait("选择鱼饵", _logger, TaskContext.Instance().SystemInfo, input, session, prototypes)
                                                .Parallel("抛竿直到成功或出错", policy: new ParallelPolicy.SuccessOnOne())
                                                    .FailureIsSuccess("重复抛竿")
                                                        .SequenceWithMemory("-")
                                                            .MoveViewpointDown("调整视角至俯视", _logger, input)
                                                                //.Parallel("举起鱼竿并抛竿", policy: new ParallelPolicy.SuccessOnOne())
                                                                //    .PushLeaf(() => new LiftAndHold("举起鱼竿", blackboard, _logger, param.SaveScreenshotOnKeyTick, input))
                                                                .ThrowRod("抛竿", _logger, input, _predictor)
                                                        //.End()
                                                        .End()
                                                    .End()
                                                    .CheckThrowRodResult("抛竿检查")
                                                .End()
                                                .Parallel("下杆中", new ParallelPolicy.SuccessOnOne())
                                                    .CheckThrowRod("检查抛竿结果", _logger)
                                                    .FishBite("自动提竿", _logger, input, ocrService, cultureInfo: param.GameCultureInfo, stringLocalizer: param.StringLocalizer)
                                                    .FishBiteTimeout("下杆超时检查", param.ThrowRodTimeOutTimeoutSeconds, _logger, input)
                                                .End()
                                                .Parallel("拉条中", policy: new ParallelPolicy.SuccessOnOne())
                                                    .CheckRaiseHook("检查提竿结果", _logger)
                                                    .SequenceWithMemory("拉条序列")
                                                        .GetFishBoxArea("等待拉条出现", _logger, param.SaveScreenshotOnKeyTick)
                                                        .Fishing("钓鱼拉条", _logger, param.SaveScreenshotOnKeyTick, input)
                                                    .End()
                                                .End()
                                            .End()
                                        .End()
                                        .BubbleAbortCheck("冒泡-终止检查")
                                    .End()
                                .End()
                            .End()
                            .Leaf(() => new WholeProcessTimeout("检查整体超时", _logger, param.WholeProcessTimeoutSeconds))
                        .End()
                        .QuitFishingMode("退出钓鱼模式", _logger, input, param.GameCultureInfo, param.StringLocalizer)
                    .End()
                .End()
                .Build();
            // @formatter:on

            var behaviourTree = new CsTrees.BehaviourTree(root);
            if (param.SaveScreenshotOnKeyTick)
            {
                behaviourTree.AddVisitor(new ScreenshotVisitor(_logger));
            }

            _logger.LogInformation("→ {Text}", "自动钓鱼，启动！");
            _logger.LogWarning("请不要携带任何{Msg}，极有可能会误识别导致拖慢速度！", "跟宠");
            _logger.LogInformation(
                $"当前参数：{param.WholeProcessTimeoutSeconds}，{param.ThrowRodTimeOutTimeoutSeconds}，{param.FishingTimePolicy}, {param.SaveScreenshotOnKeyTick}, {param.GameCultureInfo}");
            TaskContext.Instance().Config.AutoFishingConfig.Enabled = false;
            _logger.LogInformation("全自动运行时，自动切换实时任务中的半自动钓鱼功能为关闭状态");

            async Task tickARound()
            {
                blackboard.Clear();

                var prevManualGc = DateTime.MinValue;
                while (!ct.IsCancellationRequested)
                {
                    if (!TaskContext.Instance().IsWebCloud && !SystemControl.IsGenshinImpactActiveByProcess())
                    {
                        var name = SystemControl.GetActiveByProcess();
                        _logger.LogWarning($"当前获取焦点的窗口为: {name}，不是原神，停止执行");
                        break;
                    }

                    await behaviourTree.Tick();

                    if (behaviourTree.Root.Status != Status.Running)
                    {
                        _logger.LogInformation("钓鱼结束");
                        break;
                    }

                    if ((DateTime.Now - prevManualGc).TotalSeconds > 2)
                    {
                        GC.Collect();
                        prevManualGc = DateTime.Now;
                    }
                }
            }

            using var ra = TaskControl.CaptureToRectArea(forceNew: true);
            if (ra.FindMulti(RecognitionAssets.Get("AutoFight", "P", ra)).Count != 0)
            {
                _logger.LogInformation("当前处于联机状态，不使用昼夜设置");
                await tickARound();
            }
            else if (param.FishingTimePolicy == FishingTimePolicy.DontChange)
            {
                await tickARound();
            }
            else
            {
                SetTimeTask setTimeTask = new SetTimeTask();
                foreach (int hour in param.FishingTimePolicy == FishingTimePolicy.Daytime
                             ? [7]
                             : (param.FishingTimePolicy == FishingTimePolicy.Nighttime ? [19] : new int[] { 7, 19 }))
                {
                    setTimeTask.Start(hour, 0, ct).Wait(ct);
                    await tickARound();
                }
            }

            _logger.LogInformation("→ 钓鱼任务结束");
        }

        public void Sleep(int millisecondsTimeout)
        {
            TaskControl.Sleep(millisecondsTimeout, _ct);
        }
    }
}
