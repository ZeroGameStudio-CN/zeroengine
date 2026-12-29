using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using ZeroEngine.Tweening;

#if DOTWEEN
using DG.Tweening;
#endif

namespace ZeroEngine.UI
{
    /// <summary>
    /// UI 视图基类。生命周期由 UIManager 串行驱动，动画过渡使用独立取消令牌。
    /// </summary>
    public abstract class UIViewBase : MonoBehaviour
    {
        private string _cachedViewName;
        private CancellationTokenSource _transitionCts = new();
        private CancellationToken _activeTransitionToken;
        private UIFocusScope _focus;

        /// <summary>The view and its host share one focus history and one scroll owner.</summary>
        public UIFocusScope Focus => _focus ? _focus : _focus = UIFocusScope.For(transform);
        private bool _destroyed;

        public virtual string ViewName => _cachedViewName ??= GetType().Name;
        public UIViewConfig Config { get; private set; }
        public UIViewState State { get; private set; } = UIViewState.None;
        protected UIOpenArgs OpenArgs { get; private set; }
        protected CanvasGroup CanvasGroup { get; private set; }
        protected RectTransform RectTransform { get; private set; }
        public bool IsVisible => State == UIViewState.Opened || State == UIViewState.Opening;

        [SerializeField] protected GameObject defaultSelected;

        internal void InternalInit(UIViewConfig config)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
            _destroyed = false;
            CanvasGroup = gameObject.GetOrAddComponent<CanvasGroup>();
            RectTransform = GetComponent<RectTransform>();
            Focus.Suspend();
            SetVisible(false, true);
            State = UIViewState.Created;
        }

        public virtual Task OnCreateAsync()
        {
            return Task.CompletedTask;
        }

        protected virtual void OnCreate() { }
        protected virtual void OnOpen() { }
        protected virtual void OnResume() { }
        protected virtual void OnPause() { }
        protected virtual void OnClose() { }
        protected virtual void OnViewDestroy() { }
        public virtual void Refresh() { }
        protected virtual void OnLocalizationChanged() { }

        internal async Task InternalOpenAsync(UIOpenArgs args)
        {
            if (_destroyed)
            {
                return;
            }

            args ??= new UIOpenArgs();
            OpenArgs = args;

            if (State == UIViewState.Created)
            {
                await OnCreateAsync();
                if (_destroyed)
                {
                    return;
                }

                OnCreate();
            }

            var token = BeginTransition();
            State = UIViewState.Opening;
            gameObject.SetActive(true);

            try
            {
                _activeTransitionToken = token;
                if (!args.Immediate && Config.openAnimation != UIAnimationType.None)
                {
                    await AwaitAnimationAsync(PlayOpenAnimation(token), token);
                }
                else
                {
                    SetVisible(true, true);
                }

                token.ThrowIfCancellationRequested();
                State = UIViewState.Opened;
                if (!Config.passiveOverlay) Focus.Resume();
                OnOpen();
                if (!Config.passiveOverlay) RestoreFocus();
                args.OnOpened?.Invoke();
            }
            catch (OperationCanceledException)
            {
                if (!_destroyed)
                {
                    SetVisible(false, true);
                    State = UIViewState.Closed;
                    gameObject.SetActive(false);
                }
            }
        }

        internal async Task InternalCloseAsync(UICloseArgs args)
        {
            if (_destroyed || State == UIViewState.Closed || State == UIViewState.Closing)
            {
                return;
            }

            args ??= new UICloseArgs();
            var token = BeginTransition();
            State = UIViewState.Closing;
            Focus.Suspend();
            OnClose();

            try
            {
                _activeTransitionToken = token;
                if (!args.Immediate && Config.closeAnimation != UIAnimationType.None)
                {
                    await AwaitAnimationAsync(PlayCloseAnimation(token), token);
                }
                else
                {
                    SetVisible(false, true);
                }

                token.ThrowIfCancellationRequested();
                State = UIViewState.Closed;
                gameObject.SetActive(false);
                OpenArgs?.OnClosed?.Invoke();
            }
            catch (OperationCanceledException)
            {
                if (!_destroyed)
                {
                    SetVisible(false, true);
                    State = UIViewState.Closed;
                    gameObject.SetActive(false);
                    OpenArgs?.OnClosed?.Invoke();
                }
            }
        }

