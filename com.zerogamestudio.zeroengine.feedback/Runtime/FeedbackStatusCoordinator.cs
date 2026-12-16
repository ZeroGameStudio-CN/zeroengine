using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using ZGS.Analytics;
using ZeroEngine.UI.Toast;

namespace ZeroEngine.Feedback
{
    internal static class FeedbackStatusCoordinator
    {
        private const int MaxTrackedSubmissions = 64;

        private static readonly HashSet<string> CurrentSubmissions = new();
        private static readonly Queue<string> TrackedOrder = new();
        private static readonly Dictionary<string, FeedbackUiConfiguration> SubmissionConfigs = new();
        private static readonly HashSet<string> FailureNotifications = new();
        private static readonly HashSet<string> RetryNotifications = new();
        private static FeedbackUiConfiguration _configuration = new FeedbackUiConfiguration();
        private static bool _subscribed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            if (_subscribed)
            {
                FeedbackSubmissionService.UploadSucceeded -= HandleUploadSucceeded;
                FeedbackSubmissionService.UploadFailed -= HandleUploadFailed;
                FeedbackSubmissionService.StatusChanged -= HandleDeliveryState;
            }

            _subscribed = false;
            CurrentSubmissions.Clear();
            TrackedOrder.Clear();
            SubmissionConfigs.Clear();
            FailureNotifications.Clear();
            RetryNotifications.Clear();
            _configuration = new FeedbackUiConfiguration();
        }

        internal static void Configure(FeedbackUiConfiguration configuration)
        {
            _configuration = configuration ?? new FeedbackUiConfiguration();
            EnsureSubscribed();
            // Notifications belong to submissions made in this process. Restoring
            // the durable queue must not turn background delivery into a startup alert.
            // Queue processing and the receipt/history view retain their own state.
        }

        internal static void HandleSubmitting(FeedbackUiConfiguration configuration = null)
        {
            FeedbackUiConfiguration cfg = configuration ?? _configuration;
            if (cfg.UseDeliveryStatus && cfg.ShowUploadingStatus)
                Present(cfg, FeedbackTextId.Uploading);
        }

        internal static void HandleLocalResult(
            FeedbackSubmissionResult result,
            FeedbackUiConfiguration configuration = null)
        {
            EnsureSubscribed();
            FeedbackUiConfiguration cfg = configuration ?? _configuration;
            if (!result.AcceptedLocally)
            {
                Present(cfg, FeedbackTextId.UploadFailed, result.FailureCode);
                return;
            }

            if (!string.IsNullOrEmpty(result.SubmissionId))
                TrackSubmission(result.SubmissionId, cfg);
            if (cfg.ShowUploadingStatus && !cfg.UseDeliveryStatus)
                Present(cfg, FeedbackTextId.Uploading);
        }

        internal static void HandleUploadSucceeded(FeedbackUploadCompletion completion)
        {
            if (string.IsNullOrEmpty(completion.SubmissionId) ||
                !CurrentSubmissions.Contains(completion.SubmissionId))
            {
                return;
            }

            FeedbackUiConfiguration cfg = ResolveSubmissionConfig(completion.SubmissionId);
            UntrackSubmission(completion.SubmissionId);

            bool presented = TryPresent(cfg, FeedbackTextId.Uploaded);
            if (cfg.UseDeliveryStatus && presented)
                FeedbackSubmissionService.MarkSuccessNotified(completion.SubmissionId);
        }

        internal static void HandleUploadFailed(FeedbackUploadFailure failure)
        {
            if (string.IsNullOrEmpty(failure.SubmissionId) ||
                !CurrentSubmissions.Contains(failure.SubmissionId))
            {
                return;
            }

            FeedbackUiConfiguration cfg = ResolveSubmissionConfig(failure.SubmissionId);
            // A retryable attempt is still pending in the durable queue, not a failed submission.
            if (cfg.UseDeliveryStatus || failure.Retryable || !cfg.ShowUploadFailureCodes ||
                !FailureNotifications.Add(failure.SubmissionId))
            {
                return;
            }

            TryPresent(cfg, FeedbackTextId.UploadFailed, failure.FailureCode);
        }

        internal static void HandleDeliveryState(FeedbackSubmissionStatus status)
        {
            if (string.IsNullOrEmpty(status.SubmissionId) ||
                !CurrentSubmissions.Contains(status.SubmissionId))
            {
                return;
            }

            FeedbackUiConfiguration cfg = ResolveSubmissionConfig(status.SubmissionId);
            if (!cfg.UseDeliveryStatus)
                return;

            if (status.State == FeedbackDeliveryState.Received)
            {
                if (status.SuccessNotified)
                    UntrackSubmission(status.SubmissionId);
                else
                    HandleUploadSucceeded(new FeedbackUploadCompletion(status.SubmissionId));
            }
            else if (status.State == FeedbackDeliveryState.Stopped)
            {
                // Stopped is terminal for automatic delivery; release static tracking sets.
                UntrackSubmission(status.SubmissionId);
            }
            else if (status.State == FeedbackDeliveryState.Failed)
            {
                if (FailureNotifications.Add(status.SubmissionId))
                    TryPresent(cfg, FeedbackTextId.UploadFailed, status.FailureCode);
            }
            else if (status.AutomaticRetryScheduled && status.State != FeedbackDeliveryState.Uploading &&
                     status.State != FeedbackDeliveryState.Queued)
            {
                FailureNotifications.Remove(status.SubmissionId);
                if (cfg.ShowUploadingStatus && RetryNotifications.Add(status.SubmissionId))
                    TryPresent(cfg, FeedbackTextId.Retrying);
            }
        }

