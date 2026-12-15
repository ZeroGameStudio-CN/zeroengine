using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.UI;

namespace ZeroEngine.PlayerSettings.UI
{
    // Compatibility entry for shells created by earlier versions. ScrollFocus is the only position writer.
    [DisallowMultipleComponent]
    public sealed class SettingsUiSelectionScroller : MonoBehaviour
    {
        private ScrollRect _scrollRect;
        private GameObject _lastSelection;
        private ScrollFocus _follow;

        public void Initialize(ScrollRect scrollRect)
        {
            _scrollRect = scrollRect;
            _lastSelection = null;
            _follow = null;
        }

        public void EnsureVisible(RectTransform target)
        {
            if (!_scrollRect || !_scrollRect.content || !target || !target.IsChildOf(_scrollRect.content)) return;
            Canvas.ForceUpdateCanvases();
            if (!_follow && !_scrollRect.TryGetComponent(out _follow))
                _follow = _scrollRect.gameObject.AddComponent<ScrollFocus>();
            _follow.Reveal(target, true);
            _lastSelection = target.gameObject;
        }

        private void LateUpdate()
        {
            // In a scoped panel the scope observes the player's EventSystem and respects pointer takeover.
            if (!_scrollRect || _scrollRect.GetComponentInParent<UIFocusScope>()) return;
            var selection = EventSystem.current?.currentSelectedGameObject;
            if (_lastSelection == selection) return;
            _lastSelection = selection;
            if (selection && selection.transform is RectTransform rect) EnsureVisible(rect);
        }

        private void OnDisable()
        {
            _lastSelection = null;
        }
    }
}
