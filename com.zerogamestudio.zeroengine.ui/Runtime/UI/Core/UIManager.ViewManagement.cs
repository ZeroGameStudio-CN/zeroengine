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
        #region View and prefab management

        private async Task<UIViewBase> GetOrCreateViewAsync(
            string viewName,
            UIViewConfig config,
            int requestSessionViewGeneration)
        {
            if (_viewInstances.TryGetValue(viewName, out var cachedView))
            {
                if (cachedView != null)
                {
                    return cachedView;
                }

                _viewInstances.Remove(viewName);
            }

            var container = GetLayerContainer(config.layer);
            if (config.runtimeBuilder != null)
            {
                if (!CanContinueViewOperation(config, requestSessionViewGeneration)) return null;
                var root = UIRuntimeObjectFactory.CreateFallbackRectChild(viewName, container);
                root.gameObject.SetActive(false);
                root.gameObject.layer = container.gameObject.layer;
                root.anchorMin = Vector2.zero;
                root.anchorMax = Vector2.one;
                root.offsetMin = root.offsetMax = Vector2.zero;
                try
                {
                    var built = config.runtimeBuilder(this, root);
                    if (!built || built.transform != root || built.ViewName != viewName)
                        throw new InvalidOperationException($"View factory did not bind the requested root '{viewName}'.");
                    if (!CanContinueViewOperation(config, requestSessionViewGeneration))
                    {
                        DestroyRuntimeGameObject(root.gameObject);
                        return null;
                    }
                    built.InternalInit(config);
                    _viewInstances.Add(viewName, built);
                    return built;
                }
                catch
                {
                    DestroyRuntimeGameObject(root.gameObject);
                    throw;
                }
            }
            GameObject prefab = null;

#if ZEROENGINE_ADDRESSABLES
            var hasPrefabReference = config.prefabReference != null;
            var runtimeKeyIsValid = hasPrefabReference && config.prefabReference.RuntimeKeyIsValid();
            var prefabReferenceDecision = UIManagerPrefabReferencePolicy.Resolve(
                hasPrefabReference: hasPrefabReference,
                runtimeKeyIsValid: runtimeKeyIsValid);
            if (prefabReferenceDecision.LoadPrefab)
            {
                _viewHandleKeys[viewName] = config.prefabReference.RuntimeKey.ToString();
                prefab = await LoadViewPrefabAsync(config.prefabReference);
            }
#endif

            if (prefab == null)
            {
                prefab = config.prefab;
            }

            if (prefab == null && !string.IsNullOrEmpty(config.resourcePath))
            {
                prefab = await LoadViewPrefabFromResourcesAsync(config.resourcePath);
            }

            if (!CanContinueViewOperation(config, requestSessionViewGeneration))
            {
                ReleasePrefabHandleForView(viewName);
                return null;
            }

            if (prefab == null)
            {
                LogUIManager(UIManagerLogPolicy.ViewPrefabLoadFailed(viewName));
                return null;
            }

            var go = CreateRuntimeGameObject(prefab, container);
            go.name = viewName;
            var view = go.GetComponent<UIViewBase>();
            if (view == null)
            {
                LogUIManager(UIManagerLogPolicy.ViewComponentNotFound(viewName));
                DestroyRuntimeGameObject(go);
                ReleasePrefabHandleForView(viewName);
                return null;
            }

            try
            {
                view.InternalInit(config);
                config.preparePrefab?.Invoke(this, view);
                if (!CanContinueViewOperation(config, requestSessionViewGeneration))
                {
                    DestroyRuntimeGameObject(go);
                    ReleasePrefabHandleForView(viewName);
                    return null;
                }
                _viewInstances[viewName] = view;
                return view;
            }
            catch
            {
                DestroyRuntimeGameObject(go);
                ReleasePrefabHandleForView(viewName);
                throw;
            }
        }

        private Task<GameObject> LoadViewPrefabFromResourcesAsync(string assetPath)
        {
            var completion = new TaskCompletionSource<GameObject>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var request = Resources.LoadAsync<GameObject>(assetPath);
            request.completed += _ => completion.TrySetResult(request.asset as GameObject);
            return completion.Task;
        }

        private Transform GetLayerContainer(UILayer layer)
        {
            EnsureLayerContainers();
            return layer switch
            {
                UILayer.Background => backgroundLayer,
                UILayer.Main => mainLayer,
                UILayer.Screen => screenLayer,
                UILayer.Popup => popupLayer,
                UILayer.Overlay => overlayLayer,
                UILayer.Top => topLayer,
                UILayer.System => systemLayer,
                _ => screenLayer
            };
        }

