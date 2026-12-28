using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>
    /// 给已有的 uGUI 预制件绑定说话人、图集、正文、可选回答和键鼠焦点。
    /// 不创建事件系统，不接管输入和叙事进度。资产、显示层级和排版仍由宿主决定。
    /// </summary>
    public sealed class ConversationPanel
    {
        public readonly ConversationPresenter State = new ConversationPresenter();
        private readonly CanvasGroup _group;
        private readonly RawImage _face;
        private readonly Text _name, _sentence;
        private readonly RectTransform[] _targets;
        private readonly Text[] _captions;
        private readonly Action<int, bool> _focus;
        private int _last = -1;
        private bool _pointerKnown;
        private Vector2 _pointer;

        public ConversationPanel(CanvasGroup group, RawImage portrait, Text name, Text sentence,
            RectTransform[] targets, Text[] captions, Action<int, bool> focus)
        {
            if (!group || !name || !sentence) throw new ArgumentException("Missing dialogue view.");
            if (targets == null || captions == null || targets.Length != captions.Length)
                throw new ArgumentException("Choice views must be paired.");
            for (int i = 0; i < targets.Length; i++)
                if (!targets[i] || !captions[i]) throw new ArgumentException("Missing choice.");
            _group = group;
            _face = portrait;
            _name = name;
            _sentence = sentence;
            _targets = targets;
            _captions = captions;
            _focus = focus;
            _group.alpha = 0f;
            _group.gameObject.SetActive(false);
        }

        public void Present(int speaker, string key, string name, string text, Texture portrait, Rect uv,
            IReadOnlyList<string> choices)
        {
            int n = choices?.Count ?? 0;
            if (n > _targets.Length) throw new ArgumentException("Too many choices.", nameof(choices));
            if (!State.Bind(speaker, key, n)) return;
            _name.text = name;
            _sentence.text = text;
            if (_face)
            {
                _face.texture = portrait;
                _face.uvRect = uv;
                _face.enabled = portrait;
            }
            _last = -1;
            _pointerKnown = false;
            for (int i = 0; i < _targets.Length; i++)
            {
                _targets[i].gameObject.SetActive(i < n);
                _captions[i].text = i < n ? choices[i] : string.Empty;
            }
            Refresh();
        }

        private void Refresh()
        {
            if (_last == State.Selected) return;
            _last = State.Selected;
            for (int i = 0; i < State.Count; i++) _focus?.Invoke(i, i == _last);
        }

        public void Close() => State.Close();

        public void Advance(float deltaTime)
        {
            State.Advance(deltaTime);
            bool visible = State.Progress > 0f;
            if (_group.gameObject.activeSelf != visible) _group.gameObject.SetActive(visible);
            if (_group.alpha != State.Alpha) _group.alpha = State.Alpha;
            Refresh();
        }

        public int Pointer(Vector2 screenPosition, bool click, Camera uiCamera = null)
        {
            if (!State.CanPick) return -1;
            if (!click && _pointerKnown && _pointer == screenPosition) return -1;
            _pointer = screenPosition;
            _pointerKnown = true;
            for (int i = 0; i < State.Count; i++)
            {
                if (!RectTransformUtility.RectangleContainsScreenPoint(_targets[i], screenPosition, uiCamera))
                    continue;
                State.Select(i);
                Refresh();
                return click ? i : -1;
            }
            return -1;
        }
    }
}
