using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Unity.Profiling;

namespace ZeroEngine.Render
{
    // Cosmetic mesh depth + swept XY terrain collision. Never creates a physics body/collider.
    // Attached to the existing pooled death effect; its existing lifetime lease owns the tail.
    [DisallowMultipleComponent]
    public class BloodBurstView : MonoBehaviour
    {
        private const int Count = 30;
        private const int DebrisCount = 6;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int PixelWorldSizeId = Shader.PropertyToID("_PixelWorldSize");
        private static readonly int IsStrandId = Shader.PropertyToID("_IsStrand");
        private static readonly int StrandBreakId = Shader.PropertyToID("_StrandBreak");
        private static readonly int BloodOxidationId = Shader.PropertyToID("_BloodOxidation");
        private static readonly int BloodArtStyleId = Shader.PropertyToID("_BloodArtStyle");
        private static readonly ProfilerMarker UpdateMarker = new(ProfilerCategory.Scripts, "ZeroEngine.DeathBlood.Update");
        private static readonly ProfilerMarker GroundMarker = new(ProfilerCategory.Scripts, "ZeroEngine.DeathBlood.Ground");
        private readonly Drop[] drops = new Drop[Count];
        private readonly Drop[] debris = new Drop[DebrisCount];
        private readonly RaycastHit2D[] hits = new RaycastHit2D[4];
        private readonly List<GroundEmitter> groundEmitters = new();
        private readonly List<GroundEmitter> groundEmitterPool = new();
        private readonly List<ParticleSystem> psScratch = new(8);
        private readonly Vector3[] jetsScratch = new Vector3[4];
        private MaterialPropertyBlock properties;
        private MaterialPropertyBlock strandProperties;
        private Mesh strandMesh;
        private Transform strandRoot;
        private MeshRenderer strandRenderer;
        private MeshFilter strandFilter;
        private readonly List<Vector3> strandVertices = new(640);
        private readonly List<int> strandTriangles = new(3200);
        private readonly List<Color> strandColors = new(640);
        private ContactFilter2D terrain;
        private IDisposable lifetime;
        private Transform visuals;
        private Camera viewCamera;
        private Color sourceTint;
        private Vector2 pixelWorldSize;
        private int scopeVersion;
        private uint playGeneration;
        private uint activeSeed;
        private BloodVisualContext context;
        private BloodVisualResources resources=>context.Resources;
        private BloodGeometryProbe.QueryScope advanceQueryScope;
        private bool playing, inAdvance, hasAdvanceQueryScope;
        private float elapsed;
        public int LiveDrops { get; private set; }
        public int LandedDrops { get; private set; }
        public int Contacts { get; private set; }
        public int LiveStrands { get; private set; }
        public int GroundedAuthoredParticles { get; private set; }
        public int LiveDebris { get; private set; }
        public int LandedDebris { get; private set; }
        public int RetainedDebris { get; private set; }
        public bool Playing => playing;
        public Vector2 SprayDirection { get; private set; }
        public Transform VisualRoot => visuals;

        private struct Drop
        {
            public Transform Body, Rim;
            public MeshRenderer Renderer, RimRenderer;
            public MeshFilter Filter, RimFilter;
            public Vector3 Position, Velocity, Shape, AngularVelocity, SurfacePoint;
            public Quaternion Rotation, LandRotation;
            public Vector2 SurfaceNormal;
            public float Radius, Life, Shade, ImpactAt, StrandLife, StrandLimit, StrandWidth;
            public int Bounces, Variant;
            public byte Kind;
            public bool Settled, Volume;
            public bool Retained;
        }

        private sealed class GroundEmitter
        {
            public ParticleSystem System;
            public ParticleSystem.Particle[] Buffer;
            public readonly Dictionary<uint, GroundParticle> Landed = new();
        }

        private struct GroundParticle
        {
            public Vector3 Position, Size, Rotation, Surface;
            public Vector2 Normal;
        }

        public void Play(BloodVisualContext visualContext, IDisposable lease, uint seed, Vector2 sourcePixelSize, Vector2 direction = default)
        {
            bool ownsLease = false;
            uint gen = unchecked(++playGeneration);
            try
            {
                Stop();
                if (playGeneration != gen)
                {
                    lease?.Dispose();
                    return;
                }
                lifetime = lease;
                ownsLease = true;
                context = visualContext ?? throw new ArgumentNullException(nameof(visualContext));
                context.PaletteChanged += OnPaletteChanged;
                context.ArtDirectionChanged += OnPaletteChanged;
                PlayBody(seed, sourcePixelSize, direction);
            }
            catch
            {
                try { if (playGeneration == gen) Stop(); }
                finally { if (!ownsLease) lease?.Dispose(); }
                throw;
            }
        }

