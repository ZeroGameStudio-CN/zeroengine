using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Scripting;

namespace ZeroEngine.PlayerRouting.Unity
{
    /// <summary>
    /// Single process-wide dual-entry routing hub shared by all ZeroEngine player services
    /// (Analytics Events, Feedback/Crash Upload control plane, Leaderboards).
    /// Owns the canonical ZeroEnginePlayerRoutingConfig loading, environment+serviceKey isolation,
    /// legacy config read-only migration + conflict detection, Domain Reload reset, and
    /// lifecycle network-change notifications.
    /// </summary>
    [Preserve]
    public static class PlayerRoutingHub
    {
        private static readonly object Sync = new object();

        private static bool _isAutomationIsolated;
        private static bool _started;
        private static bool _resourcesAttempted;
        private static bool _isConfiguredFromAsset;
        private static bool _hasAuthoritativeAsset;
        private static bool _isDisabledByAsset;
        private static string _environment = PlayerRouteEnvironment.DefaultEnvironment;
        private static PlayerRouteSelector _selector;
        private static string _legacyConflictMessage;
        private static long _networkChangeNotificationCount;
        internal static Func<string, ZeroEnginePlayerRoutingConfig> _resourceLoaderOverride;

        public static bool IsAutomationIsolated
        {
            get
            {
                lock (Sync)
                {
                    return _isAutomationIsolated;
                }
            }
        }

        public static bool IsConfiguredFromAsset
        {
            get
            {
                lock (Sync)
                {
                    return _isConfiguredFromAsset;
                }
            }
        }

        public static bool IsDisabledByAsset
        {
            get
            {
                lock (Sync)
                {
                    return _isDisabledByAsset;
                }
            }
        }

        public static string CurrentEnvironment
        {
            get
            {
                lock (Sync)
                {
                    return _environment;
                }
            }
        }

        public static bool HasLegacyOriginConflict
        {
            get
            {
                lock (Sync)
                {
                    return !string.IsNullOrEmpty(_legacyConflictMessage);
                }
            }
        }

        public static string LegacyConflictMessage
        {
            get
            {
                lock (Sync)
                {
                    return _legacyConflictMessage;
                }
            }
        }

        public static long NetworkChangeNotificationCount
        {
            get
            {
                lock (Sync)
                {
                    return _networkChangeNotificationCount;
                }
            }
        }

        public static string BuildServiceKey(string service, string environmentOverride = null)
        {
            string env = string.IsNullOrWhiteSpace(environmentOverride) ? CurrentEnvironment : environmentOverride;
            return PlayerRouteEnvironment.BuildServiceKey(env, service);
        }

