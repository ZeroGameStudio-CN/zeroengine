using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using ZeroEngine.Core;
using Stopwatch = System.Diagnostics.Stopwatch;

#if ZEROENGINE_ADDRESSABLES
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
#endif

namespace ZeroEngine.UI
{
    /// <summary>
    /// 通用 UI 管理器：维护层级、窗口栈、遮罩、资源缓存和请求顺序。
    /// 输入由宿主输入系统通过 TriggerCancelInput 或 TryHandleCancelInput 注入。
    /// </summary>
    public partial class UIManager : Singleton<UIManager>
    {
        private static readonly UILayer[] AllLayers = (UILayer[])Enum.GetValues(typeof(UILayer));
        private static readonly UILayer[] LayersSortedDesc = CreateSortedLayersArray();
        private static readonly List<UIViewBase> TempViewList = new(8);

        private static UILayer[] CreateSortedLayersArray()
        {
            var layers = (UILayer[])Enum.GetValues(typeof(UILayer));
            Array.Sort(layers, (a, b) => ((int)b).CompareTo((int)a));
            return layers;
        }

        private static class ViewNameCache<T> where T : UIViewBase
        {
            public static readonly string Name = typeof(T).Name;
        }

        [Header("Layer Containers")]
        [SerializeField] private Transform backgroundLayer;
        [SerializeField] private Transform mainLayer;
        [SerializeField] private Transform screenLayer;
        [SerializeField] private Transform popupLayer;
        [SerializeField] private Transform overlayLayer;
        [SerializeField] private Transform topLayer;
        [SerializeField] private Transform systemLayer;

        [Header("Mask")]
        [SerializeField] private GameObject maskPrefab;

        [Header("Settings")]
        [Tooltip("Enable the host-triggered cancel request.")]
        [SerializeField] private bool enableESCClose = true;

        private readonly Dictionary<string, UIViewConfig> _viewConfigs = new();
        private readonly Dictionary<string, UIViewBase> _viewInstances = new();
        private readonly Dictionary<UILayer, Stack<UIViewBase>> _layerStacks = new();
        private readonly Dictionary<UILayer, GameObject> _maskInstances = new();
        private readonly Dictionary<UILayer, UIViewBase> _maskOwners = new();

#if ZEROENGINE_ADDRESSABLES
        private readonly Dictionary<string, AsyncOperationHandle<GameObject>> _prefabHandles = new();
        private readonly Dictionary<string, string> _viewHandleKeys = new();
#endif

        private readonly Dictionary<string, PendingOpenRequest> _pendingOpenTasks = new();
        private readonly Dictionary<string, PendingCloseRequest> _pendingCloseTasks = new();
        private int _sessionViewGeneration;
        private bool _isDestroying;
        private UIViewBase _topView;
        private IUIManagerHooks _hooks;

        private sealed class PendingOpenRequest
        {
            public PendingOpenRequest(bool acceptsImplicitJoin, int sessionViewGeneration)
            {
                AcceptsImplicitJoin = acceptsImplicitJoin;
                SessionViewGeneration = sessionViewGeneration;
                Completion = new TaskCompletionSource<UIViewBase>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }

            public bool AcceptsImplicitJoin { get; }
            public int SessionViewGeneration { get; }
            public TaskCompletionSource<UIViewBase> Completion { get; }
        }

        private sealed class PendingCloseRequest
        {
            public TaskCompletionSource<bool> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public event Action<string> OnViewOpened;
        public event Action<string> OnViewClosed;
        public event Action OnCancelInputRequested;
        public event Action<bool> OnPauseRequested;

        /// <summary>暂停和日志的项目无关集成 hook。</summary>
        public IUIManagerHooks Hooks
        {
            get => _hooks;
            set => _hooks = value;
        }

        public void SetHooks(IUIManagerHooks hooks)
        {
            Hooks = hooks;
        }

