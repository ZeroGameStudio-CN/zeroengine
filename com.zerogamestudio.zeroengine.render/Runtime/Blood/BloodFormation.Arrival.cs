using System;
using UnityEngine;

namespace ZeroEngine.Render
{
    public sealed partial class BloodFormation
    {
        // A moving seam with broad rivulets and small notches. It is locked to
        // opaque sprite coordinates so bright and dark patches cannot shimmer.
        private static float FilmOrder(Vector3 p, Bounds bounds, float contact)
        {
            float u = Mathf.InverseLerp(bounds.min.x, bounds.max.x, p.x);
            float v = Mathf.InverseLerp(bounds.min.y, bounds.max.y, p.y);
            float broad = Mathf.Sin(16f * u + 4f * v + Mathf.Sin(7f * v));
            float fine = Mathf.Sin(29f * u - 12f * v + 1.6f * broad);
            return Mathf.Clamp01(.08f + .58f * contact + .24f * (1f - v) + .12f * broad + .075f * fine);
        }

        public sealed class Arrival : IDisposable
        {
            public int VisibleCount => gather.VisibleCount;
            public float BodyCoverage { get; private set; }
            public float GatherSeconds { get; }
            public string PresetId => profile.id;
            public float AcceptedCoverage { get; private set; }
            public bool UsingFallback { get; private set; }
            public int SurfaceVisibleCells => surface?.VisibleCells ?? 0;
            private readonly Display display;
            private readonly SurfaceCache displayCache;
            private readonly bool compact;
            private readonly SpriteRenderer proxy;
            private readonly Scatter gather;
            private readonly Profile profile;
            private readonly float readyPhase, nativeRevealStart, shortShapeWeight;
            private readonly bool coatedShape;
            private readonly FormationSurface surface;
            private readonly MaterialPropertyBlock properties;
            private bool disposed;
            internal Arrival(BloodFormation owner, Pose pose, BodyVisualSample[] samples,
                uint serial, float started, Vector3 actorAtBirth,
                Profile profile, SurfaceCache geometryCache, Outline outline, float gatherSeconds,
                bool compactShape = false)
            {
                this.profile = profile; readyPhase = compactShape ? 1 : owner.ReadyPhase;
                coatedShape = !compactShape && profile.reshapeSurface && profile.bloodOpacity > 0;
                float revealSpan = Mathf.InverseLerp(.24f, .51f, gatherSeconds);
                shortShapeWeight = coatedShape && FormationSurface.Supports(pose)
                    ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.28f, .49f, gatherSeconds)) : 0f;
                float normalRevealStart = Mathf.Lerp(.41f, .58f, revealSpan);
                nativeRevealStart = compactShape ? .64f : Mathf.Lerp(normalRevealStart + .07f, .73f, shortShapeWeight);
                GatherSeconds = gatherSeconds;
                compact = compactShape;
                displayCache = geometryCache;
                display = displayCache.Acquire(profile, owner.bodyShader, compact);
                proxy = display.Proxy;
                surface = display.Surface;
                properties = display.Properties;
                try
                {
                    pose.Apply(proxy);
                    gather = new Scatter(owner, pose, samples, !compactShape, true,
                        1031u + serial * 997u, started, actorAtBirth, compact: compactShape, gatherOnly: true);
                    gather.SetGatherFlow(profile.directionalFlow, profile.incomingEmphasis, actorAtBirth, outline, followEmitter: compactShape);
                }
                catch
                {
                    display.Dispose(); gather?.Dispose(); throw;
                }
            }
            public bool CanContinueWithoutOutline(Pose pose) =>
                !disposed && gather.HasGatherTargets && profile.incomingEmphasis > 0 && profile.directionalFlow > 0 && FormationSurface.Supports(pose);

