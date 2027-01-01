using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Bounded, zero-GC pooled room splatter manager for pixel-art world fluid decals.
    /// Delegates room geometry probing to the shared <see cref="BloodGeometryProbe"/> on <see cref="BloodVisualContext"/>.
    /// </summary>
    public sealed class BloodWorldSplatterPool : MonoBehaviour
    {
        private const int MaxFloor = 36, MaxWall = 24, MaxFoot = 20, MaxDrips = 16;
        private static readonly int PixelWorldSizeId = Shader.PropertyToID("_PixelWorldSize"), DecalParamsId = Shader.PropertyToID("_DecalParams"),
            DecalTimingId = Shader.PropertyToID("_DecalTiming"), QuadSizeId = Shader.PropertyToID("_QuadSize"),
            WallClipRectId = Shader.PropertyToID("_WallClipRect"), WallDepthParamsId = Shader.PropertyToID("_WallDepthParams"),
            PigmentColorId = Shader.PropertyToID("_PigmentColor");
        private static readonly Vector4 UnclippedRect = new(-100000f, -100000f, 100000f, 100000f);

        private struct DecalSlot
        {
            public Transform Transform; public MeshRenderer Renderer; public int Kind, StyleId;
            public uint LocalId;
            public float Age, Hold, Fade, Ox, Spread, Drip, Seed, DirX, WallDepth;
            public Vector2 PixelSize, QuadSize; public Vector4 ClipRect, Pigment; public bool Active;
        }
        private struct FallingDrip
        {
            public Transform Transform; public MeshRenderer Renderer; public Vector3 Pos;
            public float VelY, Hang, Age, PixelSize; public int StyleId; public uint Seed; public BloodFluidProfile Fluid; public bool Active;
        }

        private readonly DecalSlot[] floorSlots = new DecalSlot[MaxFloor], wallSlots = new DecalSlot[MaxWall], footSlots = new DecalSlot[MaxFoot];
        private readonly FallingDrip[] dripSlots = new FallingDrip[MaxDrips];
        private readonly Dictionary<long, float> recentCrowd = new(64), recentHitFloor = new(32);
        private readonly List<long> expiredScratch = new(32);
        private readonly RaycastHit2D[] rayHits = new RaycastHit2D[4];

        private BloodVisualContext context;
        private ContactFilter2D terrainFilter;
        private Mesh quad;
        private Material decalMat;
        private MaterialPropertyBlock block;
        private Transform cachedRoom;
        private int scopeVer, floorCur, wallCur, footCur, dripCur;
        private Vector2 lastWallXY;
        private bool hasLastWall, disposing;

        public int ActiveFloorPuddles => CountActive(floorSlots);
        public int ActiveKeyedFloorResidues => CountKeyedActive(floorSlots);
        public int ActiveWallSplatters => CountActive(wallSlots);
        public int ActiveFootprints => CountActive(footSlots);
        public int ActiveDrips => CountActiveDrips();
        public int AllocatedSlotObjects => transform.childCount;
        public int CachedBackdropCount => context != null ? context.GeometryProbe.CachedWallSurfaceCount : 0;

        internal static bool TryProbeBackdrop(BloodVisualContext ctx, Vector3 origin, float maxDist, out float wallZ)
            => TryProbeBackdropSurface(ctx, origin, maxDist, out wallZ, out _, out _, out _);

        internal static bool TryProbeBackdropSurface(BloodVisualContext ctx, Vector3 origin, float maxDist, out float wallZ, out Vector3 hitN, out Quaternion rot, out Vector4 clip)
        {
            wallZ = float.PositiveInfinity; hitN = Vector3.back; rot = Quaternion.identity; clip = UnclippedRect;
            if (ctx == null || (ctx.ArtDirection == BloodArtDirection.Baseline && !ctx.WorldSplatters)) return false;
            var host = EnsureHost(ctx);
            return host && host.ProbeBackdrop(origin.x, origin.y, origin.z, maxDist, out wallZ, out hitN, out rot, out clip);
        }

        internal static bool TryProbeWallSurface(BloodVisualContext ctx, Vector3 origin, Vector2 dir, float maxDist, bool allowFb, out Vector3 pt, out Vector3 hitN, out Quaternion rot, out Vector4 clip)
        {
            pt = default; hitN = Vector3.back; rot = Quaternion.identity; clip = UnclippedRect;
            if (ctx == null || !float.IsFinite(maxDist) || maxDist <= 0.1f || (ctx.ArtDirection == BloodArtDirection.Baseline && !ctx.WorldSplatters)) return false;
            var host = EnsureHost(ctx); if (!host) return false;
            float sgn = Mathf.Abs(dir.x) > 0.05f ? Mathf.Sign(dir.x) : 1f;
            if (!host.TryProbeWithFallbacks(origin.x + sgn * 1.15f, origin.y + 0.35f + Mathf.Clamp(dir.y, -0.6f, 0.8f) * 0.55f, origin.x, origin.y, origin.z, sgn, maxDist, allowFb,
                    out float hx, out float hy, out float wz, out hitN, out rot, out clip)) return false;
            pt = new Vector3(hx, hy, wz) + hitN * 0.045f; return true;
        }

        internal static bool TryProbeSideWall(BloodVisualContext ctx, Vector3 origin, Vector2 dir, float maxDist, out Vector3 pt, out Vector3 hitN, out Vector4 clip)
        {
            pt = default; hitN = Vector3.left; clip = UnclippedRect;
            if (ctx == null || !float.IsFinite(maxDist) || maxDist <= 0.05f || (ctx.ArtDirection == BloodArtDirection.Baseline && !ctx.WorldSplatters)) return false;
            var host = EnsureHost(ctx); if (!host) return false;
            int n = Physics2D.Raycast(origin, dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector2.right, host.terrainFilter, host.rayHits, maxDist);
            for (int i = 0; i < n; i++)
            {
                if (Mathf.Abs(host.rayHits[i].normal.x) < 0.7f) continue;
                var h = host.rayHits[i];
                clip = h.collider ? new Vector4(-100000f, h.collider.bounds.min.y + 0.02f, 100000f, h.collider.bounds.max.y - 0.02f) : UnclippedRect;
                hitN = new Vector3(h.normal.x, 0f, 0f).normalized; pt = new Vector3(h.point.x + h.normal.x * 0.03f, h.point.y, origin.z); return true;
            }
            return false;
        }

        internal static bool HasFloorBloodNear(BloodVisualContext ctx, Vector2 pos, float radius)
        {
            if (ctx == null || !ctx.WorldSplatters || !ctx.WorldSplatters.gameObject.activeInHierarchy || !float.IsFinite(pos.x) || !float.IsFinite(pos.y)) return false;
            float pad = Mathf.Clamp(float.IsFinite(radius) ? radius : 0.25f, 0f, 1.5f);
            var arr = ctx.WorldSplatters.floorSlots;
            for (int i = 0; i < arr.Length; i++)
            {
                ref var s = ref arr[i];
                if (!s.Active || !s.Transform || s.Age > s.Hold + s.Fade * 0.5f) continue;
                Vector3 p = s.Transform.position;
                if (Mathf.Abs(pos.x - p.x) <= Mathf.Max(0.18f, s.QuadSize.x * 0.42f) + pad && Mathf.Abs(pos.y - p.y) <= 0.22f + pad * 0.45f) return true;
            }
            return false;
        }

        internal static void RefreshPalette(BloodVisualContext ctx) { if (ctx?.WorldSplatters) ctx.WorldSplatters.RefreshAllPalettes(); }

        internal static void OnDeathBurst(BloodVisualContext ctx, Vector3 origin, Vector2 dir, Vector2 px, uint seed)
        {
            var h = EnsureActiveHost(ctx, out var p); if (!h) return;
            h.TrySpawnWall(origin, dir, px, p, seed, false);
            if (ctx.DeathFloorPuddleEnabled) h.TrySpawnFloor(origin, dir, px, p, seed, false);
            h.TrySpawnCeiling(origin, dir, px, p, seed, false);
        }

        internal static void OnHitSpray(BloodVisualContext ctx, Vector3 origin, Vector2 dir, Vector2 px, uint seed)
        {
            var h = EnsureActiveHost(ctx, out var p); if (!h) return;
            h.TrySpawnWall(origin, dir, px, p, seed, true); h.TrySpawnFloor(origin, dir, px, p, seed, true);
            if (dir.y > 0.20f) h.TrySpawnCeiling(origin, dir, px, p, seed, true);
        }

        internal static void SpawnCrowdFloorPuddle(BloodVisualContext ctx, Vector3 pt, Vector3 n, Vector2 px, uint seed)
        { var h = EnsureActiveHost(ctx, out var p); if (h) h.TrySpawnCrowdPuddle(pt, n, px, p, seed); }

        internal static void SpawnBodyDrip(BloodVisualContext ctx, Vector3 origin, Vector2 px, uint seed) => SpawnBodyDrip(ctx, origin, px, seed, BloodFluidProfile.Blood);

        internal static void SpawnBodyDrip(BloodVisualContext ctx, Vector3 origin, Vector2 px, uint seed, BloodFluidProfile fluid)
        { var h = EnsureActiveHost(ctx, out var p); if (h) h.EmitDrip(origin, 0.04f, px.x, p.StyleId, seed, fluid); }

        internal static void SpawnFootprint(BloodVisualContext ctx, Vector3 pos, float dirX, Vector2 px, float op, uint seed)
        { var h = EnsureActiveHost(ctx, out var p); if (h) h.EmitFootprint(pos, dirX, px, p, op, seed); }

        internal static bool UpsertFloorResidue(BloodVisualContext ctx, in BloodFloorResidue state)
        {
            if (ctx == null || state.LocalId == 0u) return false;
            if (!state.IsValid)
            {
                RemoveFloorResidue(ctx, state.LocalId);
                return false;
            }
            var h = EnsureActiveHost(ctx, out var profile);
            return h && h.UpsertFloorResidueInternal(in state, in profile);
        }

        internal static bool RemoveFloorResidue(BloodVisualContext ctx, uint localId)
        {
            if (ctx == null || localId == 0u || !ctx.WorldSplatters) return false;
            return ctx.WorldSplatters.RemoveFloorResidueInternal(localId);
        }

        internal static void Clear(BloodVisualContext ctx)
        {
            if (ctx == null || !ctx.WorldSplatters) return;
            var h = ctx.WorldSplatters; ctx.WorldSplatters = null; h.disposing = true; h.DisposeRes();
            BloodVisualResources.DestroyOwned(h.gameObject);
        }

        private static BloodWorldSplatterPool EnsureActiveHost(BloodVisualContext ctx, out BloodArtProfile profile)
        {
            profile = default;
            if (ctx == null || ctx.ArtDirection == BloodArtDirection.Baseline) return null;
            profile = BloodArtProfile.For(ctx.ArtDirection);
            return EnsureHost(ctx);
        }

        private static BloodWorldSplatterPool EnsureHost(BloodVisualContext ctx)
        {
            if (ctx == null || ctx.IsDisposed) return null;
            var room = ctx.ResidueParent; if (room && !room.gameObject.activeInHierarchy) return null;
            var cur = ctx.WorldSplatters;
            if (cur) { if (!cur.gameObject.activeInHierarchy || cur.cachedRoom != room || cur.scopeVer != ctx.ScopeVersion) Clear(ctx); else { cur.terrainFilter.SetLayerMask(ctx.TerrainMask); return cur; } }
            var sh = ctx.Resources.DecalShader; if (!sh || !sh.isSupported) return null;
            var go = new GameObject("ZeroEngine Blood World Splatters") { hideFlags = HideFlags.DontSave };
            if (room) go.transform.SetParent(room, false);
            cur = go.AddComponent<BloodWorldSplatterPool>(); cur.Init(ctx, sh, room); ctx.WorldSplatters = cur; return cur;
        }

        private void Init(BloodVisualContext owner, Shader sh, Transform room)
        {
            context = owner; scopeVer = owner.ScopeVersion; cachedRoom = room;
            decalMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave }; block = new MaterialPropertyBlock(); quad = BuildQuad();
            terrainFilter = new ContactFilter2D { useTriggers = false }; terrainFilter.SetLayerMask(owner.TerrainMask);
            Vector4 defPig = ToVec(BloodFluidProfile.Blood.ResolveShaderPigment());
            for (int i = 0; i < MaxFloor; i++) floorSlots[i] = new DecalSlot { Kind = 0, ClipRect = UnclippedRect, Pigment = defPig };
            for (int i = 0; i < MaxWall; i++) wallSlots[i] = new DecalSlot { Kind = 1, ClipRect = UnclippedRect, Pigment = defPig };
            for (int i = 0; i < MaxFoot; i++) footSlots[i] = new DecalSlot { Kind = 2, ClipRect = UnclippedRect, Pigment = defPig };
            owner.GeometryProbe.EnsureBound(room, owner.ExcludedWallMask, owner.IsExcludedBackdropRenderer);
            enabled = false;
        }

        private bool ProbeBackdrop(float x, float y, float z, float maxDist, out float wz, out Vector3 wn, out Quaternion wr, out Vector4 clip)
            => context.GeometryProbe.TryProbeBackdropPoint(cachedRoom, new Vector3(x, y, z), maxDist, context.ExcludedWallMask, context.IsExcludedBackdropRenderer, out wz, out wn, out wr, out clip, true, false);

        private bool TryProbeWithFallbacks(float tx, float ty, float ox, float oy, float oz, float dirX, float maxDist, bool fb, out float hx, out float hy, out float wz, out Vector3 wn, out Quaternion wr, out Vector4 clip)
        {
            hx = tx; hy = ty; if (ProbeBackdrop(tx, ty, oz, maxDist, out wz, out wn, out wr, out clip)) return true;
            if (!fb) return false;
            float s = Mathf.Abs(dirX) > 0.05f ? Mathf.Sign(dirX) : 1f;
            for (int i = 0; i < 4; i++)
            {
                float cx = i == 0 ? tx + s * 0.65f : i == 1 ? tx - s * 0.55f : i == 2 ? tx + s * 1.15f : ox;
                float cy = i == 0 ? ty + 0.35f : i == 1 ? ty + 0.45f : i == 2 ? ty - 0.25f : oy + 0.50f;
                if (ProbeBackdrop(cx, cy, oz, maxDist, out wz, out wn, out wr, out clip)) { hx = cx; hy = cy; return true; }
            }
            return false;
        }

        private void TrySpawnWall(Vector3 origin, Vector2 direction, Vector2 px, in BloodArtProfile p, uint seed, bool isHit)
        {
            float h1 = Hash(seed, 747796405u, 2891336453u), h2 = Hash(seed, 277803737u, 1442695041u);
            Vector2 dir = direction.sqrMagnitude > 0.001f ? direction.normalized : new Vector2(h1 < 0.5f ? -1f : 1f, 0.15f).normalized;
            float mul = isHit ? 0.56f : 1f, cfgMax = float.IsFinite(context.WallProbeMaxDistance) ? Mathf.Clamp(context.WallProbeMaxDistance, 2f, 30f) : 6.5f;
            float bMax = isHit ? Mathf.Min(3.8f, cfgMax) : cfgMax;
            int maxDeath = !isHit ? Mathf.Clamp(context.DeathWallSplatterCount, 0, 3) : 1;
            if (!isHit && maxDeath == 0) return;

            int hits = Physics2D.Raycast(origin, dir, terrainFilter, rayHits, isHit ? 2.2f : 3.2f);
            for (int i = 0; i < hits; i++)
            {
                if (Mathf.Abs(rayHits[i].normal.x) < 0.7f) continue;
                var h = rayHits[i];
                Vector4 sc = h.collider ? new Vector4(-100000f, h.collider.bounds.min.y + 0.02f, 100000f, h.collider.bounds.max.y - 0.02f) : UnclippedRect;
                AllocDecal(wallSlots, ref wallCur, "WallSplatter", new Vector3(h.point.x + h.normal.x * 0.02f, h.point.y + 0.14f * mul, origin.z + 0.06f),
                    Quaternion.LookRotation(new Vector3(-h.normal.x, 0f, -0.15f).normalized, Vector3.up),
                    new Vector2(p.WallSplatterScale * 0.85f * mul, p.WallSplatterScale * 1.15f * mul), px, p, seed, isHit ? 6.5f : 12f, isHit ? 2.2f : 3.5f,
                    isHit ? 0.12f : 0.18f, isHit ? 0.70f : 2.6f, dir.x, sc, 0.15f, BloodFluidProfile.Blood);
                break;
            }

            Vector3 tgt = origin + new Vector3(dir.x * Mathf.Lerp(isHit ? 0.30f : 0.45f, isHit ? 0.85f : 1.35f, h1), Mathf.Lerp(isHit ? 0.06f : 0.15f, isHit ? 0.52f : 0.85f, h2), 0f);
            bool fb = !isHit && context.WallProbeFallbackOffsets;
            if (!TryProbeWithFallbacks(tgt.x, tgt.y, origin.x, origin.y, origin.z, dir.x, bMax, fb, out float px0, out float py0, out float wz, out var wn, out var wr, out var clip)) return;
            PlaceBackdrop(px0, py0, origin.z, dir.x, wz, wn, wr, clip, bMax, mul, h1, h2, Hash(seed, 1103515245u, 12345u), px, p, seed ^ 0x51A7u, isHit);
            for (int e = 1; e < maxDeath; e++)
            {
                uint ss = unchecked(seed ^ (0x9E3779B9u * (uint)e));
                float sh1 = Hash(ss, 747796405u, 2891336453u), sh2 = Hash(ss, 277803737u, 1442695041u), sh3 = Hash(ss, 1103515245u, 12345u);
                if (TryProbeWithFallbacks(px0 + dir.x * Mathf.Lerp(0.85f, 1.65f, sh1) * e, py0 + Mathf.Lerp(-0.28f, 0.62f, sh2), origin.x, origin.y, origin.z, dir.x, bMax, fb,
                        out float sx, out float sy, out float swz, out var swn, out var swr, out var sc))
                    PlaceBackdrop(sx, sy, origin.z, dir.x, swz, swn, swr, sc, bMax, mul * Mathf.Lerp(0.58f, 0.76f, sh3), sh1, sh2, sh3, px, p, ss, isHit);
            }
        }

        private void PlaceBackdrop(float tx, float ty, float oz, float dirX, float wz, Vector3 wn, Quaternion wr, Vector4 clip, float maxDist, float mul, float h1, float h2, float h3, Vector2 px, in BloodArtProfile p, uint seed, bool isHit)
        {
            float x = tx + dirX * Mathf.Lerp(0.08f, isHit ? 0.30f : 0.52f, h3), y = ty + Mathf.Lerp(-0.08f, isHit ? 0.25f : 0.44f, h2);
            if (hasLastWall && Vector2.Distance(new Vector2(x, y), lastWallXY) < (isHit ? 0.48f : 0.72f)) { x += (h3 < 0.5f ? -1f : 1f) * Mathf.Lerp(0.38f, 0.72f, h1); y += h2 < 0.5f ? 0.26f : -0.16f; }
            float sw = clip.z - clip.x, sh = clip.w - clip.y;
            float ds = Mathf.Lerp(1f, maxDist > 7.5f ? 0.76f : 0.88f, Mathf.Clamp01(Mathf.Max(0f, wz - oz) / Mathf.Max(6.5f, maxDist)));
            Vector2 sz = new(p.WallSplatterScale * Mathf.Lerp(0.88f, 1.42f, h1) * ds * mul, p.WallSplatterScale * Mathf.Lerp(1.02f, 1.56f, h3) * ds * mul);
            if (sw < sz.x * 0.90f) sz.x = Mathf.Clamp(sz.x, 0.78f, Mathf.Max(0.78f, sw * 1.15f));
            x = Mathf.Clamp(x, clip.x + Mathf.Min(sz.x * 0.34f, sw * 0.42f), clip.z - Mathf.Min(sz.x * 0.34f, sw * 0.42f));
            y = Mathf.Clamp(y, clip.y + Mathf.Min(sz.y * 0.30f, sh * 0.42f), clip.w - Mathf.Min(sz.y * 0.30f, sh * 0.42f));
            lastWallXY = new Vector2(x, y); hasLastWall = true;
            float pz = (wn.z < -0.25f && Mathf.Abs(wn.z) < 0.99999f) ? wz - ((x - tx) * wn.x + (y - ty) * wn.y) / wn.z : wz;
            AllocDecal(wallSlots, ref wallCur, "WallSplatter", new Vector3(x, y, pz) + wn * 0.045f, wr, sz, px, p, seed, isHit ? 6.5f : 12f, isHit ? 2.2f : 3.5f, isHit ? 0.12f : 0.18f, isHit ? 0.70f : 2.6f, dirX, clip, Mathf.Max(0f, pz - oz), BloodFluidProfile.Blood);
        }

        private void TrySpawnFloor(Vector3 origin, Vector2 dir, Vector2 px, in BloodArtProfile p, uint seed, bool isHit)
        {
            if (!TryFindFloor(origin + Vector3.up * 0.2f, isHit ? 2.4f : 4.5f, out var fPt, out var fN)) return;
            if (isHit && !AllowCooldown(recentHitFloor, ((long)Mathf.FloorToInt(fPt.x / 0.65f) << 32) ^ (uint)Mathf.FloorToInt(fPt.y / 0.40f), 0.45f)) return;
            float h1 = Hash(seed, 1664525u, 1013904223u), h2 = Hash(seed, 22695477u, 1u), mul = isHit ? 0.52f : 1f;
            float dirX = Mathf.Abs(dir.x) > 0.1f ? Mathf.Sign(dir.x) : (h1 < 0.5f ? -1f : 1f), pz = origin.z + (h2 - 0.5f) * (isHit ? 0.25f : 0.35f);
            bool offOk = TryFindFloor(new Vector3(fPt.x + dirX * Mathf.Lerp(isHit ? 0.14f : 0.18f, isHit ? 0.46f : 0.65f, h1), fPt.y + 0.25f, pz), 1.2f, out var op, out var on);
            Vector2 sz = new(p.PuddleScale * Mathf.Lerp(0.95f, 1.40f, h1) * mul, p.PuddleScale * Mathf.Lerp(1f, 1.55f, h2) * mul);
            AllocSurface(offOk ? new Vector3(op.x, op.y, pz) : new Vector3(fPt.x, fPt.y, pz), offOk ? on : fN, sz, px, p, seed, isHit ? 6f : 11f, BloodFluidProfile.Blood);
            if (isHit) return;

            float spread = float.IsFinite(context.FloorDepthSpread) ? Mathf.Clamp(context.FloorDepthSpread, 0f, 2.5f) : 0f;
            if (spread > 0.01f)
            {
                for (int s = 0; s < 2; s++)
                {
                    uint ss = unchecked(seed ^ (0x2545F491u * (uint)(s + 1)));
                    float a = Hash(ss, 747796405u, 2891336453u), b = Hash(ss, 277803737u, 1442695041u);
                    var sc = new Vector3(fPt.x + dirX * Mathf.Lerp(0.25f, 0.95f, b) * (s == 0 ? 1f : 0.6f), fPt.y, origin.z + (s == 0 ? -1f : 1f) * spread * Mathf.Lerp(0.55f, 1f, a));
                    if (TryFindFloor(sc + Vector3.up * 0.25f, 1.2f, out var sp, out var sn))
                        AllocSurface(new Vector3(sp.x, sp.y, sc.z), sn, sz * Mathf.Lerp(0.42f, 0.66f, b), px, p, ss, 9f, BloodFluidProfile.Blood);
                }
            }
            for (int si = 0; si < 2; si++)
            {
                float side = si == 0 ? dirX : -dirX;
                for (float d = 0.35f; d <= 1.25f; d += 0.30f)
                    if (!TryFindFloor(new Vector3(fPt.x + side * d, fPt.y + 0.12f, origin.z), 0.38f, out _, out _))
                    { EmitDrip(new Vector3(fPt.x + side * (d - 0.14f), fPt.y - 0.02f, origin.z - 0.04f), 0.28f, px.x, p.StyleId, seed ^ 0x7E57u, BloodFluidProfile.Blood); return; }
            }
        }

        private void TrySpawnCeiling(Vector3 origin, Vector2 dir, Vector2 px, in BloodArtProfile p, uint seed, bool isHit)
        {
            int n = Physics2D.Raycast(origin + Vector3.up * 0.15f, new Vector2((Mathf.Abs(dir.x) > 0.1f ? Mathf.Sign(dir.x) : 0f) * 0.40f, 1f).normalized, terrainFilter, rayHits, isHit ? 2f : 2.8f);
            for (int i = 0; i < n; i++)
            {
                if (rayHits[i].normal.y > -0.55f) continue;
                float h1 = Hash(seed, 2246822519u, 3266489917u), mul = isHit ? 0.48f : 0.78f;
                Vector3 cp = new(rayHits[i].point.x, rayHits[i].point.y, origin.z + (h1 - 0.5f) * 0.20f);
                AllocSurface(cp, rayHits[i].normal, new Vector2(p.PuddleScale * mul * Mathf.Lerp(0.85f, 1.20f, h1), p.PuddleScale * mul * 0.90f), px, p, seed ^ 0xCE17u, isHit ? 5.5f : 10f, BloodFluidProfile.Blood);
                if (!isHit) EmitDrip(cp + Vector3.down * 0.04f, 0.34f, px.x, p.StyleId, seed ^ 0xD819u, BloodFluidProfile.Blood);
                return;
            }
        }

        private void TrySpawnCrowdPuddle(Vector3 pt, Vector3 n, Vector2 px, in BloodArtProfile p, uint seed)
        {
            if (!AllowCooldown(recentCrowd, ((long)Mathf.FloorToInt(pt.x / 0.85f) << 32) ^ (uint)Mathf.FloorToInt(pt.y / 0.40f), 0.95f)) return;
            float h1 = Hash(seed, 747796405u, 2891336453u), h2 = Hash(seed, 277803737u, 1442695041u);
            float cx = pt.x + (h1 - 0.5f) * 0.25f, cz = pt.z + Mathf.Lerp(-0.60f, 0.60f, h2);
            bool ok = TryFindFloor(new Vector3(cx, pt.y + 0.25f, cz), 0.9f, out var op, out var on);
            AllocSurface(ok ? new Vector3(op.x, op.y, cz) : pt, ok ? on : n, new Vector2(p.PuddleScale * Mathf.Lerp(1.15f, 1.78f, h1), p.PuddleScale * Mathf.Lerp(1.18f, 1.88f, h2)), px, p, seed, 12f, BloodFluidProfile.Blood);
        }

        private void AllocSurface(Vector3 pt, Vector3 n, Vector2 sz, Vector2 px, in BloodArtProfile p, uint seed, float hold, BloodFluidProfile fluid)
        {
            Vector3 nn = n.sqrMagnitude > 0.01f ? n.normalized : Vector3.up;
            AllocDecal(floorSlots, ref floorCur, "FloorPuddle", pt + nn * (0.016f + (floorCur % 7) * 0.0014f), Quaternion.FromToRotation(Vector3.up, nn) * Quaternion.Euler(90f, 0f, 0f), sz, px, p, seed, hold, 2.8f, 0.34f, 0f, 0f, UnclippedRect, 0f, fluid);
        }

        private void EmitFootprint(Vector3 footPos, float dirX, Vector2 px, in BloodArtProfile p, float op, uint seed)
        {
            if (!TryFindFloor(footPos + Vector3.up * 0.25f, 0.55f, out var hp, out var hn)) return;
            Vector3 nn = hn.sqrMagnitude > 0.01f ? hn.normalized : Vector3.up;
            AllocDecal(footSlots, ref footCur, "Footprint", hp + nn * (0.018f + (footCur % 5) * 0.0012f), Quaternion.FromToRotation(Vector3.up, nn) * Quaternion.Euler(90f, 0f, 0f),
                new Vector2(Mathf.Max(0.38f, px.x * 6f), Mathf.Max(0.32f, px.y * 5f)), px, p, seed, Mathf.Lerp(2.4f, 4.8f, Mathf.Clamp01(op)), 1.6f, 0.01f, 0f,
                Mathf.Abs(dirX) > 0.05f ? Mathf.Sign(dirX) : 1f, UnclippedRect, 0f, BloodFluidProfile.Blood, oxMul: 0.7f, startAge: 0f);
        }

        private bool UpsertFloorResidueInternal(in BloodFloorResidue state, in BloodArtProfile p)
        {
            int idx = -1;
            for (int i = 0; i < floorSlots.Length; i++)
            {
                if (floorSlots[i].Active && floorSlots[i].LocalId == state.LocalId)
                {
                    idx = i;
                    break;
                }
            }
            if (idx < 0)
            {
                idx = NextSlotPreferUnkeyed(floorSlots, ref floorCur);
            }

            Vector3 nn = state.Normal.sqrMagnitude > 0.01f ? state.Normal.normalized : Vector3.up;
            Vector3 pos = state.Position + nn * (0.016f + (idx % 7) * 0.0014f);
            Quaternion rot = Quaternion.FromToRotation(Vector3.up, nn) * Quaternion.Euler(90f, 0f, 0f);
            ref var s = ref floorSlots[idx];
            if (!s.Renderer)
            {
                var go = MakeGo("FloorPuddle_" + idx, out var mr);
                s.Transform = go.transform;
                s.Renderer = mr;
            }

            s.Transform.SetPositionAndRotation(pos, rot);
            s.Transform.localScale = new Vector3(state.Size.x, state.Size.y, 1f);
            s.LocalId = state.LocalId;
            s.StyleId = p.StyleId;
            s.Age = state.Age;
            s.Hold = state.HoldSeconds;
            s.Fade = state.FadeSeconds;
            s.Ox = p.OxidationSeconds;
            s.Spread = 0.34f;
            s.Drip = 0f;
            s.Seed = 1f + (state.Seed % 997u);
            s.DirX = 0f;
            s.PixelSize = new Vector2(Mathf.Max(0.03f, state.PixelSize.x), Mathf.Max(0.03f, state.PixelSize.y));
            s.QuadSize = state.Size;
            s.ClipRect = UnclippedRect;
            s.WallDepth = 0f;
            s.Pigment = ToVec(state.Fluid.ResolveShaderPigment());
            s.Active = true;
            s.Renderer.enabled = true;
            ApplyDecal(in s);
            enabled = true;
            return true;
        }

        private bool RemoveFloorResidueInternal(uint localId)
        {
            bool removed = false;
            for (int i = 0; i < floorSlots.Length; i++)
            {
                ref var s = ref floorSlots[i];
                if (!s.Active || s.LocalId != localId) continue;
                s.Active = false;
                s.LocalId = 0u;
                if (s.Renderer) s.Renderer.enabled = false;
                removed = true;
            }
            return removed;
        }

        private void AllocDecal(DecalSlot[] arr, ref int cur, string prefix, Vector3 pos, Quaternion rot, Vector2 sz, Vector2 px, in BloodArtProfile p, uint seed,
            float hold, float fade, float spread, float drip, float dirX, Vector4 clip, float wd, BloodFluidProfile fluid, float oxMul = 1f, float startAge = 0.02f)
        {
            int idx = NextSlotPreferUnkeyed(arr, ref cur);
            ref var s = ref arr[idx];
            if (!s.Renderer) { var go = MakeGo(prefix + "_" + idx, out var mr); s.Transform = go.transform; s.Renderer = mr; }
            s.Transform.SetPositionAndRotation(pos, rot); s.Transform.localScale = new Vector3(sz.x, sz.y, 1f);
            s.LocalId = 0u;
            s.StyleId = p.StyleId; s.Age = startAge; s.Hold = hold; s.Fade = fade; s.Ox = p.OxidationSeconds * oxMul; s.Spread = spread; s.Drip = drip;
            s.Seed = 1f + (seed % 997u); s.DirX = Mathf.Clamp(dirX, -1f, 1f);
            s.PixelSize = new Vector2(Mathf.Max(0.03f, px.x), Mathf.Max(0.03f, px.y)); s.QuadSize = sz; s.ClipRect = clip; s.WallDepth = wd;
            s.Pigment = ToVec(fluid.ResolveShaderPigment()); s.Active = true; s.Renderer.enabled = true;
            ApplyDecal(in s); enabled = true;
        }

        private void EmitDrip(Vector3 origin, float hang, float px, int styleId, uint seed, BloodFluidProfile fluid)
        {
            int idx = -1; for (int i = 0; i < MaxDrips; i++) if (!dripSlots[i].Active) { idx = i; break; }
            if (idx < 0) idx = dripCur++ % MaxDrips;
            ref var d = ref dripSlots[idx];
            if (!d.Renderer) { var go = MakeGo("BloodDrip_" + idx, out var mr); d.Transform = go.transform; d.Renderer = mr; }
            d.Pos = origin; d.VelY = 0f; d.Hang = hang; d.Age = 0f; d.PixelSize = Mathf.Max(0.045f, px); d.StyleId = styleId; d.Seed = seed; d.Fluid = fluid; d.Active = true;
            d.Transform.SetPositionAndRotation(origin, Quaternion.identity); d.Transform.localScale = new Vector3(d.PixelSize * 1.85f, d.PixelSize * 2.55f, 1f);
            d.Renderer.enabled = true; ApplyDrip(in d); enabled = true;
        }

        private void LateUpdate() => Advance(context?.DeltaTime != null ? context.DeltaTime() : Time.deltaTime);

        public void Advance(float dt)
        {
            dt = float.IsFinite(dt) && dt > 0f ? Mathf.Min(dt, 0.05f) : 0f;
            if (AdvanceDrips(dt) + AdvanceArr(floorSlots, dt) + AdvanceArr(wallSlots, dt) + AdvanceArr(footSlots, dt) == 0) enabled = false;
        }

        private int AdvanceArr(DecalSlot[] arr, float dt)
        {
            int alive = 0, f = Time.frameCount;
            for (int i = 0; i < arr.Length; i++)
            {
                ref var s = ref arr[i]; if (!s.Active) continue;
                s.Age += dt;
                if (s.Age >= s.Hold + s.Fade) { s.Active = false; s.LocalId = 0u; if (s.Renderer) s.Renderer.enabled = false; continue; }
                if (s.Age <= s.Spread + 0.06f || (s.Age > s.Hold && ((f + i) & 1) == 0) ||
                    (((s.Ox > 0.01f && s.Age <= 0.45f + s.Ox) || (s.Drip > 0.01f && s.Age <= 0.22f + s.Drip)) && ((f + i) & 3) == 0)) ApplyDecal(in s);
                alive++;
            }
            return alive;
        }

        private int AdvanceDrips(float dt)
        {
            int alive = 0;
            for (int i = 0; i < MaxDrips; i++)
            {
                ref var d = ref dripSlots[i]; if (!d.Active) continue;
                d.Age += dt; if (d.Age > 2.4f) { d.Active = false; if (d.Renderer) d.Renderer.enabled = false; continue; }
                if (d.Hang > 0f)
                {
                    d.Hang -= dt; float sw = Mathf.Clamp01(1f - d.Hang / 0.28f);
                    d.Transform.position = d.Pos + Vector3.down * (sw * d.PixelSize * 0.9f);
                    d.Transform.localScale = new Vector3(d.PixelSize * (1.6f + sw * 0.5f), d.PixelSize * (2.1f + sw * 1.1f), 1f);
                }
                else
                {
                    d.VelY -= 16f * dt; float stepY = -d.VelY * dt;
                    if (stepY > 0.001f && TryFindFloor(d.Pos, stepY + d.PixelSize, out var hp, out var hn))
                    {
                        float ms = Mathf.Max(0.24f, d.PixelSize * 4.2f);
                        AllocSurface(new Vector3(hp.x, hp.y, d.Pos.z), hn, new Vector2(ms, ms), Vector2.one * d.PixelSize, BloodArtProfile.For((BloodArtDirection)d.StyleId), d.Seed, 4.5f, d.Fluid);
                        d.Active = false; if (d.Renderer) d.Renderer.enabled = false; continue;
                    }
                    d.Pos.y -= stepY; d.Transform.position = d.Pos;
                    d.Transform.localScale = new Vector3(d.PixelSize * 1.65f, d.PixelSize * Mathf.Clamp(2.3f + Mathf.Abs(d.VelY) * 0.22f, 2.3f, 4.2f), 1f);
                }
                ApplyDrip(in d); alive++;
            }
            return alive;
        }

        private void ApplyDecal(in DecalSlot s)
        {
            float sp = s.Spread > 0.001f ? Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(s.Age / s.Spread)) : 1f;
            float ox = s.Ox > 0.01f ? Mathf.Clamp01((s.Age - 0.35f) / s.Ox) : 0f;
            float fd = s.Age <= s.Hold ? 1f : 1f - Mathf.Clamp01((s.Age - s.Hold) / Mathf.Max(0.01f, s.Fade));
            float dr = s.Drip > 0.01f ? Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((s.Age - 0.14f) / s.Drip)) : 0f;
            float fe = context != null && float.IsFinite(context.WallDepthFadeEnd) ? Mathf.Clamp(context.WallDepthFadeEnd, 2.5f, 30f) : 5.6f;
            block.Clear();
            block.SetVector(PixelWorldSizeId, new Vector4(s.PixelSize.x, s.PixelSize.y, 0f, 0f));
            block.SetVector(DecalParamsId, new Vector4(s.Kind, s.Seed, s.StyleId, sp));
            block.SetVector(DecalTimingId, new Vector4(ox, fd, dr, s.DirX));
            block.SetVector(QuadSizeId, new Vector4(s.QuadSize.x, s.QuadSize.y, 0f, 0f));
            block.SetVector(WallClipRectId, s.ClipRect);
            block.SetVector(WallDepthParamsId, new Vector4(s.WallDepth, s.Kind == 1 ? Mathf.Clamp01(s.WallDepth / Mathf.Max(5.5f, fe)) : 0f, PalOverride(), fe));
            block.SetVector(PigmentColorId, s.Pigment);
            s.Renderer.SetPropertyBlock(block);
        }

        private void ApplyDrip(in FallingDrip d)
        {
            var sc = d.Transform.localScale; block.Clear();
            block.SetVector(PixelWorldSizeId, new Vector4(d.PixelSize * 0.65f, d.PixelSize * 0.65f, 0f, 0f));
            block.SetVector(DecalParamsId, new Vector4(3f, 1f + (d.Seed % 971u), d.StyleId, 1f));
            block.SetVector(DecalTimingId, new Vector4(0f, 1f, 0f, 0f));
            block.SetVector(QuadSizeId, new Vector4(sc.x, sc.y, 0f, 0f));
            block.SetVector(WallClipRectId, UnclippedRect);
            block.SetVector(WallDepthParamsId, new Vector4(0f, 0f, PalOverride(), 0f));
            block.SetVector(PigmentColorId, ToVec(d.Fluid.ResolveShaderPigment()));
            d.Renderer.SetPropertyBlock(block);
        }

        private bool TryFindFloor(Vector3 origin, float maxDist, out Vector3 pt, out Vector3 n)
        {
            pt = default; n = Vector3.up;
            int cnt = Physics2D.Raycast(origin, Vector2.down, terrainFilter, rayHits, maxDist);
            for (int i = 0; i < cnt; i++)
                if (rayHits[i].normal.y > 0.55f) { pt = new Vector3(rayHits[i].point.x, rayHits[i].point.y, origin.z); n = new Vector3(rayHits[i].normal.x, rayHits[i].normal.y, 0f).normalized; return true; }
            int m3 = context != null ? context.TerrainMask : ~0;
            if (m3 != 0 && Physics.Raycast(origin, Vector3.down, out var h3, maxDist, m3, QueryTriggerInteraction.Ignore) && h3.normal.y > 0.55f)
            { pt = h3.point; n = h3.normal.sqrMagnitude > 0.001f ? h3.normal.normalized : Vector3.up; return true; }
            return false;
        }

        private GameObject MakeGo(string name, out MeshRenderer mr)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.DontSave }; go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = quad; mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterial = decalMat;
            mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveShadows = false; mr.lightProbeUsage = LightProbeUsage.Off; mr.reflectionProbeUsage = ReflectionProbeUsage.Off; mr.enabled = false;
            return go;
        }

        private void RefreshAllPalettes()
        {
            foreach (var arr in new[] { floorSlots, wallSlots, footSlots }) for (int i = 0; i < arr.Length; i++) if (arr[i].Active && arr[i].Renderer) ApplyDecal(in arr[i]);
            for (int i = 0; i < MaxDrips; i++) if (dripSlots[i].Active && dripSlots[i].Renderer) ApplyDrip(in dripSlots[i]);
        }

        private bool AllowCooldown(Dictionary<long, float> map, long key, float cd)
        {
            float now = Time.time;
            if (map.TryGetValue(key, out float last) && now - last < cd) return false;
            if (map.Count >= 64) { expiredScratch.Clear(); foreach (var kv in map) if (now - kv.Value >= cd) expiredScratch.Add(kv.Key); for (int i = 0; i < expiredScratch.Count; i++) map.Remove(expiredScratch[i]); if (map.Count >= 128) map.Clear(); }
            map[key] = now; return true;
        }

        private float PalOverride() => context != null ? (context.UseInkPalette ? 1f : -1f) : 0f;
        private static float Hash(uint s, uint m, uint a) => (unchecked(s * m + a) >> 16) / 65535f;
        private static Vector4 ToVec(Color c) => new(c.r, c.g, c.b, c.a);
        private static int CountActive(DecalSlot[] arr) { int n = 0; for (int i = 0; i < arr.Length; i++) if (arr[i].Active) n++; return n; }
        private static int CountKeyedActive(DecalSlot[] arr) { int n = 0; for (int i = 0; i < arr.Length; i++) if (arr[i].Active && arr[i].LocalId != 0u) n++; return n; }
        private int CountActiveDrips() { int n = 0; for (int i = 0; i < MaxDrips; i++) if (dripSlots[i].Active) n++; return n; }
        private static int NextSlot(DecalSlot[] arr, ref int cur) { for (int i = 0; i < arr.Length; i++) if (!arr[i].Active) return i; int i2 = cur; cur = (cur + 1) % arr.Length; return i2; }
        private static int NextSlotPreferUnkeyed(DecalSlot[] arr, ref int cur)
        {
            for (int i = 0; i < arr.Length; i++) if (!arr[i].Active) return i;
            for (int step = 0; step < arr.Length; step++)
            {
                int candidate = (cur + step) % arr.Length;
                if (arr[candidate].LocalId == 0u)
                {
                    cur = (candidate + 1) % arr.Length;
                    return candidate;
                }
            }
            return NextSlot(arr, ref cur);
        }

        private static Mesh BuildQuad()
        {
            var m = new Mesh { name = "ZeroEngineBloodDecalQuad", hideFlags = HideFlags.HideAndDontSave,
                vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(0.5f, -0.5f), new Vector3(0.5f, 0.5f), new Vector3(-0.5f, 0.5f) },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up }, normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back },
                colors = new[] { Color.white, Color.white, Color.white, Color.white }, triangles = new[] { 0, 2, 1, 0, 3, 2 } };
            m.RecalculateBounds(); return m;
        }

        private void OnDisable()
        {
            if (disposing) return;
            foreach (var arr in new[] { floorSlots, wallSlots, footSlots }) for (int i = 0; i < arr.Length; i++) { arr[i].Active = false; arr[i].LocalId = 0u; if (arr[i].Renderer) arr[i].Renderer.enabled = false; }
            for (int i = 0; i < MaxDrips; i++) { dripSlots[i].Active = false; if (dripSlots[i].Renderer) dripSlots[i].Renderer.enabled = false; }
            recentCrowd.Clear(); recentHitFloor.Clear(); hasLastWall = false; enabled = false;
        }

        private void DisposeRes() { if (decalMat) BloodVisualResources.DestroyOwned(decalMat); if (quad) BloodVisualResources.DestroyOwned(quad); decalMat = null; quad = null; }
        private void OnDestroy() { disposing = true; if (context != null && context.WorldSplatters == this) context.WorldSplatters = null; DisposeRes(); }
    }
}