        internal void InternalPause()
        {
            if (_destroyed || State != UIViewState.Opened)
            {
                return;
            }

            Focus.Suspend();
            State = UIViewState.Paused;
            OnPause();
            if (CanvasGroup != null)
            {
                CanvasGroup.interactable = false;
                CanvasGroup.blocksRaycasts = false;
            }
        }

        internal void InternalResume()
        {
            if (_destroyed || State != UIViewState.Paused)
            {
                return;
            }

            State = UIViewState.Opened;
            if (!Config.passiveOverlay) Focus.Resume();
            OnResume();
            if (CanvasGroup != null)
            {
                CanvasGroup.interactable = !Config.passiveOverlay;
                CanvasGroup.blocksRaycasts = Config.blockInput && !Config.passiveOverlay;
            }

            if (!Config.passiveOverlay) RestoreFocus();
        }

        internal void InternalDestroy()
        {
            if (_destroyed)
            {
                return;
            }

            _destroyed = true;
            if (_focus) _focus.Suspend();
            KillActiveAnimations();
            OnViewDestroy();
            State = UIViewState.None;
        }

        #region Animation

        private CancellationToken BeginTransition()
        {
            KillActiveAnimations();
            _transitionCts.Dispose();
            _transitionCts = new CancellationTokenSource();
            return _transitionCts.Token;
        }

        /// <summary>取消当前过渡；重复 open/close 或销毁时都会调用。</summary>
        protected void KillActiveAnimations()
        {
            _transitionCts.Cancel();
            transform.ZeroKillTweens();
            if (CanvasGroup != null)
            {
                CanvasGroup.ZeroKillTweens();
            }

            if (RectTransform != null)
            {
                RectTransform.ZeroKillTweens();
            }
#if DOTWEEN
            DOTween.Kill(transform);
            if (CanvasGroup != null)
            {
                DOTween.Kill(CanvasGroup);
            }

            if (RectTransform != null)
            {
                DOTween.Kill(RectTransform);
            }
#endif
        }

        private static async Task AwaitAnimationAsync(Task animation, CancellationToken token)
        {
            if (animation == null)
            {
                return;
            }

            if (animation.IsCompleted || !token.CanBeCanceled)
            {
                await animation;
                return;
            }

            var cancellation = Task.Delay(Timeout.Infinite, token);
            var completed = await Task.WhenAny(animation, cancellation);
            if (completed != animation)
            {
                throw new OperationCanceledException(token);
            }

            await animation;
        }

        protected virtual Task PlayOpenAnimation()
        {
            return PlayAnimationCore(true, _activeTransitionToken);
        }

        protected virtual Task PlayOpenAnimation(CancellationToken token)
        {
            // Calling the legacy overload keeps existing subclass overrides source compatible.
            return PlayOpenAnimation();
        }

        protected virtual Task PlayCustomOpenAnimation() => Task.CompletedTask;

        protected virtual Task PlayCustomOpenAnimation(CancellationToken token)
        {
            return PlayCustomOpenAnimation();
        }

        protected virtual Task PlayCloseAnimation()
        {
            return PlayAnimationCore(false, _activeTransitionToken);
        }

        protected virtual Task PlayCloseAnimation(CancellationToken token)
        {
            return PlayCloseAnimation();
        }

        protected virtual Task PlayCustomCloseAnimation() => Task.CompletedTask;

        protected virtual Task PlayCustomCloseAnimation(CancellationToken token)
        {
            return PlayCustomCloseAnimation();
        }