        private void PlayBody(uint seed, Vector2 sourcePixelSize, Vector2 direction)
        {
            properties ??= new MaterialPropertyBlock();
            strandProperties ??= new MaterialPropertyBlock();
            pixelWorldSize = sourcePixelSize;
            SprayDirection = direction.sqrMagnitude > .0001f ? direction.normalized : Vector2.zero;
            properties.Clear();
            properties.SetVector(PixelWorldSizeId, new Vector4(sourcePixelSize.x, sourcePixelSize.y, 0f, 0f));
            terrain = new ContactFilter2D { useTriggers = false };
            terrain.SetLayerMask(context.TerrainMask);
            activeSeed = seed;
            var random = new System.Random(unchecked((int)(seed * 747796405u + 2891336453u)));
            sourceTint = CollectAuthoredEmittersAndTint();
            viewCamera = context.ViewCamera?.Invoke();
            // Authored spray keeps its own collision, visibility and lifetime throughout.
            // This detached mesh tail never truncates particles that are still flying.
            scopeVersion = context.ScopeVersion;
            elapsed = 0f;
            Contacts = LandedDrops = 0;
            LiveDebris = LandedDebris = RetainedDebris = 0;
            LiveDrops = Count;
            playing = true;
            context.ActiveBursts++;
            var jets = jetsScratch;
            for (int i = 0; i < jets.Length; i++)
            {
                float az = NextRange(random, 0f, 6.2831853f);
                float jz = (random.Next(2) == 0 ? -1f : 1f) * NextRange(random, 2.8f, 6.5f) * Mathf.Lerp(0.65f, 1.15f, Mathf.Abs(Mathf.Sin(az)));
                jets[i] = new Vector3((i - 1.5f + NextRange(random, -.65f, .65f)) * 4.0f + NextRange(random, -.8f, .8f), NextRange(random, 4.6f, 8.6f), jz);
                if (SprayDirection != Vector2.zero)
                {
                    var across = new Vector2(-SprayDirection.y, SprayDirection.x);
                    var forward = SprayDirection * NextRange(random, 9.8f, 15.5f)
                        + across * ((i - 1.5f + NextRange(random, -.65f, .65f)) * NextRange(random, 1.9f, 2.9f)) + Vector2.up * NextRange(random, 4.0f, 6.8f);
                    jets[i].x = forward.x;
                    jets[i].y = forward.y;
                }
            }
            for (int i = 0; i < Count; i++)
            {
                ref var drop = ref drops[i];
                if (!drop.Body)
                {
                    drop.Body = MakeRenderer("Spatial blood", out drop.Renderer, out drop.Filter);
                    drop.Rim = MakeRenderer("Contact blood", out drop.RimRenderer, out drop.RimFilter);
                }
                drop.Variant = (i + random.Next(3)) % 3;
                drop.Kind = 0;
                int node = i % 6;
                drop.Volume = i < 24 && node == 0;
                drop.Filter.sharedMesh = drop.Volume ? resources.VolumeMeshFor(drop.Variant)
                    : resources.DropMeshFor(drop.Variant);
                drop.RimFilter.sharedMesh = resources.PuddleMeshFor(drop.Variant);
                drop.Renderer.sharedMaterial = resources.DropMaterial;
                drop.RimRenderer.sharedMaterial = resources.ShadowMaterial;
                drop.Body.gameObject.SetActive(true);
                drop.Rim.gameObject.SetActive(false);
                drop.Radius = i < 24 ? node == 0 ? NextRange(random, .14f, .25f) : node < 3 ? NextRange(random, .06f, .11f) : NextRange(random, .025f, .058f) : NextRange(random, .025f, .05f);
                drop.Position = transform.position + new Vector3(NextRange(random, -.17f, .17f), NextRange(random, -.05f, .16f), NextRange(random, -.7f, .45f));
                drop.Velocity = i < 24
                    ? jets[i / 6] * (.78f + node * .11f + NextRange(random, -.06f, .06f)) + new Vector3(NextRange(random, -1f, 1f), NextRange(random, -.6f, .6f), NextRange(random, -.8f, .8f))
                    : new Vector3(NextRange(random, -6.8f, 6.8f), NextRange(random, 3.5f, 7.5f), NextRange(random, -4.8f, 4.2f));
                if (drop.Volume && node == 0) drop.Velocity.z *= 1.35f;
                if (i < 24) drop.Position += jets[i / 6].normalized * node * NextRange(random, .025f, .06f);
                drop.Life = NextRange(random, 5f, 6.2f);
                drop.Shade = drop.Volume ? NextRange(random, .76f, .94f) : node < 3 ? NextRange(random, .87f, 1f) : NextRange(random, .93f, 1f);
                drop.Shape = new Vector3(NextRange(random, .55f, 1.35f), NextRange(random, .7f, 1.55f), NextRange(random, .5f, 1.2f));
                drop.Rotation = drop.Volume ? Quaternion.Euler(NextRange(random, -70f,70f), NextRange(random, -150f,150f), NextRange(random, -90f,90f))
                    : Quaternion.Euler(NextRange(random, -8f,8f), NextRange(random, -12f,12f), NextRange(random, -20f,20f));
                drop.AngularVelocity = drop.Volume ? new Vector3(NextRange(random, -180f,180f), NextRange(random, -220f,220f), NextRange(random, -100f,100f))
                    : new Vector3(0f, 0f, NextRange(random, -35f, 35f));
                drop.StrandLife = NextRange(random, .32f, .56f);
                drop.StrandLimit = NextRange(random, 1.5f, 2.3f);
                drop.StrandWidth = node > 0 && random.NextDouble() < .12 ? 0f : NextRange(random, .72f, 1.12f);
                drop.ImpactAt = -1f;
                drop.Bounces = 0;
                drop.Settled = false;
                Draw(ref drop, 0f);
            }
            if (context.DebrisEnabled) PrepareDebris(random);
            PrepareStrands();
            Advance(.04f);
            if (context.ArtDirection != BloodArtDirection.Baseline)
                context.OnDeathBurst(transform.position, direction, sourcePixelSize, seed);
        }

        private static float NextRange(System.Random random, float a, float b) => Mathf.Lerp(a, b, (float)random.NextDouble());

