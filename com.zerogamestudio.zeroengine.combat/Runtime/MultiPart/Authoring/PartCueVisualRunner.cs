using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace ZeroEngine.Combat.MultiPart
{
    /// <summary>
    /// Gameplay-agnostic configuration payload driving <see cref="PartCueVisualRunner"/>.
    /// </summary>
    public struct PartVisualCueProfile
    {
        public bool EnablePartAfterimages;
        public IReadOnlyList<string> AfterimagePartSlots;
        public Material AfterimageMaterial;
        public int AfterimagePoolSize;
        public float AfterimageDuration;
        public float AfterimageCaptureInterval;
        public float MotionTrailSpeedThreshold;
        public Color AfterimageTint;
        public int AfterimageSortingOrderOffset;

        public bool EnableBeamOriginFx;
        public Material ChargeRingMaterial;
        public Material ActiveFlareMaterial;
        public float ChargeRingSize;
        public float ActiveFlareSize;
        public string OriginSortingLayerName;
        public int OriginSortingOrder;
    }

    /// <summary>
    /// Zero-prefab-component runtime presentation runner driven by multi-part combat cues.
    /// Subscribes to <see cref="ICombatCueSource.CueEmitted"/> and drives caller-clocked
    /// sprite afterimages plus compact beam lock-on rings and active origin flares.
    /// Self-hosted on an ephemeral HideFlags.DontSave GameObject so fading trails complete smoothly
    /// across state exits while auto-clearing on owner pool/disable and auto-destroying with the owner.
    /// </summary>
    public sealed class PartCueVisualRunner : MonoBehaviour
    {
        private static readonly int ChargeModeId = Shader.PropertyToID("_ChargeMode");
        private static readonly int ProgressId = Shader.PropertyToID("_Progress");
        private static readonly int FlowTimeId = Shader.PropertyToID("_FlowTime");
        private static readonly int IntensityId = Shader.PropertyToID("_Intensity");

        private sealed class TransformReferenceComparer : IEqualityComparer<Transform>
        {
            public static readonly TransformReferenceComparer Instance = new();
            public bool Equals(Transform x, Transform y) => ReferenceEquals(x, y);
            public int GetHashCode(Transform obj) => RuntimeHelpers.GetHashCode(obj);
        }

        private static readonly Dictionary<Transform, PartCueVisualRunner> ActiveRunners = new(TransformReferenceComparer.Instance);

        public static int ActiveRunnerCount => ActiveRunners.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            if (ActiveRunners.Count > 0)
            {
                var snapshot = new List<PartCueVisualRunner>(ActiveRunners.Values);
                ActiveRunners.Clear();
                for (int i = 0; i < snapshot.Count; i++)
                {
                    var runner = snapshot[i];
                    if (!runner) continue;
                    if (Application.isPlaying) Destroy(runner.gameObject);
                    else DestroyImmediate(runner.gameObject);
                }
            }
            else
            {
                ActiveRunners.Clear();
            }
        }

        public static PartCueVisualRunner Acquire(Transform owner, ICombatCueSource cueSource)
        {
            if (!owner || cueSource == null) return null;

            if (ActiveRunners.TryGetValue(owner, out var existing) && existing)
            {
                existing.BindSource(owner, cueSource);
                return existing;
            }

            var hostGo = new GameObject($"[PartCueVisualHost_{owner.name}]");
            hostGo.hideFlags = Application.isPlaying ? HideFlags.DontSaveInBuild : HideFlags.DontSave;
            var runner = hostGo.AddComponent<PartCueVisualRunner>();
            runner.BindSource(owner, cueSource);
            ActiveRunners[owner] = runner;
            return runner;
        }

        private sealed class SpriteAfterimagePool
        {
            private struct Entry
            {
                public bool Active;
                public float Age;
                public float Duration;
                public Sprite Sprite;
                public Vector3 Position;
                public Vector3 Scale;
                public Quaternion Rotation;
                public bool FlipX;
                public bool FlipY;
                public int SortingLayer;
                public int SortingOrder;
                public Color Color;
            }

            private readonly SpriteRenderer[] targets;
            private readonly Entry[] entries;
            private int next;

            public int ActiveCount { get; private set; }

            public SpriteAfterimagePool(SpriteRenderer[] renderers)
            {
                targets = renderers ?? Array.Empty<SpriteRenderer>();
                entries = new Entry[targets.Length];
                Clear();
            }

            public bool TryCapture(
                SpriteRenderer source,
                float duration,
                Color tint,
                bool replaceOldest = true,
                int sortingOrderOffset = 0,
                Vector3? worldPosition = null)
            {
                if (!source || !source.sprite || source.drawMode != SpriteDrawMode.Simple ||
                    !Finite(duration) || duration <= 0f || !Finite(tint))
                    return false;

                var position = worldPosition ?? source.transform.position;
                var scale = source.transform.lossyScale;
                var rotation = source.transform.rotation;
                var color = source.color * tint;
                long order = (long)source.sortingOrder + sortingOrderOffset;
                if (!Finite(position) || !Finite(scale) || !Finite(rotation) || !Finite(color) ||
                    order < short.MinValue || order > short.MaxValue)
                    return false;

                for (int i = 0; i < targets.Length; i++)
                {
                    if (targets[i] == source) return false;
                }

                int slot = FindSlot(replaceOldest);
                if (slot < 0) return false;

                if (!entries[slot].Active) ActiveCount++;
                entries[slot] = new Entry
                {
                    Active = true,
                    Duration = duration,
                    Sprite = source.sprite,
                    Position = position,
                    Scale = scale,
                    Rotation = rotation,
                    FlipX = source.flipX,
                    FlipY = source.flipY,
                    SortingLayer = source.sortingLayerID,
                    SortingOrder = (int)order,
                    Color = color
                };
                next = (slot + 1) % entries.Length;
                Draw(slot, 1f);
                return true;
            }

            public bool Advance(float delta, float intensity = 1f)
            {
                if (!Finite(delta) || delta < 0f) delta = 0f;
                intensity = Finite(intensity) ? Mathf.Clamp01(intensity) : 0f;
                for (int i = 0; i < entries.Length; i++)
                {
                    if (!entries[i].Active) continue;
                    entries[i].Age += delta;
                    if (!targets[i] || entries[i].Age >= entries[i].Duration)
                        Release(i);
                    else
                        Draw(i, intensity);
                }
                return ActiveCount > 0;
            }

            public void Clear()
            {
                for (int i = 0; i < entries.Length; i++)
                    Release(i);
                next = 0;
            }

            private int FindSlot(bool replaceOldest)
            {
                int oldest = -1;
                for (int offset = 0; offset < entries.Length; offset++)
                {
                    int i = (next + offset) % entries.Length;
                    if (!targets[i]) continue;
                    if (!entries[i].Active) return i;
                    if (oldest < 0 || entries[i].Age > entries[oldest].Age) oldest = i;
                }
                return replaceOldest ? oldest : -1;
            }

            private void Draw(int index, float intensity)
            {
                var target = targets[index];
                var pose = entries[index];
                target.enabled = intensity > 0.001f;
                target.sprite = pose.Sprite;
                target.transform.SetPositionAndRotation(pose.Position, pose.Rotation);
                var parentScale = target.transform.parent ? target.transform.parent.lossyScale : Vector3.one;
                target.transform.localScale = new Vector3(
                    Divide(pose.Scale.x, parentScale.x),
                    Divide(pose.Scale.y, parentScale.y),
                    Divide(pose.Scale.z, parentScale.z));
                target.flipX = pose.FlipX;
                target.flipY = pose.FlipY;
                target.sortingLayerID = pose.SortingLayer;
                target.sortingOrder = pose.SortingOrder;
                var color = pose.Color;
                color.a *= intensity * Mathf.Clamp01(1f - pose.Age / pose.Duration);
                target.color = color;
            }

            private void Release(int index)
            {
                if (entries[index].Active) ActiveCount--;
                entries[index] = default;
                if (!targets[index]) return;
                targets[index].enabled = false;
                targets[index].sprite = null;
            }

            private static float Divide(float value, float divisor) => Mathf.Abs(divisor) > 0.0001f ? value / divisor : 0f;
            private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
            private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
            private static bool Finite(Quaternion value) => Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w);
            private static bool Finite(Color value) => Finite(value.r) && Finite(value.g) && Finite(value.b) && Finite(value.a);
        }

        private sealed class PartTracker
        {
            public string SlotId;
            public Transform PartTransform;
            public SpriteRenderer SourceRenderer;
            public Vector3 LastPosition;
            public bool HasLastPosition;
            public float CaptureCooldown;
            public bool ThrustActive;
        }

        private sealed class BeamCueVisual
        {
            public string SlotId;
            public Transform PartTransform;
            public bool IsCharge;
            public float Elapsed;
            public float Duration;
            public float FlowTime;
            public GameObject QuadGo;
            public MeshRenderer Renderer;
            public MaterialPropertyBlock Mpb;
        }

        private readonly List<PartTracker> trackers = new(6);
        private readonly Dictionary<string, BeamCueVisual> activeCueVisuals = new(6, StringComparer.Ordinal);
        private readonly List<string> expiredKeys = new(6);

        private Transform ownerTransform;
        private ICombatCueSource cueSource;
        private bool subscribed;
        private bool clearedWhileInactive;

        private object activeProfileToken;
        private PartVisualCueProfile activeProfile;
        private bool afterimagesEnabled;
        private bool beamOriginEnabled;
        private int resolvedOriginSortingLayerId;

        private SpriteRenderer[] afterimageRenderers;
        private Material appliedAfterimageMaterial;
        private SpriteAfterimagePool afterimagePool;
        private Mesh unitQuadMesh;

        public int ActiveAfterimageCount => afterimagePool != null ? afterimagePool.ActiveCount : 0;

        public int ActiveOriginVisualCount
        {
            get
            {
                int count = 0;
                foreach (var vis in activeCueVisuals.Values)
                {
                    if (vis?.QuadGo && vis.QuadGo.activeSelf) count++;
                }
                return count;
            }
        }

        private void BindSource(Transform owner, ICombatCueSource source)
        {
            ownerTransform = owner;
            if (ReferenceEquals(cueSource, source))
            {
                if (!subscribed && cueSource != null)
                {
                    cueSource.CueEmitted += HandleCueEmitted;
                    subscribed = true;
                }
                return;
            }

            if (cueSource != null && subscribed)
            {
                cueSource.CueEmitted -= HandleCueEmitted;
                subscribed = false;
            }

            cueSource = source;
            if (cueSource != null)
            {
                cueSource.CueEmitted += HandleCueEmitted;
                subscribed = true;
            }
        }

        public void ActivateProfile(object token, in PartVisualCueProfile profile)
        {
            activeProfileToken = token;
            activeProfile = profile;
            afterimagesEnabled = profile.EnablePartAfterimages;
            beamOriginEnabled = profile.EnableBeamOriginFx;
            resolvedOriginSortingLayerId = ResolveSortingLayerId(profile.OriginSortingLayerName);

            if (afterimagesEnabled)
            {
                EnsureAfterimagePool(profile.AfterimagePoolSize, profile.AfterimageMaterial);
                RebuildTrackers(profile.AfterimagePartSlots);
            }
            else
            {
                for (int i = 0; i < trackers.Count; i++)
                    trackers[i].ThrustActive = false;
            }

            if (!beamOriginEnabled)
            {
                HideAllBeamOriginVisuals();
            }
            else
            {
                foreach (var vis in activeCueVisuals.Values)
                {
                    if (vis?.Renderer)
                    {
                        vis.Renderer.sortingLayerID = resolvedOriginSortingLayerId;
                        vis.Renderer.sortingOrder = activeProfile.OriginSortingOrder;
                    }
                }
            }
        }

        public void DeactivateProfile(object token)
        {
            if (!ReferenceEquals(activeProfileToken, token)) return;

            activeProfileToken = null;
            afterimagesEnabled = false;
            beamOriginEnabled = false;

            for (int i = 0; i < trackers.Count; i++)
            {
                trackers[i].ThrustActive = false;
                trackers[i].HasLastPosition = false;
            }

            HideAllBeamOriginVisuals();
            // Intentionally keep existing afterimagePool entries alive so trailing afterimages fade out naturally.
        }

        /// <summary>
        /// Advances afterimage sampling/fading and beam origin presentation by a caller-supplied delta time.
        /// Invoked automatically in <see cref="LateUpdate"/> at runtime and callable directly in tests.
        /// </summary>
        public void Step(float deltaTime)
        {
            if (!ownerTransform)
            {
                DestroySelf();
                return;
            }

            if (!ownerTransform.gameObject.activeInHierarchy)
            {
                if (!clearedWhileInactive)
                {
                    ClearAllPresentation(resetProfile: true);
                    clearedWhileInactive = true;
                }
                return;
            }

            clearedWhileInactive = false;
            float dt = Mathf.Max(0f, deltaTime);
            UpdatePartAfterimages(dt);
            UpdateBeamOriginVisuals(dt);
        }

        private void UnregisterFromActiveRunners()
        {
            if (!ReferenceEquals(ownerTransform, null)
                && ActiveRunners.TryGetValue(ownerTransform, out var current)
                && ReferenceEquals(current, this))
            {
                ActiveRunners.Remove(ownerTransform);
            }
            ownerTransform = null;
        }

        private void ReleaseResources()
        {
            UnregisterFromActiveRunners();

            if (cueSource != null && subscribed)
            {
                cueSource.CueEmitted -= HandleCueEmitted;
                subscribed = false;
            }

            ClearAllPresentation(resetProfile: true);

            if (unitQuadMesh)
            {
                DestroyObjectSafe(unitQuadMesh);
                unitQuadMesh = null;
            }
        }

        private void DestroySelf()
        {
            ReleaseResources();
            DestroyObjectSafe(gameObject);
        }

        private void OnDestroy()
        {
            ReleaseResources();
        }

        private void LateUpdate()
        {
            if (!ownerTransform)
            {
                DestroySelf();
                return;
            }

            float dt = cueSource != null ? Mathf.Max(0f, cueSource.CueDeltaTime) : Time.deltaTime;
            Step(dt);
        }

        private static void DestroyObjectSafe(UnityEngine.Object obj)
        {
            if (!obj) return;
            if (Application.isPlaying)
                Destroy(obj);
            else
                DestroyImmediate(obj);
        }

        private static int ResolveSortingLayerId(string layerName)
        {
            if (!string.IsNullOrEmpty(layerName))
            {
                int id = SortingLayer.NameToID(layerName);
                if (id != 0 || string.Equals(layerName, "Default", StringComparison.Ordinal))
                    return id;
            }
            return 0;
        }

        private void EnsureAfterimagePool(int requestedSize, Material mat)
        {
            if (afterimagePool == null)
            {
                int count = Mathf.Clamp(requestedSize > 0 ? requestedSize : 24, 6, 48);
                afterimageRenderers = new SpriteRenderer[count];
                for (int i = 0; i < count; i++)
                {
                    var go = new GameObject($"Afterimage_{i}");
                    go.transform.SetParent(transform, false);
                    var sr = go.AddComponent<SpriteRenderer>();
                    sr.enabled = false;
                    if (mat) sr.sharedMaterial = mat;
                    afterimageRenderers[i] = sr;
                }
                appliedAfterimageMaterial = mat;
                afterimagePool = new SpriteAfterimagePool(afterimageRenderers);
                return;
            }

            if (mat && appliedAfterimageMaterial != mat && afterimageRenderers != null)
            {
                for (int i = 0; i < afterimageRenderers.Length; i++)
                {
                    if (afterimageRenderers[i]) afterimageRenderers[i].sharedMaterial = mat;
                }
                appliedAfterimageMaterial = mat;
            }
        }

        private void RebuildTrackers(IReadOnlyList<string> slots)
        {
            if (cueSource == null || slots == null || slots.Count == 0)
            {
                trackers.Clear();
                return;
            }

            // Preserve existing tracker velocity continuity when transitioning between consecutive visual states.
            var previousPositions = new Dictionary<string, Vector3>(trackers.Count, StringComparer.Ordinal);
            for (int i = 0; i < trackers.Count; i++)
            {
                var t = trackers[i];
                if (t.HasLastPosition && !string.IsNullOrEmpty(t.SlotId))
                    previousPositions[t.SlotId] = t.LastPosition;
            }

            trackers.Clear();
            for (int i = 0; i < slots.Count; i++)
            {
                string slotId = slots[i];
                if (string.IsNullOrEmpty(slotId) || !cueSource.TryGetPartTransform(slotId, out var part) || !part)
                    continue;

                var sr = FindPrimaryPartSprite(part);
                Vector3 lastPos = previousPositions.TryGetValue(slotId, out var prev) ? prev : part.position;
                trackers.Add(new PartTracker
                {
                    SlotId = slotId,
                    PartTransform = part,
                    SourceRenderer = sr,
                    LastPosition = lastPos,
                    HasLastPosition = true
                });
            }
        }

        private static SpriteRenderer FindPrimaryPartSprite(Transform part)
        {
            if (!part) return null;
            Transform named = part.Find("Core/Sprite") ?? part.Find("Sprite");
            if (named && named.TryGetComponent<SpriteRenderer>(out var exact))
                return exact;
            return part.GetComponentInChildren<SpriteRenderer>(true);
        }

        private void HandleCueEmitted(CombatCue cue)
        {
            if (string.IsNullOrEmpty(cue.CueId)) return;

            switch (cue.CueId)
            {
                case "presentation_reset":
                    ClearAllPresentation(resetProfile: !ownerTransform || !ownerTransform.gameObject.activeInHierarchy);
                    break;

                case "part_thrust":
                    if (afterimagesEnabled)
                        SetPartThrustState(cue.PartSlotId, cue.Phase == CombatCuePhase.Active);
                    break;

                case "beam_anticipate":
                    if (beamOriginEnabled)
                        ShowBeamOriginVisual(cue.PartSlotId, isCharge: true, duration: Mathf.Max(0.1f, cue.Duration));
                    break;

                case "beam_active":
                    if (beamOriginEnabled)
                        ShowBeamOriginVisual(cue.PartSlotId, isCharge: false, duration: 0f);
                    break;

                case "beam_end":
                    HideBeamOriginVisual(cue.PartSlotId);
                    break;
            }
        }

        private void SetPartThrustState(string slotId, bool active)
        {
            for (int i = 0; i < trackers.Count; i++)
            {
                if (string.Equals(trackers[i].SlotId, slotId, StringComparison.Ordinal))
                {
                    trackers[i].ThrustActive = active;
                    if (active) trackers[i].CaptureCooldown = 0f;
                    break;
                }
            }
        }

        private void ShowBeamOriginVisual(string slotId, bool isCharge, float duration)
        {
            if (string.IsNullOrEmpty(slotId) || cueSource == null
                || !cueSource.TryGetPartTransform(slotId, out var part) || !part)
                return;

            Material mat = isCharge ? activeProfile.ChargeRingMaterial : activeProfile.ActiveFlareMaterial;
            if (!mat) return;

            if (!activeCueVisuals.TryGetValue(slotId, out var vis) || vis == null || !vis.QuadGo)
            {
                vis = CreateCueVisual(slotId, part);
                activeCueVisuals[slotId] = vis;
            }

            vis.PartTransform = part;
            vis.IsCharge = isCharge;
            vis.Elapsed = 0f;
            vis.Duration = duration;
            vis.FlowTime = 0f;
            vis.Renderer.sharedMaterial = mat;
            vis.Renderer.sortingLayerID = resolvedOriginSortingLayerId;
            vis.Renderer.sortingOrder = activeProfile.OriginSortingOrder;
            vis.QuadGo.SetActive(true);
            SyncCueVisualTransformAndUniforms(vis);
        }

        private void HideBeamOriginVisual(string slotId)
        {
            if (string.IsNullOrEmpty(slotId)) return;
            if (activeCueVisuals.TryGetValue(slotId, out var vis) && vis?.QuadGo)
                vis.QuadGo.SetActive(false);
        }

        private void HideAllBeamOriginVisuals()
        {
            foreach (var vis in activeCueVisuals.Values)
            {
                if (vis?.QuadGo) vis.QuadGo.SetActive(false);
            }
        }

        private BeamCueVisual CreateCueVisual(string slotId, Transform part)
        {
            EnsureUnitQuad();
            var go = new GameObject($"OriginFx_{slotId}");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = unitQuadMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sortingLayerID = resolvedOriginSortingLayerId;
            mr.sortingOrder = activeProfile.OriginSortingOrder;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;

            return new BeamCueVisual
            {
                SlotId = slotId,
                PartTransform = part,
                QuadGo = go,
                Renderer = mr,
                Mpb = new MaterialPropertyBlock()
            };
        }

        private void UpdatePartAfterimages(float dt)
        {
            if (afterimagePool == null) return;

            if (afterimagesEnabled)
            {
                float speedThreshold = activeProfile.MotionTrailSpeedThreshold;
                float duration = Mathf.Max(0.05f, activeProfile.AfterimageDuration);
                float captureInterval = Mathf.Max(0.015f, activeProfile.AfterimageCaptureInterval);
                Color tint = activeProfile.AfterimageTint;
                int sortingOffset = activeProfile.AfterimageSortingOrderOffset;

                for (int i = 0; i < trackers.Count; i++)
                {
                    var tr = trackers[i];
                    if (!tr.PartTransform || !tr.PartTransform.gameObject.activeInHierarchy || !tr.SourceRenderer)
                    {
                        tr.HasLastPosition = false;
                        continue;
                    }

                    Vector3 pos = tr.PartTransform.position;
                    float speed = tr.HasLastPosition && dt > 0.0001f
                        ? Vector3.Distance(pos, tr.LastPosition) / dt
                        : 0f;
                    tr.LastPosition = pos;
                    tr.HasLastPosition = true;

                    bool shouldTrail = tr.ThrustActive || speed >= speedThreshold;
                    if (shouldTrail && dt > 0f)
                    {
                        tr.CaptureCooldown -= dt;
                        if (tr.CaptureCooldown <= 0f)
                        {
                            afterimagePool.TryCapture(
                                tr.SourceRenderer,
                                duration,
                                tint,
                                replaceOldest: true,
                                sortingOrderOffset: sortingOffset);
                            tr.CaptureCooldown = captureInterval;
                        }
                    }
                }
            }

            afterimagePool.Advance(dt, 1f);
        }

        private void UpdateBeamOriginVisuals(float dt)
        {
            if (activeCueVisuals.Count == 0) return;
            expiredKeys.Clear();

            foreach (var kv in activeCueVisuals)
            {
                var vis = kv.Value;
                if (vis == null || !vis.QuadGo || !vis.QuadGo.activeSelf) continue;
                if (!vis.PartTransform || !vis.PartTransform.gameObject.activeInHierarchy)
                {
                    vis.QuadGo.SetActive(false);
                    continue;
                }

                vis.Elapsed += dt;
                vis.FlowTime += dt;
                SyncCueVisualTransformAndUniforms(vis);

                if (vis.IsCharge && vis.Duration > 0f && vis.Elapsed > vis.Duration + 0.15f)
                    expiredKeys.Add(kv.Key);
            }

            for (int i = 0; i < expiredKeys.Count; i++)
                HideBeamOriginVisual(expiredKeys[i]);
        }

        private void SyncCueVisualTransformAndUniforms(BeamCueVisual vis)
        {
            Vector3 p = vis.PartTransform.position;
            vis.QuadGo.transform.SetPositionAndRotation(
                new Vector3(p.x, p.y, 0f),
                vis.PartTransform.rotation);
            float size = vis.IsCharge ? activeProfile.ChargeRingSize : activeProfile.ActiveFlareSize;
            vis.QuadGo.transform.localScale = new Vector3(size, size, 1f);

            float progress = vis.IsCharge && vis.Duration > 0f
                ? Mathf.Clamp01(vis.Elapsed / vis.Duration)
                : 1f;
            vis.Mpb.SetFloat(ChargeModeId, vis.IsCharge ? 1f : 0f);
            vis.Mpb.SetFloat(ProgressId, progress);
            vis.Mpb.SetFloat(FlowTimeId, vis.FlowTime);
            vis.Mpb.SetFloat(IntensityId, 1f);
            vis.Renderer.SetPropertyBlock(vis.Mpb);
        }

        private void ClearAllPresentation(bool resetProfile = false)
        {
            if (resetProfile)
            {
                activeProfileToken = null;
                afterimagesEnabled = false;
                beamOriginEnabled = false;
            }

            afterimagePool?.Clear();
            for (int i = 0; i < trackers.Count; i++)
            {
                trackers[i].ThrustActive = false;
                trackers[i].HasLastPosition = false;
            }
            HideAllBeamOriginVisuals();
        }

        private void EnsureUnitQuad()
        {
            if (unitQuadMesh) return;
            unitQuadMesh = new Mesh { name = "ZeroEngine_OriginQuad2D", hideFlags = HideFlags.DontSave };
            unitQuadMesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3( 0.5f, -0.5f, 0f),
                new Vector3( 0.5f,  0.5f, 0f),
                new Vector3(-0.5f,  0.5f, 0f),
            };
            unitQuadMesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f),
            };
            unitQuadMesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            unitQuadMesh.RecalculateBounds();
        }
    }
}
