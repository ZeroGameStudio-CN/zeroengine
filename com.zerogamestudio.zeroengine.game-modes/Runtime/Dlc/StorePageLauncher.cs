using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

#nullable enable

namespace ZeroEngine.Dlc
{
    public enum StorePageKind : byte
    {
        StorePage = 0,
        Wishlist = 1,
        DlcPage = 2,
        PublisherPage = 3
    }

    public enum StorePlatformKind : byte
    {
        Auto = 0,
        Steam = 1,
        Epic = 2,
        PlayStation = 3,
        Xbox = 4,
        Nintendo = 5,
        AppStore = 6,
        GooglePlay = 7,
        Web = 8
    }

    public enum StorePageLaunchMethod : byte
    {
        None = 0,
        NativeOverlay = 1,
        ExternalBrowser = 2
    }

    public readonly struct StorePageTarget
    {
        public StorePageTarget(
            uint steamAppId,
            string? fallbackHttpsUrl,
            StorePageKind kind = StorePageKind.StorePage,
            StorePlatformKind platform = StorePlatformKind.Auto,
            string? utmSource = null,
            string? utmCampaign = null)
        {
            SteamAppId = steamAppId;
            FallbackHttpsUrl = fallbackHttpsUrl != null ? fallbackHttpsUrl.Trim() : string.Empty;
            Kind = kind;
            Platform = platform;
            UtmSource = utmSource != null ? utmSource.Trim() : string.Empty;
            UtmCampaign = utmCampaign != null ? utmCampaign.Trim() : string.Empty;
        }

        public uint SteamAppId { get; }
        public string FallbackHttpsUrl { get; }
        public StorePageKind Kind { get; }
        public StorePlatformKind Platform { get; }
        public string UtmSource { get; }
        public string UtmCampaign { get; }

        public static StorePageTarget ForSteamApp(
            uint appId,
            StorePageKind kind = StorePageKind.StorePage,
            string? utmSource = null,
            string? utmCampaign = null)
        {
            string url = appId > 0u
                ? $"https://store.steampowered.com/app/{appId.ToString(CultureInfo.InvariantCulture)}/"
                : string.Empty;
            return new StorePageTarget(appId, url, kind, StorePlatformKind.Steam, utmSource, utmCampaign);
        }

        public static StorePageTarget ForWebUrl(
            string httpsUrl,
            StorePageKind kind = StorePageKind.StorePage,
            StorePlatformKind platform = StorePlatformKind.Web,
            string? utmSource = null,
            string? utmCampaign = null)
        {
            return new StorePageTarget(0u, httpsUrl, kind, platform, utmSource, utmCampaign);
        }
    }

    public readonly struct StorePageLaunchResult
    {
        public StorePageLaunchResult(
            bool succeeded,
            StorePageLaunchMethod method,
            string resolvedUrl,
            string failureReason = "")
        {
            Succeeded = succeeded;
            Method = method;
            ResolvedUrl = resolvedUrl ?? string.Empty;
            FailureReason = failureReason ?? string.Empty;
        }

        public bool Succeeded { get; }
        public StorePageLaunchMethod Method { get; }
        public string ResolvedUrl { get; }
        public string FailureReason { get; }

        public static StorePageLaunchResult Fail(string reason) =>
            new StorePageLaunchResult(false, StorePageLaunchMethod.None, string.Empty, reason);
    }

    public interface IStorePageOverlayProvider
    {
        StorePlatformKind Platform { get; }
        bool IsAvailable { get; }
        bool TryOpenOverlay(in StorePageTarget target);
    }

    public interface IStorePageUrlOpener
    {
        bool TryOpenUrl(string validatedHttpsUrl);
    }

    public static class StorePageUrlValidator
    {
        public const int MaxUrlLength = 1024;

        public static bool TryBuildValidatedHttpsUrl(
            in StorePageTarget target,
            out string normalizedUrl,
            out string error,
            IReadOnlyCollection<string>? allowedHosts = null)
        {
            normalizedUrl = string.Empty;
            error = string.Empty;

            string raw = !string.IsNullOrWhiteSpace(target.FallbackHttpsUrl)
                ? target.FallbackHttpsUrl
                : target.SteamAppId > 0u
                    ? $"https://store.steampowered.com/app/{target.SteamAppId.ToString(CultureInfo.InvariantCulture)}/"
                    : string.Empty;

            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "Store URL is empty.";
                return false;
            }

            if (raw.Length > MaxUrlLength)
            {
                error = "Store URL exceeds maximum length.";
                return false;
            }

            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (char.IsControl(ch) || char.IsWhiteSpace(ch))
                {
                    error = "Store URL contains invalid control or whitespace characters.";
                    return false;
                }
            }