        // Open and close share the same clock and cancellation points. Keep both virtual
        // overloads above so subclasses which predate cancellation tokens are still invoked.
        private async Task PlayAnimationCore(bool opening, CancellationToken token)
        {
            if (opening) SetVisible(true, false);
            var type = opening ? Config.openAnimation : Config.closeAnimation;
            if (type == UIAnimationType.Custom)
            {
                await (opening ? PlayCustomOpenAnimation(token) : PlayCustomCloseAnimation(token));
            }
            else
            {
                var scale = type == UIAnimationType.Scale ? transform : null;
                var offset = type switch
                {
                    UIAnimationType.SlideLeft => new Vector2(-Screen.width, 0),
                    UIAnimationType.SlideRight => new Vector2(Screen.width, 0),
                    UIAnimationType.SlideTop => new Vector2(0, Screen.height),
                    UIAnimationType.SlideBottom => new Vector2(0, -Screen.height),
                    _ => Vector2.zero
                };
                bool slide = type is UIAnimationType.SlideLeft or UIAnimationType.SlideRight
                    or UIAnimationType.SlideTop or UIAnimationType.SlideBottom;
                if (scale || (slide && RectTransform) || (type == UIAnimationType.Fade && CanvasGroup))
                {
                    float duration = Mathf.Max(0f, Config.animationDuration);
                    float elapsed = 0f;
                    ApplyAnimation(type, opening, scale, offset, 0f);
                    while (elapsed < duration)
                    {
                        token.ThrowIfCancellationRequested();
                        elapsed += Mathf.Max(Time.unscaledDeltaTime, .0001f);
                        ApplyAnimation(type, opening, scale, offset, Mathf.Clamp01(elapsed / duration));
                        await Task.Yield();
                    }
                    token.ThrowIfCancellationRequested();
                    ApplyAnimation(type, opening, scale, offset, 1f);
                }
            }
            token.ThrowIfCancellationRequested();
            SetVisible(opening, true);
        }

        private void ApplyAnimation(UIAnimationType type, bool opening, Transform scale, Vector2 offset, float t)
        {
            if (type == UIAnimationType.Fade)
                CanvasGroup.alpha = opening ? t : 1f - t;
            else if (type == UIAnimationType.Scale)
            {
                float progress = t == 0f || t == 1f ? t : Mathf.Clamp01(EaseOutBack(t));
                scale.localScale = Vector3.one * (opening ? progress : 1f - progress);
            }
            else
                RectTransform.anchoredPosition = opening
                    ? Vector2.Lerp(offset, Vector2.zero, EaseOutCubic(t))
                    : Vector2.Lerp(Vector2.zero, offset, EaseOutCubic(t));
        }

        private static float EaseOutBack(float t)
        {
            return 1 + 2.70158f * Mathf.Pow(t - 1, 3) + 1.70158f * Mathf.Pow(t - 1, 2);
        }

        private static float EaseOutCubic(float t)
        {
            return 1 - Mathf.Pow(1 - t, 3);
        }

        #endregion

        #region Visibility and focus

        protected void SetVisible(bool visible, bool immediate = false)
        {
            if (CanvasGroup == null)
            {
                return;
            }

            if (immediate)
            {
                CanvasGroup.alpha = visible ? 1f : 0f;
            }

            CanvasGroup.interactable = visible && Config?.passiveOverlay != true;
            CanvasGroup.blocksRaycasts = visible && (Config == null || (Config.blockInput && !Config.passiveOverlay));
        }

        public virtual void RestoreFocus()
        {
            if (_destroyed || !gameObject.activeInHierarchy) return;
            Focus.DefaultSelection = defaultSelected ? defaultSelected.GetComponent<UnityEngine.UI.Selectable>() : null;
            Focus.Restore();
        }

        public void SaveLastSelected() => Focus.Remember();

        protected void SetSelected(GameObject go)
        {
            if (!_destroyed && go && go.TryGetComponent<UnityEngine.UI.Selectable>(out var selectable))
                Focus.Select(selectable, true);
        }

        protected void ClearSelected()
        {
            if (_focus) _focus.ClearSelection();
        }

        #endregion

        #region Public API

        /// <summary>让顶层 View 优先处理取消输入。</summary>
        public virtual bool TryHandleCancelInput()
        {
            return false;
        }

        public void Close()
        {
            UIManager.Instance?.Close(this);
        }

        public void CloseWithResult(object result)
        {
            UIManager.Instance?.Close(this, UICloseArgs.Create(result));
        }

        protected T GetData<T>()
        {
            return OpenArgs?.Data is T data ? data : default;
        }

        #endregion

        protected virtual void OnDestroy()
        {
            InternalDestroy();
            _transitionCts.Dispose();
        }
    }

#if DOTWEEN
    /// <summary>DOTween 兼容桥接。</summary>
    public static class DOTweenExtensions
    {
        public static Task AsTask(this Tween tween)
        {
            if (tween == null || tween.IsComplete())
            {
                return Task.CompletedTask;
            }

            var completion = new TaskCompletionSource<bool>();
            tween.OnComplete(() => completion.TrySetResult(true));
            tween.OnKill(() => completion.TrySetResult(false));
            return completion.Task;
        }
    }
#endif
}
