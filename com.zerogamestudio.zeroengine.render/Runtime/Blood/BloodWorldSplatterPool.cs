using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Tilemaps;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Bounded, zero-GC pooled room splatter manager for pixel-art world blood decals:
    /// floor puddles, depth-graded backdrop/side-wall splatters with slow gravity drips,
    /// ceiling splashes, falling ledge/body blood drops, and subtle bloody footprints.
    /// Reusable across any Unity URP project via <see cref="BloodVisualContext"/>.
    /// </summary>
    public sealed class BloodWorldSplatterPool : MonoBehaviour
    {
        private const int MaxFloorPuddles = 36;
        private const int MaxWallSplatters = 24;
        private const int MaxFootprints = 20;
        private const int MaxFallingDrips = 16;

        private static readonly int PixelWorldSizeId = Shader.PropertyToID("_PixelWorldSize");
        private static readonly int DecalParamsId = Shader.PropertyToID("_DecalParams");
        private static readonly int DecalTimingId = Shader.PropertyToID("_DecalTiming");
        private static readonly int QuadSizeId = Shader.PropertyToID("_QuadSize");
        private static readonly int WallClipRectId = Shader.PropertyToID("_WallClipRect");
        private static readonly int WallDepthParamsId = Shader.PropertyToID("_WallDepthParams");
        private static readonly int SurfacePropId = Shader.PropertyToID("_Surface");

        private static readonly Vector4 UnclippedRect = new(-100000f, -100000f, 100000f, 100000f);
        private static readonly Vector3Int[] NeighborOffsets =
        {
            new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0)
        };

        private static readonly string[] ExcludedNameTokens =
        {
            "glass", "window", "sky", "cloud", "fog", "mist", "light", "lamp", "glow", "vfx", "fx",
            "particle", "rain", "water", "puddle", "wire", "cable", "chain", "rope", "fence", "railing",
            "rail", "grass", "bush", "vine", "ivy", "moss", "weed", "flower", "plant", "foliage",
            "leaf", "leaves", "tree", "branch", "trash", "blood",
            "aircon", "air_con", "ac_unit", "acunit", "pipe", "duct", "vent", "grate",
            "trim", "frame", "molding", "prop", "box", "crate", "wood", "plank",
            "rubble", "debris", "board", "door", "gate", "sign", "stair", "scaffold",
            "pole", "shelf", "table", "chair", "bench", "barrel", "drum", "bottle",
            "statue", "candle", "torch", "rack", "cloth", "tarp", "awning"
        };

        private static readonly string[] ExcludedParentTokens =
        {
            "sky", "glass", "window", "vfx", "light"
        };

        private static readonly string[] ExcludedMeshShaderTokens =
        {
            "sky", "glass", "water", "particle", "additive", "transparent", "decal",
            "fullscreen", "ui/", "trail", "glow"
        };

        private static readonly string[] Excluded2DShaderTokens =
        {
            "sky", "glass", "water", "particle", "additive", "decal", "fullscreen", "ui/", "glow"
        };

        private struct DecalSlot
        {
            public Transform Transform;
            public MeshRenderer Renderer;
            public int Kind; // 0=floor/ceiling, 1=wall, 2=footprint
            public int StyleId;
            public float Age;
            public float HoldDuration;
            public float FadeDuration;
            public float OxidationSeconds;
            public float SpreadSeconds;
            public float DripDuration;
            public float Seed;
            public float DirX;
            public Vector2 PixelSize;
            public Vector2 QuadSize;
            public Vector4 ClipRect;
            public float WallDepth;
            public bool Active;
        }

        private struct FallingDrip
        {
            public Transform Transform;
            public MeshRenderer Renderer;
            public Vector3 Position;
            public float VelocityY;
            public float HangTimer;
            public float Age;
            public float PixelSize;
            public int StyleId;
            public uint Seed;
            public bool Active;
        }

        private struct BackdropSurface
        {
            public float MinX, MaxX, MinY, MaxY, FrontZ, MaxZ;
            public Tilemap Tilemap;
            public Renderer SourceRenderer;
        }

        private readonly DecalSlot[] floorSlots = new DecalSlot[MaxFloorPuddles];
        private readonly DecalSlot[] wallSlots = new DecalSlot[MaxWallSplatters];
        private readonly DecalSlot[] footprintSlots = new DecalSlot[MaxFootprints];
        private readonly FallingDrip[] dripSlots = new FallingDrip[MaxFallingDrips];
        private readonly List<BackdropSurface> backdrops = new(64);
        private readonly List<Material> sharedMatScratch = new(4);
        private readonly Dictionary<long, float> recentCrowdTiles = new(64);
        private readonly Dictionary<long, float> recentHitFloorTiles = new(32);
        private readonly List<long> expiredCooldownScratch = new(32);
        private readonly RaycastHit2D[] rayHits = new RaycastHit2D[4];

        private BloodVisualContext context;
        private ContactFilter2D terrainFilter;
        private int excludedWallLayerMask;
        private Mesh centeredQuad;
        private Material decalMaterial;
        private MaterialPropertyBlock block;
        private Transform cachedRoom;
        private int scopeVersion;
        private int floorCursor, wallCursor, footCursor, dripCursor;
        private Vector2 lastWallStampXY;
        private bool hasLastWallStamp;
        private bool disposing;

        public int ActiveFloorPuddles => CountActive(floorSlots);
        public int ActiveWallSplatters => CountActive(wallSlots);
        public int ActiveFootprints => CountActive(footprintSlots);
        public int ActiveDrips => CountActiveDrips();
        public int AllocatedSlotObjects => transform.childCount;
        public int CachedBackdropCount => backdrops.Count;

        internal static bool TryProbeBackdrop(BloodVisualContext context, Vector3 origin, float maxDist, out float wallZ)
        {
            wallZ = float.PositiveInfinity;
            if (context == null) return false;
            if (context.ArtDirection == BloodArtDirection.Baseline && !context.WorldSplatters)
                return false;
            var host = EnsureHost(context);
            return host && host.TryFindBackdropHit(origin.x, origin.y, origin.z, maxDist, out wallZ, out _, out _, out _);
        }

        internal static bool TryProbeBackdropSurface(BloodVisualContext context, Vector3 origin, float maxDist,
            out float wallZ, out Vector3 hitNormal, out Quaternion rotation, out Vector4 clipRect)
        {
            wallZ = float.PositiveInfinity;
            hitNormal = Vector3.back;
            rotation = Quaternion.identity;
            clipRect = UnclippedRect;
            if (context == null) return false;
            if (context.ArtDirection == BloodArtDirection.Baseline && !context.WorldSplatters)
                return false;
            var host = EnsureHost(context);
            return host && host.TryFindBackdropHit(origin.x, origin.y, origin.z, maxDist, out wallZ, out hitNormal, out rotation, out clipRect);
        }

        internal static bool TryProbeWallSurface(BloodVisualContext context, Vector3 origin, Vector2 direction, float maxDist, bool allowFallbacks,
            out Vector3 hitPoint, out Vector3 hitNormal, out Quaternion rotation, out Vector4 clipRect)
        {
            hitPoint = default;
            hitNormal = Vector3.back;
            rotation = Quaternion.identity;
            clipRect = UnclippedRect;
            if (context == null || !float.IsFinite(maxDist) || maxDist <= 0.1f) return false;
            if (context.ArtDirection == BloodArtDirection.Baseline && !context.WorldSplatters)
                return false;
            var host = EnsureHost(context);
            if (!host) return false;
            float sign = Mathf.Abs(direction.x) > 0.05f ? Mathf.Sign(direction.x) : 1f;
            float targetX = origin.x + sign * 1.15f;
            float targetY = origin.y + 0.35f + Mathf.Clamp(direction.y, -0.6f, 0.8f) * 0.55f;
            if (!host.TryProbeBackdropWithFallbacks(targetX, targetY, origin.x, origin.y, origin.z, sign, maxDist, allowFallbacks,
                    out float hitX, out float hitY, out float wallZ, out hitNormal, out rotation, out clipRect))
                return false;
            hitPoint = new Vector3(hitX, hitY, wallZ) + hitNormal * 0.045f;
            return true;
        }

        internal static bool TryProbeSideWall(BloodVisualContext context, Vector3 origin, Vector2 direction, float maxDist,
            out Vector3 hitPoint, out Vector3 hitNormal, out Vector4 clipRect)
        {
            hitPoint = default;
            hitNormal = Vector3.left;
            clipRect = UnclippedRect;
            if (context == null || !float.IsFinite(maxDist) || maxDist <= 0.05f) return false;
            if (context.ArtDirection == BloodArtDirection.Baseline && !context.WorldSplatters)
                return false;
            var host = EnsureHost(context);
            if (!host) return false;
            Vector2 dir = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector2.right;
            int hits = Physics2D.Raycast(origin, dir, host.terrainFilter, host.rayHits, maxDist);
            for (int i = 0; i < hits; i++)
            {
                if (Mathf.Abs(host.rayHits[i].normal.x) < 0.7f) continue;
                var hit = host.rayHits[i];
                var colBounds = hit.collider ? hit.collider.bounds : default;
                clipRect = hit.collider
                    ? new Vector4(-100000f, colBounds.min.y + 0.02f, 100000f, colBounds.max.y - 0.02f)
                    : UnclippedRect;
                hitNormal = new Vector3(hit.normal.x, 0f, 0f).normalized;
                hitPoint = new Vector3(hit.point.x + hit.normal.x * 0.03f, hit.point.y, origin.z);
                return true;
            }
            return false;
        }

        internal static bool HasFloorBloodNear(BloodVisualContext context, Vector2 worldPos, float radius)
        {
            if (context == null || !context.WorldSplatters || !float.IsFinite(worldPos.x) || !float.IsFinite(worldPos.y))
                return false;
            var host = context.WorldSplatters;
            if (!host.gameObject.activeInHierarchy) return false;
            float pad = Mathf.Clamp(float.IsFinite(radius) ? radius : 0.25f, 0f, 1.5f);
            for (int i = 0; i < host.floorSlots.Length; i++)
            {
                ref var slot = ref host.floorSlots[i];
                if (!slot.Active || !slot.Transform) continue;
                if (slot.Age > slot.HoldDuration + slot.FadeDuration * 0.5f) continue;
                Vector3 p = slot.Transform.position;
                float halfW = Mathf.Max(0.18f, slot.QuadSize.x * 0.42f);
                if (Mathf.Abs(worldPos.x - p.x) <= halfW + pad &&
                    Mathf.Abs(worldPos.y - p.y) <= 0.22f + pad * 0.45f)
                    return true;
            }
            return false;
        }

        internal static void RefreshPalette(BloodVisualContext context)
        {
            if (context == null || !context.WorldSplatters) return;
            context.WorldSplatters.RefreshActiveSlotPalettes();
        }

        internal static void OnDeathBurst(BloodVisualContext context, Vector3 origin, Vector2 direction, Vector2 pixelSize, uint seed)
        {
            if (context == null || context.ArtDirection == BloodArtDirection.Baseline) return;
            var host = EnsureHost(context);
            if (!host) return;
            var profile = BloodArtProfile.For(context.ArtDirection);
            host.TrySpawnBackdropOrWallSplatter(origin, direction, pixelSize, profile, seed, isHit: false);
            host.TrySpawnFloorAndLedge(origin, direction, pixelSize, profile, seed, isHit: false);
            host.TrySpawnCeilingSplatter(origin, direction, pixelSize, profile, seed, isHit: false);
        }

        internal static void OnHitSpray(BloodVisualContext context, Vector3 origin, Vector2 direction, Vector2 pixelSize, uint seed)
        {
            if (context == null || context.ArtDirection == BloodArtDirection.Baseline) return;
            var host = EnsureHost(context);
            if (!host) return;
            var profile = BloodArtProfile.For(context.ArtDirection);
            host.TrySpawnBackdropOrWallSplatter(origin, direction, pixelSize, profile, seed, isHit: true);
            host.TrySpawnFloorAndLedge(origin, direction, pixelSize, profile, seed, isHit: true);
            if (direction.y > 0.20f)
                host.TrySpawnCeilingSplatter(origin, direction, pixelSize, profile, seed, isHit: true);
        }

        internal static void SpawnCrowdFloorPuddle(BloodVisualContext context, Vector3 floorPoint, Vector3 floorNormal, Vector2 pixelSize, uint seed)
        {
            if (context == null || context.ArtDirection == BloodArtDirection.Baseline) return;
            var host = EnsureHost(context);
            if (!host) return;
            var profile = BloodArtProfile.For(context.ArtDirection);
            host.TrySpawnCrowdPuddle(floorPoint, floorNormal, pixelSize, profile, seed);
        }

        internal static void SpawnBodyDrip(BloodVisualContext context, Vector3 origin, Vector2 pixelSize, uint seed)
        {
            if (context == null || context.ArtDirection == BloodArtDirection.Baseline) return;
            var host = EnsureHost(context);
            if (!host) return;
            var profile = BloodArtProfile.For(context.ArtDirection);
            host.EmitFallingDrip(origin, 0.04f, pixelSize.x, profile.StyleId, seed);
        }

        internal static void SpawnFootprint(BloodVisualContext context, Vector3 footWorldPos, float facingDirX, Vector2 pixelSize, float opacityScale, uint seed)
        {
            if (context == null || context.ArtDirection == BloodArtDirection.Baseline) return;
            var host = EnsureHost(context);
            if (!host) return;
            var profile = BloodArtProfile.For(context.ArtDirection);
            host.EmitFootprint(footWorldPos, facingDirX, pixelSize, profile, opacityScale, seed);
        }

        internal static void Clear(BloodVisualContext context)
        {
            if (context == null || !context.WorldSplatters) return;
            var host = context.WorldSplatters;
            context.WorldSplatters = null;
            host.disposing = true;
            host.DisposeResources();
            BloodVisualResources.DestroyOwned(host.gameObject);
        }

        private static BloodWorldSplatterPool EnsureHost(BloodVisualContext context)
        {
            if (context == null || context.IsDisposed) return null;
            var room = context.ResidueParent;
            if (room && !room.gameObject.activeInHierarchy) return null;
            var current = context.WorldSplatters;
            if (current)
            {
                if (!current.gameObject.activeInHierarchy || current.cachedRoom != room || current.scopeVersion != context.ScopeVersion)
                    Clear(context);
                else
                {
                    current.SyncMasksFromContext();
                    return current;
                }
            }
            var decalShader = context.Resources.DecalShader;
            if (!decalShader || !decalShader.isSupported) return null;
            var host = new GameObject("ZeroEngine Blood World Splatters") { hideFlags = HideFlags.DontSave };
            if (room) host.transform.SetParent(room, false);
            current = host.AddComponent<BloodWorldSplatterPool>();
            current.Initialize(context, decalShader, room);
            context.WorldSplatters = current;
            return current;
        }

        private void Initialize(BloodVisualContext owner, Shader decalShader, Transform room)
        {
            context = owner;
            scopeVersion = owner.ScopeVersion;
            decalMaterial = new Material(decalShader) { hideFlags = HideFlags.HideAndDontSave };
            block = new MaterialPropertyBlock();
            centeredQuad = BuildCenteredQuad();
            terrainFilter = new ContactFilter2D { useTriggers = false };
            SyncMasksFromContext();

            // Lazily allocate slot GameObjects on first use to avoid a 96-object synchronous spike on first splash.
            for (int i = 0; i < floorSlots.Length; i++) floorSlots[i] = new DecalSlot { Kind = 0, ClipRect = UnclippedRect };
            for (int i = 0; i < wallSlots.Length; i++) wallSlots[i] = new DecalSlot { Kind = 1, ClipRect = UnclippedRect };
            for (int i = 0; i < footprintSlots.Length; i++) footprintSlots[i] = new DecalSlot { Kind = 2, ClipRect = UnclippedRect };
            for (int i = 0; i < dripSlots.Length; i++) dripSlots[i] = default;
            RefreshRoomBackdrops(room);
            enabled = false;
        }

        private void SyncMasksFromContext()
        {
            if (context == null) return;
            terrainFilter.SetLayerMask(context.TerrainMask);
            excludedWallLayerMask = context.ExcludedWallMask;
        }

        private static int CountActive(DecalSlot[] arr)
        {
            int n = 0;
            for (int i = 0; i < arr.Length; i++) if (arr[i].Active) n++;
            return n;
        }

        private int CountActiveDrips()
        {
            int n = 0;
            for (int i = 0; i < dripSlots.Length; i++) if (dripSlots[i].Active) n++;
            return n;
        }

        private void EnsureDecalSlotCreated(ref DecalSlot slot, string prefix, int index)
        {
            if (slot.Renderer && slot.Transform) return;
            var go = new GameObject(prefix + "_" + index) { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = centeredQuad;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = decalMaterial;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            mr.enabled = false;
            slot.Transform = go.transform;
            slot.Renderer = mr;
        }

        private void EnsureDripSlotCreated(ref FallingDrip drip, int index)
        {
            if (drip.Renderer && drip.Transform) return;
            var go = new GameObject("BloodDrip_" + index) { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = centeredQuad;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = decalMaterial;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            mr.enabled = false;
            drip.Transform = go.transform;
            drip.Renderer = mr;
        }

        private void DeactivateAllSlots()
        {
            DeactivateSlotArray(floorSlots);
            DeactivateSlotArray(wallSlots);
            DeactivateSlotArray(footprintSlots);
            for (int i = 0; i < dripSlots.Length; i++)
            {
                dripSlots[i].Active = false;
                if (dripSlots[i].Renderer) dripSlots[i].Renderer.enabled = false;
            }
            recentCrowdTiles.Clear();
            recentHitFloorTiles.Clear();
            hasLastWallStamp = false;
            enabled = false;
        }

        private static void DeactivateSlotArray(DecalSlot[] arr)
        {
            for (int i = 0; i < arr.Length; i++)
            {
                arr[i].Active = false;
                if (arr[i].Renderer) arr[i].Renderer.enabled = false;
            }
        }

        private void RefreshActiveSlotPalettes()
        {
            RefreshSlotArrayPalette(floorSlots);
            RefreshSlotArrayPalette(wallSlots);
            RefreshSlotArrayPalette(footprintSlots);
            for (int i = 0; i < dripSlots.Length; i++)
            {
                ref var drip = ref dripSlots[i];
                if (drip.Active && drip.Renderer) UpdateDripBlock(in drip);
            }
        }

        private void RefreshSlotArrayPalette(DecalSlot[] arr)
        {
            for (int i = 0; i < arr.Length; i++)
            {
                ref var slot = ref arr[i];
                if (slot.Active && slot.Renderer) ApplyDecalBlock(in slot);
            }
        }

        private void RefreshRoomBackdrops(Transform room)
        {
            cachedRoom = room;
            backdrops.Clear();
            recentCrowdTiles.Clear();
            recentHitFloorTiles.Clear();
            hasLastWallStamp = false;
            if (!room) return;

            // 1. Opaque 3D MeshRenderer walls & tall architectural pillars.
            foreach (var mr in room.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!IsSolidWallRenderer(mr, requireOpaqueMaterial: true)) continue;
                var b = mr.bounds;
                if (b.size.x < 0.72f || b.size.y < 1.80f) continue;
                if (b.size.x > 120f && b.size.y > 60f) continue;
                backdrops.Add(new BackdropSurface
                {
                    MinX = b.min.x,
                    MaxX = b.max.x,
                    MinY = b.min.y,
                    MaxY = b.max.y,
                    FrontZ = b.min.z,
                    MaxZ = b.max.z,
                    Tilemap = null,
                    SourceRenderer = mr,
                });
            }

            MergeCoplanarWallSurfaces();

            // 2. 2D TilemapRenderer backdrop walls, validated at exact painted-tile level.
            foreach (var tr in room.GetComponentsInChildren<TilemapRenderer>(false))
            {
                if (!IsSolidWallRenderer(tr, requireOpaqueMaterial: false)) continue;
                var tm = tr.GetComponent<Tilemap>();
                if (!tm) continue;
                float z = tr.transform.position.z;
                if (z < -0.05f) continue;
                bool hasCol2D = tr.GetComponent<Collider2D>() != null;
                if (z < 0.08f && (hasCol2D || (tr.sortingOrder > -2 && !ContainsToken(tr.name, "back") && !ContainsToken(tr.name, "wall"))))
                    continue;
                var b = tr.bounds;
                if (b.size.x < 0.8f || b.size.y < 0.8f) continue;
                float fz = Mathf.Max(z, b.min.z);
                backdrops.Add(new BackdropSurface
                {
                    MinX = b.min.x,
                    MaxX = b.max.x,
                    MinY = b.min.y,
                    MaxY = b.max.y,
                    FrontZ = fz,
                    MaxZ = Mathf.Max(fz, b.max.z),
                    Tilemap = tm,
                    SourceRenderer = tr,
                });
            }

            // 3. Large background SpriteRenderer walls strictly behind gameplay plane.
            foreach (var sr in room.GetComponentsInChildren<SpriteRenderer>(false))
            {
                if (!sr.sprite || !IsSolidWallRenderer(sr, requireOpaqueMaterial: false)) continue;
                var b = sr.bounds;
                if (b.min.z <= 0.12f) continue;
                if (b.size.x < 1.50f || b.size.y < 1.50f) continue;
                if (b.size.x > 100f && b.size.y > 50f) continue;
                backdrops.Add(new BackdropSurface
                {
                    MinX = b.min.x,
                    MaxX = b.max.x,
                    MinY = b.min.y,
                    MaxY = b.max.y,
                    FrontZ = b.min.z,
                    MaxZ = b.max.z,
                    Tilemap = null,
                    SourceRenderer = sr,
                });
            }
        }

        private void MergeCoplanarWallSurfaces()
        {
            for (int pass = 0; pass < 4; pass++)
            {
                bool mergedAny = false;
                for (int i = 0; i < backdrops.Count; i++)
                {
                    var a = backdrops[i];
                    if (a.Tilemap) continue;
                    for (int j = i + 1; j < backdrops.Count; j++)
                    {
                        var b = backdrops[j];
                        if (b.Tilemap) continue;
                        if (Mathf.Abs(a.FrontZ - b.FrontZ) > 0.55f) continue;

                        float overlapY = Mathf.Min(a.MaxY, b.MaxY) - Mathf.Max(a.MinY, b.MinY);
                        float minH = Mathf.Min(a.MaxY - a.MinY, b.MaxY - b.MinY);
                        bool horizStrip = overlapY >= minH * 0.55f &&
                                          (Mathf.Abs(a.MinY - b.MinY) <= 0.70f || Mathf.Abs(a.MaxY - b.MaxY) <= 0.70f) &&
                                          a.MaxX >= b.MinX - 0.25f && b.MaxX >= a.MinX - 0.25f;
                        bool vertStrip = Mathf.Abs(a.MinX - b.MinX) <= 0.55f &&
                                         Mathf.Abs(a.MaxX - b.MaxX) <= 0.55f &&
                                         a.MaxY >= b.MinY - 0.25f && b.MaxY >= a.MinY - 0.25f;
                        if (!horizStrip && !vertStrip) continue;

                        a.MinX = Mathf.Min(a.MinX, b.MinX);
                        a.MaxX = Mathf.Max(a.MaxX, b.MaxX);
                        a.MinY = Mathf.Min(a.MinY, b.MinY);
                        a.MaxY = Mathf.Max(a.MaxY, b.MaxY);
                        a.FrontZ = Mathf.Min(a.FrontZ, b.FrontZ);
                        a.MaxZ = Mathf.Max(a.MaxZ, b.MaxZ);
                        a.SourceRenderer = null;
                        backdrops[i] = a;
                        backdrops.RemoveAt(j);
                        j--;
                        mergedAny = true;
                    }
                }
                if (!mergedAny) break;
            }
        }

        private bool IsSolidWallRenderer(Renderer r, bool requireOpaqueMaterial)
        {
            if (!r || !r.enabled || !r.gameObject.activeInHierarchy) return false;
            if (((1 << r.gameObject.layer) & excludedWallLayerMask) != 0) return false;
            if (r is ParticleSystemRenderer) return false;
            if (r.GetComponentInParent<BloodWorldSplatterPool>() || r.GetComponentInParent<BloodBurstView>() ||
                r.GetComponentInParent<BloodImpactView>() || r.GetComponentInParent<Canvas>())
                return false;
            if (context != null && context.IsExcludedBackdropRenderer != null && context.IsExcludedBackdropRenderer(r))
                return false;

            string goName = r.gameObject.name;
            if (ContainsAnyToken(goName, ExcludedNameTokens)) return false;
            var parent = r.transform.parent;
            if (parent && ContainsAnyToken(parent.name, ExcludedParentTokens)) return false;

            sharedMatScratch.Clear();
            r.GetSharedMaterials(sharedMatScratch);
            if (sharedMatScratch.Count == 0) return false;

            bool hasValidMat = false;
            var shaderTokens = requireOpaqueMaterial ? ExcludedMeshShaderTokens : Excluded2DShaderTokens;
            for (int i = 0; i < sharedMatScratch.Count; i++)
            {
                var mat = sharedMatScratch[i];
                if (!mat) continue;
                hasValidMat = true;
                if (requireOpaqueMaterial)
                {
                    if (mat.renderQueue >= 2600) return false;
                    if (mat.HasProperty(SurfacePropId) && mat.GetFloat(SurfacePropId) >= 0.5f) return false;
                }
                var sh = mat.shader;
                if (sh && ContainsAnyToken(sh.name, shaderTokens)) return false;
            }
            return hasValidMat;
        }

        private static bool ContainsAnyToken(string text, string[] tokens)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (text.IndexOf(tokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static bool ContainsToken(string text, string token) =>
            !string.IsNullOrEmpty(text) && text.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;

        private bool TryFindBackdropHit(float x, float y, float actorZ, float maxDist, out float hitZ, out Vector3 hitNormal, out Quaternion rot, out Vector4 clipRect)
        {
            hitZ = float.PositiveInfinity;
            hitNormal = Vector3.back;
            rot = Quaternion.identity;
            clipRect = UnclippedRect;
            bool found = false;
            Renderer hit3DRenderer = null;

            // 1. Direct 3D Physics raycast against rooms that author 3D wall colliders (exact depth & angled normal).
            const float rayStartOffset = 0.08f;
            float rayMaxDist = maxDist - rayStartOffset;
            var rayStart = new Vector3(x, y, actorZ + rayStartOffset);
            if (rayMaxDist > 0.001f && Physics.Raycast(rayStart, Vector3.forward, out var hit3D, rayMaxDist, ~excludedWallLayerMask, QueryTriggerInteraction.Ignore))
            {
                if (hit3D.normal.z <= -0.35f)
                {
                    var mr = hit3D.collider ? hit3D.collider.GetComponent<MeshRenderer>() : null;
                    if (mr && IsSolidWallRenderer(mr, requireOpaqueMaterial: true))
                    {
                        hitZ = hit3D.point.z;
                        hitNormal = hit3D.normal.normalized;
                        rot = hitNormal.z < -0.9995f
                            ? Quaternion.identity
                            : Quaternion.LookRotation(-hitNormal, Vector3.up);
                        clipRect = ResolveMergedClipRect(x, y, hitZ, mr.bounds);
                        hit3DRenderer = mr;
                        found = true;
                    }
                }
            }

            // 2. Cached room backdrop surfaces (covers Col3D==0 rooms, modular 3D walls/pillars, 2D Tilemap walls & background sprites).
            // Never let a slanted 3D wall's own AABB override its exact Physics.Raycast hit (even after a nearer cached surface wins):
            // always skip s.SourceRenderer == hit3DRenderer, and require s.MaxZ <= hitZ - 0.08f when overriding the active 3D ray hit.
            bool found3DRay = found;
            float ray3DZ = found ? hitZ : float.PositiveInfinity;
            float bestWideZ = float.PositiveInfinity;
            Vector4 bestWideClip = UnclippedRect;
            bool foundWide = false;

            for (int i = 0; i < backdrops.Count; i++)
            {
                var s = backdrops[i];
                if (s.FrontZ <= actorZ + 0.08f || s.FrontZ > actorZ + maxDist) continue;
                if (x < s.MinX || x > s.MaxX || y < s.MinY || y > s.MaxY) continue;
                if (hit3DRenderer && (s.SourceRenderer == hit3DRenderer || s.MaxZ > ray3DZ - 0.08f || s.FrontZ >= ray3DZ - 0.12f)) continue;

                Vector4 candClip;
                if (s.Tilemap)
                {
                    if (!TryResolveTilemapWallClip(s.Tilemap, x, y, s.FrontZ, out candClip))
                        continue;
                }
                else
                {
                    candClip = new Vector4(s.MinX + 0.02f, s.MinY + 0.02f, s.MaxX - 0.02f, s.MaxY - 0.02f);
                }

                float candW = candClip.z - candClip.x;
                if (candW >= 1.60f && s.FrontZ < bestWideZ)
                {
                    bestWideZ = s.FrontZ;
                    bestWideClip = candClip;
                    foundWide = true;
                }

                if (s.FrontZ < hitZ)
                {
                    hitZ = s.FrontZ;
                    hitNormal = Vector3.back;
                    rot = Quaternion.identity;
                    clipRect = candClip;
                    found = true;
                    found3DRay = false;
                }
            }

            if (found && !found3DRay && foundWide && (clipRect.z - clipRect.x) < 1.35f && bestWideZ - hitZ <= 1.25f)
            {
                hitZ = bestWideZ;
                hitNormal = Vector3.back;
                rot = Quaternion.identity;
                clipRect = bestWideClip;
            }

            return found;
        }

        private Vector4 ResolveMergedClipRect(float x, float y, float z, Bounds fallbackBounds)
        {
            for (int i = 0; i < backdrops.Count; i++)
            {
                var s = backdrops[i];
                if (s.Tilemap) continue;
                if (z >= s.FrontZ - 0.35f && z <= s.MaxZ + 0.35f && x >= s.MinX && x <= s.MaxX && y >= s.MinY && y <= s.MaxY)
                    return new Vector4(s.MinX + 0.02f, s.MinY + 0.02f, s.MaxX - 0.02f, s.MaxY - 0.02f);
            }
            return new Vector4(fallbackBounds.min.x + 0.02f, fallbackBounds.min.y + 0.02f, fallbackBounds.max.x - 0.02f, fallbackBounds.max.y - 0.02f);
        }

        private static bool TryResolveTilemapWallClip(Tilemap tm, float x, float y, float z, out Vector4 clipRect)
        {
            clipRect = UnclippedRect;
            var cell = tm.WorldToCell(new Vector3(x, y, z));
            if (!tm.HasTile(cell))
            {
                bool foundNeighbor = false;
                for (int i = 0; i < NeighborOffsets.Length; i++)
                {
                    if (tm.HasTile(cell + NeighborOffsets[i]))
                    {
                        cell += NeighborOffsets[i];
                        foundNeighbor = true;
                        break;
                    }
                }
                if (!foundNeighbor) return false;
            }

            int minCx = cell.x, maxCx = cell.x, minCy = cell.y, maxCy = cell.y;
            for (int step = 1; step <= 3 && tm.HasTile(new Vector3Int(cell.x - step, cell.y, cell.z)); step++) minCx = cell.x - step;
            for (int step = 1; step <= 3 && tm.HasTile(new Vector3Int(cell.x + step, cell.y, cell.z)); step++) maxCx = cell.x + step;
            for (int step = 1; step <= 3 && RowHasAllTiles(tm, minCx, maxCx, cell.y - step, cell.z); step++) minCy = cell.y - step;
            for (int step = 1; step <= 3 && RowHasAllTiles(tm, minCx, maxCx, cell.y + step, cell.z); step++) maxCy = cell.y + step;

            Vector3 minW = tm.CellToWorld(new Vector3Int(minCx, minCy, cell.z));
            Vector3 maxW = tm.CellToWorld(new Vector3Int(maxCx + 1, maxCy + 1, cell.z));
            clipRect = new Vector4(
                Mathf.Min(minW.x, maxW.x) + 0.02f,
                Mathf.Min(minW.y, maxW.y) + 0.02f,
                Mathf.Max(minW.x, maxW.x) - 0.02f,
                Mathf.Max(minW.y, maxW.y) - 0.02f);
            return clipRect.z > clipRect.x + 0.1f && clipRect.w > clipRect.y + 0.1f;
        }

        private static bool RowHasAllTiles(Tilemap tm, int minCx, int maxCx, int cy, int cz)
        {
            for (int cx = minCx; cx <= maxCx; cx++)
                if (!tm.HasTile(new Vector3Int(cx, cy, cz))) return false;
            return true;
        }

        private void TrySpawnBackdropOrWallSplatter(Vector3 origin, Vector2 direction, Vector2 pixelSize, in BloodArtProfile profile, uint seed, bool isHit)
        {
            float h1 = ((seed * 747796405u + 2891336453u) >> 16) / 65535f;
            float h2 = ((seed * 277803737u + 1442695041u) >> 16) / 65535f;
            Vector2 dir = direction.sqrMagnitude > 0.001f ? direction.normalized : new Vector2(h1 < 0.5f ? -1f : 1f, 0.15f).normalized;

            float scaleMul = isHit ? 0.56f : 1.0f;
            float sideMaxDist = isHit ? 2.2f : 3.2f;
            float configuredBackdropMax = context != null && float.IsFinite(context.WallProbeMaxDistance)
                ? Mathf.Clamp(context.WallProbeMaxDistance, 2.0f, 30.0f)
                : 6.5f;
            float backdropMaxDist = isHit ? Mathf.Min(3.8f, configuredBackdropMax) : configuredBackdropMax;
            bool useFallbackProbes = !isHit && context != null && context.WallProbeFallbackOffsets;
            int maxDeathSplatters = !isHit && context != null ? Mathf.Clamp(context.DeathWallSplatterCount, 0, 3) : 1;
            if (!isHit && maxDeathSplatters == 0) return;

            Vector3 target = origin + new Vector3(
                dir.x * Mathf.Lerp(isHit ? 0.30f : 0.45f, isHit ? 0.85f : 1.35f, h1),
                Mathf.Lerp(isHit ? 0.06f : 0.15f, isHit ? 0.52f : 0.85f, h2),
                0f);
            bool placed = false;

            // 1. Check 2D vertical side-wall along spray direction.
            int hits = Physics2D.Raycast(origin, dir, terrainFilter, rayHits, sideMaxDist);
            for (int i = 0; i < hits; i++)
            {
                if (Mathf.Abs(rayHits[i].normal.x) < 0.7f) continue;
                var hit = rayHits[i];
                var colBounds = hit.collider ? hit.collider.bounds : default;
                Vector4 sideClip = hit.collider
                    ? new Vector4(-100000f, colBounds.min.y + 0.02f, 100000f, colBounds.max.y - 0.02f)
                    : UnclippedRect;
                Vector3 wallPos = new Vector3(hit.point.x + hit.normal.x * 0.02f, hit.point.y + 0.14f * scaleMul, origin.z + 0.06f);
                Quaternion rot = Quaternion.LookRotation(new Vector3(-hit.normal.x, 0f, -0.15f).normalized, Vector3.up);
                Vector2 size = new Vector2(profile.WallSplatterScale * 0.85f * scaleMul, profile.WallSplatterScale * 1.15f * scaleMul);
                AllocateWallSplatter(wallPos, rot, size, dir.x, pixelSize, profile, seed, sideClip, wallDepth: 0.15f, isHit);
                placed = true;
                break;
            }

            // 2. Probe room backdrop wall (3D opaque wall/pillar, 2D Tilemap wall, or background Sprite wall).
            if (TryProbeBackdropWithFallbacks(target.x, target.y, origin.x, origin.y, origin.z, dir.x, backdropMaxDist, useFallbackProbes,
                    out float probeX, out float probeY, out float wallZ, out Vector3 wallNormal, out Quaternion wallRot, out Vector4 clipRect))
            {
                float h3 = ((seed * 1103515245u + 12345u) >> 16) / 65535f;
                PlaceBackdropSplatter(probeX, probeY, origin.z, dir.x, wallZ, wallNormal, wallRot, clipRect,
                    backdropMaxDist, scaleMul, h1, h2, h3, pixelSize, profile, seed ^ 0x51A7u, isHit);
                placed = true;

                if (maxDeathSplatters >= 2)
                {
                    for (int extra = 1; extra < maxDeathSplatters; extra++)
                    {
                        uint subSeed = unchecked(seed ^ (0x9E3779B9u * (uint)extra));
                        float sh1 = ((subSeed * 747796405u + 2891336453u) >> 16) / 65535f;
                        float sh2 = ((subSeed * 277803737u + 1442695041u) >> 16) / 65535f;
                        float sh3 = ((subSeed * 1103515245u + 12345u) >> 16) / 65535f;
                        float sx = probeX + dir.x * Mathf.Lerp(0.85f, 1.65f, sh1) * extra;
                        float sy = probeY + Mathf.Lerp(-0.28f, 0.62f, sh2);
                        if (TryProbeBackdropWithFallbacks(sx, sy, origin.x, origin.y, origin.z, dir.x, backdropMaxDist, useFallbackProbes,
                                out float spX, out float spY, out float sWallZ, out Vector3 sNormal, out Quaternion sRot, out Vector4 sClip))
                        {
                            PlaceBackdropSplatter(spX, spY, origin.z, dir.x, sWallZ, sNormal, sRot, sClip,
                                backdropMaxDist, scaleMul * Mathf.Lerp(0.58f, 0.76f, sh3), sh1, sh2, sh3, pixelSize, profile, subSeed, isHit);
                        }
                    }
                }
            }

            if (placed) enabled = true;
        }

        private bool TryProbeBackdropWithFallbacks(
            float targetX, float targetY, float originX, float originY, float originZ, float dirX, float maxDist, bool allowFallbacks,
            out float hitX, out float hitY, out float wallZ, out Vector3 wallNormal, out Quaternion wallRot, out Vector4 clipRect)
        {
            hitX = targetX;
            hitY = targetY;
            if (TryFindBackdropHit(targetX, targetY, originZ, maxDist, out wallZ, out wallNormal, out wallRot, out clipRect))
                return true;
            if (!allowFallbacks) return false;

            float sgn = Mathf.Abs(dirX) > 0.05f ? Mathf.Sign(dirX) : 1f;
            for (int i = 0; i < 4; i++)
            {
                float cx, cy;
                switch (i)
                {
                    case 0: cx = targetX + sgn * 0.65f; cy = targetY + 0.35f; break;
                    case 1: cx = targetX - sgn * 0.55f; cy = targetY + 0.45f; break;
                    case 2: cx = targetX + sgn * 1.15f; cy = targetY - 0.25f; break;
                    default: cx = originX; cy = originY + 0.50f; break;
                }
                if (TryFindBackdropHit(cx, cy, originZ, maxDist, out wallZ, out wallNormal, out wallRot, out clipRect))
                {
                    hitX = cx;
                    hitY = cy;
                    return true;
                }
            }
            return false;
        }

        private void PlaceBackdropSplatter(
            float targetX, float targetY, float originZ, float dirX, float wallZ, Vector3 wallNormal, Quaternion wallRot, Vector4 clipRect,
            float backdropMaxDist, float scaleMul, float h1, float h2, float h3, Vector2 pixelSize, in BloodArtProfile profile, uint seed, bool isHit)
        {
            float posX = targetX + dirX * Mathf.Lerp(0.08f, isHit ? 0.30f : 0.52f, h3);
            float posY = targetY + Mathf.Lerp(-0.08f, isHit ? 0.25f : 0.44f, h2);
            if (hasLastWallStamp && Vector2.Distance(new Vector2(posX, posY), lastWallStampXY) < (isHit ? 0.48f : 0.72f))
            {
                posX += (h3 < 0.5f ? -1f : 1f) * Mathf.Lerp(0.38f, 0.72f, h1);
                posY += (h2 < 0.5f ? 0.26f : -0.16f);
            }

            float surfW = clipRect.z - clipRect.x;
            float surfH = clipRect.w - clipRect.y;
            float approxDepth = Mathf.Max(0f, wallZ - originZ);
            float farScaleMin = backdropMaxDist > 7.5f ? 0.76f : 0.88f;
            float depthScale = Mathf.Lerp(1.0f, farScaleMin, Mathf.Clamp01(approxDepth / Mathf.Max(6.5f, backdropMaxDist)));
            Vector2 size = new Vector2(
                profile.WallSplatterScale * Mathf.Lerp(0.88f, 1.42f, h1) * depthScale * scaleMul,
                profile.WallSplatterScale * Mathf.Lerp(1.02f, 1.56f, h3) * depthScale * scaleMul);
            if (surfW < size.x * 0.90f)
                size.x = Mathf.Clamp(size.x, 0.78f, Mathf.Max(0.78f, surfW * 1.15f));
            float marginX = Mathf.Min(size.x * 0.34f, surfW * 0.42f);
            float marginY = Mathf.Min(size.y * 0.30f, surfH * 0.42f);
            posX = Mathf.Clamp(posX, clipRect.x + marginX, clipRect.z - marginX);
            posY = Mathf.Clamp(posY, clipRect.y + marginY, clipRect.w - marginY);

            lastWallStampXY = new Vector2(posX, posY);
            hasLastWallStamp = true;

            // Project shifted XY back onto the slanted wall plane (dot(P - P0, N) = 0) and offset strictly along wallNormal.
            float planeZ = wallZ;
            if (wallNormal.z < -0.25f && Mathf.Abs(wallNormal.z) < 0.99999f)
                planeZ = wallZ - ((posX - targetX) * wallNormal.x + (posY - targetY) * wallNormal.y) / wallNormal.z;
            float wallDepth = Mathf.Max(0f, planeZ - originZ);
            Vector3 pos = new Vector3(posX, posY, planeZ) + wallNormal * 0.045f;
            AllocateWallSplatter(pos, wallRot, size, dirX, pixelSize, profile, seed, clipRect, wallDepth, isHit);
        }

        private void AllocateWallSplatter(Vector3 position, Quaternion rotation, Vector2 size, float dirX, Vector2 pixelSize, in BloodArtProfile profile, uint seed, Vector4 clipRect, float wallDepth, bool isHit)
        {
            int idx = NextSlot(wallSlots, ref wallCursor);
            ref var slot = ref wallSlots[idx];
            EnsureDecalSlotCreated(ref slot, "WallSplatter", idx);
            slot.Transform.SetPositionAndRotation(position, rotation);
            slot.Transform.localScale = new Vector3(size.x, size.y, 1f);
            slot.StyleId = profile.StyleId;
            slot.Age = 0.02f;
            slot.HoldDuration = isHit ? 6.5f : 12f;
            slot.FadeDuration = isHit ? 2.2f : 3.5f;
            slot.OxidationSeconds = profile.OxidationSeconds;
            slot.SpreadSeconds = isHit ? 0.12f : 0.18f;
            slot.DripDuration = isHit ? 0.70f : 2.6f;
            slot.Seed = 1f + (seed % 991u);
            slot.DirX = Mathf.Clamp(dirX, -1f, 1f);
            slot.PixelSize = new Vector2(Mathf.Max(0.03f, pixelSize.x), Mathf.Max(0.03f, pixelSize.y));
            slot.QuadSize = size;
            slot.ClipRect = clipRect;
            slot.WallDepth = Mathf.Max(0f, wallDepth);
            slot.Active = true;
            slot.Renderer.enabled = true;
            ApplyDecalBlock(in slot);
        }

        private void TrySpawnFloorAndLedge(Vector3 origin, Vector2 direction, Vector2 pixelSize, in BloodArtProfile profile, uint seed, bool isHit)
        {
            float maxDrop = isHit ? 2.4f : 4.5f;
            if (!TryFindFloor(origin + Vector3.up * 0.2f, maxDrop, out var floorHitPoint, out var floorHitNormal)) return;

            if (isHit)
            {
                int tx = Mathf.FloorToInt(floorHitPoint.x / 0.65f);
                int ty = Mathf.FloorToInt(floorHitPoint.y / 0.40f);
                long key = ((long)tx << 32) ^ (uint)ty;
                float now = Time.time;
                if (recentHitFloorTiles.TryGetValue(key, out float lastTime) && now - lastTime < 0.45f)
                    return;
                RecordCooldown(recentHitFloorTiles, key, now, 0.45f);
            }

            float h1 = ((seed * 1664525u + 1013904223u) >> 16) / 65535f;
            float h2 = ((seed * 22695477u + 1u) >> 16) / 65535f;
            float dirX = Mathf.Abs(direction.x) > 0.1f ? Mathf.Sign(direction.x) : (h1 < 0.5f ? -1f : 1f);

            float scaleMul = isHit ? 0.52f : 1.0f;
            float puddleZ = origin.z + (h2 - 0.5f) * (isHit ? 0.25f : 0.35f);
            Vector3 candidatePos = new Vector3(
                floorHitPoint.x + dirX * Mathf.Lerp(isHit ? 0.14f : 0.18f, isHit ? 0.46f : 0.65f, h1),
                floorHitPoint.y,
                puddleZ);
            Vector3 puddlePos;
            Vector3 floorNormal;
            if (TryFindFloor(candidatePos + Vector3.up * 0.25f, 1.2f, out var offsetPoint, out var offsetNormal))
            {
                puddlePos = new Vector3(offsetPoint.x, offsetPoint.y, puddleZ);
                floorNormal = offsetNormal;
            }
            else
            {
                puddlePos = new Vector3(floorHitPoint.x, floorHitPoint.y, puddleZ);
                floorNormal = floorHitNormal;
            }

            Vector2 size = new Vector2(
                profile.PuddleScale * Mathf.Lerp(0.95f, 1.40f, h1) * scaleMul,
                profile.PuddleScale * Mathf.Lerp(1.00f, 1.55f, h2) * scaleMul);
            AllocateSurfacePuddle(puddlePos, floorNormal, size, pixelSize, profile, seed, holdDuration: isHit ? 6.0f : 11f);

            if (isHit) return;

            float depthSpread = context != null && float.IsFinite(context.FloorDepthSpread) ? Mathf.Clamp(context.FloorDepthSpread, 0f, 2.5f) : 0f;
            if (depthSpread > 0.01f)
            {
                // Satellite pools in front of and behind the actor read the floor as a real 3D plane.
                for (int s = 0; s < 2; s++)
                {
                    uint ss = unchecked(seed ^ (0x2545F491u * (uint)(s + 1)));
                    float a = ((ss * 747796405u + 2891336453u) >> 16) / 65535f;
                    float b = ((ss * 277803737u + 1442695041u) >> 16) / 65535f;
                    float zOff = (s == 0 ? -1f : 1f) * depthSpread * Mathf.Lerp(0.55f, 1.0f, a);
                    float xOff = dirX * Mathf.Lerp(0.25f, 0.95f, b) * (s == 0 ? 1.0f : 0.6f);
                    var cand = new Vector3(floorHitPoint.x + xOff, floorHitPoint.y, origin.z + zOff);
                    if (TryFindFloor(cand + Vector3.up * 0.25f, 1.2f, out var satPoint, out var satNormal))
                        AllocateSurfacePuddle(new Vector3(satPoint.x, satPoint.y, cand.z), satNormal, size * Mathf.Lerp(0.42f, 0.66f, b),
                            pixelSize, profile, ss, holdDuration: 9f);
                }
            }

            for (int sideIdx = 0; sideIdx < 2; sideIdx++)
            {
                float side = sideIdx == 0 ? dirX : -dirX;
                for (float probeDist = 0.35f; probeDist <= 1.25f; probeDist += 0.30f)
                {
                    Vector3 checkTop = new Vector3(floorHitPoint.x + side * probeDist, floorHitPoint.y + 0.12f, origin.z);
                    if (!TryFindFloor(checkTop, 0.38f, out _, out _))
                    {
                        Vector3 lip = new Vector3(floorHitPoint.x + side * (probeDist - 0.14f), floorHitPoint.y - 0.02f, origin.z - 0.04f);
                        EmitFallingDrip(lip, 0.28f, pixelSize.x, profile.StyleId, seed ^ 0x7E57u);
                        return;
                    }
                }
            }
        }

        private void TrySpawnCeilingSplatter(Vector3 origin, Vector2 direction, Vector2 pixelSize, in BloodArtProfile profile, uint seed, bool isHit)
        {
            float maxDist = isHit ? 2.0f : 2.8f;
            float dirX = Mathf.Abs(direction.x) > 0.1f ? Mathf.Sign(direction.x) : 0f;
            Vector2 probeDir = new Vector2(dirX * 0.40f, 1f).normalized;
            int count = Physics2D.Raycast(origin + Vector3.up * 0.15f, probeDir, terrainFilter, rayHits, maxDist);
            for (int i = 0; i < count; i++)
            {
                if (rayHits[i].normal.y > -0.55f) continue;
                var hit = rayHits[i];
                float h1 = ((seed * 2246822519u + 3266489917u) >> 16) / 65535f;
                float scaleMul = isHit ? 0.48f : 0.78f;
                Vector3 ceilPos = new Vector3(hit.point.x, hit.point.y, origin.z + (h1 - 0.5f) * 0.20f);
                Vector2 size = new Vector2(profile.PuddleScale * scaleMul * Mathf.Lerp(0.85f, 1.20f, h1), profile.PuddleScale * scaleMul * 0.90f);
                AllocateSurfacePuddle(ceilPos, hit.normal, size, pixelSize, profile, seed ^ 0xCE17u, holdDuration: isHit ? 5.5f : 10f);
                if (!isHit)
                    EmitFallingDrip(ceilPos + Vector3.down * 0.04f, 0.34f, pixelSize.x, profile.StyleId, seed ^ 0xD819u);
                return;
            }
        }

        private void TrySpawnCrowdPuddle(Vector3 floorPoint, Vector3 floorNormal, Vector2 pixelSize, in BloodArtProfile profile, uint seed)
        {
            int tx = Mathf.FloorToInt(floorPoint.x / 0.85f);
            int ty = Mathf.FloorToInt(floorPoint.y / 0.40f);
            long key = ((long)tx << 32) ^ (uint)ty;
            float now = Time.time;
            if (recentCrowdTiles.TryGetValue(key, out float lastTime) && now - lastTime < 0.95f)
                return;
            RecordCooldown(recentCrowdTiles, key, now, 0.95f);

            float h1 = ((seed * 747796405u + 2891336453u) >> 16) / 65535f;
            float h2 = ((seed * 277803737u + 1442695041u) >> 16) / 65535f;
            float zOff = Mathf.Lerp(-0.60f, 0.60f, h2);
            float candX = floorPoint.x + (h1 - 0.5f) * 0.25f;
            float candZ = floorPoint.z + zOff;
            Vector3 pos;
            Vector3 normal;
            if (TryFindFloor(new Vector3(candX, floorPoint.y + 0.25f, candZ), 0.9f, out var offsetPoint, out var offsetNormal))
            {
                pos = new Vector3(offsetPoint.x, offsetPoint.y, candZ);
                normal = offsetNormal;
            }
            else
            {
                pos = floorPoint;
                normal = floorNormal;
            }
            Vector2 size = new Vector2(profile.PuddleScale * Mathf.Lerp(1.15f, 1.78f, h1), profile.PuddleScale * Mathf.Lerp(1.18f, 1.88f, h2));
            AllocateSurfacePuddle(pos, normal, size, pixelSize, profile, seed, holdDuration: 12f);
            enabled = true;
        }

        private void AllocateSurfacePuddle(Vector3 surfacePoint, Vector3 surfaceNormal, Vector2 size, Vector2 pixelSize, in BloodArtProfile profile, uint seed, float holdDuration)
        {
            int idx = NextSlot(floorSlots, ref floorCursor);
            ref var slot = ref floorSlots[idx];
            EnsureDecalSlotCreated(ref slot, "FloorPuddle", idx);
            float lift = 0.016f + (idx % 7) * 0.0014f;
            Vector3 n = surfaceNormal.sqrMagnitude > 0.01f ? surfaceNormal.normalized : Vector3.up;
            Quaternion flatOnSurface = Quaternion.FromToRotation(Vector3.up, n) * Quaternion.Euler(90f, 0f, 0f);
            slot.Transform.SetPositionAndRotation(surfacePoint + n * lift, flatOnSurface);
            slot.Transform.localScale = new Vector3(size.x, size.y, 1f);
            slot.StyleId = profile.StyleId;
            slot.Age = 0.02f;
            slot.HoldDuration = holdDuration;
            slot.FadeDuration = 2.8f;
            slot.OxidationSeconds = profile.OxidationSeconds;
            slot.SpreadSeconds = 0.34f;
            slot.DripDuration = 0f;
            slot.Seed = 1f + (seed % 997u);
            slot.DirX = 0f;
            slot.PixelSize = new Vector2(Mathf.Max(0.03f, pixelSize.x), Mathf.Max(0.03f, pixelSize.y));
            slot.QuadSize = size;
            slot.ClipRect = UnclippedRect;
            slot.Active = true;
            slot.Renderer.enabled = true;
            ApplyDecalBlock(in slot);
            enabled = true;
        }

        private void EmitFootprint(Vector3 footWorldPos, float facingDirX, Vector2 pixelSize, in BloodArtProfile profile, float opacityScale, uint seed)
        {
            if (!TryFindFloor(footWorldPos + Vector3.up * 0.25f, 0.55f, out var hitPoint, out var hitNormal)) return;
            int idx = NextSlot(footprintSlots, ref footCursor);
            ref var slot = ref footprintSlots[idx];
            EnsureDecalSlotCreated(ref slot, "Footprint", idx);
            float yLift = 0.018f + (idx % 5) * 0.0012f;
            Vector3 n = hitNormal.sqrMagnitude > 0.01f ? hitNormal.normalized : Vector3.up;
            Quaternion flat = Quaternion.FromToRotation(Vector3.up, n) * Quaternion.Euler(90f, 0f, 0f);
            Vector2 size = new Vector2(Mathf.Max(0.38f, pixelSize.x * 6.0f), Mathf.Max(0.32f, pixelSize.y * 5.0f));
            slot.Transform.SetPositionAndRotation(new Vector3(hitPoint.x, hitPoint.y, hitPoint.z) + n * yLift, flat);
            slot.Transform.localScale = new Vector3(size.x, size.y, 1f);
            slot.StyleId = profile.StyleId;
            slot.Age = 0f;
            slot.HoldDuration = Mathf.Lerp(2.4f, 4.8f, Mathf.Clamp01(opacityScale));
            slot.FadeDuration = 1.6f;
            slot.OxidationSeconds = profile.OxidationSeconds * 0.7f;
            slot.SpreadSeconds = 0.01f;
            slot.DripDuration = 0f;
            slot.Seed = 1f + (seed % 983u);
            slot.DirX = Mathf.Abs(facingDirX) > 0.05f ? Mathf.Sign(facingDirX) : 1f;
            slot.PixelSize = new Vector2(Mathf.Max(0.03f, pixelSize.x), Mathf.Max(0.03f, pixelSize.y));
            slot.QuadSize = size;
            slot.ClipRect = UnclippedRect;
            slot.Active = true;
            slot.Renderer.enabled = true;
            ApplyDecalBlock(in slot);
            enabled = true;
        }

        private void EmitFallingDrip(Vector3 origin, float hangSeconds, float pixelSize, int styleId, uint seed)
        {
            int idx = -1;
            for (int i = 0; i < MaxFallingDrips; i++)
                if (!dripSlots[i].Active) { idx = i; break; }
            if (idx < 0)
            {
                idx = dripCursor;
                dripCursor = (dripCursor + 1) % MaxFallingDrips;
            }
            ref var drip = ref dripSlots[idx];
            EnsureDripSlotCreated(ref drip, idx);
            drip.Position = origin;
            drip.VelocityY = 0f;
            drip.HangTimer = hangSeconds;
            drip.Age = 0f;
            drip.PixelSize = Mathf.Max(0.045f, pixelSize);
            drip.StyleId = styleId;
            drip.Seed = seed;
            drip.Active = true;
            drip.Transform.position = origin;
            drip.Transform.rotation = Quaternion.identity;
            drip.Transform.localScale = new Vector3(drip.PixelSize * 1.85f, drip.PixelSize * 2.55f, 1f);
            drip.Renderer.enabled = true;
            UpdateDripBlock(in drip);
            enabled = true;
        }

        private void LateUpdate()
        {
            float dt = context != null && context.DeltaTime != null ? context.DeltaTime() : Time.deltaTime;
            Advance(dt);
        }

        public void Advance(float dt)
        {
            if (!float.IsFinite(dt) || dt < 0f) dt = 0f;
            dt = Mathf.Min(dt, 0.05f);
            // Advance drips FIRST so a final falling drip landing into floorSlots is immediately counted
            // in alive and never causes the component to sleep with a freshly spawned frozen micro-puddle.
            int alive = 0;
            alive += AdvanceDrips(dt);
            alive += AdvanceDecals(floorSlots, dt);
            alive += AdvanceDecals(wallSlots, dt);
            alive += AdvanceDecals(footprintSlots, dt);

            if (alive == 0) enabled = false;
        }

        private int AdvanceDecals(DecalSlot[] arr, float dt)
        {
            int alive = 0;
            int frame = Time.frameCount;
            for (int i = 0; i < arr.Length; i++)
            {
                ref var slot = ref arr[i];
                if (!slot.Active) continue;
                slot.Age += dt;
                float total = slot.HoldDuration + slot.FadeDuration;
                if (slot.Age >= total)
                {
                    slot.Active = false;
                    if (slot.Renderer) slot.Renderer.enabled = false;
                    continue;
                }
                bool inSpread = slot.Age <= slot.SpreadSeconds + 0.06f;
                bool inFade = slot.Age > slot.HoldDuration;
                bool inOxidation = slot.OxidationSeconds > 0.01f && slot.Age <= 0.45f + slot.OxidationSeconds;
                bool inDrip = slot.DripDuration > 0.01f && slot.Age <= 0.22f + slot.DripDuration;
                if (inSpread || (inFade && ((frame + i) & 1) == 0) || ((inOxidation || inDrip) && ((frame + i) & 3) == 0))
                    ApplyDecalBlock(in slot);
                alive++;
            }
            return alive;
        }

        private int AdvanceDrips(float dt)
        {
            int alive = 0;
            for (int i = 0; i < MaxFallingDrips; i++)
            {
                ref var drip = ref dripSlots[i];
                if (!drip.Active) continue;
                drip.Age += dt;
                if (drip.Age > 2.4f)
                {
                    drip.Active = false;
                    if (drip.Renderer) drip.Renderer.enabled = false;
                    continue;
                }
                if (drip.HangTimer > 0f)
                {
                    drip.HangTimer -= dt;
                    float swell = Mathf.Clamp01(1f - drip.HangTimer / 0.28f);
                    drip.Transform.position = drip.Position + Vector3.down * (swell * drip.PixelSize * 0.9f);
                    drip.Transform.localScale = new Vector3(drip.PixelSize * (1.6f + swell * 0.5f), drip.PixelSize * (2.1f + swell * 1.1f), 1f);
                }
                else
                {
                    drip.VelocityY -= 16f * dt;
                    float stepY = -drip.VelocityY * dt;
                    if (stepY > 0.001f && TryFindFloor(drip.Position, stepY + drip.PixelSize, out var hitPoint, out var hitNormal))
                    {
                        var profile = BloodArtProfile.For((BloodArtDirection)drip.StyleId);
                        Vector2 microSize = new Vector2(Mathf.Max(0.24f, drip.PixelSize * 4.2f), Mathf.Max(0.24f, drip.PixelSize * 4.2f));
                        AllocateSurfacePuddle(new Vector3(hitPoint.x, hitPoint.y, drip.Position.z), hitNormal, microSize, Vector2.one * drip.PixelSize, profile, drip.Seed, holdDuration: 4.5f);
                        drip.Active = false;
                        if (drip.Renderer) drip.Renderer.enabled = false;
                        continue;
                    }
                    drip.Position.y -= stepY;
                    drip.Transform.position = drip.Position;
                    float stretch = Mathf.Clamp(2.3f + Mathf.Abs(drip.VelocityY) * 0.22f, 2.3f, 4.2f);
                    drip.Transform.localScale = new Vector3(drip.PixelSize * 1.65f, drip.PixelSize * stretch, 1f);
                }
                UpdateDripBlock(in drip);
                alive++;
            }
            return alive;
        }

        private void RecordCooldown(Dictionary<long, float> map, long key, float now, float cooldown)
        {
            if (map.Count >= 64)
            {
                expiredCooldownScratch.Clear();
                foreach (var kv in map)
                    if (now - kv.Value >= cooldown) expiredCooldownScratch.Add(kv.Key);
                for (int i = 0; i < expiredCooldownScratch.Count; i++)
                    map.Remove(expiredCooldownScratch[i]);
                if (map.Count >= 128) map.Clear();
            }
            map[key] = now;
        }

        private float ResolvePaletteOverride() => context != null ? (context.UseInkPalette ? 1f : -1f) : 0f;

        private void ApplyDecalBlock(in DecalSlot slot)
        {
            float spread = slot.SpreadSeconds > 0.001f
                ? Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(slot.Age / slot.SpreadSeconds))
                : 1f;
            float oxidation = slot.OxidationSeconds > 0.01f
                ? Mathf.Clamp01((slot.Age - 0.35f) / slot.OxidationSeconds)
                : 0f;
            float fade = slot.Age <= slot.HoldDuration
                ? 1f
                : 1f - Mathf.Clamp01((slot.Age - slot.HoldDuration) / Mathf.Max(0.01f, slot.FadeDuration));
            float dripProgress = slot.DripDuration > 0.01f
                ? Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((slot.Age - 0.14f) / slot.DripDuration))
                : 0f;

            block.Clear();
            block.SetVector(PixelWorldSizeId, new Vector4(slot.PixelSize.x, slot.PixelSize.y, 0f, 0f));
            block.SetVector(DecalParamsId, new Vector4(slot.Kind, slot.Seed, slot.StyleId, spread));
            block.SetVector(DecalTimingId, new Vector4(oxidation, fade, dripProgress, slot.DirX));
            block.SetVector(QuadSizeId, new Vector4(slot.QuadSize.x, slot.QuadSize.y, 0f, 0f));
            block.SetVector(WallClipRectId, slot.ClipRect);
            float fadeEnd = context != null && float.IsFinite(context.WallDepthFadeEnd)
                ? Mathf.Clamp(context.WallDepthFadeEnd, 2.5f, 30.0f)
                : 5.6f;
            float depthT = slot.Kind == 1 ? Mathf.Clamp01(slot.WallDepth / Mathf.Max(5.5f, fadeEnd)) : 0f;
            block.SetVector(WallDepthParamsId, new Vector4(slot.WallDepth, depthT, ResolvePaletteOverride(), fadeEnd));
            slot.Renderer.SetPropertyBlock(block);
        }

        private void UpdateDripBlock(in FallingDrip drip)
        {
            var scale = drip.Transform.localScale;
            block.Clear();
            block.SetVector(PixelWorldSizeId, new Vector4(drip.PixelSize * 0.65f, drip.PixelSize * 0.65f, 0f, 0f));
            block.SetVector(DecalParamsId, new Vector4(3f, 1f + (drip.Seed % 971u), drip.StyleId, 1f));
            block.SetVector(DecalTimingId, new Vector4(0f, 1f, 0f, 0f));
            block.SetVector(QuadSizeId, new Vector4(scale.x, scale.y, 0f, 0f));
            block.SetVector(WallClipRectId, UnclippedRect);
            block.SetVector(WallDepthParamsId, new Vector4(0f, 0f, ResolvePaletteOverride(), 0f));
            drip.Renderer.SetPropertyBlock(block);
        }

        private bool TryFindFloor(Vector3 origin, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal)
        {
            hitPoint = default;
            hitNormal = Vector3.up;
            int count = Physics2D.Raycast(origin, Vector2.down, terrainFilter, rayHits, maxDistance);
            for (int i = 0; i < count; i++)
            {
                if (rayHits[i].normal.y <= 0.55f) continue;
                hitPoint = new Vector3(rayHits[i].point.x, rayHits[i].point.y, origin.z);
                hitNormal = new Vector3(rayHits[i].normal.x, rayHits[i].normal.y, 0f).normalized;
                return true;
            }
            int mask3D = context != null ? context.TerrainMask : ~0;
            if (mask3D != 0 && Physics.Raycast(origin, Vector3.down, out var hit3D, maxDistance, mask3D, QueryTriggerInteraction.Ignore) && hit3D.normal.y > 0.55f)
            {
                hitPoint = hit3D.point;
                hitNormal = hit3D.normal.sqrMagnitude > 0.001f ? hit3D.normal.normalized : Vector3.up;
                return true;
            }
            return false;
        }

        private static int NextSlot(DecalSlot[] arr, ref int cursor)
        {
            for (int i = 0; i < arr.Length; i++)
                if (!arr[i].Active) return i;
            int idx = cursor;
            cursor = (cursor + 1) % arr.Length;
            return idx;
        }

        private static Mesh BuildCenteredQuad()
        {
            var mesh = new Mesh { name = "ZeroEngineBloodDecalQuad", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3( 0.5f, -0.5f, 0f),
                new Vector3( 0.5f,  0.5f, 0f),
                new Vector3(-0.5f,  0.5f, 0f),
            };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f),
            };
            mesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            mesh.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateBounds();
            return mesh;
        }

        private void OnDisable()
        {
            // Clear active decals when a pooled room deactivates without emitting a room-exit event so old splatters never reappear.
            if (!disposing) DeactivateAllSlots();
        }

        private void DisposeResources()
        {
            if (decalMaterial) BloodVisualResources.DestroyOwned(decalMaterial);
            if (centeredQuad) BloodVisualResources.DestroyOwned(centeredQuad);
            decalMaterial = null;
            centeredQuad = null;
        }

        private void OnDestroy()
        {
            disposing = true;
            if (context != null && context.WorldSplatters == this) context.WorldSplatters = null;
            DisposeResources();
        }
    }
}
