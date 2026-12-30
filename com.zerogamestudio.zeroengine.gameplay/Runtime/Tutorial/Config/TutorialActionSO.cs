using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Tutorial.Guidance;

namespace ZeroEngine.Tutorial
{
    /// <summary>Reusable project vocabulary. A designer selects an action, not a scene hierarchy or a button index.</summary>
    [CreateAssetMenu(fileName = "TutorialAction", menuName = "ZeroEngine/Narrative/Tutorials/Tutorial Action")]
    public sealed class TutorialActionSO : ScriptableObject
    {
        [Tooltip("节点菜单中显示的操作名")]
        public string DisplayName;
        [Tooltip("由实际操作结果发出的信号。提示和点击本身不会完成步骤。")]
        public string EventKey;
        [Tooltip("可选。收到后回到前一步，不记本步完成。")]
        public string RetryEvent;
        [Tooltip("按顺序选择第一个当前可用的目标。全部不可用时隐藏提示，继续等操作结果。")]
        public List<Hint> Hints = new();
        [Tooltip("可选。为节点提供可读名称和结果值，未指定时可手填任意 ID。")]
        public List<Option> Options = new();

        [Serializable]
        public sealed class Option
        {
            public string Label;
            public string Value;
        }

        [Serializable]
        public sealed class Hint
        {
            public string TargetId;
            [Tooltip("提示文字或由项目翻译的文本键")]
            public string Prompt;
        }

        public bool Validate(out string error)
        {
            if (string.IsNullOrWhiteSpace(EventKey)) { error = "An action needs a result event."; return false; }
            if (RetryEvent == EventKey) { error = "The retry and result events must differ."; return false; }
            if (Hints == null || Hints.Count == 0) { error = "An action needs at least one cue."; return false; }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var hint in Hints)
                if (hint == null || string.IsNullOrWhiteSpace(hint.TargetId) || !ids.Add(hint.TargetId) ||
                    string.IsNullOrWhiteSpace(hint.Prompt))
                {
                    error = "Each cue needs a unique target ID and a prompt.";
                    return false;
                }
            ids.Clear();
            if (Options != null)
                foreach (var option in Options)
                    if (option == null || string.IsNullOrWhiteSpace(option.Label) ||
                        string.IsNullOrWhiteSpace(option.Value) || !ids.Add(option.Value))
                    {
                        error = "Action options require a label and a unique non-empty value.";
                        return false;
                    }
            error = null;
            return true;
        }
    }

    /// <summary>Optional live targets (pooled controls, changing selection), prompt translation and device labels.</summary>
    public sealed class TutorialActionBindings
    {
        public Func<string, string, GameObject> ResolveTarget;
        public Func<string, string> ResolveText;
        public Func<string, string> ControlHint;
        public TutorialFocusStyle Style = new();
        public Vector2 CardSize = new(410, 140);
        public string VisibleTargetId { get; internal set; }
        internal int Revision { get; private set; }
        public void Refresh() => Revision++;
    }
}
