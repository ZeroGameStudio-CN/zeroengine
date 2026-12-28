using System;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>
    /// First-class traffic classification separating real player production telemetry/feedback
    /// from automated packaged validation and local development traffic.
    /// </summary>
    public enum TrafficClass
    {
        Production = 0,
        Validation = 1,
        Development = 2
    }

    public static class TrafficClassWire
    {
        public const string HeaderName = "X-ZGS-Traffic-Class";
        public const string ValidationRunIdHeaderName = "X-Validation-Run-Id";

        public const string Production = "production";
        public const string Validation = "validation";
        public const string Development = "development";

        public const string CredentialSlotDefault = "default_upload";
        public const string CredentialSlotCanary = "canary_upload";
        public const string CredentialSlotDev = "dev_upload";

        public const string PartitionProdSupport = "prod_support";
        public const string PartitionValidationEphemeral = "validation_ephemeral";
        public const string PartitionDevSandbox = "dev_sandbox";

        private static readonly Regex UuidRegex = new(
            "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$",
            RegexOptions.CultureInvariant);

        public static string ToWireValue(TrafficClass value) => value switch
        {
            TrafficClass.Validation => Validation,
            TrafficClass.Development => Development,
            _ => Production
        };

        public static bool TryParseWireValue(string raw, out TrafficClass value)
        {
            value = TrafficClass.Production;
            if (string.IsNullOrWhiteSpace(raw))
                return false;
            switch (raw.Trim().ToLowerInvariant())
            {
                case Production:
                    value = TrafficClass.Production;
                    return true;
                case Validation:
                    value = TrafficClass.Validation;
                    return true;
                case Development:
                    value = TrafficClass.Development;
                    return true;
                default:
                    return false;
            }
        }

        public static bool IsValidValidationRunId(string validationRunId) =>
            !string.IsNullOrWhiteSpace(validationRunId) && UuidRegex.IsMatch(validationRunId.Trim());
    }

    /// <summary>
    /// Immutable resolved traffic classification bound to the active session/request.
    /// </summary>
    public readonly struct TrafficClassContext
    {
        public TrafficClass TrafficClass { get; }
        public string ValidationRunId { get; }
        public string SteamBranch { get; }
        public string Source { get; }

        public string WireValue => TrafficClassWire.ToWireValue(TrafficClass);
        public bool IsNonProduction => TrafficClass != TrafficClass.Production;
        public bool IsDebugRunCompat => IsNonProduction;
        public bool IsEditorCompat => IsNonProduction;

        public string FeedbackCredentialSlot => TrafficClass switch
        {
            TrafficClass.Validation => TrafficClassWire.CredentialSlotCanary,
            TrafficClass.Development => TrafficClassWire.CredentialSlotDev,
            _ => TrafficClassWire.CredentialSlotDefault
        };

        public string FeedbackServerPartition => TrafficClass switch
        {
            TrafficClass.Validation => TrafficClassWire.PartitionValidationEphemeral,
            TrafficClass.Development => TrafficClassWire.PartitionDevSandbox,
            _ => TrafficClassWire.PartitionProdSupport
        };

        public bool FeedbackNotifySupportQueue => TrafficClass == TrafficClass.Production;

        public TrafficClassContext(
            TrafficClass trafficClass,
            string validationRunId = null,
            string steamBranch = null,
            string source = null)
        {
            TrafficClass = trafficClass;
            ValidationRunId = string.IsNullOrWhiteSpace(validationRunId) ? null : validationRunId.Trim();
            SteamBranch = string.IsNullOrWhiteSpace(steamBranch) ? null : steamBranch.Trim();
            Source = string.IsNullOrWhiteSpace(source) ? string.Empty : source.Trim();
        }

        public static TrafficClassContext Production(string steamBranch = null, string source = "default") =>
            new(TrafficClass.Production, validationRunId: null, steamBranch: steamBranch, source: source);

        public static TrafficClassContext Validation(string validationRunId, string steamBranch = null, string source = "validation") =>
            new(TrafficClass.Validation, validationRunId: validationRunId, steamBranch: steamBranch, source: source);

        public static TrafficClassContext Development(string steamBranch = null, string source = "development") =>
            new(TrafficClass.Development, validationRunId: null, steamBranch: steamBranch, source: source);

        public bool IsValidForWire(out string error)
        {
            error = null;
            if (TrafficClass == TrafficClass.Validation)
            {
                if (!TrafficClassWire.IsValidValidationRunId(ValidationRunId))
                {
                    error = "validation_run_id_invalid";
                    return false;
                }
                return true;
            }

            if (TrafficClass == TrafficClass.Production && !string.IsNullOrEmpty(ValidationRunId))
            {
                error = "production_must_not_carry_validation_run_id";
                return false;
            }

            return true;
        }
    }

    public interface ITrafficClassResolver
    {
        TrafficClassContext Resolve();
    }

    /// <summary>
    /// Process-wide traffic class resolver registry for Analytics &amp; Feedback.
    /// Defaults safely to Development in Editor/Debug builds and Production in Release Players
    /// unless a project resolver or explicit override is registered.
    /// </summary>
    public static class TrafficClassRegistry
    {
        private static readonly object Sync = new();
        private static ITrafficClassResolver _resolver;
        private static TrafficClassContext? _explicitContext;

        public static bool HasExplicitConfiguration
        {
            get
            {
                lock (Sync)
                    return _resolver != null || _explicitContext.HasValue;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnDomainReload()
        {
            Clear();
        }

        public static void RegisterResolver(ITrafficClassResolver resolver)
        {
            lock (Sync)
            {
                _resolver = resolver;
                _explicitContext = null;
            }
        }

        public static void SetContext(TrafficClassContext context)
        {
            lock (Sync)
            {
                _explicitContext = context;
                _resolver = null;
            }
        }

        public static void Clear()
        {
            lock (Sync)
            {
                _resolver = null;
                _explicitContext = null;
            }
        }

        public static TrafficClassContext ResolveCurrent()
        {
            ITrafficClassResolver resolver;
            TrafficClassContext? explicitCtx;
            lock (Sync)
            {
                resolver = _resolver;
                explicitCtx = _explicitContext;
            }

            if (explicitCtx.HasValue)
                return explicitCtx.Value;

            if (resolver != null)
            {
                try
                {
                    return resolver.Resolve();
                }
                catch (Exception ex)
                {
                    // Fail closed to Development (never Production!) if a custom resolver throws.
                    AnalyticsLog.LogWarning($"[ZGS.Analytics] ITrafficClassResolver threw {ex.GetType().Name}; failing closed to development.");
                    return TrafficClassContext.Development(source: "resolver_exception_fallback");
                }
            }

            bool isEditor = false;
            bool isDebugBuild = false;
            try
            {
                DeviceInfo.DeviceStaticSnapshot snap = DeviceInfo.GetCachedOrCaptureSnapshot();
                isEditor = snap.IsEditor;
                isDebugBuild = Debug.isDebugBuild;
            }
            catch
            {
                isEditor = false;
                isDebugBuild = false;
            }

            if (isEditor || isDebugBuild || AnalyticsBootstrap.IsForceDevelopment)
                return TrafficClassContext.Development(source: isEditor ? "editor_default" : "debug_default");

            return TrafficClassContext.Production(source: "release_default");
        }
    }
}