#if ZEROENGINE_ADDRESSABLES
        private async Task<GameObject> LoadViewPrefabAsync(AssetReferenceGameObject prefabRef)
        {
            var hasPrefabReference = prefabRef != null;
            var runtimeKeyIsValid = hasPrefabReference && prefabRef.RuntimeKeyIsValid();
            var prefabReferenceDecision = UIManagerPrefabReferencePolicy.Resolve(
                hasPrefabReference: hasPrefabReference,
                runtimeKeyIsValid: runtimeKeyIsValid);
            if (!prefabReferenceDecision.LoadPrefab)
            {
                return null;
            }

            var handleKey = prefabRef.RuntimeKey.ToString();
            if (TryGetCachedPrefab(handleKey, out var cachedPrefab))
            {
                return cachedPrefab;
            }

            var existingPrefab = await TryGetPrefabFromExistingReferenceHandleAsync(prefabRef, handleKey);
            if (existingPrefab != null)
            {
                return existingPrefab;
            }

            AsyncOperationHandle<GameObject> handle = default;
            var loadStartTimestamp = Stopwatch.GetTimestamp();
            var loadSucceeded = false;
            try
            {
                try
                {
                    if (_hooks is IUIManagerPrefabLoadHooks prefabLoadHooks)
                    {
                        await prefabLoadHooks.PreparePrefabLoadAsync(handleKey);
                        if (_isDestroying)
                        {
                            return null;
                        }

                        existingPrefab = await TryGetPrefabFromExistingReferenceHandleAsync(prefabRef, handleKey);
                        if (_isDestroying)
                        {
                            return null;
                        }

                        if (existingPrefab != null)
                        {
                            loadSucceeded = true;
                            return existingPrefab;
                        }
                    }

                    handle = prefabRef.LoadAssetAsync<GameObject>();
                    await handle.Task;
                    if (_isDestroying)
                    {
                        ReleaseAddressableHandleIfValid(handle);
                        return null;
                    }

                    var loadOperationSucceeded = handle.Status == AsyncOperationStatus.Succeeded;
                    var loadResultDecision = UIManagerPrefabLoadResultPolicy.Resolve(
                        loadSucceeded: loadOperationSucceeded);
                    if (loadResultDecision.CacheLoadedHandle)
                    {
                        _prefabHandles[handleKey] = handle;
                    }

                    if (loadResultDecision.MarkLoadSucceeded)
                    {
                        loadSucceeded = true;
                    }

                    if (loadResultDecision.UseLoadedPrefab)
                    {
                        return handle.Result;
                    }
                }
                catch (Exception exception)
                {
                    LogUIManager(UIManagerLogPolicy.AddressablesLoadFailed(
                        prefabRef.RuntimeKey.ToString(), exception.Message));
                }

                LogUIManager(UIManagerLogPolicy.AddressablesLoadFailed(prefabRef.RuntimeKey.ToString()));
                var failedHandleIsValid = handle.IsValid();
                var failureReleaseDecision = UIManagerPrefabLoadFailureReleasePolicy.Resolve(
                    handleIsValid: failedHandleIsValid);
                if (failureReleaseDecision.ReleaseHandle)
                {
                    Addressables.Release(handle);
                }

                return null;
            }
            finally
            {
                if (_hooks is IUIManagerPrefabLoadHooks prefabLoadHooks)
                {
                    var elapsedTicks = Stopwatch.GetTimestamp() - loadStartTimestamp;
                    var duration = TimeSpan.FromSeconds((double)elapsedTicks / Stopwatch.Frequency);
                    prefabLoadHooks.RecordPrefabLoad(handleKey, duration, loadSucceeded);
                }
            }
        }

        private bool TryGetCachedPrefab(string handleKey, out GameObject prefab)
        {
            prefab = null;
            var hasHandle = _prefabHandles.TryGetValue(handleKey, out var cachedHandle);
            var handleIsValid = hasHandle && cachedHandle.IsValid();
            var loadSucceeded = handleIsValid && cachedHandle.Status == AsyncOperationStatus.Succeeded;
            var cachedPrefab = loadSucceeded ? cachedHandle.Result : null;
            var cacheDecision = UIManagerCachedPrefabPolicy.Resolve(
                hasHandle: hasHandle,
                handleIsValid: handleIsValid,
                loadSucceeded: loadSucceeded,
                hasPrefabResult: cachedPrefab != null);
            if (!cacheDecision.UseCachedPrefab)
            {
                return false;
            }

            prefab = cachedPrefab;
            return true;
        }

        private async Task<GameObject> TryGetPrefabFromExistingReferenceHandleAsync(
            AssetReferenceGameObject prefabRef,
            string handleKey)
        {
            var existingHandle = prefabRef.OperationHandle;
            var handleIsValid = existingHandle.IsValid();
            var existingHandleDecision = UIManagerExistingPrefabHandlePolicy.Resolve(
                handleIsValid: handleIsValid,
                loadSucceeded: false,
                hasPrefabResult: false);
            if (!existingHandleDecision.AwaitExistingHandle)
            {
                return null;
            }

            try
            {
                await existingHandle.Task;
            }
            catch
            {
                return null;
            }

            if (_isDestroying)
            {
                ReleaseAddressableHandleIfValid(existingHandle);
                return null;
            }

            var loadSucceeded = existingHandle.Status == AsyncOperationStatus.Succeeded;
            var existingPrefab = loadSucceeded ? existingHandle.Result as GameObject : null;
            existingHandleDecision = UIManagerExistingPrefabHandlePolicy.Resolve(
                handleIsValid: handleIsValid,
                loadSucceeded: loadSucceeded,
                hasPrefabResult: existingPrefab != null);
            if (!existingHandleDecision.UseExistingPrefab)
            {
                return null;
            }

            _prefabHandles[handleKey] = existingHandle.Convert<GameObject>();
            return existingPrefab;
        }

        private static void ReleaseAddressableHandleIfValid(AsyncOperationHandle handle)
        {
            var handleIsValid = handle.IsValid();
            var releaseDecision = UIManagerPrefabHandlesReleasePolicy.Resolve(
                handleIsValid: handleIsValid);
            if (releaseDecision.ReleaseHandle)
            {
                Addressables.Release(handle);
            }
        }