            public void Draw(Pose pose, BodyVisualSample[] samples, float progress, float elapsed)
            {
                if (disposed) throw new ObjectDisposedException(nameof(Arrival));
                if (pose == null || !pose.sprite) { Suspend(); return; }
                progress = Mathf.Clamp01(progress);
                elapsed = Mathf.Max(0, elapsed);
                pose.Apply(proxy);
                gather.SetGatherVisible(true);
                bool hasOutline = samples is { Length: > 0 };
                // Draw the heavy droplets earlier without changing the owner clock or the handoff.
                float artisticProgress = Mathf.Lerp(progress, Mathf.Sqrt(progress), profile.incomingEmphasis);
                // Seed the sprite with a few droplets on the first render,
                // while its blood surface still starts from zero coverage.
                // Short actions spend more of their existing time in the wet silhouette.
                // Both endpoints stay fixed, so this never advances the source animation.
                float contactProgress = artisticProgress + .85f * shortShapeWeight * artisticProgress * (1f - artisticProgress);
                // Spend more of the existing middle beat on the blood shape, without
                // moving the source, first visible frame or final handoff.
                if (coatedShape && profile.directionalFlow > 0 && FormationSurface.Supports(pose))
                    contactProgress += .42f * (1 - shortShapeWeight) * contactProgress * (1 - contactProgress);
                bool impact = coatedShape && profile.directionalFlow > 0 && FormationSurface.Supports(pose);
                if (impact)
                {
                    // Hold the wide start briefly, then snap shut. The endpoint,
                    // native action and duration stay on the original actor clock.
                    float strike = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.22f, .58f, contactProgress));
                    contactProgress += Mathf.Lerp(-.32f, .49f, strike) * contactProgress * (1 - contactProgress);
                }
                float particlePhase = coatedShape ? Mathf.Max(.075f, contactProgress) : contactProgress;
                float surfacePhase = Mathf.Clamp01(artisticProgress / Mathf.Max(.001f, readyPhase));
                float peel = impact && profile.contactReveal > 0
                    ? Mathf.InverseLerp(profile.peelFrom, profile.peelTo, surfacePhase) : -1;
                gather.DrawGather(particlePhase, elapsed, pose, samples, profile.streamCohesion, peel);
                // The neutral preset retains the exact accepted coverage function.
                float acceptedCoverage = Mathf.SmoothStep(0, 1, gather.GatherCoverage);
                AcceptedCoverage = acceptedCoverage;
                UsingFallback = profile.bloodOpacity > 0 && !FormationSurface.Supports(pose);
                float paintPhase = Mathf.Clamp01(contactProgress / Mathf.Max(.001f, readyPhase));
                float bloodCoverage = UsingFallback ? acceptedCoverage : profile.BodyCoverage(paintPhase, acceptedCoverage);
                BodyCoverage = bloodCoverage;
                if (surface != null && !UsingFallback && profile.directionalFlow > 0)
                {
                    // Pose.Apply already sets _Fade to 1. Crossfade the original sprite
                    // with alpha so the old dissolve edge cannot light up under the blood.
                    float reveal = impact ? nativeRevealStart + .045f : nativeRevealStart;
                    float solid = peel >= 0
                        ? profile.FilmReveal(surfacePhase)
                        : Mathf.SmoothStep(0, 1, Mathf.InverseLerp(reveal, .96f, surfacePhase));
                    // The particle front paints the shape before the original
                    // colours fade up. Keep that fade continuous across cold sprite frames.
                    BodyCoverage = coatedShape ? solid : hasOutline
                        ? Mathf.Lerp(bloodCoverage, solid, profile.directionalFlow) : Mathf.Max(solid, bloodCoverage);
                    var color = pose.color; color.a *= BodyCoverage; proxy.color = color;
                }
                else if (pose.material && pose.material.HasProperty(Fade))
                {
                    proxy.GetPropertyBlock(properties); properties.SetFloat(Fade, BodyCoverage); proxy.SetPropertyBlock(properties);
                }
                else { var color = pose.color; color.a *= BodyCoverage; proxy.color = color; }
                proxy.enabled = BodyCoverage > .0001f;
                if (UsingFallback || !hasOutline) surface?.Hide();
                else
                {
                    float colourReturnPhase = peel >= 0 ? surfacePhase
                        : Mathf.InverseLerp(.15f * shortShapeWeight, 1f, surfacePhase);
                    float compression = impact ? Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.49f, .68f, contactProgress))
                        * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.72f, .93f, contactProgress))) : 0;
                    surface?.Draw(pose, samples, bloodCoverage, colourReturnPhase, gather, contactProgress, compression, peel);
                }
            }

            public void Suspend()
            {
                if (disposed) return;
                proxy.enabled = false;
                surface?.Hide();
                gather.SetGatherVisible(false);
            }
            public void Dispose()
            {
                if (disposed) return; disposed = true;
                try { gather.Dispose(); }
                finally
                {
                    displayCache.Owner.active.Remove(this);
                    displayCache.Return(display, compact);
                }
            }
        }
    }
}
