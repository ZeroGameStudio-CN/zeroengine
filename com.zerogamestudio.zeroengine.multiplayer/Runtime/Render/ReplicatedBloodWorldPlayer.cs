#if ZE_MULTIPLAYER_HAS_RENDER_VISUALS
using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Render;

namespace ZeroEngine.Multiplayer.Render
{
    /// <summary>
    /// Client-side playback coordinator for compact 24-byte <see cref="ReplicatedBloodWorldCue"/> batches,
    /// per-actor independent <see cref="BloodSole"/> wet footsteps (0 network footprint traffic),
    /// and (on ZE.Render &gt;= 1.2.0) persistent floor puddle reconnect baseline reconciliation.
    /// </summary>
    public sealed class ReplicatedBloodWorldPlayer
    {
        private sealed class ActorFootState
        {
            public BloodSole Sole;
            public readonly BloodFootstepAudioTracker Audio = new();
        }

        private readonly Func<BloodVisualContext> _getContext;
        private readonly Func<byte, BloodFluidProfile> _resolveFluid;
        private readonly SlidingWindowEventLedger _cueLedger = new();
        private readonly Dictionary<NetworkEntityKey, ActorFootState> _actorFeet = new();
        private readonly HashSet<uint> _appliedResidueIds = new();
        private readonly HashSet<uint> _baselineScratchIds = new();
        private readonly List<uint> _removeScratchIds = new();
        private uint _epoch;
        private uint _roomGeneration;

        public ReplicatedBloodWorldPlayer(
            Func<BloodVisualContext> getContext,
            Func<byte, BloodFluidProfile> resolveFluid = null)
        {
            _getContext = getContext ?? throw new ArgumentNullException(nameof(getContext));
            _resolveFluid = resolveFluid ?? DefaultResolveFluid;
        }

        public int TrackedFootActors => _actorFeet.Count;
        public int AppliedKeyedResidues => _appliedResidueIds.Count;
        public long CuesPlayed { get; private set; }
        public long CuesRejected { get; private set; }

        public void BeginScope(uint epoch, uint roomGeneration)
        {
            if (epoch == _epoch && roomGeneration == _roomGeneration)
                return;
            _epoch = epoch;
            _roomGeneration = roomGeneration;
            _cueLedger.Reset();
            _appliedResidueIds.Clear();
            foreach (ActorFootState foot in _actorFeet.Values)
                foot.Sole.RebaseOnRoomEntry(2);
        }

        public void Reset()
        {
            _epoch = 0u;
            _roomGeneration = 0u;
            _cueLedger.Reset();
            _actorFeet.Clear();
            _appliedResidueIds.Clear();
            CuesPlayed = 0;
            CuesRejected = 0;
        }

        public void RemoveActor(NetworkEntityKey entity) => _actorFeet.Remove(entity);

