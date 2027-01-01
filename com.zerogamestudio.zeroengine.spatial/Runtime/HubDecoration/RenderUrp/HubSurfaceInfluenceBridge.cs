using System;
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

        public SurfaceInfluenceEmitter ToWorldEmitter(
            string emitterId,
            Vector3 worldPosition,
            float scaleX = 1f,
            float scaleZ = 1f,
            float yawDegrees = 0f)
        {
            float sx = Mathf.Max(0.25f, Mathf.Abs(scaleX));
            float sz = Mathf.Max(0.25f, Mathf.Abs(scaleZ));
            float rad = yawDegrees * Mathf.Deg2Rad;
            float cos = Mathf.Cos(rad);
            float sin = Mathf.Sin(rad);
            float absCos = Mathf.Abs(cos);
            float absSin = Mathf.Abs(sin);

            // Rotate local offset in XZ and project elliptical radii onto world XZ axes
            Vector2 scaledOff = new Vector2(localOffsetXZ.x * sx, localOffsetXZ.y * sz);
            Vector2 rotOff = new Vector2(
                scaledOff.x * cos + scaledOff.y * sin,
                -scaledOff.x * sin + scaledOff.y * cos);

            Vector2 ProjectRadii(Vector2 r)
            {
                float rx = r.x * sx;
                float rz = r.y * sz;
                return new Vector2(
                    rx * absCos + rz * absSin,
                    rx * absSin + rz * absCos);
            }

            return new SurfaceInfluenceEmitter
            {
                emitterId = emitterId ?? string.Empty,
                positionXZ = new Vector2(worldPosition.x + rotOff.x, worldPosition.z + rotOff.y),
                contactAO = contactAO,
                aoRadiusXZ = ProjectRadii(aoRadiusXZ),
                coverageRemoval = coverageRemoval,
                removalRadiusXZ = ProjectRadii(removalRadiusXZ),
                coverageAddition = coverageAddition,
                additionRadiusXZ = ProjectRadii(additionRadiusXZ),
                bounceColor = bounceColor,
                bounceIntensity = bounceIntensity,
                bounceRadiusXZ = ProjectRadii(bounceRadiusXZ)
            };
        }
    }

    /// <summary>
    /// Collects world-space <see cref="SurfaceInfluenceEmitter"/> records from all resolved/mounted
    /// decorations carrying a <see cref="HubSurfaceInfluenceExtension"/>, ready for <see cref="SurfaceInfluenceMap.Bake"/>.
    /// Respects real world <c>lossyScale</c> and yaw rotation so rotated props cast accurate melt &amp; light pools.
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
                float yawDeg = entry.LocalPose.EulerAngles.Y;

                if (mountedInstances != null &&
                    mountedInstances.TryGetValue(entry.InstanceKey, out GameObject go) &&
                    go != null)
                {
                    // Prefer the logical PoseRoot transform (direct parent of Handle.Instance or its motion pivot)
                    // so visual slide animations never lag behind baked snow-melt / warm-light pools.
                    Transform refTf = ResolveLogicalPoseTransform(go.transform);
                    worldPos = refTf.position;
                    Vector3 lossy = refTf.lossyScale;
                    scaleX = Mathf.Max(0.25f, Mathf.Abs(lossy.x));
                    scaleZ = Mathf.Max(0.25f, Mathf.Abs(lossy.z));
                    yawDeg = refTf.eulerAngles.y;
                }
                else if (!includeUnmountedFallback)
                {
                    continue;
                }
                else if (roomBinding != null &&
                         roomBinding.TryResolveTargetAnchor(entry.Kind, entry.TargetId, out Transform parentTf, out Vector3 baseOffset) &&
                         parentTf != null)
                {
                    worldPos = parentTf.TransformPoint(baseOffset + entry.LocalPose.Position.ToUnity());
                    Vector3 parentLossy = parentTf.lossyScale;
                    scaleX = Mathf.Max(0.25f, Mathf.Abs(parentLossy.x * entry.LocalPose.Scale.X));
                    scaleZ = Mathf.Max(0.25f, Mathf.Abs(parentLossy.z * entry.LocalPose.Scale.Z));
                    yawDeg = parentTf.eulerAngles.y + entry.LocalPose.EulerAngles.Y;
                }
                else if (roomBinding != null && roomBinding.RootTransform != null)
                {
                    worldPos = roomBinding.RootTransform.TransformPoint(entry.LocalPose.Position.ToUnity());
                    yawDeg = roomBinding.RootTransform.eulerAngles.y + entry.LocalPose.EulerAngles.Y;
                }
                else
                {
                    worldPos = entry.LocalPose.Position.ToUnity();
                }

                results.Add(ext.ToWorldEmitter(entry.InstanceKey, worldPos, scaleX, scaleZ, yawDeg));
            }
        }

        private static Transform ResolveLogicalPoseTransform(Transform instanceTf)
        {
            if (instanceTf == null)
                return null;
            Transform cur = instanceTf;
            for (int depth = 0; depth < 3 && cur != null; depth++)
            {
                if (cur.GetComponent<HubDecorationPoseRootMarker>() != null)
                    return cur;
                cur = cur.parent;
            }
            return instanceTf;
        }
    }

    /// <summary>
    /// Reusable zero-glue <see cref="IHubPresentationLifecycleContributor"/> that hashes mounted
    /// <see cref="SurfaceInfluenceEmitter"/> changes, coalesces same-frame PlayMode rebakes, and throttles
    /// continuous drag updates (with an immediate final flush once motion stops) before invoking a game's
    /// surface-map rebake callback.
    /// </summary>
    public sealed class HubUrpSurfaceInfluenceContributor : IHubPresentationLifecycleContributor
    {
        private sealed class CoalesceDriver : MonoBehaviour
        {
            private readonly List<HubUrpSurfaceInfluenceContributor> _pending = new List<HubUrpSurfaceInfluenceContributor>();

            public void Enqueue(HubUrpSurfaceInfluenceContributor contributor)
            {
                if (contributor != null && !_pending.Contains(contributor))
                    _pending.Add(contributor);
            }

            public void Remove(HubUrpSurfaceInfluenceContributor contributor) => _pending.Remove(contributor);

            private void LateUpdate()
            {
                if (!ReferenceEquals(_sharedDriver, this))
                {
                    Destroy(gameObject);
                    return;
                }
                if (_pending.Count == 0)
                    return;
                float now = Time.unscaledTime;
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    var c = _pending[i];
                    if (c == null || c._disposed || !c._hasPendingFlush)
                    {
                        _pending.RemoveAt(i);
                        continue;
                    }
                    if (c.TryFlushIfDue(now))
                        _pending.RemoveAt(i);
                }
            }

            private void OnDestroy()
            {
                if (ReferenceEquals(_sharedDriver, this))
                    _sharedDriver = null;
            }
        }

        private static CoalesceDriver _sharedDriver;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticDriver()
        {
            var existing = _sharedDriver;
            _sharedDriver = null;
            if (existing != null)
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(existing.gameObject);
                else
                    UnityEngine.Object.DestroyImmediate(existing.gameObject);
            }
        }

        private readonly Action<IReadOnlyList<SurfaceInfluenceEmitter>> _publishEmitters;
        private readonly float _minIntervalSeconds;
        private readonly List<SurfaceInfluenceEmitter> _emitters = new List<SurfaceInfluenceEmitter>();
        private readonly List<SurfaceInfluenceEmitter> _published = new List<SurfaceInfluenceEmitter>();

        private ulong _lastHash;
        private bool _hasPublished;
        private bool _hasPendingFlush;
        private float _lastPublishUnscaledTime = -10f;
        private bool _disposed;

        public HubUrpSurfaceInfluenceContributor(
            Action<IReadOnlyList<SurfaceInfluenceEmitter>> publishEmitters,
            float throttleIntervalSeconds = 0.08f)
        {
            _publishEmitters = publishEmitters ?? throw new ArgumentNullException(nameof(publishEmitters));
            _minIntervalSeconds = Mathf.Clamp(throttleIntervalSeconds, 0f, 0.5f);
        }

        public void BeforeMount(in HubPresentationPreMountContext context)
        {
            // Surface emitters depend on mounted instances; handled in Apply().
        }

        public void Apply(in HubPresentationApplyContext context)
        {
            if (_disposed)
                return;

            HubUrpSurfaceInfluenceCollector.CollectWorldEmitters(
                context.Composition,
                context.Catalog,
                context.RoomBinding,
                context.MountedInstances,
                _emitters,
                includeUnmountedFallback: false);

            ulong hash = ComputeEmittersHash(_emitters);
            if (_hasPublished && hash == _lastHash)
                return;

            _lastHash = hash;
            _hasPublished = true;
            _published.Clear();
            _published.AddRange(_emitters);

            if (Application.isPlaying)
            {
                _hasPendingFlush = true;
                EnsureDriver().Enqueue(this);
            }
            else
            {
                _hasPendingFlush = false;
                _publishEmitters(_published);
            }
        }

        public void AfterUnmountAll() => ClearPublished();

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            ClearPublished();
        }

        private bool TryFlushIfDue(float now)
        {
            if (!_hasPendingFlush || _disposed)
                return true;
            if (_minIntervalSeconds > 0f && now - _lastPublishUnscaledTime < _minIntervalSeconds)
                return false;

            _hasPendingFlush = false;
            _lastPublishUnscaledTime = now;
            _publishEmitters(_published);
            return true;
        }

        private void ClearPublished()
        {
            bool hadState = _hasPublished || _hasPendingFlush;
            _emitters.Clear();
            _published.Clear();
            _lastHash = 0UL;
            _hasPublished = false;
            _hasPendingFlush = false;
            _lastPublishUnscaledTime = -10f;
            if (_sharedDriver != null)
                _sharedDriver.Remove(this);
            if (hadState)
                _publishEmitters(null);
        }

        private static CoalesceDriver EnsureDriver()
        {
            if (_sharedDriver != null)
                return _sharedDriver;
            var go = new GameObject("[HubDecoration] SurfaceInfluenceCoalescer")
            {
                hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild
            };
            UnityEngine.Object.DontDestroyOnLoad(go);
            _sharedDriver = go.AddComponent<CoalesceDriver>();
            return _sharedDriver;
        }

        private static ulong ComputeEmittersHash(List<SurfaceInfluenceEmitter> emitters)
        {
            const ulong fnvOffset = 14695981039346656037UL;
            const ulong fnvPrime = 1099511628211UL;
            ulong h = fnvOffset;
            h = (h ^ (ulong)emitters.Count) * fnvPrime;
            for (int i = 0; i < emitters.Count; i++)
            {
                var e = emitters[i];
                h = MixString(h, e.emitterId);
                h = MixFloat(h, e.positionXZ.x);
                h = MixFloat(h, e.positionXZ.y);
                h = MixFloat(h, e.contactAO);
                h = MixFloat(h, e.aoRadiusXZ.x);
                h = MixFloat(h, e.aoRadiusXZ.y);
                h = MixFloat(h, e.coverageRemoval);
                h = MixFloat(h, e.removalRadiusXZ.x);
                h = MixFloat(h, e.removalRadiusXZ.y);
                h = MixFloat(h, e.coverageAddition);
                h = MixFloat(h, e.additionRadiusXZ.x);
                h = MixFloat(h, e.additionRadiusXZ.y);
                h = MixFloat(h, e.bounceIntensity);
                h = MixFloat(h, e.bounceRadiusXZ.x);
                h = MixFloat(h, e.bounceRadiusXZ.y);
                h = MixFloat(h, e.bounceColor.r);
                h = MixFloat(h, e.bounceColor.g);
                h = MixFloat(h, e.bounceColor.b);
            }
            return h;
        }

        private static ulong MixFloat(ulong h, float v)
        {
            int q = Mathf.RoundToInt(v * 1000f);
            return (h ^ unchecked((uint)q)) * 1099511628211UL;
        }

        private static ulong MixString(ulong h, string s)
        {
            if (string.IsNullOrEmpty(s)) return (h ^ 0xFFUL) * 1099511628211UL;
            for (int i = 0; i < s.Length; i++)
                h = (h ^ s[i]) * 1099511628211UL;
            return h;
        }
    }
}