        private void PrepareDebris(System.Random random)
        {
            float baseAngle = NextRange(random, 0f, 6.2831853f);
            for (int i = 0; i < DebrisCount; i++)
            {
                ref var piece = ref debris[i];
                bool bone = i >= 4;
                if (!piece.Body)
                {
                    if (BloodResidueStore.TryTake(context, out piece.Body, out piece.Renderer, out piece.Filter, out piece.Rim, out piece.RimRenderer, out piece.RimFilter))
                    { piece.Body.SetParent(visuals, false); piece.Rim.SetParent(visuals, false); }
                    else
                    {
                        piece.Body = MakeRenderer("Pixel flesh / bone", out piece.Renderer, out piece.Filter);
                        piece.Rim = MakeRenderer("Debris contact", out piece.RimRenderer, out piece.RimFilter);
                    }
                }
                piece.Kind = (byte)(bone ? 2 : 1);
                piece.Variant = random.Next(3);
                piece.Filter.sharedMesh = resources.DebrisMeshFor(piece.Variant, bone);
                piece.RimFilter.sharedMesh = resources.PuddleMeshFor(piece.Variant);
                piece.Renderer.sharedMaterial = resources.DropMaterial;
                piece.RimRenderer.sharedMaterial = resources.ShadowMaterial;
                piece.Body.gameObject.SetActive(true);
                piece.Rim.gameObject.SetActive(false);
                piece.Radius = bone ? NextRange(random, .12f, .19f) : NextRange(random, .14f, .23f);
                piece.Position = transform.position + new Vector3(NextRange(random, -.16f, .16f), NextRange(random, .02f, .20f), NextRange(random, -.35f, .35f));
                // Independent 360-degree jittered golden-angle azimuth + log-normal horizontal speed so chunks scatter naturally across all 4 quadrants.
                float az = baseAngle + i * 2.3999632f + NextRange(random, -.55f, .55f);
                float spd = Mathf.Clamp(Mathf.Exp(1.08f + NextRange(random, -.55f, .55f)), 1.6f, 5.8f);
                piece.Velocity = new Vector3(Mathf.Cos(az) * spd, NextRange(random, 3.2f, 6.8f), Mathf.Sin(az) * spd * NextRange(random, 0.85f, 1.35f));
                piece.Velocity += new Vector3(SprayDirection.x * NextRange(random, 1.8f, 3.2f), Mathf.Clamp(SprayDirection.y, -.4f, .8f) * 2.4f, 0f);
                piece.Shape = bone ? new Vector3(NextRange(random, 1.15f,1.8f), NextRange(random, .75f,1.15f), NextRange(random, .8f,1.3f))
                    : new Vector3(NextRange(random, .7f,1.3f), NextRange(random, .7f,1.1f), NextRange(random, .75f,1.35f));
                piece.Rotation = Quaternion.Euler(NextRange(random, -70f,70f), NextRange(random, -180f,180f), NextRange(random, -100f,100f));
                piece.LandRotation = piece.Rotation;
                float spinMax = bone ? 310f : 220f;
                piece.AngularVelocity = new Vector3(NextRange(random, -spinMax, spinMax), NextRange(random, -200f, 200f), NextRange(random, -spinMax, spinMax));
                piece.Shade = NextRange(random, .9f,1f);
                piece.Life = 12f; // Flight-only safety bound; grounded pieces move to room ownership.
                piece.Volume = true;
                piece.ImpactAt = -1f;
                piece.Bounces = 0;
                piece.Settled = false;
                piece.Retained = false;
                LiveDebris++;
                Draw(ref piece, 0f);
            }
        }

        public void HideDebris()
        {
            for (int i = 0; i < DebrisCount; i++)
            {
                ref var piece = ref debris[i];
                piece.Life = 0f;
                if (piece.Body) piece.Body.gameObject.SetActive(false);
                if (piece.Rim) piece.Rim.gameObject.SetActive(false);
            }
            LiveDebris = 0;
        }

        private Color CollectAuthoredEmittersAndTint()
        {
            Color tint = Color.red;
            float best = 0f;
            psScratch.Clear();
            GetComponentsInChildren(true, psScratch);
            for (int i = 0; i < psScratch.Count; i++)
            {
                var particles = psScratch[i];
                var color = particles.main.startColor.Evaluate(.5f, .5f);
                float red = color.r - Mathf.Max(color.g, color.b);
                if (red > best) { best = red; tint = color; }
                if (!particles.collision.enabled || particles.collision.mode != ParticleSystemCollisionMode.Collision2D) continue;
                if (!particles.TryGetComponent<ParticleSystemRenderer>(out var renderer) || renderer.renderMode != ParticleSystemRenderMode.Billboard) continue;
                int cap = particles.main.maxParticles;
                GroundEmitter ge;
                if (groundEmitterPool.Count > 0)
                {
                    int last = groundEmitterPool.Count - 1;
                    ge = groundEmitterPool[last];
                    groundEmitterPool.RemoveAt(last);
                    ge.System = particles;
                    if (ge.Buffer == null || ge.Buffer.Length < cap) ge.Buffer = new ParticleSystem.Particle[cap];
                }
                else ge = new GroundEmitter { System = particles, Buffer = new ParticleSystem.Particle[cap] };
                groundEmitters.Add(ge);
            }
            psScratch.Clear();
            tint.a = 1f;
            return tint;
        }

        private Transform MakeRenderer(string label, out MeshRenderer renderer, out MeshFilter filter)
        {
            // Sibling cosmetic tree has its own C# blood palette. The original prefab's
            // source keeps ownership of its authored particle subtree/materials.
            if (!visuals) visuals = new GameObject("Spatial death blood") { hideFlags = HideFlags.DontSave }.transform;
            var child = new GameObject(label) { hideFlags = HideFlags.DontSave, layer = gameObject.layer };
            child.transform.SetParent(visuals, false);
            filter = child.AddComponent<MeshFilter>();
            renderer = child.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return child.transform;
        }

        private void Update()
        {
            if (!playing) return;
            if (!context.WorldEnabled || scopeVersion != context.ScopeVersion) { Stop(); return; }
            // The source actor can already be reused. The detached tail belongs to global gameplay time.
            using var scope = UpdateMarker.Auto();
            Advance(context.DeltaTime());
        }

        private void LateUpdate()
        {
            if (playing && context.DeltaTime() > 0f)
            {
                using var scope = GroundMarker.Auto();
                RefreshGroundParticles();
            }
        }

