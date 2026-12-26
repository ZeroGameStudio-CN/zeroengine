using System;
using System.Collections.Generic;

namespace ZeroEngine.HubDecoration
{
    /// <summary>
    /// Engine-independent metadata for one placeable decoration definition.
    /// </summary>
    public sealed class DecorationSpec
    {
        public string DecorationId { get; }
        public string DisplayName { get; }
        public string Category { get; }
        public IReadOnlyList<string> Tags { get; }
        public HubPlacementMask PlacementMask { get; }
        public HubVec3 FootprintSize { get; }
        public float ClearanceMargin { get; }
        public IReadOnlyList<string> RequiredSurfaceTags { get; }
        public string ProvidedSurfaceTag { get; }
        public HubVec3 SurfaceLocalOffset { get; }
        public HubVec3 SurfaceBoundsSize { get; }
        public int MaxPerRoom { get; }
        public int MaxGlobal { get; }
        public int ComplexityCost { get; }
        public IReadOnlyList<string> SupportedVariants { get; }
        public string DefaultVariantId { get; }
        public bool AllowFlipX { get; }
        public bool IsSeasonal { get; }

        public bool ProvidesSurface => !string.IsNullOrEmpty(ProvidedSurfaceTag) && SurfaceBoundsSize.X > 0.01f && SurfaceBoundsSize.Z > 0.01f;

        public DecorationSpec(
            string decorationId,
            string displayName = null,
            string category = "general",
            IReadOnlyList<string> tags = null,
            HubPlacementMask placementMask = HubPlacementMask.Slot,
            HubVec3 footprintSize = default,
            float clearanceMargin = 0f,
            IReadOnlyList<string> requiredSurfaceTags = null,
            string providedSurfaceTag = null,
            HubVec3 surfaceLocalOffset = default,
            HubVec3 surfaceBoundsSize = default,
            int maxPerRoom = 0,
            int maxGlobal = 0,
            int complexityCost = 1,
            IReadOnlyList<string> supportedVariants = null,
            string defaultVariantId = null,
            bool allowFlipX = true,
            bool isSeasonal = false)
        {
            if (string.IsNullOrWhiteSpace(decorationId))
                throw new ArgumentException("DecorationId is required.", nameof(decorationId));

            DecorationId = decorationId.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? DecorationId : displayName.Trim();
            Category = string.IsNullOrWhiteSpace(category) ? "general" : category.Trim();
            Tags = HubDescriptorHelpers.CopyNormalizedTags(tags);
            PlacementMask = placementMask == HubPlacementMask.None ? HubPlacementMask.Slot : placementMask;
            FootprintSize = new HubVec3(
                footprintSize.X > 0.01f ? footprintSize.X : 1f,
                footprintSize.Y > 0.01f ? footprintSize.Y : 1f,
                footprintSize.Z > 0.01f ? footprintSize.Z : 1f);
            ClearanceMargin = Math.Max(0f, clearanceMargin);
            RequiredSurfaceTags = HubDescriptorHelpers.CopyNormalizedTags(requiredSurfaceTags);
            ProvidedSurfaceTag = (providedSurfaceTag ?? string.Empty).Trim();
            SurfaceLocalOffset = surfaceLocalOffset;
            SurfaceBoundsSize = surfaceBoundsSize;
            MaxPerRoom = Math.Max(0, maxPerRoom);
            MaxGlobal = Math.Max(0, maxGlobal);
            ComplexityCost = Math.Max(1, complexityCost);
            SupportedVariants = HubDescriptorHelpers.CopyNormalizedTags(supportedVariants);
            DefaultVariantId = !string.IsNullOrWhiteSpace(defaultVariantId)
                ? defaultVariantId.Trim()
                : (SupportedVariants.Count > 0 ? SupportedVariants[0] : string.Empty);
            AllowFlipX = allowFlipX;
            IsSeasonal = isSeasonal;
        }

        public bool SupportsVariant(string variantId)
        {
            if (string.IsNullOrWhiteSpace(variantId))
                return true;
            if (SupportedVariants.Count == 0)
                return false;
            return HubDescriptorHelpers.ContainsTag(SupportedVariants, variantId);
        }
    }

