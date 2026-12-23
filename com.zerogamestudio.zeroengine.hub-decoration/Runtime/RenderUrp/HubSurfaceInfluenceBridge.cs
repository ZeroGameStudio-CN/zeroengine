using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.HubDecoration.Unity;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.HubDecoration.RenderUrp
{
    /// <summary>
    /// Optional extension attachable to a <see cref="HubDecorationDefinitionAsset"/> so any placed
    /// personal or festival decoration casts contact AO, melts/adds floor coverage (snow/petals),
    /// and emits HDR bounce lighting onto the room's <see cref="SurfaceInfluenceMap"/>.
    /// </summary>
    [CreateAssetMenu(fileName = "HubSurfaceInfluence", menuName = "ZeroEngine/Hub Decoration/URP Surface Influence Extension")]
    public sealed class HubSurfaceInfluenceExtension : ScriptableObject
    {
        [Header("Contact AO")]
        [Range(0f, 1f)] public float contactAO = 0.45f;
        public Vector2 aoRadiusXZ = new Vector2(1.4f, 1.1f);

        [Header("Coverage Removal / Melt (e.g. Warm Lanterns Melting Snow)")]
        [Range(0f, 1.5f)] public float coverageRemoval;
        public Vector2 removalRadiusXZ = new Vector2(1.8f, 1.5f);

        [Header("Coverage Addition / Pile-up")]
        [Range(0f, 1.5f)] public float coverageAddition;
        public Vector2 additionRadiusXZ = new Vector2(1.2f, 1.0f);

        [Header("Bounce Light Pool")]
        [ColorUsage(false, true)] public Color bounceColor = new Color(1f, 0.72f, 0.38f, 1f);
        [Range(0f, 2f)] public float bounceIntensity;
        public Vector2 bounceRadiusXZ = new Vector2(2.4f, 2.0f);

        public Vector2 localOffsetXZ;

        public SurfaceInfluenceEmitter ToWorldEmitter(string emitterId, Vector3 worldPosition, float scaleX = 1f, float scaleZ = 1f)
        {
            float sx = Mathf.Max(0.25f, Mathf.Abs(scaleX));
            float sz = Mathf.Max(0.25f, Mathf.Abs(scaleZ));
            return new SurfaceInfluenceEmitter
            {
                emitterId = emitterId ?? string.Empty,
                positionXZ = new Vector2(worldPosition.x + localOffsetXZ.x * sx, worldPosition.z + localOffsetXZ.y * sz),
                contactAO = contactAO,
                aoRadiusXZ = new Vector2(aoRadiusXZ.x * sx, aoRadiusXZ.y * sz),
                coverageRemoval = coverageRemoval,
                removalRadiusXZ = new Vector2(removalRadiusXZ.x * sx, removalRadiusXZ.y * sz),
                coverageAddition = coverageAddition,
                additionRadiusXZ = new Vector2(additionRadiusXZ.x * sx, additionRadiusXZ.y * sz),
                bounceColor = bounceColor,
                bounceIntensity = bounceIntensity,
                bounceRadiusXZ = new Vector2(bounceRadiusXZ.x * sx, bounceRadiusXZ.y * sz)
            };
        }
    }

    /// <summary>
    /// Collects world-space <see cref="SurfaceInfluenceEmitter"/> records from all resolved/mounted
    /// decorations carrying a <see cref="HubSurfaceInfluenceExtension"/>, ready for <see cref="SurfaceInfluenceMap.Bake"/>.
    /// </summary>
    public static class HubUrpSurfaceInfluenceCollector
    {
        public static void CollectWorldEmitters(
            ResolvedHubComposition composition,
            HubDecorationCatalogAsset catalog,
            IHubRoomBinding roomBinding,
            IReadOnlyDictionary<string, GameObject> mountedInstances,
            List<SurfaceInfluenceEmitter> results,
            bool includeUnmountedFallback = false)
        {
            if (results == null)
                return;

            results.Clear();
            if (composition == null || catalog == null || composition.Entries == null)
                return;

            for (int i = 0; i < composition.Entries.Count; i++)
            {
                ResolvedDecorationEntry entry = composition.Entries[i];
                if (entry.AssetRefKind != HubAssetRefKind.Catalog)
                    continue;
                if (!catalog.TryGetDefinition(entry.DecorationId, out HubDecorationDefinitionAsset def) || def == null)
                    continue;
                if (!def.TryGetExtension<HubSurfaceInfluenceExtension>(out var ext) || ext == null)
                    continue;

                Vector3 worldPos;
                float scaleX = Mathf.Max(0.25f, Mathf.Abs(entry.LocalPose.Scale.X));
                float scaleZ = Mathf.Max(0.25f, Mathf.Abs(entry.LocalPose.Scale.Z));

                if (mountedInstances != null &&
                    mountedInstances.TryGetValue(entry.InstanceKey, out GameObject go) &&
                    go != null)
                {
                    worldPos = go.transform.position;
                }
                else if (!includeUnmountedFallback)
                {
                    // Live rooms only emit surface influence from actually mounted visible instances
                    // so failed or pending async loads never produce ghost melt/light pools.
                    continue;
                }
                else if (roomBinding != null &&
                         roomBinding.TryResolveTargetAnchor(entry.Kind, entry.TargetId, out Transform parentTf, out Vector3 baseOffset) &&
                         parentTf != null)
                {
                    worldPos = parentTf.TransformPoint(baseOffset + entry.LocalPose.Position.ToUnity());
                }
                else if (roomBinding != null && roomBinding.RootTransform != null)
                {
                    worldPos = roomBinding.RootTransform.TransformPoint(entry.LocalPose.Position.ToUnity());
                }
                else
                {
                    worldPos = entry.LocalPose.Position.ToUnity();
                }

                results.Add(ext.ToWorldEmitter(entry.InstanceKey, worldPos, scaleX, scaleZ));
            }
        }
    }
}
