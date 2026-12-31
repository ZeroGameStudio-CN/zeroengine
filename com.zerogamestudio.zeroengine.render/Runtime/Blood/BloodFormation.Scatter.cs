using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render
{
    public sealed partial class BloodFormation
    {
        public sealed class Scatter : IDisposable
        {
            internal struct Flight
            {
                public Vector3 Start, Away, Velocity, Gravity, Side, GatherArc;
                public float Delay, Life, Drag, Width, Wobble, Frequency, Phase, FadeFrom;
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
                public readonly ParticleSystem.Particle[] MainPoints = new ParticleSystem.Particle[120];
                public readonly ParticleSystem.Particle[] FinePoints = new ParticleSystem.Particle[160];
                public readonly ParticleSystem.Particle[] LinePoints = new ParticleSystem.Particle[28];
                public Flight[] Main, Fine;
                // This batch is exclusive for the whole flight. Never share targets across active attacks.
                public readonly Vector3[] Origins = new Vector3[280], LocalOrigins = new Vector3[280], Smooth = new Vector3[280];
                public readonly Vector3[] Directions = new Vector3[6];
                public readonly float[] Phases = new float[6], Swirls = new float[6], Contacts = new float[120], Angles = new float[280];
                public readonly int[] Order = new int[280];
                public readonly Vector3[][] Targets = new Vector3[6][];
                public ContactField Field;
                private readonly float defaultDepth;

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
                        value.SetFloat("_Mode", mode);
                        value.SetTexture("_NoiseTex", owner.flowTexture);
                        value.SetTexture("_CloudTex", owner.mistTexture);
                        return value;
                    }
                    Drops = Make(2); Lines = Make(3);
                    defaultDepth = Drops.HasProperty("_ZTest") ? Drops.GetFloat("_ZTest") : 4;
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
                        value.useAutoRandomSeed = false; value.randomSeed = 1;
                        return value;
                    }
                    Beads = Create("Outward wet drops", Drops, MainPoints.Length, out BeadsRenderer);
                    Spray = Create("Outward fine spray", Drops, FinePoints.Length, out SprayRenderer);
                    Strands = Create("Short detached blood tails", Lines, LinePoints.Length, out StrandsRenderer);
                }

                public void Begin(Pose pose, BloodFormation owner)
                {
                    Root.layer = pose.objectLayer;
                    void SetMaterial(Material value)
                    {
                        value.SetFloat("_Clock", 0);
                        value.SetVector("_LiquidSurface", new Vector4(owner.wetHighlight, owner.edgeShade, 0, 0));
                        value.renderQueue = Mathf.Max(3020, pose.material ? pose.material.renderQueue : 3020);
                        if (value.HasProperty("_ZTest"))
                            value.SetFloat("_ZTest", pose.material && pose.material.HasProperty("_ZTest") ? pose.material.GetFloat("_ZTest") : defaultDepth);
                    }
                    SetMaterial(Drops); SetMaterial(Lines);
                    Root.SetActive(true);
                    void Reset(ParticleSystem particles, ParticleSystemRenderer view)
                    {
                        particles.gameObject.layer = pose.objectLayer;
                        view.sortingLayerID = pose.layer; view.sortingOrder = pose.order + 1;
                        view.renderingLayerMask = pose.renderMask; view.maskInteraction = pose.mask;
                        view.enabled = true;
                        particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                        particles.Play(false); particles.Pause(false);
                    }
                    Reset(Beads, BeadsRenderer); Reset(Spray, SprayRenderer); Reset(Strands, StrandsRenderer);
                }

                public void Release()
                {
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
                var random = new System.Random(unchecked((int)seed));
                float R() => (float)random.NextDouble();
                float Range(float low, float high) => Mathf.Lerp(low, high, R());
                batch = owner.TakeBatch();
                try
                {
                    batch.Begin(pose, owner);
                    drops = batch.Beads; spray = batch.Spray; strands = batch.Strands;
                    dropMaterial = batch.Drops; strandMaterial = batch.Lines;
                    dropPoints = batch.MainPoints; sprayPoints = batch.FinePoints; strandPoints = batch.LinePoints;
                    int count = compact ? Mathf.Clamp(Mathf.RoundToInt(samples.Length * .30f), 15, 29)
                        : Mathf.Clamp(Mathf.RoundToInt(samples.Length * .25f), punchy ? 80 : 64, punchy ? 120 : 96);
                    int fineCount = compact ? 36 : refined ? 88 : punchy ? 160 : 128;
                    strandCount = compact ? 6 : refined ? 28 : punchy ? 15 : 11;
                    var matrix = Matrix4x4.TRS(pose.position, pose.rotation,
                        Vector3.Scale(pose.scale, new Vector3(pose.flipX ? -1 : 1, pose.flipY ? -1 : 1, 1)));
                    float scale = Mathf.Sqrt(Mathf.Abs(pose.scale.x * pose.scale.y)) * (compact ? .82f : 1f);
                    Flight[] Create(int length, bool isFine)
                    {
                        ref Flight[] storage = ref (isFine ? ref batch.Fine : ref batch.Main);
                        if (storage == null || storage.Length != length) storage = new Flight[length];
                        var result = storage;
                        int offset = random.Next(samples.Length);
                        for (int i = 0; i < length; i++)
                        {
                            int slot = (Mathf.FloorToInt((i + R()) * samples.Length / length) + offset) % samples.Length;
                            var sample = samples[slot];
                            Vector3 start = matrix.MultiplyPoint3x4(sample.point + new Vector3((R()-.5f)*sample.size.x*.35f,(R()-.5f)*sample.size.y*.35f,0));
                            start.z -= .04f;
                            Vector3 away = start - actorAtBirth; away.z = 0;
                            if (away.sqrMagnitude < .0025f) { away = pose.position - actorAtBirth; away.z = 0; }
                            if (away.sqrMagnitude < .0025f) away = Vector3.right;
                            away.Normalize();
                            Vector3 side = new(-away.y, away.x, 0);
                            bool leader = refined && !isFine && R() < .14f;
                            float spread = refined ? (leader ? .40f : isFine ? .98f : .78f) : .78f;
                            float angle = Range(-spread, spread);
                            Vector3 direction = away * Mathf.Cos(angle) + side * Mathf.Sin(angle);
                            float mass = R();
                            float speed = (isFine ? Range(1.7f, 3.35f) : Range(.75f, punchy ? 2.25f : 1.8f)) * Mathf.Lerp(1.12f, .72f, mass);
                            Vector3 gravity = Vector3.down * Range(.9f, 2.6f) * Mathf.Lerp(.35f, 1, mass);
                            if (refined)
                            {
                                mass = leader ? Range(.75f, 1) : isFine ? Range(0,.22f) : Range(.25f,.70f);
                                speed = leader ? Range(.68f,1.28f) : isFine ? Range(1.85f,3.3f) : Range(.92f,2.05f);
                                gravity = Vector3.down * (leader ? Range(1.9f,2.8f) : isFine ? Range(.35f,.85f) : Range(.85f,1.7f));
                            }
                            float inwardGravity = Vector3.Dot(gravity, away);
                            if (inwardGravity < 0) gravity -= away * inwardGravity;
                            float delay = Range(0, isFine ? .14f : .10f);
                            float life = isFine ? Range(.25f, .64f) : Range(.35f, punchy ? .73f : .67f);
                            var color = Color.Lerp(owner.bloodDark, owner.bloodLight, Range(.18f, 1));
                            color.a = owner.opacity * Range(.70f, 1);
                            color = owner.Map(color);
                            float width = isFine ? Range(.013f,.034f) : Range(.035f,.105f) * Mathf.Lerp(.82f,1.15f,mass);
                            float drag = Range(1.2f, isFine?2.6f:3.7f), wobble = Range(.012f,.065f), frequency = Range(8,17);
                            float phase = Range(0,Mathf.PI*2), fadeFrom = Range(.18f,.50f);
                            if (refined)
                            {
                                delay = leader ? Range(0,.035f) : isFine ? Range(.05f,.16f) : Range(.015f,.10f);
                                life = leader ? Range(.54f,.77f) : isFine ? Range(.25f,.55f) : Range(.35f,.64f);
                                width = leader ? Range(.088f,.125f) : isFine ? Range(.011f,.027f) : Range(.032f,.075f);
                                drag = leader ? Range(2.8f,4.2f) : isFine ? Range(1.1f,2.05f) : Range(1.6f,3.05f);
                                wobble = leader ? Range(.008f,.022f) : Range(.010f,.043f); frequency = Range(6,12);
                                fadeFrom = leader ? Range(.42f,.58f) : isFine ? Range(.08f,.28f) : Range(.22f,.44f);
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
                                Wobble=wobble, Frequency=frequency, Phase=phase,
                                FadeFrom=fadeFrom, Color=color, Refined=refined, Leader=leader };
                            Duration = Mathf.Max(Duration, delay + life);
                        }
                        return result;
                    }
                    heavy = Create(count, false); fine = Create(fineCount, true);
                    flightGroups = new[] { heavy, fine };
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
                float flutter = (Mathf.Sin(flight.Phase + age * flight.Frequency) - Mathf.Sin(flight.Phase)) * flight.Wobble * (1 - Mathf.Exp(-age * 8));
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

            private static ParticleSystem.Particle Particle(Vector3 point, Vector3 velocity, float length, float width, Color color, int index)
                => new() { position=point, startSize3D=new Vector3(length,width,1), startColor=color,
                    rotation3D=new Vector3(0,0,Mathf.Atan2(velocity.y,velocity.x)*Mathf.Rad2Deg),
                    startLifetime=10, remainingLifetime=10, randomSeed=(uint)(index+1) };
            public void Draw(float age)
            {
                if (disposed) return;
                if (gatherOnly || gatherMode) throw new InvalidOperationException("Gather-configured droplets cannot switch to dispersal.");
                dispersed = true;
                Array.Clear(strandPoints, 0, strandCount);
                int Update(Flight[] flights, ParticleSystem.Particle[] points, bool isFine)
                {
                    int visible = 0, strandIndex = 0;
                    for (int i = 0; i < flights.Length; i++)
                    {
                        ref var f = ref flights[i];
                        float local = age - f.Delay * (compactShape ? 1f : isFine ? .67f : .35f);
                        if (local < 0 || local >= f.Life) { points[i] = default; continue; }
                        float u = local / f.Life;
                        float kick = compactShape ? 0f : f.Leader ? .34f : isFine ? .21f : .16f;
                        Vector3 point = ReleasePoint(f, local, kick);
                        Vector3 previous = ReleasePoint(f, Mathf.Max(0, local - .022f), kick);
                        Vector3 velocity = point - previous;

                        float fade = Mathf.SmoothStep(0,1,local/(compactShape ? .025f : .016f)) * (1 - Mathf.SmoothStep(0,1,Mathf.InverseLerp(f.FadeFrom,1,u)));
                        float shrink = f.Refined && f.Leader ? Mathf.SmoothStep(0,1,Mathf.InverseLerp(.30f,1,u)) : Mathf.SmoothStep(0,1,u);
                        float width = f.Width * Mathf.Lerp(1, f.Refined && f.Leader ? .18f : .12f, shrink);
                        if (!compactShape && f.Leader) width *= Mathf.Lerp(1.42f, 1f, Mathf.SmoothStep(0, 1, u));
                        var color = f.Color; color *= Mathf.Lerp(1,.58f,u*u); color.a = f.Color.a * fade;
                        float length = width * (isFine ? 1.5f : 1.18f) + Mathf.Min(width*1.75f, velocity.magnitude*.55f);
                        points[i] = Particle(point, velocity, length, width, color, i);
                        if (color.a > .02f) visible++;
                        if (!isFine && (f.Refined ? f.Leader && strandIndex < strandCount : i < strandCount))
                        {
                            float trail = compactShape ? (f.Refined ? .035f : .045f) : .059f;
                            Vector3 tail = ReleasePoint(f, Mathf.Max(0, local - trail), kick);
                            var lineColor = color; lineColor.a *= (f.Refined ? .52f : .42f) * (1 - Mathf.SmoothStep(0,1,Mathf.InverseLerp(.15f, f.Refined ? .55f : .62f,u)));
                            int slot = f.Refined ? strandIndex++ : i;
                            float tailLength = compactShape ? (f.Refined ? .12f : .16f) : .29f;
                            float tailWidth = compactShape ? (f.Refined ? .17f : .24f) : .26f;
                            strandPoints[slot] = Particle((point+tail)*.5f, point-tail, Mathf.Min(tailLength, (point-tail).magnitude), width*tailWidth, lineColor, i);
                        }
                    }
                    return visible;
                }
                int primary = Update(heavy, dropPoints, false), detail = Update(fine, sprayPoints, true);
                VisibleCount = primary + detail;
                dropMaterial.SetFloat("_Clock", age); strandMaterial.SetFloat("_Clock", age);
                drops.SetParticles(dropPoints, heavy.Length); spray.SetParticles(sprayPoints, fine.Length);
                strands.SetParticles(strandPoints, strandCount);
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
            private readonly Dictionary<Sprite, Vector3[]> gatherTargetCache = new();
            private const float GatherRange = 1.4f;
            public float GatherCoverage { get; private set; }
            internal bool HasGatherTargets => gatherMode && gatherTargets != null;
            internal void SetGatherVisible(bool visible)
            {
                bool hidden = !visible;
                if (gatherHidden == hidden) return;
                gatherHidden = hidden;
                batch.BeadsRenderer.enabled = visible;
                batch.SprayRenderer.enabled = visible;
                batch.StrandsRenderer.enabled = visible;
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
                float ringWeight, System.Random random)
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
                    float target = baseOffset + (r + Mathf.Lerp(.18f, .82f, (float)random.NextDouble())) * step;
                    float angle = LerpRadians(natural, target, ringWeight) + Mathf.Lerp(-.14f, .14f, (float)random.NextDouble());
                    var dir = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
                    f.Away = dir;
                    f.Side = new Vector3(-dir.y, dir.x, 0);
                    float speed = f.Velocity.magnitude * 1.70f;
                    f.Velocity = dir * speed;
                    f.Gravity *= dir.y < -.25f ? 0f : .22f;
                }
            }

            private void InitializeOmnidirectionalGather(Pose pose, BodyVisualSample[] samples, System.Random random)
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
                            angles[slot] = WrapAngle((float)random.NextDouble() * Mathf.PI * 2f);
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
                AssignOmnidirectionalRing(heavy, 0, leaderCount, order, angles, .82f, random);
                for (int i = 0; i < heavy.Length; i++)
                {
                    if (!heavy[i].Leader) order[regularCount++] = i;
                }
                AssignOmnidirectionalRing(heavy, 0, regularCount, order, angles, .68f, random);
                for (int i = 0; i < fine.Length; i++) order[i] = i;
                AssignOmnidirectionalRing(fine, heavy.Length, fine.Length, order, angles, .72f, random);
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
                    var random = new System.Random(unchecked((int)variationSeed));
                    int slot = 0;
                    foreach (var group in flightGroups)
                        for (int i = 0; i < group.Length; i++)
                        {
                            gatherOrigins[slot] = group[i].Start;
                            gatherLocalOrigins[slot++] = inverse.MultiplyPoint3x4(group[i].Start);
                        }
                    InitializeOmnidirectionalGather(pose, samples, random);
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
                                (float)random.NextDouble()), f.Life / GatherRange + .025f);
                            contact = Mathf.Min(contact, isFine ? .94f : .63f);
                            if (directionalFlow > 0)
                            {
                                float along = AlongGatherAxis(localOrigin);
                                float grain = Mathf.Lerp(-.075f, .075f, (float)random.NextDouble());
                                float arrival = Mathf.Lerp(.25f, .68f, along) + grain + (isFine ? .12f : 0);
                                contact = Mathf.Lerp(contact, arrival, directionalFlow * (isFine ? .70f : 1));
                                f.Life = Mathf.Min(f.Life, Mathf.Max(.1f, (contact - .018f) * GatherRange));

                                if (!isFine)
                                {
                                    float curl = Mathf.Lerp(-.50f, .50f, (float)random.NextDouble());
                                    float lift = f.Away.y < 0
                                        ? Mathf.Lerp(.05f, .24f, (float)random.NextDouble())
                                        : Mathf.Lerp(-.16f, .20f, (float)random.NextDouble());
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
                    if (!gatherTargetCache.TryGetValue(gatherSprite, out gatherTargets))
                    {
                        int buffer = gatherTargetCache.Count;
                        gatherTargets = buffer < batch.Targets.Length
                            ? batch.Targets[buffer] ??= new Vector3[280] : new Vector3[total];
                        var bounds = gatherSprite.bounds;
                        for (int i = 0; i < total; i++)
                        {
                            // The birth pose already has an exact opaque target for every drop.
                            // Only later animated sprites require a nearest-point search.
                            if (referenceTargets == null && !compactShape)
                            {
                                gatherTargets[i] = i < heavy.Length ? heavy[i].Anchor : fine[i - heavy.Length].Anchor;
                                continue;
                            }
                            var p = gatherLocalOrigins[i];
                            float u = Mathf.InverseLerp(gatherBounds.min.x, gatherBounds.max.x, p.x);
                            float v = Mathf.InverseLerp(gatherBounds.min.y, gatherBounds.max.y, p.y);
                            var desired = new Vector3(Mathf.Lerp(bounds.min.x, bounds.max.x, u), Mathf.Lerp(bounds.min.y, bounds.max.y, v));
                            float best = float.PositiveInfinity; Vector3 closest = default;
                            // Keep pose changes bounded even for dense sprites.
                            // Every candidate is still a real opaque surface pixel.
                            int candidates = Mathf.Min(128, samples.Length);
                            for (int candidate = 0; candidate < candidates; candidate++)
                            {
                                var point = samples[(int)((long)candidate * samples.Length / candidates)].point;
                                float dx = point.x - desired.x, dy = point.y - desired.y;
                                float distance = dx * dx + dy * dy + point.z * point.z;
                                if (distance >= best) continue;
                                best = distance; closest = point;
                            }
                            gatherTargets[i] = closest;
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
                var random = new System.Random(unchecked((int)(seed ^ 0x7fa18c35u)));
                var directions = batch.Directions; var phases = batch.Phases; var swirls = batch.Swirls;
                float baseAngle = (float)random.NextDouble() * Mathf.PI * 2f;
                float sectorStep = Mathf.PI * 2f / directions.Length;
                for (int group = 0; group < directions.Length; group++)
                {
                    float angle = baseAngle + group * sectorStep + Mathf.Lerp(-.16f, .16f, (float)random.NextDouble());
                    directions[group] = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
                    phases[group] = (float)random.NextDouble() * 360;
                    swirls[group] = ((group & 1) == 0 ? 1f : -1f) * Mathf.Lerp(.24f, .46f, (float)random.NextDouble());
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
                int width = Mathf.Clamp(Mathf.RoundToInt(24 * bounds.size.x / extent), 4, 24);
                int height = Mathf.Clamp(Mathf.RoundToInt(24 * bounds.size.y / extent), 4, 24);
                var field = batch.Field;
                if (field == null || field.Width != width || field.Height != height)
                    field = batch.Field = new ContactField(width, height);
                field.Earliest = 1;
                field.Latest = 0;
                float spreadRate = .44f / extent;
                var contacts = batch.Contacts;
                for (int drop = 0; drop < heavy.Length; drop++) contacts[drop] = 1 - heavy[drop].Delay / GatherRange;
                // Build once for this attack, using the initial opaque targets. Later poses sample
                // the same field with their own bounds, preserving the order across animation frames.
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        var point = new Vector3(Mathf.Lerp(bounds.min.x, bounds.max.x, x / (float)(width - 1)),
                            Mathf.Lerp(bounds.min.y, bounds.max.y, y / (float)(height - 1)));
                        float arrival = 1;
                        for (int drop = 0; drop < heavy.Length; drop++)
                        {
                            // A non-negative travel time cannot improve an earlier contact.
                            float contact = contacts[drop];
                            if (contact >= arrival) continue;
                            var target = referenceTargets[drop];
                            float dx = point.x - target.x, dy = point.y - target.y;
                            float spread = Mathf.Sqrt(dx * dx + dy * dy + target.z * target.z) * spreadRate;
                            arrival = Mathf.Min(arrival, contact + spread);
                        }
                        if (directionalFlow > 0)
                        {
                            // A tip-side pixel waits for the flow to reach its part of the blade.
                            // Keep the irregular contact edges within each band of the silhouette.
                            float along = AlongGatherAxis(point);
                            float ripple = .025f * Mathf.Sin(along * 37 + y * .69f);
                            float front = Mathf.Lerp(.20f, .665f, along) + ripple;
                            arrival = Mathf.Lerp(arrival, Mathf.Max(arrival, front), directionalFlow);
                        }
                        field.Arrival[y * width + x] = arrival;
                        field.Earliest = Mathf.Min(field.Earliest, arrival);
                        field.Latest = Mathf.Max(field.Latest, arrival);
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
            private bool DrawRunoff(ref Flight f, int index, float peel, float elapsed, ref int strandIndex)
            {
                float age = Mathf.InverseLerp(f.PeelStart, .995f, peel);
                if (age <= 0) return false;
                if (age >= 1) { dropPoints[index] = default; return true; }
                float sag = .08f + .29f * Mathf.Min(1f, f.Width * 4.6f);
                var axis = new Vector3(.32f * f.Away.x + .11f * Mathf.Sin(f.Phase), -1, 0);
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
                dropPoints[index] = Particle(point, axis, width * (1.2f + .78f * Mathf.Sin(age * Mathf.PI)), width, tint, index);
                return true;
            }

            private void DrawGatherVisible(float age, float progress, float peel, float elapsed)
            {
                Array.Clear(strandPoints, 0, strandCount);
                int strandIndex = 0;
                int Update(Flight[] flights, ParticleSystem.Particle[] points, bool isFine)
                {
                    int visible = 0;
                    for (int i = 0; i < flights.Length; i++)
                    {
                        ref var f = ref flights[i]; float local = age - f.Delay;
                        if (local >= f.Life) { points[i] = default; continue; }
                        Vector3 point, velocity; float width, opacity;
                        bool deposited = local < 0;
                        var color = f.Color;
                        if (deposited && peel > 0 && f.Leader && DrawRunoff(ref f, i, peel, elapsed, ref strandIndex))
                        {
                            if (points[i].startColor.a > 5) visible++;
                            continue;
                        }
                        if (deposited)
                        {
                            // Keep actual landed blood on opaque sprite points while
                            // the authored surface takes over. This is wet matter,
                            // with ordinary alpha blending and no rim or emission.
                            float hold = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.72f, .98f, progress));
                            width = f.Width * (isFine ? .50f : .56f);
                            opacity = hold * (isFine ? .30f : .68f);
                            point = f.Start; velocity = -f.Velocity;
                        }
                        else
                        {
                            float u = Mathf.Clamp01(local / f.Life);
                            float spawn = Mathf.SmoothStep(0, 1, (1 - u) / (compactShape ? .12f : .088f));
                            float merge = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, .18f, u));
                            // Incoming drops begin as readable drops, rather than the
                            // almost invisible end of a reversed disappearance curve.
                            width = f.Width * Mathf.Lerp(1, isFine ? .50f : .56f, merge);
                            opacity = spawn * Mathf.Lerp(1, isFine ? .30f : .68f, merge);
                            point = GatherPosition(f, local);
                            velocity = point - GatherPosition(f, Mathf.Min(f.Life, local + .022f));
                            if (!compactShape && !isFine)
                            {
                                float squeeze = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.04f, .31f, u));
                                width *= 1 + squeeze * (1 - merge) * .34f;
                            }
                        }
                        color.a *= opacity;
                        float length = width * (isFine ? 1.28f : 1.12f) + (deposited ? 0 : Mathf.Min(width * .8f, velocity.magnitude * .40f));
                        if (peel >= 0 && !isFine)
                        {
                            // Stretch through free flight, then flatten across the
                            // incoming direction at the contact patch.
                            float strain = Mathf.InverseLerp(.018f, .17f, velocity.magnitude);
                            float stretch = 1 + strain * (f.Leader ? .81f : .43f);
                            float distance = Mathf.Abs(local);
                            float press = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.012f, .135f, distance));
                            if (deposited)
                            {
                                stretch = 1;
                                color.a *= 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.0f, .35f, peel));
                            }
                            length *= Mathf.Lerp(stretch, .64f, press);
                            width *= Mathf.Lerp(1 / Mathf.Sqrt(stretch), 1.76f, press);
                        }
                        points[i] = Particle(point, velocity, length, width, color, i);
                        if (color.a > .02f)
                        {
                            visible++;
                        }
                        if (!deposited && !isFine && f.Leader && strandIndex < strandCount)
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
                                        width * (peel >= 0 ? (segment == 0 ? .48f : .20f) : (segment == 0 ? .30f : .13f)), tint, i);
                                    from = to;
                                }
                                continue;
                            }
                            float tailAge = Mathf.Lerp(.035f, .12f, directionalFlow);
                            Vector3 tail = GatherPosition(f, Mathf.Min(f.Life, local + tailAge));
                            var line = color; line.a *= Mathf.Lerp(.42f, .75f, directionalFlow);
                            strandPoints[strandIndex++] = Particle((point + tail) * .5f, point - tail,
                                Mathf.Min(Mathf.Lerp(.16f, .33f, directionalFlow), (point - tail).magnitude),
                                width * Mathf.Lerp(.18f, .37f, directionalFlow), line, i);
                        }
                    }
                    return visible;
                }
                int primary = Update(heavy, dropPoints, false), detail = Update(fine, sprayPoints, true);
                if (peel >= 0 && peel < .23f)
                    BridgeDrops(age, ref strandIndex);
                VisibleCount = primary + detail;

                dropMaterial.SetFloat("_Clock", age); strandMaterial.SetFloat("_Clock", age);
                drops.SetParticles(dropPoints, heavy.Length); spray.SetParticles(sprayPoints, fine.Length);
                strands.SetParticles(strandPoints, strandCount);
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
