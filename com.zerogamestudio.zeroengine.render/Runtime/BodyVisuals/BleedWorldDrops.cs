using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Self-contained, caller-clocked world-space 16-PPU bleed droplet, onset spurt, impact splash,
    /// and real 2D terrain ground-stain presentation. Decoupled from gameplay, buffs, and scene assets.
    /// </summary>
    public sealed class BleedWorldDrops : IDisposable
    {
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

        public readonly struct WoundSite
        {
            public readonly Vector2 Position;
            public readonly bool Valid;
            public WoundSite(Vector2 position, bool valid = true)
            {
                Position = position;
                Valid = valid && !float.IsNaN(position.x) && !float.IsInfinity(position.x) &&
                        !float.IsNaN(position.y) && !float.IsInfinity(position.y);
            }
        }

        public delegate bool FloorProbe(float worldX, float startY, out GroundSurface surface);
        public delegate bool WallProbe(Vector2 origin, float directionX, float maxDistance, out float hitX);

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
        private readonly RaycastHit2D[] probeHits = new RaycastHit2D[4];
        private ContactFilter2D floorFilter;
        private ContactFilter2D wallFilter;
        private int oneWayLayer = -1;

        private readonly List<Drop> drops = new(MaximumDrops);
        private readonly List<Splash> splashes = new(MaximumSplashes);
        private readonly List<Stain> stains = new(MaximumStains);
        private readonly List<Vector3> vertices = new(MaximumQuads * 4);
        private readonly List<Vector2> uvs = new(MaximumQuads * 4);
        private readonly List<Vector4> metas = new(MaximumQuads * 4);
        private readonly List<Color> colors = new(MaximumQuads * 4);
        private readonly List<int> indices = new(MaximumQuads * 6);
        private readonly List<WoundSite> siteScratch = new(8);

        private readonly int[] laneCycles = { -1, -1, -1, -1 };
        private readonly bool[] onsetFired = new bool[6];
        private Vector3 prevOriginPos;
        private bool hasPrevOrigin;
        private float lastClock = -1f;
        private float simulationTime;
        private int serial;
        private bool disposed;

        private struct Drop
        {
            public Vector2 Position;
            public Vector2 Velocity;
            public Vector2 LocalAnchorOffset; // offset from actor center while gathering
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
            public float LastProbedX;
            public Vector2 FloorNormal;
        }

        private struct Splash
        {
            public Vector2 Position;
            public Vector2 Velocity;
            public float Born;
            public float Lifetime;
            public float Seed;
            public Vector2 PlanePoint;
            public Vector2 PlaneNormal;
            public bool HasFloor;
        }

        private struct Stain
        {
            public Vector2 Position;
            public Vector2 RightAxis;
            public Vector2 UpAxis;
            public float Born;
            public float Lifetime;
            public float WidthPx;
            public float Seed;
            public float LastImpactTime;
            public int Hits;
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
            floorProbe = customFloorProbe ?? DefaultProbeFloor;
            wallProbe = customWallProbe ?? DefaultProbeWall;

            oneWayLayer = oneWayPlatformLayer >= 0 ? oneWayPlatformLayer : LayerMask.NameToLayer("OneWayPlatform");
            int resolvedWallMask = wallLayerMask != 0 ? wallLayerMask : LayerMask.GetMask("Platform");
            int resolvedFloorMask = floorLayerMask != 0 ? floorLayerMask : LayerMask.GetMask("Platform", "OneWayPlatform");
            floorFilter = new ContactFilter2D { useTriggers = false };
            floorFilter.SetLayerMask(resolvedFloorMask);
            wallFilter = new ContactFilter2D { useTriggers = false };
            wallFilter.SetLayerMask(resolvedWallMask);

            root = new GameObject("ZeroEngineBleedWorldDrops") { hideFlags = HideFlags.DontSave };
            root.transform.SetParent(origin, false);
            mesh = new Mesh { name = "ZeroEngineBleedWorldDropsRuntime", hideFlags = HideFlags.HideAndDontSave };
            mesh.MarkDynamic();
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = root.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;

            if (shader && shader.isSupported)
            {
                material = new Material(shader) { name = "ZeroEngineBleedDropsRuntime", hideFlags = HideFlags.HideAndDontSave };
                renderer.sharedMaterial = material;
            }
        }

        public Vector2 GetDropWorldPosition(int index) => drops[index].Position;
        public Vector2 GetStainWorldPosition(int index) => stains[index].Position;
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
            siteScratch.Clear();
            if (woundSites != null)
            {
                for (int i = 0; i < woundSites.Count; i++)
                    siteScratch.Add(new WoundSite(woundSites[i], true));
            }
            Advance(bodyClock, deltaTime, torsoCenter, torsoHalfWidth, footY, bodyHeight, emitting, motionSpeed, dripPeriod, siteScratch);
        }

        public void Advance(float bodyClock, float deltaTime, Vector2 torsoCenter, float torsoHalfWidth,
            float footY, float bodyHeight, bool emitting, float motionSpeed, float dripPeriod,
            IReadOnlyList<WoundSite> woundSites)
        {
            if (disposed || !origin || !material) return;
            if (!Finite(bodyClock) || !Finite(deltaTime) || deltaTime < 0f) return;

            bool validSpatial = Finite(torsoCenter.x) && Finite(torsoCenter.y) &&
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
            Vector2 actorVel = Vector2.zero;
            Vector3 originNow = origin.position;
            if (hasPrevOrigin && dt > 0.0001f && Finite(originNow.x) && Finite(originNow.y))
            {
                Vector2 rawVel = (Vector2)(originNow - prevOriginPos) / dt;
                if (rawVel.sqrMagnitude < 2500f) actorVel = Vector2.ClampMagnitude(rawVel, 14f);
            }
            if (Finite(originNow.x) && Finite(originNow.y))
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
                TryEmitOnsetSpurts(bodyClock, torsoCenter, safeSpan, footY, safeHeight, actorVel, woundSites);
                if (speed > 0.001f)
                    TryEmitContinuousDrops(bodyClock * speed, torsoCenter, safeSpan, footY, safeHeight, period, actorVel, woundSites);
            }

            if (dt > 0f)
            {
                StepDrops(dt, torsoCenter, actorVel, woundSites);
                StepSplashes(dt);
                StepStains();
            }

            RebuildMesh();
        }

        private static bool TryGetValidSlot(IReadOnlyList<WoundSite> sites, int preferredSlot, out int resolvedSlot, out Vector2 pos)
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

        private void TryEmitOnsetSpurts(float bodyClock, Vector2 torsoCenter, float torsoSpan,
            float footY, float bodyHeight, Vector2 actorVel, IReadOnlyList<WoundSite> woundSites)
        {
            if (bodyClock > 0.30f) return;
            for (int k = 0; k < 6; k++)
            {
                if (onsetFired[k]) continue;
                float launch = 0.01f + (k % 3) * 0.04f;
                if (bodyClock < launch) continue;
                onsetFired[k] = true;

                float fallbackSide = (k == 1 || k == 3 || k == 5) ? 1f : -1f;
                Vector2 pos;
                float side;
                if (TryGetValidSlot(woundSites, k, out _, out var sitePos))
                {
                    pos = sitePos;
                    float dx = pos.x - torsoCenter.x;
                    side = Mathf.Abs(dx) > WorldPixel * 0.5f ? Mathf.Sign(dx) : fallbackSide;
                }
                else
                {
                    side = fallbackSide;
                    float xFrac = k < 2 ? 0.42f : (k < 4 ? 0.32f : 0.16f);
                    float yFrac = k == 0 ? 0.56f : k == 1 ? 0.44f : k == 2 ? 0.50f : k == 3 ? 0.38f : k == 4 ? 0.32f : 0.48f;
                    pos = new Vector2(torsoCenter.x + side * torsoSpan * xFrac, footY + bodyHeight * yFrac);
                }

                float vx = side * (k < 2 ? 1.50f : (k < 4 ? 1.10f : 0.72f)) + actorVel.x * 0.28f;
                float vy = (k < 2 ? 1.65f : (k < 4 ? 1.25f : 0.92f)) + Mathf.Clamp(actorVel.y * 0.20f, -0.8f, 1.6f);

                var drop = new Drop
                {
                    Position = pos,
                    Velocity = new Vector2(vx, vy),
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
                RefreshDropFloor(ref drop, pos.x, pos.y);
                AddDrop(drop);
            }
        }

        private void TryEmitContinuousDrops(float scaledClock, Vector2 torsoCenter, float torsoSpan,
            float footY, float bodyHeight, float period, Vector2 actorVel, IReadOnlyList<WoundSite> woundSites)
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

                Vector2 pos;
                Vector2 offset;
                int woundIdx;
                if (TryGetValidSlot(woundSites, d, out int slotIdx, out var sitePos))
                {
                    woundIdx = slotIdx;
                    float jitterX = (Hash(++serial * 13 + d) - 0.5f) * WorldPixel * 0.5f;
                    pos = sitePos + new Vector2(jitterX, 0f);
                    offset = new Vector2(jitterX, 0f);
                }
                else
                {
                    woundIdx = -1;
                    float lane = d == 0 ? -0.58f : d == 1 ? 0.56f : d == 2 ? -0.24f : 0.22f;
                    float startH = d == 0 ? 0.56f : d == 1 ? 0.46f : d == 2 ? 0.34f : 0.50f;
                    float jitterX = (Hash(++serial * 13 + d) - 0.5f) * WorldPixel * 0.8f;
                    offset = new Vector2(lane * torsoSpan + jitterX, (footY + bodyHeight * startH) - torsoCenter.y);
                    pos = torsoCenter + offset;
                }

                var drop = new Drop
                {
                    Position = pos,
                    Velocity = new Vector2(actorVel.x * 0.30f, -0.35f),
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

        private void StepDrops(float dt, Vector2 torsoCenter, Vector2 actorVel, IReadOnlyList<WoundSite> woundSites)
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
                            d.Position = woundSites[d.WoundIndex].Position + new Vector2(d.LocalAnchorOffset.x, -gt * WorldPixel * 0.8f);
                        else
                            lostTrackedSlot = true;
                    }
                    else
                    {
                        d.Position = torsoCenter + d.LocalAnchorOffset - new Vector2(0f, gt * WorldPixel * 0.8f);
                    }

                    if (lostTrackedSlot || simulationTime >= d.GatherEnd)
                    {
                        d.Detached = true;
                        d.Velocity = new Vector2(actorVel.x * 0.30f + (d.Seed - 0.5f) * 0.18f,
                            Mathf.Min(0f, actorVel.y * 0.20f) - 0.45f);
                        RefreshDropFloor(ref d, d.Position.x, d.Position.y);
                    }
                    drops[i] = d;
                    continue;
                }

                Vector2 prevPos = d.Position;
                d.Velocity.y -= Gravity * dt;
                d.Velocity.x *= Mathf.Exp(-1.15f * dt);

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

                // Frame-rate-independent descending terrain probe from prevPos.y (never snaps upward, never misses ledges at 60/120Hz)
                if (d.Velocity.y <= 0f)
                {
                    bool needProbe = !d.HasFloor ||
                                     Mathf.Abs(d.Position.x - d.LastProbedX) >= WorldPixel * 0.5f ||
                                     d.Position.y <= d.FloorY + WorldPixel * 0.5f;
                    if (needProbe)
                        RefreshDropFloor(ref d, d.Position.x, prevPos.y);

                    if (d.HasFloor && d.Position.y <= d.FloorY + WorldPixel * 0.25f)
                    {
                        Vector2 impactPos = new(d.Position.x, d.FloorY);
                        OnDropHitGround(impactPos, d.FloorNormal, d.Seed, d.Onset);
                        drops.RemoveAt(i);
                        continue;
                    }
                }

                drops[i] = d;
            }
        }

        private void RefreshDropFloor(ref Drop d, float probeX, float startY)
        {
            d.LastProbedX = probeX;
            if (floorProbe != null && floorProbe(probeX, startY, out var surface) &&
                surface.Valid && surface.Y <= startY + 0.004f)
            {
                d.HasFloor = true;
                d.FloorY = surface.Y;
                d.FloorNormal = surface.Normal;
            }
            else
            {
                d.HasFloor = false;
                d.FloorY = float.NegativeInfinity;
                d.FloorNormal = Vector2.up;
            }
        }

        private void OnDropHitGround(Vector2 impactPos, Vector2 normal, float seed, bool isOnset)
        {
            Vector2 upAxis = normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector2.up;
            Vector2 rightAxis = new(upAxis.y, -upAxis.x);

            // 1) Spawn 2 crisp 1px bounce splash pips aligned to contact plane
            for (int s = 0; s < 2; s++)
            {
                float dir = s == 0 ? -1f : 1f;
                float sRnd = Hash(++serial * 17 + s);
                var sp = new Splash
                {
                    Position = impactPos + upAxis * (WorldPixel * 0.6f),
                    Velocity = rightAxis * (dir * Mathf.Lerp(0.85f, 1.85f, sRnd)) + upAxis * Mathf.Lerp(1.15f, 2.05f, sRnd),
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

            // 2) Keep exact sloped surface point on slopes; 16-PPU snap X only on flat floors
            bool isSlope = Mathf.Abs(upAxis.x) > 0.05f;
            Vector2 anchorPos = isSlope
                ? impactPos
                : new Vector2(Mathf.Round(impactPos.x / WorldPixel) * WorldPixel, impactPos.y);

            for (int i = stains.Count - 1; i >= 0; i--)
            {
                var existing = stains[i];
                if (Vector2.Dot(existing.UpAxis, upAxis) < 0.92f) continue;
                Vector2 delta = anchorPos - existing.Position;
                float along = Mathf.Abs(Vector2.Dot(delta, rightAxis));
                float perp = Mathf.Abs(Vector2.Dot(delta, upAxis));
                if (along <= StainMergeX && perp <= StainMergeY)
                {
                    existing.Hits = Mathf.Min(existing.Hits + 1, 6);
                    existing.WidthPx = Mathf.Min(7f, existing.WidthPx + 1f);
                    existing.Born = simulationTime;
                    existing.Lifetime = Mathf.Min(MaxStainLifetime, existing.Lifetime + 0.35f);
                    existing.LastImpactTime = simulationTime;
                    stains[i] = existing;
                    return;
                }
            }

            float stainW = isOnset ? (seed > 0.5f ? 4f : 3f) : (seed > 0.55f ? 4f : 3f);
            var stain = new Stain
            {
                Position = anchorPos,
                RightAxis = rightAxis,
                UpAxis = upAxis,
                Born = simulationTime,
                Lifetime = DefaultStainLifetime + seed * 0.85f,
                WidthPx = stainW,
                Seed = seed,
                LastImpactTime = simulationTime,
                Hits = 1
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
                    float signedDist = Vector2.Dot(sp.Position - sp.PlanePoint, sp.PlaneNormal);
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

        private void RebuildMesh()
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
            float z = origin.position.z;

            // 1) Ground blood stains first (drawn underneath splashes & drops)
            for (int i = 0; i < stains.Count; i++)
            {
                var st = stains[i];
                float age = Mathf.Clamp01((simulationTime - st.Born) / Mathf.Max(0.01f, st.Lifetime));
                float fadeOut = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.68f, 1f, age));
                float impactPulse = 1f - Mathf.Clamp01((simulationTime - st.LastImpactTime) / 0.22f);
                float w = st.WidthPx * WorldPixel;
                float h = 2f * WorldPixel;
                Vector2 halfR = st.RightAxis * (w * 0.5f);
                Vector2 upH = st.UpAxis * h;
                Vector2 basePt = st.Position;
                EmitQuad(inv,
                    new Vector3(basePt.x - halfR.x, basePt.y - halfR.y, z),
                    new Vector3(basePt.x + halfR.x, basePt.y + halfR.y, z),
                    new Vector3(basePt.x - halfR.x + upH.x, basePt.y - halfR.y + upH.y, z),
                    new Vector3(basePt.x + halfR.x + upH.x, basePt.y + halfR.y + upH.y, z),
                    new Vector4(2f, st.WidthPx, 2f, impactPulse),
                    new Color(st.Seed, fadeOut, Mathf.Clamp01((st.Hits - 1) / 4f), 1f));
            }

            // 2) Impact splash pips
            for (int i = 0; i < splashes.Count; i++)
            {
                var sp = splashes[i];
                float age = Mathf.Clamp01((simulationTime - sp.Born) / Mathf.Max(0.01f, sp.Lifetime));
                float alpha = 1f - age;
                float half = WorldPixel * 0.5f;
                Vector2 p = sp.Position;
                EmitAxisQuad(inv, p, half, half, z,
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
                EmitAxisQuad(inv, d.Position, wPx * WorldPixel * 0.5f, hPx * WorldPixel * 0.5f, z,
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

        private void EmitAxisQuad(Matrix4x4 inv, Vector2 center, float halfW, float halfH, float z, Vector4 meta, Color color)
        {
            EmitQuad(inv,
                new Vector3(center.x - halfW, center.y - halfH, z),
                new Vector3(center.x + halfW, center.y - halfH, z),
                new Vector3(center.x - halfW, center.y + halfH, z),
                new Vector3(center.x + halfW, center.y + halfH, z),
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
