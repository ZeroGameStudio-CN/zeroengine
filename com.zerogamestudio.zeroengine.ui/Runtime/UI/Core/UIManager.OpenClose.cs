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
        #region Open and close

        public Task<UIViewBase> OpenAsync(string viewName, UIOpenArgs args = null)
        {
            return OpenAsync(viewName, args, _sessionViewGeneration);
        }

        private async Task<UIViewBase> OpenAsync(
            string viewName,
            UIOpenArgs args,
            int requestSessionViewGeneration)
        {
            if (string.IsNullOrWhiteSpace(viewName) || _isDestroying)
            {
                return null;
            }

            if (_pendingCloseTasks.TryGetValue(viewName, out var pendingClose))
            {
                try
                {
                    await pendingClose.Completion.Task;
                }
                catch
                {
                    // The next open still owns an independent recovery attempt.
                }

                return await OpenAsync(viewName, args, requestSessionViewGeneration);
            }

            var isImplicitRequest = args == null;
            if (_pendingOpenTasks.TryGetValue(viewName, out var pendingRequest))
            {
                if (isImplicitRequest
                    && pendingRequest.AcceptsImplicitJoin
                    && pendingRequest.SessionViewGeneration == requestSessionViewGeneration)
                {
                    return await pendingRequest.Completion.Task;
                }

                try
                {
                    await pendingRequest.Completion.Task;
                }
                catch
                {
                    // Explicit arguments must get their own serialized attempt.
                }

                return await OpenAsync(viewName, args, requestSessionViewGeneration);
            }

            var currentRequest = new PendingOpenRequest(isImplicitRequest, requestSessionViewGeneration);
            _pendingOpenTasks[viewName] = currentRequest;
            _ = CompleteOpenAsync();
            return await currentRequest.Completion.Task;

            async Task CompleteOpenAsync()
            {
                try
                {
                    currentRequest.Completion.TrySetResult(await OpenCoreAsync());
                }
                catch (Exception exception)
                {
                    currentRequest.Completion.TrySetException(exception);
                }
                finally
                {
                    if (_pendingOpenTasks.TryGetValue(viewName, out var registeredRequest)
                        && ReferenceEquals(registeredRequest, currentRequest))
                    {
                        _pendingOpenTasks.Remove(viewName);
                    }
                }
            }

            async Task<UIViewBase> OpenCoreAsync()
            {
                args ??= new UIOpenArgs();
                if (!_viewConfigs.TryGetValue(viewName, out var config) || config == null)
                {
                    LogUIManager(UIManagerLogPolicy.ViewConfigNotFound(viewName));
                    return null;
                }

                if (!CanContinueViewOperation(config, requestSessionViewGeneration))
                {
                    return null;
                }

                var isSingletonRequest = config.showMode == UIShowMode.Singleton;
                if (isSingletonRequest && _viewInstances.TryGetValue(viewName, out var existing) && existing != null)
                {
                    var openRequestDecision = UIManagerOpenRequestPolicy.Resolve(
                        config.showMode,
                        hasExistingInstance: true,
                        existingInstanceVisible: existing.IsVisible);
                    if (openRequestDecision.ReturnExistingVisibleSingleton)
                    {
                        LogUIManager(UIManagerLogPolicy.SingletonViewAlreadyOpen(viewName));
                        return existing;
                    }
                }

                var view = await GetOrCreateViewAsync(viewName, config, requestSessionViewGeneration);
                if (view == null)
                {
                    return null;
                }

                if (!CanContinueViewOperation(config, requestSessionViewGeneration))
                {
                    ReleaseSupersededOpen(viewName, view);
                    return null;
                }

                await HandleShowMode(view, config);
                if (!CanContinueViewOperation(config, requestSessionViewGeneration))
                {
                    ReleaseSupersededOpen(viewName, view);
                    return null;
                }

                // Cached views retain their old sibling position; raise them before aligning the modal mask.
                view.transform.SetAsLastSibling();

                var modalSideEffectDecision = UIManagerModalSideEffectPolicy.Resolve(
                    showMask: config.showMask,
                    pauseGame: config.pauseGame);

                if (modalSideEffectDecision.ShowMask)
                {
                    ShowMask(config.layer, config.maskColor, config.maskClickClose ? () => Close(view) : null, view);
                }

                if (modalSideEffectDecision.PauseGame)
                {
                    RequestPause(true);
                }

                if (!config.passiveOverlay && _topView && _topView != view) _topView.Focus.Remember();
                view.Focus.UsePointer(pointerInput);
                await view.InternalOpenAsync(args);
                if (view == null
                    || !view.IsVisible
                    || !CanContinueViewOperation(config, requestSessionViewGeneration))
                {
                    ReleaseSupersededOpen(viewName, view);
                    return null;
                }

                if (!_layerStacks[config.layer].Contains(view))
                {
                    _layerStacks[config.layer].Push(view);
                }

                if (!config.passiveOverlay) _topView = view;
                view.Focus.UsePointer(pointerInput);
                OnViewOpened?.Invoke(viewName);
                LogInfo($"Opened: {viewName}");
                return view;
            }
        }

        public async Task<T> OpenAsync<T>(UIOpenArgs args = null) where T : UIViewBase
        {
            var view = await OpenAsync(ViewNameCache<T>.Name, args);
            return view as T;
        }

        public void Open(string viewName, UIOpenArgs args = null)
        {
            _ = OpenAsync(viewName, args);
        }

        public void Open<T>(UIOpenArgs args = null) where T : UIViewBase
        {
            _ = OpenAsync<T>(args);
        }

        public async Task CloseAsync(string viewName, UICloseArgs args = null)
        {
            await QueueCloseAsync(viewName, null, args);
        }

        public async Task CloseAsync(UIViewBase view, UICloseArgs args = null)
        {
            if (view != null)
            {
                await QueueCloseAsync(view.ViewName, view, args);
            }
        }

        private async Task QueueCloseAsync(string viewName, UIViewBase requestedView, UICloseArgs args)
        {
            if (string.IsNullOrWhiteSpace(viewName) || _isDestroying)
            {
                return;
            }

            if (_pendingCloseTasks.TryGetValue(viewName, out var pendingRequest))
            {
                await pendingRequest.Completion.Task;
                return;
            }

            var currentRequest = new PendingCloseRequest();
            _pendingCloseTasks[viewName] = currentRequest;
            _ = CompleteCloseAsync();
            await currentRequest.Completion.Task;

            async Task CompleteCloseAsync()
            {
                try
                {
                    if (_pendingOpenTasks.TryGetValue(viewName, out var pendingOpen))
                    {
                        try
                        {
                            await pendingOpen.Completion.Task;
                        }
                        catch
                        {
                            // Resolve the final registered instance even after a failed open.
                        }
                    }

                    var targetView = requestedView;
                    if (targetView == null && !_viewInstances.TryGetValue(viewName, out targetView))
                    {
                        LogUIManager(UIManagerLogPolicy.ViewNotFound(viewName));
                        currentRequest.Completion.TrySetResult(true);
                        return;
                    }

                    await CloseCoreAsync(targetView, args);
                    currentRequest.Completion.TrySetResult(true);
                }
                catch (Exception exception)
                {
                    currentRequest.Completion.TrySetException(exception);
                }
                finally
                {
                    if (_pendingCloseTasks.TryGetValue(viewName, out var registeredRequest)
                        && ReferenceEquals(registeredRequest, currentRequest))
                    {
                        _pendingCloseTasks.Remove(viewName);
                    }
                }
            }
        }

        private async Task CloseCoreAsync(UIViewBase view, UICloseArgs args)
        {
            if (view == null)
            {
                return;
            }

            args ??= new UICloseArgs();
            if (!view.IsVisible && view.State != UIViewState.Paused && !args.Force)
            {
                return;
            }

            var viewName = view.ViewName;
            var config = view.Config;
            if (config == null)
            {
                return;
            }

            var requestSessionViewGeneration = _sessionViewGeneration;
            await view.InternalCloseAsync(args);
            if (view == null || !CanContinueViewOperation(config, requestSessionViewGeneration))
            {
                return;
            }

            RemoveFromStack(view, config.layer);
            var modalSideEffectDecision = UIManagerModalSideEffectPolicy.Resolve(
                showMask: config.showMask,
                pauseGame: config.pauseGame);
            if (modalSideEffectDecision.HideMask)
            {
                RefreshMask(config.layer);
            }

            if (modalSideEffectDecision.ResumeGame)
            {
                RequestPause(false);
            }

            await HandleCloseMode(view, config);
            ResumeTopView(config.layer);

            OnViewClosed?.Invoke(viewName);
            LogInfo($"Closed: {viewName}");
        }

        public async Task CloseAsync<T>(UICloseArgs args = null) where T : UIViewBase
        {
            await CloseAsync(ViewNameCache<T>.Name, args);
        }

        public void Close(string viewName, UICloseArgs args = null)
        {
            _ = CloseAsync(viewName, args);
        }

        public void Close(UIViewBase view, UICloseArgs args = null)
        {
            _ = CloseAsync(view, args);
        }

        public void Close<T>(UICloseArgs args = null) where T : UIViewBase
        {
            _ = CloseAsync<T>(args);
        }

        public void CloseTop()
        {
            var topView = _topView;
            var closeTopDecision = UIManagerCloseTopPolicy.Resolve(
                hasTopView: topView != null,
                allowEscClose: topView != null && topView.Config != null && topView.Config.allowESCClose);
            if (closeTopDecision.CloseTopView)
            {
                Close(topView);
            }
        }

        public async Task CloseAllAsync(UILayer? layer = null)
        {
            if (layer.HasValue)
            {
                var stack = _layerStacks[layer.Value];
                while (stack.Count > 0)
                {
                    await CloseAsync(stack.Peek(), UICloseArgs.Create());
                }

                return;
            }

            foreach (var pair in _layerStacks)
            {
                while (pair.Value.Count > 0)
                {
                    await CloseAsync(pair.Value.Peek(), UICloseArgs.Create());
                }
            }
        }

        public void CloseAll(UILayer? layer = null)
        {
            _ = CloseAllAsync(layer);
        }

        #endregion
    }
}