            if (!Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri) || uri == null)
            {
                error = "Store URL is malformed.";
                return false;
            }

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = "Only HTTPS store URLs are permitted.";
                return false;
            }

            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                error = "Store URL must not contain user credentials.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(uri.Host))
            {
                error = "Store URL host is missing.";
                return false;
            }

            if (allowedHosts != null && allowedHosts.Count > 0)
            {
                bool matched = false;
                foreach (string allowed in allowedHosts)
                {
                    if (!string.IsNullOrWhiteSpace(allowed)
                        && string.Equals(uri.Host, allowed.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        matched = true;
                        break;
                    }
                }
                if (!matched)
                {
                    error = $"Store host '{uri.Host}' is not in the configured allowlist.";
                    return false;
                }
            }

            string result = uri.AbsoluteUri;
            bool hasUtmSource = !string.IsNullOrWhiteSpace(target.UtmSource);
            bool hasUtmCampaign = !string.IsNullOrWhiteSpace(target.UtmCampaign);
            if (hasUtmSource || hasUtmCampaign)
            {
                var sb = new StringBuilder(result);
                char sep = result.IndexOf('?') >= 0 ? '&' : '?';
                if (hasUtmSource)
                {
                    sb.Append(sep).Append("utm_source=").Append(Uri.EscapeDataString(target.UtmSource));
                    sep = '&';
                }
                if (hasUtmCampaign)
                {
                    sb.Append(sep).Append("utm_campaign=").Append(Uri.EscapeDataString(target.UtmCampaign));
                }
                result = sb.ToString();
                if (result.Length > MaxUrlLength)
                {
                    error = "Store URL with tracking parameters exceeds maximum length.";
                    return false;
                }
            }

            normalizedUrl = result;
            return true;
        }
    }

#if UNITY_5_3_OR_NEWER
    public sealed class UnityStorePageUrlOpener : IStorePageUrlOpener
    {
        public static readonly UnityStorePageUrlOpener Shared = new UnityStorePageUrlOpener();

        public bool TryOpenUrl(string validatedHttpsUrl)
        {
            if (string.IsNullOrWhiteSpace(validatedHttpsUrl))
                return false;
            try
            {
                UnityEngine.Application.OpenURL(validatedHttpsUrl);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
#endif

    /// <summary>
    /// Cross-platform store page and wishlist launcher.
    /// Prefers a registered native platform overlay (e.g. Steam Overlay) when available,
    /// and automatically falls back to a strictly validated HTTPS external browser URL.
    /// </summary>
    public sealed class StorePageLauncher
    {
        private readonly List<IStorePageOverlayProvider> _overlayProviders = new List<IStorePageOverlayProvider>();
        private readonly IStorePageUrlOpener? _urlOpener;
        private readonly IReadOnlyCollection<string>? _allowedHosts;

        public StorePageLauncher(
            IEnumerable<IStorePageOverlayProvider>? overlayProviders = null,
            IStorePageUrlOpener? urlOpener = null,
            IReadOnlyCollection<string>? allowedHosts = null)
        {
            if (overlayProviders != null)
            {
                foreach (IStorePageOverlayProvider provider in overlayProviders)
                {
                    if (provider != null)
                        _overlayProviders.Add(provider);
                }
            }

#if UNITY_5_3_OR_NEWER
            _urlOpener = urlOpener ?? UnityStorePageUrlOpener.Shared;
#else
            _urlOpener = urlOpener;
#endif
            _allowedHosts = allowedHosts;
        }

        public void RegisterOverlayProvider(IStorePageOverlayProvider provider)
        {
            if (provider == null)
                throw new ArgumentNullException(nameof(provider));
            if (!_overlayProviders.Contains(provider))
                _overlayProviders.Add(provider);
        }

        public StorePageLaunchResult Launch(in StorePageTarget target)
        {
            bool urlValid = StorePageUrlValidator.TryBuildValidatedHttpsUrl(
                in target,
                out string validatedUrl,
                out string urlError,
                _allowedHosts);

            for (int i = 0; i < _overlayProviders.Count; i++)
            {
                IStorePageOverlayProvider provider = _overlayProviders[i];
                if (target.Platform != StorePlatformKind.Auto && provider.Platform != target.Platform)
                    continue;

                try
                {
                    if (provider.IsAvailable && provider.TryOpenOverlay(in target))
                    {
                        return new StorePageLaunchResult(
                            true,
                            StorePageLaunchMethod.NativeOverlay,
                            urlValid ? validatedUrl : string.Empty);
                    }
                }
                catch
                {
                    // Fall through to remaining overlay providers or safe HTTPS browser fallback.
                }
            }

            if (!urlValid)
                return StorePageLaunchResult.Fail(urlError);

            if (_urlOpener == null)
                return StorePageLaunchResult.Fail("No external URL opener configured.");

            try
            {
                if (_urlOpener.TryOpenUrl(validatedUrl))
                    return new StorePageLaunchResult(true, StorePageLaunchMethod.ExternalBrowser, validatedUrl);
                return StorePageLaunchResult.Fail("External URL opener returned false.");
            }
            catch (Exception ex)
            {
                return StorePageLaunchResult.Fail(ex.Message);
            }
        }
    }
}
