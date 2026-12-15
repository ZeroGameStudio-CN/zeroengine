using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat.MultiPart
{
    /// <summary>
    /// Pure C#, clock-driven multi-part combat choreography engine.
    /// Executes flat step sequences (including parallel step batches, staggered thrusts,
    /// timed beams, and beam barrages) while emitting decoupled CombatCues and host commands.
    /// </summary>
    public sealed class ChoreographyRunner
    {
        private struct ActiveAim
        {
            public string PartSlotId;
            public float AngleOffsetDegrees;
        }

        private struct ActiveThrust
        {
            public int Handle;
            public bool Blocking;
        }

        private struct ActiveBeam
        {
            public int Handle;
            public long InstanceId;
            public string PartSlotId;
            public string PresentationKey;
            public double StopTime;
            public bool HasAutoStop;
        }

        private sealed class ActiveBarrage
        {
            public readonly List<string> Slots = new(8);
            public double StartTime;
            public int TotalShots;
            public float ShotInterval;
            public float AnticipationDuration;
            public float BeamDuration;
            public float TotalDuration;
            public bool AimUpcoming;
            public float AimOffsetDegrees;
            public string BeamProfileKey;
            public string AttackGroupTag;
            public bool FollowPartRotation;
            public bool PlayAnticipationAudio;
            public int NextShotIndex;
        }

        private ChoreographyDefinition definition;
        private ChoreographyVariantSpec activeVariant;
        private PartRosterRuntime roster;
        private IChoreographyHost host;
        private IMultiPartRandom rng;

        private int encounterGeneration;
        private int nextStepIndex;
        private double batchWaitUntil;
        private double lastKnownTime;
        private bool hasBatchTimer;
        private long nextInstanceId;
        private int lastRotationDir = 1;
        private bool completeAfterWait;

        private readonly List<ActiveAim> activeAims = new(8);
        private readonly List<ActiveThrust> activeThrusts = new(8);
        private readonly List<ActiveBeam> activeBeams = new(16);
        private readonly List<string> scratchTargets = new(8);
        private readonly List<string> scratchAnchors = new(8);
        private readonly List<(string PartSlotId, string AnchorId)> scratchAssignments = new(8);
        private ActiveBarrage activeBarrage;

        public bool IsRunning { get; private set; }
        public bool IsCompleted { get; private set; }
        public string SelectedPartSlotId { get; private set; } = string.Empty;
        public string ActiveVariantId => activeVariant?.VariantId ?? string.Empty;
        public int LastRotationDirection => lastRotationDir == 0 ? 1 : lastRotationDir;

        public void Start(
            ChoreographyDefinition choreography,
            PartRosterRuntime partRoster,
            IChoreographyHost choreographyHost,
            IMultiPartRandom random,
            int generation,
            double now)
        {
            Cancel();

            definition = choreography ?? throw new ArgumentNullException(nameof(choreography));
            roster = partRoster ?? throw new ArgumentNullException(nameof(partRoster));
            host = choreographyHost ?? throw new ArgumentNullException(nameof(choreographyHost));
            rng = random ?? new SystemMultiPartRandom();
            encounterGeneration = generation;
            SelectedPartSlotId = string.Empty;
            nextStepIndex = 0;
            batchWaitUntil = now;
            lastKnownTime = now;
            hasBatchTimer = false;
            completeAfterWait = false;
            IsCompleted = false;
            IsRunning = true;

            activeVariant = SelectVariant(definition.Variants, rng);
            if (activeVariant == null || activeVariant.Steps.Count == 0)
            {
                FinishExecution(now);
                return;
            }

            // Immediately advance step 0 if there is no pre-wait.
            AdvanceBatches(now);
        }

        public void Tick(double now)
        {
            lastKnownTime = now;
            if (!IsRunning || IsCompleted) return;

            UpdateContinuousAims();
            PollThrusts();
            PollAutoStoppingBeams(now);

            if (activeBarrage != null)
            {
                if (!TickBarrage(now))
                    return;
            }

            if (HasBlockingThrusts())
                return;

            if (hasBatchTimer && now < batchWaitUntil)
                return;

            hasBatchTimer = false;
            if (completeAfterWait)
            {
                FinishExecution(now);
                return;
            }

            AdvanceBatches(now);
        }

        public void Cancel()
        {
            if (!IsRunning && activeThrusts.Count == 0 && activeBeams.Count == 0 && activeAims.Count == 0 && activeBarrage == null)
                return;

            IsRunning = false;
            completeAfterWait = false;
            hasBatchTimer = false;
            activeBarrage = null;
            activeAims.Clear();

            if (host != null)
            {
                for (int i = activeThrusts.Count - 1; i >= 0; i--)
                    host.FinishThrust(activeThrusts[i].Handle);

                for (int i = activeBeams.Count - 1; i >= 0; i--)
                {
                    var beam = activeBeams[i];
                    host.StopBeam(beam.Handle);
                    EmitBeamEndCue(beam, lastKnownTime);
                }

                host.StopAllActivePresentation();
            }

            activeThrusts.Clear();
            activeBeams.Clear();
        }

        private void AdvanceBatches(double now)
        {
            while (IsRunning && !IsCompleted)
            {
                if (activeVariant == null || nextStepIndex >= activeVariant.Steps.Count)
                {
                    FinishExecution(now);
                    return;
                }

                double maxWait = 0d;
                bool batchWaits = false;
                bool earlyCompleted = false;

                int batchStart = nextStepIndex;
                int index = batchStart;
                while (index < activeVariant.Steps.Count)
                {
                    var step = activeVariant.Steps[index];
                    if (index > batchStart && !step.ParallelWithPrevious)
                        break;

                    index++;
                    if (step == null) continue;

                    ExecuteStep(step, now, ref maxWait, ref batchWaits, ref earlyCompleted);
                    if (!IsRunning || IsCompleted) return;
                    if (earlyCompleted) break;
                }

                nextStepIndex = index;

                if (earlyCompleted)
                {
                    if (batchWaits && maxWait > 0d)
                    {
                        batchWaitUntil = now + maxWait;
                        hasBatchTimer = true;
                        completeAfterWait = true;
                        return;
                    }
                    FinishExecution(now);
                    return;
                }

                if (activeBarrage != null)
                {
                    if (!TickBarrage(now))
                        return;
                }

                if (HasBlockingThrusts())
                    return;

                if (batchWaits && maxWait > 0d)
                {
                    batchWaitUntil = now + maxWait;
                    hasBatchTimer = true;
                    return;
                }
            }
        }

        private void ExecuteStep(
            ChoreographyStepSpec step,
            double now,
            ref double maxWait,
            ref bool batchWaits,
            ref bool earlyCompleted)
        {
            switch (step.StepKind)
            {
                case ChoreographyStepKind.Wait:
                {
                    float dur = ResolveDuration(step, 0f);
                    if (dur > maxWait) maxWait = dur;
                    batchWaits = true;
                    break;
                }

                case ChoreographyStepKind.ResetEncounter:
                {
                    roster.BeginEncounter(encounterGeneration);
                    host.ResetEncounter(step.ActionBoolParam);
                    roster.GetAllSlots(scratchTargets);
                    for (int i = 0; i < scratchTargets.Count; i++)
                    {
                        if (roster.TryGetSpec(scratchTargets[i], out var spec) && !string.IsNullOrEmpty(spec.InitialAnchorId))
                            host.ResetPartToAnchor(spec.SlotId, spec.InitialAnchorId);
                    }
                    break;
                }

                case ChoreographyStepKind.SelectPart:
                {
                    string explicitSlot = step.TargetSlots != null && step.TargetSlots.Count > 0 ? step.TargetSlots[0] : string.Empty;
                    if (roster.TrySelectPart(step.TargetGroupId, step.SelectionMode, explicitSlot, rng, out string chosen))
                    {
                        SelectedPartSlotId = chosen;
                    }
                    else
                    {
                        SelectedPartSlotId = string.Empty;
                        if (step.CompleteIfSelectionFails)
                        {
                            if (step.FallbackWaitDuration > maxWait) maxWait = step.FallbackWaitDuration;
                            if (step.FallbackWaitDuration > 0f) batchWaits = true;
                            earlyCompleted = true;
                        }
                    }
                    break;
                }

                case ChoreographyStepKind.MoveParts:
                {
                    ResolveTargetParts(step, scratchTargets);
                    if (scratchTargets.Count == 0) break;

                    float baseDuration = ResolveDuration(step, host.DefaultMoveDuration);
                    float maxMoved = 0f;

                    if (step.AnchorMode == PartAnchorMode.ShuffleAcrossAnchors)
                    {
                        roster.AssignShuffledAnchors(scratchTargets, step.AnchorIds, rng, scratchAssignments);
                        for (int i = 0; i < scratchAssignments.Count; i++)
                        {
                            var pair = scratchAssignments[i];
                            if (!PassesPartHealthFilter(step, pair.PartSlotId)) continue;
                            float actual = host.StartMovePart(pair.PartSlotId, pair.AnchorId, baseDuration, step.ResetRotation);
                            if (actual > maxMoved) maxMoved = actual;
                        }
                    }
                    else
                    {
                        for (int i = 0; i < scratchTargets.Count; i++)
                        {
                            string slotId = scratchTargets[i];
                            if (!PassesPartHealthFilter(step, slotId)) continue;
                            string anchor = ResolveSingleAnchor(step, slotId);
                            if (string.IsNullOrEmpty(anchor)) continue;
                            float actual = host.StartMovePart(slotId, anchor, baseDuration, step.ResetRotation);
                            if (actual > maxMoved) maxMoved = actual;
                        }
                    }

                    if (step.WaitForCompletion && maxMoved > 0f)
                    {
                        if (maxMoved > maxWait) maxWait = maxMoved;
                        batchWaits = true;
                    }
                    break;
                }

                case ChoreographyStepKind.RotateParts:
                {
                    ResolveTargetParts(step, scratchTargets);
                    if (scratchTargets.Count == 0) break;

                    float duration = ResolveDuration(step, 0f);
                    for (int i = 0; i < scratchTargets.Count; i++)
                    {
                        string slotId = scratchTargets[i];
                        if (!PassesPartHealthFilter(step, slotId)) continue;

                        float signedAngle = ResolveRotateAngle(step, slotId);
                        host.StartRotatePart(slotId, signedAngle, duration);
                    }

                    if (step.WaitForCompletion && duration > 0f)
                    {
                        if (duration > maxWait) maxWait = duration;
                        batchWaits = true;
                    }
                    break;
                }

                case ChoreographyStepKind.SetAimTracking:
                {
                    ResolveTargetParts(step, scratchTargets);
                    for (int i = 0; i < scratchTargets.Count; i++)
                        SetAimSlot(scratchTargets[i], step.EnableFlag, step.AimAngleOffsetDegrees);
                    break;
                }

                case ChoreographyStepKind.ThrustParts:
                {
                    ResolveTargetParts(step, scratchTargets);
                    float duration = ResolveDuration(step, host.DefaultThrustDuration);
                    for (int i = 0; i < scratchTargets.Count; i++)
                    {
                        string slotId = scratchTargets[i];
                        if (!PassesPartHealthFilter(step, slotId)) continue;
                        string anchor = step.AnchorMode == PartAnchorMode.CombatTarget
                            ? string.Empty
                            : ResolveSingleAnchor(step, slotId);

                        int handle = host.StartThrustPart(slotId, anchor, duration);
                        if (handle >= 0)
                        {
                            activeThrusts.Add(new ActiveThrust
                            {
                                Handle = handle,
                                Blocking = step.WaitForCompletion
                            });
                            EmitCueInternal("Part.Thrust", slotId, CombatCuePhase.Active, now, duration, step.PresentationKey, followPart: true);
                        }
                    }
                    break;
                }

                case ChoreographyStepKind.FireBeams:
                {
                    ResolveTargetParts(step, scratchTargets);
                    float totalDur = step.BeamDuration > 0f ? step.BeamDuration : ResolveDuration(step, 0f);
                    for (int i = 0; i < scratchTargets.Count; i++)
                    {
                        string slotId = scratchTargets[i];
                        if (!PassesPartHealthFilter(step, slotId)) continue;
                        StartBeamForSlot(
                            slotId,
                            step.BeamProfileKey,
                            step.AnticipationDuration,
                            totalDur,
                            step.FollowPartRotation,
                            step.BeamAttackGroupTag,
                            step.PlayAnticipationAudio && i == 0,
                            now,
                            autoStop: totalDur > 0f);
                    }

                    if (step.WaitForCompletion && totalDur > 0f)
                    {
                        if (totalDur > maxWait) maxWait = totalDur;
                        batchWaits = true;
                    }
                    break;
                }

                case ChoreographyStepKind.StopBeams:
                {
                    StopAllActiveBeams(now);
                    break;
                }

                case ChoreographyStepKind.StaggeredBeamBarrage:
                {
                    ResolveTargetParts(step, scratchTargets);
                    if (scratchTargets.Count == 0) break;
                    activeBarrage = new ActiveBarrage
                    {
                        StartTime = now,
                        TotalShots = Math.Max(1, step.BarrageShotCount),
                        ShotInterval = Math.Max(0.01f, step.BarrageShotInterval),
                        AnticipationDuration = Math.Max(0f, step.AnticipationDuration),
                        BeamDuration = Math.Max(0.05f, step.BeamDuration),
                        TotalDuration = Math.Max(0.05f, step.BarrageTotalDuration),
                        AimUpcoming = step.BarrageAimUpcoming,
                        AimOffsetDegrees = step.AimAngleOffsetDegrees,
                        BeamProfileKey = step.BeamProfileKey ?? string.Empty,
                        AttackGroupTag = step.BeamAttackGroupTag ?? string.Empty,
                        FollowPartRotation = step.FollowPartRotation,
                        PlayAnticipationAudio = step.PlayAnticipationAudio,
                        NextShotIndex = 0
                    };
                    activeBarrage.Slots.AddRange(scratchTargets);
                    break;
                }

                case ChoreographyStepKind.EmitAction:
                {
                    ResolveTargetParts(step, scratchTargets);
                    ResolveActionAnchors(step, scratchAnchors);
                    var request = new ChoreographyActionRequest(
                        step.ActionKey,
                        step.ActionStringParam,
                        step.ActionStringList,
                        step.ActionFloatParam,
                        step.ActionBoolParam,
                        scratchTargets,
                        scratchAnchors);
                    host.ExecuteAction(in request);
                    break;
                }

                case ChoreographyStepKind.EmitCue:
                {
                    ResolveTargetParts(step, scratchTargets);
                    float cueDuration = ResolveDuration(step, 0f);
                    if (scratchTargets.Count == 0)
                    {
                        EmitCueInternal(step.CueId, string.Empty, step.CuePhase, now, cueDuration, step.PresentationKey, step.FollowPartRotation, step.ActionFloatParam);
                    }
                    else
                    {
                        for (int i = 0; i < scratchTargets.Count; i++)
                            EmitCueInternal(step.CueId, scratchTargets[i], step.CuePhase, now, cueDuration, step.PresentationKey, step.FollowPartRotation, step.ActionFloatParam);
                    }
                    break;
                }

                case ChoreographyStepKind.BranchCompleteIf:
                {
                    if (roster.EvaluateCondition(step.GuardCondition, host.OwnerHealth, host.OwnerMaxHealth, SelectedPartSlotId))
                    {
                        if (step.FallbackWaitDuration > maxWait) maxWait = step.FallbackWaitDuration;
                        if (step.FallbackWaitDuration > 0f) batchWaits = true;
                        earlyCompleted = true;
                    }
                    break;
                }
            }
        }

        private bool TickBarrage(double now)
        {
            var barrage = activeBarrage;
            if (barrage == null) return true;

            double elapsed = Math.Max(0d, now - barrage.StartTime);

            while (barrage.NextShotIndex < barrage.TotalShots && elapsed >= barrage.NextShotIndex * barrage.ShotInterval)
            {
                string slotId = barrage.Slots[barrage.NextShotIndex % barrage.Slots.Count];
                StartBeamForSlot(
                    slotId,
                    barrage.BeamProfileKey,
                    barrage.AnticipationDuration,
                    barrage.BeamDuration,
                    barrage.FollowPartRotation,
                    string.IsNullOrEmpty(barrage.AttackGroupTag) ? $"barrage_{barrage.NextShotIndex}" : $"{barrage.AttackGroupTag}_{barrage.NextShotIndex}",
                    barrage.PlayAnticipationAudio,
                    now,
                    autoStop: true);
                barrage.NextShotIndex++;
            }

            if (elapsed >= barrage.TotalDuration)
            {
                StopAllActiveBeams(now);
                activeBarrage = null;
                return true;
            }

            if (barrage.AimUpcoming && barrage.Slots.Count > 1)
            {
                int slot = (int)Math.Floor(elapsed / barrage.ShotInterval);
                if (slot <= 0)
                {
                    for (int i = 1; i < barrage.Slots.Count; i++)
                        host.UpdatePartAim(barrage.Slots[i], barrage.AimOffsetDegrees);
                }
                else if (slot >= barrage.TotalShots)
                {
                    for (int i = 0; i < barrage.Slots.Count - 1; i++)
                        host.UpdatePartAim(barrage.Slots[i], barrage.AimOffsetDegrees);
                }
                else
                {
                    host.UpdatePartAim(barrage.Slots[(slot + 1) % barrage.Slots.Count], barrage.AimOffsetDegrees);
                }
            }

            return false;
        }

        private void StartBeamForSlot(
            string slotId,
            string beamProfileKey,
            float anticipationDuration,
            float totalDuration,
            bool followPartRotation,
            string attackGroupTag,
            bool playAnticipationAudio,
            double now,
            bool autoStop)
        {
            long instanceId = ++nextInstanceId;
            var req = new BeamFireRequest(
                instanceId,
                encounterGeneration,
                slotId,
                beamProfileKey,
                anticipationDuration,
                totalDuration,
                followPartRotation,
                attackGroupTag,
                playAnticipationAudio);

            int handle = host.StartBeam(in req);
            EmitCueInternal("Beam.Anticipate", slotId, CombatCuePhase.Anticipate, now, anticipationDuration, beamProfileKey, followPartRotation);

            if (handle >= 0)
            {
                activeBeams.Add(new ActiveBeam
                {
                    Handle = handle,
                    InstanceId = instanceId,
                    PartSlotId = slotId,
                    PresentationKey = beamProfileKey ?? string.Empty,
                    StopTime = now + totalDuration,
                    HasAutoStop = autoStop && totalDuration > 0f
                });
            }
        }

        private void PollAutoStoppingBeams(double now)
        {
            for (int i = activeBeams.Count - 1; i >= 0; i--)
            {
                var beam = activeBeams[i];
                if (!beam.HasAutoStop || now < beam.StopTime) continue;
                host.StopBeam(beam.Handle);
                EmitBeamEndCue(beam, now);
                activeBeams.RemoveAt(i);
            }
        }

        private void StopAllActiveBeams(double now)
        {
            for (int i = activeBeams.Count - 1; i >= 0; i--)
            {
                var beam = activeBeams[i];
                host.StopBeam(beam.Handle);
                EmitBeamEndCue(beam, now);
            }
            activeBeams.Clear();
        }

        private void EmitBeamEndCue(ActiveBeam beam, double now)
        {
            host.EmitCue(new CombatCue(
                beam.InstanceId,
                encounterGeneration,
                "Beam.End",
                beam.PartSlotId,
                CombatCuePhase.End,
                now,
                0f,
                beam.PresentationKey));
        }

        private void EmitCueInternal(
            string cueId,
            string partSlotId,
            CombatCuePhase phase,
            double now,
            float duration,
            string presentationKey,
            bool followPart,
            float floatParam = 0f)
        {
            long instanceId = ++nextInstanceId;
            host.EmitCue(new CombatCue(
                instanceId,
                encounterGeneration,
                cueId,
                partSlotId,
                phase,
                now,
                duration,
                presentationKey,
                followPart,
                floatParam));
        }

        private void UpdateContinuousAims()
        {
            for (int i = 0; i < activeAims.Count; i++)
                host.UpdatePartAim(activeAims[i].PartSlotId, activeAims[i].AngleOffsetDegrees);
        }

        private void SetAimSlot(string slotId, bool enable, float angleOffset)
        {
            if (string.IsNullOrEmpty(slotId)) return;
            for (int i = activeAims.Count - 1; i >= 0; i--)
            {
                if (string.Equals(activeAims[i].PartSlotId, slotId, StringComparison.Ordinal))
                {
                    if (!enable)
                    {
                        activeAims.RemoveAt(i);
                        return;
                    }
                    activeAims[i] = new ActiveAim { PartSlotId = slotId, AngleOffsetDegrees = angleOffset };
                    return;
                }
            }

            if (enable)
                activeAims.Add(new ActiveAim { PartSlotId = slotId, AngleOffsetDegrees = angleOffset });
        }

        private void PollThrusts()
        {
            for (int i = activeThrusts.Count - 1; i >= 0; i--)
            {
                if (!host.IsThrustCompleted(activeThrusts[i].Handle)) continue;
                host.FinishThrust(activeThrusts[i].Handle);
                activeThrusts.RemoveAt(i);
            }
        }

        private bool HasBlockingThrusts()
        {
            for (int i = 0; i < activeThrusts.Count; i++)
            {
                if (activeThrusts[i].Blocking) return true;
            }
            return false;
        }

        private void FinishExecution(double now)
        {
            StopAllActiveBeams(now);
            for (int i = activeThrusts.Count - 1; i >= 0; i--)
                host.FinishThrust(activeThrusts[i].Handle);
            activeThrusts.Clear();
            activeAims.Clear();
            activeBarrage = null;
            IsRunning = false;
            IsCompleted = definition == null || definition.CompleteWhenFinished;
        }

        private void ResolveTargetParts(ChoreographyStepSpec step, List<string> output)
        {
            output.Clear();
            switch (step.TargetMode)
            {
                case PartTargetMode.ExplicitSlots:
                    if (step.TargetSlots == null) break;
                    for (int i = 0; i < step.TargetSlots.Count; i++)
                    {
                        if (!string.IsNullOrEmpty(step.TargetSlots[i]))
                            output.Add(step.TargetSlots[i]);
                    }
                    break;
                case PartTargetMode.Group:
                    roster.GetGroupSlots(step.TargetGroupId, output, aliveOnly: step.OnlyIfPartAlive);
                    break;
                case PartTargetMode.SelectedPart:
                    if (!string.IsNullOrEmpty(SelectedPartSlotId))
                        output.Add(SelectedPartSlotId);
                    break;
                case PartTargetMode.AllParts:
                    roster.GetAllSlots(output);
                    break;
            }
        }

        private bool PassesPartHealthFilter(ChoreographyStepSpec step, string slotId)
        {
            if (step.OnlyIfPartAlive && !roster.IsPartAlive(slotId))
                return false;
            if (step.MinPartHealthExclusive > 0f && roster.GetPartHealth(slotId) <= step.MinPartHealthExclusive)
                return false;
            return true;
        }

        private string ResolveSingleAnchor(ChoreographyStepSpec step, string partSlotId)
        {
            switch (step.AnchorMode)
            {
                case PartAnchorMode.ExplicitAnchor:
                    return step.AnchorId ?? string.Empty;
                case PartAnchorMode.PartRoleAnchor:
                    return roster.ResolveRoleAnchor(partSlotId, step.AnchorRoleKey);
                case PartAnchorMode.SelectedPartRoleAnchor:
                    return roster.ResolveRoleAnchor(SelectedPartSlotId, step.AnchorRoleKey);
                case PartAnchorMode.RandomFromAnchors:
                    if (step.AnchorIds == null || step.AnchorIds.Count == 0) return string.Empty;
                    return step.AnchorIds[rng.NextInt(0, step.AnchorIds.Count)] ?? string.Empty;
                case PartAnchorMode.PerPartHome:
                    return roster.ResolveRoleAnchor(partSlotId, "home");
                case PartAnchorMode.PerPartInitial:
                    return roster.ResolveRoleAnchor(partSlotId, "initial");
                default:
                    return string.Empty;
            }
        }

        private void ResolveActionAnchors(ChoreographyStepSpec step, List<string> output)
        {
            output.Clear();
            switch (step.AnchorMode)
            {
                case PartAnchorMode.ExplicitAnchor:
                    if (!string.IsNullOrEmpty(step.AnchorId))
                        output.Add(step.AnchorId);
                    else if (step.AnchorIds != null)
                    {
                        for (int i = 0; i < step.AnchorIds.Count; i++)
                            if (!string.IsNullOrEmpty(step.AnchorIds[i]))
                                output.Add(step.AnchorIds[i]);
                    }
                    break;
                case PartAnchorMode.SelectedPartRoleAnchor:
                {
                    string resolved = roster.ResolveRoleAnchor(SelectedPartSlotId, step.AnchorRoleKey);
                    if (!string.IsNullOrEmpty(resolved)) output.Add(resolved);
                    break;
                }
                case PartAnchorMode.PartRoleAnchor:
                    for (int i = 0; i < scratchTargets.Count; i++)
                    {
                        string resolved = roster.ResolveRoleAnchor(scratchTargets[i], step.AnchorRoleKey);
                        if (!string.IsNullOrEmpty(resolved)) output.Add(resolved);
                    }
                    break;
                default:
                    if (step.AnchorIds != null)
                    {
                        for (int i = 0; i < step.AnchorIds.Count; i++)
                            if (!string.IsNullOrEmpty(step.AnchorIds[i]))
                                output.Add(step.AnchorIds[i]);
                    }
                    break;
            }
        }

        private float ResolveDuration(ChoreographyStepSpec step, float defaultDuration)
        {
            float baseDur = step.Duration;
            if (step.UseDefaultMoveDuration)
                baseDur = host.DefaultMoveDuration;
            else if (step.UseDefaultThrustDuration)
                baseDur = host.DefaultThrustDuration;
            else if (baseDur <= 0f && defaultDuration > 0f && step.StepKind != ChoreographyStepKind.Wait && step.StepKind != ChoreographyStepKind.EmitCue)
                baseDur = defaultDuration;

            if (step.DurationMax > baseDur)
                return rng.NextFloat(baseDur, step.DurationMax);

            if (step.RandomizeDurationHalfToOneAndHalf && baseDur > 0f)
                return rng.NextFloat(baseDur * 0.5f, baseDur * 1.5f);

            return Math.Max(0f, baseDur);
        }

        private float ResolveRotateAngle(ChoreographyStepSpec step, string slotId)
        {
            switch (step.RotateDirectionMode)
            {
                case PartRotateDirectionMode.RandomSignAndScale:
                {
                    lastRotationDir = rng.NextInt(0, 2) == 0 ? 1 : -1;
                    float scaled = rng.NextFloat(step.AngleDegrees / 1.5f, step.AngleDegrees * 1.5f);
                    return lastRotationDir * scaled;
                }
                case PartRotateDirectionMode.UseLastRotationDir:
                    return LastRotationDirection * step.AngleDegrees;
                case PartRotateDirectionMode.MultiplyBySelectedPartSign:
                    return roster.GetPartDirectionSign(SelectedPartSlotId) * step.AngleDegrees;
                default:
                {
                    int dir = step.ExplicitDirectionSign == 0 ? 1 : (step.ExplicitDirectionSign > 0 ? 1 : -1);
                    return dir * step.AngleDegrees;
                }
            }
        }

        private static ChoreographyVariantSpec SelectVariant(IReadOnlyList<ChoreographyVariantSpec> variants, IMultiPartRandom random)
        {
            if (variants == null || variants.Count == 0) return null;
            if (variants.Count == 1) return variants[0];

            float totalWeight = 0f;
            for (int i = 0; i < variants.Count; i++)
            {
                if (variants[i] != null && variants[i].Weight > 0f)
                    totalWeight += variants[i].Weight;
            }

            if (totalWeight <= 0f) return variants[0];

            float roll = random.NextFloat(0f, totalWeight);
            float accum = 0f;
            for (int i = 0; i < variants.Count; i++)
            {
                var v = variants[i];
                if (v == null || v.Weight <= 0f) continue;
                accum += v.Weight;
                if (roll <= accum) return v;
            }
            return variants[variants.Count - 1];
        }
    }
}