#endif

        private void ReleasePrefabHandleForView(string viewName)
        {
#if ZEROENGINE_ADDRESSABLES
            if (!_viewHandleKeys.TryGetValue(viewName, out var handleKey))
            {
                return;
            }

            var handleUsedByOtherView = IsPrefabHandleUsedByOtherView(viewName, handleKey);
            var hasCachedHandle = _prefabHandles.TryGetValue(handleKey, out var handle);
            var cachedHandleIsValid = hasCachedHandle && handle.IsValid();
            var releaseDecision = UIManagerPrefabHandleReleasePolicy.Resolve(
                hasViewHandleKey: true,
                handleUsedByOtherView: handleUsedByOtherView,
                hasCachedHandle: hasCachedHandle,
                cachedHandleIsValid: cachedHandleIsValid);

            if (releaseDecision.RemoveViewHandleKey)
            {
                _viewHandleKeys.Remove(viewName);
            }

            if (releaseDecision.RemoveCachedHandle)
            {
                _prefabHandles.Remove(handleKey);
            }

            if (releaseDecision.ReleaseCachedHandle)
            {
                Addressables.Release(handle);
            }
#endif
        }

#if ZEROENGINE_ADDRESSABLES
        private bool IsPrefabHandleUsedByOtherView(string viewName, string handleKey)
        {
            foreach (var viewHandleKey in _viewHandleKeys)
            {
                if (viewHandleKey.Key != viewName && viewHandleKey.Value == handleKey)
                {
                    return true;
                }
            }

            return false;
        }
