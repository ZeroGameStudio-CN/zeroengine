using UnityEngine;

namespace ZeroEngine.ModSystem.UI
{
    [AddComponentMenu("")]
    public sealed class ContentMenuMotion : MonoBehaviour
    {
        private RectTransform panel;
        private RectTransform parent;
        private CanvasGroup opacity;
        private bool embedded;
        private float progress = 1f;
        private Vector2 previous;

        internal void Bind(RectTransform frame, bool hostDrivesMotion)
        {
            panel = frame;
            embedded = hostDrivesMotion;
            parent = (RectTransform)frame.parent;
            opacity = gameObject.AddComponent<CanvasGroup>();
            Play();
        }

        internal void Play()
        {
            progress = Application.isPlaying && !embedded ? 0f : 1f;
            Apply();
        }

        private void Update()
        {
            if (!parent || progress == 1f && previous == parent.rect.size) return;
            progress = Mathf.Min(1f, progress + Time.unscaledDeltaTime * 5.5f);
            Apply();
        }

        private void Apply()
        {
            previous = parent.rect.size;
            float scale = Mathf.Min(previous.x / 1280f, previous.y / 636f);
            if (!embedded) scale *= .79f;
            if (scale < .01f) scale = 1;
            float left = 1f - progress;
            panel.localScale = Vector3.one * scale;
            panel.anchoredPosition = new Vector2(0, -24f * left * left * scale);
            opacity.alpha = 1f - left * left;
        }
    }
}
