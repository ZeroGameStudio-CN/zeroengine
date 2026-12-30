using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ZeroEngine.UI.Toast
{
    /// <summary>Accumulate positive amounts by key in one authored view. No global canvas or static state.</summary>
    public sealed class CountedToastLane : IToastPresenter, IDisposable
    {
        private readonly ToastManager _manager = new();
        private readonly Dictionary<string, long> _totals = new(StringComparer.Ordinal);
        private readonly ToastSettings _settings;
        private readonly ToastItemView _view;
        private readonly TMP_Text _label;
        private readonly Func<string, long, string> _format;
        private readonly Action<string> _decorate;
        private Vector2 _width;
        private float _padding;
        private bool _disposed;

        public CountedToastLane(ToastSettings settings, ToastItemView view, TMP_Text label,
            Func<string, long, string> format, Action<string> decorate = null)
        {
            if (!settings) throw new ArgumentNullException(nameof(settings));
            if (!view) throw new ArgumentNullException(nameof(view));
            if (!label) throw new ArgumentNullException(nameof(label));
            if (settings.MaxVisible != 1 || settings.DuplicatePolicy != ToastDuplicatePolicy.RefreshExisting)
                throw new ArgumentException("One visible item and RefreshExisting are required.", nameof(settings));
            _settings = settings;
            _view = view;
            _label = label;
            _format = format ?? throw new ArgumentNullException(nameof(format));
            _decorate = decorate;
            _manager.Configure(settings, null, this);
            _manager.ToastDismissed += Forget;
        }

        public int Visible => _manager.ActiveCount;
        public int Queued => _manager.QueuedCount;

        public void SetWidth(float minWidth, float maxWidth, float padding)
        {
            minWidth = Mathf.Max(0f, minWidth);
            _width = new Vector2(minWidth, Mathf.Max(minWidth, maxWidth));
            _padding = Mathf.Max(0f, padding);
            if (_view && Visible != 0) Resize(_label.text);
        }

        public ToastHandle Add(string key, string label, long amount)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CountedToastLane));
            if (amount <= 0 || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(label)) return null;
            _totals.TryGetValue(key, out long prior);
            long total = amount > long.MaxValue - prior ? long.MaxValue : prior + amount;
            string message = _format(label, total);
            if (string.IsNullOrWhiteSpace(message)) return null;
            var request = ToastRequest.Text(message).WithDedupe(key).At(_settings.DefaultAnchor);
            request.DismissOnClick = false;
            var handle = _manager.Show(request);
            if (handle != null && !handle.IsDismissed) _totals[key] = total;
            return handle;
        }

        public void Clear()
        {
            if (Visible != 0 || Queued != 0) _manager.ClearAll();
            _totals.Clear();
        }

        private void Resize(string text)
        {
            if (_width.y <= 0f) return;
            float width = Mathf.Clamp(_label.GetPreferredValues(text).x + _padding, _width.x, _width.y);
            ((RectTransform)_view.transform).SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        }

        private void Present(ToastHandle handle, string text, ToastStyle style, ToastAnimationTimings timings)
        {
            _decorate?.Invoke(handle.Request.DedupeKey);
            Resize(text);
            _view.gameObject.SetActive(true);
            _view.Show(handle, text, style, timings);
        }

        void IToastPresenter.ShowToast(ToastHandle handle, string text, ToastStyle style, ToastAnimationTimings timings)
            => Present(handle, text, style, timings);

        void IToastPresenter.RefreshToast(ToastHandle handle, string text, ToastStyle style, ToastAnimationTimings timings)
        {
            timings.fadeInSeconds = 0;
            Present(handle, text, style, timings);
        }

        private void Forget(ToastHandle handle, ToastDismissReason _) => _totals.Remove(handle.Request.DedupeKey);
        void IToastPresenter.RepositionToast(ToastHandle handle, int index, float spacing) { }
        void IToastPresenter.DismissToast(ToastHandle handle, ToastDismissReason reason) => Hide();
        void IToastPresenter.ClearAll() => Hide();

        private void Hide()
        {
            if (_view) _view.gameObject.SetActive(false);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
            _manager.ToastDismissed -= Forget;
        }
    }
}