    /// <summary>
    /// Immutable indexed catalog of <see cref="DecorationSpec"/> definitions.
    /// </summary>
    public sealed class HubDecorationCatalog
    {
        private readonly Dictionary<string, DecorationSpec> _byId;
        public IReadOnlyList<DecorationSpec> Definitions { get; }

        public HubDecorationCatalog(IEnumerable<DecorationSpec> definitions)
        {
            var list = new List<DecorationSpec>();
            _byId = new Dictionary<string, DecorationSpec>(StringComparer.OrdinalIgnoreCase);
            if (definitions != null)
            {
                foreach (DecorationSpec spec in definitions)
                {
                    if (spec == null || _byId.ContainsKey(spec.DecorationId))
                        continue;
                    list.Add(spec);
                    _byId[spec.DecorationId] = spec;
                }
            }
            Definitions = list;
        }

        public bool TryGet(string decorationId, out DecorationSpec spec)
        {
            spec = null;
            return !string.IsNullOrWhiteSpace(decorationId) && _byId.TryGetValue(decorationId.Trim(), out spec);
        }

        public bool Contains(string decorationId) => TryGet(decorationId, out _);
    }

    /// <summary>
    /// Ownership / stock descriptor returned by a host game's unlock or inventory system.
    /// Supports both infinite unlocks (cosmetic unlock tables) and finite item counts (inventory furniture).
    /// </summary>
    public readonly struct DecorationStockInfo
    {
        public bool IsUnlocked { get; }
        public bool IsInfinite { get; }
        public int OwnedCount { get; }

        public static readonly DecorationStockInfo Locked = new DecorationStockInfo(false, false, 0);
        public static readonly DecorationStockInfo UnlockedInfinite = new DecorationStockInfo(true, true, int.MaxValue);

        public static DecorationStockInfo Finite(int ownedCount) =>
            ownedCount > 0 ? new DecorationStockInfo(true, false, ownedCount) : Locked;

        public DecorationStockInfo(bool isUnlocked, bool isInfinite, int ownedCount)
        {
            IsUnlocked = isUnlocked;
            IsInfinite = isUnlocked && isInfinite;
            OwnedCount = isUnlocked ? (isInfinite ? int.MaxValue : Math.Max(0, ownedCount)) : 0;
        }
    }

    public interface IDecorationOwnershipProvider
    {
        DecorationStockInfo GetStock(string decorationId);
    }

    /// <summary>
    /// Optional extension allowing ownership providers whose unlock/stock state can mutate live
    /// (e.g. reward grants or preview unlock toggles) to invalidate editor catalog caches deterministically (M14).
    /// </summary>
    public interface IVersionedDecorationOwnershipProvider : IDecorationOwnershipProvider
    {
        int OwnershipVersion { get; }
    }

    public sealed class UnlockAllDecorationOwnershipProvider : IDecorationOwnershipProvider
    {
        public static readonly UnlockAllDecorationOwnershipProvider Instance = new UnlockAllDecorationOwnershipProvider();
        public DecorationStockInfo GetStock(string decorationId) => DecorationStockInfo.UnlockedInfinite;
    }

    public sealed class DictionaryDecorationOwnershipProvider : IDecorationOwnershipProvider
    {
        private readonly Dictionary<string, DecorationStockInfo> _stock =
            new Dictionary<string, DecorationStockInfo>(StringComparer.OrdinalIgnoreCase);

        public void SetInfinite(string decorationId)
        {
            if (!string.IsNullOrWhiteSpace(decorationId))
                _stock[decorationId.Trim()] = DecorationStockInfo.UnlockedInfinite;
        }

        public void SetCount(string decorationId, int count)
        {
            if (!string.IsNullOrWhiteSpace(decorationId))
                _stock[decorationId.Trim()] = DecorationStockInfo.Finite(count);
        }

        public void SetLocked(string decorationId)
        {
            if (!string.IsNullOrWhiteSpace(decorationId))
                _stock[decorationId.Trim()] = DecorationStockInfo.Locked;
        }

        public DecorationStockInfo GetStock(string decorationId)
        {
            if (string.IsNullOrWhiteSpace(decorationId))
                return DecorationStockInfo.Locked;
            return _stock.TryGetValue(decorationId.Trim(), out var info) ? info : DecorationStockInfo.Locked;
        }
    }
}
