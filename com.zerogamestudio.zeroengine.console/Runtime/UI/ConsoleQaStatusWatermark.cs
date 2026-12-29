using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.Console.Security;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.UI
{
    /// <summary>
    /// Lightweight non-interactive corner watermark displayed when a Release session is tainted
    /// (achievements/leaderboards disabled) or running on an active trusted private QA channel.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ConsoleQaStatusWatermark : MonoBehaviour
    {
        [SerializeField] private Vector2 anchor = new Vector2(0.5f, 1f);
        [SerializeField] private Vector2 anchoredOffset = new Vector2(0f, -8f);
        [SerializeField] private bool showOnlyWhenTainted;
        private GameObject canvasRoot;
        private Text label;
        private RectTransform labelRect;
        private ConsoleFontResolver fontResolver;
        private IConsoleAccessGate subscribed;

        public Vector2 Anchor
        {
            get => anchor;
            set { anchor = value; ApplyPlacement(); }
        }

        public Vector2 AnchoredOffset
        {
            get => anchoredOffset;
            set { anchoredOffset = value; ApplyPlacement(); }
        }

        public bool ShowOnlyWhenTainted
        {
            get => showOnlyWhenTainted;
            set { showOnlyWhenTainted = value; Refresh(subscribed?.Current); }
        }

        private void OnEnable()
        {
            BindGate(ConsoleAccess.Current);
            ConsoleAccess.CurrentChanged += HandleCurrentSessionChanged;
        }

        private void OnDisable()
        {
            ConsoleAccess.CurrentChanged -= HandleCurrentSessionChanged;
            BindGate(null);
            if (canvasRoot) canvasRoot.SetActive(false);
        }

        private void OnDestroy()
        {
            if (canvasRoot) Destroy(canvasRoot);
            fontResolver?.Dispose();
            fontResolver = null;
            canvasRoot = null;
        }

        private void HandleCurrentSessionChanged(ConsoleAccessSession session) => BindGate(session);

        private void BindGate(IConsoleAccessGate gate)
        {
            if (ReferenceEquals(subscribed, gate))
            {
                Refresh(gate?.Current);
                return;
            }
            if (subscribed != null) subscribed.Changed -= Refresh;
            subscribed = gate;
            if (subscribed != null) subscribed.Changed += Refresh;
            Refresh(subscribed?.Current);
        }

        private void Refresh(ConsoleAccessSnapshot snap)
        {
            if (snap == null || snap.Source == ConsoleAccessSource.Editor || snap.Source == ConsoleAccessSource.DevelopmentBuild)
            {
                if (canvasRoot) canvasRoot.SetActive(false);
                return;
            }

            string text = string.Empty;
            if (snap.IsTainted)
            {
                string tag = snap.Source == ConsoleAccessSource.TrustedPrivateChannel
                    ? snap.ChannelName
                    : (!string.IsNullOrEmpty(snap.TicketId) ? snap.TicketId : "QA");
                text = $"QA ({tag}) · Leaderboards & Achievements Disabled";
            }
            else if (!showOnlyWhenTainted && snap.Source == ConsoleAccessSource.TrustedPrivateChannel && snap.CanOpenConsole)
            {
                text = $"QA Private Channel: {snap.ChannelName}";
            }

            if (string.IsNullOrEmpty(text))
            {
                if (canvasRoot) canvasRoot.SetActive(false);
                return;
            }

            EnsureView();
            label.text = text;
            label.color = snap.IsTainted ? new Color(1f, 0.72f, 0.35f, 0.85f) : new Color(0.75f, 0.88f, 1f, 0.72f);
            canvasRoot.SetActive(true);
        }

        private void EnsureView()
        {
            if (canvasRoot) return;
            var font = (fontResolver ??= new ConsoleFontResolver()).Resolve(null, 12);
            canvasRoot = new GameObject("ZE QA Watermark", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            canvasRoot.transform.SetParent(transform, false);
            var canvas = canvasRoot.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32750;
            var scaler = canvasRoot.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.matchWidthOrHeight = 0.5f;

            var labelGo = new GameObject("Label", typeof(RectTransform));
            labelGo.transform.SetParent(canvasRoot.transform, false);
            labelRect = labelGo.GetComponent<RectTransform>();
            labelRect.sizeDelta = new Vector2(520f, 24f);

            label = labelGo.AddComponent<Text>();
            label.font = font;
            label.fontSize = 12;
            label.fontStyle = FontStyle.Bold;
            label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            ApplyPlacement();
        }

        private void ApplyPlacement()
        {
            if (!labelRect || !label) return;
            labelRect.anchorMin = anchor;
            labelRect.anchorMax = anchor;
            labelRect.pivot = anchor;
            labelRect.anchoredPosition = anchoredOffset;
            label.alignment = anchor.x > 0.66f
                ? (anchor.y < 0.33f ? TextAnchor.LowerRight : TextAnchor.UpperRight)
                : anchor.x < 0.33f
                    ? (anchor.y < 0.33f ? TextAnchor.LowerLeft : TextAnchor.UpperLeft)
                    : (anchor.y < 0.33f ? TextAnchor.LowerCenter : TextAnchor.UpperCenter);
        }
    }
}
