using System;
using UnityEngine.Networking;
using ZeroEngine.PlayerRouting;

namespace ZGS.Analytics
{
    internal static class AnalyticsRouteAdapter
    {
        internal const string ServiceName = "analytics";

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

            selection = selector.Select(ServiceName, operation, replayPolicy);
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

        internal static PlayerRouteOutcome ClassifyRequest(
            UnityWebRequest request,
            bool timedOut = false,
            bool confirmedUnsent = false)
        {
            if (request == null)
            {
                return PlayerRouteOutcome.TransportError(confirmedUnsent: true);
            }

            int status = (int)request.responseCode;
            bool isTimeout = timedOut ||
                (request.error != null &&
                 (request.error.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                  request.error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0));
            bool failed = request.result != UnityWebRequest.Result.Success;
            string contentType = request.GetResponseHeader("Content-Type");
            string cfMitigated = request.GetResponseHeader("cf-mitigated");
            string body = null;
            try { body = request.downloadHandler?.text; } catch (Exception) { }
            if (body != null && body.Length > 2048)
            {
                body = body.Substring(0, 2048);
            }

            return PlayerRouteHttpOutcomeClassifier.Classify(
                transportFailed: failed,
                timedOut: isTimeout,
                cancelled: false,
                httpStatusCode: status,
                contentType: contentType,
                responseBody: body,
                cfMitigatedHeader: cfMitigated,
                hasVerifiedOriginMarker: false,
                hasKnownOriginCode: false,
                confirmedUnsent: confirmedUnsent);
        }

        internal static bool IsHtmlResponse(UnityWebRequest request)
        {
            if (request == null)
            {
                return false;
            }

            string contentType = request.GetResponseHeader("Content-Type");
            string body = null;
            try { body = request.downloadHandler?.text; } catch (Exception) { }
            if (body != null && body.Length > 512)
            {
                body = body.Substring(0, 512);
            }

            return PlayerRouteHttpOutcomeClassifier.IsHtmlResponse(contentType, body);
        }
    }
}
