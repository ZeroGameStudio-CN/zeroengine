using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;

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
                Focus.Resume();
                OnOpen();
                RestoreFocus();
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
            Focus.Resume();
            OnResume();
            if (CanvasGroup != null)
            {
                CanvasGroup.interactable = true;
                CanvasGroup.blocksRaycasts = Config != null && Config.blockInput;
            }

            RestoreFocus();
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

            if (!token.CanBeCanceled)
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
            return PlayOpenAnimationCore(_activeTransitionToken);
        }

        protected virtual Task PlayOpenAnimation(CancellationToken token)
        {
            // Calling the legacy overload keeps existing subclass overrides source compatible.
            return PlayOpenAnimation();
        }

        private async Task PlayOpenAnimationCore(CancellationToken token)
        {
            SetVisible(true, false);
            switch (Config.openAnimation)
            {
                case UIAnimationType.Fade:
                    await AnimateFade(0f, 1f, Config.animationDuration, token);
                    break;
                case UIAnimationType.Scale:
                    await AnimateScale(Vector3.zero, Vector3.one, Config.animationDuration, token);
                    break;
                case UIAnimationType.SlideLeft:
                    await AnimateSlide(new Vector2(-Screen.width, 0), Vector2.zero, Config.animationDuration, token);
                    break;
                case UIAnimationType.SlideRight:
                    await AnimateSlide(new Vector2(Screen.width, 0), Vector2.zero, Config.animationDuration, token);
                    break;
                case UIAnimationType.SlideTop:
                    await AnimateSlide(new Vector2(0, Screen.height), Vector2.zero, Config.animationDuration, token);
                    break;
                case UIAnimationType.SlideBottom:
                    await AnimateSlide(new Vector2(0, -Screen.height), Vector2.zero, Config.animationDuration, token);
                    break;
                case UIAnimationType.Custom:
                    await PlayCustomOpenAnimation(token);
                    break;
            }

            token.ThrowIfCancellationRequested();
            SetVisible(true, true);
        }

        protected virtual Task PlayCustomOpenAnimation() => Task.CompletedTask;

        protected virtual Task PlayCustomOpenAnimation(CancellationToken token)
        {
            return PlayCustomOpenAnimation();
        }

        protected virtual Task PlayCloseAnimation()
        {
            return PlayCloseAnimationCore(_activeTransitionToken);
        }

        protected virtual Task PlayCloseAnimation(CancellationToken token)
        {
            return PlayCloseAnimation();
        }

        private async Task PlayCloseAnimationCore(CancellationToken token)
        {
            switch (Config.closeAnimation)
            {
                case UIAnimationType.Fade:
                    await AnimateFade(1f, 0f, Config.animationDuration, token);
                    break;
                case UIAnimationType.Scale:
                    await AnimateScale(Vector3.one, Vector3.zero, Config.animationDuration, token);
                    break;
                case UIAnimationType.SlideLeft:
                    await AnimateSlide(Vector2.zero, new Vector2(-Screen.width, 0), Config.animationDuration, token);
                    break;
                case UIAnimationType.SlideRight:
                    await AnimateSlide(Vector2.zero, new Vector2(Screen.width, 0), Config.animationDuration, token);
                    break;
                case UIAnimationType.SlideTop:
                    await AnimateSlide(Vector2.zero, new Vector2(0, Screen.height), Config.animationDuration, token);
                    break;
                case UIAnimationType.SlideBottom:
                    await AnimateSlide(Vector2.zero, new Vector2(0, -Screen.height), Config.animationDuration, token);
                    break;
                case UIAnimationType.Custom:
                    await PlayCustomCloseAnimation(token);
                    break;
            }

            token.ThrowIfCancellationRequested();
            SetVisible(false, true);
        }

        protected virtual Task PlayCustomCloseAnimation() => Task.CompletedTask;

        protected virtual Task PlayCustomCloseAnimation(CancellationToken token)
        {
            return PlayCustomCloseAnimation();
        }

        private async Task AnimateFade(float from, float to, float duration, CancellationToken token)
        {
            if (CanvasGroup == null)
            {
                return;
            }

            CanvasGroup.alpha = from;
            duration = Mathf.Max(0f, duration);
            if (duration <= 0f)
            {
                CanvasGroup.alpha = to;
                return;
            }

            var elapsed = 0f;
            while (elapsed < duration)
            {
                token.ThrowIfCancellationRequested();
                elapsed += Mathf.Max(Time.unscaledDeltaTime, 0.0001f);
                CanvasGroup.alpha = Mathf.Lerp(from, to, Mathf.Clamp01(elapsed / duration));
                await Task.Yield();
            }

            token.ThrowIfCancellationRequested();
            CanvasGroup.alpha = to;
        }

        private async Task AnimateScale(Vector3 from, Vector3 to, float duration, CancellationToken token)
        {
            var targetTransform = transform;
            if (targetTransform == null)
            {
                return;
            }

            targetTransform.localScale = from;
            duration = Mathf.Max(0f, duration);
            if (duration <= 0f)
            {
                targetTransform.localScale = to;
                return;
            }

            var elapsed = 0f;
            while (elapsed < duration)
            {
                token.ThrowIfCancellationRequested();
                elapsed += Mathf.Max(Time.unscaledDeltaTime, 0.0001f);
                var t = EaseOutBack(Mathf.Clamp01(elapsed / duration));
                targetTransform.localScale = Vector3.Lerp(from, to, t);
                await Task.Yield();
            }

            token.ThrowIfCancellationRequested();
            targetTransform.localScale = to;
        }

        private async Task AnimateSlide(Vector2 from, Vector2 to, float duration, CancellationToken token)
        {
            if (RectTransform == null)
            {
                return;
            }

            RectTransform.anchoredPosition = from;
            duration = Mathf.Max(0f, duration);
            if (duration <= 0f)
            {
                RectTransform.anchoredPosition = to;
                return;
            }

            var elapsed = 0f;
            while (elapsed < duration)
            {
                token.ThrowIfCancellationRequested();
                elapsed += Mathf.Max(Time.unscaledDeltaTime, 0.0001f);
                var t = EaseOutCubic(Mathf.Clamp01(elapsed / duration));
                RectTransform.anchoredPosition = Vector2.Lerp(from, to, t);
                await Task.Yield();
            }

            token.ThrowIfCancellationRequested();
            RectTransform.anchoredPosition = to;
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

            CanvasGroup.interactable = visible;
            CanvasGroup.blocksRaycasts = visible && (Config == null || Config.blockInput);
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
