using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Core.Content;

namespace ZeroEngine.Build
{
    /// <summary>
    /// Canonical lowercase distribution channel identifiers baked into build metadata.
    /// Projects may define additional custom channel identifiers beyond these standard names.
    /// </summary>
    public static class BuildDistributionChannels
    {
        public const string Local = "local";
        public const string Steam = "steam";
        public const string OfflineDemo = "offline_demo";

        public static string Normalize(string raw, string fallback = Local)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.IsNullOrWhiteSpace(fallback) ? Local : fallback.Trim().ToLowerInvariant();

            string normalized = raw.Trim().ToLowerInvariant();
            if (normalized == "offlinedemo")
                return OfflineDemo;
            return normalized;
        }
    }

    /// <summary>
    /// Immutable snapshot of build-time distribution channel and feature flags read from Resources JSON.
    /// Replaces global scripting-define channel toggles so Local and store/platform Release builds
    /// share identical C# and IL2CPP compilation caches while failing closed on missing or invalid data.
    /// </summary>
    public sealed class BuildDistributionSnapshot
    {
        private static readonly HashSet<string> EmptyFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static readonly BuildDistributionSnapshot Default =
            new BuildDistributionSnapshot(BuildDistributionChannels.Local, null, BuildEditionProfile.DefaultFull);

        private readonly HashSet<string> enabledFlags;

        public string Channel { get; }

        public BuildEditionProfile Edition { get; }

        public bool IsLocal => string.Equals(Channel, BuildDistributionChannels.Local, StringComparison.OrdinalIgnoreCase);

        public bool IsSteam => string.Equals(Channel, BuildDistributionChannels.Steam, StringComparison.OrdinalIgnoreCase);

        public bool IsOfflineDemo => string.Equals(Channel, BuildDistributionChannels.OfflineDemo, StringComparison.OrdinalIgnoreCase);

        public IReadOnlyCollection<string> EnabledFlags => enabledFlags;

        public BuildDistributionSnapshot(string channel, IEnumerable<string> flags = null)
            : this(channel, flags, null)
        {
        }

        public BuildDistributionSnapshot(string channel, IEnumerable<string> flags, BuildEditionProfile edition)
        {
            Channel = BuildDistributionChannels.Normalize(channel, BuildDistributionChannels.Local);
            Edition = edition ?? BuildEditionProfile.InferFromChannel(Channel);
            if (flags == null)
            {
                enabledFlags = EmptyFlags;
                return;
            }

            HashSet<string> set = null;
            foreach (string rawFlag in flags)
            {
                if (string.IsNullOrWhiteSpace(rawFlag))
                    continue;
                set ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(rawFlag.Trim());
            }

            enabledFlags = set ?? EmptyFlags;
        }

        public bool IsChannel(string canonicalChannel)
        {
            if (string.IsNullOrWhiteSpace(canonicalChannel))
                return false;
            return string.Equals(
                Channel,
                BuildDistributionChannels.Normalize(canonicalChannel),
                StringComparison.OrdinalIgnoreCase);
        }

        public bool HasFlag(string flagName)
        {
            if (string.IsNullOrWhiteSpace(flagName) || enabledFlags.Count == 0)
                return false;
            return enabledFlags.Contains(flagName.Trim());
        }
    }

    /// <summary>
    /// Zero-dependency, thread-safe runtime reader for build-time distribution metadata stored in
    /// <c>Resources/&lt;resourcePath&gt;.json</c> (default: <c>Resources/ZeroEngineBuildInfo.json</c>).
    /// Fails closed to <see cref="BuildDistributionSnapshot.Default"/> (<c>local</c>, no flags)
    /// whenever the resource is absent, empty, or malformed.
    /// </summary>
    public static class BuildDistribution
    {
        public const string DefaultResourcePath = "ZeroEngineBuildInfo";

        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, BuildDistributionSnapshot> CacheByPath =
            new Dictionary<string, BuildDistributionSnapshot>(StringComparer.Ordinal);
        private static string configuredResourcePath = DefaultResourcePath;
        private static BuildDistributionSnapshot testOverride;

        public static string ConfiguredResourcePath
        {
            get
            {
                lock (CacheLock)
                {
                    return configuredResourcePath;
                }
            }
        }

        public static BuildDistributionSnapshot Current
        {
            get
            {
                string path;
                lock (CacheLock)
                {
                    if (testOverride != null)
                        return testOverride;
                    path = configuredResourcePath;
                    if (CacheByPath.TryGetValue(path, out BuildDistributionSnapshot cached))
                        return cached;
                }

                return Load(path);
            }
        }

        public static string Channel => Current.Channel;

        public static BuildEditionProfile Edition => Current.Edition;

        public static string EditionId => Current.Edition.EditionId;

        public static ContentBuildSurface BuildSurface => Current.Edition.BuildSurface;

        public static bool IsSteamDistribution => Current.IsSteam;

        public static bool IsOfflineDemo => Current.IsOfflineDemo;

        public static bool IsDemoEdition => Current.Edition.IsDemoEdition;

        public static bool HasFlag(string flagName) => Current.HasFlag(flagName);

        public static bool IsContentTierAllowed(ContentTier tier) => Current.Edition.IsContentTierAllowed(tier);

        public static bool IsContentPackAllowed(string contentPackId) => Current.Edition.IsContentPackAllowed(contentPackId);

        public static string ResolveExperienceProfileAddress(string defaultAddress) =>
            Current.Edition.ResolveExperienceProfileAddress(defaultAddress);

        public static void ConfigureResourcePath(string resourcePath)
        {
            string normalized = string.IsNullOrWhiteSpace(resourcePath) ? DefaultResourcePath : resourcePath.Trim();
            lock (CacheLock)
            {
                configuredResourcePath = normalized;
            }
        }

        public static BuildDistributionSnapshot Load(string resourcePath)
        {
            string key = string.IsNullOrWhiteSpace(resourcePath) ? DefaultResourcePath : resourcePath.Trim();
            lock (CacheLock)
            {
                if (testOverride != null)
                    return testOverride;
                if (CacheByPath.TryGetValue(key, out BuildDistributionSnapshot cached))
                    return cached;
            }

            BuildDistributionSnapshot loaded = LoadUncached(key);
            lock (CacheLock)
            {
                if (testOverride != null)
                    return testOverride;
                if (CacheByPath.TryGetValue(key, out BuildDistributionSnapshot raced))
                    return raced;
                CacheByPath[key] = loaded;
                return loaded;
            }
        }

        public static BuildDistributionSnapshot ParseFromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return BuildDistributionSnapshot.Default;

            try
            {
                var payload = JsonUtility.FromJson<DistributionPayload>(json);
                if (payload == null)
                    return BuildDistributionSnapshot.Default;

                string normalizedChannel = BuildDistributionChannels.Normalize(
                    payload.distributionChannel,
                    BuildDistributionChannels.Local);
                BuildEditionProfile edition = BuildEditionFromPayload(payload, normalizedChannel);
                return new BuildDistributionSnapshot(normalizedChannel, payload.flags, edition);
            }
            catch (Exception error)
            {
                Debug.LogWarning($"[ZeroEngine.Build] Failed to parse build distribution metadata: {error.Message}");
                return BuildDistributionSnapshot.Default;
            }
        }

        private static BuildEditionProfile BuildEditionFromPayload(DistributionPayload payload, string normalizedChannel)
        {
            bool hasExplicitEdition = !string.IsNullOrWhiteSpace(payload.editionId)
                || !string.IsNullOrWhiteSpace(payload.buildSurface)
                || !string.IsNullOrWhiteSpace(payload.profileId)
                || !string.IsNullOrWhiteSpace(payload.experienceProfileAddress)
                || !string.IsNullOrWhiteSpace(payload.storageNamespace)
                || !string.IsNullOrWhiteSpace(payload.storefrontTarget)
                || payload.restrictContentPacks
                || (payload.allowedContentPacks != null && payload.allowedContentPacks.Length > 0);

            if (!hasExplicitEdition)
                return BuildEditionProfile.InferFromChannel(normalizedChannel);

            string fallbackEditionId = string.Equals(normalizedChannel, BuildDistributionChannels.OfflineDemo, StringComparison.OrdinalIgnoreCase)
                ? BuildEditionIds.OfflineDemo
                : BuildEditionIds.Full;
            string editionId = BuildEditionIds.Normalize(payload.editionId, fallbackEditionId);
            ContentBuildSurface surface = BuildEditionProfile.ParseSurface(payload.buildSurface, editionId);
            return new BuildEditionProfile(
                editionId: editionId,
                buildSurface: surface,
                profileId: payload.profileId,
                experienceProfileAddress: payload.experienceProfileAddress,
                storageNamespace: payload.storageNamespace,
                allowedContentPacks: payload.allowedContentPacks,
                restrictContentPacks: payload.restrictContentPacks,
                storefrontTarget: payload.storefrontTarget);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetCache()
        {
            lock (CacheLock)
            {
                CacheByPath.Clear();
                testOverride = null;
            }
        }

        public static IDisposable BeginTestOverride(BuildDistributionSnapshot snapshot)
        {
            BuildDistributionSnapshot previous;
            lock (CacheLock)
            {
                previous = testOverride;
                testOverride = snapshot ?? BuildDistributionSnapshot.Default;
            }

            return new OverrideScope(previous);
        }

        public static IDisposable BeginEditionTestOverride(
            BuildEditionProfile edition,
            string channel = BuildDistributionChannels.Local,
            IEnumerable<string> flags = null)
        {
            return BeginTestOverride(new BuildDistributionSnapshot(channel, flags, edition ?? BuildEditionProfile.DefaultFull));
        }

        private static BuildDistributionSnapshot LoadUncached(string resourcePath)
        {
            TextAsset asset = Resources.Load<TextAsset>(resourcePath);
            if (asset == null || string.IsNullOrWhiteSpace(asset.text))
                return BuildDistributionSnapshot.Default;

            return ParseFromJson(asset.text);
        }

        [Serializable]
        private sealed class DistributionPayload
        {
            public string distributionChannel;
            public string[] flags;
            public string editionId;
            public string buildSurface;
            public string profileId;
            public string experienceProfileAddress;
            public string storageNamespace;
            public string[] allowedContentPacks;
            public bool restrictContentPacks;
            public string storefrontTarget;
        }

        private sealed class OverrideScope : IDisposable
        {
            private readonly BuildDistributionSnapshot previous;
            private bool disposed;

            public OverrideScope(BuildDistributionSnapshot previous)
            {
                this.previous = previous;
            }

            public void Dispose()
            {
                if (disposed)
                    return;
                disposed = true;
                lock (CacheLock)
                {
                    testOverride = previous;
                }
            }
        }
    }
}
