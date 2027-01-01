using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace ZeroEngine.Render
{
    public enum BloodDeckProbeOutcome : byte { No3DGeometry = 0, RejectedBy3DBounds = 1, Supported3D = 2 }

    /// <summary>
    /// Unified single-pass real-geometry room probe for both 3D walkable floor decks (zero overhang)
    /// and vertical wall receivers (zero mid-air floating splatters). Shared across BloodFluidTracks and BloodWorldSplatterPool.
    /// </summary>
    public sealed class BloodGeometryProbe
    {
        public const float SafetyMargin = PixelBloodInk.Unit * 2f; // 2U = 0.125m
        public const float MaxVerticalNormalY = 0.40f, MaxFrontFacingNormalZ = -0.60f, MinAxisAlignment = 0.995f;
        public const float MaxAabbRotationError = PixelBloodInk.Unit, StrictCoplanarMergeZ = 0.08f;
        public const float PointVerifyDepthTolerance = 0.12f, PointVerifyNormalDot = 0.85f;
        private const float MaxFloorDy = 0.22f, TallDeckMaxAboveFloor = 1.60f, MinFloorNY = 0.65f, MergeGap = 0.04f, CoarseStep = PixelBloodInk.Unit * 2f;
        private const float FallbackFloorMinZOffset = 4.80f, FallbackFloorMaxZOffset = 2.80f;
        private const float ThinWallMaxZ = 1.25f, ThinWallMinRatio = 1.80f, MinSideZ = 0.35f;

        public delegate bool FloorSpanProbe(float x, float floorY, float refZ, out float safeMinZ, out float safeMaxZ);
        public delegate bool FloorPointProbe(float worldX, float floorY, float worldZ);

        private static readonly int SurfacePropId = Shader.PropertyToID("_Surface");
        private static readonly Vector4 UnclippedRect = new(-100000f, -100000f, 100000f, 100000f);
        private static readonly Vector3Int[] TileNeighbors = { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0) };
        private static readonly string[] ExcludedWallTokens =
        {
            "meshbaker", "baker", "combined", "merged", "batch", "rubble", "debris", "pile", "junk", "scrap", "mound", "hill", "slope",
            "dirt", "sand", "snow", "rock", "boulder", "cliff", "mountain", "cave", "ruin", "terrain", "ground", "floor", "road", "bridge",
            "stair", "path", "platform", "ramp", "terrace", "groundcover", "ground_cover", "land", "cylinder", "sphere", "capsule", "cone",
            "dome", "arch", "vault", "pillar", "column", "angle", "crane", "fabric", "faabric", "cloth", "tarp", "awning", "banner", "flag",
            "curtain", "hanging", "lantern", "glass", "window", "door", "gate", "sky", "cloud", "fog", "mist", "light", "lamp", "glow", "vfx",
            "fx", "particle", "rain", "water", "puddle", "wire", "cable", "chain", "rope", "fence", "railing", "rail", "grass", "bush", "vine",
            "ivy", "moss", "weed", "flower", "plant", "foliage", "leaf", "leaves", "tree", "branch", "trash", "blood", "aircon", "air_con",
            "ac_unit", "acunit", "pipe", "duct", "vent", "grate", "trim", "frame", "molding", "prop", "box", "crate", "wood", "plank", "board",
            "sign", "scaffold", "pole", "shelf", "table", "chair", "bench", "barrel", "drum", "bottle", "statue", "candle", "torch", "rack",
            "button", "hint", "prompt", "billboard", "ceiling", "roof"
        };
        private static readonly string[] ExplicitWallTokens = { "wall", "墙", "house", "房屋", "bld", "building", "facade", "tower", "fort", "castle", "brick", "concrete" };
        private static readonly string[] ExcludedMeshShaders = { "sky", "glass", "water", "particle", "additive", "transparent", "decal", "fullscreen", "ui/", "trail", "glow" };
        private static readonly string[] Excluded2DShaders = { "sky", "glass", "water", "particle", "additive", "decal", "fullscreen", "ui/", "glow" };

        private static readonly string[] ExcludedTallDeckTokens =
        {
            "wall", "墙", "pillar", "column", "statue", "rubble", "debris", "pile", "mound", "fence", "glass", "window",
            "door", "gate", "sign", "lamp", "light", "lantern", "tree", "bush", "grass", "vine", "ivy", "prop", "crate",
            "box", "barrel", "drum", "banner", "flag", "curtain", "cloth", "tarp", "pipe", "wire", "cable", "chain",
            "sharedenv", "chunk", "combined", "merged", "baker", "batch", "-mesh_"
        };
        private static readonly string[] CombinedContainerTokens = { "__combinedstaticenv", "combinedmesh", "meshbaker" };
        private static readonly string[] CombinedChunkTokens = { "chunk_", "combinedmesh", "meshbaker" };
        private static readonly string[] NonWalkableFloorTokens = { "grass", "草", "leaf", "叶", "bush", "vine", "tree", "树", "sky", "fog", "cloud" };
        private const float MaxColliderlessDeckSizeZ = 14.0f, MaxColliderlessDeckSizeX = 60.0f;

        private struct DeckCandidate { public Renderer Renderer; public Collider Col3D; public Bounds CachedBounds; public bool AllowTallSpan; public bool ExcludedLowerDeckName; public bool VirtualBatched; }
        private struct FrameDeck
        {
            public Collider Col3D; public Bounds Bounds;
            public float MinX, MaxX, MinY, MaxY, MinZ, MaxZ, SizeX, SizeZ;
            public bool Live, HasCol3D, ColActive, AllowTallSpan, ValidLower;
        }
        private struct Ground2DCacheEntry { public float X, FloorY; public int Mask, Gen; public bool Hit; }
        public readonly struct QueryScope : IDisposable
        {
            private readonly BloodGeometryProbe owner;
            internal QueryScope(BloodGeometryProbe owner) => this.owner = owner;
            public void Dispose() => owner?.EndQueryScope();
        }
        public struct WallSurface
        {
            public float MinX, MaxX, MinY, MaxY, FrontZ, MaxZ;
            public Tilemap Tilemap; public Renderer Source;
            public Vector3 BoundsCenter, BoundsSize; public Quaternion Rotation;
            public bool VirtualBatched;
        }

        private readonly List<DeckCandidate> decks = new(64);
        private readonly List<FrameDeck> frameDecks = new(64);
        private readonly List<FrameDeck> lowerDecks = new(64);
        private readonly List<FrameDeck> floorDecks = new(16);
        private readonly List<FrameDeck> lowerStepDecks = new(32);
        private readonly List<FrameDeck> occluderDecks = new(32);
        private readonly List<WallSurface> walls = new(64);
        private readonly List<WallSurface> liveWalls = new(64);
        private readonly List<Bounds> combinedChunkBounds = new(32);
        private readonly List<(float MinZ, float MaxZ)> intervals = new(16);
        private readonly List<Material> matScratch = new(4);
        private readonly List<MeshRenderer> meshScratch = new(64);
        private readonly List<bool> combinedFlagsScratch = new(64);
        private readonly List<TilemapRenderer> tilemapScratch = new(8);
        private readonly List<SpriteRenderer> spriteScratch = new(32);
        private readonly Dictionary<Transform, byte> scanTransformFlags = new(64);
        private readonly Dictionary<Material, byte> scanMatFlags = new(32);
        private readonly Ground2DCacheEntry[] ground2DCache = new Ground2DCacheEntry[512];
        private readonly RaycastHit[] hits3D = new RaycastHit[8];
        private readonly RaycastHit2D[] hits2D = new RaycastHit2D[6];
        private readonly StringBuilder ancScratch = new(64);
        private Transform cachedRoot; private int cachedFrame = -1, cachedExclMask, queryScopeDepth, ground2DGen = 1;
        private float floorCacheY, floorCacheRefZ, lowerStepCacheUpperY, occluderCacheUpperY;
        private bool scanned, scanning, snapshotValid, floorCacheValid, lowerStepCacheValid, occluderCacheValid;

        public int CachedWallSurfaceCount => walls.Count;
        public int CachedFloorDeckCount => decks.Count;

        public void Invalidate() { decks.Clear(); walls.Clear(); combinedChunkBounds.Clear(); intervals.Clear(); ClearFrameSnapshot(); cachedRoot = null; cachedFrame = -1; scanned = false; }

        public void BindRoot(Transform root, int exclMask = 0, Func<Renderer, bool> isExcl = null)
        {
            Invalidate(); cachedRoot = root; cachedFrame = Time.frameCount; cachedExclMask = exclMask; scanned = true;
            if (root) ScanRoom(root, exclMask, isExcl);
            if (queryScopeDepth > 0) RebuildFrameSnapshot();
        }

        public void EnsureBound(Transform root, int exclMask = 0, Func<Renderer, bool> isExcl = null) =>
            EnsureCache(root, exclMask, isExcl);

        public QueryScope BeginQueryScope(Transform root, int exclMask = 0, Func<Renderer, bool> isExcl = null)
        {
            EnsureCache(root, exclMask, isExcl);
            if (queryScopeDepth == 0) RebuildFrameSnapshot();
            queryScopeDepth++;
            return new QueryScope(this);
        }

        private void EndQueryScope()
        {
            if (queryScopeDepth <= 0) return;
            if (--queryScopeDepth == 0) ClearFrameSnapshot();
        }

        private void ClearFrameSnapshot()
        {
            frameDecks.Clear(); lowerDecks.Clear(); floorDecks.Clear(); lowerStepDecks.Clear(); occluderDecks.Clear(); liveWalls.Clear();
            snapshotValid = floorCacheValid = lowerStepCacheValid = occluderCacheValid = false;
            if (++ground2DGen == int.MaxValue) { ground2DGen = 1; Array.Clear(ground2DCache, 0, ground2DCache.Length); }
        }

        private void RebuildFrameSnapshot()
        {
            ClearFrameSnapshot();
            for (int i = 0; i < decks.Count; i++)
            {
                var fd = SampleDeck(i);
                frameDecks.Add(fd);
                if (fd.Live && fd.ValidLower) lowerDecks.Add(fd);
            }
            for (int i = 0; i < walls.Count; i++)
            {
                var s = walls[i];
                if (IsLive(in s)) liveWalls.Add(s);
            }
            snapshotValid = true;
        }

        private void EnsureCache(Transform root, int exclMask, Func<Renderer, bool> isExcl)
        {
            if (!scanned || cachedRoot != root || cachedExclMask != exclMask || (decks.Count == 0 && walls.Count == 0 && cachedFrame != Time.frameCount))
                BindRoot(root, exclMask, isExcl);
            else if (queryScopeDepth > 0 && !snapshotValid)
                RebuildFrameSnapshot();
        }

        private void ScanRoom(Transform root, int exclMask, Func<Renderer, bool> isExcl)
        {
            scanTransformFlags.Clear();
            scanMatFlags.Clear();
            scanning = true;
            try
            {
                ScanMeshRenderers(root, exclMask, isExcl);
                tilemapScratch.Clear();
                root.GetComponentsInChildren(false, tilemapScratch);
                for (int i = 0; i < tilemapScratch.Count; i++)
                {
                    var tr = tilemapScratch[i];
                    if (!IsValidRenderer(tr, exclMask, isExcl, false) || !tr.TryGetComponent<Tilemap>(out var tm)) continue;
                    float z = tr.transform.position.z; if (z < -0.05f) continue;
                    if (z < 0.08f && (tr.GetComponent<Collider2D>() != null || (tr.sortingOrder > -2 && !Has(tr.name, "back") && !Has(tr.name, "wall")))) continue;
                    var b = tr.bounds; if (b.size.x < 0.8f || b.size.y < 0.8f) continue;
                    float fz = Mathf.Max(z, b.min.z);
                    walls.Add(new WallSurface { MinX = b.min.x, MaxX = b.max.x, MinY = b.min.y, MaxY = b.max.y, FrontZ = fz, MaxZ = Mathf.Max(fz, b.max.z), Tilemap = tm, Source = tr, BoundsCenter = b.center, BoundsSize = b.size, Rotation = tr.transform.rotation });
                }
                tilemapScratch.Clear();
                spriteScratch.Clear();
                root.GetComponentsInChildren(false, spriteScratch);
                for (int i = 0; i < spriteScratch.Count; i++)
                {
                    var sr = spriteScratch[i];
                    if (!sr || !sr.sprite || !IsValidRenderer(sr, exclMask, isExcl, false)) continue;
                    if (IsExcludedWallName(sr.gameObject.name) || IsExcludedWallName(BuildAncestors(sr.transform, root))) continue;
                    var b = sr.bounds; if (b.min.z <= 0.12f || b.size.x < 1.50f || b.size.y < 1.50f || (b.size.x > 100f && b.size.y > 50f)) continue;
                    walls.Add(new WallSurface { MinX = b.min.x, MaxX = b.max.x, MinY = b.min.y, MaxY = b.max.y, FrontZ = b.min.z, MaxZ = b.max.z, Source = sr, BoundsCenter = b.center, BoundsSize = b.size, Rotation = sr.transform.rotation });
                }
                spriteScratch.Clear();
            }
            finally
            {
                scanning = false;
                scanTransformFlags.Clear();
                scanMatFlags.Clear();
                combinedFlagsScratch.Clear();
            }
        }

        private void ScanMeshRenderers(Transform root, int exclMask, Func<Renderer, bool> isExcl)
        {
            meshScratch.Clear();
            root.GetComponentsInChildren(false, meshScratch);
            combinedChunkBounds.Clear();
            combinedFlagsScratch.Clear();
            for (int i = 0; i < meshScratch.Count; i++)
            {
                bool isChunk = IsCombinedStaticChunk(meshScratch[i], root);
                combinedFlagsScratch.Add(isChunk);
                if (isChunk) combinedChunkBounds.Add(meshScratch[i].bounds);
            }
            for (int i = 0; i < meshScratch.Count; i++)
                TryRegisterMeshRenderer(meshScratch[i], root, exclMask, isExcl, combinedFlagsScratch[i]);
            meshScratch.Clear();
            combinedFlagsScratch.Clear();
        }

        private bool IsCombinedStaticChunk(MeshRenderer mr, Transform root)
        {
            if (!mr || !mr.enabled || !mr.gameObject.activeInHierarchy) return false;
            return HasAny(mr.gameObject.name, CombinedChunkTokens) || HasAny(BuildAncestors(mr.transform, root), CombinedContainerTokens);
        }

        private bool OverlapsAnyCombinedChunk(Bounds b)
        {
            for (int i = 0; i < combinedChunkBounds.Count; i++)
                if (combinedChunkBounds[i].Intersects(b)) return true;
            return false;
        }

        private static Bounds ComputeWorldBounds(MeshRenderer mr, Mesh mesh)
        {
            if (mr.enabled) return mr.bounds;
            var lb = mesh.bounds;
            var m = mr.transform.localToWorldMatrix;
            Vector3 center = m.MultiplyPoint3x4(lb.center);
            Vector3 ext = lb.extents;
            Vector3 ax = new(
                Mathf.Abs(m.m00) * ext.x + Mathf.Abs(m.m01) * ext.y + Mathf.Abs(m.m02) * ext.z,
                Mathf.Abs(m.m10) * ext.x + Mathf.Abs(m.m11) * ext.y + Mathf.Abs(m.m12) * ext.z,
                Mathf.Abs(m.m20) * ext.x + Mathf.Abs(m.m21) * ext.y + Mathf.Abs(m.m22) * ext.z);
            return new Bounds(center, ax * 2f);
        }

        private void TryRegisterMeshRenderer(MeshRenderer mr, Transform root, int exclMask, Func<Renderer, bool> isExcl, bool isCombinedChunk)
        {
            if (!mr) return;
            bool virtualBatched = !mr.enabled;
            if (virtualBatched && combinedChunkBounds.Count == 0) return;
            if (!IsValidRenderer(mr, exclMask, isExcl, true, virtualBatched)) return;
            var mesh = mr.GetComponent<MeshFilter>()?.sharedMesh;
            if (virtualBatched && !mesh) return;
            var b = virtualBatched ? ComputeWorldBounds(mr, mesh) : mr.bounds;
            if (!float.IsFinite(b.min.x) || !float.IsFinite(b.max.z)) return;
            if (virtualBatched && !OverlapsAnyCombinedChunk(b)) return;
            var col3D = mr.GetComponent<Collider>();
            bool hasCol = col3D && col3D.enabled && !col3D.isTrigger;
            string name = mr.gameObject.name;
            string anc = BuildAncestors(mr.transform, root);
            TryRegisterDeck(mr, name, anc, col3D, hasCol, b, virtualBatched, isCombinedChunk);
            TryRegisterWall(mr, name, anc, mesh, col3D, hasCol, b, virtualBatched);
        }

        private void TryRegisterDeck(MeshRenderer mr, string name, string anc, Collider col3D, bool hasCol, Bounds b, bool virtualBatched, bool isCombinedChunk)
        {
            if (b.size.x < 0.05f || b.size.z < 0.01f) return;
            if (!hasCol && (isCombinedChunk || HasAny(name, NonWalkableFloorTokens) || HasAny(anc, NonWalkableFloorTokens))) return;
            bool excludedLowerDeckName = !hasCol && HasAny(name, ExcludedTallDeckTokens);
            decks.Add(new DeckCandidate { Renderer = mr, Col3D = hasCol ? col3D : null, CachedBounds = b, AllowTallSpan = CanAllowTallSpan(hasCol, b.size, excludedLowerDeckName), ExcludedLowerDeckName = excludedLowerDeckName, VirtualBatched = virtualBatched });
        }

        private void TryRegisterWall(MeshRenderer mr, string name, string anc, Mesh mesh, Collider col3D, bool hasCol, Bounds b, bool virtualBatched)
        {
            if (!mesh) return;
            if (hasCol && !(col3D is BoxCollider && mesh.name.Equals("Cube", StringComparison.OrdinalIgnoreCase))) return;
            if (!QualifiesAsColliderlessPlanarWall(name, anc, mesh.name, mesh.subMeshCount, b.size, mr.transform.right, mr.transform.up, mr.transform.forward)) return;
            walls.Add(new WallSurface { MinX = b.min.x, MaxX = b.max.x, MinY = b.min.y, MaxY = b.max.y, FrontZ = b.min.z, MaxZ = b.max.z, Source = mr, BoundsCenter = b.center, BoundsSize = b.size, Rotation = mr.transform.rotation, VirtualBatched = virtualBatched });
        }

        public static bool TryFindStaticFloor2D(Vector2 origin, float maxDist, int mask, out Vector2 pt, out Vector2 n, out bool isOneWay, int oneWayLayer = -1)
        {
            pt = default; n = Vector2.up; isOneWay = false;
            if (mask == 0 || !float.IsFinite(origin.x) || !float.IsFinite(origin.y)) return false;
            var hit = Physics2D.Raycast(origin, Vector2.down, maxDist, mask);
            if (!hit.collider || hit.normal.y < MinFloorNY || IsDynamic(hit.collider)) return false;
            pt = hit.point; n = hit.normal; isOneWay = oneWayLayer >= 0 && hit.collider.gameObject.layer == oneWayLayer; return true;
        }

        private static bool CanAllowTallSpan(bool hasCol, Vector3 sz, bool excludedTallName) =>
            !hasCol && sz.x >= 1.50f && sz.x <= 40f && sz.z >= 0.80f && sz.z <= 12f && !excludedTallName;

        private static bool IsLiveDeck(in DeckCandidate d) =>
            d.Renderer && d.Renderer.gameObject.activeInHierarchy && (d.VirtualBatched || d.Renderer.enabled);

        private static Bounds GetDeckBounds(in DeckCandidate d) =>
            d.VirtualBatched ? d.CachedBounds : d.Renderer.bounds;

        private FrameDeck SampleDeck(int i)
        {
            var d = decks[i];
            if (!IsLiveDeck(in d)) return default;
            var b = GetDeckBounds(in d);
            Vector3 min = b.min, max = b.max, sz = b.size;
            bool hasCol = d.Col3D;
            bool colActive = hasCol && d.Col3D.enabled && !d.Col3D.isTrigger;
            bool validLower = hasCol
                ? (colActive && sz.x >= 0.40f && sz.z >= 0.40f && sz.z <= MaxColliderlessDeckSizeZ)
                : (sz.x >= 0.45f && sz.x <= MaxColliderlessDeckSizeX && sz.z >= 0.45f && sz.z <= MaxColliderlessDeckSizeZ && !d.ExcludedLowerDeckName);
            return new FrameDeck
            {
                Col3D = d.Col3D, Bounds = b,
                MinX = min.x, MaxX = max.x, MinY = min.y, MaxY = max.y, MinZ = min.z, MaxZ = max.z, SizeX = sz.x, SizeZ = sz.z,
                Live = true, HasCol3D = hasCol, ColActive = colActive, AllowTallSpan = d.AllowTallSpan, ValidLower = validLower
            };
        }

        private FrameDeck GetDeck(int i) => snapshotValid ? frameDecks[i] : SampleDeck(i);

        private List<FrameDeck> GetFloorDecks(float floorY, float refZ)
        {
            if (!floorCacheValid || floorCacheY != floorY || floorCacheRefZ != refZ)
            {
                floorDecks.Clear();
                for (int i = 0; i < frameDecks.Count; i++)
                {
                    var d = frameDecks[i];
                    if (!d.Live) continue;
                    if (d.HasCol3D) { if (!d.ColActive || floorY < d.MinY - 0.28f || floorY > d.MaxY + 0.28f) continue; }
                    else if (!MatchesColliderlessFloorY(in d, floorY, refZ)) continue;
                    floorDecks.Add(d);
                }
                floorCacheY = floorY; floorCacheRefZ = refZ; floorCacheValid = true;
            }
            return floorDecks;
        }

        private List<FrameDeck> GetLowerStepDecks(float upperFloorY)
        {
            if (!lowerStepCacheValid || lowerStepCacheUpperY != upperFloorY)
            {
                lowerStepDecks.Clear();
                float lim = upperFloorY - 0.22f;
                for (int i = 0; i < lowerDecks.Count; i++)
                {
                    var d = lowerDecks[i];
                    if (d.MaxY < lim) lowerStepDecks.Add(d);
                }
                lowerStepCacheUpperY = upperFloorY; lowerStepCacheValid = true;
            }
            return lowerStepDecks;
        }

        private List<FrameDeck> GetOccluderDecks(float upperFloorY)
        {
            if (!float.IsFinite(upperFloorY)) return lowerDecks;
            if (!occluderCacheValid || occluderCacheUpperY != upperFloorY)
            {
                occluderDecks.Clear();
                float lim = upperFloorY + 0.15f;
                for (int i = 0; i < lowerDecks.Count; i++)
                {
                    var d = lowerDecks[i];
                    if (d.MinY <= lim) occluderDecks.Add(d);
                }
                occluderCacheUpperY = upperFloorY; occluderCacheValid = true;
            }
            return occluderDecks;
        }

        private static bool MatchesColliderlessFloorY(in FrameDeck d, float floorY, float refZ)
        {
            if (d.SizeZ > MaxColliderlessDeckSizeZ || d.SizeX > MaxColliderlessDeckSizeX) return false;
            float dy = d.MaxY - floorY;
            if (dy >= -MaxFloorDy && dy <= MaxFloorDy && d.MinY <= floorY + 0.06f) return true;
            return d.AllowTallSpan && d.MinY <= floorY - 0.04f && dy > MaxFloorDy && dy <= TallDeckMaxAboveFloor &&
                d.MinZ <= refZ - 0.15f && d.MaxZ >= refZ + 0.15f;
        }

        public BloodDeckProbeOutcome ProbeFloorColumn(Transform root, float x, float floorY, float refZ, int tMask, int exclMask, Func<Renderer, bool> isExcl, out float safeMinZ, out float safeMaxZ, bool refreshCache = true)
        {
            safeMinZ = safeMaxZ = 0f; intervals.Clear();
            if (!float.IsFinite(x) || !float.IsFinite(floorY) || !float.IsFinite(refZ)) return BloodDeckProbeOutcome.RejectedBy3DBounds;
            if (tMask != 0 && !HasGroundXY(x, floorY, tMask)) return BloodDeckProbeOutcome.RejectedBy3DBounds;
            if (refreshCache) EnsureCache(root, exclMask, isExcl);
            if (decks.Count == 0) return BloodDeckProbeOutcome.No3DGeometry;

            bool saw3D = false; float half = SafetyMargin * 0.5f;
            if (snapshotValid)
            {
                var list = GetFloorDecks(floorY, refZ);
                for (int i = 0; i < list.Count; i++) AccumulateFloorColumnDeck(list[i], x, floorY, refZ, half, preFiltered: true, ref saw3D);
            }
            else
            {
                for (int i = 0; i < decks.Count; i++) AccumulateFloorColumnDeck(SampleDeck(i), x, floorY, refZ, half, preFiltered: false, ref saw3D);
            }
            if (!saw3D) return BloodDeckProbeOutcome.No3DGeometry;
            return TryMergeContainingInterval(intervals, refZ, SafetyMargin, out safeMinZ, out safeMaxZ) ? BloodDeckProbeOutcome.Supported3D : BloodDeckProbeOutcome.RejectedBy3DBounds;
        }

        private void AccumulateFloorColumnDeck(in FrameDeck d, float x, float floorY, float refZ, float half, bool preFiltered, ref bool saw3D)
        {
            if ((!preFiltered && !d.Live) || x + half < d.MinX || x - half > d.MaxX) return;
            if (d.HasCol3D)
            {
                if (!preFiltered && (!d.ColActive || floorY < d.MinY - 0.28f || floorY > d.MaxY + 0.28f)) return;
                if (TryExtractColInterval(d.Col3D, d.Bounds, x, floorY, refZ, out float c0, out float c1)) { saw3D = true; if (x - half >= d.MinX && x + half <= d.MaxX) intervals.Add((c0, c1)); }
                else if (HasAnyTop(d.Col3D, d.Bounds, x, floorY, refZ)) saw3D = true;
            }
            else if (preFiltered || MatchesColliderlessFloorY(in d, floorY, refZ))
            {
                saw3D = true; if (x - half >= d.MinX && x + half <= d.MaxX) intervals.Add((d.MinZ, d.MaxZ));
            }
        }

        public bool TryProbeFloorSpanOrVerified2D(Transform root, float x, float floorY, float refZ, int tMask, int exclMask, Func<Renderer, bool> isExcl, out float mn, out float mx, bool refreshCache = true)
        {
            var o = ProbeFloorColumn(root, x, floorY, refZ, tMask, exclMask, isExcl, out mn, out mx, refreshCache);
            if (o == BloodDeckProbeOutcome.Supported3D) return true;
            if (o == BloodDeckProbeOutcome.RejectedBy3DBounds || tMask == 0) return false;
            mn = refZ - FallbackFloorMinZOffset; mx = refZ + FallbackFloorMaxZOffset; return true;
        }

        public bool TryResolveVisualFloorTopY(Transform root, float x, float floorY, float refZ, int exclMask, Func<Renderer, bool> isExcl, out float visualTopY, bool refreshCache = true)
        {
            visualTopY = floorY;
            if (!float.IsFinite(x) || !float.IsFinite(floorY) || !float.IsFinite(refZ)) return false;
            if (refreshCache) EnsureCache(root, exclMask, isExcl);
            bool found = false; float bestY = floorY;
            for (int i = 0; i < decks.Count; i++)
            {
                var d = GetDeck(i);
                if (!TrySampleDeckTopY(in d, x, floorY, refZ, out float topY)) continue;
                if (!found || topY > bestY) { bestY = topY; found = true; }
            }
            if (found) visualTopY = bestY;
            return found;
        }

        private static bool TrySampleDeckTopY(in FrameDeck d, float x, float floorY, float refZ, out float topY)
        {
            topY = floorY;
            if (!d.Live || x < d.MinX || x > d.MaxX || refZ < d.MinZ || refZ > d.MaxZ) return false;
            if (d.HasCol3D)
            {
                if (!d.ColActive) return false;
                if (!d.Col3D.Raycast(new Ray(new Vector3(x, floorY + 0.30f, refZ), Vector3.down), out var h, 0.60f)) return false;
                if (h.normal.y < MinFloorNY || h.point.y < floorY - 0.04f || h.point.y > floorY + 0.10f) return false;
                topY = h.point.y; return true;
            }
            float dy = d.MaxY - floorY;
            if (dy < -0.04f || dy > 0.10f || d.MinY > floorY + 0.04f) return false;
            topY = d.MaxY; return true;
        }

        public bool HasLowerStepsNear(Transform root, Vector3 origin, float upperFloorY, int exclMask, Func<Renderer, bool> isExcl, bool refreshCache = true) =>
            TryFindLowerStepFrontZ(root, origin, Vector2.right, upperFloorY, origin.z - 0.20f, exclMask, isExcl, out _, refreshCache);

        public bool TryFindLowerStepFrontZ(Transform root, Vector3 origin, Vector2 dir, float upperFloorY, float upperMinZ, int exclMask, Func<Renderer, bool> isExcl, out float lowerMinZ, bool refreshCache = true)
        {
            lowerMinZ = upperMinZ;
            if (refreshCache) EnsureCache(root, exclMask, isExcl);
            float sign = Mathf.Abs(dir.x) > 0.05f ? Mathf.Sign(dir.x) : 1f;
            float xLo = Mathf.Min(origin.x - 2.6f, origin.x + sign * 4.2f), xHi = Mathf.Max(origin.x + 2.6f, origin.x + sign * 4.2f);
            bool found = false;
            float bestMinZ = upperMinZ;
            var list = snapshotValid ? GetLowerStepDecks(upperFloorY) : null;
            int count = list != null ? list.Count : decks.Count;
            for (int i = 0; i < count; i++)
            {
                var d = list != null ? list[i] : SampleDeck(i);
                if (!d.Live || !d.ValidLower) continue;
                if (d.MaxY >= upperFloorY - 0.25f || d.MaxY < upperFloorY - 4.5f) continue;
                if (d.MaxX < xLo || d.MinX > xHi || d.MaxZ < origin.z - 9.0f || d.MinZ >= upperMinZ - 0.25f) continue;
                float probeX = Mathf.Clamp(origin.x + sign * 0.8f, d.MinX + SafetyMargin, d.MaxX - SafetyMargin);
                float probeZ = Mathf.Min(upperMinZ - 0.20f, d.MinZ + Mathf.Min(0.25f, d.SizeZ * 0.35f));
                if (probeZ < d.MinZ + SafetyMargin || IsOccludedByHigherDeck(probeX, d.MaxY, probeZ, upperFloorY)) continue;
                float clampedMinZ = Mathf.Max(origin.z - 8.2f, d.MinZ + SafetyMargin);
                if (!found || clampedMinZ < bestMinZ) { bestMinZ = clampedMinZ; found = true; }
            }
            if (found) lowerMinZ = bestMinZ;
            return found;
        }

        public bool TryProbeLowerStepSurface(Transform root, Vector3 prev, Vector3 cur, float upperFloorY, int exclMask, Func<Renderer, bool> isExcl, out Vector3 hitPoint, out float hitFraction)
        {
            hitPoint = default; hitFraction = 1f;
            if (cur.y >= prev.y - 0.0001f || cur.y > upperFloorY - 0.22f) return false;
            Vector3 seg = cur - prev; float segLen = seg.magnitude;
            if (segLen < 0.0001f) return false;
            Ray ray = new(prev, seg / segLen);
            float bestFrac = float.PositiveInfinity; bool found = false;
            var list = snapshotValid ? GetLowerStepDecks(upperFloorY) : null;
            int count = list != null ? list.Count : decks.Count;
            for (int i = 0; i < count; i++)
            {
                var d = list != null ? list[i] : SampleDeck(i);
                if (!TryHitLowerDeckSegment(in d, prev, cur, seg, ray, segLen, upperFloorY, out var hp, out float f)) continue;
                if (f < bestFrac && !IsOccludedByHigherDeck(hp.x, hp.y, hp.z, upperFloorY)) { bestFrac = f; hitPoint = hp; found = true; }
            }
            if (found) hitFraction = bestFrac;
            return found;
        }

        private static bool TryHitLowerDeckSegment(in FrameDeck d, Vector3 prev, Vector3 cur, Vector3 seg, Ray ray, float segLen, float upperFloorY, out Vector3 hitPoint, out float frac)
        {
            hitPoint = default; frac = 1f;
            if (!d.Live || !d.ValidLower) return false;
            if (d.MaxY >= upperFloorY - 0.22f || d.MaxY < cur.y - 0.10f || d.MinY > prev.y + 0.10f) return false;
            if (Mathf.Max(prev.x, cur.x) < d.MinX || Mathf.Min(prev.x, cur.x) > d.MaxX || Mathf.Max(prev.z, cur.z) < d.MinZ || Mathf.Min(prev.z, cur.z) > d.MaxZ) return false;
            if (d.HasCol3D)
            {
                if (!d.Col3D.Raycast(ray, out var h, segLen) || h.normal.y < MinFloorNY || h.point.y >= upperFloorY - 0.22f) return false;
                hitPoint = h.point; frac = h.distance / segLen; return true;
            }
            float topY = d.MaxY;
            if (prev.y < topY - 0.02f || cur.y > topY) return false;
            frac = Mathf.Clamp01((prev.y - topY) / Mathf.Max(0.0001f, prev.y - cur.y));
            Vector3 p = prev + seg * frac;
            if (p.x < d.MinX + SafetyMargin || p.x > d.MaxX - SafetyMargin || p.z < d.MinZ + SafetyMargin || p.z > d.MaxZ - SafetyMargin) return false;
            hitPoint = new Vector3(p.x, topY, p.z); return true;
        }

        private bool IsOccludedByHigherDeck(float wx, float stepY, float wz, float upperFloorY)
        {
            if (snapshotValid)
            {
                var list = GetOccluderDecks(upperFloorY);
                for (int i = 0; i < list.Count; i++)
                {
                    var d = list[i];
                    if (DeckOccludesPoint(in d, wx, stepY, wz, upperFloorY)) return true;
                }
                return false;
            }
            for (int i = 0; i < decks.Count; i++)
            {
                var d = SampleDeck(i);
                if (DeckOccludesPoint(in d, wx, stepY, wz, upperFloorY)) return true;
            }
            return false;
        }

        private static bool DeckOccludesPoint(in FrameDeck d, float wx, float stepY, float wz, float upperFloorY)
        {
            if (!d.Live || !d.ValidLower || d.MaxY <= stepY + 0.16f) return false;
            bool boundedUpper = float.IsFinite(upperFloorY);
            if (boundedUpper ? (d.MinY > upperFloorY + 0.15f || (d.MaxY > upperFloorY + 0.45f && d.MinY >= stepY - 0.04f)) : d.MinY >= stepY - 0.04f) return false;
            if (wx < d.MinX - 0.02f || wx > d.MaxX + 0.02f || wz < d.MinZ - 0.02f || wz > d.MaxZ + 0.02f) return false;
            if (!d.HasCol3D) return true;
            float rayTop = (boundedUpper ? Mathf.Min(d.MaxY, upperFloorY + 0.35f) : d.MaxY) + 0.15f;
            float rayLen = Mathf.Max(0.25f, rayTop - stepY + 0.05f);
            return d.Col3D.Raycast(new Ray(new Vector3(wx, rayTop, wz), Vector3.down), out var h, rayLen) && h.point.y > stepY + 0.16f;
        }

        public bool IsLowerStepPixelSupported(Transform root, float wx, float stepY, float wz, int exclMask, Func<Renderer, bool> isExcl, float upperFloorY = float.PositiveInfinity)
        {
            if (!float.IsFinite(wx) || !float.IsFinite(stepY) || !float.IsFinite(wz) || IsOccludedByHigherDeck(wx, stepY, wz, upperFloorY)) return false;
            float hu = PixelBloodInk.Unit * 0.5f;
            if (snapshotValid)
            {
                for (int i = 0; i < lowerDecks.Count; i++)
                {
                    var d = lowerDecks[i];
                    if (DeckSupportsLowerPixel(in d, wx, stepY, wz, hu)) return true;
                }
                return false;
            }
            for (int i = 0; i < decks.Count; i++)
            {
                var d = SampleDeck(i);
                if (DeckSupportsLowerPixel(in d, wx, stepY, wz, hu)) return true;
            }
            return false;
        }

        private static bool HitsTopFootprint(Collider col, float wx, float fy, float wz, float hu) =>
            HitsTop(col, wx, fy, wz) && HitsTop(col, wx, fy, wz - hu) && HitsTop(col, wx, fy, wz + hu) &&
            HitsTop(col, wx - hu, fy, wz) && HitsTop(col, wx + hu, fy, wz);

        private static bool DeckSupportsLowerPixel(in FrameDeck d, float wx, float stepY, float wz, float hu)
        {
            if (!d.Live || !d.ValidLower || wx + hu < d.MinX || wx - hu > d.MaxX || wz + hu < d.MinZ || wz - hu > d.MaxZ) return false;
            if (d.HasCol3D)
                return stepY >= d.MinY - 0.20f && stepY <= d.MaxY + 0.20f && HitsTopFootprint(d.Col3D, wx, stepY, wz, hu);
            return Mathf.Abs(d.MaxY - stepY) <= 0.14f && wx - hu >= d.MinX + SafetyMargin && wx + hu <= d.MaxX - SafetyMargin &&
                wz - hu >= d.MinZ + SafetyMargin && wz + hu <= d.MaxZ - SafetyMargin;
        }

        public bool IsFloorPixelSupported(Transform root, float wx, float floorY, float wz, float refZ, int tMask, int exclMask, Func<Renderer, bool> isExcl, bool refreshCache = true)
        {
            if (!float.IsFinite(wx) || !float.IsFinite(floorY) || !float.IsFinite(wz) || (tMask != 0 && !HasGroundXY(wx, floorY, tMask))) return false;
            if (refreshCache) EnsureCache(root, exclMask, isExcl);
            if (decks.Count == 0) return tMask != 0 && wz >= refZ - FallbackFloorMinZOffset && wz <= refZ + FallbackFloorMaxZOffset;
            float hu = PixelBloodInk.Unit * 0.5f; bool saw3D = false;
            if (snapshotValid)
            {
                var list = GetFloorDecks(floorY, refZ);
                for (int i = 0; i < list.Count; i++)
                    if (CheckFloorPixelDeck(list[i], wx, floorY, wz, refZ, hu, preFiltered: true, ref saw3D)) return true;
            }
            else
            {
                for (int i = 0; i < decks.Count; i++)
                    if (CheckFloorPixelDeck(SampleDeck(i), wx, floorY, wz, refZ, hu, preFiltered: false, ref saw3D)) return true;
            }
            return !saw3D && tMask != 0 && wz >= refZ - FallbackFloorMinZOffset && wz <= refZ + FallbackFloorMaxZOffset;
        }

        private static bool CheckFloorPixelDeck(in FrameDeck d, float wx, float floorY, float wz, float refZ, float hu, bool preFiltered, ref bool saw3D)
        {
            if ((!preFiltered && !d.Live) || wx + hu < d.MinX || wx - hu > d.MaxX) return false;
            if (d.HasCol3D)
            {
                if ((!preFiltered && (!d.ColActive || floorY < d.MinY - 0.28f || floorY > d.MaxY + 0.28f)) || wz + hu < d.MinZ || wz - hu > d.MaxZ) return false;
                saw3D = true;
                return HitsTopFootprint(d.Col3D, wx, floorY, wz, hu);
            }
            if (!preFiltered && !MatchesColliderlessFloorY(in d, floorY, refZ)) return false;
            saw3D = true;
            return wx - hu >= d.MinX && wx + hu <= d.MaxX && wz - hu >= d.MinZ + SafetyMargin && wz + hu <= d.MaxZ - SafetyMargin;
        }

        private bool HasGroundXY(float x, float fy, int mask) => Check2D(x - SafetyMargin * 0.5f, fy, mask) && Check2D(x + SafetyMargin * 0.5f, fy, mask);
        private bool Check2D(float x, float fy, int mask)
        {
            if (snapshotValid)
            {
                float nx = x == 0f ? 0f : x, ny = fy == 0f ? 0f : fy;
                int h = (BitConverter.SingleToInt32Bits(nx) * 73856093) ^ (BitConverter.SingleToInt32Bits(ny) * 19349663) ^ (mask * 83492791);
                ref var e = ref ground2DCache[h & 511];
                if (e.Gen == ground2DGen && e.X == nx && e.FloorY == ny && e.Mask == mask) return e.Hit;
                bool hit = Check2DUncached(x, fy, mask);
                e = new Ground2DCacheEntry { X = nx, FloorY = ny, Mask = mask, Gen = ground2DGen, Hit = hit };
                return hit;
            }
            return Check2DUncached(x, fy, mask);
        }

        private bool Check2DUncached(float x, float fy, int mask)
        {
            int n = Physics2D.RaycastNonAlloc(new Vector2(x, fy + 0.14f), Vector2.down, hits2D, 0.28f, mask);
            for (int i = 0; i < n; i++) if (hits2D[i].collider && hits2D[i].normal.y >= MinFloorNY && !IsDynamic(hits2D[i].collider) && Mathf.Abs(hits2D[i].point.y - fy) <= 0.09f) return true;
            return false;
        }

        private static bool HasAnyTop(Collider col, Bounds b, float x, float fy, float rz)
            => HitsTop(col, x, fy, Mathf.Clamp(rz, b.min.z + 0.01f, b.max.z - 0.01f)) || HitsTop(col, x, fy, b.center.z) ||
               (b.size.z > 0.04f && (HitsTop(col, x, fy, b.min.z + b.size.z * 0.25f) || HitsTop(col, x, fy, b.min.z + b.size.z * 0.75f)));

        private static bool TryExtractColInterval(Collider col, Bounds b, float x, float fy, float rz, out float mn, out float mx)
        {
            mn = mx = 0f; float seed = Mathf.Clamp(rz, b.min.z + 0.01f, b.max.z - 0.01f);
            if (!HitsTop(col, x, fy, seed))
            {
                bool found = false; float st = Mathf.Max(CoarseStep, b.size.z * 0.10f);
                for (int k = 1; k <= 4 && !found; k++)
                {
                    if (seed - k * st >= b.min.z && HitsTop(col, x, fy, seed - k * st)) { seed -= k * st; found = true; }
                    else if (seed + k * st <= b.max.z && HitsTop(col, x, fy, seed + k * st)) { seed += k * st; found = true; }
                }
                if (!found) return false;
            }
            mn = WalkEdge(col, x, fy, seed, b.min.z, -1f); mx = WalkEdge(col, x, fy, seed, b.max.z, +1f);
            return mx - mn >= SafetyMargin * 2f;
        }

        private static float WalkEdge(Collider col, float x, float fy, float start, float lim, float dir)
        {
            float inside = start, probe = start + dir * CoarseStep;
            while (dir < 0f ? probe >= lim : probe <= lim) { if (HitsTop(col, x, fy, probe)) { inside = probe; probe += dir * CoarseStep; } else break; }
            float outside = dir < 0f ? Mathf.Max(lim, probe) : Mathf.Min(lim, probe);
            if (HitsTop(col, x, fy, outside)) return outside;
            for (int it = 0; it < 4; it++) { float mid = (inside + outside) * 0.5f; if (HitsTop(col, x, fy, mid)) inside = mid; else outside = mid; }
            return inside;
        }

        private static bool HitsTop(Collider col, float x, float fy, float z)
            => col.Raycast(new Ray(new Vector3(x, fy + 0.30f, z), Vector3.down), out var h, 0.60f) && h.normal.y >= MinFloorNY && Mathf.Abs(h.point.y - fy) <= MaxFloorDy;

        public static bool TryMergeContainingInterval(List<(float MinZ, float MaxZ)> raw, float refZ, float margin, out float mn, out float mx)
        {
            mn = mx = 0f; if (raw == null || raw.Count == 0) return false;
            raw.Sort((a, b) => a.MinZ.CompareTo(b.MinZ));
            float lo = raw[0].MinZ, hi = raw[0].MaxZ;
            for (int i = 1; i < raw.Count; i++)
            {
                if (raw[i].MinZ <= hi + MergeGap) { if (raw[i].MaxZ > hi) hi = raw[i].MaxZ; }
                else { if (refZ >= lo - 0.04f && refZ <= hi + 0.04f) { mn = lo + margin; mx = hi - margin; return mx - mn >= PixelBloodInk.Unit * 2f; } lo = raw[i].MinZ; hi = raw[i].MaxZ; }
            }
            if (refZ < lo - 0.04f || refZ > hi + 0.04f) return false;
            mn = lo + margin; mx = hi - margin; return mx - mn >= PixelBloodInk.Unit * 2f;
        }

        public static bool IsValidVerticalWallNormal(Vector3 n) => n.sqrMagnitude >= 0.0001f && n.normalized is var u && u.z <= MaxFrontFacingNormalZ && Mathf.Abs(u.y) <= MaxVerticalNormalY;
        public static bool IsExcludedWallName(string s) => HasAny(s, ExcludedWallTokens);

        public static bool IsAxisAlignedVerticalBox(Vector3 right, Vector3 up, Vector3 fwd, Vector3 size)
        {
            if (right.sqrMagnitude < 0.0001f || up.sqrMagnitude < 0.0001f || fwd.sqrMagnitude < 0.0001f) return false;
            Vector3 r = right.normalized, u = up.normalized, f = fwd.normalized;
            float my = Mathf.Max(Mathf.Abs(r.y), Mathf.Max(Mathf.Abs(u.y), Mathf.Abs(f.y))), mz = Mathf.Max(Mathf.Abs(r.z), Mathf.Max(Mathf.Abs(u.z), Mathf.Abs(f.z)));
            if (my < MinAxisAlignment || mz < MinAxisAlignment) return false;
            if (((Mathf.Abs(r.y) >= MinAxisAlignment ? 1 : 0) + (Mathf.Abs(u.y) >= MinAxisAlignment ? 1 : 0) + (Mathf.Abs(f.y) >= MinAxisAlignment ? 1 : 0)) != 1 ||
                ((Mathf.Abs(r.z) >= MinAxisAlignment ? 1 : 0) + (Mathf.Abs(u.z) >= MinAxisAlignment ? 1 : 0) + (Mathf.Abs(f.z) >= MinAxisAlignment ? 1 : 0)) != 1) return false;
            return Mathf.Max(0f, size.x) * Mathf.Sqrt(Mathf.Max(0f, 1f - mz * mz)) <= MaxAabbRotationError &&
                   Mathf.Max(0f, size.y) * Mathf.Sqrt(Mathf.Max(0f, 1f - my * my)) <= MaxAabbRotationError;
        }

        public static bool QualifiesAsColliderlessPlanarWall(string name, string anc, string meshName, int subMeshes, Vector3 sz, Vector3 right, Vector3 up, Vector3 fwd)
        {
            if (!float.IsFinite(sz.x) || !float.IsFinite(sz.y) || !float.IsFinite(sz.z) || sz.x < 0.80f || sz.y < 1.80f || (sz.x > 80f && sz.y > 40f)) return false;
            if (IsExcludedWallName(name) || IsExcludedWallName(anc) || IsExcludedWallName(meshName) || !IsAxisAlignedVerticalBox(right, up, fwd, sz)) return false;
            if (!string.IsNullOrEmpty(meshName) && (meshName.Equals("Cube", StringComparison.OrdinalIgnoreCase) || meshName.Equals("Quad", StringComparison.OrdinalIgnoreCase) || meshName.Equals("Plane", StringComparison.OrdinalIgnoreCase) || meshName.StartsWith("Cube ", StringComparison.OrdinalIgnoreCase)))
                return !(sz.z > 16f && sz.y > 16f);
            if (subMeshes <= 2 && sz.z <= ThinWallMaxZ && sz.y / Mathf.Max(0.05f, sz.z) >= ThinWallMinRatio) return true;
            return subMeshes <= 3 && sz.z <= 14f && (HasAny(name, ExplicitWallTokens) || HasAny(anc, ExplicitWallTokens));
        }

        public bool TryProbeWallSurface(Transform root, Vector3 origin, Vector2 dir, float maxDist, bool fb, int exclMask, Func<Renderer, bool> isExcl, out Vector3 pt, out Vector3 wn, out Quaternion rot, out Vector4 clip, bool refreshCache = true)
        {
            pt = default; wn = Vector3.back; rot = Quaternion.identity; clip = UnclippedRect;
            if (refreshCache) EnsureCache(root, exclMask, isExcl);
            float s = Mathf.Abs(dir.x) > 0.05f ? Mathf.Sign(dir.x) : 1f, tx = origin.x + s * 0.95f, ty = origin.y + 0.45f + Mathf.Clamp(dir.y, -0.4f, 0.7f) * 0.45f;
            if (TryFindWallHit(tx, ty, origin.z, maxDist, exclMask, isExcl, false, out float hz, out wn, out rot, out clip)) { pt = new Vector3(tx, ty, hz) + wn * 0.045f; return true; }
            if (!fb) return false;
            for (int i = 0; i < 4; i++)
            {
                float cx = i == 0 ? tx + s * 0.65f : i == 1 ? tx - s * 0.55f : i == 2 ? tx + s * 1.15f : origin.x;
                float cy = i == 0 ? ty + 0.45f : i == 1 ? ty + 0.55f : i == 2 ? ty - 0.15f : origin.y + 0.60f;
                if (TryFindWallHit(cx, cy, origin.z, maxDist, exclMask, isExcl, false, out hz, out wn, out rot, out clip)) { pt = new Vector3(cx, cy, hz) + wn * 0.045f; return true; }
            }
            return false;
        }

        public bool TryProbeBackdropPoint(Transform root, Vector3 pt, float maxDist, int exclMask, Func<Renderer, bool> isExcl, out float hz, out Vector3 hn, out Quaternion rot, out Vector4 clip, bool refreshCache = true, bool exactPointOnly = true)
        { if (refreshCache) EnsureCache(root, exclMask, isExcl); return TryFindWallHit(pt.x, pt.y, pt.z, maxDist, exclMask, isExcl, exactPointOnly, out hz, out hn, out rot, out clip); }

        public bool TryProbeSideWall(Transform root, Vector3 origin, Vector2 dir, float maxDist, int tMask, int exclMask, Func<Renderer, bool> isExcl, out Vector3 pt, out Vector3 hn, out Vector4 clip, out float sMinZ, out float sMaxZ, bool refreshCache = true)
        {
            pt = default; hn = Vector3.left; clip = UnclippedRect; sMinZ = sMaxZ = 0f;
            if (tMask == 0 || maxDist <= 0.05f) return false;
            if (refreshCache) EnsureCache(root, exclMask, isExcl);
            int n = Physics2D.RaycastNonAlloc(origin, dir.sqrMagnitude > 0.001f ? dir.normalized : Vector2.right, hits2D, maxDist, tMask);
            for (int i = 0; i < n; i++)
            {
                var h = hits2D[i]; if (!h.collider || Mathf.Abs(h.normal.x) < 0.75f || IsDynamic(h.collider)) continue;
                Vector3 fp = new(h.point.x, h.point.y, origin.z), fn = new Vector3(h.normal.x, 0f, 0f).normalized;
                if (!VerifySideFace(h.collider, fp, fn, exclMask, isExcl, out float y0, out float y1, out float z0, out float z1) || z1 - z0 < MinSideZ || y1 - y0 < 0.80f) continue;
                var cb = h.collider.bounds; float minY = Mathf.Max(cb.min.y + 0.02f, y0 + 0.02f), maxY = Mathf.Min(cb.max.y - 0.02f, y1 - 0.02f);
                sMinZ = z0 + 0.04f; sMaxZ = z1 - 0.04f;
                if (maxY - minY < 0.45f || sMaxZ <= sMinZ + 0.16f) continue;
                clip = new Vector4(-100000f, minY, 100000f, maxY); pt = new Vector3(h.point.x + fn.x * 0.025f, h.point.y, Mathf.Clamp(origin.z, sMinZ, sMaxZ)); hn = fn; return true;
            }
            return false;
        }

        private List<WallSurface> ActiveWallList => snapshotValid ? liveWalls : walls;
        private bool IsWallSurfaceLive(in WallSurface s) => snapshotValid || IsLive(in s);

        private bool VerifySideFace(Collider2D col2D, Vector3 fp, Vector3 fn, int exclMask, Func<Renderer, bool> isExcl, out float y0, out float y1, out float z0, out float z1)
        {
            y0 = y1 = z0 = z1 = 0f;
            if (Physics.Raycast(fp + fn * 0.25f, -fn, out var h3, 0.50f, ~exclMask, QueryTriggerInteraction.Ignore) && Vector3.Dot(h3.normal.normalized, fn) >= 0.70f && h3.collider)
            {
                var mr = h3.collider.GetComponent<MeshRenderer>();
                if (mr && IsValidRenderer(mr, exclMask, isExcl, true)) { var b = mr.bounds; y0 = b.min.y; y1 = b.max.y; z0 = b.min.z; z1 = b.max.z; return true; }
            }
            var own = col2D.GetComponent<MeshRenderer>() ?? col2D.GetComponentInChildren<MeshRenderer>();
            var oc = own ? own.GetComponent<Collider>() : null;
            if (own && !(oc && oc.enabled && !oc.isTrigger) && IsValidRenderer(own, exclMask, isExcl, true))
            {
                var b = own.bounds;
                if (fp.y >= b.min.y - 0.08f && fp.y <= b.max.y + 0.08f && fp.z >= b.min.z - 0.08f && fp.z <= b.max.z + 0.08f && (Mathf.Abs(fp.x - b.min.x) <= 0.16f || Mathf.Abs(fp.x - b.max.x) <= 0.16f))
                { y0 = b.min.y; y1 = b.max.y; z0 = b.min.z; z1 = b.max.z; return true; }
            }
            var wallList = ActiveWallList;
            for (int i = 0; i < wallList.Count; i++)
            {
                var s = wallList[i];
                if (s.Tilemap || !IsWallSurfaceLive(in s) || fp.y < s.MinY || fp.y > s.MaxY || fp.z < s.FrontZ - 0.08f || fp.z > s.MaxZ + 0.08f) continue;
                if ((fn.x < 0f && Mathf.Abs(fp.x - s.MinX) <= 0.16f) || (fn.x > 0f && Mathf.Abs(fp.x - s.MaxX) <= 0.16f)) { y0 = s.MinY; y1 = s.MaxY; z0 = s.FrontZ; z1 = s.MaxZ; return true; }
            }
            return false;
        }

        private bool TryFindWallHit(float x, float y, float actorZ, float maxDist, int exclMask, Func<Renderer, bool> isExcl, bool exactOnly, out float hz, out Vector3 hn, out Quaternion rot, out Vector4 clip)
        {
            hz = float.PositiveInfinity; hn = Vector3.back; rot = Quaternion.identity; clip = UnclippedRect; bool found = false;
            Renderer hit3DRenderer = null;
            float rayMax = maxDist - 0.08f;
            if (rayMax > 0.001f)
            {
                int n = Physics.RaycastNonAlloc(new Ray(new Vector3(x, y, actorZ + 0.08f), Vector3.forward), hits3D, rayMax, ~exclMask, QueryTriggerInteraction.Ignore);
                float best = float.PositiveInfinity;
                for (int i = 0; i < n; i++)
                {
                    var h = hits3D[i]; if (h.distance >= best || !IsValidVerticalWallNormal(h.normal) || !h.collider) continue;
                    var mr = h.collider.GetComponent<MeshRenderer>(); if (!mr || !IsValidRenderer(mr, exclMask, isExcl, true)) continue;
                    var b = mr.bounds; if (b.size.x < 0.50f || b.size.y < 1.20f) continue;
                    best = h.distance; hz = h.point.z; hn = h.normal.normalized;
                    rot = hn.z < -0.9995f ? Quaternion.identity : Quaternion.LookRotation(-hn, Vector3.up);
                    clip = new Vector4(b.min.x + 0.02f, b.min.y + 0.02f, b.max.x - 0.02f, b.max.y - 0.02f); hit3DRenderer = mr; found = true;
                }
            }
            var wallList = ActiveWallList;
            for (int i = 0; i < wallList.Count; i++)
            {
                var s = wallList[i];
                if (hit3DRenderer && s.Source == hit3DRenderer) continue;
                if (s.FrontZ <= actorZ + 0.08f || s.FrontZ > actorZ + maxDist || s.FrontZ >= hz || x < s.MinX || x > s.MaxX || y < s.MinY || y > s.MaxY || !IsWallSurfaceLive(in s)) continue;
                Vector4 c;
                if (s.Tilemap) { if (!TryTileClip(s.Tilemap, x, y, s.FrontZ, !exactOnly, out c)) continue; }
                else c = exactOnly ? new Vector4(s.MinX + 0.02f, s.MinY + 0.02f, s.MaxX - 0.02f, s.MaxY - 0.02f) : BuildCoplanarClip(in s);
                hz = s.FrontZ; hn = Vector3.back; rot = Quaternion.identity; clip = c; found = true;
            }
            return found;
        }

        private static bool IsLive(in WallSurface s)
        {
            if (!s.Source || !s.Source.gameObject.activeInHierarchy || (!s.VirtualBatched && !s.Source.enabled)) return false;
            if (s.Tilemap) return s.Tilemap.enabled && s.Tilemap.gameObject.activeInHierarchy;
            if (s.VirtualBatched) return Quaternion.Angle(s.Source.transform.rotation, s.Rotation) <= 0.5f;
            var b = s.Source.bounds;
            return (b.center - s.BoundsCenter).sqrMagnitude <= 0.0004f && (b.size - s.BoundsSize).sqrMagnitude <= 0.0004f && Quaternion.Angle(s.Source.transform.rotation, s.Rotation) <= 0.5f;
        }

        private Vector4 BuildCoplanarClip(in WallSurface seed)
        {
            float x0 = seed.MinX, x1 = seed.MaxX, y0 = seed.MinY, y1 = seed.MaxY;
            var wallList = ActiveWallList;
            for (int p = 0; p < 2; p++)
            {
                bool grew = false;
                for (int i = 0; i < wallList.Count; i++)
                {
                    var o = wallList[i]; if (o.Tilemap || !IsWallSurfaceLive(in o) || Mathf.Abs(o.FrontZ - seed.FrontZ) > StrictCoplanarMergeZ) continue;
                    bool ok = (Mathf.Abs(o.MinY - y0) <= 0.15f && Mathf.Abs(o.MaxY - y1) <= 0.15f && o.MaxX >= x0 - 0.10f && x1 >= o.MinX - 0.10f) ||
                              (Mathf.Abs(o.MinX - x0) <= 0.15f && Mathf.Abs(o.MaxX - x1) <= 0.15f && o.MaxY >= y0 - 0.10f && y1 >= o.MinY - 0.10f);
                    if (!ok) continue;
                    float nx0 = Mathf.Min(x0, o.MinX), nx1 = Mathf.Max(x1, o.MaxX), ny0 = Mathf.Min(y0, o.MinY), ny1 = Mathf.Max(y1, o.MaxY);
                    if (nx0 != x0 || nx1 != x1 || ny0 != y0 || ny1 != y1) { x0 = nx0; x1 = nx1; y0 = ny0; y1 = ny1; grew = true; }
                }
                if (!grew) break;
            }
            return new Vector4(x0 + 0.02f, y0 + 0.02f, x1 - 0.02f, y1 - 0.02f);
        }

        private static bool TryTileClip(Tilemap tm, float x, float y, float z, bool allowNb, out Vector4 clip)
        {
            clip = UnclippedRect; var cell = tm.WorldToCell(new Vector3(x, y, z));
            if (!tm.HasTile(cell))
            {
                if (!allowNb) return false;
                bool ok = false; for (int i = 0; i < TileNeighbors.Length; i++) if (tm.HasTile(cell + TileNeighbors[i])) { cell += TileNeighbors[i]; ok = true; break; }
                if (!ok) return false;
            }
            int x0 = cell.x, x1 = cell.x, y0 = cell.y, y1 = cell.y;
            for (int s = 1; s <= 3 && tm.HasTile(new Vector3Int(cell.x - s, cell.y, cell.z)); s++) x0 = cell.x - s;
            for (int s = 1; s <= 3 && tm.HasTile(new Vector3Int(cell.x + s, cell.y, cell.z)); s++) x1 = cell.x + s;
            for (int s = 1; s <= 3 && RowFilled(tm, x0, x1, cell.y - s, cell.z); s++) y0 = cell.y - s;
            for (int s = 1; s <= 3 && RowFilled(tm, x0, x1, cell.y + s, cell.z); s++) y1 = cell.y + s;
            Vector3 a = tm.CellToWorld(new Vector3Int(x0, y0, cell.z)), b = tm.CellToWorld(new Vector3Int(x1 + 1, y1 + 1, cell.z));
            clip = new Vector4(Mathf.Min(a.x, b.x) + 0.02f, Mathf.Min(a.y, b.y) + 0.02f, Mathf.Max(a.x, b.x) - 0.02f, Mathf.Max(a.y, b.y) - 0.02f);
            return clip.z > clip.x + 0.1f && clip.w > clip.y + 0.1f;
        }

        private static bool RowFilled(Tilemap tm, int x0, int x1, int cy, int cz) { for (int cx = x0; cx <= x1; cx++) if (!tm.HasTile(new Vector3Int(cx, cy, cz))) return false; return true; }

        private bool IsValidRenderer(Renderer r, int exclMask, Func<Renderer, bool> isExcl, bool requireOpaque, bool allowDisabled = false)
        {
            if (!r || (!allowDisabled && !r.enabled) || !r.gameObject.activeInHierarchy || r is ParticleSystemRenderer || ((1 << r.gameObject.layer) & exclMask) != 0) return false;
            if (IsExcludedHierarchy(r, isExcl)) return false;
            return HasValidMaterials(r, requireOpaque);
        }

        private bool IsExcludedHierarchy(Renderer r, Func<Renderer, bool> isExcl)
        {
            if (scanning)
            {
                byte flags = GetTransformExclFlags(r.transform);
                if ((flags & 1) != 0 || ((flags >> 1) & 3) == 2 || ((flags >> 3) & 3) == 2) return true;
                return isExcl != null && isExcl(r);
            }
            if (r.GetComponentInParent<BloodWorldSplatterPool>() || r.GetComponentInParent<BloodBurstView>() || r.GetComponentInParent<BloodImpactView>() || r.GetComponentInParent<Canvas>()) return true;
            if (isExcl != null && isExcl(r)) return true;
            return r.GetComponentInParent<Rigidbody2D>() is { bodyType: not RigidbodyType2D.Static } || r.GetComponentInParent<Rigidbody>() is { isKinematic: false };
        }

        private byte GetTransformExclFlags(Transform t)
        {
            if (!t) return 0;
            if (scanTransformFlags.TryGetValue(t, out byte cached)) return cached;
            byte parent = t.parent ? GetTransformExclFlags(t.parent) : (byte)0;
            byte flags = (byte)(parent & 1);
            if (flags == 0 && (t.TryGetComponent<BloodWorldSplatterPool>(out _) || t.TryGetComponent<BloodBurstView>(out _) ||
                               t.TryGetComponent<BloodImpactView>(out _) || t.TryGetComponent<Canvas>(out _)))
                flags = 1;
            int rb2 = t.TryGetComponent<Rigidbody2D>(out var r2) ? (r2.bodyType != RigidbodyType2D.Static ? 2 : 1) : ((parent >> 1) & 3);
            int rb3 = t.TryGetComponent<Rigidbody>(out var r3) ? (!r3.isKinematic ? 2 : 1) : ((parent >> 3) & 3);
            flags |= (byte)((rb2 << 1) | (rb3 << 3));
            scanTransformFlags[t] = flags;
            return flags;
        }

        private bool HasValidMaterials(Renderer r, bool requireOpaque)
        {
            matScratch.Clear(); r.GetSharedMaterials(matScratch); if (matScratch.Count == 0) return false;
            bool valid = false; var shTokens = requireOpaque ? ExcludedMeshShaders : Excluded2DShaders;
            for (int i = 0; i < matScratch.Count; i++)
            {
                var mat = matScratch[i]; if (!mat) continue; valid = true;
                if (!IsMaterialValid(mat, requireOpaque, shTokens)) return false;
            }
            return valid;
        }

        private bool IsMaterialValid(Material mat, bool requireOpaque, string[] shTokens)
        {
            if (scanning)
            {
                byte known = requireOpaque ? (byte)4 : (byte)1, okBit = requireOpaque ? (byte)8 : (byte)2;
                if (scanMatFlags.TryGetValue(mat, out byte f) && (f & known) != 0) return (f & okBit) != 0;
                bool ok = CheckMaterialValid(mat, requireOpaque, shTokens);
                scanMatFlags[mat] = (byte)(f | known | (ok ? okBit : 0));
                return ok;
            }
            return CheckMaterialValid(mat, requireOpaque, shTokens);
        }

        private static bool CheckMaterialValid(Material mat, bool requireOpaque, string[] shTokens)
        {
            if (requireOpaque && (mat.renderQueue >= 2600 || (mat.HasProperty(SurfacePropId) && mat.GetFloat(SurfacePropId) >= 0.5f))) return false;
            return !mat.shader || !HasAny(mat.shader.name, shTokens);
        }

        private string BuildAncestors(Transform leaf, Transform stop)
        {
            ancScratch.Clear(); var cur = leaf ? leaf.parent : null;
            for (int d = 0; cur && cur != stop && d < 12; d++, cur = cur.parent) { if (ancScratch.Length > 0) ancScratch.Append('/'); ancScratch.Append(cur.name); }
            return ancScratch.ToString();
        }

        private static bool IsDynamic(Collider2D c) => !c || (c.attachedRigidbody && c.attachedRigidbody.bodyType != RigidbodyType2D.Static);
        private static bool Has(string s, string t) => !string.IsNullOrEmpty(s) && s.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0;
        private static bool HasAny(string s, string[] ts) { if (string.IsNullOrEmpty(s)) return false; for (int i = 0; i < ts.Length; i++) if (s.IndexOf(ts[i], StringComparison.OrdinalIgnoreCase) >= 0) return true; return false; }
    }
}
