using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render
{
    /// <summary>A bounded, caller-clocked fracture of one copied visible pose; never retains the actor.</summary>
    public sealed class IceShellFragments : IDisposable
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
                Valid = !float.IsNaN(y) && !float.IsInfinity(y) && Normal.y > .25f;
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
                Valid = !float.IsNaN(point.x) && !float.IsInfinity(point.x) &&
                        !float.IsNaN(point.y) && !float.IsInfinity(point.y) &&
                        !float.IsNaN(point.z) && !float.IsInfinity(point.z) && Normal.y > .25f;
            }
        }
        public delegate bool FloorProbe(float worldX, float startY, out GroundSurface surface);
        public delegate bool WallProbe(Vector2 origin, float directionX, float maxDistance, out float hitX);
        public delegate bool FloorProbe3D(Vector3 worldOrigin, out GroundSurface3D surface);
        public delegate bool WallProbe3D(Vector3 worldOrigin, Vector3 direction, float maxDistance, out Vector3 hitPoint);

        public const int MaximumPieces = 32;
        public const int MaximumVertices = 30000;
        public const float MaximumDuration = 4f;
        private const float Gravity = 16.6f;
        private const float AirDrag = 1.38f;
        private const float GroundDrag = 5.2f;
        private const float LingerGroundDrag = 5.8f;
        private const float SpinDecay = 3.6f;
        private const float WallRestitution = .40f;

        private readonly MeshFilter filter;
        private readonly MeshRenderer renderer;
        private readonly Material template;
        private readonly Mesh mesh;
        private readonly MaterialPropertyBlock properties = new();
        private readonly List<Vector3> rest = new(), positions = new(), normals = new();
        private readonly List<Vector2> uvs = new(), edges = new(), restDirs = new(), liveDirs = new();
        private readonly List<Color> colors = new();
        private readonly List<Piece> pieces = new();
        private readonly List<Vector2> sites = new();
        private readonly List<Texture> textures = new();
        private readonly List<List<int>> indices = new();
        private readonly List<ClipVertex> first = new(12), second = new(12);
        private readonly List<Vector3> rotatedRelScratch = new(64);
        private float lifetime, lastElapsed = -1f;
        private bool lingerMode;
        private bool useCustomPlane;
        private Vector3 planeOrigin;
        private Vector3 planeRight = Vector3.right;
        private Vector3 planeForward = Vector3.forward;
        private Quaternion planeRotation = Quaternion.identity;
        private float planeDepthOffset;
        private int installedSlots;
        private bool disposed;
        public int PieceCount => pieces.Count;
        public bool IsVisible => renderer && renderer.enabled;

        private struct ClipVertex
        {
            public Vector3 Point;
            public Vector2 Uv;
            public ClipVertex(Vector3 point, Vector2 uv) { Point = point; Uv = uv; }
        }
        private struct Triangle { public ClipVertex A, B, C; public int Texture; }
        private struct Piece
        {
            public int Start, End;
            public Vector3 Centre, Velocity, CrackOffset, RestNormal;
            public float ChipSnow;
            public float Delay, CrackSpinZ, WobbleX, WobbleY, SpinZ, Seed, FloorPlane, FloorY, FloorAnchorX, FloorTanSlope, Restitution;
            public float SlopeAngle, SlopeSlide, WallSigned, FlatTargetZ, MeltStartSec, MeltEndSec;
            public bool HasFloor, HasWall;
        }

        public IceShellFragments(MeshFilter filter, MeshRenderer renderer)
        {
            this.filter = filter ? filter : throw new ArgumentNullException(nameof(filter));
            this.renderer = renderer ? renderer : throw new ArgumentNullException(nameof(renderer));
            template = renderer.sharedMaterial;
            mesh = new Mesh { name = "IceShellFragmentsRuntime", hideFlags = HideFlags.HideAndDontSave };
            mesh.MarkDynamic();
            Clear();
        }

        public static FloorProbe3D CreatePhysics3DFloorProbe(int layerMask = Physics.DefaultRaycastLayers,
            float maxDistance = 12f, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.Ignore)
        {
            var hits = new RaycastHit[4];
            float dist = Finite(maxDistance) && maxDistance > 0f ? maxDistance : 12f;
            return (Vector3 worldOrigin, out GroundSurface3D surface) =>
            {
                surface = default;
                if (!FinitePoint(worldOrigin)) return false;
                int count = Physics.RaycastNonAlloc(worldOrigin, Vector3.down, hits, dist, layerMask, triggerInteraction);
                float bestDist = float.MaxValue;
                int bestIdx = -1;
                for (int i = 0; i < count; i++)
                {
                    var hit = hits[i];
                    if (!hit.collider || hit.normal.y <= .25f) continue;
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
                if (!FinitePoint(worldOrigin) || direction.sqrMagnitude <= 1e-6f || !Finite(maxDistance) || maxDistance <= .01f)
                    return false;
                Vector3 dir = direction.normalized;
                int count = Physics.RaycastNonAlloc(worldOrigin, dir, hits, maxDistance, layerMask, triggerInteraction);
                float bestDist = float.MaxValue;
                int bestIdx = -1;
                for (int i = 0; i < count; i++)
                {
                    var hit = hits[i];
                    if (!hit.collider || hit.distance <= 0f || Mathf.Abs(hit.normal.y) > .55f) continue;
                    if (hit.distance < bestDist) { bestDist = hit.distance; bestIdx = i; }
                }
                if (bestIdx < 0) return false;
                hitPoint = hits[bestIdx].point;
                return true;
            };
        }

        public bool Capture(Renderer body, int requestedPieces, float duration, Vector2 impact)
            => Capture(body, requestedPieces, duration, impact, null, null, false);

        /// <summary>Captures a 3D / HD-2D rotated billboard or sprite pose in its facing plane with 3D terrain probing.</summary>
        public bool Capture3D(Renderer body, int requestedPieces, float duration, Vector3 impact,
            FloorProbe3D floorProbe3D = null, WallProbe3D wallProbe3D = null, bool groundLinger = false, float depthOffset = 0.015f)
        {
            if (disposed || !filter || !renderer || !body || !FinitePoint(impact)) return false;
            Vector3 bodyFwd = body.transform.forward.sqrMagnitude > 1e-6f ? body.transform.forward.normalized : Vector3.forward;
            Vector3 bodyUp = body.transform.up.sqrMagnitude > 1e-6f ? body.transform.up.normalized : Vector3.up;
            Vector3 rawRight = Vector3.Cross(bodyUp, bodyFwd);
            Vector3 horizRight = new(rawRight.x, 0f, rawRight.z);
            Vector3 pRight = horizRight.sqrMagnitude > 1e-6f ? horizRight.normalized : Vector3.right;
            Vector3 pFwd = Vector3.Cross(Vector3.up, pRight).normalized;
            Vector3 pOrigin = new(body.bounds.center.x, 0f, body.bounds.center.z);
            float pDepth = Finite(depthOffset) && depthOffset > 0f ? depthOffset : 0f;

            FloorProbe adaptedFloor = null;
            if (floorProbe3D != null)
            {
                adaptedFloor = (float u, float startY, out GroundSurface surface) =>
                {
                    surface = default;
                    Vector3 probeWorld = pOrigin + pRight * u + Vector3.up * startY;
                    if (!floorProbe3D(probeWorld, out var surf3D) || !surf3D.Valid) return false;
                    var projectedNormal = new Vector2(Vector3.Dot(surf3D.Normal, pRight), surf3D.Normal.y);
                    surface = new GroundSurface(surf3D.Point.y, projectedNormal);
                    return surface.Valid;
                };
            }
            WallProbe adaptedWall = null;
            if (wallProbe3D != null)
            {
                adaptedWall = (Vector2 origin2D, float dirX, float maxDist, out float hitU) =>
                {
                    hitU = 0f;
                    Vector3 probeWorld = pOrigin + pRight * origin2D.x + Vector3.up * origin2D.y;
                    if (!wallProbe3D(probeWorld, pRight * Mathf.Sign(dirX), maxDist, out var hitPt) || !FinitePoint(hitPt))
                        return false;
                    hitU = Vector3.Dot(hitPt - pOrigin, pRight);
                    return Finite(hitU);
                };
            }

            Vector2 impactPlane = new(Vector3.Dot(impact - pOrigin, pRight), impact.y);
            return CaptureInternal(body, requestedPieces, duration, impactPlane, adaptedFloor, adaptedWall, groundLinger,
                true, pOrigin, pRight, pFwd, pDepth);
        }

        public bool Capture(Renderer body, int requestedPieces, float duration, Vector2 impact,
            FloorProbe floorProbe, WallProbe wallProbe = null, bool groundLinger = false)
            => CaptureInternal(body, requestedPieces, duration, impact, floorProbe, wallProbe, groundLinger,
                false, Vector3.zero, Vector3.right, Vector3.forward, 0f);

        private bool CaptureInternal(Renderer body, int requestedPieces, float duration, Vector2 impact,
            FloorProbe floorProbe, WallProbe wallProbe, bool groundLinger,
            bool customPlane, Vector3 pOrigin, Vector3 pRight, Vector3 pForward, float pDepthOffset)
        {
            if (disposed || !filter || !renderer) return false;
            Clear();
            useCustomPlane = customPlane;
            planeOrigin = pOrigin;
            planeRight = pRight;
            planeForward = pForward;
            planeRotation = customPlane ? Quaternion.LookRotation(pForward, Vector3.up) : Quaternion.identity;
            planeDepthOffset = pDepthOffset;
            if (!body || !body.enabled || !body.gameObject.activeInHierarchy || !template ||
                !Finite(duration) || duration <= 0f || !Finite(impact.x) || !Finite(impact.y) ||
                !HasInvertibleTransform(filter.transform)) return false;
            var bounds = body.bounds;
            if (!Finite(bounds.size.x) || !Finite(bounds.size.y) || bounds.size.y <= .0001f ||
                (!customPlane && bounds.size.x <= .0001f) ||
                (customPlane && bounds.size.x <= .0001f && bounds.size.z <= .0001f)) return false;
            using var snapshot = new RenderPoseSnapshot();
            if (!snapshot.TryCapture(body, body.transform) || snapshot.Layers.Count == 0) return false;

            const int maxTriangles = 2048;
            int estimatedTriangles = 0;
            foreach (var layer in snapshot.Layers)
            {
                if (layer.Sprite)
                {
                    estimatedTriangles += layer.Sprite.triangles.Length / 3;
                }
                else if (layer.Mesh)
                {
                    if (!layer.Mesh.isReadable) { Clear(); return false; }
                    for (int sub = 0; sub < layer.Mesh.subMeshCount; sub++)
                    {
                        if (layer.Mesh.GetTopology(sub) != MeshTopology.Triangles) { Clear(); return false; }
                        estimatedTriangles += (int)(layer.Mesh.GetIndexCount(sub) / 3u);
                        if (estimatedTriangles > maxTriangles) { Clear(); return false; }
                    }
                }
                if (estimatedTriangles > maxTriangles) { Clear(); return false; }
            }
            if (estimatedTriangles == 0) { Clear(); return false; }

            var triangles = new List<Triangle>(estimatedTriangles);
            Vector2 triMin = new(float.MaxValue, float.MaxValue);
            Vector2 triMax = new(float.MinValue, float.MinValue);
            bool anyFullRectSprite = false;

            foreach (var layer in snapshot.Layers)
            {
                var matrix = body.transform.localToWorldMatrix * Matrix4x4.TRS(layer.Position, layer.Rotation, layer.Scale);
                if (layer.Sprite)
                {
                    var sprite = layer.Sprite;
                    var points = sprite.vertices; var uv = sprite.uv; var ids = sprite.triangles;
                    if (points.Length != uv.Length) { Clear(); return false; }
                    if (points.Length == 4 && ids.Length == 6) anyFullRectSprite = true;
                    int texture = TextureIndex(sprite.texture);
                    for (int i = 0; i + 2 < ids.Length; i += 3)
                    {
                        ClipVertex Vertex(int id)
                        {
                            var p = points[id]; p.x *= layer.FlipX ? -1 : 1; p.y *= layer.FlipY ? -1 : 1;
                            var wp = WorldToPlane(matrix.MultiplyPoint3x4(p));
                            if (wp.x < triMin.x) triMin.x = wp.x;
                            if (wp.y < triMin.y) triMin.y = wp.y;
                            if (wp.x > triMax.x) triMax.x = wp.x;
                            if (wp.y > triMax.y) triMax.y = wp.y;
                            return new ClipVertex(wp, uv[id]);
                        }
                        triangles.Add(new Triangle { A = Vertex(ids[i]), B = Vertex(ids[i + 1]), C = Vertex(ids[i + 2]), Texture = texture });
                    }
                }
                else if (layer.Mesh)
                {
                    var points = layer.Mesh.vertices; var uv = layer.Mesh.uv;
                    if (points.Length != uv.Length) { Clear(); return false; }
                    bool hasTextures = layer.Textures != null && layer.Textures.Count > 0;
                    for (int sub = 0; sub < layer.Mesh.subMeshCount; sub++)
                    {
                        Texture subTex = hasTextures ? layer.Textures[Mathf.Min(sub, layer.Textures.Count - 1)] : null;
                        int texture = TextureIndex(subTex);
                        var ids = layer.Mesh.GetTriangles(sub);
                        ClipVertex Vertex(int id)
                        {
                            var wp = WorldToPlane(matrix.MultiplyPoint3x4(points[id]));
                            if (wp.x < triMin.x) triMin.x = wp.x;
                            if (wp.y < triMin.y) triMin.y = wp.y;
                            if (wp.x > triMax.x) triMax.x = wp.x;
                            if (wp.y > triMax.y) triMax.y = wp.y;
                            return new ClipVertex(wp, uv[id]);
                        }
                        for (int i = 0; i + 2 < ids.Length; i += 3)
                            triangles.Add(new Triangle { A = Vertex(ids[i]), B = Vertex(ids[i + 1]), C = Vertex(ids[i + 2]), Texture = texture });
                    }
                }
            }

            // Unsupported/over-complex art falls back to the caller's fine burst.
            if (triangles.Count == 0 || triangles.Count > maxTriangles) { Clear(); return false; }
            foreach (var triangle in triangles)
                if (!FiniteVertex(triangle.A) || !FiniteVertex(triangle.B) || !FiniteVertex(triangle.C))
                { Clear(); return false; }

            Vector2 spanVec = Vector2.Max(triMax - triMin, new Vector2(.01f, .01f));
            Vector2 triCenter = (triMin + triMax) * .5f;
            float spanMag = Mathf.Max(spanVec.magnitude, .01f);
            float clampedDuration = Mathf.Clamp(duration, .15f, MaximumDuration);

            // Stratified hex-jittered fracture grid produces uniform, chunky pixel-ice blocks
            // across head, torso, and limbs instead of giant slabs or skinny razor slivers.
            int count = Mathf.Clamp(requestedPieces, 4, MaximumPieces);
            float coreScaleX = anyFullRectSprite ? .41f : .46f;
            float coreScaleY = anyFullRectSprite ? .45f : .48f;
            Vector2 halfExt = new(spanVec.x * coreScaleX, spanVec.y * coreScaleY);
            Vector2 focus = new(
                Mathf.Clamp(Mathf.Lerp(triCenter.x, impact.x, .30f), triCenter.x - halfExt.x * .38f, triCenter.x + halfExt.x * .38f),
                Mathf.Clamp(Mathf.Lerp(triCenter.y, impact.y, .30f), triCenter.y - halfExt.y * .38f, triCenter.y + halfExt.y * .38f));

            // Shift triangles into triCenter-relative coordinates before Voronoi clipping so results are
            // bit-for-bit translation-invariant even far from world origin (no float32 ULP drift).
            Vector3 triOrigin3 = new(triCenter.x, triCenter.y, 0f);
            for (int i = 0; i < triangles.Count; i++)
            {
                var tr = triangles[i];
                tr.A.Point -= triOrigin3;
                tr.B.Point -= triOrigin3;
                tr.C.Point -= triOrigin3;
                triangles[i] = tr;
            }
            Vector2 localMin = triMin - triCenter;
            Vector2 localMax = triMax - triCenter;
            Vector2 localFocus = focus - triCenter;

            BuildChunkyIceSites(count, Vector2.zero, localFocus, halfExt, localMin, localMax);

            float expectedCellArea = (spanVec.x * spanVec.y) / Mathf.Max(sites.Count, 1);
            float minPieceArea = expectedCellArea * .038f;
            float baseImpulse = Mathf.Clamp(Mathf.Sqrt(spanVec.x * spanVec.y) * 1.38f, 2.2f, 4.9f);
            float defaultFloorPlane = triMin.y;
            if (floorProbe != null && floorProbe(triCenter.x, triMin.y + .35f, out var centerFloor) && centerFloor.Valid)
                defaultFloorPlane = Mathf.Min(centerFloor.Y, triMin.y + .06f);
            Vector2 hitDelta = triCenter - impact;
            float hitDirX = Mathf.Abs(hitDelta.x) > .02f ? Mathf.Sign(hitDelta.x) : 1f;

            var texIndexCounts = new int[indices.Count];
            for (int cell = 0; cell < sites.Count; cell++)
            {
                int start = rest.Count;
                for (int tIdx = 0; tIdx < indices.Count; tIdx++) texIndexCounts[tIdx] = indices[tIdx].Count;
                float pieceArea = 0f;

                foreach (var triangle in triangles)
                {
                    first.Clear(); first.Add(triangle.A); first.Add(triangle.B); first.Add(triangle.C);
                    Vector2 site = sites[cell];
                    for (int other = 0; other < sites.Count && first.Count > 0; other++)
                    {
                        if (other == cell) continue;
                        var normal = sites[other] - site;
                        float n2 = normal.sqrMagnitude;
                        if (n2 < .00000001f) continue;
                        Clip(site, normal, n2 * .5f);
                    }
                    if (first.Count < 3) continue;
                    var middle = new ClipVertex();
                    foreach (var point in first) { middle.Point += point.Point; middle.Uv += point.Uv; }
                    middle.Point /= first.Count; middle.Uv /= first.Count;
                    for (int i = 0; i < first.Count; i++)
                    {
                        var next = first[(i + 1) % first.Count];
                        Vector3 cross = Vector3.Cross(first[i].Point - middle.Point, next.Point - middle.Point);
                        if (cross.sqrMagnitude < .0000000001f) continue;
                        if (rest.Count + 3 > MaximumVertices) { Clear(); return false; }
                        pieceArea += .5f * cross.magnitude;
                        Add(middle, cell, triangle.Texture, spanMag, triOrigin3);
                        Add(first[i], cell, triangle.Texture, spanMag, triOrigin3);
                        Add(next, cell, triangle.Texture, spanMag, triOrigin3);
                    }
                }

                if (rest.Count == start) continue;

                // Compute centroid, extent, and 2D PCA principal axis so each chunk settles flat on its broad side.
                var centre = Vector3.zero;
                for (int i = start; i < rest.Count; i++) centre += rest[i];
                int vertCount = rest.Count - start;
                centre /= vertCount;

                float maxRad = .01f;
                float cxx = 0f, cyy = 0f, cxy = 0f;
                for (int i = start; i < rest.Count; i++)
                {
                    Vector2 rel = (Vector2)(rest[i] - centre);
                    float r = rel.magnitude;
                    if (r > maxRad) maxRad = r;
                    cxx += rel.x * rel.x;
                    cyy += rel.y * rel.y;
                    cxy += rel.x * rel.y;
                }
                cxx /= vertCount; cyy /= vertCount; cxy /= vertCount;
                float trace = cxx + cyy;
                float covDiff = cxx - cyy;
                float covDisc = Mathf.Sqrt(covDiff * covDiff + 4f * cxy * cxy);
                float lamMax = .5f * (trace + covDisc);
                float lamMin = Mathf.Max(0f, .5f * (trace - covDisc));
                float aspectRatio = Mathf.Sqrt(lamMax / Mathf.Max(lamMin, 1e-6f));

                // Discard degenerate razor-thin perimeter slivers on complex meshes while preserving small-mesh contracts.
                int remainingCells = sites.Count - 1 - cell;
                bool canDropSliver = sites.Count > 8 && (pieces.Count + remainingCells >= 4);
                if (canDropSliver && (pieceArea < minPieceArea || (aspectRatio > 5.0f && pieceArea < expectedCellArea * .22f)))
                {
                    RollbackCell(start, texIndexCounts);
                    continue;
                }

                float majorAxisRad = covDisc > 1e-7f ? .5f * Mathf.Atan2(2f * cxy, covDiff) : 0f;
                float majorAxisDeg = majorAxisRad * Mathf.Rad2Deg;
                // True minor half-thickness perpendicular to the broad resting face.
                float cosM = Mathf.Cos(majorAxisRad), sinM = Mathf.Sin(majorAxisRad);
                float maxMinor = .015f;
                for (int i = start; i < rest.Count; i++)
                {
                    Vector2 rel = (Vector2)(rest[i] - centre);
                    float minor = Mathf.Abs(-sinM * rel.x + cosM * rel.y);
                    if (minor > maxMinor) maxMinor = minor;
                }

                float invRad = 1f / maxRad;
                float sizeNorm = Mathf.Clamp01(maxRad / Mathf.Max(spanMag * .16f, .01f));
                float halfH = Mathf.Clamp(maxMinor * .82f, .02f, .16f);

                float s0 = Hash(cell * 19 + 3);
                float s1 = Hash(cell * 31 + 7);
                float s2 = Hash(cell * 43 + 11);

                // Encode per-chunk radial bevel vector and crisp frostiness (smaller chips read frostier).
                float chipSnow = Mathf.Clamp01((1f - sizeNorm) * .62f + Hash(cell * 17 + 9) * .38f);
                Color initColor = new(chipSnow, 0f, 1f, 1f);
                for (int i = start; i < rest.Count; i++)
                {
                    Vector2 d2 = (Vector2)(rest[i] - centre) * invRad;
                    restDirs[i] = d2;
                    liveDirs[i] = d2;
                    colors[i] = initColor;
                }

                Vector2 fromFocus = (Vector2)centre - focus;
                float distNorm = Mathf.Clamp01(fromFocus.magnitude / Mathf.Max(spanMag * .62f, .01f));
                float heightNorm = Mathf.Clamp01((centre.y - triMin.y) / Mathf.Max(spanVec.y, .01f));
                Vector2 outward = fromFocus.sqrMagnitude > .0001f
                    ? fromFocus.normalized
                    : new Vector2(Mathf.Cos(s0 * Mathf.PI * 2f), Mathf.Sin(s0 * Mathf.PI * 2f));

                // Snappy outward brittle scatter: wider lateral throw, less vertical pile-up at the feet.
                float radialSpeed = Mathf.Lerp(1.20f, .76f, distNorm) * (.78f + s1 * .44f);
                float vx = (outward.x * .96f + hitDirX * (.28f - distNorm * .10f) + (s2 - .5f) * .48f) * baseImpulse * radialSpeed;
                float vy = (outward.y * .36f + Mathf.Lerp(.34f, .62f, heightNorm) + s0 * .34f) * baseImpulse * (.64f + s2 * .32f);

                // Crisp fracture-seam micro-separation right before chunks burst apart.
                float delay = .006f + distNorm * .036f + s2 * .009f;
                Vector3 crackOffset = new(outward.x * (.022f + (1f - distNorm) * .018f), outward.y * (.018f + (1f - distNorm) * .014f), 0f);

                Vector3 restNormal = new Vector3((s0 - .5f) * .42f, (s1 - .5f) * .42f, 1f).normalized;
                for (int i = start; i < rest.Count; i++) normals[i] = restNormal;

                float spinBoost = Mathf.Lerp(1.18f, .66f, distNorm) * Mathf.Lerp(1.22f, .74f, sizeNorm);
                float crackSpinZ = (s0 - .5f) * 4.2f;
                float spinZ = (s0 - .5f) * 380f * spinBoost;
                Vector3 startPos = centre + crackOffset;
                float pieceFloor = defaultFloorPlane;
                bool pieceHasFloor = floorProbe == null;
                float floorAnchorX = startPos.x;
                float floorTanSlope = 0f;
                float slopeAngle = 0f;
                float slopeSlide = 0f;
                bool hasWall = false;
                float wallSigned = 0f;
                float horizPad = Mathf.Clamp(maxRad * .85f, .04f, .75f);

                if (wallProbe != null && Mathf.Abs(vx) > .15f)
                {
                    float maxAirDx = Mathf.Abs(vx) / AirDrag;
                    float dirX = Mathf.Sign(vx);
                    if (wallProbe(new Vector2(startPos.x, startPos.y), dirX, maxAirDx + horizPad, out float hitX) && Finite(hitX))
                    {
                        float clearance = (hitX - startPos.x) * dirX - horizPad;
                        if (clearance > .01f && clearance < maxAirDx)
                        {
                            hasWall = true;
                            wallSigned = clearance * dirX;
                        }
                    }
                }

                if (floorProbe != null)
                {
                    float approxDrop = Mathf.Max(0f, startPos.y - (defaultFloorPlane + halfH));
                    float approxHitT = (vy + Mathf.Sqrt(vy * vy + 2f * Gravity * approxDrop)) / Gravity;
                    float rawLandDx = vx * (1f - Mathf.Exp(-AirDrag * approxHitT)) / AirDrag;
                    if (hasWall && Mathf.Abs(rawLandDx) > Mathf.Abs(wallSigned))
                        rawLandDx = wallSigned - (rawLandDx - wallSigned) * WallRestitution;
                    float landX = startPos.x + rawLandDx;
                    float probeStartY = Mathf.Max(startPos.y + .25f, triMin.y + .45f);
                    if (floorProbe(landX, probeStartY, out var landSurf) && landSurf.Valid && landSurf.Y <= startPos.y + .28f)
                    {
                        pieceFloor = landSurf.Y;
                        floorAnchorX = landX;
                        floorTanSlope = Mathf.Abs(landSurf.Normal.x) > .04f
                            ? Mathf.Clamp(-landSurf.Normal.x / Mathf.Max(.25f, landSurf.Normal.y), -.78f, .78f)
                            : 0f;
                        slopeAngle = Mathf.Clamp(Mathf.Atan2(-landSurf.Normal.x, landSurf.Normal.y) * Mathf.Rad2Deg, -38f, 38f);
                        slopeSlide = Mathf.Abs(landSurf.Normal.x) > .08f ? landSurf.Normal.x * Gravity * .32f : 0f;
                        pieceHasFloor = true;
                    }
                    else
                    {
                        pieceHasFloor = false;
                        pieceFloor = defaultFloorPlane - 24f;
                    }
                }

                float floorY = pieceFloor + halfH;
                float y0Exact = Mathf.Max(0f, startPos.y - floorY);
                float hitT = (vy + Mathf.Sqrt(vy * vy + 2f * Gravity * y0Exact)) / Gravity;
                if (pieceHasFloor && Mathf.Abs(floorTanSlope) > 1e-4f)
                {
                    float hitDx = vx * (1f - Mathf.Exp(-AirDrag * hitT)) / AirDrag;
                    if (hasWall && Mathf.Abs(hitDx) > Mathf.Abs(wallSigned) && Mathf.Sign(hitDx) == Mathf.Sign(wallSigned))
                        hitDx = wallSigned - (hitDx - wallSigned) * WallRestitution;
                    float hitWorldX = startPos.x + hitDx;
                    pieceFloor += (hitWorldX - floorAnchorX) * floorTanSlope;
                    floorAnchorX = hitWorldX;
                    floorY = pieceFloor + halfH;
                    y0Exact = Mathf.Max(0f, startPos.y - floorY);
                    hitT = (vy + Mathf.Sqrt(vy * vy + 2f * Gravity * y0Exact)) / Gravity;
                }
                float finalRawSpinZ = crackSpinZ + (hitT + 1f / SpinDecay) * spinZ;
                float restBase = slopeAngle - majorAxisDeg;
                float restTiltJitter = (s2 - .5f) * 10f;
                // Deterministic constant resting angle lays the piece's longest flat face flush with the slope.
                float flatTargetZ = restBase + Mathf.Round((finalRawSpinZ - restBase) / 180f) * 180f + restTiltJitter;

                // Impact-relative staggered crumble in linger mode: airborne chunks stay solid through fall,
                // then crumble cleanly right after landing so real 2D-physics ice chunks own the deck residue.
                float meltStartSec, meltEndSec;
                if (groundLinger)
                {
                    float impactSec = pieceHasFloor ? delay + hitT : clampedDuration * .42f;
                    float postImpactSpan = Mathf.Max(.28f, clampedDuration - impactSec);
                    float leadFrac = Mathf.Clamp(.16f + sizeNorm * .26f + s1 * .18f, .14f, .62f);
                    meltStartSec = Mathf.Clamp(impactSec + postImpactSpan * leadFrac, clampedDuration * .22f, clampedDuration * .76f);
                    float fadeDur = Mathf.Clamp(postImpactSpan * (.32f + sizeNorm * .16f + s2 * .08f), .24f, clampedDuration - meltStartSec);
                    meltEndSec = Mathf.Clamp(meltStartSec + fadeDur, meltStartSec + .12f, clampedDuration);
                }
                else
                {
                    meltStartSec = clampedDuration * .64f;
                    meltEndSec = clampedDuration;
                }

                pieces.Add(new Piece
                {
                    Start = start,
                    End = rest.Count,
                    Centre = centre,
                    Velocity = new Vector3(vx, vy, 0f),
                    CrackOffset = crackOffset,
                    RestNormal = restNormal,
                    ChipSnow = chipSnow,
                    Delay = delay,
                    CrackSpinZ = crackSpinZ,
                    WobbleX = (s1 - .5f) * 34f,
                    WobbleY = (s2 - .5f) * 36f,
                    SpinZ = spinZ,
                    Seed = s0,
                    FloorPlane = pieceFloor,
                    FloorY = floorY,
                    FloorAnchorX = floorAnchorX,
                    FloorTanSlope = floorTanSlope,
                    Restitution = Mathf.Lerp(.26f, .15f, sizeNorm) + s1 * .10f,
                    SlopeAngle = slopeAngle,
                    SlopeSlide = slopeSlide,
                    WallSigned = wallSigned,
                    FlatTargetZ = flatTargetZ,
                    MeltStartSec = meltStartSec,
                    MeltEndSec = meltEndSec,
                    HasFloor = pieceHasFloor,
                    HasWall = hasWall
                });
            }

            if (rest.Count == 0 || pieces.Count == 0) { Clear(); return false; }
            lifetime = clampedDuration;
            lingerMode = groundLinger;
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetUVs(1, edges);
            mesh.SetUVs(2, liveDirs);
            mesh.SetColors(colors);
            mesh.subMeshCount = textures.Count;
            for (int i = 0; i < indices.Count; i++) mesh.SetTriangles(indices[i], i, false);
            var materials = new Material[textures.Count];
            for (int i = 0; i < materials.Length; i++) materials[i] = template;
            renderer.sharedMaterials = materials;
            installedSlots = materials.Length;
            renderer.sortingLayerID = body.sortingLayerID;
            renderer.sortingOrder = body.sortingOrder + 6;
            renderer.gameObject.layer = body.gameObject.layer;
            filter.sharedMesh = mesh;
            Step(0f);
            return true;
        }

        private void RollbackCell(int vertStart, int[] texIndexCounts)
        {
            int removeCount = rest.Count - vertStart;
            if (removeCount > 0)
            {
                rest.RemoveRange(vertStart, removeCount);
                positions.RemoveRange(vertStart, removeCount);
                normals.RemoveRange(vertStart, removeCount);
                uvs.RemoveRange(vertStart, removeCount);
                edges.RemoveRange(vertStart, removeCount);
                restDirs.RemoveRange(vertStart, removeCount);
                liveDirs.RemoveRange(vertStart, removeCount);
                colors.RemoveRange(vertStart, removeCount);
            }
            for (int i = 0; i < texIndexCounts.Length; i++)
            {
                int prev = texIndexCounts[i];
                if (indices[i].Count > prev)
                    indices[i].RemoveRange(prev, indices[i].Count - prev);
            }
        }

        private void BuildChunkyIceSites(int count, Vector2 center, Vector2 focus, Vector2 halfExt, Vector2 triMin, Vector2 triMax)
        {
            // Stratified hex-staggered jittered lattice yields evenly proportioned blocky pixel-ice chunks
            // without giant body slabs or clustered slivers, while remaining strictly translation-invariant.
            float aspect = Mathf.Clamp(halfExt.x / Mathf.Max(halfExt.y, .001f), .45f, 2.4f);
            int cols = Mathf.Max(2, Mathf.RoundToInt(Mathf.Sqrt(count * aspect)));
            int rows = Mathf.Max(2, Mathf.CeilToInt((float)count / cols));

            Vector2 localFocus = focus - center;
            float cellW = (halfExt.x * 2f) / cols;
            float cellH = (halfExt.y * 2f) / rows;
            int total = cols * rows;

            // Evenly stride-select exact count sites when grid capacity exceeds count.
            int added = 0;
            for (int idx = 0; idx < total && added < count; idx++)
            {
                if (total > count && ((idx * count) / total == ((idx + 1) * count) / total) && (total - idx > count - added))
                    continue;
                int r = idx / cols;
                int c = idx % cols;
                float hexShift = (r & 1) == 1 ? .22f : -.22f;
                float jx = (Hash(idx * 17 + 5) - .5f) * .54f;
                float jy = (Hash(idx * 29 + 11) - .5f) * .54f;

                float lx = -halfExt.x + (c + .5f + hexShift + jx) * cellW;
                float ly = -halfExt.y + (r + .5f + jy) * cellH;
                Vector2 offset = new(lx, ly);
                // Subtle radial bias toward impact focus without forming razor pie wedges.
                offset = Vector2.Lerp(offset, localFocus, .10f);
                sites.Add(ClampSite(center + offset, triMin, triMax));
                added++;
            }
        }

        private static Vector2 ClampSite(Vector2 p, Vector2 minB, Vector2 maxB)
        {
            float padX = (maxB.x - minB.x) * .04f;
            float padY = (maxB.y - minB.y) * .04f;
            return new Vector2(Mathf.Clamp(p.x, minB.x + padX, maxB.x - padX), Mathf.Clamp(p.y, minB.y + padY, maxB.y - padY));
        }

        private int TextureIndex(Texture texture)
        {
            texture = texture ? texture : Texture2D.whiteTexture;
            int index = textures.IndexOf(texture);
            if (index >= 0) return index;
            textures.Add(texture);
            indices.Add(new List<int>());
            return textures.Count - 1;
        }

        private void Clip(Vector2 site, Vector2 normal, float halfNormalSqr)
        {
            second.Clear();
            var previous = first[first.Count - 1];
            float before = Vector2.Dot((Vector2)previous.Point - site, normal) - halfNormalSqr;
            foreach (var current in first)
            {
                float after = Vector2.Dot((Vector2)current.Point - site, normal) - halfNormalSqr;
                if ((before <= 0) != (after <= 0))
                {
                    float t = before / (before - after);
                    second.Add(new ClipVertex(Vector3.LerpUnclamped(previous.Point, current.Point, t), Vector2.LerpUnclamped(previous.Uv, current.Uv, t)));
                }
                if (after <= 0) second.Add(current);
                previous = current;
                before = after;
            }
            first.Clear();
            first.AddRange(second);
        }

        private void Add(ClipVertex vertex, int cell, int texture, float span, Vector3 planeShift)
        {
            int id = rest.Count;
            Vector3 planePoint = vertex.Point + planeShift;
            rest.Add(planePoint);
            positions.Add(filter.transform.InverseTransformPoint(PlaneToWorld(planePoint)));
            normals.Add(Vector3.forward);
            uvs.Add(vertex.Uv);
            restDirs.Add(Vector2.zero);
            liveDirs.Add(Vector2.zero);
            indices[texture].Add(id);
            float edge = float.MaxValue;
            Vector2 site = sites[cell];
            Vector2 rel = (Vector2)vertex.Point - site;
            for (int i = 0; i < sites.Count; i++)
            {
                if (i == cell) continue;
                var n = sites[i] - site;
                float n2 = n.sqrMagnitude;
                if (n2 < .0000000001f) continue;
                float distance = (n2 * .5f - Vector2.Dot(rel, n)) / Mathf.Sqrt(n2);
                edge = Mathf.Min(edge, distance);
            }
            edges.Add(new Vector2(Mathf.Max(0, edge) / Mathf.Max(span, .01f), Hash(cell * 13 + 1)));
            colors.Add(new Color(.5f, 0f, 1f, 1f));
        }

        /// <summary>Absolute presentation age. Equal ages freeze every shard; no target state is queried.</summary>
        public void Step(float elapsed)
        {
            if (disposed || !filter || !renderer || rest.Count == 0 || !Finite(elapsed) || elapsed < 0f) return;
            if (elapsed == lastElapsed) return;
            lastElapsed = elapsed;
            if (elapsed >= lifetime) { renderer.enabled = false; return; }

            if (!HasInvertibleTransform(filter.transform)) { renderer.enabled = false; return; }
            var inverse = filter.transform.worldToLocalMatrix;
            // Inverse of GPU TransformObjectToWorldNormal (which uses worldToLocal.transpose) is localToWorld.transpose.
            var normalToLocal = filter.transform.localToWorldMatrix.transpose;
            float age = Mathf.Clamp01(elapsed / Mathf.Max(lifetime, .0001f));

            for (int pIdx = 0; pIdx < pieces.Count; pIdx++)
            {
                var piece = pieces[pIdx];
                Vector3 centrePos;
                Quaternion rotation;
                float scaleW = 1f;
                float scaleH = 1f;
                float pieceAlpha = 1f;
                float settledBlend = 0f;
                bool clampFloor = false;

                if (elapsed <= 0f)
                {
                    centrePos = piece.Centre;
                    rotation = Quaternion.identity;
                }
                else if (elapsed < piece.Delay)
                {
                    // Tight fracture-seam micro-separation right before chunks burst apart.
                    float crackT = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / Mathf.Max(piece.Delay, .0001f)));
                    centrePos = piece.Centre + piece.CrackOffset * crackT;
                    rotation = Quaternion.Euler(0f, 0f, piece.CrackSpinZ * crackT);
                    clampFloor = piece.HasFloor;
                }
                else
                {
                    float t = elapsed - piece.Delay;
                    Vector3 startPos = piece.Centre + piece.CrackOffset;
                    float y0 = Mathf.Max(0f, startPos.y - piece.FloorY);
                    float vy = piece.Velocity.y;
                    float vx = piece.Velocity.x;
                    float disc = Mathf.Sqrt(vy * vy + 2f * Gravity * y0);
                    float tHit = (vy + disc) / Gravity;
                    float groundDrag = lingerMode ? LingerGroundDrag : GroundDrag;

                    float dx, yWorld, spinTime;
                    if (!piece.HasFloor || t <= tHit)
                    {
                        dx = vx * (1f - Mathf.Exp(-AirDrag * t)) / AirDrag;
                        yWorld = piece.HasFloor
                            ? piece.FloorY + y0 + vy * t - .5f * Gravity * t * t
                            : startPos.y + vy * t - .5f * Gravity * t * t;
                        spinTime = t;
                    }
                    else
                    {
                        // Analytic deterministic 1st & 2nd floor bounce + smooth exponential skid & spin decay.
                        float dxHit = vx * (1f - Mathf.Exp(-AirDrag * tHit)) / AirDrag;
                        float vxAtHit = vx * Mathf.Exp(-AirDrag * tHit) * .56f;
                        float u = t - tHit;
                        float slide = piece.SlopeSlide * (1f - Mathf.Exp(-groundDrag * u)) / (groundDrag * groundDrag);
                        dx = dxHit + vxAtHit * (1f - Mathf.Exp(-groundDrag * u)) / groundDrag + slide;
                        spinTime = tHit + (1f - Mathf.Exp(-SpinDecay * u)) / SpinDecay;

                        float v1 = disc * piece.Restitution;
                        float d1 = 2f * v1 / Gravity;
                        if (u <= d1)
                        {
                            yWorld = piece.FloorY + v1 * u - .5f * Gravity * u * u;
                            settledBlend = Mathf.SmoothStep(0f, .28f, u / Mathf.Max(d1, .0001f));
                        }
                        else
                        {
                            float u2 = u - d1;
                            float v2 = v1 * .26f;
                            float d2 = 2f * v2 / Gravity;
                            if (u2 <= d2)
                            {
                                yWorld = piece.FloorY + v2 * u2 - .5f * Gravity * u2 * u2;
                                settledBlend = Mathf.SmoothStep(.28f, .72f, u2 / Mathf.Max(d2, .0001f));
                            }
                            else
                            {
                                yWorld = piece.FloorY;
                                settledBlend = Mathf.SmoothStep(.72f, 1f, Mathf.Clamp01((u2 - d2) * 7f));
                            }
                        }
                    }

                    if (piece.HasWall && Mathf.Abs(dx) > Mathf.Abs(piece.WallSigned) && Mathf.Sign(dx) == Mathf.Sign(piece.WallSigned))
                        dx = piece.WallSigned - (dx - piece.WallSigned) * WallRestitution;

                    float worldX = startPos.x + dx;
                    float slopeOffsetY = (piece.HasFloor && t > tHit && Mathf.Abs(piece.FloorTanSlope) > 1e-4f)
                        ? (worldX - piece.FloorAnchorX) * piece.FloorTanSlope
                        : 0f;
                    centrePos = new Vector3(worldX, yWorld + slopeOffsetY, startPos.z);
                    // Ramp X/Y wobble smoothly from 0 and damp completely flat once toppled onto broad face.
                    float wobbleEnv = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(spinTime * 8f)) * (1f - settledBlend);
                    float rawSpinZ = piece.CrackSpinZ + spinTime * piece.SpinZ;
                    float finalSpinZ = piece.HasFloor ? Mathf.Lerp(rawSpinZ, piece.FlatTargetZ, settledBlend) : rawSpinZ;
                    rotation = Quaternion.Euler(
                        Mathf.Sin(spinTime * 4.2f + piece.Seed * 6.283f) * piece.WobbleX * wobbleEnv,
                        Mathf.Cos(spinTime * 3.7f + piece.Seed * 9.424f) * piece.WobbleY * wobbleEnv,
                        finalSpinZ);

                    if (lingerMode)
                    {
                        // Subtle compact settle on deck so silhouette scraps don't wall up the feet,
                        // followed by floor-normal downward crumble melt.
                        float settleCompact = Mathf.Lerp(1f, .80f, settledBlend);
                        scaleW = settleCompact;
                        scaleH = settleCompact;
                        if (elapsed > piece.MeltStartSec)
                        {
                            float mt = Mathf.InverseLerp(piece.MeltStartSec, piece.MeltEndSec, elapsed);
                            scaleW *= Mathf.SmoothStep(1f, .74f, mt);
                            scaleH *= Mathf.SmoothStep(1f, Mathf.Lerp(.52f, .22f, settledBlend), mt);
                            pieceAlpha = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.06f, 1f, mt));
                        }
                    }
                    else if (age > .64f)
                    {
                        float s = Mathf.SmoothStep(1f, .42f, Mathf.InverseLerp(.64f, 1f, age));
                        scaleW = s;
                        scaleH = s;
                    }
                    clampFloor = piece.HasFloor;
                }

                // Rotate vertices first, then apply floor-space downward scaling anchored at the resting bottom
                // so chunks ALWAYS flatten toward the floor and never invert into vertical spikes.
                float slopeRad = piece.SlopeAngle * Mathf.Deg2Rad;
                Vector2 floorRight = new(Mathf.Cos(slopeRad), Mathf.Sin(slopeRad));
                Vector2 floorUp = new(-floorRight.y, floorRight.x);

                int vertCount = piece.End - piece.Start;
                rotatedRelScratch.Clear();
                if (rotatedRelScratch.Capacity < vertCount) rotatedRelScratch.Capacity = vertCount;

                float minRotUp = float.MaxValue;
                for (int i = piece.Start; i < piece.End; i++)
                {
                    Vector3 rotRel = rotation * (rest[i] - piece.Centre);
                    rotatedRelScratch.Add(rotRel);
                    float upProj = rotRel.x * floorUp.x + rotRel.y * floorUp.y;
                    if (upProj < minRotUp) minRotUp = upProj;
                }

                float anchorUp = lingerMode && piece.HasFloor ? Mathf.Lerp(0f, minRotUp, settledBlend) : 0f;
                float minFinalY = float.MaxValue;
                for (int k = 0; k < vertCount; k++)
                {
                    Vector3 rr = rotatedRelScratch[k];
                    if (Mathf.Abs(scaleW - 1f) > 1e-5f || Mathf.Abs(scaleH - 1f) > 1e-5f)
                    {
                        float w = rr.x * floorRight.x + rr.y * floorRight.y;
                        float h = rr.x * floorUp.x + rr.y * floorUp.y;
                        float ws = w * scaleW;
                        float hs = anchorUp + (h - anchorUp) * scaleH;
                        rr = new Vector3(
                            floorRight.x * ws + floorUp.x * hs,
                            floorRight.y * ws + floorUp.y * hs,
                            rr.z * scaleW);
                        rotatedRelScratch[k] = rr;
                    }
                    if (rr.y < minFinalY) minFinalY = rr.y;
                }

                float localFloorPlane = piece.FloorPlane + (piece.HasFloor && Mathf.Abs(piece.FloorTanSlope) > 1e-4f
                    ? (centrePos.x - piece.FloorAnchorX) * piece.FloorTanSlope
                    : 0f);
                if (clampFloor && centrePos.y + minFinalY < localFloorPlane)
                    centrePos.y = localFloorPlane - minFinalY;

                Vector3 worldNormal = useCustomPlane
                    ? planeRotation * (rotation * piece.RestNormal)
                    : rotation * piece.RestNormal;
                Vector3 rawLocalN = normalToLocal.MultiplyVector(worldNormal);
                Vector3 localNormal = rawLocalN.sqrMagnitude > 1e-12f ? rawLocalN.normalized : Vector3.forward;
                // Channel pack: R=chipSnow, G=settledBlend (grounded cooling), B=1, A=per-chunk melt fade.
                Color liveColor = new(piece.ChipSnow, settledBlend, 1f, pieceAlpha);

                for (int k = 0; k < vertCount; k++)
                {
                    int i = piece.Start + k;
                    var worldPoint = PlaneToWorld(centrePos + rotatedRelScratch[k]);
                    positions[i] = inverse.MultiplyPoint3x4(worldPoint);
                    normals[i] = localNormal;
                    Vector3 rd = rotation * new Vector3(restDirs[i].x, restDirs[i].y, 0f);
                    liveDirs[i] = new Vector2(rd.x, rd.y);
                    colors[i] = liveColor;
                }
            }

            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetUVs(2, liveDirs);
            mesh.SetColors(colors);
            mesh.RecalculateBounds();
            float opacity = lingerMode
                ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(lifetime * .90f, lifetime, elapsed))
                : 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(lifetime * .52f, lifetime, elapsed));
            for (int i = 0; i < textures.Count; i++)
            {
                properties.Clear();
                properties.SetTexture("_MainTex", textures[i]);
                properties.SetFloat("_Opacity", opacity);
                properties.SetFloat("_Age", age);
                renderer.SetPropertyBlock(properties, i);
            }
            renderer.enabled = true;
        }

        public void Clear()
        {
            if (renderer)
            {
                renderer.enabled = false;
                for (int i = 0; i < installedSlots; i++) renderer.SetPropertyBlock(null, i);
                renderer.sharedMaterials = template ? new[] { template } : Array.Empty<Material>();
            }
            installedSlots = 0;
            if (filter) filter.sharedMesh = null;
            if (mesh) mesh.Clear();
            rest.Clear(); positions.Clear(); normals.Clear(); uvs.Clear(); edges.Clear(); restDirs.Clear(); liveDirs.Clear(); colors.Clear();
            pieces.Clear(); sites.Clear(); textures.Clear(); indices.Clear(); rotatedRelScratch.Clear();
            lastElapsed = -1f;
            lingerMode = false;
            useCustomPlane = false;
            planeOrigin = Vector3.zero;
            planeRight = Vector3.right;
            planeForward = Vector3.forward;
            planeRotation = Quaternion.identity;
            planeDepthOffset = 0f;
        }

        private Vector3 WorldToPlane(Vector3 worldPoint)
        {
            if (!useCustomPlane) return worldPoint;
            Vector3 rel = worldPoint - planeOrigin;
            return new Vector3(Vector3.Dot(rel, planeRight), worldPoint.y, Vector3.Dot(rel, planeForward));
        }

        private Vector3 PlaneToWorld(Vector3 planePoint)
        {
            if (!useCustomPlane) return planePoint;
            return planeOrigin + planeRight * planePoint.x + Vector3.up * planePoint.y +
                   planeForward * (planePoint.z - planeDepthOffset);
        }

        public void Dispose()
        {
            if (disposed) return;
            Clear();
            RenderPoseSnapshot.DestroyOwnedMesh(mesh);
            disposed = true;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool FinitePoint(Vector3 point) => Finite(point.x) && Finite(point.y) && Finite(point.z);
        private static bool FiniteVertex(ClipVertex vertex) => FinitePoint(vertex.Point) && Finite(vertex.Uv.x) && Finite(vertex.Uv.y);
        private static bool HasInvertibleTransform(Transform transform)
        {
            if (!transform) return false;
            var l2w = transform.localToWorldMatrix;
            float det = l2w.determinant;
            if (!Finite(det) || Mathf.Abs(det) <= 1e-8f) return false;
            var w2l = transform.worldToLocalMatrix;
            for (int i = 0; i < 16; i++)
                if (!Finite(w2l[i])) return false;
            return true;
        }
        private static float Hash(int value) => Mathf.Repeat(Mathf.Sin(value * 12.9898f + 78.233f) * 43758.5453f, 1f);
    }
}