        /// <summary>
        /// Isolates automated tests from loading production Resources or spawning lifecycle observers.
        /// Call from AfterAssembliesLoaded before SDK initialization.
        /// </summary>
        public static void DisableForAutomation()
        {
            lock (Sync)
            {
                if (_started)
                {
                    throw new InvalidOperationException("PlayerRouting isolation must precede initialization.");
                }

                _isAutomationIsolated = true;
                _selector = null;
                _isConfiguredFromAsset = false;
                _hasAuthoritativeAsset = false;
                _isDisabledByAsset = false;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            ResetForReload();
        }

        internal static void ResetForReload()
        {
            PlayerRoutingLifecycleObserver.DestroyIfExists();
            lock (Sync)
            {
                _isAutomationIsolated = false;
                _started = false;
                _resourcesAttempted = false;
                _isConfiguredFromAsset = false;
                _hasAuthoritativeAsset = false;
                _isDisabledByAsset = false;
                _environment = PlayerRouteEnvironment.DefaultEnvironment;
                _selector = null;
                _legacyConflictMessage = null;
                _networkChangeNotificationCount = 0;
                _resourceLoaderOverride = null;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void AutoInitialize()
        {
            PlayerRoutingMainThreadDispatcher.EnsureInitializedOnMainThread();
            bool isolated;
            lock (Sync)
            {
                _started = true;
                isolated = _isAutomationIsolated;
            }

            if (isolated)
            {
                return;
            }

            TryLoadFromResources(ZeroEnginePlayerRoutingConfig.DefaultResourcePath);
        }

        /// <summary>
        /// Returns the single process-wide PlayerRouteSelector, lazily initializing from
        /// Resources/ZeroEnginePlayerRoutingConfig in PlayMode/Player if not yet loaded.
        /// </summary>
        public static PlayerRouteSelector GetSelector()
        {
            bool shouldLazyLoad;
            lock (Sync)
            {
                if (_isAutomationIsolated)
                {
                    return null;
                }

                if (_selector != null || _resourcesAttempted)
                {
                    return _selector;
                }

                shouldLazyLoad = Application.isPlaying;
            }

            if (shouldLazyLoad)
            {
                TryLoadFromResources(ZeroEnginePlayerRoutingConfig.DefaultResourcePath);
            }

            lock (Sync)
            {
                return _isAutomationIsolated ? null : _selector;
            }
        }

        /// <summary>
        /// Explicitly loads a ZeroEnginePlayerRoutingConfig asset from Resources and installs it
        /// as the authoritative process-wide selector.
        /// </summary>
        public static bool TryLoadFromResources(string resourcePath = ZeroEnginePlayerRoutingConfig.DefaultResourcePath)
        {
            if (IsAutomationIsolated)
            {
                return false;
            }

            string path = string.IsNullOrWhiteSpace(resourcePath)
                ? ZeroEnginePlayerRoutingConfig.DefaultResourcePath
                : resourcePath.Trim();

            Func<string, ZeroEnginePlayerRoutingConfig> loader;
            lock (Sync)
            {
                loader = _resourceLoaderOverride;
            }

            ZeroEnginePlayerRoutingConfig config = loader != null
                ? loader(path)
                : Resources.Load<ZeroEnginePlayerRoutingConfig>(path);

            // Only mark default-resource lookup completed when probing the canonical default path,
            // so a failed custom-path probe can never suppress loading a disabled default asset.
            if (string.Equals(path, ZeroEnginePlayerRoutingConfig.DefaultResourcePath, StringComparison.Ordinal))
            {
                lock (Sync)
                {
                    _resourcesAttempted = true;
                }
            }

            if (config == null)
            {
                return false;
            }

            return TryApplyConfigAsset(config, out _);
        }

        public static bool TryApplyConfigAsset(
            ZeroEnginePlayerRoutingConfig config,
            out string error,
            Func<string> regionIsoCodeProvider = null,
            Func<string> languageTagProvider = null,
            Func<TimeSpan?> utcOffsetProvider = null,
            Func<TimeSpan> monotonicClock = null)
        {
            error = null;
            if (IsAutomationIsolated)
            {
                error = "automation_isolated";
                return false;
            }

            if (config == null)
            {
                error = "config_null";
                return false;
            }

            if (!config.TryBuildEndpoints(out PlayerRouteEndpoints endpoints, out error))
            {
                bool disabled = string.Equals(error, "disabled", StringComparison.Ordinal);
                if (!disabled)
                {
                    Debug.LogWarning($"[ZeroEngine.PlayerRouting] Invalid ZeroEnginePlayerRoutingConfig: {error}");
                }

                lock (Sync)
                {
                    _selector = null;
                    _isConfiguredFromAsset = false;
                    _hasAuthoritativeAsset = true;
                    _isDisabledByAsset = disabled;
                    _resourcesAttempted = true;
                    _legacyConflictMessage = null;
                }

                return false;
            }

            string normalizedEnv = PlayerRouteEnvironment.Normalize(config.environment);
            var options = new PlayerRouteSelectorOptions(endpoints)
            {
                RegionMode = config.regionMode,
                RegionIsoCodeProvider = regionIsoCodeProvider ?? ReadDefaultRegionIsoCode,
                LanguageTagProvider = languageTagProvider ?? ReadDefaultUnityLanguageTag,
                UtcOffsetProvider = utcOffsetProvider ?? ReadDefaultLocalUtcOffset,
                MonotonicClock = monotonicClock
            };

            var selector = new PlayerRouteSelector(options);
            lock (Sync)
            {
                _selector = selector;
                _environment = normalizedEnv;
                _isConfiguredFromAsset = true;
                _hasAuthoritativeAsset = true;
                _isDisabledByAsset = false;
                _resourcesAttempted = true;
                _legacyConflictMessage = null;
            }

            EnsureLifecycleObserver();
            return true;
        }

        /// <summary>
        /// Read-only legacy migration path for projects that still configure direct/edge origins on
        /// ZGSAnalyticsConfig or LeaderboardTrust.json and have not yet created
        /// Resources/ZeroEnginePlayerRoutingConfig.asset.
        /// If ZeroEnginePlayerRoutingConfig.asset is already active, legacy origins are NEVER applied;
        /// conflicting non-empty legacy origins are recorded and logged as warnings.
        /// </summary>
        public static bool TryConfigureFromLegacyIfUnconfigured(
            string directOrigin,
            string edgeOrigin,
            IEnumerable<string> allowedLogicalOrigins = null,
            Func<string> regionIsoCodeProvider = null,
            string sourceName = null)
        {
            if (IsAutomationIsolated)
            {
                return false;
            }

            // Always check authoritative Resources/ZeroEnginePlayerRoutingConfig (in both PlayMode
            // and EditMode) before allowing legacy fields to create a selector, so an explicit
            // enabled=false kill-switch asset can never be bypassed on first initialization.
            bool needsResourceCheck;
            lock (Sync)
            {
                needsResourceCheck = !_resourcesAttempted;
            }

            if (needsResourceCheck)
            {
                TryLoadFromResources(ZeroEnginePlayerRoutingConfig.DefaultResourcePath);
            }

            lock (Sync)
            {
                if (_hasAuthoritativeAsset)
                {
                    if (_isConfiguredFromAsset && _selector != null)
                    {
                        CheckAndRecordLegacyConflictLocked(directOrigin, edgeOrigin, sourceName);
                        return true;
                    }

                    // An authoritative ZeroEnginePlayerRoutingConfig asset exists and explicitly
                    // disabled (or rejected) dual-entry routing. Never resurrect routing from legacy fields.
                    return false;
                }
            }

            if (string.IsNullOrWhiteSpace(directOrigin) || string.IsNullOrWhiteSpace(edgeOrigin))
            {
                return false;
            }

            try
            {
                var mergedAllowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (allowedLogicalOrigins != null)
                {
                    foreach (string origin in allowedLogicalOrigins)
                    {
                        if (!string.IsNullOrWhiteSpace(origin))
                        {
                            mergedAllowed.Add(origin.Trim());
                        }
                    }
                }

                lock (Sync)
                {
                    if (_hasAuthoritativeAsset)
                    {
                        if (_isConfiguredFromAsset && _selector != null)
                        {
                            CheckAndRecordLegacyConflictLocked(directOrigin, edgeOrigin, sourceName);
                            return true;
                        }

                        return false;
                    }

                    if (_selector != null)
                    {
                        if (!OriginsMatch(_selector.Endpoints, directOrigin, edgeOrigin))
                        {
                            CheckAndRecordLegacyConflictLocked(directOrigin, edgeOrigin, sourceName);
                            return true;
                        }

                        // Same legacy physical origins from a second module (e.g., Analytics + Leaderboards):
                        // merge allowed logical hosts only if new logical origins were added.
                        bool needsMerge = false;
                        foreach (string origin in mergedAllowed)
                        {
                            if (Uri.TryCreate(origin, UriKind.Absolute, out Uri parsed) &&
                                !_selector.Endpoints.IsAllowedLogicalUri(parsed))
                            {
                                needsMerge = true;
                                break;
                            }
                        }

                        if (!needsMerge)
                        {
                            return true;
                        }

                        foreach (string existingHost in _selector.Endpoints.AllowedLogicalHosts)
                        {
                            mergedAllowed.Add("https://" + existingHost);
                        }
                    }

                    var endpoints = new PlayerRouteEndpoints(directOrigin, edgeOrigin, mergedAllowed);
                    var options = new PlayerRouteSelectorOptions(endpoints)
                    {
                        RegionMode = PlayerRouteRegionMode.Auto,
                        RegionIsoCodeProvider = regionIsoCodeProvider ?? ReadDefaultRegionIsoCode,
                        LanguageTagProvider = regionIsoCodeProvider == null ? (Func<string>)ReadDefaultUnityLanguageTag : null,
                        UtcOffsetProvider = regionIsoCodeProvider == null ? (Func<TimeSpan?>)ReadDefaultLocalUtcOffset : null
                    };
                    _selector = new PlayerRouteSelector(options);
                }

                EnsureLifecycleObserver();
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[ZeroEngine.PlayerRouting] Ignored invalid legacy routing config ({sourceName ?? "legacy"}): {exception.Message}");
                return false;
            }
        }

        /// <summary>
        /// Explicitly installs a selector (primarily for tests or custom host bootstraps).
        /// </summary>
        public static void Configure(
            PlayerRouteSelector selector,
            string environment = PlayerRouteEnvironment.DefaultEnvironment,
            bool isExplicitAsset = false)
        {
            string normalizedEnv = PlayerRouteEnvironment.Normalize(environment);
            lock (Sync)
            {
                _selector = selector;
                _environment = normalizedEnv;
                _isConfiguredFromAsset = isExplicitAsset && selector != null;
                _hasAuthoritativeAsset = isExplicitAsset;
                _isDisabledByAsset = isExplicitAsset && selector == null;
                _resourcesAttempted = true;
                _legacyConflictMessage = null;
            }

            if (selector != null)
            {
                EnsureLifecycleObserver();
            }
        }

        /// <summary>
        /// Notifies the active selector that network reachability or foreground state changed,
        /// advancing networkGeneration and clearing stale lane cooldowns without touching queues.
        /// </summary>
        public static void NotifyNetworkChanged()
        {
            PlayerRouteSelector selector;
            lock (Sync)
            {
                _networkChangeNotificationCount++;
                selector = _selector;
            }

            selector?.NotifyNetworkChanged();
        }

        public static void ResetForTests()
        {
            ResetForReload();
        }

        private static void EnsureLifecycleObserver()
        {
            if (Application.isPlaying && !IsAutomationIsolated)
            {
                PlayerRoutingMainThreadDispatcher.TryPostToMainThread(PlayerRoutingLifecycleObserver.EnsureRunning);
            }
        }

        private static void CheckAndRecordLegacyConflictLocked(string legacyDirect, string legacyEdge, string sourceName)
        {
            if (string.IsNullOrWhiteSpace(legacyDirect) && string.IsNullOrWhiteSpace(legacyEdge))
            {
                return;
            }

            if (_selector == null)
            {
                return;
            }

            if (!OriginsMatch(_selector.Endpoints, legacyDirect, legacyEdge))
            {
                string src = string.IsNullOrWhiteSpace(sourceName) ? "legacy" : sourceName.Trim();
                string message =
                    $"Legacy player-routing origins in '{src}' conflict with active routing config " +
                    $"(active: direct={_selector.Endpoints.DirectOrigin.AbsoluteUri}, edge={_selector.Endpoints.EdgeOrigin.AbsoluteUri}). " +
                    "Legacy origins were ignored; remove legacy fields or align them with ZeroEnginePlayerRoutingConfig.";
                _legacyConflictMessage = message;
                Debug.LogWarning("[ZeroEngine.PlayerRouting] " + message);
            }
        }

        private static bool OriginsMatch(PlayerRouteEndpoints active, string candidateDirect, string candidateEdge)
        {
            if (string.IsNullOrWhiteSpace(candidateDirect) || string.IsNullOrWhiteSpace(candidateEdge))
            {
                return false;
            }

            if (!TryNormalizeHttpsHost(candidateDirect, out string directHost) ||
                !TryNormalizeHttpsHost(candidateEdge, out string edgeHost))
            {
                return false;
            }

            return string.Equals(active.DirectOrigin.Host, directHost, StringComparison.OrdinalIgnoreCase)
                && string.Equals(active.EdgeOrigin.Host, edgeHost, StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryNormalizeHttpsHost(string origin, out string host)
        {
            host = null;
            if (string.IsNullOrWhiteSpace(origin))
            {
                return false;
            }

            if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out Uri uri))
            {
                return false;
            }

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || !uri.IsDefaultPort
                || !string.IsNullOrEmpty(uri.UserInfo)
                || string.IsNullOrEmpty(uri.Host))
            {
                return false;
            }

            host = uri.IdnHost.ToLowerInvariant();
            return true;
        }

        private static string ReadDefaultRegionIsoCode()
        {
            try
            {
                return RegionInfo.CurrentRegion?.TwoLetterISORegionName;
            }
            catch
            {
                return null;
            }
        }

        private static string ReadDefaultUnityLanguageTag()
        {
            try
            {
                SystemLanguage sysLang = Application.systemLanguage;
                if (sysLang == SystemLanguage.ChineseSimplified)
                {
                    return "ChineseSimplified";
                }

                if (sysLang == SystemLanguage.ChineseTraditional)
                {
                    return "ChineseTraditional";
                }
            }
            catch
            {
                // Fall through to CultureInfo when called off main thread or in headless host.
            }

            try
            {
                return CultureInfo.CurrentUICulture?.Name;
            }
            catch
            {
                return null;
            }
        }

        private static TimeSpan? ReadDefaultLocalUtcOffset()
        {
            try
            {
                return TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.UtcNow);
            }
            catch
            {
                return null;
            }
        }
    }
}