        // Adjust only stopped particles with a floor beneath them, spreading grounded blood naturally across
        // the real 3D floor Z span while keeping native flight, colour, and ground buildup intact.
        public void RefreshGroundParticles()
        {
            GroundedAuthoredParticles = 0;
            var probe = context?.GeometryProbe;
            BloodGeometryProbe.QueryScope queryScope = default;
            bool scoped = false;
            try
            {
                for (int ei = 0; ei < groundEmitters.Count; ei++)
                {
                    var emitter = groundEmitters[ei];
                    var particles = emitter.System;
                    if (!particles) continue;
                    var main = particles.main;
                    var space = main.simulationSpace == ParticleSystemSimulationSpace.World ? null :
                        main.simulationSpace == ParticleSystemSimulationSpace.Custom ? main.customSimulationSpace : particles.transform;
                    int count = particles.GetParticles(emitter.Buffer);
                    bool changed = false;
                    for (int i = 0; i < count; i++)
                    {
                        ref var particle = ref emitter.Buffer[i];
                        if (particle.remainingLifetime <= 0f) continue;
                        if (!emitter.Landed.TryGetValue(particle.randomSeed, out var landed))
                        {
                            var velocity = space ? space.TransformVector(particle.velocity) : particle.velocity;
                            if (velocity.sqrMagnitude > .04f || particle.startLifetime - particle.remainingLifetime < .08f) continue;
                            var position = space ? space.TransformPoint(particle.position) : particle.position;
                            float radius = particle.GetCurrentSize(particles) * .5f;
                            int contacts = Physics2D.Raycast(position, Vector2.down, terrain, hits, radius + pixelWorldSize.y);
                            RaycastHit2D floor = default;
                            for (int h = 0; h < contacts; h++)
                                if (hits[h].normal.y > .5f) { floor = hits[h]; break; }
                            if (!floor.collider) continue;
                            if (!scoped && probe != null)
                            {
                                queryScope = probe.BeginQueryScope(context.ResidueParent, context.ExcludedWallMask, context.IsExcludedBackdropRenderer);
                                scoped = true;
                            }
                            landed = new GroundParticle { Position = particle.position, Size = particle.startSize3D,
                                Rotation = particle.rotation3D, Surface = new Vector3(floor.point.x, floor.point.y, position.z),
                                Normal = floor.normal };
                            landed.Surface.z = ResolveGroundedParticleZ(floor.point.x, floor.point.y, position.z, particle.randomSeed);
                            emitter.Landed.Add(particle.randomSeed, landed);
                        }
                        // Compress size extremes on the floor, retaining irregular small/large patches.
                        float width = Mathf.Sqrt(landed.Size.x * .18f) * 1.25f;
                        float height = Mathf.Min(landed.Size.y * .52f, width * .38f);
                        particle.startSize3D = new Vector3(width, height, landed.Size.z);
                        particle.rotation3D = new Vector3(0f, 0f,
                            Mathf.Atan2(landed.Normal.y, landed.Normal.x) * Mathf.Rad2Deg - 90f);
                        var contact = landed.Surface + new Vector3(landed.Normal.x, landed.Normal.y, 0f) * (height * .5f + .004f);
                        particle.position = space ? space.InverseTransformPoint(contact) : contact;
                        GroundedAuthoredParticles++;
                        changed = true;
                    }
                    if (changed) particles.SetParticles(emitter.Buffer, count);
                }
            }
            finally
            {
                if (scoped) queryScope.Dispose();
            }
        }

        private float ResolveGroundedParticleZ(float floorX, float floorY, float refZ, uint seed)
        {
            float zMin = refZ - pixelWorldSize.y * 6f, zMax = refZ + pixelWorldSize.y * 6f;
            var probe = context?.GeometryProbe;
            if (probe != null)
            {
                var outcome = probe.ProbeFloorColumn(context.ResidueParent, floorX, floorY, refZ,
                    context.TerrainMask, context.ExcludedWallMask, context.IsExcludedBackdropRenderer,
                    out float deckMinZ, out float deckMaxZ, refreshCache: true);
                if (outcome == BloodDeckProbeOutcome.Supported3D)
                {
                    zMin = Mathf.Max(deckMinZ, refZ - 4.6f);
                    zMax = Mathf.Min(deckMaxZ, refZ + 3.4f);
                }
                else if (outcome == BloodDeckProbeOutcome.No3DGeometry)
                {
                    zMin = refZ - 4.2f;
                    zMax = refZ + 2.5f;
                }
                else
                {
                    zMin = refZ - 0.04f;
                    zMax = refZ + 0.04f;
                }
            }
            if (zMax < zMin) return refZ;
            // 3-lobe SplitMix32 + Box-Muller Gaussian Mixture Z clustering per burst so grounded particles
            // form natural organic pools + dry gaps + heavy-tail far-Z specks instead of a flat uniform band.
            static float Hash01(uint v)
            {
                v += 0x9e3779b9u;
                v = (v ^ (v >> 16)) * 0x85ebca6bu;
                v = (v ^ (v >> 13)) * 0xc2b2ae35u;
                v ^= v >> 16;
                return (v & 16777215u) / 16777216f;
            }
            float span = zMax - zMin;
            float c0 = Mathf.Clamp(refZ + (Hash01(activeSeed ^ 0x11u) - 0.56f) * Mathf.Min(span * 0.45f, 1.8f), zMin, zMax);
            float c1 = Mathf.Lerp(zMin, zMax, 0.08f + 0.42f * Hash01(activeSeed ^ 0x37u));
            float c2 = Mathf.Lerp(zMin, zMax, 0.52f + 0.42f * Hash01(activeSeed ^ 0x73u));
            uint k = seed ^ (activeSeed * 2654435761u);
            float w = Hash01(k);
            if (w >= 0.84f) return Mathf.Lerp(zMin, zMax, Hash01(k ^ 0x55u));
            float center = w < 0.44f ? c0 : w < 0.68f ? c1 : c2;
            float u1 = Mathf.Max(1e-4f, Hash01(k ^ 0x99u));
            float g = Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(6.2831853f * Hash01(k ^ 0xc3u));
            float sigma = Mathf.Clamp(span * (w < 0.44f ? 0.14f : 0.11f), 0.16f, 0.72f);
            return Mathf.Clamp(center + g * sigma, zMin, zMax);
        }

