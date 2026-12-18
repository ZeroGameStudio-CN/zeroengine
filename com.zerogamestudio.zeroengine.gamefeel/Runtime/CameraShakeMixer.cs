using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>
    /// Reusable, allocation-free, pure-C# multi-layer camera-shake mixer.
    /// Separates Action (swing/motion), Impact (hit/fallback), and Presentation (cinematic/owned)
    /// layers so swing and hit never block or starve each other, groups same-pulse hits via
    /// <see cref="FeedbackKey"/>, applies live-envelope dominance weighting and smooth
    /// <see cref="ImpactEnvelopes.SoftCompressVector"/> saturation, and protects primary impact
    /// kick from opposing-direction cancellation.
    /// </summary>
    public sealed class CameraShakeMixer
    {
        private struct Slot
        {
            public bool Active;
            public bool Fresh;
            public int Generation;
            public CameraShakeSpec Spec;
            public CameraShakeLayer Layer;
            public CameraShakeRole Role;
            public float DirX;
            public float DirY;
            public bool HasExplicitDirection;
            public float EffectiveAmplitude;
            public float Elapsed;
            public float PrimaryPhase;
            public float NoisePhase;
            public uint Seed;
            public int ExtraContacts;
            public FeedbackKey GroupKey;
            public int GroupIndex;
            public ulong SubmissionOrder;
        }

        private struct GroupEntry
        {
            public bool Used;
            public FeedbackKey Key;
            public CameraShakeRole Role;
            public int Slot;
            public int SlotGeneration;
            public double RetainUntil;
        }

        private readonly long mixerId;
        private readonly CameraShakeMixerPolicy policy;
        private readonly CameraShakeCurveTable curveTable;
        private readonly Slot[] slots;
        private readonly GroupEntry[] groups;
        private readonly uint[] layerSeedCounters = new uint[3];
        private readonly float[] scratchSlotMag;

        private int epoch = 1;
        private ulong nextOrder;
        private double realtimeSeconds;
        private bool isPaused;
        private float resumeBlend = 1f;
        private float hitStopElapsed;
        private bool wasHitStopActive;

        public long MixerId => mixerId;
        public int Epoch => epoch;
        public CameraShakeMixerPolicy Policy => policy;
        public CameraShakeCurveTable CurveTable => curveTable;
        public bool IsPaused => isPaused;

        public int ActiveCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i].Active) count++;
                return count;
            }
        }

        public bool HasActiveShakes
        {
            get
            {
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i].Active) return true;
                return false;
            }
        }

        public CameraShakeMixer(CameraShakeMixerPolicy? policy = null, CameraShakeCurveTable curveTable = null)
        {
            mixerId = VisualEffectLease.CreateOwner();
            this.policy = policy.HasValue ? CameraShakeMixerPolicy.Normalize(policy.Value) : CameraShakeMixerPolicy.Default;
            this.curveTable = curveTable;
            slots = new Slot[this.policy.TotalCapacity];
            groups = new GroupEntry[this.policy.GroupHistoryCapacity];
            scratchSlotMag = new float[slots.Length];
        }

        /// <summary>
        /// Synchronizes pause state immediately (e.g. before Submit on pause/unpause transition frames)
        /// without advancing clocks.
        /// </summary>
        public void SetPaused(bool paused)
        {
            if (paused)
            {
                isPaused = true;
                resumeBlend = 0f;
            }
            else if (isPaused)
            {
                isPaused = false;
                resumeBlend = policy.ResumeBlendSeconds > 0f ? 0f : 1f;
            }
        }

        public CameraShakeHandle Submit(in CameraShakeRequest request)
        {
            if (isPaused && request.Role != CameraShakeRole.Owned)
                return default;

            float rawAmplitude = request.Spec.Amplitude * request.IntensityScale;
            if (!(rawAmplitude > 0f) || float.IsNaN(rawAmplitude) || float.IsInfinity(rawAmplitude))
                return default;
            if (!(request.Spec.TotalDuration > 0f))
                return default;

            float effectiveAmplitude = ResolveLayerAmplitude(rawAmplitude, request.Spec.MaxLayerAmplitude);
            if (!(effectiveAmplitude > 0f))
                return default;

            if (request.Layer == CameraShakeLayer.Impact && request.FeedbackKey.IsValid)
                return SubmitGroupedImpact(in request, effectiveAmplitude);

            return SubmitStandalone(in request, effectiveAmplitude, default, -1);
        }

        public bool TryUpgrade(CameraShakeHandle handle, float newAmplitude)
        {
            if (!IsHandleMatch(handle, out int slotIndex))
                return false;
            if (!(newAmplitude > 0f) || float.IsNaN(newAmplitude) || float.IsInfinity(newAmplitude))
                return false;

            ref Slot slot = ref slots[slotIndex];
            float resolved = ResolveLayerAmplitude(newAmplitude, slot.Spec.MaxLayerAmplitude);
            if (resolved <= slot.EffectiveAmplitude)
                return false;

            slot.EffectiveAmplitude = resolved;
            return true;
        }

        public bool Cancel(CameraShakeHandle handle)
        {
            if (!IsHandleMatch(handle, out int slotIndex))
                return false;

            DeactivateSlot(slotIndex);
            return true;
        }

        public bool IsPlaying(CameraShakeHandle handle) => IsHandleMatch(handle, out _);

        public void CancelLayer(CameraShakeLayer layer)
        {
            GetLayerRange(layer, out int start, out int end);
            for (int i = start; i < end; i++)
            {
                if (slots[i].Active)
                    DeactivateSlot(i);
            }
        }

        /// <summary>
        /// Clears Action and Impact layers (e.g. room transition) while optionally preserving
        /// cross-room Presentation/Owned shakes.
        /// </summary>
        public void ClearCombat(bool includePresentation = false)
        {
            CancelLayer(CameraShakeLayer.Action);
            CancelLayer(CameraShakeLayer.Impact);
            if (includePresentation)
                CancelLayer(CameraShakeLayer.Presentation);

            for (int i = 0; i < groups.Length; i++)
                groups[i] = default;
        }

        public void Reset()
        {
            epoch = unchecked(epoch + 1);
            if (epoch <= 0) epoch = 1;

            for (int i = 0; i < slots.Length; i++)
            {
                int nextGen = NextGeneration(slots[i].Generation);
                slots[i] = new Slot { Generation = nextGen };
            }
            for (int i = 0; i < groups.Length; i++)
                groups[i] = default;

            layerSeedCounters[0] = 0;
            layerSeedCounters[1] = 0;
            layerSeedCounters[2] = 0;
            nextOrder = 0;
            isPaused = false;
            resumeBlend = 1f;
            hitStopElapsed = 0f;
            wasHitStopActive = false;
        }

        public void Advance(
            float unscaledDeltaTime,
            bool paused = false,
            bool isHitStopActive = false,
            bool preserveFreshOnset = false)
        {
            float rawDt = !float.IsNaN(unscaledDeltaTime) && !float.IsInfinity(unscaledDeltaTime) && unscaledDeltaTime > 0f
                ? unscaledDeltaTime
                : 0f;

            if (paused)
            {
                isPaused = true;
                resumeBlend = 0f;
                return;
            }

            if (isPaused)
            {
                isPaused = false;
                resumeBlend = policy.ResumeBlendSeconds > 0f ? 0f : 1f;
            }

            if (rawDt > 0f)
                realtimeSeconds += rawDt;

            if (resumeBlend < 1f)
            {
                resumeBlend = policy.ResumeBlendSeconds > 0f
                    ? Math.Clamp(resumeBlend + rawDt / policy.ResumeBlendSeconds, 0f, 1f)
                    : 1f;
            }

            float effectiveDt = rawDt;
            if (isHitStopActive)
            {
                if (!wasHitStopActive)
                {
                    wasHitStopActive = true;
                    hitStopElapsed = 0f;
                }
                if (rawDt > 0f)
                {
                    float prev = hitStopElapsed;
                    hitStopElapsed += rawDt;
                    if (hitStopElapsed <= policy.HitStopFullSpeedSeconds)
                    {
                        effectiveDt = rawDt;
                    }
                    else if (prev < policy.HitStopFullSpeedSeconds)
                    {
                        float fullPart = policy.HitStopFullSpeedSeconds - prev;
                        float dampedPart = rawDt - fullPart;
                        effectiveDt = fullPart + dampedPart * policy.HitStopDampedScale;
                    }
                    else
                    {
                        effectiveDt = rawDt * policy.HitStopDampedScale;
                    }
                }
            }
            else
            {
                wasHitStopActive = false;
                hitStopElapsed = 0f;
            }

            for (int i = 0; i < slots.Length; i++)
            {
                if (!slots[i].Active) continue;

                ref Slot slot = ref slots[i];
                if (preserveFreshOnset && slot.Fresh)
                {
                    slot.Fresh = false;
                    continue;
                }
                slot.Fresh = false;
                if (effectiveDt > 0f)
                {
                    slot.Elapsed += effectiveDt;
                    float primaryFreq = ResolvePrimaryFrequency(slot.Spec.Frequency, effectiveDt);
                    slot.PrimaryPhase += effectiveDt * primaryFreq;

                    float microFreq = ResolveMicroFrequency(slot.Spec.Frequency, effectiveDt);
                    slot.NoisePhase += effectiveDt * microFreq;
                }

                if (slot.Elapsed >= slot.Spec.TotalDuration)
                    DeactivateSlot(i);
            }

            PruneExpiredGroups();
        }

        /// <summary>
        /// Marks all currently active slots as having presented their frame-0 onset so subsequent frames
        /// advance them even if they were submitted mid-frame after that frame's Advance call.
        /// </summary>
        public void ConsumeFreshOnset()
        {
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i].Active)
                    slots[i].Fresh = false;
            }
        }

        public CameraShakeSample Sample()
        {
            if (isPaused || resumeBlend <= 0f)
                return CameraShakeSample.Zero;

            bool anyActive = false;
            for (int i = 0; i < slots.Length; i++)
            {
                if (!slots[i].Active)
                {
                    scratchSlotMag[i] = 0f;
                    continue;
                }

                ref Slot slot = ref slots[i];
                float env = EvaluateEnvelope(in slot);
                if (!(env > 0f))
                {
                    scratchSlotMag[i] = 0f;
                    continue;
                }

                scratchSlotMag[i] = slot.EffectiveAmplitude * env;
                anyActive = true;
            }

            if (!anyActive)
                return CameraShakeSample.Zero;

            EvaluateLayer(CameraShakeLayer.Impact, out float impactX, out float impactY, out float impactRoll,
                out bool impactActive, out bool impactInOnset);
            EvaluateLayer(CameraShakeLayer.Action, out float actionX, out float actionY, out float actionRoll,
                out _, out _);
            EvaluateLayer(CameraShakeLayer.Presentation, out float presX, out float presY, out float presRoll,
                out _, out _);

            float actionScale = impactActive ? policy.ActionDuckDuringImpact : 1f;
            float otherX = actionX * actionScale + presX;
            float otherY = actionY * actionScale + presY;

            // Protect primary impact kick during initial onset so opposite-direction swing/presentation
            // cannot cancel the impact displacement along the impact direction (retaining lateral detail).
            if (impactInOnset)
            {
                double impactMagSq = (double)impactX * impactX + (double)impactY * impactY;
                if (impactMagSq > 1e-12d)
                {
                    double invMag = 1d / Math.Sqrt(impactMagSq);
                    double ux = impactX * invMag;
                    double uy = impactY * invMag;
                    double proj = otherX * ux + otherY * uy;
                    if (proj < 0d)
                    {
                        otherX -= (float)(ux * proj);
                        otherY -= (float)(uy * proj);
                    }
                }
            }

            float rawX = impactX + otherX;
            float rawY = impactY + otherY;
            float rawRoll = impactRoll + actionRoll * actionScale + presRoll;

            ImpactEnvelopes.SoftCompressVector(rawX, rawY, 0f, policy.MaxViewportOffset,
                out float finalX, out float finalY, out _);
            float finalRoll = ImpactEnvelopes.SoftCompress(rawRoll, policy.MaxRollDegrees);

            if (resumeBlend < 1f)
            {
                finalX *= resumeBlend;
                finalY *= resumeBlend;
                finalRoll *= resumeBlend;
            }

            return new CameraShakeSample(finalX, finalY, finalRoll);
        }

        private CameraShakeHandle SubmitGroupedImpact(in CameraShakeRequest request, float effectiveAmplitude)
        {
            PruneExpiredGroups();

            int match = -1;
            int freeGroup = -1;

            for (int i = 0; i < groups.Length; i++)
            {
                if (!groups[i].Used)
                {
                    if (freeGroup < 0) freeGroup = i;
                    continue;
                }

                if (groups[i].Key == request.FeedbackKey)
                {
                    match = i;
                    break;
                }
            }

            if (match >= 0)
            {
                ref GroupEntry group = ref groups[match];
                if (!IsSlotLive(group.Slot, group.SlotGeneration))
                    return default; // Finished/cancelled group cannot resurrect during retention.

                bool existingIsFallback = group.Role == CameraShakeRole.Fallback;
                bool incomingIsFallback = request.Role == CameraShakeRole.Fallback;
                if (!existingIsFallback && incomingIsFallback)
                    return default; // Explicit impact owns the group; reject fallback.

                ref Slot existingSlot = ref slots[group.Slot];
                bool promotion = existingIsFallback && !incomingIsFallback;
                if (promotion)
                {
                    // Transfer ownership to the explicit hit by bumping generation so stale fallback
                    // handles cannot cancel or upgrade it. Retire immediately if elapsed already
                    // exceeds the explicit spec duration so IsPlaying never disagrees with Sample().
                    if (existingSlot.Elapsed >= request.Spec.TotalDuration)
                    {
                        DeactivateSlot(group.Slot);
                        group.Role = request.Role;
                        return default;
                    }

                    int promotedGen = NextGeneration(existingSlot.Generation);
                    existingSlot.Generation = promotedGen;
                    existingSlot.Role = request.Role;
                    existingSlot.Spec = request.Spec;
                    existingSlot.HasExplicitDirection = request.HasExplicitDirection;
                    if (request.HasExplicitDirection)
                    {
                        existingSlot.DirX = request.DirectionX;
                        existingSlot.DirY = request.DirectionY;
                    }
                    else
                    {
                        uint seedForDir = request.Seed != 0u ? request.Seed : existingSlot.Seed;
                        ResolveSeedDirection(seedForDir, out existingSlot.DirX, out existingSlot.DirY);
                    }
                    existingSlot.EffectiveAmplitude = effectiveAmplitude;
                    if (request.Seed != 0u) existingSlot.Seed = request.Seed;
                    group.Role = request.Role;
                    group.SlotGeneration = promotedGen;
                    RetireUnkeyedImpactFallbacks();
                    return MakeHandle(group.Slot, promotedGen);
                }

                // Same-group multi-target contact or stronger hit within the same pulse.
                // Retention stays anchored to the first event so duplicate/weaker copies never extend it.
                existingSlot.ExtraContacts++;
                if (effectiveAmplitude > existingSlot.EffectiveAmplitude)
                {
                    existingSlot.EffectiveAmplitude = effectiveAmplitude;
                }
                return MakeHandle(group.Slot, existingSlot.Generation);
            }

            // Full retention history rejects new keys rather than evicting a still-retained group
            // (matching FeedbackCoordinator's bounded deduplication contract).
            if (freeGroup < 0)
                return default;

            int groupIndex = freeGroup;

            var handle = SubmitStandalone(in request, effectiveAmplitude, request.FeedbackKey, groupIndex);
            if (!handle.IsValid)
                return default;

            groups[groupIndex] = new GroupEntry
            {
                Used = true,
                Key = request.FeedbackKey,
                Role = request.Role,
                Slot = handle.Slot,
                SlotGeneration = handle.Generation,
                RetainUntil = realtimeSeconds + policy.GroupRetentionSeconds,
            };
            return handle;
        }

        private CameraShakeHandle SubmitStandalone(
            in CameraShakeRequest request,
            float effectiveAmplitude,
            FeedbackKey groupKey,
            int groupIndex)
        {
            GetLayerRange(request.Layer, out int start, out int end);

            // 1) Admission checks BEFORE mutating any existing slot so rejected requests never cancel live shakes.
            bool shouldRetireUnkeyedFallbacks = false;
            if (request.Layer == CameraShakeLayer.Impact)
            {
                if (!groupKey.IsValid && request.Role == CameraShakeRole.Fallback)
                {
                    for (int i = start; i < end; i++)
                    {
                        if (slots[i].Active && slots[i].Role != CameraShakeRole.Fallback)
                            return default;
                    }
                }
                else if (request.Role != CameraShakeRole.Fallback)
                {
                    shouldRetireUnkeyedFallbacks = true;
                }
            }

            if (request.Spec.Stacking == CameraShakeStackingMode.KeepStrongest)
            {
                float strongestLive = 0f;
                for (int i = start; i < end; i++)
                {
                    if (!slots[i].Active) continue;
                    // Unkeyed fallbacks slated for retirement by an explicit hit do not block it.
                    if (shouldRetireUnkeyedFallbacks && slots[i].Role == CameraShakeRole.Fallback && !slots[i].GroupKey.IsValid)
                        continue;
                    float live = slots[i].EffectiveAmplitude * EvaluateEnvelope(in slots[i]);
                    if (live > strongestLive) strongestLive = live;
                }

                if (strongestLive > 0f && effectiveAmplitude <= strongestLive)
                    return default;
            }

            // Ensure a target slot exists (or can be evicted) before retiring existing shakes.
            bool canAcquireSlot = request.Spec.Stacking == CameraShakeStackingMode.Replace
                || request.Spec.Stacking == CameraShakeStackingMode.KeepStrongest
                || shouldRetireUnkeyedFallbacks
                || HasSlotOrEvictableCandidate(start, end, request.Role);
            if (!canAcquireSlot)
                return default;

            // 2) Admitted: now apply retirements and layer-local stacking cleanup.
            if (shouldRetireUnkeyedFallbacks)
                RetireUnkeyedImpactFallbacks();

            if (request.Spec.Stacking == CameraShakeStackingMode.Replace
                || request.Spec.Stacking == CameraShakeStackingMode.KeepStrongest)
            {
                for (int i = start; i < end; i++)
                {
                    if (slots[i].Active && (request.Role == CameraShakeRole.Owned || slots[i].Role != CameraShakeRole.Owned))
                        DeactivateSlot(i);
                }
            }

            int slotIndex = FindOrEvictSlot(start, end, request.Role);
            if (slotIndex < 0)
                return default;

            uint seed = ResolveSeed(in request);
            float dirX = request.DirectionX;
            float dirY = request.DirectionY;
            if (!request.HasExplicitDirection)
                ResolveSeedDirection(seed, out dirX, out dirY);

            int generation = NextGeneration(slots[slotIndex].Generation);
            slots[slotIndex] = new Slot
            {
                Active = true,
                Fresh = true,
                Generation = generation,
                Spec = request.Spec,
                Layer = request.Layer,
                Role = request.Role,
                DirX = dirX,
                DirY = dirY,
                HasExplicitDirection = request.HasExplicitDirection,
                EffectiveAmplitude = effectiveAmplitude,
                Elapsed = 0f,
                PrimaryPhase = 0f,
                NoisePhase = 0f,
                Seed = seed,
                ExtraContacts = 0,
                GroupKey = groupKey,
                GroupIndex = groupIndex,
                SubmissionOrder = ++nextOrder,
            };

            return MakeHandle(slotIndex, generation);
        }

        private bool HasSlotOrEvictableCandidate(int start, int end, CameraShakeRole incomingRole)
        {
            for (int i = start; i < end; i++)
            {
                if (!slots[i].Active) return true;
                if (slots[i].Role != CameraShakeRole.Owned || incomingRole == CameraShakeRole.Owned)
                    return true;
            }
            return false;
        }

        private int FindOrEvictSlot(int start, int end, CameraShakeRole incomingRole)
        {
            int victim = -1;
            float lowestLive = float.PositiveInfinity;
            ulong oldestOrder = ulong.MaxValue;

            for (int i = start; i < end; i++)
            {
                if (!slots[i].Active)
                    return i;

                // Never evict an active Owned presentation lease for a non-Owned request.
                if (slots[i].Role == CameraShakeRole.Owned && incomingRole != CameraShakeRole.Owned)
                    continue;

                float live = slots[i].EffectiveAmplitude * EvaluateEnvelope(in slots[i]);
                if (live < lowestLive || (live == lowestLive && slots[i].SubmissionOrder < oldestOrder))
                {
                    lowestLive = live;
                    oldestOrder = slots[i].SubmissionOrder;
                    victim = i;
                }
            }

            if (victim >= 0)
                DeactivateSlot(victim);
            return victim;
        }

        private void EvaluateLayer(
            CameraShakeLayer layer,
            out float sumX,
            out float sumY,
            out float sumRoll,
            out bool hasActive,
            out bool hasFreshOnset)
        {
            sumX = 0f;
            sumY = 0f;
            sumRoll = 0f;
            hasActive = false;
            hasFreshOnset = false;

            GetLayerRange(layer, out int start, out int end);
            float maxLive = 0f;
            for (int i = start; i < end; i++)
            {
                if (scratchSlotMag[i] > maxLive)
                    maxLive = scratchSlotMag[i];
            }

            if (!(maxLive > 0f))
                return;

            hasActive = true;
            float domPower = policy.DominancePower;

            for (int i = start; i < end; i++)
            {
                float mag = scratchSlotMag[i];
                if (!(mag > 0f)) continue;

                ref Slot slot = ref slots[i];
                if (layer == CameraShakeLayer.Impact && slot.Elapsed <= policy.PrimaryImpactOnsetSeconds)
                    hasFreshOnset = true;

                float weight = domPower > 0f
                    ? ImpactEnvelopes.DominanceWeight(mag / maxLive, domPower)
                    : 1f;
                float weightedMag = mag * weight;

                // Dual-layer waveform:
                // 1) Primary directional damped cosine (frame-0 peak along hit/action direction).
                // Directionless requests soften directional bias into deterministic isotropic tremor.
                float dirWeight = slot.HasExplicitDirection
                    ? slot.Spec.DirectionalWeight
                    : slot.Spec.DirectionalWeight * 0.45f;
                float primaryWave = (float)Math.Cos(slot.PrimaryPhase * (2.0 * Math.PI));

                // 2) Continuous deterministic micro-tremor (enriched slightly by extra multi-target contacts).
                float extraBoost = slot.ExtraContacts > 0
                    ? Math.Min(slot.ExtraContacts * policy.ExtraContactTremorStep, policy.MaxExtraContactTremorBoost)
                    : 0f;
                float microWeight = (1f - dirWeight) + extraBoost;
                SampleDeterministicNoise(slot.Seed, slot.NoisePhase, out float nx, out float ny, out float nr);

                float sx = slot.DirX * primaryWave * dirWeight + nx * microWeight;
                float sy = slot.DirY * primaryWave * dirWeight + ny * microWeight;
                float sr = 0f;

                switch (slot.Spec.Axes)
                {
                    case CameraShakeAxes.X:
                        sy = 0f;
                        break;
                    case CameraShakeAxes.Y:
                        sx = 0f;
                        break;
                    case CameraShakeAxes.XYRoll:
                        if (slot.Spec.RollDegreesPerUnit > 0f)
                            sr = (slot.DirX * primaryWave * dirWeight + nr * microWeight) * slot.Spec.RollDegreesPerUnit;
                        break;
                }

                sumX += sx * weightedMag;
                sumY += sy * weightedMag;
                sumRoll += sr * weightedMag;
            }
        }

        private float EvaluateEnvelope(in Slot slot)
        {
            float total = slot.Spec.TotalDuration;
            if (!(total > 0f) || slot.Elapsed < 0f || slot.Elapsed >= total)
                return 0f;
            if (slot.Spec.SustainSeconds > 0f && slot.Elapsed <= slot.Spec.SustainSeconds)
                return 1f;

            float decay = slot.Spec.DecaySeconds;
            if (!(decay > 0f))
                return 0f;

            float u = Math.Clamp((slot.Elapsed - slot.Spec.SustainSeconds) / decay, 0f, 1f);
            if (slot.Spec.DecaySampler != null)
            {
                float custom = slot.Spec.DecaySampler(u);
                return float.IsNaN(custom) || float.IsInfinity(custom) ? 0f : Math.Clamp(custom, 0f, 1f);
            }
            if (curveTable != null && slot.Spec.DecayCurveId >= 0)
                return curveTable.Evaluate(slot.Spec.DecayCurveId, u);
            return ImpactEnvelopes.FlashRemaining(u);
        }

        private static float ResolveLayerAmplitude(float rawAmplitude, float maxLayerAmplitude)
        {
            if (!(rawAmplitude > 0f)) return 0f;
            if (!(maxLayerAmplitude > 0f)) return rawAmplitude;
            return ImpactEnvelopes.SoftCompress(rawAmplitude, maxLayerAmplitude);
        }

        private void RetireUnkeyedImpactFallbacks()
        {
            GetLayerRange(CameraShakeLayer.Impact, out int start, out int end);
            for (int i = start; i < end; i++)
            {
                if (slots[i].Active && slots[i].Role == CameraShakeRole.Fallback && !slots[i].GroupKey.IsValid)
                    DeactivateSlot(i);
            }
        }

        private float ResolvePrimaryFrequency(float authoredFrequency, float dt)
        {
            float freq = authoredFrequency > 0f ? Math.Min(authoredFrequency * 0.55f, 18f) : 10f;
            freq = Math.Min(freq, policy.MaxFrequencyHz);
            if (dt > 0f)
            {
                float nyquistCap = 0.42f / dt;
                if (freq > nyquistCap) freq = nyquistCap;
            }
            return Math.Max(0f, freq);
        }

        private static void ResolveSeedDirection(uint seed, out float dx, out float dy)
        {
            double angle = HashUnit(seed ^ 0xA5A5A5A5u) * (2.0 * Math.PI);
            dx = (float)Math.Cos(angle);
            dy = (float)Math.Sin(angle);
        }

        private float ResolveMicroFrequency(float authoredFrequency, float dt)
        {
            float freq = authoredFrequency > 0f ? authoredFrequency : 28f;
            freq = Math.Min(freq, policy.MaxFrequencyHz);
            if (dt > 0f)
            {
                // Nyquist safety clamp so low frame rates (30 FPS) do not alias wildly.
                float nyquistCap = 0.42f / dt;
                if (freq > nyquistCap) freq = nyquistCap;
            }
            return Math.Max(0f, freq);
        }

        private static void SampleDeterministicNoise(uint seed, float phase, out float nx, out float ny, out float nr)
        {
            float p1 = HashUnit(seed ^ 0x9E3779B9u) * 6.2831853f;
            float p2 = HashUnit(seed ^ 0x85EBCA6Bu) * 6.2831853f;
            float p3 = HashUnit(seed ^ 0xC2B2AE35u) * 6.2831853f;
            double w = phase * (2.0 * Math.PI);

            nx = (float)(0.68 * Math.Sin(w + p1) + 0.32 * Math.Cos(w * 1.73 + p2));
            ny = (float)(0.68 * Math.Cos(w * 1.17 + p2) + 0.32 * Math.Sin(w * 2.11 + p3));
            nr = (float)(0.68 * Math.Sin(w * 0.89 + p3) + 0.32 * Math.Cos(w * 1.57 + p1));
        }

        private static float HashUnit(uint x)
        {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return (x & 0x00FFFFFFu) / 16777216f;
        }

        private uint ResolveSeed(in CameraShakeRequest request)
        {
            if (request.Seed != 0u)
                return request.Seed;

            int layerIndex = (int)request.Layer;
            uint seq = ++layerSeedCounters[layerIndex];
            uint h = request.EventId != 0u ? request.EventId : seq;
            if (request.FeedbackKey.IsValid)
            {
                unchecked
                {
                    h ^= (uint)request.FeedbackKey.AttackId * 2654435761u;
                    h ^= (uint)request.FeedbackKey.PulseId * 2246822519u;
                }
            }
            h ^= (uint)(layerIndex + 1) * 3266489917u;
            return h == 0u ? 1u : h;
        }

        private void PruneExpiredGroups()
        {
            for (int i = 0; i < groups.Length; i++)
            {
                if (!groups[i].Used) continue;
                if (realtimeSeconds >= groups[i].RetainUntil && !IsSlotLive(groups[i].Slot, groups[i].SlotGeneration))
                    groups[i] = default;
            }
        }

        private void DeactivateSlot(int index)
        {
            ref Slot slot = ref slots[index];
            slot.Active = false;
            slot.Fresh = false;
            slot.Generation = NextGeneration(slot.Generation);
            slot.Spec = default;
            slot.EffectiveAmplitude = 0f;
            slot.Elapsed = 0f;
            slot.ExtraContacts = 0;
            slot.GroupIndex = -1;
            slot.GroupKey = default;
        }

        private bool IsHandleMatch(CameraShakeHandle handle, out int slotIndex)
        {
            slotIndex = handle.Slot;
            if (!handle.IsValid || handle.MixerId != mixerId || handle.Epoch != epoch)
                return false;
            if (slotIndex < 0 || slotIndex >= slots.Length)
                return false;
            ref Slot slot = ref slots[slotIndex];
            return slot.Active && slot.Generation == handle.Generation;
        }

        private bool IsSlotLive(int slotIndex, int expectedGeneration) =>
            slotIndex >= 0 && slotIndex < slots.Length
            && slots[slotIndex].Active && slots[slotIndex].Generation == expectedGeneration;

        private CameraShakeHandle MakeHandle(int slotIndex, int generation) =>
            new(mixerId, epoch, slotIndex, generation);

        private void GetLayerRange(CameraShakeLayer layer, out int start, out int end)
        {
            switch (layer)
            {
                case CameraShakeLayer.Impact:
                    start = 0;
                    end = policy.ImpactCapacity;
                    break;
                case CameraShakeLayer.Action:
                    start = policy.ImpactCapacity;
                    end = policy.ImpactCapacity + policy.ActionCapacity;
                    break;
                default:
                    start = policy.ImpactCapacity + policy.ActionCapacity;
                    end = slots.Length;
                    break;
            }
        }

        private static int NextGeneration(int current)
        {
            int next = unchecked(current + 1);
            return next <= 0 ? 1 : next;
        }
    }
}