        public int PlayBatch(
            uint epoch,
            uint roomGeneration,
            Vector3 roomOrigin,
            IReadOnlyList<ReplicatedBloodWorldCue> cues,
            Transform roomRoot = null,
            Action<Vector3, Vector2, uint> onIceShatter = null)
        {
            if (epoch == 0u || cues == null || cues.Count == 0)
                return 0;

            if (_epoch != 0u && epoch < _epoch)
            {
                CuesRejected += cues.Count;
                return 0;
            }
            if (epoch > _epoch || roomGeneration > _roomGeneration)
                BeginScope(epoch, roomGeneration);
            else if (roomGeneration < _roomGeneration)
            {
                CuesRejected += cues.Count;
                return 0;
            }

            BloodVisualContext ctx = _getContext();
            if (ctx == null || ctx.IsDisposed)
                return 0;

            BloodFluidTracks tracks = ctx.GetOrCreateFluidTracks(roomRoot);
            float now = ctx.GameplayNow != null ? ctx.GameplayNow() : Time.time;
            int played = 0;

            for (int i = 0; i < cues.Count; i++)
            {
                ReplicatedBloodWorldCue cue = cues[i];
                if (!cue.IsValid || !_cueLedger.TryAccept(cue.EventId, out _))
                {
                    CuesRejected++;
                    continue;
                }

                Vector3 worldPos = roomOrigin + new Vector3(cue.PositionX, cue.PositionY, cue.PositionZ);
                Vector2 dir = new Vector2(cue.DirectionX, cue.DirectionY);
                Vector2 px = new Vector2(cue.PixelSizeX, cue.PixelSizeY);
                BloodFluidProfile fluid = _resolveFluid(cue.FluidId);

                switch (cue.Kind)
                {
                    case ReplicatedBloodWorldCueKind.HitSpray:
                        ctx.OnHitSpray(worldPos, dir, px, cue.Seed);
                        tracks?.EmitSpray(worldPos, dir, isDeath: false, intensity: 0.45f, fluid, roomRoot);
                        played++;
                        break;

                    case ReplicatedBloodWorldCueKind.DeathBurst:
                        ctx.OnDeathBurst(worldPos, dir, px, cue.Seed);
                        tracks?.EmitSpray(worldPos, dir, isDeath: true, intensity: 1f, fluid, roomRoot);
                        played++;
                        break;

                    case ReplicatedBloodWorldCueKind.FloorPuddle:
                        ctx.SpawnCrowdFloorPuddle(worldPos, new Vector3(dir.x, dir.y > 0.01f ? dir.y : 1f, 0f), px, cue.Seed);
                        tracks?.Contacts.AddZone(worldPos, Mathf.Max(0.55f, px.x * 12f), Mathf.Max(4f, cue.DurationTicks * 0.05f), now, fluid);
                        played++;
                        break;

                    case ReplicatedBloodWorldCueKind.WetZone:
                        float radius = Mathf.Clamp(cue.Param0 / 64f, 0.25f, 4f);
                        float duration = Mathf.Max(1f, cue.DurationTicks * 0.05f);
                        tracks?.Contacts.AddZone(worldPos, radius, duration, now, fluid);
                        played++;
                        break;

                    case ReplicatedBloodWorldCueKind.IceShatter:
                        onIceShatter?.Invoke(worldPos, dir, cue.Seed);
                        played++;
                        break;
                }
            }

            CuesPlayed += played;
            return played;
        }

        /// <summary>
        /// Steps an individual actor's independent wet sole against the room's shared wet zones and
        /// footprint decal pool (0 network traffic for footsteps across 2-4 players).
        /// </summary>
        public bool StepActorFootprints(
            NetworkEntityKey entity,
            Vector2 footWorldPos,
            bool grounded,
            Vector2 groundNormal,
            Vector2 groundPoint,
            float actorZ,
            float speedX,
            float facingX,
            bool stepEvent,
            Transform roomRoot = null,
            bool enableAudioTracker = false)
        {
            if (!entity.IsValid)
                return false;

            BloodVisualContext ctx = _getContext();
            if (ctx == null || ctx.IsDisposed)
                return false;

            BloodFluidTracks tracks = ctx.GetOrCreateFluidTracks(roomRoot);
            if (tracks == null)
                return false;

            if (!_actorFeet.TryGetValue(entity, out ActorFootState state))
            {
                state = new ActorFootState();
                _actorFeet[entity] = state;
            }

            float now = ctx.GameplayNow != null ? ctx.GameplayNow() : Time.time;
#if ZE_MULTIPLAYER_HAS_RENDER_FLOOR_RESIDUE
            return tracks.StepActor(
                ref state.Sole,
                enableAudioTracker ? state.Audio : null,
                footWorldPos,
                grounded,
                groundNormal,
                groundPoint,
                actorZ,
                speedX,
                facingX,
                stepEvent,
                now,
                roomRoot);
#else
            // Fallback on ZE.Render 1.1.1 without multi-sole StepActor overload.
            var stride = state.Sole.Move(footWorldPos, grounded, speedX, stepEvent);
            if (stride == BloodStride.None) return false;
            Vector3 p = new Vector3(footWorldPos.x, groundPoint.y, actorZ);
            bool wet = tracks.Contacts.Touching(p, groundNormal.sqrMagnitude > 0.01f ? groundNormal.normalized : Vector2.up, now, out var touchedFluid, ctx);
            float transfer = state.Sole.Transfer(stride, wet, touchedFluid, out _);
            if (!wet && transfer > 0f)
            {
                ctx.SpawnFootprint(p, Mathf.Abs(facingX) > 0.05f ? Mathf.Sign(facingX) : 1f, new Vector2(0.0625f, 0.0625f), transfer, unchecked((uint)entity.EntityId.Value ^ (uint)Time.frameCount));
                return true;
            }
            return wet;
#endif
        }