        private void RestoreGroundParticles()
        {
            for (int ei = 0; ei < groundEmitters.Count; ei++)
            {
                var emitter = groundEmitters[ei];
                if (emitter.System && emitter.Landed.Count > 0)
                {
                    int count = emitter.System.GetParticles(emitter.Buffer);
                    for (int i = 0; i < count; i++)
                    {
                        ref var particle = ref emitter.Buffer[i];
                        if (!emitter.Landed.TryGetValue(particle.randomSeed, out var landed)) continue;
                        particle.position = landed.Position;
                        particle.startSize3D = landed.Size;
                        particle.rotation3D = landed.Rotation;
                    }
                    emitter.System.SetParticles(emitter.Buffer, count);
                }
                emitter.Landed.Clear();
                emitter.System = null;
                groundEmitterPool.Add(emitter);
            }
            groundEmitters.Clear();
            GroundedAuthoredParticles = 0;
        }

        private void OnPaletteChanged()
        {
            if (!playing) return;
            for (int i = 0; i < Count; i++)
                if (elapsed < drops[i].Life) Draw(ref drops[i], elapsed);
            for (int i = 0; i < DebrisCount; i++)
                if (!debris[i].Retained && elapsed < debris[i].Life) Draw(ref debris[i], elapsed);
            DrawStrands();
        }

        public void Advance(float delta)
        {
            if (!playing || !float.IsFinite(delta) || delta <= 0f) return;
            elapsed += delta;
            LiveDrops = 0;
            int steps = Mathf.Clamp(Mathf.CeilToInt(delta / .025f), 1, 8);
            float step = delta / steps;
            inAdvance = true;
            try
            {
                for (int i = 0; i < Count; i++)
                {
                    ref var drop = ref drops[i];
                    if (elapsed >= drop.Life) { drop.Body.gameObject.SetActive(false); drop.Rim.gameObject.SetActive(false); continue; }
                    LiveDrops++;
                    for (int s = 0; s < steps && !drop.Settled; s++) Move(ref drop, step);
                    if (NeedsRedraw(drop, i)) Draw(ref drop, elapsed);
                }
                LiveDebris = 0;
                for (int i = 0; i < DebrisCount; i++)
                {
                    ref var piece = ref debris[i];
                    if (piece.Retained) continue;
                    if (!piece.Body) continue;
                    if (elapsed >= piece.Life)
                    { piece.Body.gameObject.SetActive(false); piece.Rim.gameObject.SetActive(false); continue; }
                    LiveDebris++;
                    for (int s = 0; s < steps && !piece.Settled; s++) Move(ref piece, step);
                    if (NeedsRedraw(piece, i)) Draw(ref piece, elapsed);
                    if (piece.Settled && elapsed - piece.ImpactAt >= .32f)
                    {
                        Color rawTint = piece.Kind == 2 ? new Color(.68f, .61f, .51f, 1f) * piece.Shade : sourceTint * (piece.Shade * .55f);
                        rawTint.a = 1f;
                        if (BloodResidueStore.Retain(context, piece.Body, piece.Renderer, piece.Filter, piece.Rim, piece.RimRenderer, piece.RimFilter, rawTint, piece.Kind == 2))
                        {
                            piece.Retained = true; RetainedDebris++; LiveDebris--;
                            piece.Body = piece.Rim = null; piece.Renderer = piece.RimRenderer = null; piece.Filter = piece.RimFilter = null;
                        }
                    }
                }
            }
            finally
            {
                ReleaseAdvanceQueryScope();
            }
            DrawStrands();
            if (LiveDrops == 0 && LiveDebris == 0) Finish();
        }

        private void ReleaseAdvanceQueryScope()
        {
            inAdvance = false;
            if (!hasAdvanceQueryScope) return;
            hasAdvanceQueryScope = false;
            advanceQueryScope.Dispose();
            advanceQueryScope = default;
        }

        // Once landing spread and upgraded oxidation complete, world pose and colour are
        // constant until fade. Palette/art changes redraw explicitly in OnPaletteChanged.
        private bool NeedsRedraw(in Drop drop, int index)
        {
            if (!drop.Settled || elapsed - drop.ImpactAt < .32f || elapsed >= drop.Life - 1.1f) return true;
            if (drop.Kind == 0 && context != null && context.ArtDirection != BloodArtDirection.Baseline)
            {
                float ox = BloodArtProfile.For(context.ArtDirection).OxidationSeconds;
                if (ox > 0.01f && elapsed < drop.ImpactAt + 0.35f + ox + 0.1f && ((Time.frameCount + index) & 3) == 0)
                    return true;
            }
            return false;
        }

