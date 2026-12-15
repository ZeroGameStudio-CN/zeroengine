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
    public partial class UIManager
    {
        #region Masks

        private void ShowMask(UILayer layer, Color color, Action onClick, UIViewBase ownerView)
        {
            var hasMaskPrefab = maskPrefab != null;
            GameObject mask = null;
            var hasExistingMask = hasMaskPrefab
                && _maskInstances.TryGetValue(layer, out mask)
                && mask != null;
            var createDecision = UIManagerMaskActionPolicy.Resolve(
                hasMaskPrefab: hasMaskPrefab,
                hasExistingMask: hasExistingMask,
                hasImage: false,
                hasButton: false,
                hasClickAction: onClick != null);
            if (!createDecision.UseMask)
            {
                return;
            }

            if (createDecision.CreateMask)
            {
                mask = CreateRuntimeGameObject(maskPrefab, GetLayerContainer(layer));
                _maskInstances[layer] = mask;
            }

            var image = mask.GetComponent<UnityEngine.UI.Image>();
            var button = mask.GetComponent<UnityEngine.UI.Button>();
            var actionDecision = UIManagerMaskActionPolicy.Resolve(
                hasMaskPrefab,
                hasExistingMask: true,
                hasImage: image != null,
                hasButton: button != null,
                hasClickAction: onClick != null);

            if (actionDecision.PositionMask)
            {
                mask.transform.SetAsLastSibling();
                if (ownerView != null
                    && ownerView.transform.parent == mask.transform.parent)
                {
                    mask.transform.SetSiblingIndex(ownerView.transform.GetSiblingIndex());
                }
                else
                {
                    mask.transform.SetSiblingIndex(mask.transform.GetSiblingIndex() - 1);
                }
            }

            if (actionDecision.ApplyColor)
            {
                image.color = color;
            }

            if (actionDecision.ClearClickListeners)
            {
                button.onClick.RemoveAllListeners();
            }

            if (actionDecision.AddClickListener)
            {
                button.onClick.AddListener(() => onClick());
            }

            if (actionDecision.ActivateMask)
            {
                mask.SetActive(true);
            }

            _maskOwners[layer] = ownerView;
        }

        private void HideMask(UILayer layer)
        {
            if (_maskInstances.TryGetValue(layer, out var mask) && mask != null)
            {
                mask.SetActive(false);
            }

            _maskOwners.Remove(layer);
        }

        private void RefreshMask(UILayer layer)
        {
            if (_layerStacks.TryGetValue(layer, out var stack))
            {
                foreach (var view in stack)
                {
                    if (view == null
                        || view.Config == null
                        || !view.Config.showMask
                        || (view.State != UIViewState.Opening
                            && view.State != UIViewState.Opened
                            && view.State != UIViewState.Paused))
                    {
                        continue;
                    }

                    ShowMask(
                        layer,
                        view.Config.maskColor,
                        view.Config.maskClickClose ? () => Close(view) : null,
                        view);
                    return;
                }
            }

            HideMask(layer);
        }

        public UIViewBase GetMaskOwner(UILayer layer)
        {
            return _maskOwners.TryGetValue(layer, out var owner) ? owner : null;
        }

        #endregion

        #region Queries and input

        public T GetView<T>() where T : UIViewBase
        {
            return _viewInstances.TryGetValue(ViewNameCache<T>.Name, out var view) ? view as T : null;
        }

        public UIViewBase GetView(string viewName)
        {
            return _viewInstances.TryGetValue(viewName, out var view) ? view : null;
        }

        public bool IsOpen(string viewName)
        {
            return _viewInstances.TryGetValue(viewName, out var view) && view != null && view.IsVisible;
        }

        public bool IsOpen<T>() where T : UIViewBase
        {
            return IsOpen(ViewNameCache<T>.Name);
        }

        public UIViewBase GetTopView() => _topView;

        public UIViewBase GetTopView(UILayer layer)
        {
            return _layerStacks.TryGetValue(layer, out var stack) && stack.Count > 0 ? stack.Peek() : null;
        }

        public IEnumerable<UIViewBase> GetViewsInLayer(UILayer layer)
        {
            return _layerStacks.TryGetValue(layer, out var stack) ? stack : Array.Empty<UIViewBase>();
        }

        private bool pointerInput;

        /// <summary>Forward the host's resolved pointer mode. Newly opened and resumed views inherit it.</summary>
        public void UsePointer(bool pointer)
        {
            pointerInput = pointer;
            if (_topView) _topView.Focus.UsePointer(pointer);
        }

        /// <summary>Single input entry. Return false for an unhandled move so the control can handle it natively.</summary>
        public bool TryHandleMoveInput(UnityEngine.EventSystems.MoveDirection direction)
        {
            if (direction == UnityEngine.EventSystems.MoveDirection.None || !_topView ||
                _topView.State != UIViewState.Opened || !_topView.Focus.Active) return false;
            UsePointer(false);
            return _topView.Focus.TryMove(direction);
        }

        public bool TryHandleScrollInput(Vector2 distance) =>
            _topView && _topView.State == UIViewState.Opened && _topView.Focus.TryScroll(distance);

        public bool TryHandleCancelInput()
        {
            if (_topView == null)
            {
                UpdateTopView();
            }

            var topView = _topView;
            if (topView && topView.Focus.NavigationHeld) return true;
            var topViewConsumedInput = topView != null && topView.TryHandleCancelInput();
            var cancelInputDecision = UIManagerCancelInputPolicy.Resolve(
                hasTopView: topView != null,
                topViewConsumedInput: topViewConsumedInput,
                allowEscClose: topView != null && topView.Config != null && topView.Config.allowESCClose);
            if (cancelInputDecision.CloseTopView)
            {
                CloseTop();
            }

            return cancelInputDecision.ConsumeInput;
        }

        public void ToggleView(string viewName)
        {
            if (string.IsNullOrWhiteSpace(viewName))
            {
                return;
            }

            var isOpen = IsOpen(viewName);
            var toggleDecision = UIManagerViewTogglePolicy.Resolve(isOpen);
            if (toggleDecision.CloseView)
            {
                Close(viewName);
                return;
            }

            if (toggleDecision.OpenView)
            {
                Open(viewName);
            }
        }

        private void HandleCancelInput()
        {
            if (!enableESCClose)
            {
                return;
            }

            OnCancelInputRequested?.Invoke();
            TryHandleCancelInput();
        }

        /// <summary>由宿主输入系统调用；UIManager 不读取旧输入 API。</summary>
        public void TriggerCancelInput()
        {
            HandleCancelInput();
        }

        #endregion

        #region Preload and session cleanup

        public async Task PreloadAsync(string viewName)
        {
            if (!_viewConfigs.TryGetValue(viewName, out var config) || config == null)
            {
                LogUIManager(UIManagerLogPolicy.ViewConfigNotFound(viewName));
                return;
            }

            if (_viewInstances.ContainsKey(viewName))
            {
                return;
            }

            var view = await GetOrCreateViewAsync(viewName, config, _sessionViewGeneration);
            if (view != null)
            {
                view.gameObject.SetActive(false);
                LogInfo($"Preloaded: {viewName}");
            }
        }

        public async Task PreloadAsync<T>() where T : UIViewBase
        {
            await PreloadAsync(ViewNameCache<T>.Name);
        }

        public async Task PreloadAsync(params string[] viewNames)
        {
            if (viewNames == null || viewNames.Length == 0)
            {
                return;
            }

            var tasks = new List<Task>(viewNames.Length);
            foreach (var viewName in viewNames)
            {
                tasks.Add(PreloadAsync(viewName));
            }

            await Task.WhenAll(tasks);
        }

        private void CompletePendingRequests()
        {
            foreach (var request in _pendingOpenTasks.Values)
            {
                request.Completion.TrySetResult(null);
            }

            foreach (var request in _pendingCloseTasks.Values)
            {
                request.Completion.TrySetResult(true);
            }

            _pendingOpenTasks.Clear();
            _pendingCloseTasks.Clear();
        }

        #endregion
    }
}