#endif

        private void ReleasePrefabHandles()
        {
#if ZEROENGINE_ADDRESSABLES
            foreach (var handle in _prefabHandles.Values)
            {
                var handleIsValid = handle.IsValid();
                var releaseDecision = UIManagerPrefabHandlesReleasePolicy.Resolve(
                    handleIsValid: handleIsValid);
                if (releaseDecision.ReleaseHandle)
                {
                    Addressables.Release(handle);
                }
            }

            _prefabHandles.Clear();
            _viewHandleKeys.Clear();
#endif
        }

        public void ReleaseSessionViews()
        {
            _sessionViewGeneration++;
            var viewNames = new List<string>(_viewInstances.Keys);
            foreach (var viewName in viewNames)
            {
                if (!_viewInstances.TryGetValue(viewName, out var view) || view == null)
                {
                    continue;
                }

                var config = view.Config;
                if (config == null)
                {
                    continue;
                }

                var releaseDecision = UIManagerSessionViewReleasePolicy.Resolve(
                    hasView: true,
                    isResident: config.lifetime == UIViewLifetime.Resident,
                    showMask: config.showMask);
                if (!releaseDecision.ReleaseView)
                {
                    continue;
                }

                if (releaseDecision.RemoveInstance)
                {
                    _viewInstances.Remove(viewName);
                }

                if (releaseDecision.RemoveFromStack)
                {
                    RemoveFromStack(view, config.layer);
                }

                if (releaseDecision.HideMask)
                {
                    RefreshMask(config.layer);
                }

                if (releaseDecision.DestroyInstance)
                {
                    DestroyViewInstance(view);
                }

                if (releaseDecision.ReleasePrefabHandle)
                {
                    ReleasePrefabHandleForView(viewName);
                }
            }

            UpdateTopView();
        }

        private bool CanContinueViewOperation(UIViewConfig config, int requestSessionViewGeneration)
        {
            return !_isDestroying
                && config != null
                && (config.lifetime == UIViewLifetime.Resident
                    || requestSessionViewGeneration == _sessionViewGeneration);
        }

        private void ReleaseSupersededOpen(string viewName, UIViewBase view)
        {
            if (_viewInstances.TryGetValue(viewName, out var registeredView)
                && ReferenceEquals(registeredView, view))
            {
                _viewInstances.Remove(viewName);
                if (view != null)
                {
                    DestroyViewInstance(view);
                }
            }

            if (view != null && view.Config != null)
            {
                if (view.Config.showMask)
                {
                    RefreshMask(view.Config.layer);
                }

                if (view.Config.pauseGame)
                {
                    RequestPause(false);
                }
            }

            ReleasePrefabHandleForView(viewName);
        }

        private async Task HandleShowMode(UIViewBase view, UIViewConfig config)
        {
            if (config.passiveOverlay) return;
            var decision = UIManagerShowActionPolicy.Resolve(config.showMode);
            if (decision.PauseVisibleLayerSiblings)
            {
                foreach (var sibling in _layerStacks[config.layer])
                {
                    if (sibling != view && sibling != null && sibling.IsVisible)
                    {
                        sibling.InternalPause();
                    }
                }
            }

            if (decision.PauseTopView && _layerStacks[config.layer].Count > 0)
            {
                var top = _layerStacks[config.layer].Peek();
                if (top != view && top != null)
                {
                    top.InternalPause();
                }
            }

            await Task.CompletedTask;
        }

        private async Task HandleCloseMode(UIViewBase view, UIViewConfig config)
        {
            var decision = UIManagerCloseActionPolicy.Resolve(
                config.lifetime,
                config.closeMode);

            if (decision.RemoveInstance
                && _viewInstances.TryGetValue(view.ViewName, out var registeredView)
                && ReferenceEquals(registeredView, view))
            {
                _viewInstances.Remove(view.ViewName);
            }

            if (decision.ReleasePrefabHandle)
            {
                ReleasePrefabHandleForView(view.ViewName);
            }

            if (decision.DestroyInstance)
            {
                DestroyViewInstance(view);
            }

            if (decision.DeactivateInstance && view != null)
            {
                view.gameObject.SetActive(false);
            }

            await Task.CompletedTask;
        }

        private static void DestroyViewInstance(UIViewBase view)
        {
            if (view != null)
            {
                UnityEngine.Object.Destroy(view.gameObject);
            }
        }

        private static void DestroyRuntimeGameObject(GameObject target)
        {
            if (target != null)
            {
                UnityEngine.Object.Destroy(target);
            }
        }

        private static GameObject CreateRuntimeGameObject(GameObject prefab, Transform parent)
        {
            return UIRuntimeObjectFactory.CreateChild(prefab, parent);
        }

        private void RemoveFromStack(UIViewBase view, UILayer layer)
        {
            if (!_layerStacks.TryGetValue(layer, out var stack))
            {
                return;
            }

            TempViewList.Clear();
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (current != view)
                {
                    TempViewList.Add(current);
                }
            }

            for (var index = TempViewList.Count - 1; index >= 0; index--)
            {
                stack.Push(TempViewList[index]);
            }

            UpdateTopView();
        }

        private void UpdateTopView()
        {
            _topView = null;
            foreach (var layer in UIManagerLayerTraversalPolicy.GetTopViewSearchOrder())
            {
                if (_layerStacks.TryGetValue(layer, out var stack) && stack.Count > 0)
                {
                    _topView = stack.Peek();
                    if (_topView && _topView.Config?.passiveOverlay == true)
                    {
                        _topView = null;
                        foreach (var candidate in stack)
                        {
                            if (!candidate || candidate.Config?.passiveOverlay == true) continue;
                            _topView = candidate;
                            break;
                        }
                        if (!_topView) continue;
                    }
                    return;
                }
            }
        }

        private void ResumeTopView(UILayer layer)
        {
            if (_layerStacks.TryGetValue(layer, out var stack) && stack.Count > 0)
            {
                var previous = stack.Peek();
                if (previous)
                {
                    previous.Focus.UsePointer(pointerInput);
                    previous.InternalResume();
                }
            }

            UpdateTopView();
            // Overlays on another layer may leave the underlying view opened rather than paused.
            if (!_topView || _topView.State != UIViewState.Opened) return;
            var focus = _topView.Focus;
            focus.UsePointer(pointerInput);
            var es = focus.Events;
            if (!focus.NavigationVisible || focus.WaitingForItem || !es) return;
            var current = es.currentSelectedGameObject;
            if (!current || !current.activeInHierarchy) _topView.RestoreFocus();
        }

        #endregion
    }
}