        public bool HasAnyViewOpen
        {
            get
            {
                foreach (var stack in _layerStacks.Values)
                {
                    if (stack.Count > 0)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        public int OpenViewCount
        {
            get
            {
                var count = 0;
                foreach (var stack in _layerStacks.Values)
                {
                    count += stack.Count;
                }

                return count;
            }
        }

        protected override void Awake()
        {
            base.Awake();
            if (Instance != this)
            {
                return;
            }

            InitializeLayers();
        }

        protected override void OnDestroy()
        {
            _isDestroying = true;
            _sessionViewGeneration++;
            CompletePendingRequests();
            ReleasePrefabHandles();
            base.OnDestroy();
        }

        private void InitializeLayers()
        {
            _layerStacks.Clear();
            foreach (var layer in AllLayers)
            {
                _layerStacks[layer] = new Stack<UIViewBase>();
            }

            EnsureLayerContainers();
        }

        private void EnsureLayerContainers()
        {
            EnsureRootCanvas();
            if (backgroundLayer == null)
            {
                backgroundLayer = CreateLayerContainer("BackgroundLayer", (int)UILayer.Background);
            }

            if (mainLayer == null)
            {
                mainLayer = CreateLayerContainer("MainLayer", (int)UILayer.Main);
            }

            if (screenLayer == null)
            {
                screenLayer = CreateLayerContainer("ScreenLayer", (int)UILayer.Screen);
            }

            if (popupLayer == null)
            {
                popupLayer = CreateLayerContainer("PopupLayer", (int)UILayer.Popup);
            }

            if (overlayLayer == null)
            {
                overlayLayer = CreateLayerContainer("OverlayLayer", (int)UILayer.Overlay);
            }

            if (topLayer == null)
            {
                topLayer = CreateLayerContainer("TopLayer", (int)UILayer.Top);
            }

            if (systemLayer == null)
            {
                systemLayer = CreateLayerContainer("SystemLayer", (int)UILayer.System);
            }
        }

        private Transform CreateLayerContainer(string name, int sortOrder)
        {
            var go = UIRuntimeObjectFactory.CreateFallbackObject(name, transform, typeof(RectTransform));
            var rectTransform = go.GetComponent<RectTransform>();
            rectTransform.anchorMin = Vector2.zero;
            rectTransform.anchorMax = Vector2.one;
            rectTransform.sizeDelta = Vector2.zero;
            rectTransform.anchoredPosition = Vector2.zero;

            var canvas = go.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = sortOrder;
            go.AddComponent<UnityEngine.UI.GraphicRaycaster>();
            return go.transform;
        }

        private void EnsureRootCanvas()
        {
            var canvas = GetComponent<Canvas>();
            if (canvas == null)
            {
                if (GetComponent<RectTransform>() == null)
                {
                    gameObject.AddComponent<RectTransform>();
                }

                canvas = gameObject.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 0;

                var scaler = gameObject.AddComponent<UnityEngine.UI.CanvasScaler>();
                scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920, 1080);
                scaler.screenMatchMode = UnityEngine.UI.CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.matchWidthOrHeight = 0.5f;
                gameObject.AddComponent<UnityEngine.UI.GraphicRaycaster>();
            }

            var uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0)
            {
                gameObject.layer = uiLayer;
            }
        }

        #region Registration

        public void RegisterView(UIViewConfig config)
        {
            if (config == null)
            {
                LogUIManager(UIManagerLogPolicy.ViewNameEmpty());
                return;
            }

            var viewNameIsEmpty = string.IsNullOrEmpty(config.viewName);
            var alreadyRegistered = !viewNameIsEmpty && _viewConfigs.ContainsKey(config.viewName);
            var registrationDecision = UIManagerViewRegistrationPolicy.Resolve(
                viewNameIsEmpty: viewNameIsEmpty,
                alreadyRegistered: alreadyRegistered);

            if (registrationDecision.LogViewNameEmpty)
            {
                LogUIManager(UIManagerLogPolicy.ViewNameEmpty());
            }

            if (registrationDecision.ReturnAfterEmptyName)
            {
                return;
            }

            if (registrationDecision.LogViewAlreadyRegistered)
            {
                LogUIManager(UIManagerLogPolicy.ViewAlreadyRegistered(config.viewName));
            }

            if (registrationDecision.StoreConfig)
            {
                _viewConfigs[config.viewName] = config;
            }
        }

        public void RegisterViews(IEnumerable<UIViewConfig> configs)
        {
            if (configs == null)
            {
                return;
            }

            foreach (var config in configs)
            {
                RegisterView(config);
            }
        }

        public void UnregisterView(string viewName)
        {
            _viewConfigs.Remove(viewName);
        }

        public void RegisterViewFromPrefab(GameObject prefab, UIViewConfig config = null)
        {
            if (prefab == null)
            {
                LogUIManager(UIManagerLogPolicy.ViewPrefabLoadFailed(string.Empty));
                return;
            }

            var view = prefab.GetComponent<UIViewBase>();
            if (view == null)
            {
                LogUIManager(UIManagerLogPolicy.ViewComponentNotFound(prefab.name));
                return;
            }

            config ??= new UIViewConfig { viewName = view.ViewName };
            config.viewName = view.ViewName;
            config.prefab = prefab;
            RegisterView(config);
        }

        private void LogUIManager(UIManagerLogDecision decision)
        {
            if (!decision.ShouldLog)
            {
                return;
            }

            if (_hooks != null)
            {
                _hooks.Log(decision.Level, decision.Message);
                return;
            }

            var message = $"[UIManager] {decision.Message}";
            switch (decision.Level)
            {
                case UIManagerLogLevel.Error:
                    Debug.LogError(message, this);
                    break;
                case UIManagerLogLevel.Warning:
                    Debug.LogWarning(message, this);
                    break;
                case UIManagerLogLevel.Info:
                    Debug.Log(message, this);
                    break;
            }
        }

        private void LogInfo(string message)
        {
            LogUIManager(UIManagerLogPolicy.Info(message));
        }

        private void RequestPause(bool pause)
        {
            OnPauseRequested?.Invoke(pause);
            _hooks?.RequestPause(pause);
        }

        #endregion
    }
}