        private void Move(ref Drop drop, float delta)
        {
            drop.Rotation = Quaternion.Euler(drop.AngularVelocity * delta) * drop.Rotation;
            bool isDebris = drop.Kind != 0;
            float drag = Mathf.Exp(-delta * (isDebris ? .35f : 1.1f));
            drop.Velocity.x *= drag; drop.Velocity.z *= drag;
            drop.Velocity.y -= (isDebris ? 24f : 16f) * delta;
            var travel = drop.Velocity * delta;
            var xy = new Vector2(travel.x, travel.y);
            float distance = xy.magnitude;
            int count = distance > .00001f
                ? Physics2D.CircleCast(drop.Position, drop.Radius, xy / distance, terrain, hits, distance) : 0;
            RaycastHit2D surface = default;
            for (int i = 0; i < count; i++)
            {
                if (hits[i].distance <= .00001f || Vector2.Dot(xy, hits[i].normal) >= 0f) continue;
                // One-way surfaces accept a falling droplet from above, just like the room's platforms.
                if (hits[i].collider.gameObject.layer == context.OneWayLayer &&
                    (hits[i].normal.y < .5f || xy.y >= 0f)) continue;
                surface = hits[i]; break;
            }
            if (!surface.collider) { drop.Position += travel; return; }
            Contacts++;
            context.CollisionCount++;
            drop.Bounces++;
            drop.ImpactAt = elapsed;
            var normal = surface.normal;
            drop.Position = new Vector3(surface.centroid.x + normal.x * .004f,
                surface.centroid.y + normal.y * .004f, drop.Position.z + travel.z * surface.fraction);
            if (isDebris)
            {
                if (!ApplyDebrisBounce(ref drop, normal, surface.point)) return;
            }
            else
            {
                Vector2 rebound = Vector2.Reflect(new Vector2(drop.Velocity.x, drop.Velocity.y), normal) * .14f;
                drop.Velocity = new Vector3(rebound.x, rebound.y, drop.Velocity.z * .25f);
                if (drop.Bounces < 2 && drop.Radius > .12f && rebound.sqrMagnitude > .55f) return;
            }
            SettleDrop(ref drop, normal, surface.point);
        }

        private bool ApplyDebrisBounce(ref Drop drop, Vector2 normal, Vector2 point)
        {
            bool bone = drop.Kind == 2;
            var v2 = new Vector2(drop.Velocity.x, drop.Velocity.y);
            float vn = Vector2.Dot(v2, normal);
            var vt = v2 - normal * vn;
            float restitution = bone ? .42f : .22f;
            float tangentKeep = bone ? .72f : .56f;
            var rebound = vt * tangentKeep - normal * (vn * restitution);
            float vz = drop.Velocity.z * (bone ? .62f : .50f);
            if (normal.y >= .55f)
            {
                float clampedZ = ClampToDeckZ(point.x, point.y, drop.Position.z);
                if (Mathf.Abs(clampedZ - drop.Position.z) > .01f) { drop.Position.z = clampedZ; vz = 0f; }
            }
            drop.Velocity = new Vector3(rebound.x, rebound.y, vz);
            float spinKeep = bone ? .58f : .40f;
            float rollZ = -vt.x * (bone ? 95f : 65f);
            drop.AngularVelocity = new Vector3(drop.AngularVelocity.x * spinKeep, drop.AngularVelocity.y * spinKeep,
                Mathf.Lerp(drop.AngularVelocity.z * spinKeep, rollZ, .55f));
            if (normal.y < .55f) return false;
            if (drop.Bounces >= 4) return true;
            return Mathf.Abs(vn * restitution) < 1.15f && (drop.Bounces >= (bone ? 2 : 1) || vt.sqrMagnitude < 1.4f);
        }

        private void SettleDrop(ref Drop drop, Vector2 normal, Vector2 point)
        {
            drop.Settled = true;
            float yaw = drop.Kind == 0 ? drop.AngularVelocity.y : drop.Rotation.eulerAngles.y;
            drop.AngularVelocity = Vector3.zero;
            if (drop.Kind == 0) { LandedDrops++; context.SettledCount++; drop.Filter.sharedMesh = resources.PuddleMeshFor(drop.Variant); }
            else LandedDebris++;
            float settledZ = normal.y >= .55f ? ClampToDeckZ(point.x, point.y, drop.Position.z) : drop.Position.z;
            drop.SurfacePoint = new Vector3(point.x, point.y, settledZ);
            drop.SurfaceNormal = normal;
            drop.LandRotation = drop.Rotation;
            drop.Position = drop.SurfacePoint + new Vector3(normal.x, normal.y, 0f) * .006f;
            drop.Rotation = Quaternion.FromToRotation(Vector3.up, new Vector3(normal.x, normal.y, 0f)) *
                Quaternion.Euler(drop.Kind == 2 ? 90f : 0f, yaw, 0f);
        }

        private float ClampToDeckZ(float x, float y, float z)
        {
            var probe = context?.GeometryProbe;
            if (probe == null) return z;
            if (inAdvance && !hasAdvanceQueryScope)
            {
                advanceQueryScope = probe.BeginQueryScope(context.ResidueParent, context.ExcludedWallMask, context.IsExcludedBackdropRenderer);
                hasAdvanceQueryScope = true;
            }
            var outcome = probe.ProbeFloorColumn(context.ResidueParent, x, y, transform.position.z,
                context.TerrainMask, context.ExcludedWallMask, context.IsExcludedBackdropRenderer,
                out float deckMinZ, out float deckMaxZ, refreshCache: true);
            if (outcome == BloodDeckProbeOutcome.Supported3D) return Mathf.Clamp(z, deckMinZ, deckMaxZ);
            if (outcome == BloodDeckProbeOutcome.No3DGeometry) return Mathf.Clamp(z, transform.position.z - 4.2f, transform.position.z + 2.5f);
            return transform.position.z;
        }