        internal static int TrackedSubmissionCount => CurrentSubmissions.Count;

        private static void TrackSubmission(string submissionId, FeedbackUiConfiguration cfg)
        {
            if (CurrentSubmissions.Add(submissionId))
            {
                TrackedOrder.Enqueue(submissionId);
                while (CurrentSubmissions.Count > MaxTrackedSubmissions && TrackedOrder.Count > 0)
                {
                    string oldest = TrackedOrder.Dequeue();
                    if (oldest != submissionId)
                        UntrackSubmission(oldest);
                }
            }
            SubmissionConfigs[submissionId] = cfg;
        }

        private static void UntrackSubmission(string submissionId)
        {
            CurrentSubmissions.Remove(submissionId);
            SubmissionConfigs.Remove(submissionId);
            FailureNotifications.Remove(submissionId);
            RetryNotifications.Remove(submissionId);
        }

        private static FeedbackUiConfiguration ResolveSubmissionConfig(string submissionId)
        {
            return SubmissionConfigs.TryGetValue(submissionId, out FeedbackUiConfiguration cfg) && cfg != null
                ? cfg
                : _configuration;
        }

        private static void EnsureSubscribed()
        {
            if (_subscribed)
                return;

            FeedbackSubmissionService.UploadSucceeded += HandleUploadSucceeded;
            FeedbackSubmissionService.UploadFailed += HandleUploadFailed;
            FeedbackSubmissionService.StatusChanged += HandleDeliveryState;
            _subscribed = true;
        }

        private static bool TryPresent(FeedbackUiConfiguration cfg, FeedbackTextId status, string failureCode = null)
        {
            try
            {
                Present(cfg, status, failureCode);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.Feedback] StatusPresenter({status}) threw {ex.GetType().Name}");
                return false;
            }
        }

        private static void Present(FeedbackUiConfiguration cfg, FeedbackTextId status, string failureCode = null)
        {
            string explicitLang = cfg.LanguageCodeResolver?.Invoke();
            string effectiveLang = !string.IsNullOrWhiteSpace(explicitLang)
                ? explicitLang
                : CultureInfo.CurrentUICulture.Name;

            bool codedFailure = status == FeedbackTextId.UploadFailed && cfg.ShowUploadFailureCodes;
            string text = codedFailure
                ? cfg.TextResolver?.Resolve(status)
                : FeedbackTextCatalog.Resolve(status, cfg.TextResolver, explicitLang);

            if (cfg.UseDeliveryStatus)
            {
                string resolved = cfg.TextResolver?.Resolve(status);
                text = !string.IsNullOrWhiteSpace(resolved)
                    ? resolved
                    : FeedbackTextCatalog.ResolveSubmissionStatus(status, effectiveLang);
            }

            if (codedFailure)
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    text = !string.IsNullOrWhiteSpace(explicitLang)
                        ? FeedbackTextCatalog.ResolveShortFailure(explicitLang)
                        : FeedbackTextCatalog.ResolveShortFailure(Application.systemLanguage);
                }

                string code = string.IsNullOrEmpty(failureCode) ? FeedbackFailureCodes.Unknown : failureCode;
                bool chinese = IsChineseLanguageOrText(explicitLang, text);
                text += chinese ? "（" + code + "）" : " (" + code + ")";
            }

            if (cfg.StatusPresenter != null)
            {
                cfg.StatusPresenter.Show(status, text);
                return;
            }

            if (cfg.UseDeliveryStatus)
            {
                ToastSeverity severity = status == FeedbackTextId.Uploaded ? ToastSeverity.Success :
                    status == FeedbackTextId.UploadFailed ? ToastSeverity.Error : ToastSeverity.Info;
                Toast.Show(ToastRequest.Text(text).WithGroup("feedback-submission")
                    .WithDedupe("feedback-submission").WithSeverity(severity));
                return;
            }

            switch (status)
            {
                case FeedbackTextId.Uploaded:
                    Toast.Success(text);
                    break;
                case FeedbackTextId.UploadFailed:
                    Toast.Error(text);
                    break;
                default:
                    Toast.Show(text);
                    break;
            }
        }

        private static bool IsChineseLanguageOrText(string explicitLang, string text)
        {
            if (!string.IsNullOrEmpty(text))
            {
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c >= '\u4E00' && c <= '\u9FFF')
                        return true;
                }
                return false;
            }

            if (!string.IsNullOrWhiteSpace(explicitLang))
                return explicitLang.Trim().StartsWith("zh", StringComparison.OrdinalIgnoreCase);

            return Application.systemLanguage == SystemLanguage.Chinese ||
                   Application.systemLanguage == SystemLanguage.ChineseSimplified ||
                   Application.systemLanguage == SystemLanguage.ChineseTraditional;
        }
    }
}