        /// <summary>
        /// Reconciles persistent main floor blood puddles from a reconnect baseline with remaining lifetimes
        /// (no burst replay). Uses native <see cref="BloodVisualContext.UpsertFloorResidue"/> on ZE.Render &gt;= 1.2.0.
        /// </summary>
        public int ApplyFloorResidueBaseline(
            uint epoch,
            uint roomGeneration,
            Vector3 roomOrigin,
            IReadOnlyList<ReplicatedBloodFloorResidueState> residues,
            Transform roomRoot = null)
        {
            if (epoch == 0u) return 0;
            if (_epoch != 0u && epoch < _epoch) return 0;
            if (epoch > _epoch || roomGeneration > _roomGeneration)
                BeginScope(epoch, roomGeneration);
            else if (roomGeneration < _roomGeneration)
                return 0;

            BloodVisualContext ctx = _getContext();
            if (ctx == null || ctx.IsDisposed)
                return 0;

            BloodFluidTracks tracks = ctx.GetOrCreateFluidTracks(roomRoot);
            float now = ctx.GameplayNow != null ? ctx.GameplayNow() : Time.time;

            _baselineScratchIds.Clear();
            int upserted = 0;

            if (residues != null)
            {
                for (int i = 0; i < residues.Count; i++)
                {
                    ReplicatedBloodFloorResidueState r = residues[i];
                    if (!r.IsValid) continue;
                    _baselineScratchIds.Add(r.LocalId);
                    Vector3 worldPos = roomOrigin + new Vector3(r.PositionX, r.PositionY, r.PositionZ);
                    BloodFluidProfile fluid = _resolveFluid(r.FluidId);

#if ZE_MULTIPLAYER_HAS_RENDER_FLOOR_RESIDUE
                    var localResidue = new BloodFloorResidue(
                        r.LocalId,
                        worldPos,
                        new Vector3(r.NormalUnitX, r.NormalUnitY, 0f),
                        new Vector2(r.SizeX, r.SizeY),
                        new Vector2(r.PixelSize, r.PixelSize),
                        fluid,
                        r.Seed,
                        r.AgeSeconds,
                        r.HoldSeconds,
                        r.FadeSeconds);
                    if (ctx.UpsertFloorResidue(in localResidue))
                    {
                        _appliedResidueIds.Add(r.LocalId);
                        upserted++;
                    }
#else
                    if (_appliedResidueIds.Add(r.LocalId))
                    {
                        ctx.SpawnCrowdFloorPuddle(worldPos, new Vector3(r.NormalUnitX, r.NormalUnitY, 0f), new Vector2(r.PixelSize, r.PixelSize), r.Seed);
                        upserted++;
                    }
#endif
                    float remaining = Mathf.Max(0.5f, (r.HoldSeconds + r.FadeSeconds) - r.AgeSeconds);
                    tracks?.Contacts.AddZone(worldPos, Mathf.Max(0.55f, r.SizeX * 0.5f), remaining, now, fluid);
                }
            }

            _removeScratchIds.Clear();
            foreach (uint id in _appliedResidueIds)
            {
                if (!_baselineScratchIds.Contains(id))
                    _removeScratchIds.Add(id);
            }

            for (int i = 0; i < _removeScratchIds.Count; i++)
            {
                uint id = _removeScratchIds[i];
                _appliedResidueIds.Remove(id);
#if ZE_MULTIPLAYER_HAS_RENDER_FLOOR_RESIDUE
                ctx.RemoveFloorResidue(id);
#endif
            }

            return upserted;
        }

        private static BloodFluidProfile DefaultResolveFluid(byte fluidId) =>
            fluidId == BloodFluidProfile.Oil.Id ? BloodFluidProfile.Oil : BloodFluidProfile.Blood;
    }
}
#endif
