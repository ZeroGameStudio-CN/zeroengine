using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render
{
    /// <summary>Independent source lifetimes with one rendered appearance per status kind.</summary>
    public sealed class BodyVisualHost : IDisposable
    {
        private const int MaximumConcurrent = 16;
        private const int SmallParticleBudget = BodyVisual.MaximumSmallParticles;
        private static readonly int WorldDropsActiveId = Shader.PropertyToID("_WorldDropsActive");
        private static readonly int TintId = Shader.PropertyToID("_Tint");
        private static readonly int IntensityId = Shader.PropertyToID("_Intensity");
        private static readonly int OpacityId = Shader.PropertyToID("_Opacity");
        private static readonly int MotionSpeedId = Shader.PropertyToID("_MotionSpeed");
        private static readonly int DripPeriodId = Shader.PropertyToID("_DripPeriod");
        private static readonly int ClockId = Shader.PropertyToID("_BodyClock");
        private static readonly int RetiringId = Shader.PropertyToID("_BodyRetiring");
        private readonly Transform origin;
        private readonly Func<Renderer> body;
        private readonly Func<bool, IRenderPoseSource> sourceFactory;
        private readonly Func<float> clock;
        private readonly BodyVisualResources resources;
        private bool disposed, statusEffectsVisible = true;
        private VisualPalette palette;
        private float depthOffset;
        private bool externalBleedDropsManaged;
        private BleedWorldDrops.WorldSpaceMode terrainSpaceMode = BleedWorldDrops.WorldSpaceMode.Plane2D;
        private int terrain2DFloorMask, terrain2DWallMask, terrain2DOneWayLayer = -1;
        private BleedWorldDrops.FloorProbe terrain2DFloorProbe;
        private BleedWorldDrops.WallProbe terrain2DWallProbe;
        private int terrain3DMask = Physics.DefaultRaycastLayers;
        private float terrain3DMaxDistance = 12f;
        private QueryTriggerInteraction terrain3DTriggerInteraction = QueryTriggerInteraction.Ignore;
        private BleedWorldDrops.FloorProbe3D terrain3DFloorProbe;
        private BleedWorldDrops.WallProbe3D terrain3DWallProbe;
        private BodyVisibleBounds visibleBounds;
        private BleedWorldDrops bleedWorldDrops;
        private readonly List<BleedWorldDrops.WoundSite> bleedSites2D = new(4);
        private readonly List<BleedWorldDrops.WoundSite3D> bleedSites3D = new(4);
        private float lastBleedClock = -1f;
        private float lastBleedHostTime = -1f;
        private Color cachedBleedTint = new(0.78f, 0.035f, 0.055f, 0.95f);
        private float cachedBleedIntensity = 1f, cachedBleedOpacity = 1f, cachedBleedMotionSpeed = 0.8f, cachedBleedDripPeriod = 1.15f;
        private readonly BodyVisualBoundsCache boundsCache = new();
        public BodyVisualHost(Transform origin, Func<Renderer> body,
            Func<bool, IRenderPoseSource> sourceFactory, Func<float> clock, BodyVisualResources resources)
        {
            this.origin = origin ? origin : throw new ArgumentNullException(nameof(origin));
            this.body = body ?? throw new ArgumentNullException(nameof(body));
            this.sourceFactory = sourceFactory ?? throw new ArgumentNullException(nameof(sourceFactory));
            this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
            this.resources = resources;
        }
        public void SetStatusEffectsVisible(bool visible) => statusEffectsVisible = visible;
        public void SetPalette(VisualPalette value) => palette = value;
        /// <summary>Camera-facing depth bias along -forward to avoid 3D perspective Z-fighting (HD-2D). Keep 0 for 2D.</summary>
        public void SetDepthOffset(float overlayTowardCamera)
        {
            depthOffset = BodyVisualSettings.InRange(overlayTowardCamera, 0f, 1f) ? overlayTowardCamera : 0f;
            foreach (var group in groups.Values) group.Visual.SetDepthOffset(depthOffset);
            if (bleedWorldDrops != null && terrainSpaceMode == BleedWorldDrops.WorldSpaceMode.Billboard3D)
                bleedWorldDrops.DepthOffset = depthOffset;
        }
        /// <summary>Configures built-in 2D terrain probes for world-space bleed droplets and floor stains.</summary>
        public void ConfigureTerrain2D(int floorLayerMask, int wallLayerMask = 0, int oneWayPlatformLayer = -1,
            BleedWorldDrops.FloorProbe customFloorProbe = null, BleedWorldDrops.WallProbe customWallProbe = null)
        {
            terrainSpaceMode = BleedWorldDrops.WorldSpaceMode.Plane2D;
            terrain2DFloorMask = floorLayerMask;
            terrain2DWallMask = wallLayerMask;
            terrain2DOneWayLayer = oneWayPlatformLayer;
            terrain2DFloorProbe = customFloorProbe;
            terrain2DWallProbe = customWallProbe;
            RecreateOwnedBleedDropsIfActive();
        }
        /// <summary>Configures 3D / HD-2D billboard mode, 3D Physics.Raycast terrain probes, flat ground puddles, and depth offset.</summary>
        public void ConfigureTerrain3D(int layerMask = Physics.DefaultRaycastLayers, float maxDistance = 12f,
            BleedWorldDrops.FloorProbe3D customFloorProbe = null, BleedWorldDrops.WallProbe3D customWallProbe = null,
            float overlayDepthOffset = 0.015f, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.Ignore)
        {
            terrainSpaceMode = BleedWorldDrops.WorldSpaceMode.Billboard3D;
            terrain3DMask = layerMask;
            terrain3DMaxDistance = BodyVisualSettings.InRange(maxDistance, 0.1f, 500f) ? maxDistance : 12f;
            terrain3DTriggerInteraction = triggerInteraction;
            terrain3DFloorProbe = customFloorProbe;
            terrain3DWallProbe = customWallProbe;
            SetDepthOffset(overlayDepthOffset);
            RecreateOwnedBleedDropsIfActive();
        }
        /// <summary>Opt out of built-in BleedWorldDrops when an external caller (e.g. Spine pinned-wound view) owns them.</summary>
        public void SetExternalBleedDropsManaged(bool managed)
        {
            externalBleedDropsManaged = managed;
            if (managed && bleedWorldDrops != null)
            {
                bleedWorldDrops.Dispose();
                bleedWorldDrops = null;
                lastBleedClock = -1f;
            }
        }
        /// <summary>Opt in only for ordinary sprite renderers without custom world bounds or skinning.</summary>
        public void SetBodyBoundsCacheEligibility(Func<Renderer, bool> predicate) => boundsCache.SetEligibility(predicate);
        public int GetBodyBoundsReadCount() => boundsCache.NativeReadsThisPass;
        public bool HasPendingTail => (visibleBounds != null && visibleBounds.HasTextures) ||
                                      (bleedWorldDrops != null && bleedWorldDrops.HasActiveParticles);
        internal BleedWorldDrops OwnedBleedWorldDrops => bleedWorldDrops;
        internal BodyVisibleBounds OwnedVisibleBounds => visibleBounds;
        private bool IsAlive => !disposed && origin && origin.gameObject.activeInHierarchy;
        private bool clearing;
        private int advanceDepth;
        private bool renderPendingWhileAdvancing;
        private bool statusVisualsEnabled;
        private readonly List<Lease> active = new();
        private readonly Dictionary<BodyVisualKind, Group> groups = new();
        private readonly Dictionary<(bool includeWeapons, bool isBodyMask), BodyVisual.SharedSilhouette> sharedSilhouettes = new(4);
        private IRenderPoseSource sharedSourceBodyOnly;
        private IRenderPoseSource sharedSourceWithWeapons;
        private readonly RenderPoseSnapshot sharedSnapshotBodyOnly = new();
        private readonly RenderPoseSnapshot sharedSnapshotWithWeapons = new();
        public int ActiveCount => active.Count;
        public int RenderedCount => groups.Count;

        private BodyVisual.SharedSilhouette ResolveSharedSilhouette(BodyVisualSettings settings, Shader shader)
        {
            if ((int)settings.Kind < (int)BodyVisualKind.Frozen) return null;
            bool isBodyMask = shader != resources.Body;
            var key = (settings.IncludeWeapons, isBodyMask);
            if (!sharedSilhouettes.TryGetValue(key, out var shared))
            {
                shared = new BodyVisual.SharedSilhouette();
                sharedSilhouettes[key] = shared;
            }
            return shared;
        }

        private void BeginSharedSilhouettesFrame()
        {
            foreach (var shared in sharedSilhouettes.Values)
                shared.BeginFrame();
        }

        private void DisposeSharedSilhouettes()
        {
            Exception ignored = null;
            DisposeSharedSilhouettes(ref ignored);
            if (ignored != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ignored).Throw();
        }

        private void DisposeSharedSilhouettes(ref Exception firstError)
        {
            if (sharedSilhouettes.Count == 0)
                return;
            var toDispose = new List<BodyVisual.SharedSilhouette>(sharedSilhouettes.Values);
            sharedSilhouettes.Clear();
            foreach (var shared in toDispose)
            {
                try { shared.Dispose(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
            }
        }

        private sealed class Group
        {
            public BodyVisual Visual;
            public BodyVisualSettings Settings;
            public Shader Shader;
            public float StartedAt;
            public float Presence, UpdatedAt;
            public Func<float> Clock;
            public bool Retiring;
            public Action ReleaseResources;

            public void Dispose()
            {
                var release = ReleaseResources;
                ReleaseResources = null;
                Exception visualError = null;
                try
                {
                    Visual.Dispose();
                }
                catch (Exception ex)
                {
                    visualError = ex;
                }
                finally
                {
                    if (release != null)
                    {
                        if (visualError != null)
                        {
                            try { release(); }
                            catch (Exception releaseEx) { Debug.LogException(releaseEx); }
                        }
                        else
                        {
                            release();
                        }
                    }
                }
                if (visualError != null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(visualError).Throw();
            }
        }

        public sealed class Lease : IDisposable
        {
            private BodyVisualHost owner;
            private bool disposed;
            internal BodyVisual Visual;
            internal readonly BodyVisualSettings Settings;
            internal readonly Shader Shader;
            internal readonly float StartedAt;
            internal readonly float Duration;
            internal readonly Func<float> Clock;
            internal readonly bool HasClockOverride;
            internal readonly Func<Action> RetainResources;
            public bool IsActive => owner != null && owner.active.Contains(this);
            public event Action Ended;

            internal Lease(BodyVisualHost owner, BodyVisualSettings settings, Shader shader, float startedAt, float duration,
                Func<Action> retainResources, Func<float> clock)
            {
                this.owner = owner;
                Settings = settings.Copy();
                Shader = shader;
                StartedAt = startedAt;
                Duration = duration;
                HasClockOverride = clock != null;
                Clock = clock ?? owner.clock;
                RetainResources = retainResources;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                var previous = owner;
                owner = null;
                Exception removeError = null;
                try
                {
                    if (previous != null) previous.Remove(this);
                }
                catch (Exception ex)
                {
                    removeError = ex;
                }
                finally
                {
                    var ended = Ended;
                    Ended = null;
                    if (ended != null)
                    {
                        if (removeError != null)
                        {
                            try { ended(); }
                            catch (Exception endedEx) { Debug.LogException(endedEx); }
                        }
                        else
                        {
                            ended();
                        }
                    }
                }
                if (removeError != null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(removeError).Throw();
            }
        }

        public Lease Play(BodyVisualSettings settings, float duration = 0f,
            Func<Action> retainResources = null, Func<float> clockOverride = null)
        {
            if (!IsAlive || !body() || settings == null || !settings.IsValid ||
                float.IsNaN(duration) || float.IsInfinity(duration) || duration < 0f || clearing || active.Count >= MaximumConcurrent) return null;
            var prepared = settings.Copy();
            var selectedShader = ResolveShader(prepared);
            if (!selectedShader || !selectedShader.isSupported || selectedShader.FindPropertyIndex("_BodyClock") < 0 ||
                selectedShader.FindPropertyIndex("_Mode") < 0) return null;
            var lease = new Lease(this, prepared, selectedShader, (clockOverride ?? clock)(), duration, retainResources, clockOverride);
            active.Add(lease);
            if (!Refresh(prepared.Kind, prepared.Kind == BodyVisualKind.ShadowPulse)) { lease.Dispose(); return null; }
            Render();
            return lease.IsActive ? lease : null;
        }

        private Shader ResolveShader(BodyVisualSettings prepared)
        {
            var template = prepared.AppearanceTemplate;
            bool isVisibleStatusKind = prepared.Kind is BodyVisualKind.Poisoned or BodyVisualKind.Weakened or BodyVisualKind.Resonating;
            if (isVisibleStatusKind && resources.VisibleStatus && resources.VisibleStatus.isSupported &&
                resources.MaskReduction && resources.MaskReduction.isSupported)
            {
                if (!template || template.shader == resources.Surface)
                {
                    prepared.AppearanceTemplate = null;
                    return resources.VisibleStatus;
                }
            }
            if (prepared.Kind == BodyVisualKind.Bleeding && !template &&
                resources.BleedSurface && resources.BleedSurface.isSupported)
                return resources.BleedSurface;

            return template ? template.shader :
                (int)prepared.Kind >= (int)BodyVisualKind.Poisoned ? resources.Surface : resources.Body;
        }
        public void Advance()
        {
            if (!IsAlive || !body()) { Clear(); return; }
            advanceDepth++;
            bool threw = true;
            try
            {
                for (int i = active.Count - 1; i >= 0; i--)
                {
                    if (i >= active.Count) continue;
                    var lease = active[i];
                    float elapsed = Mathf.Max(0f, lease.Clock() - lease.StartedAt);
                    bool singlePulseEnded = lease.Settings.Kind == BodyVisualKind.ShadowPulse && !lease.Settings.Repeat && elapsed >= lease.Settings.PulseDuration;
                    if (singlePulseEnded || lease.Duration > 0f && elapsed >= lease.Duration) lease.Dispose();
                }
                threw = false;
            }
            finally
            {
                advanceDepth--;
                if (advanceDepth == 0)
                {
                    bool pending = renderPendingWhileAdvancing;
                    renderPendingWhileAdvancing = false;
                    if (!threw)
                    {
                        Render();
                    }
                    else if (pending && !clearing && IsAlive)
                    {
                        try { Render(); } catch { /* Preserve original exception from lease.Clock/Dispose. */ }
                    }
                }
            }
        }

        private void Remove(Lease lease)
        {
            if (!active.Remove(lease)) return;
            if (!clearing && !IsAlive)
            {
                Clear();
                return;
            }
            if (!clearing && !Refresh(lease.Settings.Kind)) ClearKind(lease.Settings.Kind);
            if (!clearing)
            {
                if (advanceDepth > 0) renderPendingWhileAdvancing = true;
                else Render();
            }
        }

        private bool Refresh(BodyVisualKind kind, bool restartPulse = false)
        {
            groups.TryGetValue(kind, out var group);
            if (!IsAlive)
            {
                // Never construct a replacement BodyVisual (which calls SetParent(origin)) while origin is
                // inactive, deactivating (OnDisable), or destroyed.
                if (group != null) { groups.Remove(kind); group.Dispose(); }
                foreach (var lease in active)
                    if (lease.Settings.Kind == kind) lease.Visual = null;
                return false;
            }
            if (IncludesStatus(kind) && !statusEffectsVisible)
            {
                // Hide immediately on the next render without ending a Buff/Ability's logical source.
                if (group != null) { groups.Remove(kind); group.Dispose(); }
                foreach (var lease in active)
                    if (lease.Settings.Kind == kind) lease.Visual = null;
                return true;
            }
            if (group != null) AdvancePresence(group);
            Lease selected = null;
            Lease independentClockSource = null;
            bool includeWeapons = false, smallParticles = false;
            foreach (var lease in active)
            {
                if (lease.Settings.Kind != kind) continue;
                includeWeapons |= lease.Settings.IncludeWeapons;
                smallParticles |= lease.Settings.SmallParticles;
                if (lease.HasClockOverride) independentClockSource = lease;
                // Highest intensity wins; equal intensity uses the most recently installed source.
                if (selected == null || lease.Settings.Intensity >= selected.Settings.Intensity) selected = lease;
            }
            if (selected == null)
            {
                if (group != null)
                {
                    if (kind == BodyVisualKind.ShadowPulse) { groups.Remove(kind); group.Dispose(); }
                    else group.Retiring = true;
                }
                return true;
            }
            var merged = selected.Settings.Copy();
            merged.IncludeWeapons = includeWeapons;
            merged.SmallParticles = smallParticles;
            var clock = (independentClockSource ?? selected).Clock;
            float now = clock();
            float elapsed = group == null || restartPulse ? 0f : Mathf.Max(0f, group.Clock() - group.StartedAt);
            float start = now - elapsed;
            if (group == null || restartPulse || group.Shader != selected.Shader || !SameAppearance(group.Settings, merged))
            {
                var sharedSilhouette = ResolveSharedSilhouette(merged, selected.Shader);
                var visual = new BodyVisual(origin, sourceFactory(merged.IncludeWeapons), selected.Shader, merged,
                    merged.AppearanceTemplate, resources, sharedSilhouette);
                visual.SetDepthOffset(depthOffset);
                if (!visual.Update(elapsed, body()))
                {
                    visual.Dispose();
                    return false;
                }
                var retained = selected.RetainResources?.Invoke();
                float presence = group?.Presence ?? (kind == BodyVisualKind.ShadowPulse ? 1f : 0f);
                group?.Dispose();
                group = new Group { Visual = visual, Settings = merged, Shader = selected.Shader, StartedAt = start,
                    Presence = presence, UpdatedAt = now, Clock = clock, ReleaseResources = retained };
                groups[kind] = group;
            }
            // Preserve elapsed presentation when sources with different clocks share one appearance.
            group.Clock = clock;
            group.StartedAt = start;
            group.UpdatedAt = now;
            group.Retiring = false;
            foreach (var lease in active)
                if (lease.Settings.Kind == kind) lease.Visual = group.Visual;
            return true;
        }

        private void AdvancePresence(Group group)
        {
            float now = group.Clock();
            float delta = Mathf.Max(0f, now - group.UpdatedAt);
            group.UpdatedAt = now;
            // Presentation cadence belongs to each kind, not to another row of authoring fields.
            float duration = group.Settings.Kind switch
            {
                BodyVisualKind.Frozen => group.Retiring ? .42f : .65f,
                BodyVisualKind.Burning => group.Retiring ? .30f : .28f,
                BodyVisualKind.Poisoned => group.Retiring ? .48f : .5f,
                BodyVisualKind.Electrified => group.Retiring ? .18f : .12f,
                BodyVisualKind.Bleeding => group.Retiring ? .2f : .16f,
                BodyVisualKind.Weakened => group.Retiring ? .2f : .2f,
                BodyVisualKind.Resonating => group.Retiring ? .28f : .24f,
                BodyVisualKind.FrozenSolid => group.Retiring ? .48f : .65f,
                _ => .24f
            };
            group.Presence = Mathf.MoveTowards(group.Presence, group.Retiring ? 0f : 1f, delta / duration);
        }

        private void Render()
        {
            if (!IsAlive) { Clear(); return; }
            var hostBody = body();
            if (!hostBody) { Clear(); return; }
            boundsCache.BeginPass();
            BeginSharedSilhouettesFrame();
            if (statusVisualsEnabled != statusEffectsVisible)
            {
                statusVisualsEnabled = statusEffectsVisible;
                if (!statusEffectsVisible)
                {
                    visibleBounds?.Clear();
                    bleedWorldDrops?.Clear();
                    lastBleedClock = -1f;
                }
                for (int i = 0; i <= (int)BodyVisualKind.FrozenSolid; i++)
                {
                    var kind = (BodyVisualKind)i;
                    if (IncludesStatus(kind) && !Refresh(kind)) ClearKind(kind);
                }
            }
            int speckGroups = 0;
            bool needsBodyOnlyPose = false;
            bool needsWeaponsPose = false;
            foreach (var pair in groups)
            {
                var g = pair.Value;
                AdvancePresence(g);
                if (g.Settings.HasSmallParticles) speckGroups++;
                if (g.Settings.Kind != BodyVisualKind.ShadowPulse)
                {
                    if (g.Settings.IncludeWeapons) needsWeaponsPose = true;
                    else needsBodyOnlyPose = true;
                }
            }

            var frameCtx = BodyVisual.EntityFrameContext.Capture(origin, hostBody, boundsCache.Enabled ? boundsCache : null);
            bool bodyOnlyCaptured = false;
            bool weaponsCaptured = false;
            if (frameCtx.BodyVisible)
            {
                if (needsBodyOnlyPose)
                {
                    foreach (var g in groups.Values)
                        if (g.Settings.Kind != BodyVisualKind.ShadowPulse && !g.Settings.IncludeWeapons)
                            g.Visual.UnbindBorrowedMeshes();
                    sharedSourceBodyOnly ??= sourceFactory(false);
                    bodyOnlyCaptured = sharedSourceBodyOnly != null && sharedSourceBodyOnly.TryCapture(sharedSnapshotBodyOnly, origin);
                }
                if (needsWeaponsPose)
                {
                    foreach (var g in groups.Values)
                        if (g.Settings.Kind != BodyVisualKind.ShadowPulse && g.Settings.IncludeWeapons)
                            g.Visual.UnbindBorrowedMeshes();
                    sharedSourceWithWeapons ??= sourceFactory(true);
                    weaponsCaptured = sharedSourceWithWeapons != null && sharedSourceWithWeapons.TryCapture(sharedSnapshotWithWeapons, origin);
                }
            }

            // Frost and solid ice share the coat; spatial accents keep their identity at any stack count.
            float ice = groups.TryGetValue(BodyVisualKind.FrozenSolid, out var solid) ? Mathf.SmoothStep(0f, 1f, solid.Presence) : 0f;
            bool hasIce = groups.ContainsKey(BodyVisualKind.Frozen) || solid != null;
            float coatOpacity = hasIce && groups.ContainsKey(BodyVisualKind.Glow) ? 1f - Mathf.Sqrt(.32f) : 1f;
            // Enumerate stable kinds, since an unsupported source can remove a group during this pass.
            bool needsVisibleBounds = false;
            Group activeBleedGroup = null;
            for (int i = 0; i <= (int)BodyVisualKind.FrozenSolid; i++)
            {
                var kind = (BodyVisualKind)i;
                if (!groups.TryGetValue(kind, out var group)) continue;
                bool pulse = kind == BodyVisualKind.ShadowPulse;
                group.Visual.SetDepthOffset(depthOffset);
                group.Visual.SetPalette(palette);
                group.Visual.SetPresence(pulse ? 1f : group.Presence, group.Retiring);
                float opacity = group.Settings.IsIce || kind == BodyVisualKind.Glow ? coatOpacity : 1f;
                if (kind == BodyVisualKind.Frozen) opacity *= 1f - ice;
                group.Visual.SetComposition(opacity,
                    groups.Count > 1 && !pulse ? SurfaceOrder(kind) * 4 : 0,
                    speckGroups > 0 ? SmallParticleBudget / speckGroups : SmallParticleBudget);
                RenderPoseSnapshot sharedSnap = null;
                bool sharedOk = true;
                if (!pulse)
                {
                    sharedSnap = group.Settings.IncludeWeapons ? sharedSnapshotWithWeapons : sharedSnapshotBodyOnly;
                    sharedOk = group.Settings.IncludeWeapons ? weaponsCaptured : bodyOnlyCaptured;
                }
                if (!group.Visual.Update(Mathf.Max(0f, group.Clock() - group.StartedAt), in frameCtx, sharedSnap, sharedOk)) ClearKind(kind);
                else if (group.Retiring && group.Presence <= 0f && !group.Visual.HasSmallParticles)
                {
                    groups.Remove(kind);
                    group.Dispose();
                }
                else
                {
                    if (BodyVisibleBounds.UsesVisibleBounds(group.Visual.SurfaceMaterial))
                        needsVisibleBounds = true;
                    if (kind == BodyVisualKind.Bleeding)
                        activeBleedGroup = group;
                }
            }
            AdvanceVisibleBounds(needsVisibleBounds);
            AdvanceOwnedBleedDrops(activeBleedGroup);
        }

        private void AdvanceVisibleBounds(bool needed)
        {
            if (needed && resources.MaskReduction && resources.MaskReduction.isSupported)
            {
                visibleBounds ??= new BodyVisibleBounds(origin, resources.MaskReduction);
                visibleBounds.BeginDirectPass();
                foreach (var group in groups.Values)
                    visibleBounds.ApplyToVisual(group.Visual);
                visibleBounds.EndDirectPass();
            }
            else if (visibleBounds != null && visibleBounds.HasTextures)
            {
                visibleBounds.BeginDirectPass();
                visibleBounds.EndDirectPass();
            }
        }

        private void AdvanceOwnedBleedDrops(Group bleedGroup)
        {
            if (externalBleedDropsManaged || !resources.BleedWorldDrops || !resources.BleedWorldDrops.isSupported)
                return;
            var hostRenderer = body();
            float hostTime = clock();
            float hostDt = lastBleedHostTime < 0f ? 0f : Mathf.Max(0f, hostTime - lastBleedHostTime);
            lastBleedHostTime = hostTime;

            if (!statusEffectsVisible)
            {
                bleedWorldDrops?.Clear();
                lastBleedClock = -1f;
                return;
            }

            if (bleedGroup != null && bleedGroup.Visual.AtmosphereMaterial &&
                bleedGroup.Visual.AtmosphereMaterial.HasProperty(WorldDropsActiveId))
            {
                var surf = bleedGroup.Visual.SurfaceMaterial;
                var atm = bleedGroup.Visual.AtmosphereMaterial;
                var atmRend = bleedGroup.Visual.AtmosphereRenderer;
                bleedWorldDrops ??= CreateOwnedBleedDrops();
                if (!bleedWorldDrops.IsSupported)
                {
                    atm.SetFloat(WorldDropsActiveId, 0f);
                    return;
                }

                atm.SetFloat(WorldDropsActiveId, 1f);
                float visualClock = surf.GetFloat(ClockId);
                bool emitting = !bleedGroup.Retiring && surf.GetFloat(RetiringId) < 0.5f;
                float dt;
                if (lastBleedClock < 0f || visualClock < lastBleedClock - 0.05f)
                {
                    dt = hostDt;
                    if (emitting) bleedWorldDrops.ResetOnset();
                }
                else
                {
                    dt = Mathf.Max(0f, visualClock - lastBleedClock);
                }
                lastBleedClock = visualClock;

                cachedBleedTint = surf.GetColor(TintId);
                cachedBleedIntensity = surf.GetFloat(IntensityId);
                cachedBleedOpacity = surf.GetFloat(OpacityId);
                cachedBleedMotionSpeed = surf.GetFloat(MotionSpeedId);
                cachedBleedDripPeriod = surf.HasProperty(DripPeriodId) ? surf.GetFloat(DripPeriodId) : 1.15f;

                bleedWorldDrops.SetAppearance(cachedBleedTint, cachedBleedIntensity, cachedBleedOpacity, palette);
                bleedWorldDrops.SyncSorting(atmRend ? atmRend : hostRenderer, atmRend ? 0 : 3);
                ResolveBleedTorsoBounds(hostRenderer, out Vector3 center, out float halfW, out float footY, out float height, out float flipSign);
                if (terrainSpaceMode == BleedWorldDrops.WorldSpaceMode.Billboard3D)
                {
                    Vector3 right = bleedGroup.Visual.PresentationRight;
                    BleedWorldDrops.BuildCanonicalWoundSites3D(center, right, halfW, footY, height, flipSign, bleedSites3D);
                    bleedWorldDrops.Advance3D(visualClock, dt, center, right, halfW, footY, height, emitting,
                        cachedBleedMotionSpeed, cachedBleedDripPeriod, bleedSites3D);
                }
                else
                {
                    BleedWorldDrops.BuildCanonicalWoundSites(center, halfW, footY, height, flipSign, bleedSites2D);
                    bleedWorldDrops.Advance(visualClock, dt, center, halfW, footY, height, emitting,
                        cachedBleedMotionSpeed, cachedBleedDripPeriod, bleedSites2D);
                }
                return;
            }

            if (bleedWorldDrops != null && bleedWorldDrops.HasActiveParticles && hostRenderer)
            {
                bleedWorldDrops.SetAppearance(cachedBleedTint, cachedBleedIntensity, cachedBleedOpacity, palette);
                bleedWorldDrops.SyncSorting(hostRenderer, 3);
                ResolveBleedTorsoBounds(hostRenderer, out Vector3 center, out float halfW, out float footY, out float height, out _);
                if (terrainSpaceMode == BleedWorldDrops.WorldSpaceMode.Billboard3D)
                {
                    Vector3 right = hostRenderer.transform.right;
                    bleedWorldDrops.Advance3D(0f, hostDt, center, right, halfW, footY, height, false,
                        cachedBleedMotionSpeed, cachedBleedDripPeriod);
                }
                else
                {
                    bleedWorldDrops.Advance(0f, hostDt, center, halfW, footY, height, false,
                        cachedBleedMotionSpeed, cachedBleedDripPeriod);
                }
            }
        }

        private BleedWorldDrops CreateOwnedBleedDrops()
        {
            if (terrainSpaceMode == BleedWorldDrops.WorldSpaceMode.Billboard3D)
            {
                var floor = terrain3DFloorProbe ?? BleedWorldDrops.CreatePhysics3DFloorProbe(terrain3DMask, terrain3DMaxDistance, terrain3DTriggerInteraction);
                var wall = terrain3DWallProbe ?? BleedWorldDrops.CreatePhysics3DWallProbe(terrain3DMask, terrain3DTriggerInteraction);
                return new BleedWorldDrops(origin, resources.BleedWorldDrops, BleedWorldDrops.WorldSpaceMode.Billboard3D,
                    floor, wall, terrain3DMask, depthOffset > 0f ? depthOffset : 0.015f, terrain3DTriggerInteraction);
            }
            return new BleedWorldDrops(origin, resources.BleedWorldDrops, terrain2DFloorProbe, terrain2DWallProbe,
                terrain2DFloorMask, terrain2DWallMask, terrain2DOneWayLayer);
        }

        private void RecreateOwnedBleedDropsIfActive()
        {
            if (bleedWorldDrops == null) return;
            bleedWorldDrops.Dispose();
            bleedWorldDrops = null;
            lastBleedClock = -1f;
        }

        private void ResolveBleedTorsoBounds(Renderer hostRenderer, out Vector3 torsoCenter, out float torsoHalfWidth,
            out float footY, out float bodyHeight, out float flipSign)
        {
            flipSign = hostRenderer && ((hostRenderer is SpriteRenderer sr && sr.flipX) || hostRenderer.transform.lossyScale.x < 0f) ? -1f : 1f;
            if (hostRenderer)
            {
                var b = hostRenderer.bounds;
                footY = b.min.y;
                bodyHeight = Mathf.Max(0.45f, Mathf.Min(b.size.y, 4.0f));
                torsoCenter = new Vector3(origin ? origin.position.x : b.center.x, footY + bodyHeight * 0.5f,
                    origin ? origin.position.z : b.center.z);
                float horizExtent = terrainSpaceMode == BleedWorldDrops.WorldSpaceMode.Billboard3D
                    ? Mathf.Max(b.extents.x, b.extents.z)
                    : b.extents.x;
                torsoHalfWidth = Mathf.Clamp(horizExtent * 0.45f, BleedWorldDrops.WorldPixel * 2.5f, 0.45f);
                return;
            }
            var p = origin ? origin.position : Vector3.zero;
            footY = p.y;
            bodyHeight = 1.2f;
            torsoCenter = new Vector3(p.x, p.y + 0.6f, p.z);
            torsoHalfWidth = 0.28f;
        }

        private static int SurfaceOrder(BodyVisualKind kind) => kind switch
        {
            BodyVisualKind.Frozen => 0,
            BodyVisualKind.FrozenSolid => 1,
            BodyVisualKind.Poisoned => 2,
            BodyVisualKind.Burning => 3,
            BodyVisualKind.Bleeding => 4,
            BodyVisualKind.Glow => 5,
            BodyVisualKind.Electrified => 6,
            BodyVisualKind.Weakened => 7,
            BodyVisualKind.Resonating => 0,
            _ => 0
        };

        private static bool SameAppearance(BodyVisualSettings a, BodyVisualSettings b) =>
            a.Kind == b.Kind && a.AppearanceTemplate == b.AppearanceTemplate && a.Color == b.Color &&
            a.Intensity == b.Intensity && a.IncludeWeapons == b.IncludeWeapons && a.SmallParticles == b.SmallParticles &&
            a.PulseInterval == b.PulseInterval && a.PulseDuration == b.PulseDuration && a.Expansion == b.Expansion &&
            a.Repeat == b.Repeat && a.PatternScale == b.PatternScale && a.MotionSpeed == b.MotionSpeed;

        private void ClearKind(BodyVisualKind kind)
        {
            // Detach the whole kind before notifying clients. A callback may dispose another kind
            // or install a new source; neither must be mistaken for one of these retired leases.
            var retired = new List<Lease>();
            for (int i = active.Count - 1; i >= 0; i--)
                if (active[i].Settings.Kind == kind) { retired.Add(active[i]); active.RemoveAt(i); }

            Exception firstError = null;
            if (groups.TryGetValue(kind, out var group))
            {
                groups.Remove(kind);
                try { group.Dispose(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
            }

            foreach (var lease in retired)
            {
                try { lease.Dispose(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
            }

            if (firstError != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstError).Throw();
        }

        public void ClearWorldDrops()
        {
            bleedWorldDrops?.Clear();
            lastBleedClock = -1f;
        }

        public void Clear()
        {
            if (clearing) return;
            boundsCache.BeginPass();
            clearing = true;
            Exception firstError = null;
            try
            {
                while (active.Count > 0)
                {
                    var lease = active[active.Count - 1];
                    active.RemoveAt(active.Count - 1);
                    try { lease.Dispose(); }
                    catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
                }

                var groupsToDispose = new List<Group>(groups.Values);
                groups.Clear();
                foreach (var group in groupsToDispose)
                {
                    try { group.Dispose(); }
                    catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
                }

                try { visibleBounds?.Clear(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
                try { bleedWorldDrops?.Clear(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
                lastBleedClock = -1f;
            }
            finally
            {
                clearing = false;
                DisposeSharedSilhouettes(ref firstError);
                try { sharedSnapshotBodyOnly.Clear(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
                try { sharedSnapshotWithWeapons.Clear(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
            }

            if (firstError != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstError).Throw();
        }

        private static void RecordCleanupException(ref Exception firstError, Exception current)
        {
            if (firstError == null)
            {
                firstError = current;
                return;
            }
            try { Debug.LogException(current); }
            catch { /* Never let a throwing custom ILogHandler abort host cleanup. */ }
        }

        private static bool IncludesStatus(BodyVisualKind kind) => kind == BodyVisualKind.Frozen ||
            kind == BodyVisualKind.FrozenSolid || kind == BodyVisualKind.Burning || kind == BodyVisualKind.Poisoned ||
            kind == BodyVisualKind.Bleeding || kind == BodyVisualKind.Electrified ||
            kind == BodyVisualKind.Weakened || kind == BodyVisualKind.Resonating;
        public void Dispose()
        {
            if (disposed) return;
            Exception firstError = null;
            try
            {
                Clear();
            }
            catch (Exception ex)
            {
                RecordCleanupException(ref firstError, ex);
            }
            finally
            {
                DisposeSharedSilhouettes(ref firstError);
                try { sharedSnapshotBodyOnly.Dispose(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
                try { sharedSnapshotWithWeapons.Dispose(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
                sharedSourceBodyOnly = null;
                sharedSourceWithWeapons = null;
                try { visibleBounds?.Dispose(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
                visibleBounds = null;
                try { bleedWorldDrops?.Dispose(); }
                catch (Exception ex) { RecordCleanupException(ref firstError, ex); }
                bleedWorldDrops = null;
                disposed = true;
            }

            if (firstError != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstError).Throw();
        }
    }
}
