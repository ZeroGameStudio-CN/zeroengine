using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZGS.Analytics
{
    internal static class AnalyticsRouteAdapter
    {
        internal const string ServiceName = "analytics";
        internal const string EventsServiceName = "events";
        internal const string UploadControlServiceName = "upload_control";
        internal const string UploadLegacyServiceName = "upload_legacy";
        internal const string UploadDataServiceName = "upload_data";

        internal static Task<PlayerRouteHttpResponse> StartHttpTask(
            PlayerRouteHttpRequestSpec spec,
            CancellationToken cancellationToken = default)
        {
            if (spec == null)
            {
                throw new ArgumentNullException(nameof(spec));
            }

            if (spec.Mode == PlayerRouteMode.Routed && spec.SelectorOverride == null)
            {
                spec.SelectorOverride = AnalyticsConfig.RouteSelectorOverride;
                spec.UseHubSelectorWhenOverrideIsNull = true;
            }

            return UnityPlayerRouteHttpExecutor.ExecuteAsync(spec, cancellationToken);
        }

        internal static PlayerRouteHttpResponse ReadCompletedHttpTask(
            Task<PlayerRouteHttpResponse> task,
            string logicalUrl)
        {
            if (task != null && !task.IsCanceled && !task.IsFaulted)
            {
                return task.GetAwaiter().GetResult();
            }

            string reason = task == null
                ? "task_null"
                : task.IsCanceled
                    ? "request_canceled"
                    : task.Exception?.GetBaseException().GetType().Name ?? "executor_faulted";
            var fallback = new PlayerRouteHttpAttemptSnapshot(
                UnityWebRequest.Result.ConnectionError,
                0,
                error: reason,
                teardownAborted: task != null && task.IsCanceled,
                requestCreationFailed: task != null && task.IsFaulted,
                requestCreationExceptionType: task != null && task.IsFaulted ? reason : null,
                resolvedUrl: logicalUrl);
            return new PlayerRouteHttpResponse(fallback, PlayerRouteOutcome.Cancelled(), default, attemptsMade: 0);
        }

        internal static IEnumerator ExecuteCoroutine(
            PlayerRouteHttpRequestSpec spec,
            Action<PlayerRouteHttpResponse> onComplete,
            CancellationToken cancellationToken = default)
        {
            Task<PlayerRouteHttpResponse> task = StartHttpTask(spec, cancellationToken);
            while (!task.IsCompleted)
            {
                yield return null;
            }

            onComplete?.Invoke(ReadCompletedHttpTask(task, spec.LogicalUrl));
        }

        internal static bool IsHtmlResponse(PlayerRouteHttpResponse response)
        {
            if (response == null)
            {
                return false;
            }

            string body = response.BodyText;
            if (body != null && body.Length > 512)
            {
                body = body.Substring(0, 512);
            }

            return PlayerRouteHttpOutcomeClassifier.IsHtmlResponse(response.GetHeader("Content-Type"), body);
        }

        internal static string SelectAndResolveUrl(
            string logicalUrl,
            string operation,
            PlayerRouteReplayPolicy replayPolicy,
            out PlayerRouteSelection selection)
        {
            selection = default;
            PlayerRouteSelector selector = AnalyticsConfig.RouteSelector;
            if (selector == null || string.IsNullOrWhiteSpace(logicalUrl))
            {
                return logicalUrl;
            }

            if (!Uri.TryCreate(logicalUrl, UriKind.Absolute, out Uri uri) ||
                !selector.Endpoints.IsAllowedLogicalUri(uri))
            {
                return logicalUrl;
            }

            selection = selector.Select(PlayerRoutingHub.BuildServiceKey(ServiceName), operation, replayPolicy);
            return selector.TryRewriteUri(uri, selection, out Uri rewritten)
                ? rewritten.AbsoluteUri
                : logicalUrl;
        }

        internal static string RewriteForSelection(string logicalUrl, PlayerRouteSelection selection)
        {
            PlayerRouteSelector selector = AnalyticsConfig.RouteSelector;
            if (selector == null || !selection.IsValid || string.IsNullOrWhiteSpace(logicalUrl))
            {
                return logicalUrl;
            }

            if (Uri.TryCreate(logicalUrl, UriKind.Absolute, out Uri uri) &&
                selector.TryRewriteUri(uri, selection, out Uri rewritten))
            {
                return rewritten.AbsoluteUri;
            }

            return logicalUrl;
        }

        internal static void ReportOutcome(PlayerRouteSelection selection, PlayerRouteOutcome outcome)
        {
            PlayerRouteSelector selector = AnalyticsConfig.RouteSelector;
            if (selector == null || !selection.IsValid)
            {
                return;
            }

            selector.Report(selection, outcome);
        }

        internal static bool TryFailover(
            PlayerRouteSelection selection,
            PlayerRouteOutcome outcome,
            TimeSpan remainingBudget,
            out PlayerRouteSelection nextSelection)
        {
            nextSelection = default;
            PlayerRouteSelector selector = AnalyticsConfig.RouteSelector;
            if (selector == null || !selection.IsValid)
            {
                return false;
            }

            return selector.TryFailover(selection, outcome, remainingBudget, out nextSelection);
        }
    }
}
