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
        private int _framesWaited;
        private bool _startupCheckDone;

        public static DisplayRuntimeHost Instance => _instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetStaticStateForDomainReloadDisabled()
        {
            // Only reset ZeroEngine.Display's own static state; never clear other packages in ServiceRegistry.
            _instance = null;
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
            go.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<DisplayRuntimeHost>();
            _instance._service = service;
            return _instance;
        }

        private IDisplayService ResolveService() =>
            _service ?? ServiceRegistry.ResolveOrNull<IDisplayService>();

        private void Update()
        {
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
            ResolveService()?.NotifyApplicationFocus(hasFocus);
        }

        private void OnApplicationQuit()
        {
            ResolveService()?.NotifyApplicationQuit();
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(_instance, this))
                _instance = null;
        }
    }
}
