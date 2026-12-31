using System;
using System.Linq;
using UnityEngine.UIElements;

namespace ZeroEngine.Tutorial.Editor
{
    internal sealed class TutorialGraphRunPanel : VisualElement
    {
        private readonly TutorialGraphSession run;
        private readonly TutorialGraphView graph;
        private readonly Label clock = Text("run-clock"), target = Text("run-target"), history = Text("run-history");
        private readonly Label problem = Text("run-problem");
        private int revision = -1;

        internal TutorialGraphRunPanel(TutorialGraphSession session, TutorialGraphView view)
        {
            run = session;
            graph = view;
            AddToClassList("tutorial-run");
            Refresh();
        }

        internal void Refresh()
        {
            run.Refresh();
            if (revision != run.Revision)
            {
                revision = run.Revision;
                Clear();
                graph.Highlight(run.Index);
                Build();
            }
            history.text = run.History;
            if (run.Step == null) return;
            problem.text = run.Problem;
            problem.style.display = string.IsNullOrEmpty(run.Problem) ? DisplayStyle.None : DisplayStyle.Flex;
            clock.text = $"{(run.Live ? "本步用时" : "模拟用时")}  {run.Elapsed:0.0} 秒" +
                         (run.Timeout > 0 ? $"  /  {run.Timeout:g} 秒超时" : "");
            if (run.Live && run.Step is GuidedActionStep)
                target.text = string.IsNullOrEmpty(run.Target)
                    ? "暂时没有可用目标，仍在等待结果。"
                    : "当前目标  " + run.Target;
        }

        private void Build()
        {
            var step = run.Step;
            if (step == null)
                Add(new HelpBox(run.Status, run.Failed ? HelpBoxMessageType.Error : HelpBoxMessageType.Info));
            else
            {
                Heading($"{run.Index + 1:00} / {run.Sequence.StepCount:00}    {TutorialStepNode.Title(step)}");
                Add(clock);
                var (key, value, retry) = run.Signal;
                if (!string.IsNullOrEmpty(key))
                {
                    Add(Text("run-event", "等待事件  " + key));
                    Add(Text("run-required", "限定结果  " + (string.IsNullOrEmpty(value) ? "任意" : run.ValueLabel(value))));
                    if (!string.IsNullOrEmpty(retry)) Add(Text("run-retry-event", "退回事件  " + retry));
                }
                if (step is GuidedActionStep action && action.Action)
                {
                    if (run.Live) Add(target);
                    else Add(Text("run-hints", "候选目标  " + string.Join(" → ", action.Action.Hints.Select(h => h.TargetId))));
                }
                else Add(Text("run-wait", Describe(step)));
                Add(problem);
                if (!run.Live) AddControls(step, key, value);
            }

            var row = Row();
            if (step != null) row.Add(Control("run-locate", "定位当前", graph.Locate));
            if (!run.Live)
            {
                if (step != null) row.Add(Control("run-retry", "重试本步", run.Retry));
                row.Add(Control("run-restart", "从头开始", run.Restart));
            }
            Heading("最近记录 · 新到旧");
            Add(history);
        }

        private static string Describe(TutorialStep step) => step switch
        {
            FocusStep f when f.Focus != null => $"聚焦  {f.Focus.Interaction}  ·  " +
                string.Join("、", f.Focus.Targets.Select(t => t.Id)),
            DelayStep d => $"等待 {d.Duration:g} 秒",
            WaitInputStep i => "等待按键  " + string.Join(i.RequireAll ? " + " : " 或 ", i.RequiredKeys),
            MoveToStep m => "等待到达  " + (string.IsNullOrEmpty(m.TargetObjectPath) ? m.TargetPosition.ToString() : m.TargetObjectPath),
            WaitInteractionStep i => $"等待交互  {i.InteractableId} · {i.InteractionRequirement}",
            WaitQuestStep q => $"等待任务  {q.Quest.QuestId} · {q.Quest.RequiredState}",
            PresentationStep p => "等待演出结束  " + p.MediaId,
            DialogueStep d => d.WaitForConfirm ? "等待对话确认  " + d.ConfirmKey : "等待对话结束",
            HighlightStep h => "等待高亮目标  " + h.TargetPath,
            CallbackStep c => "回调  " + c.CallbackId,
            CompositeStep c => $"组合步骤  {c.Mode} · {c.SubSteps.Count} 个子步骤",
            _ => step.GetDisplayText()
        };

        private void AddControls(TutorialStep step, string key, string value)
        {
            if (!string.IsNullOrEmpty(key))
            {
                Heading("模拟操作");
                var input = new TextField("发送事件") { name = "run-key", value = key };
                Add(input);
                var options = (step as GuidedActionStep)?.Action?.Options;
                Func<string> result;
                if (options?.Count > 0)
                {
                    int selected = Math.Max(0, options.FindIndex(o => o.Value == value));
                    var choices = options.Select(o => run.ValueLabel(o.Value)).ToList();
                    var menu = new DropdownField("发送结果", choices, selected) { name = "run-choice" };
                    Add(menu);
                    result = () => options[menu.index].Value;
                }
                else
                {
                    var field = new TextField("发送结果") { name = "run-value", value = value ?? "" };
                    Add(field);
                    result = () => field.value;
                }
                var row = Row();
                var submit = Control("run-send", "模拟提交", () => run.Send(input.value, result()));
                submit.AddToClassList("run-primary");
                row.Add(submit);
                input.RegisterValueChangedCallback(evt => submit.SetEnabled(!string.IsNullOrWhiteSpace(evt.newValue)));
                if (step is GuidedActionStep)
                    row.Add(Control("run-cancel", "模拟取消", run.CancelAction));
            }
            else if (step is not DelayStep)
            {
                Add(Text("run-external", "此处只模拟外部步骤返回，不调用项目逻辑。"));
                Row().Add(Control("run-result", "模拟外部完成", run.SimulateExternalResult));
            }
            float duration = step is DelayStep delay ? delay.Duration : run.Timeout;
            if (step.SupportsAutomaticCompletion && step.AutoCompleteDelay > 0 &&
                (duration <= 0 || step.AutoCompleteDelay < duration)) duration = step.AutoCompleteDelay;
            if (duration > 0)
            {
                var time = Row();
                time.Add(Control("run-second", "推进 1 秒", () => run.AdvanceTime(1)));
                time.Add(Control("run-forward", duration == run.Timeout ? "快进至超时" : "快进至结束",
                    () => run.AdvanceTime(duration - run.Elapsed)));
            }
        }

        private static Label Text(string id, string text = "") =>
            new(text) { name = id, enableRichText = false, selection = { isSelectable = true } };

        private void Heading(string text)
        {
            var heading = Text("run-heading", text);
            heading.AddToClassList("run-heading");
            Add(heading);
        }

        private VisualElement Row()
        {
            var row = new VisualElement();
            row.AddToClassList("run-row");
            Add(row);
            return row;
        }

        private Button Control(string id, string text, Action action) => new(() =>
        {
            action();
            Refresh();
        }) { name = id, text = text };
    }
}
