using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
    /// <summary>
    /// Authorable ScriptableObject defining one hub decoration item, its spatial capabilities,
    /// direct prefab or async asset key, preview icon, and typed game/render extensions.
    /// </summary>
    [CreateAssetMenu(fileName = "HubDecorationDefinition", menuName = "ZeroEngine/Hub Decoration/Decoration Definition")]
    public sealed class HubDecorationDefinitionAsset : ScriptableObject
    {
        [Header("Identity & UI")]
        [SerializeField] private string decorationId = "decor_item";
        [SerializeField] private string displayName = "装饰物";
        [SerializeField, TextArea(2, 4)] private string description = string.Empty;
        [SerializeField] private string category = "general";
        [SerializeField] private string[] tags = Array.Empty<string>();
        [SerializeField] private bool isSeasonal;
        [SerializeField] private Sprite previewIcon;

        [Header("Asset Reference (Direct Prefab or Async Loader Key)")]
        [SerializeField] private GameObject directPrefab;
        [SerializeField] private string assetKey = string.Empty;

        [Header("Spatial & Budget Rules")]
        [SerializeField] private HubPlacementMask placementMask = HubPlacementMask.Slot;
        [SerializeField] private Vector3 footprintSize = Vector3.one;
        [SerializeField, Min(0f)] private float clearanceMargin;
        [SerializeField] private bool allowFlipX = true;
        [SerializeField, Min(0)] private int maxPerRoom;
        [SerializeField, Min(0)] private int maxGlobal;
        [SerializeField, Min(1)] private int complexityCost = 1;

        [Header("Optional Surface Stacking (Table / Shelf / Pedestal)")]
        [SerializeField] private string[] requiredSurfaceTags = Array.Empty<string>();
        [SerializeField] private string providedSurfaceTag = string.Empty;
        [SerializeField] private Vector3 surfaceLocalOffset = new Vector3(0f, 1f, 0f);
        [SerializeField] private Vector3 surfaceBoundsSize = Vector3.zero;

        [Header("Variants")]
        [SerializeField] private string[] supportedVariants = Array.Empty<string>();
        [SerializeField] private string defaultVariantId = string.Empty;

        [Header("Typed Extensions (e.g. HubSurfaceInfluenceExtension, Game Unlock/Shop Metadata)")]
        [SerializeField] private List<ScriptableObject> extensions = new List<ScriptableObject>();

        public string DecorationId => string.IsNullOrWhiteSpace(decorationId) ? name : decorationId.Trim();
        public string DisplayName => string.IsNullOrWhiteSpace(displayName) ? DecorationId : displayName.Trim();
        public string Description => description ?? string.Empty;
        public string Category => string.IsNullOrWhiteSpace(category) ? "general" : category.Trim();
        public IReadOnlyList<string> Tags => tags ?? Array.Empty<string>();
        public bool IsSeasonal => isSeasonal;
        public Sprite PreviewIcon => previewIcon;
        public GameObject DirectPrefab => directPrefab;
        public string AssetKey => (assetKey ?? string.Empty).Trim();
        public HubPlacementMask PlacementMask => placementMask;
        public Vector3 FootprintSize => footprintSize;
        public Vector3 SurfaceLocalOffset => surfaceLocalOffset;
        public IReadOnlyList<string> SupportedVariants => supportedVariants ?? Array.Empty<string>();
        public IReadOnlyList<ScriptableObject> Extensions => extensions;

        public DecorationSpec ToSpec() => new DecorationSpec(
            decorationId: DecorationId,
            displayName: DisplayName,
            category: Category,
            tags: tags,
            placementMask: placementMask,
            footprintSize: footprintSize.ToHub(),
            clearanceMargin: clearanceMargin,
            requiredSurfaceTags: requiredSurfaceTags,
            providedSurfaceTag: providedSurfaceTag,
            surfaceLocalOffset: surfaceLocalOffset.ToHub(),
            surfaceBoundsSize: surfaceBoundsSize.ToHub(),
            maxPerRoom: maxPerRoom,
            maxGlobal: maxGlobal,
            complexityCost: complexityCost,
            supportedVariants: supportedVariants,
            defaultVariantId: defaultVariantId,
            allowFlipX: allowFlipX,
            isSeasonal: isSeasonal);

        public bool TryGetExtension<T>(out T extension) where T : ScriptableObject
        {
            extension = null;
            if (extensions == null)
                return false;

            for (int i = 0; i < extensions.Count; i++)
            {
                if (extensions[i] is T typed)
                {
                    extension = typed;
                    return true;
                }
            }
            return false;
        }

        public void ConfigureForScript(
            string id,
            string title,
            string itemCategory,
            string[] itemTags,
            GameObject prefab,
            string key = "",
            HubPlacementMask mask = HubPlacementMask.Slot,
            Vector3 footprint = default,
            bool flipX = true,
            int roomLimit = 0,
            int globalLimit = 0,
            int cost = 1,
            string[] variants = null,
            string providedSurface = "",
            Vector3 surfaceOffset = default,
            Vector3 surfaceBounds = default,
            string[] requiredSurfaces = null,
            IEnumerable<ScriptableObject> extensionAssets = null,
            Sprite icon = null,
            string desc = "",
            bool seasonal = false)
        {
            decorationId = id ?? string.Empty;
            displayName = title ?? string.Empty;
            category = itemCategory ?? "general";
            tags = itemTags ?? Array.Empty<string>();
            isSeasonal = seasonal;
            directPrefab = prefab;
            assetKey = key ?? string.Empty;
            placementMask = mask;
            footprintSize = footprint.sqrMagnitude > 1e-4f ? footprint : Vector3.one;
            allowFlipX = flipX;
            maxPerRoom = Mathf.Max(0, roomLimit);
            maxGlobal = Mathf.Max(0, globalLimit);
            complexityCost = Mathf.Max(1, cost);
            supportedVariants = variants ?? Array.Empty<string>();
            defaultVariantId = supportedVariants.Length > 0 ? supportedVariants[0] : string.Empty;
            providedSurfaceTag = providedSurface ?? string.Empty;
            surfaceLocalOffset = surfaceOffset;
            surfaceBoundsSize = surfaceBounds;
            requiredSurfaceTags = requiredSurfaces ?? Array.Empty<string>();
            extensions = extensionAssets != null ? new List<ScriptableObject>(extensionAssets) : new List<ScriptableObject>();
            previewIcon = icon;
            description = desc ?? string.Empty;
        }
    }

    /// <summary>
    /// Root catalog ScriptableObject holding all registered <see cref="HubDecorationDefinitionAsset"/> entries.
    /// </summary>
    [CreateAssetMenu(fileName = "HubDecorationCatalog", menuName = "ZeroEngine/Hub Decoration/Decoration Catalog")]
    public sealed class HubDecorationCatalogAsset : ScriptableObject
    {
        [SerializeField] private List<HubDecorationDefinitionAsset> definitions = new List<HubDecorationDefinitionAsset>();

        private Dictionary<string, HubDecorationDefinitionAsset> _lookup;

        public IReadOnlyList<HubDecorationDefinitionAsset> Definitions => definitions;

        private void OnEnable() => _lookup = null;

        public bool TryGetDefinition(string decorationId, out HubDecorationDefinitionAsset definition)
        {
            definition = null;
            if (string.IsNullOrWhiteSpace(decorationId))
                return false;

            EnsureLookup();
            return _lookup.TryGetValue(decorationId.Trim(), out definition) && definition != null;
        }

        public HubDecorationCatalog BuildCatalog()
        {
            var specs = new List<DecorationSpec>(definitions != null ? definitions.Count : 0);
            if (definitions != null)
            {
                for (int i = 0; i < definitions.Count; i++)
                {
                    if (definitions[i] != null)
                        specs.Add(definitions[i].ToSpec());
                }
            }
            return new HubDecorationCatalog(specs);
        }

        public void SetDefinitionsForScript(IEnumerable<HubDecorationDefinitionAsset> items)
        {
            definitions = items != null ? new List<HubDecorationDefinitionAsset>(items) : new List<HubDecorationDefinitionAsset>();
            _lookup = null;
        }

        private void EnsureLookup()
        {
            if (_lookup != null)
                return;

            _lookup = new Dictionary<string, HubDecorationDefinitionAsset>(StringComparer.OrdinalIgnoreCase);
            if (definitions == null)
                return;

            for (int i = 0; i < definitions.Count; i++)
            {
                var def = definitions[i];
                if (def != null && !_lookup.ContainsKey(def.DecorationId))
                    _lookup[def.DecorationId] = def;
            }
        }
    }
}
