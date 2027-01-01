using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render
{
    public sealed partial class BloodFormation
    {
        public sealed class Scatter : IDisposable
        {
            private static readonly int ModeId = Shader.PropertyToID("_Mode");
            private static readonly int NoiseTexId = Shader.PropertyToID("_NoiseTex");
            private static readonly int CloudTexId = Shader.PropertyToID("_CloudTex");
            private static readonly int ClockId = Shader.PropertyToID("_Clock");
            private static readonly int LiquidSurfaceId = Shader.PropertyToID("_LiquidSurface");
            private static readonly int ZTestId = Shader.PropertyToID("_ZTest");

            private struct FastRandom
            {
                private uint state;
                public FastRandom(uint seed) => state = seed;
                public uint NextUInt()
                {
                    uint z = state += 0x9e3779b9u;
                    z = (z ^ (z >> 16)) * 0x85ebca6bu;
                    z = (z ^ (z >> 13)) * 0xc2b2ae35u;
                    return z ^ (z >> 16);
                }
                public float NextFloat() => (NextUInt() >> 8) * (1f / 16777216f);
                public float Range(float low, float high) => low + (high - low) * NextFloat();
                public int NextInt(int maxExclusive) => (int)((ulong)NextUInt() * (uint)maxExclusive >> 32);
            }

            internal struct Flight
            {
                public Vector3 Start, Away, Velocity, Gravity, Side, GatherArc;
                public float Delay, Life, Drag, Width, Wobble, Frequency, Phase, SinPhase, FadeFrom;
                public float PeelStart, ReleasedAt;
                public bool Free;
                public Vector3 ReleasedPoint;
                public Vector3 Anchor;
                public bool Refined, Leader;
                public Color Color;
            }
            public int VisibleCount { get; private set; }
            public readonly float Started;
            public float Duration { get; private set; }
            // Only idle particle rigs are parked here. Active releases and new
            // arrivals never share a renderer, material clock or trajectory.
            internal sealed class ParticleBatch
            {
                public readonly GameObject Root;
                public readonly Mesh Quad;
                public readonly Material Drops, Lines;
                public readonly ParticleSystem Beads, Spray, Strands;
                public readonly ParticleSystemRenderer BeadsRenderer, SprayRenderer, StrandsRenderer;
                public readonly ParticleSystem.Particle[] MainPoints = new ParticleSystem.Particle[256];
                public ParticleSystem.Particle[] FinePoints;
                public readonly ParticleSystem.Particle[] LinePoints = new ParticleSystem.Particle[28];
                public Flight[] Main, Fine;
                public readonly Flight[][] FlightGroups = new Flight[2][];
                public readonly Dictionary<Sprite, Vector3[]> GatherTargetCache = new();
                // This batch is exclusive for the whole flight. Never share targets across active attacks.
                public readonly Vector3[] Origins = new Vector3[280], LocalOrigins = new Vector3[280], Smooth = new Vector3[280];
                public readonly Vector3[] Directions = new Vector3[6];
                public readonly float[] Phases = new float[6], Swirls = new float[6], Angles = new float[280];
                public readonly float[] ContactSorted = new float[120], ContactTargetX = new float[120], ContactTargetY = new float[120], ContactTargetZSq = new float[120];
                public readonly int[] Order = new int[280];
                public readonly Vector3[][] Targets = new Vector3[6][];
                public ContactField Field;
                public int LastDropCount, LastSprayCount, LastStrandCount;
                private readonly float defaultDepth;
                private readonly bool hasZTest;
                private int lastQueue = -1, lastObjectLayer = -1, lastSortingLayer = int.MinValue, lastSortingOrder = int.MinValue;
                private uint lastRenderMask = uint.MaxValue;
                private SpriteMaskInteraction lastMask = (SpriteMaskInteraction)(-1);
                private float lastZTest = float.NaN, lastLiquidX = float.NaN, lastLiquidY = float.NaN;
                private Material lastSourceMaterial;
                private float lastSourceMaterialZTest;

                public ParticleBatch(BloodFormation owner)
                {
                    Root = new GameObject("Blood formation particles") { hideFlags = HideFlags.HideAndDontSave };
                    Root.SetActive(false);
                    Quad = new Mesh { name = "Owned wet blood quad", hideFlags = HideFlags.HideAndDontSave };
                    Quad.vertices = new[] { new Vector3(-.5f,-.5f),new Vector3(-.5f,.5f),new Vector3(.5f,.5f),new Vector3(.5f,-.5f) };
                    Quad.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
                    Quad.triangles = new[] { 0,1,2,0,2,3 };
                    Material Make(int mode)
                    {
                        var value = new Material(owner.bodyShader) { hideFlags = HideFlags.HideAndDontSave };
                        value.SetFloat(ModeId, mode);
                        value.SetTexture(NoiseTexId, owner.flowTexture);
                        value.SetTexture(CloudTexId, owner.mistTexture);
                        return value;
                    }
                    Drops = Make(2); Lines = Make(3);
                    hasZTest = Drops.HasProperty(ZTestId);
                    defaultDepth = hasZTest ? Drops.GetFloat(ZTestId) : 4f;
                    lastSourceMaterialZTest = defaultDepth;
                    ParticleSystem Create(string name, Material material, int capacity, out ParticleSystemRenderer view)
                    {
                        var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
                        go.transform.SetParent(Root.transform, false);
                        var value = go.AddComponent<ParticleSystem>();
                        var main = value.main;
                        main.playOnAwake = false; main.loop = false; main.simulationSpace = ParticleSystemSimulationSpace.World;
                        main.maxParticles = capacity; main.startSize3D = true; main.startLifetime = 10;
                        var emission = value.emission; emission.enabled = false;
                        var shape = value.shape; shape.enabled = false;
                        view = value.GetComponent<ParticleSystemRenderer>();
                        view.sharedMaterial = material; view.renderMode = ParticleSystemRenderMode.Mesh;
                        view.mesh = Quad; view.alignment = ParticleSystemRenderSpace.World; view.maxParticleSize = 1;
                        view.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; view.receiveShadows = false;
                        view.enabled = false;
                        value.useAutoRandomSeed = false; value.randomSeed = 1;
                        return value;
                    }
                    Beads = Create("Outward wet drops", Drops, MainPoints.Length, out BeadsRenderer);
                    Spray = Create("Outward fine spray", Drops, 160, out SprayRenderer);
                    Strands = Create("Short detached blood tails", Lines, LinePoints.Length, out StrandsRenderer);
                }

                public void Begin(Pose pose, BloodFormation owner, bool needSpray)
                {
                    GatherTargetCache.Clear();
                    var sourceMat = pose.material;
                    if (!ReferenceEquals(sourceMat, lastSourceMaterial))
                    {
                        lastSourceMaterial = sourceMat;
                        lastSourceMaterialZTest = sourceMat && sourceMat.HasProperty(ZTestId) ? sourceMat.GetFloat(ZTestId) : defaultDepth;
                    }
                    int queue = Mathf.Max(3020, sourceMat ? sourceMat.renderQueue : 3020);
                    float zTest = lastSourceMaterialZTest;
                    if (lastLiquidX != owner.wetHighlight || lastLiquidY != owner.edgeShade)
                    {
                        lastLiquidX = owner.wetHighlight; lastLiquidY = owner.edgeShade;
                        var liquid = new Vector4(owner.wetHighlight, owner.edgeShade, 0, 0);
                        Drops.SetVector(LiquidSurfaceId, liquid);
                        Lines.SetVector(LiquidSurfaceId, liquid);
                    }
                    if (lastQueue != queue)
                    {
                        lastQueue = queue;
                        Drops.renderQueue = queue;
                        Lines.renderQueue = queue;
                    }
                    if (hasZTest && lastZTest != zTest)
                    {
                        lastZTest = zTest;
                        Drops.SetFloat(ZTestId, zTest);
                        Lines.SetFloat(ZTestId, zTest);
                    }
                    Drops.SetFloat(ClockId, 0f);
                    Lines.SetFloat(ClockId, 0f);

                    int order = pose.order + 1;
                    if (lastObjectLayer != pose.objectLayer)
                    {
                        lastObjectLayer = pose.objectLayer;
                        Root.layer = pose.objectLayer;
                        Beads.gameObject.layer = pose.objectLayer;
                        Spray.gameObject.layer = pose.objectLayer;
                        Strands.gameObject.layer = pose.objectLayer;
                    }
                    if (lastSortingLayer != pose.layer)
                    {
                        lastSortingLayer = pose.layer;
                        BeadsRenderer.sortingLayerID = pose.layer;
                        SprayRenderer.sortingLayerID = pose.layer;
                        StrandsRenderer.sortingLayerID = pose.layer;
                    }
                    if (lastSortingOrder != order)
                    {
                        lastSortingOrder = order;
                        BeadsRenderer.sortingOrder = order;
                        SprayRenderer.sortingOrder = order;
                        StrandsRenderer.sortingOrder = order;
                    }
                    if (lastRenderMask != pose.renderMask)
                    {
                        lastRenderMask = pose.renderMask;
                        BeadsRenderer.renderingLayerMask = pose.renderMask;
                        SprayRenderer.renderingLayerMask = pose.renderMask;
                        StrandsRenderer.renderingLayerMask = pose.renderMask;
                    }
                    if (lastMask != pose.mask)
                    {
                        lastMask = pose.mask;
                        BeadsRenderer.maskInteraction = pose.mask;
                        SprayRenderer.maskInteraction = pose.mask;
                        StrandsRenderer.maskInteraction = pose.mask;
                    }

                    Root.SetActive(true);
                    static void Reset(ParticleSystem particles, ParticleSystemRenderer view)
                    {
                        view.enabled = false;
                        particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                        particles.Play(false); particles.Pause(false);
                    }
                    Reset(Beads, BeadsRenderer);
                    if (needSpray || LastSprayCount > 0) Reset(Spray, SprayRenderer);
                    else SprayRenderer.enabled = false;
                    Reset(Strands, StrandsRenderer);
                    LastDropCount = LastSprayCount = LastStrandCount = 0;
                }

                public void Park()
                {
                    GatherTargetCache.Clear();
                    if (Root) Root.SetActive(false);
                }

                public void Release()
                {
                    GatherTargetCache.Clear();
                    lastSourceMaterial = null;
                    DestroyOwned(Root); DestroyOwned(Quad); DestroyOwned(Drops); DestroyOwned(Lines);
                }
            }

            private readonly BloodFormation owner;
            private readonly ParticleBatch batch;
            private readonly int strandCount;
            private readonly Material dropMaterial, strandMaterial;
            private readonly ParticleSystem drops, spray, strands;
            private readonly ParticleSystem.Particle[] dropPoints, sprayPoints, strandPoints;
            private readonly Flight[] heavy, fine;
            private readonly Flight[][] flightGroups;
            private readonly uint seed;
            private readonly bool compactShape, gatherOnly;
            private bool disposed, dispersed;
            internal Scatter(BloodFormation owner, Pose pose, BodyVisualSample[] samples,
                bool punchy, bool refined, uint seed, float started, Vector3 actorAtBirth,
                bool compact = false, bool gatherOnly = false)
            {
                this.owner = owner; this.seed = seed; compactShape = compact; this.gatherOnly = gatherOnly; Started = started;
                if (samples == null || samples.Length == 0) throw new InvalidOperationException("A real opaque sprite pose is required.");
                var random = new FastRandom(seed);
                batch = owner.TakeBatch();
                try
                {
                    int count = compact ? Mathf.Clamp(Mathf.RoundToInt(samples.Length * .30f), 15, 29)
                        : Mathf.Clamp(Mathf.RoundToInt(samples.Length * .25f), punchy ? 80 : 64, punchy ? 120 : 96);
                    int fineCount = compact ? 36 : refined ? 88 : punchy ? 160 : 128;
                    strandCount = compact ? 6 : refined ? 28 : punchy ? 15 : 11;
                    batch.Begin(pose, owner, needSpray: count + fineCount > batch.MainPoints.Length);
                    if (count + fineCount > batch.MainPoints.Length)
                        batch.FinePoints ??= new ParticleSystem.Particle[160];
                    drops = batch.Beads; spray = batch.Spray; strands = batch.Strands;
                    dropMaterial = batch.Drops; strandMaterial = batch.Lines;
                    dropPoints = batch.MainPoints; sprayPoints = batch.FinePoints; strandPoints = batch.LinePoints;
                    var matrix = Matrix4x4.TRS(pose.position, pose.rotation,
                        Vector3.Scale(pose.scale, new Vector3(pose.flipX ? -1 : 1, pose.flipY ? -1 : 1, 1)));
                    float scale = Mathf.Sqrt(Mathf.Abs(pose.scale.x * pose.scale.y)) * (compact ? .82f : 1f);
                    Flight[] Create(int length, bool isFine)
                    {
                        ref Flight[] storage = ref (isFine ? ref batch.Fine : ref batch.Main);
                        if (storage == null || storage.Length != length) storage = new Flight[length];
                        var result = storage;
                        int offset = random.NextInt(samples.Length);
                        for (int i = 0; i < length; i++)
                        {
                            int slot = (Mathf.FloorToInt((i + random.NextFloat()) * samples.Length / length) + offset) % samples.Length;
                            var sample = samples[slot];
                            Vector3 start = matrix.MultiplyPoint3x4(sample.point + new Vector3((random.NextFloat()-.5f)*sample.size.x*.35f,(random.NextFloat()-.5f)*sample.size.y*.35f,0));
                            start.z -= .04f;
                            Vector3 away = start - actorAtBirth; away.z = 0;
                            if (away.sqrMagnitude < .0025f) { away = pose.position - actorAtBirth; away.z = 0; }
                            if (away.sqrMagnitude < .0025f) away = Vector3.right;
                            away.Normalize();
                            Vector3 side = new(-away.y, away.x, 0);
                            bool leader = refined && !isFine && random.NextFloat() < .14f;
                            float spread = refined ? (leader ? .40f : isFine ? .98f : .78f) : .78f;
                            float angle = random.Range(-spread, spread);
                            Vector3 direction = away * Mathf.Cos(angle) + side * Mathf.Sin(angle);
                            float mass = random.NextFloat();
                            float speed = (isFine ? random.Range(1.7f, 3.35f) : random.Range(.75f, punchy ? 2.25f : 1.8f)) * Mathf.Lerp(1.12f, .72f, mass);
                            Vector3 gravity = Vector3.down * random.Range(.9f, 2.6f) * Mathf.Lerp(.35f, 1, mass);
                            if (refined)
                            {
                                mass = leader ? random.Range(.75f, 1) : isFine ? random.Range(0,.22f) : random.Range(.25f,.70f);
                                speed = leader ? random.Range(.68f,1.28f) : isFine ? random.Range(1.85f,3.3f) : random.Range(.92f,2.05f);
                                gravity = Vector3.down * (leader ? random.Range(1.9f,2.8f) : isFine ? random.Range(.35f,.85f) : random.Range(.85f,1.7f));
                            }
                            float inwardGravity = Vector3.Dot(gravity, away);
                            if (inwardGravity < 0) gravity -= away * inwardGravity;
                            float delay = random.Range(0, isFine ? .14f : .10f);
                            float life = isFine ? random.Range(.25f, .64f) : random.Range(.35f, punchy ? .73f : .67f);
                            var color = Color.Lerp(owner.bloodDark, owner.bloodLight, random.Range(.18f, 1));
                            color.a = owner.opacity * random.Range(.70f, 1);
                            color = owner.Map(color);
                            float width = isFine ? random.Range(.013f,.034f) : random.Range(.035f,.105f) * Mathf.Lerp(.82f,1.15f,mass);
                            float drag = random.Range(1.2f, isFine?2.6f:3.7f), wobble = random.Range(.012f,.065f), frequency = random.Range(8,17);
                            float phase = random.Range(0,Mathf.PI*2), fadeFrom = random.Range(.18f,.50f);
                            if (refined)
                            {
                                delay = leader ? random.Range(0,.035f) : isFine ? random.Range(.05f,.16f) : random.Range(.015f,.10f);
                                life = leader ? random.Range(.54f,.77f) : isFine ? random.Range(.25f,.55f) : random.Range(.35f,.64f);
                                width = leader ? random.Range(.088f,.125f) : isFine ? random.Range(.011f,.027f) : random.Range(.032f,.075f);
                                drag = leader ? random.Range(2.8f,4.2f) : isFine ? random.Range(1.1f,2.05f) : random.Range(1.6f,3.05f);
                                wobble = leader ? random.Range(.008f,.022f) : random.Range(.010f,.043f); frequency = random.Range(6,12);
                                fadeFrom = leader ? random.Range(.42f,.58f) : isFine ? random.Range(.08f,.28f) : random.Range(.22f,.44f);
                                // Separate the quick mist from the slower beads without extending the tail.
                                if (!compact && isFine)
                                {
                                    delay *= .58f; life *= .75f; speed *= 1.10f;
                                    fadeFrom *= .78f;
                                }
                                if (isFine) color.a *= .74f;
                            }
                            result[i] = new Flight { Anchor=sample.point, Start=start, Away=away, Side=side, Velocity=direction*speed,
                                Gravity=gravity, Delay=delay, Life=life, Drag=drag, Width=width*scale,
                                Wobble=wobble, Frequency=frequency, Phase=phase, SinPhase=Mathf.Sin(phase),
                                FadeFrom=fadeFrom, Color=color, Refined=refined, Leader=leader };
                            Duration = Mathf.Max(Duration, delay + life);
                        }
                        return result;
                    }
                    heavy = Create(count, false); fine = Create(fineCount, true);
                    flightGroups = batch.FlightGroups;
                    flightGroups[0] = heavy;
                    flightGroups[1] = fine;
                }
                catch
                {
                    batch.Release();
                    throw;
                }
            }
            private static Vector3 Position(in Flight flight, float age)
            {
                age = Mathf.Max(0, age);
                float travel = (1 - Mathf.Exp(-flight.Drag * age)) / flight.Drag;
                float flutter = (Mathf.Sin(flight.Phase + age * flight.Frequency) - flight.SinPhase) * flight.Wobble * (1 - Mathf.Exp(-age * 8));
                return flight.Start + flight.Velocity * travel + flight.Gravity * (.5f * age * age) + flight.Side * flutter;
            }
            // The first kick is part of release only. The extra radial displacement
            // approaches a fixed distance, so the droplets slow down under drag
            // without reversing into the actor or extending the authored lifetime.
            private static Vector3 ReleasePoint(in Flight flight, float age, float kick)
            {
                var point = Position(flight, age);
                if (kick <= 0 || age <= 0) return point;
                float burst = 1f - Mathf.Exp(-13f * age);
                return point + flight.Away * (kick * burst) + flight.Gravity * (.16f * age * age);
            }

            private static void PositionAndDerivative(in Flight flight, float age, out Vector3 point, out Vector3 dpdt)
            {
                float expDrag = Mathf.Exp(-flight.Drag * age);
                float travel = (1f - expDrag) / flight.Drag;
                float exp8 = Mathf.Exp(-8f * age);
                float oneMinusExp8 = 1f - exp8;
                float phi = flight.Phase + age * flight.Frequency;
                float sinDelta = Mathf.Sin(phi) - flight.SinPhase;
                float flutter = sinDelta * flight.Wobble * oneMinusExp8;
                point = flight.Start + flight.Velocity * travel + flight.Gravity * (.5f * age * age) + flight.Side * flutter;
                float dFlutter = flight.Wobble * (flight.Frequency * Mathf.Cos(phi) * oneMinusExp8 + 8f * exp8 * sinDelta);
                dpdt = flight.Velocity * expDrag + flight.Gravity * age + flight.Side * dFlutter;
            }

            private static void ReleasePointAndVelocity(in Flight flight, float age, float kick, out Vector3 point, out Vector3 velocity)
            {
                if (age < 0f) age = 0f;
                PositionAndDerivative(flight, age, out point, out var dpdt);
                if (kick > 0f && age > 0f)
                {
                    float exp13 = Mathf.Exp(-13f * age);
                    point += flight.Away * (kick * (1f - exp13)) + flight.Gravity * (.16f * age * age);
                    dpdt += flight.Away * (kick * 13f * exp13) + flight.Gravity * (.32f * age);
                }
                velocity = dpdt * Mathf.Min(age, .022f);
            }

            private static void ApplyParticles(ParticleSystem system, ParticleSystemRenderer view,
                ParticleSystem.Particle[] buffer, int count, ref int lastCount, bool visible)
            {
                if (count > 0)
                {
                    system.SetParticles(buffer, count);
                    if (view.enabled != visible) view.enabled = visible;
                }
                else
                {
                    if (lastCount > 0) system.SetParticles(buffer, 0);
                    if (view.enabled) view.enabled = false;
                }
                lastCount = count;
            }

            private static ParticleSystem.Particle Particle(Vector3 point, Vector3 velocity, float length, float width, Color color, int index)
                => new() { position=point, startSize3D=new Vector3(length,width,1), startColor=color,
                    rotation3D=new Vector3(0,0,Mathf.Atan2(velocity.y,velocity.x)*Mathf.Rad2Deg),
                    startLifetime=10, remainingLifetime=10, randomSeed=(uint)(index+1) };
            public void Draw(float age)
            {
                if (disposed) return;
                if (gatherOnly || gatherMode) throw new InvalidOperationException("Gather-configured droplets cannot switch to dispersal.");
                dispersed = true;
                int liveDrops = 0, liveSpray = 0, strandIndex = 0, visible = 0;
                int mainCapacity = dropPoints.Length;
                void Update(Flight[] flights, bool isFine)
                {
                    float delayScale = compactShape ? 1f : isFine ? .67f : .35f;
                    float fadeInInv = compactShape ? (1f / .025f) : (1f / .016f);
                    for (int i = 0; i < flights.Length; i++)
                    {
                        ref var f = ref flights[i];
                        float local = age - f.Delay * delayScale;
                        if (local < 0 || local >= f.Life) continue;
                        float u = local / f.Life;
                        float kick = compactShape ? 0f : f.Leader ? .34f : isFine ? .21f : .16f;
                        ReleasePointAndVelocity(f, local, kick, out var point, out var velocity);

                        float fade = Mathf.SmoothStep(0,1,local * fadeInInv) * (1 - Mathf.SmoothStep(0,1,Mathf.InverseLerp(f.FadeFrom,1,u)));
                        float shrink = f.Refined && f.Leader ? Mathf.SmoothStep(0,1,Mathf.InverseLerp(.30f,1,u)) : Mathf.SmoothStep(0,1,u);
                        float width = f.Width * Mathf.Lerp(1, f.Refined && f.Leader ? .18f : .12f, shrink);
                        if (!compactShape && f.Leader) width *= Mathf.Lerp(1.42f, 1f, Mathf.SmoothStep(0, 1, u));
                        var color = f.Color; color *= Mathf.Lerp(1,.58f,u*u); color.a = f.Color.a * fade;
                        float length = width * (isFine ? 1.5f : 1.18f) + Mathf.Min(width*1.75f, velocity.magnitude*.55f);
                        var p = Particle(point, velocity, length, width, color, i);
                        if (liveDrops < mainCapacity) dropPoints[liveDrops++] = p;
                        else sprayPoints[liveSpray++] = p;
                        if (color.a > .02f) visible++;
                        if (!isFine && strandIndex < strandCount && (f.Refined ? f.Leader : i < strandCount))
                        {
                            float trail = compactShape ? (f.Refined ? .035f : .045f) : .059f;
                            Vector3 tail = ReleasePoint(f, Mathf.Max(0, local - trail), kick);
                            var lineColor = color; lineColor.a *= (f.Refined ? .52f : .42f) * (1 - Mathf.SmoothStep(0,1,Mathf.InverseLerp(.15f, f.Refined ? .55f : .62f,u)));
                            float tailLength = compactShape ? (f.Refined ? .12f : .16f) : .29f;
                            float tailWidth = compactShape ? (f.Refined ? .17f : .24f) : .26f;
                            var delta = point - tail;
                            strandPoints[strandIndex++] = Particle((point+tail)*.5f, delta, Mathf.Min(tailLength, delta.magnitude), width*tailWidth, lineColor, i);
                        }
                    }
                }
                Update(heavy, false);
                Update(fine, true);
                VisibleCount = visible;
                if (liveDrops > 0 || liveSpray > 0) dropMaterial.SetFloat(ClockId, age);
                if (strandIndex > 0) strandMaterial.SetFloat(ClockId, age);
                ApplyParticles(drops, batch.BeadsRenderer, dropPoints, liveDrops, ref batch.LastDropCount, visible: true);
                ApplyParticles(spray, batch.SprayRenderer, sprayPoints, liveSpray, ref batch.LastSprayCount, visible: true);
                ApplyParticles(strands, batch.StrandsRenderer, strandPoints, strandIndex, ref batch.LastStrandCount, visible: true);
            }
            // Incoming reuses the release flight factory and wet materials. Its
            // envelope stays visible in flight and briefly coagulates on the sprite.
            // Release never calls these methods or reads their private state.
            private bool gatherMode, followGatherEmitter;
            private Vector3[] gatherOrigins, gatherLocalOrigins, gatherTargets, referenceTargets, smoothedTargets;
            private Bounds gatherBounds;
            private Vector3 gatherActor;
            private Vector2 gatherAxis;
            private Outline gatherOutline;
            private float directionalFlow, incomingEmphasis, gatherNear, gatherFar;
            private Sprite gatherSprite;
            private ContactField contactField;
            private float previousGatherElapsed;
            private bool gatherHidden;
            private const float GatherRange = 1.4f;
            public float GatherCoverage { get; private set; }
            internal bool HasGatherTargets => gatherMode && gatherTargets != null;
            internal void SetGatherVisible(bool visible)
            {
                bool hidden = !visible;
                if (gatherHidden == hidden) return;
                gatherHidden = hidden;
                batch.BeadsRenderer.enabled = visible && batch.LastDropCount > 0;
                batch.SprayRenderer.enabled = visible && batch.LastSprayCount > 0;
                batch.StrandsRenderer.enabled = visible && batch.LastStrandCount > 0;
                if (!visible) VisibleCount = 0;
            }
            private static Matrix4x4 PoseMatrix(Pose pose) => Matrix4x4.TRS(pose.position, pose.rotation,
                Vector3.Scale(pose.scale, new Vector3(pose.flipX ? -1 : 1, pose.flipY ? -1 : 1, 1)));
            internal void SetGatherFlow(float strength, float emphasis, Vector3 actor, Outline outline, bool followEmitter = false)
            {
                if (!gatherOnly) throw new InvalidOperationException("Dispersal droplets cannot be reconfigured for gather.");
                followGatherEmitter = followEmitter;
                directionalFlow = strength;
                incomingEmphasis = emphasis;
                gatherActor = actor;
                gatherOutline = outline;
            }

            private void FindGatherAxis(BodyVisualSample[] samples, Vector3 actor)
            {
                var outline = gatherOutline.Axis == Vector2.zero ? Outline.Measure(samples) : gatherOutline;
                bool reverse = Vector2.Dot((Vector2)actor - outline.Centre, outline.Axis) > 0;
                gatherAxis = reverse ? -outline.Axis : outline.Axis;
                gatherNear = reverse ? -outline.Far : outline.Near;
                gatherFar = reverse ? -outline.Near : outline.Far;
            }

            private float AlongGatherAxis(Vector3 point) =>
                Mathf.InverseLerp(gatherNear, gatherFar, Vector2.Dot(point, gatherAxis));

            private Vector3 GatherPosition(in Flight flight, float age)
            {
                var point = Position(flight, age);
                if (flight.GatherArc == Vector3.zero) return point;
                float path = Mathf.Clamp01(age / flight.Life);
                if (compactShape || directionalFlow <= 0)
                    return point + flight.GatherArc * (4 * path * (1 - path));

                // The flight clock runs backwards. Seed large drops further around
                // the full 360-degree envelope, then accelerate into the opaque targets.
                // Soften the downward reach near the ground without removing lower approaches.
                Vector3 radial = flight.Away;
                float reach = (flight.Leader ? .76f : .32f) * path * (2f - path);
                if (radial.y < 0) reach *= Mathf.Lerp(1f, .50f, -radial.y);
                return point + radial * reach + flight.GatherArc * (path * (2.60f - 2.10f * path));
            }

            private void GatherPositionAndVelocity(in Flight flight, float age, out Vector3 point, out Vector3 velocity)
            {
                if (age < 0f) age = 0f;
                PositionAndDerivative(flight, age, out point, out var dpdt);
                if (flight.GatherArc != Vector3.zero)
                {
                    float invLife = 1f / flight.Life;
                    float path = age * invLife;
                    bool clamped = path >= 1f;
                    if (clamped) path = 1f;
                    if (compactShape || directionalFlow <= 0f)
                    {
                        point += flight.GatherArc * (4f * path * (1f - path));
                        if (!clamped) dpdt += flight.GatherArc * (4f * (1f - 2f * path) * invLife);
                    }
                    else
                    {
                        Vector3 radial = flight.Away;
                        float reachScale = flight.Leader ? .76f : .32f;
                        if (radial.y < 0f) reachScale *= Mathf.Lerp(1f, .50f, -radial.y);
                        point += radial * (reachScale * path * (2f - path)) + flight.GatherArc * (path * (2.60f - 2.10f * path));
                        if (!clamped)
                            dpdt += radial * (reachScale * (2f - 2f * path) * invLife) + flight.GatherArc * ((2.60f - 4.20f * path) * invLife);
                    }
                }
                velocity = -dpdt * Mathf.Clamp(flight.Life - age, 0f, .022f);
            }

            private static float WrapAngle(float radians)
            {
                float twoPi = Mathf.PI * 2f;
                radians %= twoPi;
                return radians < 0 ? radians + twoPi : radians;
            }

            private static float LerpRadians(float a, float b, float t)
            {
                float delta = (b - a) % (Mathf.PI * 2f);
                if (delta > Mathf.PI) delta -= Mathf.PI * 2f;
                else if (delta < -Mathf.PI) delta += Mathf.PI * 2f;
                return a + delta * t;
            }

            private void AssignOmnidirectionalRing(Flight[] flights, int slotOffset, int count, int[] order, float[] angles,
                float ringWeight, ref FastRandom random)
            {
                if (count <= 0) return;
                // Insertion sort by natural outward angle around the sprite (count <= 160, zero allocations).
                for (int i = 1; i < count; i++)
                {
                    int key = order[i];
                    float keyAngle = angles[slotOffset + key];
                    int j = i - 1;
                    while (j >= 0 && angles[slotOffset + order[j]] > keyAngle)
                    {
                        order[j + 1] = order[j];
                        j--;
                    }
                    order[j + 1] = key;
                }
                float step = Mathf.PI * 2f / count;
                float sinSum = 0, cosSum = 0;
                for (int r = 0; r < count; r++)
                {
                    float diff = angles[slotOffset + order[r]] - (r + .5f) * step;
                    sinSum += Mathf.Sin(diff);
                    cosSum += Mathf.Cos(diff);
                }
                float baseOffset = Mathf.Atan2(sinSum, cosSum);
                for (int r = 0; r < count; r++)
                {
                    int idx = order[r];
                    ref var f = ref flights[idx];
                    float natural = angles[slotOffset + idx];
                    float target = baseOffset + (r + Mathf.Lerp(.18f, .82f, random.NextFloat())) * step;
                    float angle = LerpRadians(natural, target, ringWeight) + Mathf.Lerp(-.14f, .14f, random.NextFloat());
                    var dir = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
                    f.Away = dir;
                    f.Side = new Vector3(-dir.y, dir.x, 0);
                    float speed = f.Velocity.magnitude * 1.70f;
                    f.Velocity = dir * speed;
                    f.Gravity *= dir.y < -.25f ? 0f : .22f;
                }
            }

            private void InitializeOmnidirectionalGather(Pose pose, BodyVisualSample[] samples, ref FastRandom random)
            {
                var outline = gatherOutline.Axis == Vector2.zero ? Outline.Measure(samples) : gatherOutline;
                var axis = outline.Axis.sqrMagnitude > .0001f ? outline.Axis.normalized : Vector2.right;
                var perp = new Vector2(-axis.y, axis.x);
                float perpNear = float.PositiveInfinity, perpFar = float.NegativeInfinity;
                for (int i = 0; i < samples.Length; i++)
                {
                    float d = Vector2.Dot(samples[i].point, perp);
                    if (d < perpNear) perpNear = d;
                    if (d > perpFar) perpFar = d;
                }
                float axisSpan = Mathf.Max(.0001f, outline.Far - outline.Near);
                float perpSpan = Mathf.Max(.0001f, perpFar - perpNear);
                float flipX = (pose.flipX ? -1f : 1f) * (pose.scale.x < 0 ? -1f : 1f);
                float flipY = (pose.flipY ? -1f : 1f) * (pose.scale.y < 0 ? -1f : 1f);
                var angles = batch.Angles;
                var order = batch.Order;

                int slot = 0;
                foreach (var group in flightGroups)
                {
                    for (int i = 0; i < group.Length; i++)
                    {
                        var local = gatherLocalOrigins[slot];
                        float u = (Vector2.Dot(local, axis) - outline.Near) / axisSpan * 2f - 1f;
                        float v = (Vector2.Dot(local, perp) - perpNear) / perpSpan * 2f - 1f;
                        var localOut = axis * u + perp * v;
                        if (localOut.sqrMagnitude < .04f)
                        {
                            angles[slot] = WrapAngle(random.NextFloat() * Mathf.PI * 2f);
                        }
                        else
                        {
                            var worldOut = pose.rotation * new Vector3(localOut.x * flipX, localOut.y * flipY, 0);
                            angles[slot] = WrapAngle(Mathf.Atan2(worldOut.y, worldOut.x));
                        }
                        slot++;
                    }
                }

                // Stratify hero leaders, regular heavy drops, and fine spray independently around 360 degrees
                // while aligning each drop with its outward silhouette sector so none spawn inside the sprite.
                int leaderCount = 0, regularCount = 0;
                for (int i = 0; i < heavy.Length; i++)
                {
                    if (heavy[i].Leader) order[leaderCount++] = i;
                }
                AssignOmnidirectionalRing(heavy, 0, leaderCount, order, angles, .82f, ref random);
                for (int i = 0; i < heavy.Length; i++)
                {
                    if (!heavy[i].Leader) order[regularCount++] = i;
                }
                AssignOmnidirectionalRing(heavy, 0, regularCount, order, angles, .68f, ref random);
                for (int i = 0; i < fine.Length; i++) order[i] = i;
                AssignOmnidirectionalRing(fine, heavy.Length, fine.Length, order, angles, .72f, ref random);
            }

            public void DrawGather(float progress, float elapsed, Pose pose, BodyVisualSample[] samples, float cohesion = 0, float peel = -1)
            {
                if (disposed) return;
                if (!gatherOnly || dispersed) throw new InvalidOperationException("Dispersal droplets cannot run gather playback.");
                if (pose == null || !pose.sprite) { SetGatherVisible(false); return; }
                SetGatherVisible(true);
                progress = Mathf.Clamp01(progress);
                bool hasOutline = samples is { Length: > 0 };
                if (!gatherMode && !hasOutline) throw new InvalidOperationException("Gather targets require the sprite's opaque pixels.");
                var matrix = PoseMatrix(pose);
                int total = heavy.Length + fine.Length;
                if (!gatherMode)
                {
                    gatherMode = true;
                    gatherOrigins = batch.Origins; gatherLocalOrigins = batch.LocalOrigins;
                    gatherBounds = pose.sprite.bounds;
                    var inverse = matrix.inverse;
                    if (directionalFlow > 0) FindGatherAxis(samples, inverse.MultiplyPoint3x4(gatherActor));
                    uint variationSeed = compactShape
                        ? (uint)heavy.Length * 257u + (uint)fine.Length * 1031u + 1709u
                        : seed ^ 0xb5297a4du;
                    var random = new FastRandom(variationSeed);
                    int slot = 0;
                    foreach (var group in flightGroups)
                        for (int i = 0; i < group.Length; i++)
                        {
                            gatherOrigins[slot] = group[i].Start;
                            gatherLocalOrigins[slot++] = inverse.MultiplyPoint3x4(group[i].Start);
                        }
                    InitializeOmnidirectionalGather(pose, samples, ref random);
                    slot = 0;
                    foreach (var group in flightGroups)
                    {
                        bool isFine = ReferenceEquals(group, fine);
                        for (int i = 0; i < group.Length; i++)
                        {
                            ref var f = ref group[i];
                            var localOrigin = gatherLocalOrigins[slot++];
                            // Make the incoming journey legible at the game camera.
                            // These are private incoming flights; outgoing values stay intact.
                            f.Width *= isFine ? 1.7f : f.Leader ? 1.4f : 1.55f;
                            if (isFine) f.Width = Mathf.Max(f.Width, .032f * Mathf.Sqrt(Mathf.Abs(pose.scale.x * pose.scale.y)));
                            f.Color.a = Mathf.Clamp01(f.Color.a * (isFine ? 1.28f : 1.06f));
                            f.Wobble *= 1.25f; f.Frequency *= .68f;
                            f.FadeFrom = Mathf.Max(f.FadeFrom, isFine ? .48f : .58f);
                            // Larger drops establish the surface; finer drops finish later.
                            // This keeps short attacks readable while the gathering lasts longer.
                            float contact = Mathf.Max(Mathf.Lerp(isFine ? .40f : .20f, isFine ? .91f : .63f,
                                random.NextFloat()), f.Life / GatherRange + .025f);
                            contact = Mathf.Min(contact, isFine ? .94f : .63f);
                            if (directionalFlow > 0)
                            {
                                float along = AlongGatherAxis(localOrigin);
                                float grain = Mathf.Lerp(-.075f, .075f, random.NextFloat());
                                float arrival = Mathf.Lerp(.25f, .68f, along) + grain + (isFine ? .12f : 0);
                                contact = Mathf.Lerp(contact, arrival, directionalFlow * (isFine ? .70f : 1));
                                f.Life = Mathf.Min(f.Life, Mathf.Max(.1f, (contact - .018f) * GatherRange));

                                if (!isFine)
                                {
                                    float curl = Mathf.Lerp(-.50f, .50f, random.NextFloat());
                                    float lift = f.Away.y < 0
                                        ? Mathf.Lerp(.05f, .24f, random.NextFloat())
                                        : Mathf.Lerp(-.16f, .20f, random.NextFloat());
                                    f.GatherArc = (f.Side * curl + Vector3.up * lift) * directionalFlow;
                                    if (f.Leader)
                                    {
                                        f.Width *= Mathf.Lerp(1, 1.34f, directionalFlow) * Mathf.Lerp(1, 1.48f, incomingEmphasis);
                                        f.GatherArc *= Mathf.Lerp(1, 1.28f, incomingEmphasis);
                                    }
                                }
                            }
                            if (!compactShape && directionalFlow > 0)
                            {
                                // Keep the light mist one beat behind the heavy packet.
                                // No extra drops, renderers or new source of randomness.
                                if (isFine)
                                {
                                    f.Width *= .94f;
                                    contact = Mathf.Clamp(contact + .048f, .55f, .94f);
                                }
                                else
                                {
                                    f.Width *= f.Leader ? 1.08f : 1f;
                                    f.Velocity *= f.Leader ? 1.32f : 1.12f;
                                    contact = f.Leader ? Mathf.Lerp(contact, .425f, .64f)
                                        : Mathf.Lerp(contact, .515f, .35f);
                                    float start = f.Leader ? .018f : Mathf.Lerp(.05f, .23f, Mathf.Clamp01(f.Phase / (2 * Mathf.PI)));
                                    f.Life = Mathf.Max(.12f, (contact - start) * GatherRange);
                                }
                            }
                            f.Delay = (1 - contact) * GatherRange;
                        }
                    }
                    if (cohesion > 0) CohereGather(Mathf.Clamp01(cohesion));
                    // Soften lower-hemisphere spawn distance after sector cohesion so bottom drops
                    // rise cleanly from near ground level without losing 360-degree coverage.
                    if (!compactShape)
                    {
                        foreach (var group in flightGroups)
                            for (int i = 0; i < group.Length; i++)
                            {
                                ref var f = ref group[i];
                                if (f.Away.y < 0)
                                    f.Velocity *= Mathf.Lerp(1f, .60f, -f.Away.y);
                            }
                    }
                }
                // While the next outline is pending, keep the last opaque targets in the current sprite pose.
                if (hasOutline && gatherSprite != pose.sprite)
                {
                    gatherSprite = pose.sprite;
                    var gatherTargetCache = batch.GatherTargetCache;
                    if (!gatherTargetCache.TryGetValue(gatherSprite, out gatherTargets))
                    {
                        int buffer = gatherTargetCache.Count;
                        gatherTargets = buffer < batch.Targets.Length
                            ? batch.Targets[buffer] ??= new Vector3[280] : new Vector3[total];
                        if (referenceTargets == null && !compactShape)
                        {
                            // The birth pose already has an exact opaque target for every drop.
                            for (int i = 0; i < heavy.Length; i++) gatherTargets[i] = heavy[i].Anchor;
                            for (int i = 0; i < fine.Length; i++) gatherTargets[heavy.Length + i] = fine[i].Anchor;
                        }
                        else
                        {
                            var lut = owner.GetNearestLookup(gatherSprite, samples);
                            float minX = gatherBounds.min.x, minY = gatherBounds.min.y;
                            float invW = gatherBounds.size.x > 1e-5f ? 1f / gatherBounds.size.x : 0f;
                            float invH = gatherBounds.size.y > 1e-5f ? 1f / gatherBounds.size.y : 0f;
                            const float maxIdx = NearestGridSize - 1;
                            for (int i = 0; i < total; i++)
                            {
                                var p = gatherLocalOrigins[i];
                                float u = Mathf.Clamp01((p.x - minX) * invW);
                                float v = Mathf.Clamp01((p.y - minY) * invH);
                                int gx = Mathf.Clamp((int)(u * maxIdx + .5f), 0, NearestGridSize - 1);
                                int gy = Mathf.Clamp((int)(v * maxIdx + .5f), 0, NearestGridSize - 1);
                                gatherTargets[i] = lut[gy * NearestGridSize + gx];
                            }
                        }
                        gatherTargetCache.Add(gatherSprite, gatherTargets);
                    }
                }
                if (referenceTargets == null)
                {
                    referenceTargets = gatherTargets;
                    smoothedTargets = batch.Smooth;
                    Array.Copy(gatherTargets, smoothedTargets, total);
                }
                // Use the owner's clock. A frozen frame should not drift toward a different target.
                float delta = Mathf.Max(0, elapsed - previousGatherElapsed);
                previousGatherElapsed = elapsed;
                float retarget = 1 - Mathf.Exp(-delta / .035f);
                float age = (1 - Mathf.Clamp01(progress)) * GatherRange;
                float follow = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.06f, .88f, progress));
                int index = 0; float deposited = 0, weightSum = 0;
                foreach (var group in flightGroups)
                {
                    for (int i = 0; i < group.Length; i++)
                    {
                        ref var f = ref group[i];
                        float localAge = age - f.Delay;
                        // In-flight drops absorb a pose change gradually. In the last part of the flight,
                        // land on the current opaque pixel so no deposited blood floats off the sprite.
                        float contactFollow = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, .18f, localAge / f.Life));
                        var currentTarget = gatherTargets[index];
                        var filteredTarget = localAge <= 0 ? currentTarget : Vector3.Lerp(smoothedTargets[index], currentTarget, retarget);
                        smoothedTargets[index] = filteredTarget;
                        var targetPoint = Vector3.Lerp(filteredTarget, currentTarget, contactFollow);

                        var target = matrix.MultiplyPoint3x4(targetPoint); target.z -= .04f;
                        // A moving sprite can cross the screen during a gather. Carry its
                        // incoming origins in the moving sprite's space throughout the flight.
                        var origin = followGatherEmitter ? matrix.MultiplyPoint3x4(gatherLocalOrigins[index]) : gatherOrigins[index];
                        f.Start = Vector3.Lerp(origin, target, Mathf.Max(follow, contactFollow));
                        index++;
                        if (!ReferenceEquals(group, heavy)) continue;
                        float weight = f.Width * f.Width;
                        float contact = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.035f, -.035f, age - f.Delay));
                        deposited += contact * weight; weightSum += weight;
                    }
                }
                GatherCoverage = weightSum > 0 ? Mathf.Clamp01(deposited / weightSum) : 0;
                if (peel >= 0 && !runoffPrepared && peel > 0)
                {
                    var field = GetContactField();
                    for (int i = 0; i < heavy.Length; i++)
                    {
                        ref var f = ref heavy[i];
                        if (!f.Leader) continue;
                        var destination = referenceTargets[i];
                        float depth = field.Threshold(field.At(destination, gatherBounds));
                        f.PeelStart = .04f + .48f * FilmOrder(destination, gatherBounds, depth);
                    }
                    runoffPrepared = true;
                }
                DrawGatherVisible(age, progress, peel, elapsed);
            }

            private void CohereGather(float strength)
            {
                // Incoming-only 360-degree stream correlation: group drops into surrounding radial ribbons
                // rather than collapsing them onto one side. Outgoing flights remain untouched.
                var random = new FastRandom(seed ^ 0x7fa18c35u);
                var directions = batch.Directions; var phases = batch.Phases; var swirls = batch.Swirls;
                float baseAngle = random.NextFloat() * Mathf.PI * 2f;
                float sectorStep = Mathf.PI * 2f / directions.Length;
                for (int group = 0; group < directions.Length; group++)
                {
                    float angle = baseAngle + group * sectorStep + Mathf.Lerp(-.16f, .16f, random.NextFloat());
                    directions[group] = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
                    phases[group] = random.NextFloat() * 360;
                    swirls[group] = ((group & 1) == 0 ? 1f : -1f) * Mathf.Lerp(.24f, .46f, random.NextFloat());
                }
                foreach (var flights in flightGroups)
                    for (int i = 0; i < flights.Length; i++)
                    {
                        ref var flight = ref flights[i];
                        var current = flight.Away.sqrMagnitude > .0001f ? flight.Away : flight.Velocity.normalized;
                        int group = 0;
                        float best = float.NegativeInfinity;
                        for (int candidate = 0; candidate < directions.Length; candidate++)
                        {
                            float alignment = Vector3.Dot(current, directions[candidate]);
                            if (alignment > best) { best = alignment; group = candidate; }
                        }
                        float speed = flight.Velocity.magnitude;
                        var direction = Vector3.Lerp(current, directions[group], strength * .50f).normalized;
                        flight.Away = direction;
                        flight.Velocity = direction * speed;
                        flight.Side = new Vector3(-direction.y, direction.x, 0);
                        flight.Phase = Mathf.LerpAngle(flight.Phase * Mathf.Rad2Deg, phases[group], strength * .58f) * Mathf.Deg2Rad;
                        flight.SinPhase = Mathf.Sin(flight.Phase);
                        flight.Frequency = Mathf.Lerp(flight.Frequency, 7.5f + (group % 3) * .7f, strength * .45f);
                        if (flight.GatherArc != Vector3.zero)
                        {
                            float lift = flight.Away.y < 0 ? .12f : .04f;
                            var sectorArc = (flight.Side * swirls[group] + Vector3.up * lift) * directionalFlow;
                            if (flight.Leader) sectorArc *= Mathf.Lerp(1, 1.28f, incomingEmphasis);
                            flight.GatherArc = Vector3.Lerp(flight.GatherArc, sectorArc, strength * .45f);
                        }
                    }
            }

            internal sealed class ContactField
            {
                public readonly int Width, Height;
                public readonly float[] Arrival;
                public float Earliest = 1, Latest;
                public ContactField(int width, int height)
                { Width = width; Height = height; Arrival = new float[width * height]; }
                public float At(Vector3 point, Bounds bounds)
                {
                    float x = Mathf.InverseLerp(bounds.min.x, bounds.max.x, point.x) * (Width - 1);
                    float y = Mathf.InverseLerp(bounds.min.y, bounds.max.y, point.y) * (Height - 1);
                    int left = Mathf.FloorToInt(x), bottom = Mathf.FloorToInt(y);
                    int right = Mathf.Min(left + 1, Width - 1), top = Mathf.Min(bottom + 1, Height - 1);
                    return Mathf.Lerp(Mathf.Lerp(Arrival[bottom * Width + left], Arrival[bottom * Width + right], x - left),
                        Mathf.Lerp(Arrival[top * Width + left], Arrival[top * Width + right], x - left), y - bottom);
                }
                public float Threshold(float arrival) => Mathf.InverseLerp(Earliest, Mathf.Max(Earliest + .06f, Latest), arrival);
            }
            internal ContactField GetContactField()
            {
                if (contactField != null) return contactField;
                if (referenceTargets == null) throw new InvalidOperationException("Contact field requires the first gathered sprite pose.");
                var bounds = gatherBounds;
                float extent = Mathf.Max(.001f, Mathf.Max(bounds.size.x, bounds.size.y));
                int width = Mathf.Clamp(Mathf.RoundToInt(16 * bounds.size.x / extent), 4, 16);
                int height = Mathf.Clamp(Mathf.RoundToInt(16 * bounds.size.y / extent), 4, 16);
                var field = batch.Field;
                if (field == null || field.Width != width || field.Height != height)
                    field = batch.Field = new ContactField(width, height);
                field.Earliest = 1;
                field.Latest = 0;
                float spreadRate = .44f / extent;
                float invSpreadRateSq = 1f / (spreadRate * spreadRate);
                int heavyCount = heavy.Length;
                var sortedContacts = batch.ContactSorted;
                var targetX = batch.ContactTargetX;
                var targetY = batch.ContactTargetY;
                var targetZSq = batch.ContactTargetZSq;
                // Sort drops ascending by contact time so grid evaluation breaks early and rejects
                // non-improving drops with squared distance before taking a single Sqrt.
                for (int i = 0; i < heavyCount; i++)
                {
                    float c = 1f - heavy[i].Delay / GatherRange;
                    var t = referenceTargets[i];
                    float tx = t.x, ty = t.y, tzSq = t.z * t.z;
                    int j = i - 1;
                    while (j >= 0 && sortedContacts[j] > c)
                    {
                        sortedContacts[j + 1] = sortedContacts[j];
                        targetX[j + 1] = targetX[j];
                        targetY[j + 1] = targetY[j];
                        targetZSq[j + 1] = targetZSq[j];
                        j--;
                    }
                    sortedContacts[j + 1] = c;
                    targetX[j + 1] = tx;
                    targetY[j + 1] = ty;
                    targetZSq[j + 1] = tzSq;
                }
                float minX = bounds.min.x, minY = bounds.min.y;
                float stepX = width > 1 ? bounds.size.x / (width - 1) : 0f;
                float stepY = height > 1 ? bounds.size.y / (height - 1) : 0f;
                bool hasFlow = directionalFlow > 0f;
                float axisX = gatherAxis.x, axisY = gatherAxis.y;
                float invAxisSpan = gatherFar > gatherNear + 1e-6f ? 1f / (gatherFar - gatherNear) : 0f;
                // Build once for this attack, using the initial opaque targets. Later poses sample
                // the same field with their own bounds, preserving the order across animation frames.
                for (int y = 0; y < height; y++)
                {
                    float py = minY + y * stepY;
                    int rowOffset = y * width;
                    float yPhase = y * .69f;
                    for (int x = 0; x < width; x++)
                    {
                        float px = minX + x * stepX;
                        float arrival = 1f;
                        for (int drop = 0; drop < heavyCount; drop++)
                        {
                            float contact = sortedContacts[drop];
                            if (contact >= arrival) break;
                            float margin = arrival - contact;
                            float maxDistSq = margin * margin * invSpreadRateSq;
                            float dx = px - targetX[drop], dy = py - targetY[drop];
                            float distSq = dx * dx + dy * dy + targetZSq[drop];
                            if (distSq >= maxDistSq) continue;
                            arrival = contact + Mathf.Sqrt(distSq) * spreadRate;
                        }
                        if (hasFlow)
                        {
                            // A tip-side pixel waits for the flow to reach its part of the blade.
                            // Keep the irregular contact edges within each band of the silhouette.
                            float along = Mathf.Clamp01((px * axisX + py * axisY - gatherNear) * invAxisSpan);
                            float ripple = .025f * Mathf.Sin(along * 37f + yPhase);
                            float front = .20f + .465f * along + ripple;
                            if (front > arrival) arrival += (front - arrival) * directionalFlow;
                        }
                        field.Arrival[rowOffset + x] = arrival;
                        if (arrival < field.Earliest) field.Earliest = arrival;
                        if (arrival > field.Latest) field.Latest = arrival;
                    }
                }
                return contactField = field;
            }

            private bool runoffPrepared;
            // A bead can reach one nearby satellite. Bound the search to a small
            // neighbourhood in the stratified sample order. The neck grows as
            // centres approach, and their projected areas add on contact.
            private void BridgeDrops(float age, ref int strandIndex)
            {
                for (int i = 0; i < heavy.Length; i++)
                {
                    ref var lead = ref heavy[i];
                    if (!lead.Leader || age <= lead.Delay || age >= lead.Delay + lead.Life ||
                        dropPoints[i].startColor.a < 30) continue;
                    ref var a = ref dropPoints[i];
                    int best = -1;
                    float range = Mathf.Max(.19f, lead.Width * 1.6f);
                    float closest = range * range;
                    for (int n = 1; n <= 7; n++)
                    {
                        int j = (i + n) % heavy.Length;
                        ref var follower = ref heavy[j];
                        if (follower.Leader) break;
                        if (age < follower.Delay || age >= follower.Delay + follower.Life ||
                            dropPoints[j].startColor.a < 36) continue;
                        float d = (dropPoints[j].position - a.position).sqrMagnitude;
                        if (d >= closest) continue;
                        best = j; closest = d;
                    }
                    if (best < 0) continue;
                    ref var b = ref dropPoints[best];
                    var delta = b.position - a.position;
                    float distance = Mathf.Sqrt(closest);
                    float radius = .5f * (a.startSize3D.y + b.startSize3D.y);
                    float join = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(range, radius * .45f, distance));
                    if (join < .03f) continue;
                    b.position -= delta * (.45f * join);
                    float absorbed = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.54f, .98f, join));
                    var sizeA = a.startSize3D;
                    var sizeB = b.startSize3D;
                    float grow = Mathf.Sqrt(1 + absorbed * sizeB.x * sizeB.y / Mathf.Max(.00001f, sizeA.x * sizeA.y));
                    a.startSize3D = new Vector3(sizeA.x * grow, sizeA.y * grow, 1);
                    float remaining = Mathf.Sqrt(1 - absorbed);
                    b.startSize3D = new Vector3(sizeB.x * remaining, sizeB.y * remaining, 1);
                    if (absorbed >= .995f) { b = default; continue; }
                    if (strandIndex >= strandCount) continue;
                    var tint = lead.Color;
                    tint.a *= Mathf.Min(a.startColor.a, b.startColor.a) / 255f * .92f;
                    strandPoints[strandIndex++] = Particle((a.position + b.position) * .5f, delta,
                        (a.position - b.position).magnitude + .018f, radius * Mathf.Lerp(.14f, .73f, join), tint, i);
                }
            }

            // Reuse landed drops for the pinch-off; there is no new emitter.
            // The narrow neck follows the sprite until rupture, then the bead
            // continues from that exact world point, even during a fast swing.
            private bool DrawRunoff(ref Flight f, int index, float peel, float elapsed, ref int strandIndex, out ParticleSystem.Particle particle, out bool alive)
            {
                particle = default;
                alive = false;
                float age = Mathf.InverseLerp(f.PeelStart, .995f, peel);
                if (age <= 0) return false;
                if (age >= 1) return true;
                float sag = .08f + .29f * Mathf.Min(1f, f.Width * 4.6f);
                var axis = new Vector3(.32f * f.Away.x + .11f * f.SinPhase, -1, 0);
                var point = f.Start + axis * (sag * age * (.75f + .64f * age));
                if (!f.Free && age >= .44f)
                {
                    f.Free = true; f.ReleasedAt = elapsed; f.ReleasedPoint = point;
                }
                if (f.Free)
                {
                    float dt = Mathf.Max(0, elapsed - f.ReleasedAt);
                    point = f.ReleasedPoint + axis * (2.05f * dt + 6.8f * dt * dt);
                }
                float fade = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.53f, .98f, age));
                float width = Mathf.Min(.145f, f.Width * .57f) * Mathf.Lerp(1, .19f, 1 - fade);
                var tint = f.Color;
                tint.a *= .94f * fade;
                if (!f.Free && strandIndex < strandCount)
                {
                    var neck = point - f.Start;
                    float taper = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.12f, .47f, age));
                    strandPoints[strandIndex++] = Particle((point + f.Start) * .5f, neck,
                        neck.magnitude + .016f, width * (.12f + .54f * taper), tint, index);
                }
                particle = Particle(point, axis, width * (1.2f + .78f * Mathf.Sin(age * Mathf.PI)), width, tint, index);
                alive = true;
                return true;
            }

            private void AppendGatherStrand(in Flight f, int index, float local, float peel, Vector3 point, float width, Color color, ref int strandIndex)
            {
                if (!compactShape && directionalFlow > 0)
                {
                    // Follow the real curved path with two tapering sections. Retract
                    // into the point of contact instead of drawing across the sprite.
                    float stretch = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, .075f, local));
                    float span = Mathf.Min(f.Life - local, (peel >= 0 ? .245f : .205f) * stretch);
                    var from = point;
                    for (int segment = 0; segment < 2 && strandIndex < strandCount; segment++)
                    {
                        var to = GatherPosition(f, local + span * (segment == 0 ? .44f : 1));
                        var delta = from - to;
                        if (delta.sqrMagnitude < .000025f) break;
                        var tint = color;
                        tint.a *= segment == 0 ? .93f : .58f;
                        strandPoints[strandIndex++] = Particle((from + to) * .5f, delta, delta.magnitude + .008f,
                            width * (peel >= 0 ? (segment == 0 ? .48f : .20f) : (segment == 0 ? .30f : .13f)), tint, index);
                        from = to;
                    }
                    return;
                }
                float tailAge = Mathf.Lerp(.035f, .12f, directionalFlow);
                Vector3 tail = GatherPosition(f, Mathf.Min(f.Life, local + tailAge));
                var line = color; line.a *= Mathf.Lerp(.42f, .75f, directionalFlow);
                var deltaTail = point - tail;
                strandPoints[strandIndex++] = Particle((point + tail) * .5f, deltaTail,
                    Mathf.Min(Mathf.Lerp(.16f, .33f, directionalFlow), deltaTail.magnitude),
                    width * Mathf.Lerp(.18f, .37f, directionalFlow), line, index);
            }

            private void EvaluateGatherDrop(in Flight f, float local, float peel, bool isFine, float holdAll,
                float peelFade, float spawnInv, out Vector3 point, out Vector3 velocity, out float length, out float width, out Color color)
            {
                bool deposited = local < 0;
                float opacity;
                color = f.Color;
                if (deposited)
                {
                    // Keep actual landed blood on opaque sprite points while
                    // the authored surface takes over. This is wet matter,
                    // with ordinary alpha blending and no rim or emission.
                    width = f.Width * (isFine ? .50f : .56f);
                    opacity = holdAll * (isFine ? .30f : .68f);
                    point = f.Start; velocity = -f.Velocity;
                }
                else
                {
                    float u = Mathf.Clamp01(local / f.Life);
                    float spawn = Mathf.SmoothStep(0, 1, (1 - u) * spawnInv);
                    float merge = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, .18f, u));
                    width = f.Width * Mathf.Lerp(1, isFine ? .50f : .56f, merge);
                    opacity = spawn * Mathf.Lerp(1, isFine ? .30f : .68f, merge);
                    GatherPositionAndVelocity(f, local, out point, out velocity);
                    if (!compactShape && !isFine)
                    {
                        float squeeze = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.04f, .31f, u));
                        width *= 1 + squeeze * (1 - merge) * .34f;
                    }
                }
                color.a *= opacity;
                float velocityMag = deposited ? 0f : velocity.magnitude;
                length = width * (isFine ? 1.28f : 1.12f) + (deposited ? 0f : Mathf.Min(width * .8f, velocityMag * .40f));
                if (peel >= 0 && !isFine)
                {
                    float strain = Mathf.InverseLerp(.018f, .17f, velocityMag);
                    float stretch = deposited ? 1f : 1f + strain * (f.Leader ? .81f : .43f);
                    float press = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.012f, .135f, Mathf.Abs(local)));
                    if (deposited) color.a *= peelFade;
                    length *= Mathf.Lerp(stretch, .64f, press);
                    width *= Mathf.Lerp(1 / Mathf.Sqrt(stretch), 1.76f, press);
                }
            }

            private int UpdateGatherFlights(Flight[] flights, bool isFine, bool indexedHeavy, float age, float peel,
                float elapsed, float holdAll, float peelFade, float spawnInv,
                ref int liveDrops, ref int liveSpray, ref int strandIndex)
            {
                int visible = 0;
                int mainCapacity = dropPoints.Length;
                for (int i = 0; i < flights.Length; i++)
                {
                    ref var f = ref flights[i];
                    float local = age - f.Delay;
                    if (local >= f.Life) { if (indexedHeavy) dropPoints[i] = default; continue; }
                    bool deposited = local < 0;
                    if (deposited && peel > 0 && f.Leader && DrawRunoff(ref f, i, peel, elapsed, ref strandIndex, out var runoffParticle, out bool runoffAlive))
                    {
                        if (indexedHeavy) dropPoints[i] = runoffParticle;
                        else if (runoffAlive) dropPoints[liveDrops++] = runoffParticle;
                        if (runoffAlive && runoffParticle.startColor.a > 5) visible++;
                        continue;
                    }
                    EvaluateGatherDrop(f, local, peel, isFine, holdAll, peelFade, spawnInv,
                        out var point, out var velocity, out float length, out float width, out var color);
                    var p = Particle(point, velocity, length, width, color, i);
                    if (indexedHeavy) dropPoints[i] = p;
                    else if (liveDrops < mainCapacity) dropPoints[liveDrops++] = p;
                    else sprayPoints[liveSpray++] = p;
                    if (color.a > .02f) visible++;
                    if (!deposited && !isFine && f.Leader && strandIndex < strandCount)
                        AppendGatherStrand(f, i, local, peel, point, width, color, ref strandIndex);
                }
                return visible;
            }

            private void DrawGatherVisible(float age, float progress, float peel, float elapsed)
            {
                bool needBridge = peel >= 0f && peel < .23f;
                int strandIndex = 0, liveDrops = 0, liveSpray = 0;
                float holdAll = 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.72f, .98f, progress));
                float peelFade = peel >= 0f ? 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.0f, .35f, peel)) : 1f;
                float spawnInv = 1f / (compactShape ? .12f : .088f);

                int primary = UpdateGatherFlights(heavy, false, needBridge, age, peel, elapsed, holdAll, peelFade, spawnInv,
                    ref liveDrops, ref liveSpray, ref strandIndex);
                if (needBridge)
                {
                    BridgeDrops(age, ref strandIndex);
                    for (int i = 0; i < heavy.Length; i++)
                    {
                        if (dropPoints[i].startLifetime > 0f)
                        {
                            if (liveDrops != i) dropPoints[liveDrops] = dropPoints[i];
                            liveDrops++;
                        }
                    }
                }
                int detail = UpdateGatherFlights(fine, true, false, age, peel, elapsed, holdAll, peelFade, spawnInv,
                    ref liveDrops, ref liveSpray, ref strandIndex);
                VisibleCount = primary + detail;

                bool show = !gatherHidden;
                if (liveDrops > 0 || liveSpray > 0) dropMaterial.SetFloat(ClockId, age);
                if (strandIndex > 0) strandMaterial.SetFloat(ClockId, age);
                ApplyParticles(drops, batch.BeadsRenderer, dropPoints, liveDrops, ref batch.LastDropCount, show);
                ApplyParticles(spray, batch.SprayRenderer, sprayPoints, liveSpray, ref batch.LastSprayCount, show);
                ApplyParticles(strands, batch.StrandsRenderer, strandPoints, strandIndex, ref batch.LastStrandCount, show);
            }

            public void Dispose()
            {
                if (disposed) return; disposed = true;
                owner.active.Remove(this);
                owner.ReturnBatch(batch);
                VisibleCount = 0;
            }
        }
    }
}
