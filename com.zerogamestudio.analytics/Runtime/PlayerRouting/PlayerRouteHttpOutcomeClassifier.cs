using System;

namespace ZeroEngine.PlayerRouting
{
    /// <summary>
    /// Pure C# deterministic HTTP outcome classifier shared by player-service transports
    /// (Leaderboards, Analytics, Feedback). Distinguishes confirmed edge challenges/faults
    /// from origin business rejections, 429/413 limits, and ambiguous/origin 5xx responses.
    /// </summary>
    public static class PlayerRouteHttpOutcomeClassifier
    {
        public static PlayerRouteOutcome Classify(
            bool transportFailed,
            bool timedOut,
            bool cancelled,
            int httpStatusCode,
            string contentType = null,
            string responseBody = null,
            string cfMitigatedHeader = null,
            bool hasVerifiedOriginMarker = false,
            bool hasKnownOriginCode = false,
            bool confirmedUnsent = false)
        {
            if (cancelled)
            {
                return PlayerRouteOutcome.Cancelled();
            }

            if (httpStatusCode <= 0)
            {
                if (timedOut)
                {
                    return PlayerRouteOutcome.Timeout(confirmedUnsent);
                }

                return transportFailed
                    ? PlayerRouteOutcome.TransportError(confirmedUnsent)
                    : PlayerRouteOutcome.TransportError(confirmedUnsent: false);
            }

            if (httpStatusCode >= 200 && httpStatusCode < 400)
            {
                return PlayerRouteOutcome.Succeeded(httpStatusCode);
            }

            if (httpStatusCode == 429)
            {
                return PlayerRouteOutcome.RateLimited429();
            }

            if (httpStatusCode == 413)
            {
                return PlayerRouteOutcome.PayloadTooLarge413();
            }

            if (httpStatusCode == 408)
            {
                return PlayerRouteOutcome.Timeout(confirmedUnsent: false);
            }

            if (IsCloudflareChallenge(httpStatusCode, contentType, responseBody, cfMitigatedHeader, hasVerifiedOriginMarker, hasKnownOriginCode))
            {
                return PlayerRouteOutcome.EdgeChallenge(httpStatusCode);
            }

            if (IsConfirmedEdge5xx(httpStatusCode))
            {
                bool edgeUnsent = httpStatusCode == 522
                    || httpStatusCode == 523
                    || httpStatusCode == 525
                    || httpStatusCode == 526
                    || httpStatusCode == 530;
                return PlayerRouteOutcome.EdgeFault(httpStatusCode, confirmedUnsent: edgeUnsent);
            }

            if (httpStatusCode >= 500)
            {
                return PlayerRouteOutcome.OriginOrUnknown5xx(httpStatusCode);
            }

            // 4xx (excluding 408/413/429 and edge challenge):
            // If proven to come from origin (verified header or known protocol code), treat as business rejection.
            // If non-origin HTML 403/404 from an edge/proxy, treat as edge fault.
            if (hasVerifiedOriginMarker || hasKnownOriginCode)
            {
                return PlayerRouteOutcome.BusinessRejection(httpStatusCode);
            }

            if ((httpStatusCode == 403 || httpStatusCode == 404) && IsHtmlResponse(contentType, responseBody))
            {
                return PlayerRouteOutcome.EdgeFault(httpStatusCode, confirmedUnsent: true);
            }

            return PlayerRouteOutcome.BusinessRejection(httpStatusCode);
        }

        public static bool IsHtmlResponse(string contentType, string responseBody)
        {
            if (!string.IsNullOrWhiteSpace(contentType))
            {
                string mediaType = contentType.Split(';')[0].Trim();
                if (string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (!string.IsNullOrWhiteSpace(responseBody))
            {
                string trimmed = responseBody.TrimStart();
                if (trimmed.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsCloudflareChallenge(
            int status,
            string contentType,
            string responseBody,
            string cfMitigatedHeader,
            bool hasVerifiedOriginMarker,
            bool hasKnownOriginCode)
        {
            if (hasVerifiedOriginMarker || hasKnownOriginCode)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(cfMitigatedHeader)
                && cfMitigatedHeader.IndexOf("challenge", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if ((status == 403 || status == 503) && IsHtmlResponse(contentType, responseBody))
            {
                if (string.IsNullOrEmpty(responseBody))
                {
                    return status == 403;
                }

                if (responseBody.IndexOf("Just a moment", StringComparison.OrdinalIgnoreCase) >= 0
                    || responseBody.IndexOf("cf-browser-verification", StringComparison.OrdinalIgnoreCase) >= 0
                    || responseBody.IndexOf("challenge-platform", StringComparison.OrdinalIgnoreCase) >= 0
                    || responseBody.IndexOf("Attention Required", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsConfirmedEdge5xx(int status)
        {
            return status >= 520 && status <= 530;
        }
    }
}
