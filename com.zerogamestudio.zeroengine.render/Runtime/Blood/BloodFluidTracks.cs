using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    public enum BloodStride : byte { None = 0, Walk = 1, Run = 2, Land = 3 }

    /// <summary>Grounded sole moisture tracker supporting arbitrary fluid profiles (Blood, Oil, etc.).</summary>
    public struct BloodSole
    {
        public const int TrailLength = 4;
        private bool primed, onFloor, nextLeft, hasFluid;
        private float lastX, lastFloor, travel, peakHeight;
        private BloodFluidProfile activeFluid;

        public int Remaining { get; private set; }
        public bool Left { get; private set; }
        public BloodFluidProfile ActiveFluid => hasFluid ? activeFluid : BloodFluidProfile.Blood;

        public void Charge(int steps) => Charge(steps, ActiveFluid);

        public void Charge(int steps, BloodFluidProfile fluid)
        {
            int max = Mathf.Max(1, fluid.FootprintSteps > 0 ? fluid.FootprintSteps : TrailLength);
            int clamped = Mathf.Clamp(steps, 0, max);
            if (clamped <= 0) return;
            if (clamped >= Remaining) { activeFluid = fluid; hasFluid = true; }
            if (clamped > Remaining) Remaining = clamped;
        }

        public void RebaseOnRoomEntry(int carriedSteps)
        {
            primed = onFloor = false; travel = peakHeight = 0f;
            Remaining = Mathf.Clamp(carriedSteps, 0, TrailLength);
        }

        public BloodStride Move(Vector2 foot, bool supported, float speed, bool stepEvent)
        {
            float dx = foot.x - lastX;
            lastX = foot.x;
            if (!primed || Mathf.Abs(dx) > 2.75f)
            {
                if (primed) this = default;
                primed = true; lastX = foot.x; lastFloor = foot.y; onFloor = supported;
                return BloodStride.None;
            }
            if (!supported)
            {
                if (onFloor) travel = 0f;
                onFloor = false; peakHeight = Mathf.Max(peakHeight, foot.y - lastFloor);
                return BloodStride.None;
            }
            bool landed = !onFloor && (peakHeight > 0.30f || lastFloor - foot.y > 0.30f);
            lastFloor = foot.y; onFloor = true; peakHeight = 0f;
            if (landed) { travel = 0f; return BloodStride.Land; }
            if (Mathf.Abs(speed) < 0.35f) { travel = 0f; return BloodStride.None; }
            travel += Mathf.Abs(dx);
            bool run = Mathf.Abs(speed) > 6f;
            if (travel < (stepEvent ? (run ? 0.875f : 0.75f) : (run ? 1.625f : 1.25f))) return BloodStride.None;
            travel = 0f;
            return run ? BloodStride.Run : BloodStride.Walk;
        }

        public float Transfer(BloodStride stride, bool touchesFluid) => Transfer(stride, touchesFluid, BloodFluidProfile.Blood, out _);

        public float Transfer(BloodStride stride, bool touchesFluid, BloodFluidProfile touchedFluid, out BloodFluidProfile stampedFluid)
        {
            stampedFluid = ActiveFluid;
            if (stride == BloodStride.None) return 0f;
            Left = nextLeft; nextLeft = !nextLeft;
            if (touchesFluid)
            {
                activeFluid = touchedFluid; hasFluid = true;
                Remaining = Mathf.Clamp(touchedFluid.FootprintSteps > 0 ? touchedFluid.FootprintSteps : TrailLength, 1, 8);
                stampedFluid = activeFluid;
                return 0f;
            }
            if (Remaining <= 0) return 0f;
            int denom = Mathf.Max(1, ActiveFluid.FootprintSteps > 0 ? ActiveFluid.FootprintSteps : TrailLength);
            stampedFluid = ActiveFluid;
            return Remaining-- / (float)denom;
        }
    }

    /// <summary>Deterministic single-dispatch footstep audio resolver for wet fluid stepping and decaying sticky dry steps.</summary>
    public sealed class BloodFootstepAudioTracker
    {
        public const float WalkMinInterval = 0.090f, SprintMinInterval = 0.065f, LandPriorityWindow = 0.110f;
        public const int MaxStickyAudioSteps = 3;
        private static readonly float[] StickyVol = { 0.19f, 0.12f, 0.06f }, StickyPMin = { 0.86f, 0.89f, 0.92f }, StickyPMax = { 0.92f, 0.95f, 0.98f };

        private int roomGen, actorId, stepSeq, stickyBudget, stickyPlayed, lastClip = -1;
        private float lastPlay = -10f, lastLand = -10f;

        public int StepSequence => stepSeq;
        public int StickyBudget => stickyBudget;
        public int StickyStepsPlayed => stickyPlayed;

        public void Reset(bool bumpRoomGeneration = false)
        {
            if (bumpRoomGeneration) roomGen++;
            actorId = stickyBudget = stickyPlayed = 0; lastPlay = lastLand = -10f; lastClip = -1;
        }

        public void SyncActor(int id)
        {
            if (id == actorId) return;
            actorId = id; stickyBudget = stickyPlayed = 0; lastPlay = lastLand = -10f; lastClip = -1;
        }

        public void NotifyWetRefill() { stickyBudget = MaxStickyAudioSteps; stickyPlayed = 0; }

        public void NotifyPartialCharge(int visualSteps)
        {
            int target = Mathf.Clamp(visualSteps, 0, MaxStickyAudioSteps);
            if (stickyBudget == 0 && target > 0) { stickyBudget = target; stickyPlayed = 0; }
            else if (target > stickyBudget) stickyBudget = target;
        }

        public bool TryEvaluate(
            int id, int currentRoomGen, float now, BloodFootstepKind kind, bool isWater, bool touchingWet, int soleRem,
            out BloodFootstepAudioCue cue, out string reason, float pitchScale = 1f)
        {
            cue = default; reason = null;
            if (!float.IsFinite(now)) { reason = "invalid_time"; return false; }
            if (currentRoomGen != roomGen) { roomGen = currentRoomGen; actorId = stickyBudget = stickyPlayed = 0; lastPlay = lastLand = -10f; }
            SyncActor(id);
            if (kind == BloodFootstepKind.Jump) { reason = "jump_excluded"; return false; }
            if (isWater) { if (touchingWet) NotifyWetRefill(); reason = "water_terrain"; return false; }

            if (!touchingWet && soleRem <= 0) stickyBudget = stickyPlayed = 0;
            else if (!touchingWet && stickyBudget == 0 && soleRem > 0) { stickyBudget = Mathf.Min(soleRem, MaxStickyAudioSteps); stickyPlayed = 0; }

            if (kind != BloodFootstepKind.Land && now - lastLand < LandPriorityWindow)
            { reason = "land_priority_window"; cue = new BloodFootstepAudioCue(false, true, false, 0, 0, 1f, 0f); return false; }
            float minGap = kind == BloodFootstepKind.Sprint ? SprintMinInterval : WalkMinInterval;
            if (kind != BloodFootstepKind.Land && now - lastPlay < minGap)
            { reason = "cooldown"; cue = new BloodFootstepAudioCue(false, true, false, 0, 0, 1f, 0f); return false; }
            if (kind == BloodFootstepKind.Land && now - lastLand < LandPriorityWindow)
            { reason = "land_duplicate"; cue = new BloodFootstepAudioCue(false, true, false, 0, 0, 1f, 0f); return false; }

            float pScale = Mathf.Clamp(float.IsFinite(pitchScale) ? pitchScale : 1f, 0.7f, 1.25f);
            if (touchingWet)
            {
                NotifyWetRefill();
                int seq = ++stepSeq; lastPlay = now; if (kind == BloodFootstepKind.Land) lastLand = now;
                float t = Hash01(seq);
                float pitch = (kind == BloodFootstepKind.Land ? Mathf.Lerp(0.68f, 0.76f, t) : kind == BloodFootstepKind.Sprint ? Mathf.Lerp(0.84f, 0.92f, t) : Mathf.Lerp(0.78f, 0.85f, t)) * pScale;
                cue = new BloodFootstepAudioCue(true, true, true, 0, seq, pitch, kind == BloodFootstepKind.Land ? 0.62f : kind == BloodFootstepKind.Sprint ? 0.50f : 0.42f);
                return true;
            }
            if (stickyPlayed < stickyBudget && stickyPlayed < MaxStickyAudioSteps)
            {
                int idx = stickyPlayed++, seq = ++stepSeq; lastPlay = now; if (kind == BloodFootstepKind.Land) lastLand = now;
                cue = new BloodFootstepAudioCue(true, false, false, idx + 1, seq, Mathf.Lerp(StickyPMin[idx], StickyPMax[idx], Hash01(seq)) * pScale, StickyVol[idx]);
                return true;
            }
            reason = "dry_clean"; return false;
        }

        public AudioClip SelectNonRepeatingClip(AudioClip[] clips, int sequence)
        {
            if (clips == null || clips.Length == 0) return null;
            int valid = 0; for (int i = 0; i < clips.Length; i++) if (clips[i]) valid++;
            if (valid == 0) return null;
            uint h = unchecked((uint)sequence * 747796405u + 2891336453u); h ^= h >> 16;
            int start = (int)(h % (uint)clips.Length);
            for (int off = 0; off < clips.Length; off++)
            {
                int idx = (start + off) % clips.Length;
                if (!clips[idx] || (valid > 1 && idx == lastClip)) continue;
                lastClip = idx; return clips[idx];
            }
            for (int i = 0; i < clips.Length; i++) if (clips[i]) { lastClip = i; return clips[i]; }
            return null;
        }

        private static float Hash01(int seq) { uint h = unchecked((uint)seq * 277803737u + 1442695041u); h ^= h >> 15; return (h & 65535u) / 65535f; }
    }

    /// <summary>Multi-fluid ground contact tracker (Collision2D ParticleSystems, timed WetZones, and slot-owned 16x16 floor patches).</summary>
    public sealed class BloodFluidContacts
    {
        private const int StreamLimit = 16, ZoneLimit = 32;
        public const int FloorPatchLimit = 10, PatchGridW = 16, PatchGridD = 16;

        private struct StreamSource { public ParticleSystem Stream; public float Time; public BloodFluidProfile Fluid; }
        private struct MutedSub { public ParticleSystem Host; public int Index; public float OriginalProbability; }
        private struct WetZone { public Vector3 Pos; public float Radius, HalfZ, ReadyAt, ExpiresAt; public BloodFluidProfile Fluid; public bool Active; }
        private sealed class FloorPatch
        {
            public Vector3 Center; public float MinX, MaxX, MinZ, MaxZ, FloorY, ExpiresAt;
            public BloodFluidProfile Fluid; public bool HasCellMask, Active;
            public readonly float[] CellReadyAt = new float[PatchGridW * PatchGridD];
        }

        private readonly StreamSource[] streams = new StreamSource[StreamLimit];
        private readonly List<MutedSub> mutedSubs = new(16);
        private readonly List<ParticleSystem> psScratch = new(8);
        private readonly WetZone[] zones = new WetZone[ZoneLimit];
        private readonly FloorPatch[] patches = new FloorPatch[FloorPatchLimit];
        private readonly ParticleSystem.Particle[] buffer = new ParticleSystem.Particle[1024];
        private int streamCur, zoneCur, patchCur;

        public bool Defer2DLanding { get; set; }
        public bool Mute2DPuddleSubEmitters { get; set; }
        public int Active { get; private set; }
        public int ActiveZones { get; private set; }
        public int ActiveFloorPatches { get; private set; }
        public int PeakSamples { get; private set; }
        public int LastHits { get; private set; }
        public int Retired2DParticles { get; private set; }
        public int MutedCollisionSubEmitters { get; private set; }
        public int TrackedMutedSubEmitters => mutedSubs.Count;

        public bool AddParticleHierarchy(GameObject root, BloodFluidProfile fluid)
        {
            if (!root) return false;
            bool added = Track(root.transform.Find("DeathBloodParticle"), fluid) | Track(root.transform.Find("DeathChunkParticle"), fluid);
            if (!added)
            {
                psScratch.Clear();
                root.GetComponentsInChildren(false, psScratch);
                for (int i = 0; i < psScratch.Count; i++) added |= TrackSystem(psScratch[i], fluid);
                psScratch.Clear();
            }
            return added;
        }

        private bool Track(Transform t, BloodFluidProfile fluid) => t && t.TryGetComponent<ParticleSystem>(out var ps) && TrackSystem(ps, fluid);

        private bool TrackSystem(ParticleSystem ps, BloodFluidProfile fluid)
        {
            if (!ps || !ps.collision.enabled || ps.collision.mode != ParticleSystemCollisionMode.Collision2D) return false;
            int idx = -1;
            for (int i = 0; i < StreamLimit; i++) { if (streams[i].Stream == ps) { idx = i; break; } if (!streams[i].Stream && idx < 0) idx = i; }
            int slot = idx < 0 ? streamCur++ % StreamLimit : idx;
            if (streams[slot].Stream && streams[slot].Stream != ps) RestoreMutedSubEmittersFor(streams[slot].Stream);
            streams[slot] = new StreamSource { Stream = ps, Time = ps.time, Fluid = fluid };
            if (Defer2DLanding || Mute2DPuddleSubEmitters) MuteCollisionSubEmitters(ps);
            return true;
        }

        private void MuteCollisionSubEmitters(ParticleSystem ps)
        {
            var sub = ps.subEmitters;
            if (!sub.enabled) return;
            for (int k = 0; k < sub.subEmittersCount; k++)
            {
                var st = sub.GetSubEmitterType(k);
                if (st != ParticleSystemSubEmitterType.Collision && st != ParticleSystemSubEmitterType.Death) continue;
                var child = sub.GetSubEmitterSystem(k);
                if (!child) continue;
                float orig = sub.GetSubEmitterEmitProbability(k);
                if (orig <= 0.0001f) continue;
                mutedSubs.Add(new MutedSub { Host = ps, Index = k, OriginalProbability = orig });
                sub.SetSubEmitterEmitProbability(k, 0f);
                MutedCollisionSubEmitters++;
                child.Clear(true);
            }
        }

        private void RestoreMutedSubEmittersFor(ParticleSystem ps)
        {
            for (int i = mutedSubs.Count - 1; i >= 0; i--)
            {
                var m = mutedSubs[i];
                if (!m.Host) { mutedSubs.RemoveAt(i); continue; }
                if (m.Host != ps) continue;
                RestoreSubEntry(in m);
                mutedSubs.RemoveAt(i);
            }
        }

        private void PurgeDeadMutedSubEmitters()
        {
            for (int i = mutedSubs.Count - 1; i >= 0; i--)
                if (!mutedSubs[i].Host) mutedSubs.RemoveAt(i);
        }

        public void RestoreAllMutedSubEmitters()
        {
            for (int i = mutedSubs.Count - 1; i >= 0; i--) RestoreSubEntry(mutedSubs[i]);
            mutedSubs.Clear();
        }

        private static void RestoreSubEntry(in MutedSub m)
        {
            if (!m.Host) return;
            var sub = m.Host.subEmitters;
            if (m.Index >= 0 && m.Index < sub.subEmittersCount)
                sub.SetSubEmitterEmitProbability(m.Index, m.OriginalProbability);
        }

        public void RetireDeferred2DLandings()
        {
            if (!Defer2DLanding && !Mute2DPuddleSubEmitters) return;
            for (int si = 0; si < StreamLimit; si++)
            {
                ref var s = ref streams[si];
                var ps = s.Stream;
                if (!ps) { s = default; continue; }
                if (!ps.gameObject.activeInHierarchy || (!ps.isPlaying && ps.particleCount == 0))
                { RestoreMutedSubEmittersFor(ps); s = default; continue; }
                if (Defer2DLanding && ps.particleCount > 0) RetireStream2DLandings(ps);
            }
            PurgeDeadMutedSubEmitters();
        }

        private void RetireStream2DLandings(ParticleSystem ps)
        {
            var cfg = ps.main;
            Transform sp = cfg.simulationSpace == ParticleSystemSimulationSpace.Local ? ps.transform : cfg.simulationSpace == ParticleSystemSimulationSpace.Custom ? cfg.customSimulationSpace : null;
            int n = ps.GetParticles(buffer);
            bool changed = false;
            for (int i = 0; i < n; i++)
            {
                ref var p = ref buffer[i];
                if (p.remainingLifetime <= 0.04f || p.startLifetime - p.remainingLifetime < 0.08f) continue;
                Vector3 vel = sp ? sp.TransformVector(p.velocity) : p.velocity;
                if (vel.sqrMagnitude > 0.16f) continue;
                p.remainingLifetime = 0.04f;
                changed = true;
                Retired2DParticles++;
            }
            if (changed) ps.SetParticles(buffer, n);
        }

        public void AddZone(Vector3 pos, float radius, float duration, float now, BloodFluidProfile fluid, float halfZ = 0.75f, float readyDelay = 0f)
        {
            if (!float.IsFinite(pos.x) || !float.IsFinite(pos.y) || !float.IsFinite(pos.z) || !float.IsFinite(radius) || !float.IsFinite(duration) || duration <= 0.02f) return;
            float r = Mathf.Clamp(radius, 0.15f, 3f), hz = Mathf.Clamp(float.IsFinite(halfZ) ? halfZ : 0.75f, 0.20f, 3f);
            float ready = now + Mathf.Max(0f, readyDelay), exp = now + Mathf.Clamp(duration, 0.15f, 20f);
            int free = -1;
            for (int i = 0; i < ZoneLimit; i++)
            {
                ref var z = ref zones[i];
                if (z.Active && now >= z.ExpiresAt) z.Active = false;
                if (!z.Active) { if (free < 0) free = i; continue; }
                if (z.Fluid.Id == fluid.Id && (z.Pos - pos).sqrMagnitude <= 0.12f && Mathf.Abs(z.Pos.z - pos.z) <= 0.35f)
                { z.Radius = Mathf.Max(z.Radius, r); z.HalfZ = Mathf.Max(z.HalfZ, hz); z.ReadyAt = Mathf.Min(z.ReadyAt, ready); z.ExpiresAt = Mathf.Max(z.ExpiresAt, exp); return; }
            }
            zones[free < 0 ? zoneCur++ % ZoneLimit : free] = new WetZone { Pos = pos, Radius = r, HalfZ = hz, ReadyAt = ready, ExpiresAt = exp, Fluid = fluid, Active = true };
        }

        public void RegisterOwnedFloorPatch(int slot, Vector3 center, float floorY, BloodFloorImpacts stain, float flightDur, float emitNow, float expAt, BloodFluidProfile fluid,
            float boxMinY = 0f, float boxHeight = 0f, float renderFloorY = 0f)
        {
            if ((uint)slot >= FloorPatchLimit || stain == null || stain.VisiblePixels == 0 || !float.IsFinite(floorY) || !float.IsFinite(emitNow) || !float.IsFinite(expAt) || expAt <= emitNow) return;
            var fp = patches[slot] ??= new FloorPatch();
            fp.Center = center; fp.FloorY = floorY; fp.MinX = stain.PaintedMinX; fp.MaxX = stain.PaintedMaxX; fp.MinZ = stain.PaintedMinZ; fp.MaxZ = stain.PaintedMaxZ;
            fp.ExpiresAt = expAt; fp.Fluid = fluid; fp.HasCellMask = true; fp.Active = true;
            Array.Fill(fp.CellReadyAt, float.PositiveInfinity);
            float dur = Mathf.Max(0.05f, flightDur);
            bool filterY = boxHeight > 0.05f;
            int z0 = stain.HasDirtyCells ? stain.DirtyMinZ : 0, z1 = stain.HasDirtyCells ? stain.DirtyMaxZ : BloodFloorImpacts.Depth - 1;
            int x0 = stain.HasDirtyCells ? stain.DirtyMinX : 0, x1 = stain.HasDirtyCells ? stain.DirtyMaxX : BloodFloorImpacts.Width - 1;
            for (int iz = z0; iz <= z1; iz++)
            {
                int gz = Mathf.Clamp(Mathf.FloorToInt(((iz + 0.5f) / BloodFloorImpacts.Depth) * PatchGridD), 0, PatchGridD - 1), row = iz * BloodFloorImpacts.Width;
                for (int ix = x0; ix <= x1; ix++)
                {
                    var cell = stain.Cells[row + ix];
                    if (cell.a == 0) continue;
                    if (filterY && Mathf.Abs(boxMinY + (cell.b / 255f) * boxHeight - renderFloorY) > 0.35f) continue;
                    int ci = gz * PatchGridW + Mathf.Clamp(Mathf.FloorToInt(((ix + 0.5f) / BloodFloorImpacts.Width) * PatchGridW), 0, PatchGridW - 1);
                    float ready = emitNow + (cell.g / 254f) * dur;
                    if (ready < fp.CellReadyAt[ci]) fp.CellReadyAt[ci] = ready;
                }
            }
            RecountPatches();
        }

        public void AddFloorPatch(float minX, float maxX, float minZ, float maxZ, float floorY, float readyAt, float expAt, BloodFluidProfile fluid)
        {
            if (!float.IsFinite(minX) || !float.IsFinite(maxX) || !float.IsFinite(minZ) || !float.IsFinite(maxZ) || !float.IsFinite(floorY) || maxX < minX || maxZ < minZ || expAt <= readyAt) return;
            int idx = -1; for (int i = 0; i < FloorPatchLimit; i++) if (patches[i] == null || !patches[i].Active) { idx = i; break; }
            var fp = patches[idx < 0 ? patchCur++ % FloorPatchLimit : idx] ??= new FloorPatch();
            fp.MinX = minX; fp.MaxX = maxX; fp.MinZ = minZ; fp.MaxZ = maxZ; fp.FloorY = floorY; fp.ExpiresAt = expAt; fp.Fluid = fluid; fp.HasCellMask = false; fp.CellReadyAt[0] = readyAt; fp.Active = true;
            RecountPatches();
        }

        public void RevokeOwnedFloorPatch(int slot) { if ((uint)slot < FloorPatchLimit && patches[slot] != null) { patches[slot].Active = false; RecountPatches(); } }
        private void RecountPatches() { int n = 0; for (int i = 0; i < FloorPatchLimit; i++) if (patches[i] != null && patches[i].Active) n++; ActiveFloorPatches = n; }
        public void RevokeAllFloorPatches() { for (int i = 0; i < FloorPatchLimit; i++) if (patches[i] != null) patches[i].Active = false; ActiveFloorPatches = 0; }

        public void Refresh(float now)
        {
            Active = ActiveZones = ActiveFloorPatches = 0;
            for (int i = 0; i < StreamLimit; i++)
            {
                ref var s = ref streams[i];
                if (!s.Stream) { s = default; continue; }
                if (!s.Stream.gameObject.activeInHierarchy || s.Stream.time < s.Time || (!s.Stream.isPlaying && s.Stream.particleCount == 0))
                { RestoreMutedSubEmittersFor(s.Stream); s = default; continue; }
                s.Time = s.Stream.time; Active++;
            }
            PurgeDeadMutedSubEmitters();
            for (int i = 0; i < ZoneLimit; i++) if (zones[i].Active) { if (now >= zones[i].ExpiresAt) zones[i].Active = false; else ActiveZones++; }
            for (int i = 0; i < FloorPatchLimit; i++) if (patches[i] != null && patches[i].Active) { if (now >= patches[i].ExpiresAt) patches[i].Active = false; else ActiveFloorPatches++; }
        }

        public void Clear() { RestoreAllMutedSubEmitters(); Array.Clear(streams, 0, streams.Length); Array.Clear(zones, 0, zones.Length); RevokeAllFloorPatches(); Active = ActiveZones = ActiveFloorPatches = LastHits = 0; }

        public static bool ReachesShoe(float x, float y, float radius, float speedSq, float age, float rem)
            => age >= 0.07f && rem > 0.025f && speedSq <= 0.04f && Mathf.Abs(x) <= radius + 0.20f && y >= -0.04f && y <= radius + 0.075f;

        public bool Touching(Vector3 contact, Vector2 normal, float now, out BloodFluidProfile touchedFluid, BloodVisualContext floorPoolContext = null)
        {
            LastHits = 0; touchedFluid = BloodFluidProfile.Blood;
            Vector2 cXY = new(contact.x, contact.y), tangent = new(normal.y, -normal.x);
            for (int si = 0; si < StreamLimit; si++)
            {
                var ps = streams[si].Stream; if (!ps || ps.particleCount == 0) continue;
                var cfg = ps.main;
                Transform sp = cfg.simulationSpace == ParticleSystemSimulationSpace.Local ? ps.transform : cfg.simulationSpace == ParticleSystemSimulationSpace.Custom ? cfg.customSimulationSpace : null;
                int n = ps.GetParticles(buffer); PeakSamples = Mathf.Max(PeakSamples, n);
                for (int i = 0; i < n; i++)
                {
                    ref var p = ref buffer[i];
                    Vector3 pt = sp ? sp.TransformPoint(p.position) : p.position;
                    if (Mathf.Abs(pt.z - contact.z) > 0.72f) continue;
                    Vector2 off = new Vector2(pt.x, pt.y) - cXY; if (off.sqrMagnitude > 0.5f) continue;
                    Vector3 vel = sp ? sp.TransformVector(p.velocity) : p.velocity;
                    if (ReachesShoe(Vector2.Dot(off, tangent), Vector2.Dot(off, normal), Mathf.Clamp(p.GetCurrentSize(ps) * 0.5f, 0.01f, 0.30f),
                            vel.sqrMagnitude, p.startLifetime - p.remainingLifetime, p.remainingLifetime) && p.GetCurrentColor(ps).a > 8)
                    { LastHits++; touchedFluid = streams[si].Fluid; }
                }
            }
            for (int i = 0; i < ZoneLimit; i++)
            {
                ref var z = ref zones[i];
                if (!z.Active) continue;
                if (now >= z.ExpiresAt) { z.Active = false; continue; }
                if (now < z.ReadyAt || Mathf.Abs(z.Pos.z - contact.z) > z.HalfZ) continue;
                Vector2 off = new Vector2(z.Pos.x, z.Pos.y) - cXY;
                if (Mathf.Abs(Vector2.Dot(off, tangent)) <= z.Radius + 0.16f && Mathf.Abs(Vector2.Dot(off, normal)) <= 0.28f) { LastHits++; touchedFluid = z.Fluid; }
            }
            float qW = BloodFloorImpacts.Width * PixelBloodInk.Unit, qD = BloodFloorImpacts.Depth * PixelBloodInk.Unit;
            for (int i = 0; i < FloorPatchLimit; i++)
            {
                var fp = patches[i]; if (fp == null || !fp.Active) continue;
                if (now >= fp.ExpiresAt) { fp.Active = false; continue; }
                if (Mathf.Abs(fp.FloorY - contact.y) > 0.24f || contact.x < fp.MinX - 0.16f || contact.x > fp.MaxX + 0.16f || contact.z < fp.MinZ - 0.18f || contact.z > fp.MaxZ + 0.18f) continue;
                if (!fp.HasCellMask) { if (now >= fp.CellReadyAt[0]) { LastHits++; touchedFluid = fp.Fluid; } continue; }
                int gx = Mathf.FloorToInt(((contact.x - (fp.Center.x - qW * 0.5f)) / qW) * PatchGridW);
                int gz = Mathf.FloorToInt(((contact.z - (fp.Center.z - qD * 0.5f)) / qD) * PatchGridD);
                if ((uint)gx < PatchGridW && (uint)gz < PatchGridD && now >= fp.CellReadyAt[gz * PatchGridW + gx]) { LastHits++; touchedFluid = fp.Fluid; }
            }
            if (LastHits == 0 && floorPoolContext != null && floorPoolContext.HasFloorBloodNear(cXY, 0.22f)) { LastHits++; touchedFluid = BloodFluidProfile.Blood; }
            return LastHits > 0;
        }
    }

    /// <summary>
    /// Unified 16-PPU multi-fluid (Blood, Robot Oil, Ink) 3D airborne spray, arrival-timed wall/floor decals,
    /// narrow-ledge footprints, 3D shoe splashes, slot-owned wet contacts, and viscous footstep audio engine.
    /// </summary>
    public sealed class BloodFluidTracks : IDisposable
    {
        public const int WallRenderQueue = 2900, FloorRenderQueue = 2905, FootprintRenderQueue = 2910;
        public const int BackAirRenderQueue = 2920, BackShoeDropRenderQueue = 2925, FrontShoeDropRenderQueue = 3008, FrontAirRenderQueue = 3010;
        public const int DeathSlotCount = 6, HitSlotCount = 4, SlotLimit = DeathSlotCount + HitSlotCount, PrintSlots = 32, DropSlots = 40;
        public const float DefaultFootprintLife = 3.5f;
        private const int StepSlotCount = 3;
        private const float DepthSplitEps = 0.05f, DeathHold = 12f, DeathFade = 3.5f, HitHold = 5f, HitFade = 2f;

        public delegate bool SurfaceProbe(Vector3 origin, float reach, out float z, out Vector3 normal, out Quaternion rot, out Vector4 clip);

        private static readonly Vector4 UnclippedRect = new(-100000f, -100000f, 100000f, 100000f);
        private static readonly int FlightId = Shader.PropertyToID("_FlightProgress"), ParamsId = Shader.PropertyToID("_DecalParams"),
            TimingId = Shader.PropertyToID("_DecalTiming"), WallClipId = Shader.PropertyToID("_WallClipRect"), WallDepthId = Shader.PropertyToID("_WallDepthParams"),
            QuadSizeId = Shader.PropertyToID("_QuadSize"), PigmentId = Shader.PropertyToID("_PigmentColor"), TrailId = Shader.PropertyToID("_Trail"), InkId = Shader.PropertyToID("_Ink"),
            CullModeId = Shader.PropertyToID("_CullMode"), ZTestModeId = Shader.PropertyToID("_ZTestMode"), ProjParamsId = Shader.PropertyToID("_ProjParams"),
            InkUvRectId = Shader.PropertyToID("_InkUvRect");

        private sealed class Cloud
        {
            public int SlotIndex;
            public readonly BloodDepthBurst Burst = new();
            public BloodFluidProfile Fluid = BloodFluidProfile.Blood;
            public Color32 VertexPigment;
            public float Age = -1f, OriginZ, Hold, Fade, WallDepth, FadeEnd, DirX, MaxDropEnd;
            public bool IsHit;
            public MeshRenderer WallRenderer, FloorRenderer;
            public Material WallMat, FloorMat;
            public Texture2D WallTex, FloorTex;
        }

        private struct Mark
        {
            public MeshRenderer Renderer; public Vector3 Origin; public Vector2 Size; public BloodFluidProfile Fluid;
            public float Age, Life, Strength, Facing, Travel, Seed, Radius, Delay, Variant, Depth; public bool Active;
        }

        private readonly BloodVisualContext context;
        private readonly Transform root;
        private readonly bool ownsRoot;
        private readonly Mesh quad, volumeCube, backMesh, frontMesh;
        private readonly Texture2D soleTex;
        private readonly Material printMat, backDropMat, frontDropMat, backAirMat, frontAirMat;
        private readonly MeshRenderer backAirRenderer, frontAirRenderer;
        private readonly Cloud[] clouds = new Cloud[SlotLimit];
        private readonly Mark[] marks = new Mark[PrintSlots + DropSlots];
        private readonly BloodWallImpacts wallScratch = new();
        private readonly BloodFloorImpacts floorScratch = new();
        private readonly float[] stepTierScratch = new float[StepSlotCount];
        private readonly MaterialPropertyBlock props = new();
        private readonly List<Vector3> backVerts = new(2048), frontVerts = new(768);
        private readonly List<Vector2> backUv = new(2048), frontUv = new(768);
        private readonly List<Color32> backCols = new(2048), frontCols = new(768);
        private readonly List<int> backTris = new(3072), frontTris = new(1152);
        private readonly SurfaceProbe cachedBackdropProbe;
        private readonly BloodGeometryProbe.FloorSpanProbe cachedSpanProbe;
        private readonly BloodGeometryProbe.FloorPointProbe cachedUpperPointProbe, cachedLowerPointProbe;
        private readonly Func<Vector3, bool> cachedWallOnSurface, cachedFloorDropAccept;
        private BloodGeometryProbe activeProbe;
        private Transform activeRoom;
        private Func<Renderer, bool> activeIsExcl;
        private SurfaceProbe activeBackdropProbe;
        private BloodGeometryProbe.FloorPointProbe activeUpperPointProbe;
        private int activeTerrainMask, activeExclMask;
        private Vector3 activeOrigin, activeProbeCenter, activeWallPlanePt, activeWallNormal;
        private float activeFloorY, activeWallMaxDist, activeSideMinZ, activeSideMaxZ, activeWallSurfY0, activeWallSurfY1;
        private bool activeIsSideWall;

        public readonly BloodFluidContacts Contacts = new();
        public readonly BloodFootstepAudioTracker Audio = new();
        public BloodSole Sole;

        private int deathCur, hitCur, printCur, dropCur;
        private uint sequence;
        private float paletteOverride = -1f;
        private bool liveClouds, depthEnabled = true, disposed;

        public bool DepthEnabled => depthEnabled;
        public int DeathWalls { get; private set; }
        public int HitWalls { get; private set; }
        public int WallImpacts { get; private set; }
        public int WallRuns { get; private set; }
        public int FloorReceivers { get; private set; }
        public int LowerStepReceivers { get; private set; }
        public int FloorImpacts { get; private set; }
        public int FloorTrimmedPixels { get; private set; }
        public float LastFloorSpanZ { get; private set; }
        public float LastDepth { get; private set; }
        public int ActiveAirborneDrops { get; private set; }
        public int ActiveWallReceivers { get; private set; }
        public int ActiveFloorReceivers { get; private set; }
        public int WetSteps { get; private set; }
        public int WetLandings { get; private set; }
        public int Prints { get; private set; }
        public int VisiblePrints { get; private set; }
        public int VisibleDrops { get; private set; }
        public int LastContactCount { get; private set; }
        public float LastTransfer { get; private set; }
        public Vector3 LastContact { get; private set; }
        public bool LastLeft { get; private set; }
        public int Remaining => Sole.Remaining;
        public BloodFluidProfile ActiveSoleFluid => Sole.ActiveFluid;
        public BloodDepthBurst LatestBurst { get; private set; }
        private float DefaultFadeEnd => context != null && float.IsFinite(context.WallDepthFadeEnd) ? Mathf.Clamp(context.WallDepthFadeEnd, 2.5f, 30f) : 18f;

        public BloodFluidTracks(Transform parent, Shader pixel16Shader, BloodVisualContext owner = null)
        {
            if (!pixel16Shader || !pixel16Shader.isSupported) throw new InvalidOperationException("Pixel16 shader unavailable");
            context = owner;
            if (parent) { root = parent; ownsRoot = false; }
            else { root = new GameObject("ZeroEngine Fluid Tracks") { hideFlags = HideFlags.HideAndDontSave }.transform; ownsRoot = true; }

            quad = new Mesh { name = "Fluid mark 16", hideFlags = HideFlags.HideAndDontSave,
                vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(0.5f, -0.5f), new Vector3(0.5f, 0.5f), new Vector3(-0.5f, 0.5f) },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up }, triangles = new[] { 0, 2, 1, 0, 3, 2 } };
            volumeCube = CreateVolumeCubeMesh();
            backMesh = new Mesh { name = "Fluid air 16 (back)", hideFlags = HideFlags.HideAndDontSave }; backMesh.MarkDynamic();
            frontMesh = new Mesh { name = "Fluid air 16 (front)", hideFlags = HideFlags.HideAndDontSave }; frontMesh.MarkDynamic();

            soleTex = PixelBloodInk.CreateSoleTexture();
            printMat = MakeMat(pixel16Shader, "Fluid prints 16", FootprintRenderQueue); printMat.SetTexture(InkId, soleTex);
            backDropMat = MakeMat(pixel16Shader, "Fluid shoe spray (back)", BackShoeDropRenderQueue);
            frontDropMat = MakeMat(pixel16Shader, "Fluid shoe spray (front)", FrontShoeDropRenderQueue);
            backAirMat = MakeMat(pixel16Shader, "Fluid air (back)", BackAirRenderQueue); backAirMat.SetVector(ParamsId, new Vector4(5f, 0f, 0f, 1f));
            frontAirMat = MakeMat(pixel16Shader, "Fluid air (front)", FrontAirRenderQueue); frontAirMat.SetVector(ParamsId, new Vector4(5f, 0f, 0f, 1f));
            backAirRenderer = MakeRenderer("Moving fluid back", backMesh, backAirMat, "Background", 20);
            frontAirRenderer = MakeRenderer("Moving fluid front", frontMesh, frontAirMat, "Particles", 5);
            cachedBackdropProbe = ProbeBackdropCallback;
            cachedSpanProbe = SpanProbeCallback;
            cachedUpperPointProbe = UpperPointProbeCallback;
            cachedLowerPointProbe = LowerPointProbeCallback;
            cachedWallOnSurface = WallOnSurfaceCallback;
            cachedFloorDropAccept = FloorDropAcceptCallback;
            Contacts.Mute2DPuddleSubEmitters = depthEnabled;
            RefreshPalette(owner != null && owner.UseInkPalette);
        }

        private bool ProbeBackdropCallback(Vector3 p, float reach, out float z, out Vector3 n, out Quaternion r, out Vector4 c)
        {
            z = float.PositiveInfinity; n = Vector3.back; r = Quaternion.identity; c = UnclippedRect;
            return activeProbe != null && activeProbe.TryProbeBackdropPoint(activeRoom, p, reach, activeExclMask, activeIsExcl, out z, out n, out r, out c, refreshCache: false, exactPointOnly: true);
        }

        private bool SpanProbeCallback(float x, float fy, float refZ, out float mn, out float mx)
        {
            mn = mx = 0f;
            return activeProbe != null && activeProbe.TryProbeFloorSpanOrVerified2D(activeRoom, x, fy, refZ, activeTerrainMask, activeExclMask, activeIsExcl, out mn, out mx, refreshCache: false);
        }

        private bool UpperPointProbeCallback(float wx, float fy, float wz) =>
            activeProbe == null || activeProbe.IsFloorPixelSupported(activeRoom, wx, fy, wz, activeOrigin.z, activeTerrainMask, activeExclMask, activeIsExcl, refreshCache: false);

        private bool LowerPointProbeCallback(float wx, float sy, float wz) =>
            activeProbe.IsLowerStepPixelSupported(activeRoom, wx, sy, wz, activeExclMask, activeIsExcl, activeFloorY);

        private bool WallOnSurfaceCallback(Vector3 p)
        {
            if (activeIsSideWall) return p.z >= activeSideMinZ && p.z <= activeSideMaxZ && p.y >= activeWallSurfY0 && p.y <= activeWallSurfY1;
            if (activeBackdropProbe == null) return true;
            return activeBackdropProbe(new Vector3(p.x, p.y, activeOrigin.z), activeWallMaxDist, out float hz, out var hn, out _, out _) &&
                   Mathf.Abs(Vector3.Dot(new Vector3(p.x, p.y, hz) - activeWallPlanePt, activeWallNormal)) <= BloodGeometryProbe.PointVerifyDepthTolerance &&
                   Vector3.Dot(hn.normalized, activeWallNormal) >= BloodGeometryProbe.PointVerifyNormalDot;
        }

        private bool FloorDropAcceptCallback(Vector3 p) =>
            floorScratch.IsWorldPointSupported(activeProbeCenter, p.x, p.z) && (activeUpperPointProbe == null || activeUpperPointProbe(p.x, activeFloorY, p.z));

        private static Mesh CreateVolumeCubeMesh() => new()
        {
            name = "Fluid decal volume 16",
            hideFlags = HideFlags.HideAndDontSave,
            vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(-0.5f, 0.5f, -0.5f), new Vector3(0.5f, 0.5f, -0.5f), new Vector3(0.5f, -0.5f, -0.5f),
                new Vector3(0.5f, -0.5f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(-0.5f, 0.5f, 0.5f), new Vector3(-0.5f, -0.5f, 0.5f),
            },
            triangles = new[]
            {
                0, 1, 2, 0, 2, 3, // -Z front
                4, 5, 6, 4, 6, 7, // +Z back
                7, 6, 1, 7, 1, 0, // -X left
                3, 2, 5, 3, 5, 4, // +X right
                1, 6, 5, 1, 5, 2, // +Y top
                7, 0, 3, 7, 3, 4, // -Y bottom
            },
        };

        private static Material MakeMat(Shader sh, string name, int queue) => new(sh) { name = name, hideFlags = HideFlags.HideAndDontSave, renderQueue = queue };
        private static Vector4 ToVec(Color c) => new(c.r, c.g, c.b, c.a);

        private MeshRenderer MakeRenderer(string name, Mesh mesh, Material mat, string layer, int order)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            int id = SortingLayer.NameToID(layer); if (id != 0) r.sortingLayerID = id;
            r.sortingOrder = order; r.enabled = false;
            return r;
        }

        public void SetDepthEnabled(bool enabled)
        {
            if (depthEnabled == enabled) return;
            depthEnabled = enabled;
            Contacts.Mute2DPuddleSubEmitters = enabled;
            if (!enabled) { Contacts.RestoreAllMutedSubEmitters(); ClearClouds(); }
        }

        public void RefreshPalette(bool isInk)
        {
            paletteOverride = isInk ? 1f : -1f;
            var d = new Vector4(0f, 0f, paletteOverride, DefaultFadeEnd);
            if (printMat) printMat.SetVector(WallDepthId, d);
            if (backDropMat) backDropMat.SetVector(WallDepthId, d);
            if (frontDropMat) frontDropMat.SetVector(WallDepthId, d);
            if (backAirMat) backAirMat.SetVector(WallDepthId, d);
            if (frontAirMat) frontAirMat.SetVector(WallDepthId, d);
            for (int i = 0; i < marks.Length; i++)
            {
                ref var m = ref marks[i]; if (!m.Active || !m.Renderer || !m.Renderer.enabled) continue;
                m.Renderer.GetPropertyBlock(props); props.SetVector(WallDepthId, d); m.Renderer.SetPropertyBlock(props);
            }
            for (int i = 0; i < SlotLimit; i++)
            {
                var c = clouds[i]; if (c == null) continue;
                float fe = c.FadeEnd > 0.5f ? c.FadeEnd : DefaultFadeEnd;
                if (c.WallMat) c.WallMat.SetVector(WallDepthId, new Vector4(c.WallDepth, Mathf.Clamp01(c.WallDepth / Mathf.Max(5.5f, fe)), paletteOverride, fe));
                if (c.FloorMat) c.FloorMat.SetVector(WallDepthId, new Vector4(0f, 0f, paletteOverride, fe));
            }
        }

        public void EmitSpray(Vector3 origin, Vector2 direction, bool isDeath, float intensity, BloodFluidProfile fluid, Transform roomRoot = null)
        {
            if (disposed || !depthEnabled) return;
            var probe = context?.GeometryProbe;
            int terrainMask = context != null ? context.TerrainMask : ~0, exclMask = context != null ? context.ExcludedWallMask : (1 << 5);
            int oneWay = context != null ? context.OneWayLayer : -1;
            var isExcl = context?.IsExcludedBackdropRenderer;
            Transform room = roomRoot ? roomRoot : context?.ResidueParent;
            float maxDist = context != null && float.IsFinite(context.WallProbeMaxDistance) ? Mathf.Clamp(context.WallProbeMaxDistance, 2f, BloodDepthBurst.Reach) : BloodDepthBurst.Reach;

            bool hasFloor = BloodGeometryProbe.TryFindStaticFloor2D(new Vector2(origin.x, origin.y + 0.15f), 7f, terrainMask, out var fHit, out var fNorm, out _, oneWay);
            bool foundWall = false, isSideWall = false;
            Vector3 wallCenter = default, wallNormal = Vector3.back; Quaternion wallRot = Quaternion.identity; Vector4 wallClip = UnclippedRect;
            float sideMinZ = float.NegativeInfinity, sideMaxZ = float.PositiveInfinity;
            using var queryScope = probe != null ? probe.BeginQueryScope(room, exclMask, isExcl) : default;
            activeProbe = probe; activeRoom = room; activeTerrainMask = terrainMask; activeExclMask = exclMask; activeIsExcl = isExcl; activeOrigin = origin;
            try
            {
                if (probe != null)
                {
                    foundWall = probe.TryProbeWallSurface(room, origin, direction, maxDist, true, exclMask, isExcl, out wallCenter, out wallNormal, out wallRot, out wallClip);
                    if (!foundWall && probe.TryProbeSideWall(room, origin, direction, isDeath ? 3.2f : 2.5f, terrainMask, exclMask, isExcl, out var sPt, out var sN, out var sClip, out sideMinZ, out sideMaxZ))
                    { foundWall = isSideWall = true; wallCenter = sPt + Vector3.up * 0.25f; wallNormal = sN; wallRot = Quaternion.LookRotation(-sN, Vector3.up); wallClip = sClip; }
                }

                float floorY = hasFloor ? fHit.y : origin.y - 1.35f;
                float renderFloorY = floorY;
                bool hasLowerSteps = false;
                float lowerMinZ = origin.z - 2.0f;
                if (hasFloor && probe != null)
                {
                    if (probe.TryResolveVisualFloorTopY(room, origin.x, floorY, origin.z, exclMask, isExcl, out float visY, refreshCache: false))
                        renderFloorY = Mathf.Max(floorY, visY);
                    if (isDeath)
                    {
                        float upperMinZ = SpanProbeCallback(origin.x, floorY, origin.z, out float uMin, out _) ? uMin : origin.z - 1.5f;
                        hasLowerSteps = probe.TryFindLowerStepFrontZ(room, origin, direction, floorY, upperMinZ, exclMask, isExcl, out lowerMinZ, refreshCache: false);
                    }
                }

                EmitResolved(origin, direction, ++sequence, hasFloor, floorY, renderFloorY, hasLowerSteps, lowerMinZ,
                    isDeath, intensity, fluid, context?.GameplayNow != null ? context.GameplayNow() : Time.time,
                    foundWall, isSideWall, wallCenter, wallNormal, wallRot, wallClip, sideMinZ, sideMaxZ, maxDist, DefaultFadeEnd,
                    isSideWall ? null : cachedBackdropProbe, hasFloor ? cachedSpanProbe : null, hasFloor ? cachedUpperPointProbe : null,
                    room, exclMask, isExcl);
            }
            finally
            {
                activeProbe = null; activeRoom = null; activeIsExcl = null;
                activeBackdropProbe = null; activeUpperPointProbe = null;
            }
        }

        public void EmitSprayWithProbes(Vector3 origin, Vector2 direction, uint seed, bool hasValidFloor, float floorY, bool isDeath, float intensity,
            BloodFluidProfile fluid, float now, SurfaceProbe wallProbe, BloodGeometryProbe.FloorSpanProbe spanProbe = null, BloodGeometryProbe.FloorPointProbe pointProbe = null)
        {
            if (disposed || !depthEnabled) return;
            float sign = Mathf.Abs(direction.x) > 0.05f ? Mathf.Sign(direction.x) : 1f;
            Vector3 sample = origin + new Vector3(1.15f * sign, 0.35f + Mathf.Clamp(direction.y, -0.6f, 0.8f) * 0.55f, 0f);
            bool found = false; Vector3 center = default, normal = Vector3.back; Quaternion rot = Quaternion.identity; Vector4 clip = UnclippedRect;
            if (wallProbe != null && wallProbe(sample, BloodDepthBurst.Reach, out float z, out normal, out rot, out clip) && z - origin.z > 0.08f && z - origin.z <= BloodDepthBurst.Reach)
            { center = new Vector3(sample.x, sample.y, z) + normal * 0.045f; found = true; }
            EmitResolved(origin, direction, seed, hasValidFloor, floorY, floorY, false, origin.z - 2.0f, isDeath, intensity, fluid, now,
                found, false, center, normal, rot, clip, float.NegativeInfinity, float.PositiveInfinity, BloodDepthBurst.Reach, DefaultFadeEnd, wallProbe, spanProbe, pointProbe, null, 0, null);
        }

        private void EmitResolved(
            Vector3 origin, Vector2 dir, uint seed, bool hasFloor, float floorY, float renderFloorY, bool hasLowerSteps, float lowerMinZ, bool isDeath, float intensity, BloodFluidProfile fluid, float now,
            bool foundWall, bool isSideWall, Vector3 wallCenter, Vector3 wallNormal, Quaternion wallRot, Vector4 wallClip, float sideMinZ, float sideMaxZ,
            float maxDist, float fadeEnd, SurfaceProbe backdropProbe, BloodGeometryProbe.FloorSpanProbe spanProbe, BloodGeometryProbe.FloorPointProbe pointProbe,
            Transform room, int exclMask, Func<Renderer, bool> isExcl)
        {
            int idx = !isDeath ? DeathSlotCount + (hitCur++ % HitSlotCount) : (deathCur++ % DeathSlotCount);
            var c = clouds[idx] ??= new Cloud { SlotIndex = idx };
            EndCloud(c);
            c.IsHit = !isDeath; c.Fluid = fluid; c.VertexPigment = (Color32)fluid.ResolveShaderPigment();
            c.Hold = c.IsHit ? HitHold : DeathHold; c.Fade = c.IsHit ? HitFade : DeathFade;
            c.Age = 0f; c.OriginZ = origin.z; c.DirX = dir.x; c.WallDepth = 0f; c.FadeEnd = fadeEnd; liveClouds = true;

            float minZ = isDeath ? (hasLowerSteps ? Mathf.Max(origin.z - 8.2f, lowerMinZ) : origin.z - 5.8f) : origin.z - 2.4f;
            float maxZ = isDeath ? origin.z + 4.6f : origin.z + 2.4f;
            float sMin = 0f, sMax = 0f;
            bool verified = hasFloor && spanProbe != null && spanProbe(origin.x, floorY, origin.z, out sMin, out sMax);
            if (verified)
            {
                minZ = hasLowerSteps ? Mathf.Min(sMin, minZ) : Mathf.Max(minZ, sMin);
                maxZ = Mathf.Min(maxZ, sMax);
            }

            if (isDeath) c.Burst.Launch(origin, dir, seed, floorY, hasFloor, minZ, maxZ);
            else c.Burst.LaunchHit(origin, dir, seed, floorY, intensity, hasFloor, minZ, maxZ);
            c.MaxDropEnd = c.Burst.FlightDuration;
            LatestBurst = c.Burst; LastDepth = 0f;

            if (foundWall) AttachWall(c, origin, dir, isDeath, isSideWall, wallCenter, wallNormal, wallRot, wallClip, sideMinZ, sideMaxZ, floorY, maxDist, fadeEnd, backdropProbe);
            if (hasFloor && spanProbe != null)
            {
                float sign = Mathf.Abs(dir.x) > 0.05f ? Mathf.Sign(dir.x) : 1f;
                float cx = PixelBloodInk.Snap(origin.x + sign * (isDeath ? 0.95f : 0.65f));
                AttachFloorVolume(c, origin, cx, floorY, renderFloorY, verified, sMin, sMax, minZ, maxZ, dir.x, isDeath, hasLowerSteps, fadeEnd, now, spanProbe, pointProbe, room, exclMask, isExcl);
            }
        }

        private void EnsureVolumeReceiver(ref MeshRenderer r, ref Material m, ref Texture2D tex, string name, int w, int h, int queue, string layer, int order)
        {
            if (r) return;
            m = MakeMat(backAirMat.shader, name, queue);
            tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true) { name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            m.SetTexture(InkId, tex);
            m.SetVector(ParamsId, new Vector4(6f, 1f, 0f, 1f));
            m.SetFloat(CullModeId, (float)CullMode.Front);
            m.SetFloat(ZTestModeId, (float)CompareFunction.GreaterEqual);
            m.SetVector(InkUvRectId, new Vector4(0f, 0f, 1f, 1f));
            m.SetVector(QuadSizeId, new Vector4(w * PixelBloodInk.Unit, h * PixelBloodInk.Unit, 0f, 0f));
            r = MakeRenderer(name, volumeCube, m, layer, order);
        }

        private void AttachWall(Cloud c, Vector3 origin, Vector2 dir, bool isDeath, bool isSideWall, Vector3 wallCenter, Vector3 wallNormal, Quaternion wallRot,
            Vector4 wallClip, float sideMinZ, float sideMaxZ, float floorY, float maxDist, float fadeEnd, SurfaceProbe backdropProbe)
        {
            float qW = BloodWallImpacts.Width * PixelBloodInk.Unit, qH = BloodWallImpacts.Height * PixelBloodInk.Unit;
            Vector4 surf = new(wallClip.x, Mathf.Max(wallClip.y, floorY + 0.015f), wallClip.z, wallClip.w);
            if (surf.z <= surf.x + 0.05f || surf.w <= surf.y + 0.05f) return;
            Vector3 pN = wallNormal.sqrMagnitude > 0.0001f ? wallNormal.normalized : Vector3.back, pPt = wallCenter - pN * 0.045f;
            activeOrigin = origin; activeIsSideWall = isSideWall; activeSideMinZ = sideMinZ; activeSideMaxZ = sideMaxZ;
            activeWallSurfY0 = surf.y; activeWallSurfY1 = surf.w; activeWallMaxDist = maxDist; activeWallNormal = pN; activeWallPlanePt = pPt;
            activeBackdropProbe = backdropProbe;
            try
            {
                if (!c.Burst.EstimateWallHitCenter(wallCenter, wallRot, surf, cachedWallOnSurface, out wallCenter)) return;
                Vector3 ax = wallRot * Vector3.right, ay = wallRot * Vector3.up;
                float hx = Mathf.Abs(ax.x) * (qW * 0.5f) + Mathf.Abs(ay.x) * (qH * 0.5f) + 0.05f, hy = Mathf.Abs(ax.y) * (qW * 0.5f) + Mathf.Abs(ay.y) * (qH * 0.5f) + 0.05f;
                Vector4 clip = new(isSideWall ? surf.x : Mathf.Max(surf.x, wallCenter.x - hx), Mathf.Max(surf.y, wallCenter.y - hy),
                                   isSideWall ? surf.z : Mathf.Min(surf.z, wallCenter.x + hx), Mathf.Min(surf.w, wallCenter.y + hy));
                if (clip.z <= clip.x + 0.05f || clip.w <= clip.y + 0.05f) return;

                c.Burst.Intersect(wallCenter, wallRot, clip, cachedWallOnSurface);
                if (c.Burst.HitCount == 0) return;
                wallScratch.Paint(c.Burst, wallCenter, wallRot, !isDeath);
                int wMinX = wallScratch.PaintedMinX, wMaxX = wallScratch.PaintedMaxX;
                int wMinY = wallScratch.PaintedMinY, wMaxY = wallScratch.PaintedMaxY;
                if (wMaxX < wMinX || wMaxY < wMinY) return;
                if ((isSideWall || backdropProbe != null) && !TrimWallCells(wallCenter, wallRot, cachedWallOnSurface, ref wMinX, ref wMaxX, ref wMinY, ref wMaxY))
                    return;

                EnsureVolumeReceiver(ref c.WallRenderer, ref c.WallMat, ref c.WallTex, "Wall fluid impact", BloodWallImpacts.Width, BloodWallImpacts.Height, WallRenderQueue, "Background", 10);
                c.WallTex.GetRawTextureData<Color32>().CopyFrom(wallScratch.Cells); c.WallTex.Apply(false, false);
                float wd = Mathf.Max(0f, wallCenter.z - origin.z); c.WallDepth = wd;
                float volDepth = Mathf.Min(3.4f, Mathf.Max(0.75f, wd - 0.55f) * 2f);
                ComputeTightWallVolume(wallCenter, wallRot, qW, qH, wMinX, wMaxX, wMinY, wMaxY, out Vector3 fitWallCenter, out Vector2 fitWallSize, out Vector4 wallUvRect);
                c.WallRenderer.transform.SetPositionAndRotation(fitWallCenter, wallRot);
                c.WallRenderer.transform.localScale = new Vector3(fitWallSize.x, fitWallSize.y, volDepth);
                c.WallMat.SetVector(InkUvRectId, wallUvRect);
                c.WallMat.SetVector(WallClipId, clip);
                c.WallMat.SetVector(WallDepthId, new Vector4(wd, Mathf.Clamp01(wd / Mathf.Max(5.5f, fadeEnd)), paletteOverride, fadeEnd));
                c.WallMat.SetVector(PigmentId, ToVec(c.Fluid.ResolveShaderPigment()));
                c.WallMat.SetVector(ParamsId, new Vector4(6f, c.SlotIndex + 1f, 0f, 1f));
                c.WallMat.SetVector(ProjParamsId, new Vector4(0f, 1f, 1f, 0f));
                c.WallMat.SetVector(TimingId, new Vector4(0f, 1f, 0f, dir.x)); c.WallMat.SetFloat(FlightId, 0f);
                c.WallRenderer.enabled = true;
                LastDepth = wd; WallImpacts += wallScratch.Impacts; WallRuns += wallScratch.Runs; if (isDeath) DeathWalls++; else HitWalls++;
            }
            finally { activeBackdropProbe = null; }
        }

        private bool TrimWallCells(Vector3 wallCenter, Quaternion wallRot, Func<Vector3, bool> onSurface,
            ref int minX, ref int maxX, ref int minY, ref int maxY)
        {
            int alive = 0, tMinX = BloodWallImpacts.Width, tMaxX = -1, tMinY = BloodWallImpacts.Height, tMaxY = -1;
            for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                int idx = y * BloodWallImpacts.Width + x;
                if (wallScratch.Cells[idx].a == 0) continue;
                Vector3 cellWorld = wallCenter + wallRot * (new Vector3(x + 0.5f - BloodWallImpacts.Width * 0.5f, y + 0.5f - BloodWallImpacts.Height * 0.5f, 0f) * PixelBloodInk.Unit);
                if (!onSurface(cellWorld)) { wallScratch.Cells[idx] = default; continue; }
                alive++;
                if (x < tMinX) tMinX = x; if (x > tMaxX) tMaxX = x;
                if (y < tMinY) tMinY = y; if (y > tMaxY) tMaxY = y;
            }
            if (alive == 0) return false;
            minX = tMinX; maxX = tMaxX; minY = tMinY; maxY = tMaxY;
            return true;
        }

        private void AttachFloorVolume(Cloud c, Vector3 origin, float cx, float floorY, float renderFloorY, bool verified, float sMin, float sMax, float minZ, float maxZ,
            float dirX, bool isDeath, bool hasLowerSteps, float fadeEnd, float now, BloodGeometryProbe.FloorSpanProbe spanProbe, BloodGeometryProbe.FloorPointProbe pointProbe,
            Transform room, int exclMask, Func<Renderer, bool> isExcl)
        {
            Vector3 probeCenter = new(cx, floorY, PixelBloodInk.Snap(origin.z));
            floorScratch.BeginLazySupportColumns(probeCenter, floorY, origin.z, spanProbe);
            activeProbeCenter = probeCenter; activeFloorY = floorY; activeUpperPointProbe = pointProbe;
            try
            {
                c.Burst.ResolveFloorHits(cachedFloorDropAccept);

                var probe = context?.GeometryProbe;
                float minStepY = floorY, minStepZ = verified ? sMin : minZ, maxStepZ = verified ? sMax : maxZ;
                int stepTiers = (hasLowerSteps && probe != null && room)
                    ? SweepLowerStepHits(c, probe, room, origin, floorY, exclMask, isExcl, ref minStepY, ref minStepZ, ref maxStepZ)
                    : 0;
                if (c.Burst.FloorHitCount == 0 && stepTiers == 0) return;

                float cz = PixelBloodInk.Snap(Mathf.Clamp((minStepZ + maxStepZ) * 0.5f, origin.z - 4.2f, origin.z + 2.4f));
                Vector3 center = new(cx, floorY, cz);
                float boxMinY = Mathf.Min(floorY, minStepY) - 0.85f;
                float boxMaxY = renderFloorY + 0.55f;
                float boxHeight = Mathf.Max(1.0f, boxMaxY - boxMinY);
                float flightEnd = Mathf.Max(c.Burst.FlightDuration, c.MaxDropEnd);

                BloodGeometryProbe.FloorPointProbe stepProbe = null;
                if (stepTiers > 0 && probe != null && room)
                {
                    activeProbe = probe; activeRoom = room; activeExclMask = exclMask; activeIsExcl = isExcl;
                    stepProbe = cachedLowerPointProbe;
                }
                floorScratch.PaintUnifiedVolume(c.Burst, center, !isDeath, floorY, renderFloorY, boxMinY, boxHeight, flightEnd, pointProbe, stepProbe);
                FloorTrimmedPixels += floorScratch.TrimmedPixels;
                if (floorScratch.VisiblePixels == 0) return;

                float qW = BloodFloorImpacts.Width * PixelBloodInk.Unit, qD = BloodFloorImpacts.Depth * PixelBloodInk.Unit;
                EnsureVolumeReceiver(ref c.FloorRenderer, ref c.FloorMat, ref c.FloorTex, "Floor fluid impact", BloodFloorImpacts.Width, BloodFloorImpacts.Depth, FloorRenderQueue, "Platform", 8);
                c.FloorTex.GetRawTextureData<Color32>().CopyFrom(floorScratch.Cells); c.FloorTex.Apply(false, false);
                ComputeTightFloorVolume(center, qW, qD, boxMinY, boxMaxY, isDeath, floorScratch, out Vector3 fitFloorCenter, out Vector3 fitFloorScale, out Vector4 floorUvRect);
                c.FloorRenderer.transform.SetPositionAndRotation(fitFloorCenter, Quaternion.identity);
                c.FloorRenderer.transform.localScale = fitFloorScale;
                c.FloorMat.SetVector(InkUvRectId, floorUvRect);
                c.FloorMat.SetVector(WallClipId, UnclippedRect);
                c.FloorMat.SetVector(WallDepthId, new Vector4(0f, 0f, paletteOverride, fadeEnd));
                c.FloorMat.SetVector(PigmentId, ToVec(c.Fluid.ResolveShaderPigment()));
                c.FloorMat.SetVector(ParamsId, new Vector4(6f, c.SlotIndex * 17f + 3f, 0f, 1f));
                c.FloorMat.SetVector(ProjParamsId, new Vector4(boxMinY, boxHeight, 0f, isDeath ? (hasLowerSteps ? 1f : 0.75f) : 0f));
                c.FloorMat.SetVector(TimingId, new Vector4(0f, 1f, 0f, dirX)); c.FloorMat.SetFloat(FlightId, 0f);
                c.FloorRenderer.enabled = true;

                FloorReceivers++; LowerStepReceivers += stepTiers; FloorImpacts += floorScratch.Impacts;
                if (floorScratch.PaintedMaxZ >= floorScratch.PaintedMinZ)
                {
                    LastFloorSpanZ = floorScratch.PaintedMaxZ - floorScratch.PaintedMinZ;
                    if (isDeath) Contacts.RegisterOwnedFloorPatch(c.SlotIndex, center, floorY, floorScratch, flightEnd, now, now + c.Hold + c.Fade * 0.5f, c.Fluid, boxMinY, boxHeight, renderFloorY);
                }
            }
            finally
            {
                floorScratch.ClearLazySupportProbe();
                activeUpperPointProbe = null;
            }
        }

        private static void ComputeTightWallVolume(Vector3 wallCenter, Quaternion wallRot, float qW, float qH,
            int minX, int maxX, int minY, int maxY, out Vector3 fitCenter, out Vector2 fitSize, out Vector4 uvRect)
        {
            int x0 = Mathf.Max(0, minX - 1), x1 = Mathf.Min(BloodWallImpacts.Width - 1, maxX + 1);
            int y0 = Mathf.Max(0, minY - 1), y1 = Mathf.Min(BloodWallImpacts.Height - 1, maxY + 1);
            float u0 = x0 / (float)BloodWallImpacts.Width, uSpan = Mathf.Max(4f / BloodWallImpacts.Width, (x1 - x0 + 1) / (float)BloodWallImpacts.Width);
            float v0 = y0 / (float)BloodWallImpacts.Height, vSpan = Mathf.Max(4f / BloodWallImpacts.Height, (y1 - y0 + 1) / (float)BloodWallImpacts.Height);
            if (u0 + uSpan > 1f) u0 = 1f - uSpan;
            if (v0 + vSpan > 1f) v0 = 1f - vSpan;
            float ox = (u0 + uSpan * 0.5f - 0.5f) * qW, oy = (v0 + vSpan * 0.5f - 0.5f) * qH;
            fitCenter = wallCenter + wallRot * new Vector3(ox, oy, 0f);
            fitSize = new Vector2(qW * uSpan, qH * vSpan);
            uvRect = new Vector4(u0, v0, uSpan, vSpan);
        }

        private static void ComputeTightFloorVolume(Vector3 center, float qW, float qD, float boxMinY, float boxMaxY, bool isDeath,
            BloodFloorImpacts stain, out Vector3 fitCenter, out Vector3 fitScale, out Vector4 uvRect)
        {
            float fullMinX = center.x - qW * 0.5f, fullMaxX = center.x + qW * 0.5f;
            float fullMinZ = center.z - qD * 0.5f, fullMaxZ = center.z + qD * 0.5f;
            float pad = isDeath ? 0.25f : 0.125f;
            float minX = Mathf.Clamp(stain.PaintedMinX - pad, fullMinX, fullMaxX - 0.25f);
            float maxX = Mathf.Clamp(stain.PaintedMaxX + pad, minX + 0.25f, fullMaxX);
            float minZ = Mathf.Clamp(stain.PaintedMinZ - pad, fullMinZ, fullMaxZ - 0.25f);
            float maxZ = Mathf.Clamp(stain.PaintedMaxZ + pad, minZ + 0.25f, fullMaxZ);
            float minY = Mathf.Clamp(stain.PaintedMinY - (isDeath ? 0.85f : 0.48f), boxMinY, boxMaxY - 0.30f);
            float maxY = Mathf.Clamp(stain.PaintedMaxY + 0.48f, minY + 0.30f, boxMaxY);
            fitCenter = new Vector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f);
            fitScale = new Vector3(maxX - minX, maxY - minY, maxZ - minZ);
            uvRect = new Vector4((minX - fullMinX) / qW, (minZ - fullMinZ) / qD, (maxX - minX) / qW, (maxZ - minZ) / qD);
        }

        private int SweepLowerStepHits(Cloud c, BloodGeometryProbe probe, Transform room, Vector3 origin, float upperFloorY, int exclMask, Func<Renderer, bool> isExcl,
            ref float minStepY, ref float minStepZ, ref float maxStepZ)
        {
            int tiers = 0;
            float maxEnd = c.MaxDropEnd;
            for (int i = 0; i < c.Burst.ActiveCount; i++)
            {
                ref var d = ref c.Burst.Drops[i];
                if (d.Outcome != BloodDropOutcome.Expired) continue;
                if (!TrySweepDropToLowerStep(ref d, probe, room, origin, upperFloorY, exclMask, isExcl, out var hit)) continue;
                if (d.End > maxEnd) maxEnd = d.End;
                if (hit.y < minStepY) minStepY = hit.y;
                if (hit.z < minStepZ) minStepZ = hit.z;
                if (hit.z > maxStepZ) maxStepZ = hit.z;
                RecordDistinctStepTier(hit.y, stepTierScratch, ref tiers);
            }
            c.MaxDropEnd = maxEnd;
            return tiers;
        }

        private static bool TrySweepDropToLowerStep(ref BloodDepthBurst.Drop d, BloodGeometryProbe probe, Transform room, Vector3 origin, float upperFloorY,
            int exclMask, Func<Renderer, bool> isExcl, out Vector3 hit)
        {
            hit = default;
            float tStart = Mathf.Max(0.10f, d.End);
            const float tLimit = 1.42f;
            const int segs = 10;
            Vector3 prev = d.At(tStart);
            for (int s = 1; s <= segs; s++)
            {
                float t = Mathf.Lerp(tStart, tLimit, s / (float)segs);
                Vector3 cur = d.At(t);
                if (cur.z < origin.z - 10.5f || cur.y < upperFloorY - 5.5f) return false;
                if (!probe.TryProbeLowerStepSurface(room, prev, cur, upperFloorY, exclMask, isExcl, out hit, out float frac))
                { prev = cur; continue; }
                d.End = Mathf.Lerp(Mathf.Lerp(tStart, tLimit, (s - 1) / (float)segs), t, frac);
                d.Outcome = BloodDropOutcome.Floor;
                return true;
            }
            return false;
        }

        private static void RecordDistinctStepTier(float hitY, float[] tierY, ref int tiers)
        {
            for (int k = 0; k < tiers; k++)
                if (Mathf.Abs(tierY[k] - hitY) <= 0.16f) return;
            if (tiers < StepSlotCount) tierY[tiers++] = hitY;
        }

        public static Vector2 PrintSize => new Vector2(16, 24) * PixelBloodInk.Unit;
        public static Vector3 SolePosition(Vector3 p, Vector3 n, bool left, float dir)
            => new Vector3(PixelBloodInk.Snap(p.x), p.y, PixelBloodInk.Snap(p.z)) + n * 0.028f + Vector3.forward * ((left ? 4 : -4) * PixelBloodInk.Unit * dir);

        public static bool TryFitSoleOnDeck(Vector3 rawOrigin, bool hasDeck, float minZ, float maxZ, out Vector3 fitted, out Vector2 size)
        {
            fitted = rawOrigin; size = PrintSize;
            if (!hasDeck) return true;
            float span = maxZ - minZ;
            int zU = span >= 26f * PixelBloodInk.Unit ? 24 : span >= 18f * PixelBloodInk.Unit ? 16 : span >= 10f * PixelBloodInk.Unit ? 8 : 0;
            if (zU == 0) return false;
            float half = (zU * 0.5f + 1f) * PixelBloodInk.Unit, lo = minZ + half, hi = maxZ - half;
            if (lo > hi) return false;
            float cl = Mathf.Clamp(rawOrigin.z, lo, hi), sn = PixelBloodInk.Snap(cl);
            if (sn < lo) sn = Mathf.Ceil(lo * PixelBloodInk.Ppu) * PixelBloodInk.Unit;
            if (sn > hi) sn = Mathf.Floor(hi * PixelBloodInk.Ppu) * PixelBloodInk.Unit;
            fitted = new Vector3(rawOrigin.x, rawOrigin.y, (sn < lo - 0.0001f || sn > hi + 0.0001f) ? cl : sn);
            size = new Vector2(PrintSize.x, zU * PixelBloodInk.Unit);
            return true;
        }

        public static float Pigment(float strength, float ageFraction)
            => strength <= 0f ? 0f : (0.46f + 0.54f * Mathf.Pow(Mathf.Clamp01(strength), 0.75f)) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.55f, 1f, ageFraction)));

        public bool Stamp(Vector3 p, Vector3 n, bool left, float facing, float strength, BloodFluidProfile fluid, bool hasDeck = false, float minZ = 0f, float maxZ = 0f)
        {
            if (disposed || !TryFitSoleOnDeck(SolePosition(p, n, left, facing), hasDeck, minZ, maxZ, out var orig, out var size)) return false;
            ref var m = ref OpenMark(printCur); printCur = (printCur + 1) % PrintSlots;
            m.Origin = orig; m.Facing = facing; m.Strength = strength; m.Fluid = fluid;
            m.Life = fluid.FootprintLifeSeconds > 0.1f ? fluid.FootprintLifeSeconds : DefaultFootprintLife;
            m.Size = size; m.Variant = left ? 1f : 0f;
            m.Renderer.transform.SetPositionAndRotation(m.Origin, Quaternion.FromToRotation(Vector3.up, n) * Quaternion.Euler(90f, 0f, 0f));
            m.Renderer.transform.localScale = new Vector3(m.Size.x, m.Size.y, 1f);
            return true;
        }

        public void Kick(Vector3 p, BloodStride kind, float facing, BloodFluidProfile fluid)
        {
            if (disposed) return;
            int count = kind == BloodStride.Land ? 17 : kind == BloodStride.Run ? 8 : kind == BloodStride.Walk ? 4 : 0;
            for (int i = 0; i < count; i++)
            {
                ref var m = ref OpenMark(PrintSlots + dropCur); dropCur = (dropCur + 1) % DropSlots;
                float jit = Hash(sequence), scat = Hash(sequence + 719);
                bool land = kind == BloodStride.Land, run = kind == BloodStride.Run, main = i == 0 || (land && i == 1);
                bool fwd = land ? (i % 5 == 0 || i % 5 == 3 || i % 5 == 4) : run ? i >= 6 : i == 3;
                float sgn = fwd ? facing : -facing, len = land ? 1.82f : run ? 1.46f : 0.81f, dur = land ? 0.656f : run ? 0.54f : 0.395f;
                float fac = fwd ? (land ? 0.89f : 0.62f) : 1f, dist = main ? 0.84f + 0.14f * scat : 0.21f + 0.88f * scat;
                m.Travel = sgn * len * fac * dist; m.Life = dur * (main ? 1f - 0.09f * jit : 0.46f + 0.54f * jit) * Mathf.Sqrt(fac);
                m.Radius = main ? 1.31f : scat > 0.63f ? 0.98f : 0.61f; m.Facing = Mathf.Sign(m.Travel);
                m.Delay = i < 2 ? 0f : 0.061f * Hash(sequence + 187);
                m.Origin = p + new Vector3(m.Facing * (0.035f + scat * 0.12f), 0.025f, -0.14f - jit * 0.18f);
                m.Depth = depthEnabled ? (Hash(sequence + 411) * 2f - 1f) * (land ? 1.42f : run ? 0.94f : 0.52f) : 0f;
                m.Fluid = fluid; m.Variant = 0.30f + 0.24f * Hash(sequence + 993); m.Strength = 1f;
                bool behind = m.Depth > 0.02f;
                m.Renderer.sharedMaterial = behind ? backDropMat : frontDropMat;
                int lid = SortingLayer.NameToID(behind ? "Platform" : "Particles"); if (lid != 0) m.Renderer.sortingLayerID = lid;
                m.Renderer.sortingOrder = behind ? 20 : 4;
            }
        }

        public bool StepActor(Vector2 foot, bool supported, Vector2 groundNormal, Vector2 groundPoint, float actorZ, float speedX, float facingX, bool stepEvent, float now, Transform roomRoot = null)
        {
            return StepActor(ref Sole, Audio, foot, supported, groundNormal, groundPoint, actorZ, speedX, facingX, stepEvent, now, roomRoot);
        }

        public bool StepActor(ref BloodSole actorSole, Vector2 foot, bool supported, Vector2 groundNormal, Vector2 groundPoint, float actorZ, float speedX, float facingX, bool stepEvent, float now, Transform roomRoot = null)
        {
            return StepActor(ref actorSole, null, foot, supported, groundNormal, groundPoint, actorZ, speedX, facingX, stepEvent, now, roomRoot);
        }

        public bool StepActor(ref BloodSole actorSole, BloodFootstepAudioTracker actorAudio, Vector2 foot, bool supported, Vector2 groundNormal, Vector2 groundPoint, float actorZ, float speedX, float facingX, bool stepEvent, float now, Transform roomRoot = null)
        {
            var stride = actorSole.Move(foot, supported, speedX, stepEvent);
            if (stride == BloodStride.None) return false;
            Vector2 n = groundNormal.sqrMagnitude > 0.01f ? groundNormal.normalized : Vector2.up;
            float facing = Mathf.Abs(speedX) > 0.35f ? Mathf.Sign(speedX) : (Mathf.Abs(facingX) > 0.05f ? Mathf.Sign(facingX) : 1f);
            float x = foot.x + (stride == BloodStride.Land ? 0f : 0.10f * facing);
            Vector3 p = new(x, groundPoint.y - (x - groundPoint.x) * n.x / Mathf.Max(0.05f, n.y), actorZ);
            bool wet = Contacts.Touching(p, n, now, out var touchedFluid, context);
            float transfer = actorSole.Transfer(stride, wet, touchedFluid, out var stampedFluid);
            if (wet)
            {
                WetSteps++; if (stride == BloodStride.Land) WetLandings++;
                LastContactCount = Contacts.LastHits; LastContact = p; actorAudio?.NotifyWetRefill(); Kick(p, stride, facing, touchedFluid);
                return true;
            }
            if (transfer <= 0f) return false;

            bool allowStamp = true, hasDeck = false; float deckMinZ = 0f, deckMaxZ = 0f;
            var probe = context?.GeometryProbe; int tMask = context != null ? context.TerrainMask : 0;
            if (probe != null && tMask != 0)
            {
                Transform room = roomRoot ? roomRoot : context.ResidueParent; int excl = context.ExcludedWallMask; var isExcl = context.IsExcludedBackdropRenderer;
                using var queryScope = probe.BeginQueryScope(room, excl, isExcl);
                const float halfX = 0.44f;
                BloodDeckProbeOutcome ProbeSpan(float cx, out float mn, out float mx)
                {
                    mn = mx = 0f;
                    var l = probe.ProbeFloorColumn(room, cx - halfX, p.y, p.z, tMask, excl, isExcl, out float l0, out float l1);
                    var m = probe.ProbeFloorColumn(room, cx, p.y, p.z, tMask, excl, isExcl, out float m0, out float m1, false);
                    var r = probe.ProbeFloorColumn(room, cx + halfX, p.y, p.z, tMask, excl, isExcl, out float r0, out float r1, false);
                    if (l == BloodDeckProbeOutcome.Supported3D && m == BloodDeckProbeOutcome.Supported3D && r == BloodDeckProbeOutcome.Supported3D)
                    { mn = Mathf.Max(l0, Mathf.Max(m0, r0)); mx = Mathf.Min(l1, Mathf.Min(m1, r1)); return mx > mn ? BloodDeckProbeOutcome.Supported3D : BloodDeckProbeOutcome.RejectedBy3DBounds; }
                    return (l == BloodDeckProbeOutcome.No3DGeometry && m == BloodDeckProbeOutcome.No3DGeometry && r == BloodDeckProbeOutcome.No3DGeometry) ? BloodDeckProbeOutcome.No3DGeometry : BloodDeckProbeOutcome.RejectedBy3DBounds;
                }
                var outc = ProbeSpan(p.x, out deckMinZ, out deckMaxZ);
                if (outc == BloodDeckProbeOutcome.Supported3D) hasDeck = true;
                else if (outc == BloodDeckProbeOutcome.No3DGeometry)
                    allowStamp = BloodGeometryProbe.TryFindStaticFloor2D(new Vector2(p.x - halfX, p.y + 0.14f), 0.28f, tMask, out var lh, out _, out _) && Mathf.Abs(lh.y - p.y) <= 0.09f &&
                                 BloodGeometryProbe.TryFindStaticFloor2D(new Vector2(p.x + halfX, p.y + 0.14f), 0.28f, tMask, out var rh, out _, out _) && Mathf.Abs(rh.y - p.y) <= 0.09f;
                else if (ProbeSpan(p.x - 0.34f, out deckMinZ, out deckMaxZ) == BloodDeckProbeOutcome.Supported3D) { p.x -= 0.34f; hasDeck = true; }
                else if (ProbeSpan(p.x + 0.34f, out deckMinZ, out deckMaxZ) == BloodDeckProbeOutcome.Supported3D) { p.x += 0.34f; hasDeck = true; }
                else allowStamp = false;
            }
            if (allowStamp && Stamp(p, n, actorSole.Left, facing, transfer, stampedFluid, hasDeck, deckMinZ, deckMaxZ))
            { Prints++; LastTransfer = transfer; LastContact = p; LastLeft = actorSole.Left; return true; }
            return false;
        }

        public void ChargeSole(int steps, BloodFluidProfile fluid, bool emitSplash = false, Vector3 origin = default, float facing = 1f)
        {
            Sole.Charge(steps, fluid);
            if (steps >= BloodSole.TrailLength) Audio.NotifyWetRefill(); else Audio.NotifyPartialCharge(steps);
            if (emitSplash) Kick(origin, BloodStride.Walk, facing, fluid);
        }

        public void RebaseOnRoomEntry(int maxCarry)
        {
            int carry = Mathf.Min(Sole.Remaining, Mathf.Max(0, maxCarry));
            Sole.RebaseOnRoomEntry(carry);
            if (carry > 0) Audio.NotifyPartialCharge(carry);
        }

        public void Advance(float motionDt, float lifeDt)
        {
            if (disposed) return;
            if (depthEnabled) Contacts.RetireDeferred2DLandings();
            AdvanceClouds(lifeDt);
            VisiblePrints = VisibleDrops = 0;
            for (int i = 0; i < marks.Length; i++)
            {
                ref var m = ref marks[i]; if (!m.Active) continue;
                bool isPrint = i < PrintSlots; m.Age += isPrint ? lifeDt : motionDt;
                float el = m.Age - m.Delay; if (el < 0f) continue;
                if (el >= m.Life) { m.Renderer.enabled = false; m.Active = false; continue; }
                m.Renderer.enabled = true; float t = el / m.Life;
                if (isPrint) VisiblePrints++;
                else
                {
                    VisibleDrops++;
                    m.Renderer.transform.SetPositionAndRotation(PixelBloodInk.Snap(m.Origin + new Vector3(m.Travel * t, 11.5f * el * (m.Life - el), m.Depth * t)), Quaternion.identity);
                    m.Renderer.transform.localScale = Vector3.one;
                    float sec = Mathf.Min(Mathf.Lerp(0.064f, 0.025f, Mathf.SmoothStep(0f, 1f, t * 2f)), 0.15f * t + 0.009f);
                    var tail = Vector2.ClampMagnitude(-new Vector2(m.Travel / m.Life, 11.5f * (m.Life - 2f * el)) * (sec * PixelBloodInk.Ppu), 5.1f);
                    props.SetVector(TrailId, new Vector4(tail.x, tail.y, m.Radius * (1f - 0.36f * t), t));
                }
                props.SetVector(ParamsId, new Vector4(isPrint ? 2f : 3f, m.Seed, m.Variant, 1f));
                props.SetVector(TimingId, new Vector4(isPrint ? Mathf.Clamp01(t * 0.5f + (1f - m.Strength) * 0.24f) : 0f, isPrint ? Pigment(m.Strength, t) : Mathf.Clamp01((1f - t) * 7f), 0f, m.Facing));
                props.SetVector(WallDepthId, new Vector4(0f, 0f, paletteOverride, DefaultFadeEnd));
                props.SetVector(PigmentId, ToVec(m.Fluid.ResolveShaderPigment()));
                m.Renderer.SetPropertyBlock(props);
            }
        }

        private void AdvanceClouds(float dt)
        {
            if (!liveClouds || dt <= 0f) return;
            liveClouds = false; ActiveAirborneDrops = ActiveWallReceivers = ActiveFloorReceivers = 0;
            backVerts.Clear(); backUv.Clear(); backCols.Clear(); backTris.Clear();
            frontVerts.Clear(); frontUv.Clear(); frontCols.Clear(); frontTris.Clear();

            for (int ci = 0; ci < SlotLimit; ci++)
            {
                var c = clouds[ci]; if (c == null || c.Age < 0f) continue;
                c.Age += dt; float t = c.Age;
                bool hasWall = c.WallRenderer && c.WallRenderer.enabled, hasFloor = c.FloorRenderer && c.FloorRenderer.enabled;
                float flightEnd = Mathf.Max(c.Burst.FlightDuration, c.MaxDropEnd);
                if (t >= ((hasWall || hasFloor) ? c.Hold + c.Fade : flightEnd)) { EndCloud(c); continue; }
                liveClouds = true;
                float progWall = Mathf.Clamp01(t / Mathf.Max(0.05f, c.Burst.FlightDuration)), progFloor = Mathf.Clamp01(t / Mathf.Max(0.05f, flightEnd));
                float ox = Mathf.Clamp01((t - 0.35f) / 4f), fade = 1f - Mathf.InverseLerp(c.Hold, c.Hold + c.Fade, t);
                if (hasWall)
                {
                    ActiveWallReceivers++; c.WallMat.SetFloat(FlightId, progWall);
                    float drip = c.IsHit ? 0f : Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(c.Burst.FirstHit, c.Burst.FirstHit + 2.6f / Mathf.Max(0.25f, c.Fluid.GravityRunSpeed), t));
                    c.WallMat.SetVector(TimingId, new Vector4(ox, fade, drip, c.DirX));
                }
                if (hasFloor)
                {
                    ActiveFloorReceivers++; c.FloorMat.SetFloat(FlightId, progFloor);
                    float floorDrip = c.IsHit ? 0f : Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.32f, 0.32f + 2.2f / Mathf.Max(0.25f, c.Fluid.GravityRunSpeed), t));
                    c.FloorMat.SetVector(TimingId, new Vector4(ox, fade, floorDrip, c.DirX));
                }
                if (t < flightEnd) EmitCloudAirDrops(c, t);
            }
            UploadAir(backAirRenderer, backMesh, backVerts, backUv, backCols, backTris);
            UploadAir(frontAirRenderer, frontMesh, frontVerts, frontUv, frontCols, frontTris);
        }

        private void EmitCloudAirDrops(Cloud c, float t)
        {
            float splitZ = c.OriginZ + DepthSplitEps;
            for (int i = 0; i < c.Burst.ActiveCount; i++)
            {
                var d = c.Burst.Drops[i]; if (t >= d.End) continue;
                ActiveAirborneDrops++;
                float alpha = (d.Outcome == BloodDropOutcome.Wall || d.Outcome == BloodDropOutcome.Floor) ? 1f : Mathf.Min(1f, (d.End - t) * 14f);
                Vector3 pos = d.At(t); AddAirDot(pos, d.Radius, alpha, pos.z > splitZ, c.VertexPigment);
                if (d.Radius <= 0.62f || t <= 0.014f) continue;
                Vector3 tp1 = d.At(t - 0.014f);
                AddAirDot(tp1, d.Radius * 0.72f, alpha * 0.82f, tp1.z > splitZ, c.VertexPigment);
                if (d.Radius > 0.82f && t > 0.030f)
                {
                    Vector3 tp2 = d.At(t - 0.030f);
                    AddAirDot(tp2, 0.5f, alpha * 0.58f, tp2.z > splitZ, c.VertexPigment);
                }
            }
        }

        private void AddAirDot(Vector3 p, float radius, float alpha, bool behind, Color32 pigment)
        {
            var v = behind ? backVerts : frontVerts; var u = behind ? backUv : frontUv; var c = behind ? backCols : frontCols; var tr = behind ? backTris : frontTris;
            int s = v.Count; p = root.InverseTransformPoint(new Vector3(PixelBloodInk.Snap(p.x), PixelBloodInk.Snap(p.y), p.z));
            float r = (radius > 0.72f ? 1.10f : 0.65f) * PixelBloodInk.Unit;
            v.Add(p + new Vector3(-r, -r)); v.Add(p + new Vector3(r, -r)); v.Add(p + new Vector3(r, r)); v.Add(p + new Vector3(-r, r));
            var shade = new Vector2(0.235f + radius * 0.225f, alpha);
            u.Add(shade); u.Add(shade); u.Add(shade); u.Add(shade); c.Add(pigment); c.Add(pigment); c.Add(pigment); c.Add(pigment);
            tr.Add(s); tr.Add(s + 1); tr.Add(s + 2); tr.Add(s + 2); tr.Add(s + 3); tr.Add(s);
        }

        private static void UploadAir(MeshRenderer r, Mesh m, List<Vector3> v, List<Vector2> u, List<Color32> c, List<int> tr)
        {
            if (!r) return;
            if (v.Count == 0) { if (r.enabled) { r.enabled = false; m.Clear(); } return; }
            r.enabled = true;
            m.Clear(); m.SetVertices(v); m.SetUVs(0, u); m.SetColors(c); m.SetTriangles(tr, 0);
        }

        private ref Mark OpenMark(int index)
        {
            ref var m = ref marks[index];
            if (!m.Renderer) m.Renderer = MakeRenderer(index < PrintSlots ? "Footprint" : "Shoe spray", quad, index < PrintSlots ? printMat : frontDropMat, index < PrintSlots ? "Platform" : "Particles", index < PrintSlots ? 10 : 4);
            m.Renderer.enabled = false; m.Active = true; m.Seed = 1 + ++sequence % 983; m.Age = m.Delay = 0f;
            return ref m;
        }

        private void EndCloud(Cloud c)
        {
            if (c.WallMat) c.WallMat.SetFloat(FlightId, -1f); if (c.WallRenderer) c.WallRenderer.enabled = false;
            if (c.FloorMat) c.FloorMat.SetFloat(FlightId, -1f); if (c.FloorRenderer) c.FloorRenderer.enabled = false;
            if (c.Age >= 0f) Contacts.RevokeOwnedFloorPatch(c.SlotIndex);
            c.Age = -1f;
        }

        private void ClearClouds()
        {
            for (int i = 0; i < SlotLimit; i++) if (clouds[i] != null) EndCloud(clouds[i]);
            liveClouds = false; ActiveAirborneDrops = ActiveWallReceivers = ActiveFloorReceivers = 0;
            if (backAirRenderer) backAirRenderer.enabled = false; if (frontAirRenderer) frontAirRenderer.enabled = false;
        }

        public void ClearRoom()
        {
            ClearClouds(); Contacts.Clear();
            for (int i = 0; i < marks.Length; i++) { marks[i].Active = false; if (marks[i].Renderer) marks[i].Renderer.enabled = false; }
            VisiblePrints = VisibleDrops = 0;
        }

        public void Dispose()
        {
            if (disposed) return; disposed = true; ClearRoom();
            for (int i = 0; i < SlotLimit; i++)
            {
                var c = clouds[i]; if (c == null) continue;
                if (c.WallRenderer) BloodVisualResources.DestroyOwned(c.WallRenderer.gameObject);
                if (c.FloorRenderer) BloodVisualResources.DestroyOwned(c.FloorRenderer.gameObject);
                BloodVisualResources.DestroyOwned(c.WallMat); BloodVisualResources.DestroyOwned(c.WallTex);
                BloodVisualResources.DestroyOwned(c.FloorMat); BloodVisualResources.DestroyOwned(c.FloorTex);
                clouds[i] = null;
            }
            for (int i = 0; i < marks.Length; i++) { if (marks[i].Renderer) BloodVisualResources.DestroyOwned(marks[i].Renderer.gameObject); marks[i] = default; }
            if (backAirRenderer) BloodVisualResources.DestroyOwned(backAirRenderer.gameObject);
            if (frontAirRenderer) BloodVisualResources.DestroyOwned(frontAirRenderer.gameObject);
            BloodVisualResources.DestroyOwned(backMesh); BloodVisualResources.DestroyOwned(frontMesh);
            BloodVisualResources.DestroyOwned(quad); BloodVisualResources.DestroyOwned(volumeCube); BloodVisualResources.DestroyOwned(soleTex);
            BloodVisualResources.DestroyOwned(printMat); BloodVisualResources.DestroyOwned(backDropMat);
            BloodVisualResources.DestroyOwned(frontDropMat); BloodVisualResources.DestroyOwned(backAirMat); BloodVisualResources.DestroyOwned(frontAirMat);
            if (ownsRoot && root) BloodVisualResources.DestroyOwned(root.gameObject);
        }

        private static float Hash(uint s) { s ^= s >> 16; s = unchecked(s * 0x7feb352du); s ^= s >> 15; return (s & 65535u) / 65536f; }
    }
}