        private void Draw(ref Drop drop, float age)
        {
            float fade = FadeAt(drop.Life);
            drop.Body.position = drop.Position;
            if (drop.Kind != 0)
            {
                float settleT = drop.Settled ? Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - drop.ImpactAt) / .18f)) : 0f;
                var shape = drop.Shape;
                if (drop.Settled && drop.Kind == 1) shape.y *= Mathf.Lerp(1f, .72f, settleT);
                drop.Body.localScale = shape * drop.Radius;
                drop.Body.rotation = drop.Settled ? Quaternion.Slerp(drop.LandRotation, drop.Rotation, settleT) : drop.Rotation;
                if (drop.Settled)
                {
                    var extents = Vector3.Scale(drop.Filter.sharedMesh.bounds.extents, drop.Body.localScale);
                    var n = new Vector3(drop.SurfaceNormal.x, drop.SurfaceNormal.y, 0f);
                    float height = Mathf.Abs(Vector3.Dot(n, drop.Body.right)) * extents.x
                        + Mathf.Abs(Vector3.Dot(n, drop.Body.up)) * extents.y
                        + Mathf.Abs(Vector3.Dot(n, drop.Body.forward)) * extents.z;
                    drop.Body.position = drop.SurfacePoint + n * (height + .006f);
                }
            }
            else if (drop.Settled)
            {
                float spread = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - drop.ImpactAt) * 3.5f));
                float footprint = Mathf.Sqrt(drop.Radius * .10f);
                drop.Body.localScale = Vector3.Scale(drop.Shape,
                    new Vector3(Mathf.Lerp(drop.Radius * 1.1f, footprint * 2.9f, spread),
                        drop.Radius * Mathf.Lerp(2.4f, .45f, spread), Mathf.Lerp(drop.Radius * .85f, footprint * 2.55f, spread)));
                drop.Body.rotation = drop.Rotation;
            }
            else
            {
                float stretch = Mathf.Clamp(drop.Velocity.magnitude * .2f, 1f, 2.25f);
                float wobble = Mathf.Sin(age * 17f + drop.Variant * 2f) * .16f * Mathf.Exp(-age * 1.5f);
                drop.Body.localScale = Vector3.Scale(drop.Shape,
                    new Vector3(drop.Radius * (1f + wobble) / Mathf.Sqrt(stretch),
                        drop.Radius * stretch / (1f + wobble), drop.Radius * (1f - wobble * .5f)));
                var facing = viewCamera ? viewCamera.transform.rotation : Quaternion.identity;
                var direction = Quaternion.Inverse(facing) * drop.Velocity;
                float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg - 90f;
                drop.Body.rotation = drop.Volume ? drop.Rotation : facing * Quaternion.Euler(0f, 0f, angle) * drop.Rotation;
            }
            var size = drop.Filter.sharedMesh.bounds.size;
            var scale = drop.Body.localScale;
            scale.x = Mathf.Max(scale.x, pixelWorldSize.x * 1.05f / Mathf.Max(.001f, size.x));
            if (drop.Settled)
                scale.z = Mathf.Max(scale.z, pixelWorldSize.y * 1.05f / Mathf.Max(.001f, size.z));
            else
                scale.y = Mathf.Max(scale.y, pixelWorldSize.y * 1.05f / Mathf.Max(.001f, size.y));
            drop.Body.localScale = scale;
            var red = sourceTint * drop.Shade;
            if (drop.Kind == 1) red = context.RemapBlood(red * .55f);
            else if (drop.Kind == 2) red = new Color(.68f, .61f, .51f, 1f) * drop.Shade;
            else red = context.RemapBlood(drop.Settled ? red * .92f : red);
            red.a = fade;
            properties.Clear();
            properties.SetVector(PixelWorldSizeId, new Vector4(pixelWorldSize.x, pixelWorldSize.y, 0f, 0f));
            properties.SetColor(BaseColorId, red);
            var art = context.ArtDirection;
            if (art != BloodArtDirection.Baseline)
            {
                properties.SetFloat(BloodArtStyleId, (int)art);
                properties.SetFloat(BloodOxidationId, Mathf.Clamp01((age - .30f) / 3.8f));
            }
            drop.Renderer.SetPropertyBlock(properties);
            DrawContactShadow(ref drop, fade);
        }

        private void DrawContactShadow(ref Drop drop, float fade)
        {
            Vector3 contact = drop.SurfacePoint;
            Vector2 normal = drop.SurfaceNormal;
            if (!drop.Settled)
            {
                int count = Physics2D.Raycast(drop.Position, Vector2.down, terrain, hits, 6f);
                bool found = false;
                for (int i = 0; i < count; i++)
                    if (hits[i].normal.y > .5f)
                    {
                        contact = new Vector3(hits[i].point.x, hits[i].point.y, drop.Position.z);
                        normal = hits[i].normal; found = true; break;
                    }
                if (!found) { drop.Rim.gameObject.SetActive(false); return; }
            }
            drop.Rim.gameObject.SetActive(true);
            float height = Mathf.Max(0f, drop.Position.y - contact.y);
            float size = drop.Settled ? Mathf.Sqrt(drop.Radius * .10f) * 2.65f : drop.Radius * (1.5f + height * .12f);
            if (drop.Kind != 0) size = drop.Radius * 1.5f;
            drop.Rim.position = contact + new Vector3(normal.x, normal.y, 0f) * .005f;
            drop.Rim.rotation = Quaternion.FromToRotation(Vector3.up, new Vector3(normal.x, normal.y, 0f));
            drop.Rim.localScale = new Vector3(size, .008f, size * .8f);
            properties.Clear();
            properties.SetVector(PixelWorldSizeId, new Vector4(pixelWorldSize.x, pixelWorldSize.y, 0f, 0f));
            properties.SetColor(BaseColorId, new Color(.008f, .005f, .01f, fade * (drop.Settled ? .30f : .44f) / (1f + height)));
            var art = context.ArtDirection;
            if (art != BloodArtDirection.Baseline)
                properties.SetFloat(BloodArtStyleId, (int)art);
            drop.RimRenderer.SetPropertyBlock(properties);
        }

        public void Stop() => Finish();

        private void PrepareStrands()
        {
            if (!strandRoot) strandRoot = MakeRenderer("Viscous blood threads", out strandRenderer, out strandFilter);
            if (!strandMesh)
            {
                strandMesh = new Mesh { name = "Pixel plasma threads", hideFlags = HideFlags.HideAndDontSave };
                strandMesh.MarkDynamic();
            }
            strandFilter.sharedMesh = strandMesh;
            strandRenderer.sharedMaterial = resources.DropMaterial;
        }

        private void DrawStrands()
        {
            if (!strandRoot || !playing) return;
            strandVertices.Clear(); strandTriangles.Clear(); strandColors.Clear(); LiveStrands = 0;
            const int sections = BloodVisualResources.StrandSections, sides = 4;
            for (int i = 0; i < 24; i++)
            {
                if (i % 6 == 5) continue;
                ref var a = ref drops[i]; ref var b = ref drops[i + 1];
                if (elapsed >= a.Life || elapsed >= b.Life || a.Settled && b.Settled || a.StrandWidth <= 0f) continue;
                float fade = Mathf.Min(FadeAt(a.Life), FadeAt(b.Life));
                if (fade < .015f) continue;
                float distance = Vector3.Distance(a.Position, b.Position);
                if (elapsed >= a.StrandLife || distance > a.StrandLimit) continue;
                float neck = Mathf.Pow(1f - elapsed / a.StrandLife, .65f);
                float radius = Mathf.Min(.08f, Mathf.Min(a.Radius, b.Radius) * .9f) * neck * a.StrandWidth;
                if (radius < .008f || distance < .02f) continue;
                float pixelRadius = Mathf.Max(pixelWorldSize.x, pixelWorldSize.y) * .75f;
                radius = Mathf.Max(radius, pixelRadius);
                var start = a.Position;
                var end = b.Position;
                var direction = (end - start).normalized;
                var normal = viewCamera ? viewCamera.transform.forward : Vector3.forward;
                var side = Vector3.Cross(direction, normal);
                if (side.sqrMagnitude < .001f) side = Vector3.Cross(direction, Vector3.up);
                side.Normalize(); normal = Vector3.Cross(side, direction).normalized;
                int first = strandVertices.Count;
                for (int section = 0; section <= sections; section++)
                {
                    float t = (float)section / sections;
                    var center = Vector3.Lerp(start, end, t);
                    center += Vector3.down * Mathf.Sin(t * Mathf.PI) * (distance * .13f + elapsed * .04f);
                    BloodVisualResources.GetStrandProfile(section, a.Variant, out float profileWidth, out float shade);
                    // Keep the narrow rings visible on the same pixel grid as the spray.
                    float width = Mathf.Max(pixelRadius * .7f, radius * profileWidth);
                    var color = new Color(shade, shade, shade, fade);
                    for (int s = 0; s < sides; s++)
                    {
                        float angle = s * Mathf.PI * 2f / sides;
                        strandVertices.Add(center + side * Mathf.Cos(angle) * width + normal * Mathf.Sin(angle) * width * .15f);
                        strandColors.Add(color);
                    }
                    if (section == 0) continue;
                    int ring = first + section * sides, previous = ring - sides;
                    for (int s = 0; s < sides; s++)
                    {
                        int next = (s + 1) % sides;
                        strandTriangles.Add(previous + s); strandTriangles.Add(ring + s); strandTriangles.Add(ring + next);
                        strandTriangles.Add(previous + s); strandTriangles.Add(ring + next); strandTriangles.Add(previous + next);
                    }
                }
                LiveStrands++;
            }
            strandMesh.Clear();
            if (LiveStrands != 0)
            {
                strandMesh.SetVertices(strandVertices); strandMesh.SetColors(strandColors); strandMesh.SetTriangles(strandTriangles, 0);
                strandMesh.RecalculateNormals(); strandMesh.RecalculateBounds();
                strandProperties.Clear();
                strandProperties.SetVector(PixelWorldSizeId, new Vector4(pixelWorldSize.x, pixelWorldSize.y, 0f, 0f));
                strandProperties.SetColor(BaseColorId, context.RemapBlood(sourceTint * new Color(.9f,.9f,.9f,1f)));
                var art = context.ArtDirection;
                if (art != BloodArtDirection.Baseline)
                {
                    strandProperties.SetFloat(IsStrandId, 1f);
                    strandProperties.SetFloat(StrandBreakId, Mathf.Clamp01(elapsed / .34f));
                    strandProperties.SetFloat(BloodArtStyleId, (int)art);
                }
                strandRenderer.SetPropertyBlock(strandProperties);
            }
            else
            {
                strandProperties.Clear();
                strandRenderer.SetPropertyBlock(strandProperties);
            }
            strandRoot.gameObject.SetActive(LiveStrands != 0);
        }

        private float FadeAt(float life) => 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(life - 1.1f, life, elapsed));

        private void Finish()
        {
            var oldLifetime = lifetime;
            lifetime = null;
            try
            {
                if (context != null) { context.PaletteChanged -= OnPaletteChanged; context.ArtDirectionChanged -= OnPaletteChanged; }
                RestoreGroundParticles();
                if (playing)
                {
                    context.ActiveBursts = Mathf.Max(0, context.ActiveBursts - 1);
                }
                playing = false;
                LiveDrops = 0;
                HideDebris();
                LiveStrands = 0;
                if (strandRoot) strandRoot.gameObject.SetActive(false);
                foreach (var drop in drops)
                {
                    if (drop.Body) drop.Body.gameObject.SetActive(false);
                    if (drop.Rim) drop.Rim.gameObject.SetActive(false);
                }
            }
            finally
            {
                oldLifetime?.Dispose();
            }
        }

        protected virtual void OnDisable() => Stop();
        protected virtual void OnDestroy()
        {
            Stop();
            groundEmitterPool.Clear();
            if (strandMesh) Destroy(strandMesh);
            if (visuals) Destroy(visuals.gameObject);
        }
    }
}
