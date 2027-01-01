using UnityEngine;
using ZeroEngine.Core;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Optional lightweight runtime host that forwards focus/quit notifications, polls external window changes,
    /// and runs the bounded one-shot startup windowed geometry repair on Windows Players.
    /// Does not modify display settings before an owner explicitly applies a DisplayRequest.
    /// </summary>
    public sealed class DisplayRuntimeHost : MonoBehaviour
    {
        private static DisplayRuntimeHost _instance;
        private IDisplayService _service;
        private bool _ownsGameObject;
        private int _framesWaited;
        private bool _startupCheckDone;

        public static DisplayRuntimeHost Instance => _instance;

        private static void DestroyHostTarget(DisplayRuntimeHost target)
        {
            if (target == null) return;
            UnityEngine.Object toDestroy = target._ownsGameObject ? (UnityEngine.Object)target.gameObject : target;
            if (Application.isPlaying)
                Destroy(toDestroy);
            else
                DestroyImmediate(toDestroy);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetStaticStateForDomainReloadDisabled()
        {
            // Only reset ZeroEngine.Display's own static state; never clear other packages in ServiceRegistry.
            var existing = _instance;
            _instance = null;
            if (existing != null)
                DestroyHostTarget(existing);
        }

        public static DisplayRuntimeHost EnsureCreated(IDisplayService service)
        {
            if (!Application.isPlaying || service == null)
                return null;

            if (_instance != null)
            {
                _instance._service = service;
                return _instance;
            }

            var go = new GameObject("ZeroEngineDisplayRuntimeHost");
            go.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild;
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<DisplayRuntimeHost>();
            _instance._ownsGameObject = true;
            _instance._service = service;
            return _instance;
        }

        private void Awake()
        {
            if (_instance != null && !ReferenceEquals(_instance, this))
            {
                DestroyHostTarget(this);
                return;
            }

            _instance = this;
        }

        private IDisplayService ResolveService() =>
            _service ?? ServiceRegistry.ResolveOrNull<IDisplayService>();

        private void Update()
        {
            if (!ReferenceEquals(_instance, this))
            {
                DestroyHostTarget(this);
                return;
            }

            IDisplayService service = ResolveService();
            if (service == null) return;

            service.PollExternalWindowChanges();

            if (!_startupCheckDone)
            {
                _framesWaited++;
                int settleFrames = service.Policy != null ? Mathf.Max(1, service.Policy.startupSettleFrames) : 2;
                if (_framesWaited >= settleFrames)
                {
                    _startupCheckDone = true;
                    service.TryStartupWindowRepair();
                }
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!ReferenceEquals(_instance, this)) return;
            ResolveService()?.NotifyApplicationFocus(hasFocus);
        }

        private void OnApplicationQuit()
        {
            if (!ReferenceEquals(_instance, this)) return;
            ResolveService()?.NotifyApplicationQuit();
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(_instance, this))
                _instance = null;
        }
    }
}
