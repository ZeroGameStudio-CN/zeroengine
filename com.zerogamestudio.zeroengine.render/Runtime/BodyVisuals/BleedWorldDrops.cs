using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Self-contained, caller-clocked world-space 16-PPU bleed droplet, onset spurt, impact splash,
    /// and real 2D/3D terrain ground-stain presentation. Decoupled from gameplay, buffs, and scene assets.
    /// Supports both 2D XY side-view games (<see cref="WorldSpaceMode.Plane2D"/>) and 3D / HD-2D billboard
    /// games (<see cref="WorldSpaceMode.Billboard3D"/> with flat 3D ground puddles).
    /// </summary>
    public sealed class BleedWorldDrops : IDisposable
    {
        public enum WorldSpaceMode
        {
            Plane2D = 0,
            Billboard3D = 1
        }

        public readonly struct GroundSurface
        {
            public readonly float Y;
            public readonly Vector2 Normal;
            public readonly bool Valid;
            public GroundSurface(float y, Vector2 normal)
            {
                Y = y;
                Normal = normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector2.up;
                Valid = !float.IsNaN(y) && !float.IsInfinity(y) && Normal.y > 0.25f;
            }
        }

        public readonly struct GroundSurface3D
        {
            public readonly Vector3 Point;
            public readonly Vector3 Normal;
            public readonly bool Valid;
            public GroundSurface3D(Vector3 point, Vector3 normal)
            {
                Point = point;
                Normal = normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector3.up;
                Valid = Finite(point.x) && Finite(point.y) && Finite(point.z) && Normal.y > 0.25f;
            }
        }

        public readonly struct WoundSite
        {
            public readonly Vector2 Position;
            public readonly bool Valid;
            public WoundSite(Vector2 position, bool valid = true)
            {
                Position = position;
                Valid = valid && Finite(position.x) && Finite(position.y);
            }
        }

        public readonly struct WoundSite3D
        {
            public readonly Vector3 Position;
            public readonly bool Valid;
            public WoundSite3D(Vector3 position, bool valid = true)
            {
                Position = position;
                Valid = valid && Finite(position.x) && Finite(position.y) && Finite(position.z);
            }
        }

        public delegate bool FloorProbe(float worldX, float startY, out GroundSurface surface);
        public delegate bool WallProbe(Vector2 origin, float directionX, float maxDistance, out float hitX);
        public delegate bool FloorProbe3D(Vector3 worldOrigin, out GroundSurface3D surface);
        public delegate bool WallProbe3D(Vector3 worldOrigin, Vector3 direction, float maxDistance, out Vector3 hitPoint);

        public const float WorldPixel = 1f / 16f;
        public const int MaximumDrops = 28;
        public const int MaximumSplashes = 24;
        public const int MaximumStains = 32;
        private const int MaximumQuads = MaximumDrops + MaximumSplashes + MaximumStains;

        private const float Gravity = 14.8f;
        private const float TerrainProbeDistance = 12f;
        private const float StainMergeX = WorldPixel * 3.2f;
        private const float StainMergeY = WorldPixel * 2.2f;
        private const float DefaultStainLifetime = 3.4f;
        private const float MaxStainLifetime = 4.6f;

        private static readonly int TintId = Shader.PropertyToID("_Tint");
        private static readonly int IntensityId = Shader.PropertyToID("_Intensity");
        private static readonly int OpacityId = Shader.PropertyToID("_Opacity");
        private static readonly int PaletteModeId = Shader.PropertyToID("_VisualPaletteMode");
        private static readonly int PaletteInkId = Shader.PropertyToID("_VisualPaletteInk");

        private readonly Transform origin;
        private readonly GameObject root;
        private readonly Mesh mesh;
        private readonly MeshRenderer renderer;
        private readonly Material material;
        private readonly FloorProbe floorProbe;
        private readonly WallProbe wallProbe;
        private readonly FloorProbe3D floorProbe3D;
        private readonly WallProbe3D wallProbe3D;
        private readonly RaycastHit2D[] probeHits = new RaycastHit2D[4];
        private readonly RaycastHit[] probeHits3D = new RaycastHit[4];
        private ContactFilter2D floorFilter;
        private ContactFilter2D wallFilter;
        private int oneWayLayer = -1;
        private int physics3DLayerMask = Physics.DefaultRaycastLayers;
        private QueryTriggerInteraction physics3DTriggerInteraction = QueryTriggerInteraction.Ignore;

        private readonly List<Drop> drops = new(MaximumDrops);
        private readonly List<Splash> splashes = new(MaximumSplashes);
        private readonly List<Stain> stains = new(MaximumStains);
        private readonly List<Vector3> vertices = new(MaximumQuads * 4);
        private readonly List<Vector2> uvs = new(MaximumQuads * 4);
        private readonly List<Vector4> metas = new(MaximumQuads * 4);
        private readonly List<Color> colors = new(MaximumQuads * 4);
        private readonly List<int> indices = new(MaximumQuads * 6);
        private readonly List<WoundSite3D> siteScratch3D = new(8);

        private readonly int[] laneCycles = { -1, -1, -1, -1 };
        private readonly bool[] onsetFired = new bool[6];
        private Vector3 prevOriginPos;
        private bool hasPrevOrigin;
        private float lastClock = -1f;
        private float simulationTime;
        private int serial;
        private bool disposed;
        private Vector3 activePlaneRight = Vector3.right;
        private Vector3 activePlaneForward = Vector3.forward;

        public WorldSpaceMode SpaceMode { get; set; }
        public float DepthOffset { get; set; }

        private struct Drop
        {
            public Vector3 Position;
            public Vector3 Velocity;
            public Vector3 LocalAnchorOffset; // offset from actor center while gathering
            public int WoundIndex;            // >= 0 when tracking a stable wound slot
            public float Born;
            public float GatherEnd;
            public float MaxLife;
            public float Seed;
            public float ToneBias;
            public float WidthPx;
            public float HeightPx;
            public bool Detached;
            public bool Onset;
            public bool HasFloor;
            public float FloorY;
            public Vector3 LastProbedPos;
            public Vector3 FloorNormal;
        }

        private struct Splash
        {
            public Vector3 Position;
            public Vector3 Velocity;
            public float Born;
            public float Lifetime;
            public float Seed;
            public Vector3 PlanePoint;
            public Vector3 PlaneNormal;
            public bool HasFloor;
        }

        private struct Stain
        {
            public Vector3 Position;
            public Vector3 RightAxis;
            public Vector3 UpAxis;
            public Vector3 DepthAxis;
            public float Born;
            public float Lifetime;
            public float WidthPx;
            public float Seed;
            public float LastImpactTime;
            public int Hits;
            public bool Flat3D;
        }

        public int ActiveDropCount => drops.Count;
        public int ActiveSplashCount => splashes.Count;
        public int ActiveStainCount => stains.Count;
        public bool HasActiveParticles => drops.Count > 0 || splashes.Count > 0 || stains.Count > 0;
        public bool IsSupported => material && material.shader && material.shader.isSupported;

        public BleedWorldDrops(Transform origin, Shader shader, FloorProbe customFloorProbe = null, WallProbe customWallProbe = null,
            int floorLayerMask = 0, int wallLayerMask = 0, int oneWayPlatformLayer = -1)
        {
            this.origin = origin ? origin : throw new ArgumentNullException(nameof(origin));
            SpaceMode = WorldSpaceMode.Plane2D;
            DepthOffset = 0f;
            floorProbe = customFloorProbe ?? DefaultProbeFloor;
            wallProbe = customWallProbe ?? DefaultProbeWall;
            floorProbe3D = DefaultProbeFloor3D;
            wallProbe3D = DefaultProbeWall3D;

            oneWayLayer = oneWayPlatformLayer >= 0 ? oneWayPlatformLayer : LayerMask.NameToLayer("OneWayPlatform");
            int resolvedWallMask = wallLayerMask != 0 ? wallLayerMask : LayerMask.GetMask("Platform");
            int resolvedFloorMask = floorLayerMask != 0 ? floorLayerMask : LayerMask.GetMask("Platform", "OneWayPlatform");
            floorFilter = new ContactFilter2D { useTriggers = false };
            floorFilter.SetLayerMask(resolvedFloorMask);
            wallFilter = new ContactFilter2D { useTriggers = false };
            wallFilter.SetLayerMask(resolvedWallMask);

            CreateRendererObjects(shader, out root, out mesh, out renderer, out material);
        }

        /// <summary>Creates a 3D / HD-2D world-space bleed droplet and flat ground-puddle presenter.</summary>
        public BleedWorldDrops(Transform origin, Shader shader, WorldSpaceMode spaceMode,
            FloorProbe3D customFloorProbe3D = null, WallProbe3D customWallProbe3D = null,
            int physics3DMask = Physics.DefaultRaycastLayers, float depthOffset = 0.015f,
            QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.Ignore)
        {
            this.origin = origin ? origin : throw new ArgumentNullException(nameof(origin));
            SpaceMode = spaceMode;
            DepthOffset = spaceMode == WorldSpaceMode.Billboard3D ? Mathf.Max(0f, depthOffset) : 0f;
            physics3DLayerMask = physics3DMask;
            physics3DTriggerInteraction = triggerInteraction;
            floorProbe = DefaultProbeFloor;
            wallProbe = DefaultProbeWall;
            floorProbe3D = customFloorProbe3D ?? DefaultProbeFloor3D;
            wallProbe3D = customWallProbe3D ?? DefaultProbeWall3D;

            oneWayLayer = LayerMask.NameToLayer("OneWayPlatform");
            floorFilter = new ContactFilter2D { useTriggers = false };
            floorFilter.SetLayerMask(LayerMask.GetMask("Platform", "OneWayPlatform"));
            wallFilter = new ContactFilter2D { useTriggers = false };
            wallFilter.SetLayerMask(LayerMask.GetMask("Platform"));

            CreateRendererObjects(shader, out root, out mesh, out renderer, out material);
        }

        private void CreateRendererObjects(Shader shader, out GameObject outRoot, out Mesh outMesh, out MeshRenderer outRenderer, out Material outMaterial)
        {
            outRoot = new GameObject("ZeroEngineBleedWorldDrops") { hideFlags = HideFlags.DontSave };
            outRoot.transform.SetParent(origin, false);
            outMesh = new Mesh { name = "ZeroEngineBleedWorldDropsRuntime", hideFlags = HideFlags.HideAndDontSave };
            outMesh.MarkDynamic();
            outRoot.AddComponent<MeshFilter>().sharedMesh = outMesh;
            outRenderer = outRoot.AddComponent<MeshRenderer>();
            outRenderer.shadowCastingMode = ShadowCastingMode.Off;
            outRenderer.receiveShadows = false;
            outRenderer.enabled = false;
            outMaterial = null;

            if (shader && shader.isSupported)
            {
                outMaterial = new Material(shader) { name = "ZeroEngineBleedDropsRuntime", hideFlags = HideFlags.HideAndDontSave };
                outRenderer.sharedMaterial = outMaterial;
            }
        }

        public static FloorProbe CreatePhysics2DFloorProbe(int floorLayerMask, int oneWayPlatformLayer = -1, float maxDistance = TerrainProbeDistance)
        {
            var hits = new RaycastHit2D[4];
            var filter = new ContactFilter2D { useTriggers = false };
            filter.SetLayerMask(floorLayerMask);
            float dist = Finite(maxDistance) && maxDistance > 0f ? maxDistance : TerrainProbeDistance;
            return (float worldX, float startY, out GroundSurface surface) =>
            {
                surface = default;
                if (!Finite(worldX) || !Finite(startY)) return false;
                int count = Physics2D.Raycast(new Vector2(worldX, startY), Vector2.down, filter, hits, dist);
                for (int i = 0; i < count; i++)
                {
                    var hit = hits[i];
                    if (!hit.collider || hit.normal.y <= 0.25f) continue;
                    if (hit.fraction <= 0f && oneWayPlatformLayer >= 0 && hit.collider.gameObject.layer == oneWayPlatformLayer) continue;
                    surface = new GroundSurface(hit.point.y, hit.normal);
                    return surface.Valid;
                }
                return false;
            };
        }

        public static WallProbe CreatePhysics2DWallProbe(int wallLayerMask)
        {
            var hits = new RaycastHit2D[4];
            var filter = new ContactFilter2D { useTriggers = false };
            filter.SetLayerMask(wallLayerMask);
            return (Vector2 originPos, float directionX, float maxDistance, out float hitX) =>
            {
                hitX = 0f;
                if (!Finite(originPos.x) || !Finite(originPos.y) || !Finite(directionX) || !Finite(maxDistance) || maxDistance <= 0.005f)
                    return false;
                int count = Physics2D.Raycast(originPos, new Vector2(Mathf.Sign(directionX), 0f), filter, hits, maxDistance);
                for (int i = 0; i < count; i++)
                {
                    var hit = hits[i];
                    if (!hit.collider || hit.fraction <= 0f || Mathf.Abs(hit.normal.x) < 0.65f) continue;
                    hitX = hit.point.x;
                    return true;
                }
                return false;
            };
        }

        public static FloorProbe3D CreatePhysics3DFloorProbe(int layerMask = Physics.DefaultRaycastLayers,
            float maxDistance = TerrainProbeDistance, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.Ignore)
        {
            var hits = new RaycastHit[4];
            float dist = Finite(maxDistance) && maxDistance > 0f ? maxDistance : TerrainProbeDistance;
            return (Vector3 worldOrigin, out GroundSurface3D surface) =>
            {
                surface = default;
                if (!Finite(worldOrigin.x) || !Finite(worldOrigin.y) || !Finite(worldOrigin.z)) return false;
                int count = Physics.RaycastNonAlloc(worldOrigin, Vector3.down, hits, dist, layerMask, triggerInteraction);
                float bestDist = float.MaxValue;
                int bestIdx = -1;
                for (int i = 0; i < count; i++)
                {
                    var hit = hits[i];
                    if (!hit.collider || hit.normal.y <= 0.25f) continue;
                    if (hit.distance < bestDist) { bestDist = hit.distance; bestIdx = i; }
                }
                if (bestIdx < 0) return false;
                surface = new GroundSurface3D(hits[bestIdx].point, hits[bestIdx].normal);
                return surface.Valid;
            };
        }

        public static WallProbe3D CreatePhysics3DWallProbe(int layerMask = Physics.DefaultRaycastLayers,
            QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.Ignore)
        {
            var hits = new RaycastHit[4];
            return (Vector3 worldOrigin, Vector3 direction, float maxDistance, out Vector3 hitPoint) =>
            {
                hitPoint = default;
                if (!Finite(worldOrigin.x) || !Finite(worldOrigin.y) || !Finite(worldOrigin.z) ||
                    direction.sqrMagnitude <= 1e-6f || !Finite(maxDistance) || maxDistance <= 0.005f)
                    return false;
                Vector3 dir = direction.normalized;
                int count = Physics.RaycastNonAlloc(worldOrigin, dir, hits, maxDistance, layerMask, triggerInteraction);
                float bestDist = float.MaxValue;
                int bestIdx = -1;
                for (int i = 0; i < count; i++)
                {
                    var hit = hits[i];
                    if (!hit.collider || hit.distance <= 0f || Mathf.Abs(hit.normal.y) > 0.55f) continue;
                    if (hit.distance < bestDist) { bestDist = hit.distance; bestIdx = i; }
                }
                if (bestIdx < 0) return false;
                hitPoint = hits[bestIdx].point;
                return true;
            };
        }

        /// <summary>Builds the 3 canonical torso wound sites synchronized 1:1 with BleedWounds.hlsl (w0, w1, w2).</summary>
        public static void BuildCanonicalWoundSites(Vector2 torsoCenter, float torsoHalfWidth, float footY,
            float bodyHeight, float flipSign, List<WoundSite> destination)
        {
            if (destination == null) return;
            destination.Clear();
            float maxSpan = Mathf.Max(WorldPixel * 2f, Mathf.Min(bodyHeight * 0.34f, torsoHalfWidth * 1.45f));
            float minSpan = Mathf.Min(bodyHeight * 0.16f, maxSpan);
            float span = Mathf.Clamp(torsoHalfWidth * 1.15f, minSpan, maxSpan);
            float sign = flipSign < 0f ? -1f : 1f;
            float dripTipOffset = WorldPixel * 1.5f;

            destination.Add(new WoundSite(new Vector2(torsoCenter.x - sign * span * 0.52f, footY + bodyHeight * 0.56f - dripTipOffset)));
            destination.Add(new WoundSite(new Vector2(torsoCenter.x + sign * span * 0.56f, footY + bodyHeight * 0.42f - dripTipOffset)));
            destination.Add(new WoundSite(new Vector2(torsoCenter.x - sign * span * 0.16f, footY + bodyHeight * 0.27f - dripTipOffset)));
        }

        /// <summary>Builds the 3 canonical torso wound sites in 3D billboard presentation space (HD-2D / 3D).</summary>
        public static void BuildCanonicalWoundSites3D(Vector3 torsoCenter, Vector3 planeRight, float torsoHalfWidth,
            float footY, float bodyHeight, float flipSign, List<WoundSite3D> destination)
        {
            if (destination == null) return;
            destination.Clear();
            Vector3 right = NormalizeHorizontalRight(planeRight);
            float maxSpan = Mathf.Max(WorldPixel * 2f, Mathf.Min(bodyHeight * 0.34f, torsoHalfWidth * 1.45f));
            float minSpan = Mathf.Min(bodyHeight * 0.16f, maxSpan);
            float span = Mathf.Clamp(torsoHalfWidth * 1.15f, minSpan, maxSpan);
            float sign = flipSign < 0f ? -1f : 1f;
            float dripTipOffset = WorldPixel * 1.5f;
            Vector3 baseXZ = new(torsoCenter.x, 0f, torsoCenter.z);

            destination.Add(new WoundSite3D(baseXZ - right * (sign * span * 0.52f) + Vector3.up * (footY + bodyHeight * 0.56f - dripTipOffset)));
            destination.Add(new WoundSite3D(baseXZ + right * (sign * span * 0.56f) + Vector3.up * (footY + bodyHeight * 0.42f - dripTipOffset)));
            destination.Add(new WoundSite3D(baseXZ - right * (sign * span * 0.16f) + Vector3.up * (footY + bodyHeight * 0.27f - dripTipOffset)));
        }

        public Vector2 GetDropWorldPosition(int index) => drops[index].Position;
        public Vector3 GetDropWorldPosition3D(int index) => drops[index].Position;
        public Vector2 GetStainWorldPosition(int index) => stains[index].Position;
        public Vector3 GetStainWorldPosition3D(int index) => stains[index].Position;
        public Vector3 GetStainNormal3D(int index) => stains[index].UpAxis;
        public float GetStainWidthPixels(int index) => stains[index].WidthPx;
        public Mesh Mesh => mesh;
        public Renderer Renderer => renderer;

        public void ResetOnset()
        {
            Array.Clear(onsetFired, 0, onsetFired.Length);
            for (int i = 0; i < laneCycles.Length; i++) laneCycles[i] = -1;
            lastClock = -1f;
        }

        public void SetAppearance(Color tint, float intensity, float opacity, VisualPalette palette)
            => SetAppearance(tint, intensity, opacity, palette.Monochrome, palette.Ink);

        public void SetAppearance(Color tint, float intensity, float opacity, bool inkBlack, Color inkColor)
        {
            if (!material) return;
            material.SetColor(TintId, tint);
            material.SetFloat(IntensityId, intensity);
            material.SetFloat(OpacityId, opacity);
            material.SetFloat(PaletteModeId, inkBlack ? 1f : 0f);
            material.SetVector(PaletteInkId, new Vector4(inkColor.r, inkColor.g, inkColor.b, 1f));
        }

        public void SyncSorting(Renderer body, int orderOffset = 3)
        {
            if (!renderer || !body) return;
            root.layer = body.gameObject.layer;
            renderer.sortingLayerID = body.sortingLayerID;
            renderer.sortingOrder = body.sortingOrder + orderOffset;
        }

        public void Advance(float bodyClock, float deltaTime, Vector2 torsoCenter, float torsoHalfWidth,
            float footY, float bodyHeight, bool emitting, float motionSpeed, float dripPeriod)
            => Advance(bodyClock, deltaTime, torsoCenter, torsoHalfWidth, footY, bodyHeight, emitting, motionSpeed, dripPeriod, (IReadOnlyList<WoundSite>)null);

        public void Advance(float bodyClock, float deltaTime, Vector2 torsoCenter, float torsoHalfWidth,
            float footY, float bodyHeight, bool emitting, float motionSpeed, float dripPeriod,
            IReadOnlyList<Vector2> woundSites)
        {
            float z = origin ? origin.position.z : 0f;
            siteScratch3D.Clear();
            if (woundSites != null)
            {
                for (int i = 0; i < woundSites.Count; i++)
                    siteScratch3D.Add(new WoundSite3D(new Vector3(woundSites[i].x, woundSites[i].y, z), true));
            }
            AdvanceCore(bodyClock, deltaTime, new Vector3(torsoCenter.x, torsoCenter.y, z), Vector3.right,
                torsoHalfWidth, footY, bodyHeight, emitting, motionSpeed, dripPeriod, siteScratch3D, false);
        }

        public void Advance(float bodyClock, float deltaTime, Vector2 torsoCenter, float torsoHalfWidth,
            float footY, float bodyHeight, bool emitting, float motionSpeed, float dripPeriod,
            IReadOnlyList<WoundSite> woundSites)
        {
            float z = origin ? origin.position.z : 0f;
            siteScratch3D.Clear();
            if (woundSites != null)
            {
                for (int i = 0; i < woundSites.Count; i++)
                {
                    var s = woundSites[i];
                    siteScratch3D.Add(new WoundSite3D(new Vector3(s.Position.x, s.Position.y, z), s.Valid));
                }
            }
            AdvanceCore(bodyClock, deltaTime, new Vector3(torsoCenter.x, torsoCenter.y, z), Vector3.right,
                torsoHalfWidth, footY, bodyHeight, emitting, motionSpeed, dripPeriod,
                woundSites != null ? siteScratch3D : null, false);
        }

        /// <summary>Advances droplets and flat 3D ground puddles in 3D / HD-2D billboard space.</summary>
        public void Advance3D(float bodyClock, float deltaTime, Vector3 torsoCenter, Vector3 planeRight,
            float torsoHalfWidth, float footY, float bodyHeight, bool emitting, float motionSpeed, float dripPeriod,
            IReadOnlyList<WoundSite3D> woundSites = null)
        {
            AdvanceCore(bodyClock, deltaTime, torsoCenter, NormalizeHorizontalRight(planeRight),
                torsoHalfWidth, footY, bodyHeight, emitting, motionSpeed, dripPeriod, woundSites, true);
        }

        private void AdvanceCore(float bodyClock, float deltaTime, Vector3 torsoCenter, Vector3 planeRight,
            float torsoHalfWidth, float footY, float bodyHeight, bool emitting, float motionSpeed, float dripPeriod,
            IReadOnlyList<WoundSite3D> woundSites, bool use3DMode)
        {
            if (disposed || !origin || !material) return;
            if (!Finite(bodyClock) || !Finite(deltaTime) || deltaTime < 0f) return;

            bool is3D = use3DMode || SpaceMode == WorldSpaceMode.Billboard3D;
            activePlaneRight = is3D ? NormalizeHorizontalRight(planeRight) : Vector3.right;
            activePlaneForward = is3D ? Vector3.Cross(Vector3.up, activePlaneRight).normalized : Vector3.forward;

            bool validSpatial = Finite(torsoCenter.x) && Finite(torsoCenter.y) && Finite(torsoCenter.z) &&
                                Finite(torsoHalfWidth) && Finite(footY) && Finite(bodyHeight);
            if (!validSpatial)
            {
                torsoCenter = origin.position;
                torsoHalfWidth = 0.28f;
                footY = torsoCenter.y - 0.6f;
                bodyHeight = 1.2f;
                emitting = false;
            }

            if (emitting && (lastClock < 0f || bodyClock < lastClock - 0.05f))
            {
                Array.Clear(onsetFired, 0, onsetFired.Length);
                for (int i = 0; i < laneCycles.Length; i++) laneCycles[i] = -1;
            }
            if (emitting) lastClock = bodyClock;

            float dt = Mathf.Min(deltaTime, 0.10f);
            simulationTime += dt;

            // Estimate actor world velocity cleanly from root translation (immune to offset-collider flip jumps)
            Vector3 actorVel = Vector3.zero;
            Vector3 originNow = origin.position;
            if (hasPrevOrigin && dt > 0.0001f && Finite(originNow.x) && Finite(originNow.y) && Finite(originNow.z))
            {
                Vector3 deltaPos = originNow - prevOriginPos;
                if (!is3D) deltaPos.z = 0f;
                Vector3 rawVel = deltaPos / dt;
                if (rawVel.sqrMagnitude < 2500f) actorVel = Vector3.ClampMagnitude(rawVel, 14f);
            }
            if (Finite(originNow.x) && Finite(originNow.y) && Finite(originNow.z))
            {
                prevOriginPos = originNow;
                hasPrevOrigin = true;
            }

            float speed = Mathf.Max(0f, motionSpeed);
            float period = Mathf.Max(0.45f, dripPeriod);
            float safeSpan = Mathf.Clamp(torsoHalfWidth, WorldPixel * 2.5f, 0.48f);
            float safeHeight = Mathf.Max(0.45f, bodyHeight);

            if (emitting)
            {
                TryEmitOnsetSpurts(bodyClock, torsoCenter, safeSpan, footY, safeHeight, actorVel, woundSites, is3D);
                if (speed > 0.001f)
                    TryEmitContinuousDrops(bodyClock * speed, torsoCenter, safeSpan, footY, safeHeight, period, actorVel, woundSites, is3D);
            }

            if (dt > 0f)
            {
                StepDrops(dt, torsoCenter, actorVel, woundSites, is3D);
                StepSplashes(dt);
                StepStains();
            }

            RebuildMesh(is3D);
        }

        private static bool TryGetValidSlot(IReadOnlyList<WoundSite3D> sites, int preferredSlot, out int resolvedSlot, out Vector3 pos)
        {
            resolvedSlot = -1;
            pos = default;
            if (sites == null || sites.Count == 0) return false;
            int count = sites.Count;
            for (int step = 0; step < count; step++)
            {
                int idx = (preferredSlot + step) % count;
                if (sites[idx].Valid)
                {
                    resolvedSlot = idx;
                    pos = sites[idx].Position;
                    return true;
                }
            }
            return false;
        }

        private void TryEmitOnsetSpurts(float bodyClock, Vector3 torsoCenter, float torsoSpan,
            float footY, float bodyHeight, Vector3 actorVel, IReadOnlyList<WoundSite3D> woundSites, bool is3D)
        {
            if (bodyClock > 0.30f) return;
            for (int k = 0; k < 6; k++)
            {
                if (onsetFired[k]) continue;
                float launch = 0.01f + (k % 3) * 0.04f;
                if (bodyClock < launch) continue;
                onsetFired[k] = true;

                float fallbackSide = (k == 1 || k == 3 || k == 5) ? 1f : -1f;
                Vector3 pos;
                float side;
                if (TryGetValidSlot(woundSites, k, out _, out var sitePos))
                {
                    pos = sitePos;
                    float dx = Vector3.Dot(pos - torsoCenter, activePlaneRight);
                    side = Mathf.Abs(dx) > WorldPixel * 0.5f ? Mathf.Sign(dx) : fallbackSide;
                }
                else
                {
                    side = fallbackSide;
                    float xFrac = k < 2 ? 0.42f : (k < 4 ? 0.32f : 0.16f);
                    float yFrac = k == 0 ? 0.56f : k == 1 ? 0.44f : k == 2 ? 0.50f : k == 3 ? 0.38f : k == 4 ? 0.32f : 0.48f;
                    pos = new Vector3(torsoCenter.x, footY + bodyHeight * yFrac, torsoCenter.z) +
                          activePlaneRight * (side * torsoSpan * xFrac);
                }

                float lateralSpeed = side * (k < 2 ? 1.50f : (k < 4 ? 1.10f : 0.72f));
                float vy = (k < 2 ? 1.65f : (k < 4 ? 1.25f : 0.92f)) + Mathf.Clamp(actorVel.y * 0.20f, -0.8f, 1.6f);
                Vector3 horizVel = activePlaneRight * lateralSpeed + new Vector3(actorVel.x, 0f, is3D ? actorVel.z : 0f) * 0.28f;
                if (is3D)
                {
                    float depthJitter = (Hash(serial * 23 + k * 7 + 5) - 0.5f) * 0.55f;
                    horizVel += activePlaneForward * depthJitter;
                }

                var drop = new Drop
                {
                    Position = pos,
                    Velocity = new Vector3(horizVel.x, vy, is3D ? horizVel.z : 0f),
                    WoundIndex = -1,
                    Born = simulationTime,
                    GatherEnd = simulationTime,
                    MaxLife = 1.35f,
                    Seed = Hash(++serial),
                    ToneBias = k < 2 ? 0.85f : 0.45f,
                    WidthPx = 2f,
                    HeightPx = 2f,
                    Detached = true,
                    Onset = true
                };
                RefreshDropFloor(ref drop, pos, pos.y, is3D);
                AddDrop(drop);
            }
        }

        private void TryEmitContinuousDrops(float scaledClock, Vector3 torsoCenter, float torsoSpan,
            float footY, float bodyHeight, float period, Vector3 actorVel, IReadOnlyList<WoundSite3D> woundSites, bool is3D)
        {
            for (int d = 0; d < 4; d++)
            {
                float seedLane = Hash(d * 37 + 11);
                float p = period * Mathf.Lerp(0.92f, 1.22f, seedLane);
                float timeline = (scaledClock - 0.12f) / p - d * 0.253f;
                if (timeline < 0f) continue;
                int cyc = Mathf.FloorToInt(timeline);
                if (cyc == laneCycles[d]) continue;
                laneCycles[d] = cyc;

                Vector3 pos;
                Vector3 offset;
                int woundIdx;
                if (TryGetValidSlot(woundSites, d, out int slotIdx, out var sitePos))
                {
                    woundIdx = slotIdx;
                    float jitter = (Hash(++serial * 13 + d) - 0.5f) * WorldPixel * 0.5f;
                    offset = activePlaneRight * jitter;
                    pos = sitePos + offset;
                }
                else
                {
                    woundIdx = -1;
                    float lane = d == 0 ? -0.58f : d == 1 ? 0.56f : d == 2 ? -0.24f : 0.22f;
                    float startH = d == 0 ? 0.56f : d == 1 ? 0.46f : d == 2 ? 0.34f : 0.50f;
                    float jitter = (Hash(++serial * 13 + d) - 0.5f) * WorldPixel * 0.8f;
                    offset = activePlaneRight * (lane * torsoSpan + jitter) + Vector3.up * ((footY + bodyHeight * startH) - torsoCenter.y);
                    pos = torsoCenter + offset;
                }

                var drop = new Drop
                {
                    Position = pos,
                    Velocity = new Vector3(actorVel.x * 0.30f, -0.35f, is3D ? actorVel.z * 0.30f : 0f),
                    LocalAnchorOffset = offset,
                    WoundIndex = woundIdx,
                    Born = simulationTime,
                    GatherEnd = simulationTime + 0.16f,
                    MaxLife = 1.65f,
                    Seed = Hash(++serial),
                    ToneBias = 0.5f,
                    WidthPx = 3f,
                    HeightPx = 4f,
                    Detached = false,
                    Onset = false
                };
                AddDrop(drop);
            }
        }

        private void StepDrops(float dt, Vector3 torsoCenter, Vector3 actorVel, IReadOnlyList<WoundSite3D> woundSites, bool is3D)
        {
            for (int i = drops.Count - 1; i >= 0; i--)
            {
                var d = drops[i];
                if (simulationTime - d.Born >= d.MaxLife)
                {
                    drops.RemoveAt(i);
                    continue;
                }

                if (!d.Detached)
                {
                    // Track stable wound slot while gathering; if the slot disappears, detach cleanly in place
                    float gt = Mathf.Clamp01((simulationTime - d.Born) / Mathf.Max(0.01f, d.GatherEnd - d.Born));
                    bool lostTrackedSlot = false;
                    if (d.WoundIndex >= 0)
                    {
                        if (woundSites != null && d.WoundIndex < woundSites.Count && woundSites[d.WoundIndex].Valid)
                            d.Position = woundSites[d.WoundIndex].Position + d.LocalAnchorOffset - Vector3.up * (gt * WorldPixel * 0.8f);
                        else
                            lostTrackedSlot = true;
                    }
                    else
                    {
                        d.Position = torsoCenter + d.LocalAnchorOffset - Vector3.up * (gt * WorldPixel * 0.8f);
                    }

                    if (lostTrackedSlot || simulationTime >= d.GatherEnd)
                    {
                        d.Detached = true;
                        Vector3 lateralJitter = activePlaneRight * ((d.Seed - 0.5f) * 0.18f);
                        d.Velocity = new Vector3(
                            actorVel.x * 0.30f + lateralJitter.x,
                            Mathf.Min(0f, actorVel.y * 0.20f) - 0.45f,
                            is3D ? actorVel.z * 0.30f + lateralJitter.z : 0f);
                        RefreshDropFloor(ref d, d.Position, d.Position.y, is3D);
                    }
                    drops[i] = d;
                    continue;
                }

                Vector3 prevPos = d.Position;
                d.Velocity.y -= Gravity * dt;
                float drag = Mathf.Exp(-1.15f * dt);
                d.Velocity.x *= drag;
                if (is3D) d.Velocity.z *= drag; else d.Velocity.z = 0f;

                if (!is3D)
                {
                    float dx = d.Velocity.x * dt;
                    if (Mathf.Abs(dx) > 0.0005f && wallProbe != null &&
                        wallProbe(prevPos, Mathf.Sign(dx), Mathf.Abs(dx) + WorldPixel * 0.75f, out float hitX) && Finite(hitX))
                    {
                        d.Position.x = hitX - Mathf.Sign(dx) * WorldPixel * 0.75f;
                        d.Velocity.x *= -0.25f;
                    }
                    else
                    {
                        d.Position.x = prevPos.x + dx;
                    }
                    d.Position.y = prevPos.y + d.Velocity.y * dt;
                }
                else
                {
                    Vector3 horizDelta = new(d.Velocity.x * dt, 0f, d.Velocity.z * dt);
                    float horizMag = horizDelta.magnitude;
                    if (horizMag > 0.0005f && wallProbe3D != null &&
                        wallProbe3D(prevPos, horizDelta / horizMag, horizMag + WorldPixel * 0.75f, out Vector3 hitPt) &&
                        Finite(hitPt.x) && Finite(hitPt.z))
                    {
                        Vector3 dir = horizDelta / horizMag;
                        d.Position.x = hitPt.x - dir.x * WorldPixel * 0.75f;
                        d.Position.z = hitPt.z - dir.z * WorldPixel * 0.75f;
                        d.Velocity.x *= -0.25f;
                        d.Velocity.z *= -0.25f;
                    }
                    else
                    {
                        d.Position.x = prevPos.x + horizDelta.x;
                        d.Position.z = prevPos.z + horizDelta.z;
                    }
                    d.Position.y = prevPos.y + d.Velocity.y * dt;
                }

                // Frame-rate-independent descending terrain probe from prevPos.y (never snaps upward, never misses ledges at 60/120Hz)
                if (d.Velocity.y <= 0f)
                {
                    float horizShift = is3D
                        ? new Vector2(d.Position.x - d.LastProbedPos.x, d.Position.z - d.LastProbedPos.z).magnitude
                        : Mathf.Abs(d.Position.x - d.LastProbedPos.x);
                    bool needProbe = !d.HasFloor ||
                                     horizShift >= WorldPixel * 0.5f ||
                                     d.Position.y <= d.FloorY + WorldPixel * 0.5f;
                    if (needProbe)
                        RefreshDropFloor(ref d, d.Position, prevPos.y, is3D);

                    if (d.HasFloor && d.Position.y <= d.FloorY + WorldPixel * 0.25f)
                    {
                        Vector3 impactPos = new(d.Position.x, d.FloorY, is3D ? d.Position.z : prevPos.z);
                        OnDropHitGround(impactPos, d.FloorNormal, d.Seed, d.Onset, is3D);
                        drops.RemoveAt(i);
                        continue;
                    }
                }

                drops[i] = d;
            }
        }

        private void RefreshDropFloor(ref Drop d, Vector3 probePos, float startY, bool is3D)
        {
            d.LastProbedPos = new Vector3(probePos.x, startY, probePos.z);
            if (!is3D)
            {
                if (floorProbe != null && floorProbe(probePos.x, startY, out var surface) &&
                    surface.Valid && surface.Y <= startY + 0.004f)
                {
                    d.HasFloor = true;
                    d.FloorY = surface.Y;
                    d.FloorNormal = new Vector3(surface.Normal.x, surface.Normal.y, 0f);
                    return;
                }
            }
            else
            {
                if (floorProbe3D != null && floorProbe3D(new Vector3(probePos.x, startY, probePos.z), out var surface3D) &&
                    surface3D.Valid && surface3D.Point.y <= startY + 0.004f)
                {
                    d.HasFloor = true;
                    d.FloorY = surface3D.Point.y;
                    d.FloorNormal = surface3D.Normal;
                    return;
                }
            }
            d.HasFloor = false;
            d.FloorY = float.NegativeInfinity;
            d.FloorNormal = Vector3.up;
        }

        private void OnDropHitGround(Vector3 impactPos, Vector3 normal, float seed, bool isOnset, bool is3D)
        {
            Vector3 upAxis = normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector3.up;
            Vector3 rightAxis;
            Vector3 depthAxis;
            if (!is3D)
            {
                upAxis = new Vector3(upAxis.x, upAxis.y, 0f).normalized;
                rightAxis = new Vector3(upAxis.y, -upAxis.x, 0f);
                depthAxis = Vector3.forward;
            }
            else
            {
                rightAxis = Vector3.ProjectOnPlane(activePlaneRight, upAxis);
                if (rightAxis.sqrMagnitude <= 1e-6f) rightAxis = Vector3.Cross(upAxis, Vector3.forward);
                rightAxis.Normalize();
                depthAxis = Vector3.Cross(rightAxis, upAxis).normalized;
            }

            // 1) Spawn 2 crisp 1px bounce splash pips aligned to contact plane
            for (int s = 0; s < 2; s++)
            {
                float dir = s == 0 ? -1f : 1f;
                float sRnd = Hash(++serial * 17 + s);
                Vector3 vel = rightAxis * (dir * Mathf.Lerp(0.85f, 1.85f, sRnd)) + upAxis * Mathf.Lerp(1.15f, 2.05f, sRnd);
                if (is3D) vel += depthAxis * ((Hash(serial * 13 + s) - 0.5f) * 0.8f);
                var sp = new Splash
                {
                    Position = impactPos + upAxis * (WorldPixel * 0.6f),
                    Velocity = vel,
                    Born = simulationTime,
                    Lifetime = 0.16f + sRnd * 0.08f,
                    Seed = sRnd,
                    PlanePoint = impactPos,
                    PlaneNormal = upAxis,
                    HasFloor = true
                };
                if (splashes.Count >= MaximumSplashes) splashes.RemoveAt(0);
                splashes.Add(sp);
            }

            // 2) Keep exact sloped surface point on slopes; 16-PPU snap flat ground hits
            bool isSlope = upAxis.y < 0.998f;
            Vector3 anchorPos;
            if (isSlope)
                anchorPos = impactPos;
            else if (!is3D)
                anchorPos = new Vector3(Mathf.Round(impactPos.x / WorldPixel) * WorldPixel, impactPos.y, impactPos.z);
            else
                anchorPos = new Vector3(
                    Mathf.Round(impactPos.x / WorldPixel) * WorldPixel,
                    impactPos.y,
                    Mathf.Round(impactPos.z / WorldPixel) * WorldPixel);

            for (int i = stains.Count - 1; i >= 0; i--)
            {
                var existing = stains[i];
                if (existing.Flat3D != is3D || Vector3.Dot(existing.UpAxis, upAxis) < 0.92f) continue;
                Vector3 delta = anchorPos - existing.Position;
                float perp = Mathf.Abs(Vector3.Dot(delta, upAxis));
                float along = is3D
                    ? Vector3.ProjectOnPlane(delta, upAxis).magnitude
                    : Mathf.Abs(Vector3.Dot(delta, rightAxis));
                if (along <= StainMergeX && perp <= StainMergeY)
                {
                    existing.Hits = Mathf.Min(existing.Hits + 1, 6);
                    existing.WidthPx = Mathf.Min(is3D ? 8f : 7f, existing.WidthPx + 1f);
                    existing.Born = simulationTime;
                    existing.Lifetime = Mathf.Min(MaxStainLifetime, existing.Lifetime + 0.35f);
                    existing.LastImpactTime = simulationTime;
                    stains[i] = existing;
                    return;
                }
            }

            float stainW = is3D
                ? (isOnset ? (seed > 0.5f ? 5f : 4f) : (seed > 0.55f ? 5f : 4f))
                : (isOnset ? (seed > 0.5f ? 4f : 3f) : (seed > 0.55f ? 4f : 3f));
            var stain = new Stain
            {
                Position = anchorPos,
                RightAxis = rightAxis,
                UpAxis = upAxis,
                DepthAxis = depthAxis,
                Born = simulationTime,
                Lifetime = DefaultStainLifetime + seed * 0.85f,
                WidthPx = stainW,
                Seed = seed,
                LastImpactTime = simulationTime,
                Hits = 1,
                Flat3D = is3D
            };
            if (stains.Count >= MaximumStains) stains.RemoveAt(0);
            stains.Add(stain);
        }

        private void StepSplashes(float dt)
        {
            for (int i = splashes.Count - 1; i >= 0; i--)
            {
                var sp = splashes[i];
                if (simulationTime - sp.Born >= sp.Lifetime)
                {
                    splashes.RemoveAt(i);
                    continue;
                }
                sp.Velocity.y -= Gravity * 1.15f * dt;
                sp.Position += sp.Velocity * dt;
                if (sp.HasFloor)
                {
                    float signedDist = Vector3.Dot(sp.Position - sp.PlanePoint, sp.PlaneNormal);
                    if (signedDist < 0f)
                        sp.Position -= sp.PlaneNormal * signedDist;
                }
                splashes[i] = sp;
            }
        }

        private void StepStains()
        {
            for (int i = stains.Count - 1; i >= 0; i--)
            {
                if (simulationTime - stains[i].Born >= stains[i].Lifetime)
                    stains.RemoveAt(i);
            }
        }

        private void AddDrop(Drop drop)
        {
            if (drops.Count >= MaximumDrops) drops.RemoveAt(0);
            drops.Add(drop);
        }

        private void RebuildMesh(bool is3D)
        {
            if (!HasActiveParticles || !HasInvertibleTransform(origin))
            {
                renderer.enabled = false;
                return;
            }

            vertices.Clear();
            uvs.Clear();
            metas.Clear();
            colors.Clear();
            indices.Clear();

            var inv = origin.worldToLocalMatrix;
            float z2D = origin.position.z;
            Vector3 camBias = is3D && DepthOffset > 0f ? -activePlaneForward * DepthOffset : Vector3.zero;

            // 1) Ground blood stains first (drawn underneath splashes & drops)
            for (int i = 0; i < stains.Count; i++)
            {
                var st = stains[i];
                float age = Mathf.Clamp01((simulationTime - st.Born) / Mathf.Max(0.01f, st.Lifetime));
                float fadeOut = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.68f, 1f, age));
                float impactPulse = 1f - Mathf.Clamp01((simulationTime - st.LastImpactTime) / 0.22f);
                float w = st.WidthPx * WorldPixel;
                if (!st.Flat3D)
                {
                    float h = 2f * WorldPixel;
                    Vector3 halfR = st.RightAxis * (w * 0.5f);
                    Vector3 upH = st.UpAxis * h;
                    Vector3 basePt = new(st.Position.x, st.Position.y, z2D);
                    EmitQuad(inv,
                        basePt - halfR,
                        basePt + halfR,
                        basePt - halfR + upH,
                        basePt + halfR + upH,
                        new Vector4(2f, st.WidthPx, 2f, impactPulse),
                        new Color(st.Seed, fadeOut, Mathf.Clamp01((st.Hits - 1) / 4f), 1f));
                }
                else
                {
                    // Flat 3D pixel blood puddle resting flush along the 3D terrain normal (zero Z-fighting)
                    float dPx = Mathf.Max(3f, Mathf.Round(st.WidthPx * 0.85f));
                    Vector3 halfR = st.RightAxis * (w * 0.5f);
                    Vector3 halfD = st.DepthAxis * (dPx * WorldPixel * 0.5f);
                    Vector3 basePt = st.Position + st.UpAxis * 0.012f;
                    EmitQuad(inv,
                        basePt - halfR - halfD,
                        basePt + halfR - halfD,
                        basePt - halfR + halfD,
                        basePt + halfR + halfD,
                        new Vector4(3f, st.WidthPx, dPx, impactPulse),
                        new Color(st.Seed, fadeOut, Mathf.Clamp01((st.Hits - 1) / 4f), 1f));
                }
            }

            // 2) Impact splash pips
            for (int i = 0; i < splashes.Count; i++)
            {
                var sp = splashes[i];
                float age = Mathf.Clamp01((simulationTime - sp.Born) / Mathf.Max(0.01f, sp.Lifetime));
                float alpha = 1f - age;
                float half = WorldPixel * 0.5f;
                Vector3 center = is3D ? sp.Position + camBias : new Vector3(sp.Position.x, sp.Position.y, z2D);
                EmitBillboardQuad(inv, center, half, half, is3D,
                    new Vector4(1f, 1f, 1f, 0f),
                    new Color(sp.Seed, alpha, sp.Seed, 1f));
            }

            // 3) Onset spurt beads & continuous gravity drops
            for (int i = 0; i < drops.Count; i++)
            {
                var d = drops[i];
                float age = Mathf.Clamp01((simulationTime - d.Born) / Mathf.Max(0.01f, d.MaxLife));
                float wPx = d.Detached ? d.WidthPx : 2f;
                float hPx = d.Detached ? d.HeightPx : 2f;
                float alpha = d.Detached
                    ? (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.84f, 1f, age)))
                    : Mathf.Lerp(0.60f, 0.96f, Mathf.Clamp01((simulationTime - d.Born) / Mathf.Max(0.01f, d.GatherEnd - d.Born)));
                Vector3 center = is3D ? d.Position + camBias : new Vector3(d.Position.x, d.Position.y, z2D);
                EmitBillboardQuad(inv, center, wPx * WorldPixel * 0.5f, hPx * WorldPixel * 0.5f, is3D,
                    new Vector4(0f, wPx, hPx, 0f),
                    new Color(d.Seed, alpha, d.ToneBias, 1f));
            }

            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetUVs(1, metas);
            mesh.SetColors(colors);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            renderer.enabled = indices.Count > 0;
        }

        private void EmitBillboardQuad(Matrix4x4 inv, Vector3 center, float halfW, float halfH, bool is3D, Vector4 meta, Color color)
        {
            Vector3 right = (is3D ? activePlaneRight : Vector3.right) * halfW;
            Vector3 up = Vector3.up * halfH;
            EmitQuad(inv,
                center - right - up,
                center + right - up,
                center - right + up,
                center + right + up,
                meta, color);
        }

        private void EmitQuad(Matrix4x4 inv, Vector3 bl, Vector3 br, Vector3 tl, Vector3 tr, Vector4 meta, Color color)
        {
            int start = vertices.Count;
            vertices.Add(inv.MultiplyPoint3x4(bl));
            vertices.Add(inv.MultiplyPoint3x4(br));
            vertices.Add(inv.MultiplyPoint3x4(tl));
            vertices.Add(inv.MultiplyPoint3x4(tr));
            uvs.Add(Vector2.zero);
            uvs.Add(Vector2.right);
            uvs.Add(Vector2.up);
            uvs.Add(Vector2.one);
            for (int k = 0; k < 4; k++)
            {
                metas.Add(meta);
                colors.Add(color);
            }
            indices.Add(start); indices.Add(start + 2); indices.Add(start + 1);
            indices.Add(start + 2); indices.Add(start + 3); indices.Add(start + 1);
        }

        private bool DefaultProbeFloor(float worldX, float startY, out GroundSurface surface)
        {
            surface = default;
            if (!Finite(worldX) || !Finite(startY)) return false;
            int count = Physics2D.Raycast(new Vector2(worldX, startY), Vector2.down, floorFilter, probeHits, TerrainProbeDistance);
            for (int i = 0; i < count; i++)
            {
                var hit = probeHits[i];
                if (!hit.collider || hit.normal.y <= 0.25f) continue;
                if (hit.fraction <= 0f && hit.collider.gameObject.layer == oneWayLayer) continue;
                surface = new GroundSurface(hit.point.y, hit.normal);
                return surface.Valid;
            }
            return false;
        }

        private bool DefaultProbeWall(Vector2 originPos, float directionX, float maxDistance, out float hitX)
        {
            hitX = 0f;
            if (!Finite(originPos.x) || !Finite(originPos.y) || !Finite(directionX) || !Finite(maxDistance) || maxDistance <= 0.005f)
                return false;
            int count = Physics2D.Raycast(originPos, new Vector2(Mathf.Sign(directionX), 0f), wallFilter, probeHits, maxDistance);
            for (int i = 0; i < count; i++)
            {
                var hit = probeHits[i];
                if (!hit.collider || hit.fraction <= 0f || Mathf.Abs(hit.normal.x) < 0.65f) continue;
                hitX = hit.point.x;
                return true;
            }
            return false;
        }

        private bool DefaultProbeFloor3D(Vector3 worldOrigin, out GroundSurface3D surface)
        {
            surface = default;
            if (!Finite(worldOrigin.x) || !Finite(worldOrigin.y) || !Finite(worldOrigin.z)) return false;
            int count = Physics.RaycastNonAlloc(worldOrigin, Vector3.down, probeHits3D, TerrainProbeDistance, physics3DLayerMask, physics3DTriggerInteraction);
            float bestDist = float.MaxValue;
            int bestIdx = -1;
            for (int i = 0; i < count; i++)
            {
                var hit = probeHits3D[i];
                if (!hit.collider || hit.normal.y <= 0.25f) continue;
                if (hit.distance < bestDist) { bestDist = hit.distance; bestIdx = i; }
            }
            if (bestIdx < 0) return false;
            surface = new GroundSurface3D(probeHits3D[bestIdx].point, probeHits3D[bestIdx].normal);
            return surface.Valid;
        }

        private bool DefaultProbeWall3D(Vector3 worldOrigin, Vector3 direction, float maxDistance, out Vector3 hitPoint)
        {
            hitPoint = default;
            if (!Finite(worldOrigin.x) || !Finite(worldOrigin.y) || !Finite(worldOrigin.z) ||
                direction.sqrMagnitude <= 1e-6f || !Finite(maxDistance) || maxDistance <= 0.005f)
                return false;
            Vector3 dir = direction.normalized;
            int count = Physics.RaycastNonAlloc(worldOrigin, dir, probeHits3D, maxDistance, physics3DLayerMask, physics3DTriggerInteraction);
            float bestDist = float.MaxValue;
            int bestIdx = -1;
            for (int i = 0; i < count; i++)
            {
                var hit = probeHits3D[i];
                if (!hit.collider || hit.distance <= 0f || Mathf.Abs(hit.normal.y) > 0.55f) continue;
                if (hit.distance < bestDist) { bestDist = hit.distance; bestIdx = i; }
            }
            if (bestIdx < 0) return false;
            hitPoint = probeHits3D[bestIdx].point;
            return true;
        }

        public void Clear()
        {
            drops.Clear();
            splashes.Clear();
            stains.Clear();
            ResetOnset();
            hasPrevOrigin = false;
            if (renderer) renderer.enabled = false;
            if (mesh) mesh.Clear();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Clear();
            if (root)
            {
                var mf = root.GetComponent<MeshFilter>();
                if (mf) mf.sharedMesh = null;
                BodyVisual.DestroyOwned(root);
            }
            BodyVisual.DestroyOwned(mesh);
            BodyVisual.DestroyOwned(material);
        }

        private static Vector3 NormalizeHorizontalRight(Vector3 right)
        {
            Vector3 horiz = new(right.x, 0f, right.z);
            return horiz.sqrMagnitude > 1e-6f ? horiz.normalized : Vector3.right;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool HasInvertibleTransform(Transform t)
        {
            if (!t) return false;
            float det = t.localToWorldMatrix.determinant;
            if (!Finite(det) || Mathf.Abs(det) <= 1e-8f) return false;
            var w2l = t.worldToLocalMatrix;
            for (int i = 0; i < 16; i++)
                if (!Finite(w2l[i])) return false;
            return true;
        }

        private static float Hash(int value) => Mathf.Repeat(Mathf.Sin(value * 12.9898f + 78.233f) * 43758.5453f, 1f);
    }
}
