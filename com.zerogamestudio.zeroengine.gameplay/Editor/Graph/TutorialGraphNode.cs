using System.Linq;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.Tutorial.Editor
{
    // A sequence is linear. Each node has at most one input and one output.
    internal class TutorialGraphNode : Node
    {
        internal Port Input { get; }
        internal Port Output { get; }

        protected TutorialGraphNode(string label, Color header, Direction? endpoint = null)
        {
            title = label;
            titleContainer.style.backgroundColor = header;
            mainContainer.style.minWidth = 185;
            mainContainer.style.maxWidth = 226;
            capabilities &= ~(Capabilities.Deletable | Capabilities.Copiable);
            if (endpoint.HasValue) capabilities &= ~Capabilities.Movable;
            if (endpoint != Direction.Output) Input = AddPort(Direction.Input, inputContainer);
            if (endpoint != Direction.Input) Output = AddPort(Direction.Output, outputContainer);
            RefreshExpandedState();
            RefreshPorts();
        }

        internal static TutorialGraphNode Start() => new("开始", new Color(.16f, .41f, .25f), Direction.Output);
        internal static TutorialGraphNode End() => new("结束", new Color(.53f, .25f, .21f), Direction.Input);

        private Port AddPort(Direction direction, VisualElement container)
        {
            var port = InstantiatePort(Orientation.Horizontal, direction, Port.Capacity.Single, typeof(bool));
            port.portName = string.Empty;
            port.portColor = Color.white;
            port.SetEnabled(false);
            container.Add(port);
            return port;
        }
    }

    internal sealed class TutorialStepNode : TutorialGraphNode
    {
        public int StepIndex { get; }

        private void AddContentField(string label, string value, bool multiline = false)
        {
            var row = new VisualElement();
            row.AddToClassList("tutorial-field");
            if (multiline) row.AddToClassList("tutorial-block");
            row.Add(new Label(label) { name = "key" });
            if (string.IsNullOrEmpty(value)) value = "—";
            if (multiline)
            {
                var lines = value.Split('\n');
                if (lines.Length > 2) value = string.Join("\n", lines, 0, 2) + "...";
            }
            row.Add(new Label(value) { name = "value" });
            extensionContainer.Add(row);
        }

        public TutorialStepNode(TutorialStep step, int index)
            : base($"{index + 1:00}    {Title(step)}", ColorFor(step))
        {
            StepIndex = index;
            extensionContainer.Add(new Label("当前步骤") { name = "tutorial-marker" });
            if (step is GuidedActionStep action && action.Action)
            {
                AddContentField("完成", action.Action.EventKey);
                if (!string.IsNullOrEmpty(action.ExpectedValue))
                    AddContentField("限定", action.Action.Options?.Find(o => o?.Value == action.ExpectedValue)?.Label ?? action.ExpectedValue);
                else if (action.Action.Options?.Count > 0) AddContentField("限定", "任意");
                if (!string.IsNullOrEmpty(action.Action.RetryEvent)) AddContentField("退回", action.Action.RetryEvent);
                var hints = action.Action.Hints;
                if (hints != null) AddContentField("依次聚焦", string.Join(" → ", hints.Select(h => h?.TargetId)), multiline: true);
            }
            else if (step is FocusStep focus && focus.Focus?.Targets != null)
                AddContentField("目标", string.Join(", ", focus.Focus.Targets.Select(t => t?.Id)), multiline: true);
            else if (step is WaitEventStep wait) AddContentField("等待", wait.EventKey);
            else if (step is PresentationStep media) AddContentField("媒体", media.MediaId);
            else if (step is DelayStep delay) AddContentField("等待", $"{delay.Duration:g} s");
            else if (step != null) AddContentField(step.StepType, step.GetDisplayText(), multiline: true);
            if (step == null || !step.Validate(out _)) AddContentField("配置", "待补全");
            RefreshExpandedState();
        }

        internal static string Title(TutorialStep step) =>
            step == null ? "缺失步骤" : !string.IsNullOrWhiteSpace(step.Description) ? step.Description :
            step is GuidedActionStep action && action.Action ? action.Action.DisplayName : step.StepType;

        private static Color ColorFor(TutorialStep step) => step switch
        {
            GuidedActionStep _ => new Color(.12f, .42f, .38f),
            FocusStep _ => new Color(.57f, .34f, .09f),
            WaitEventStep _ => new Color(.39f, .27f, .58f),
            _ => new Color(.22f, .34f, .5f)
        };
    }
}
