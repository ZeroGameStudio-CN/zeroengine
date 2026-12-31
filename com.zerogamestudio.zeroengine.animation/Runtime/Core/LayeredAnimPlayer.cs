using System;

namespace ZeroEngine.Animation.Core
{
    public struct AnimSpeedLease : IDisposable
    {
        private LayeredAnimPlayer _owner; private uint _ownerGen, _token; private int _slot;
        internal AnimSpeedLease(LayeredAnimPlayer o, uint g, int s, uint t) { _owner = o; _ownerGen = g; _slot = s; _token = t; }
        public bool IsActive => _owner != null && _owner.IsSpeedLeaseActive(_ownerGen, _slot, _token);
        public void Dispose() { _owner?.ReleaseSpeedLease(_ownerGen, _slot, _token); _owner = null; _token = 0u; }
    }

    public struct AnimExternalOverrideLease : IDisposable
    {
        private LayeredAnimPlayer _owner; private uint _ownerGen, _token;
        internal AnimExternalOverrideLease(LayeredAnimPlayer o, uint g, uint t) { _owner = o; _ownerGen = g; _token = t; }
        public bool IsActive => _owner != null && _owner.IsExternalOverrideActive(_ownerGen, _token);
        public AnimSampleResult Sample(AnimStableId clipId, AnimDirection8 dir, double t) => Sample(clipId, dir, t, false, Span<AnimMarkerHit>.Empty, out _);
        public AnimSampleResult Sample(AnimStableId clipId, AnimDirection8 dir, double localSeconds, bool emitMarkers, Span<AnimMarkerHit> buf, out int count)
        {
            if (_owner != null) return _owner.ApplyExternalOverride(_ownerGen, _token, clipId, dir, localSeconds, emitMarkers, buf, out count);
            count = 0; return AnimSampleResult.Missing(AnimSampleStatus.EmptyLibrary, AnimLayerKind.ExternalOverride, clipId, dir);
        }
        public void Dispose() { _owner?.ReleaseExternalOverride(_ownerGen, _token); _owner = null; _token = 0u; }
    }

    /// <summary>确定性零 GC 三层逐帧动画内核（ExternalOverride > Action > Base），因果事件保序、零堆分配。</summary>
    public sealed class LayeredAnimPlayer
    {
        public const double DefaultMaxStepSeconds = 0.25d;
        private enum SlotPhase : byte { Enter = 0, Main = 1, Exit = 2 }

        private struct ClipSlot
        {
            public bool Active, JustEntered;
            public AnimStableId MainClipId, ActiveClipId;
            public SlotPhase Phase;
            public double Clock, Speed;
            public int Priority;
            public AnimActionHandle Handle;
            public void Clear() { this = default; Phase = SlotPhase.Main; Speed = 1d; }
        }

        private struct SpeedSlot { public uint Token; public double Mult; }
        private struct ChannelSlot { public AnimStableId Id; public float Val; }

        private SpeedSlot[] _speedLeases = new SpeedSlot[16];
        private ChannelSlot[] _channels = new ChannelSlot[32];
        private readonly AnimActionEndedNotice[] _endedScratch = new AnimActionEndedNotice[8];

        private AnimLibraryBlob _lib;
        private uint _poolGen = 1u, _handleGen, _leaseGen, _overrideToken;
        private Func<bool> _overrideAlive;
        private AnimSampleResult _overrideSample, _currentSample;
        private bool _overrideHasPrev, _hasQueuedCancel;
        private double _overridePrevTime, _maxStep = DefaultMaxStepSeconds, _qSpeed;
        private AnimStableId _overrideLastClipId, _qClipId, _qWindowId;
        private AnimDirection8 _overrideLastDir = AnimDirection8.South;
        private AnimDirection8 _dir = AnimDirection8.South;
        private ClipSlot _base, _action;
        private int _qPriority, _channelCount, _missingCount, _endedInUse;
        private AnimActionHandle _qHandle;
        private float _chBlink, _chBow, _chOpacity = 1f, _chFlash;

        public event Action<AnimActionHandle, AnimEndReason> ActionEnded;

        public AnimLibraryBlob Library => _lib;
        public AnimDirection8 Direction => _dir;
        public AnimSampleResult CurrentSample { get { EnsureOverrideAlive(); return _currentSample; } }
        public bool HasActiveAction => _action.Active;
        public AnimActionHandle ActiveActionHandle => _action.Active ? _action.Handle : AnimActionHandle.Invalid;
        public bool CanPlayAction(AnimStableId clipId) => HasPlayableActionTracks(clipId, _dir);
        public bool HasExternalOverride { get { EnsureOverrideAlive(); return _overrideToken != 0u; } }
        public int MissingLookupCount => _missingCount;
        public double MaxStepSeconds { get => _maxStep; set => _maxStep = IsFinite(value) && value > 0d ? value : DefaultMaxStepSeconds; }

        public LayeredAnimPlayer(AnimLibraryBlob library = null)
        {
            _lib = library; _base.Speed = _action.Speed = 1d;
            _currentSample = AnimSampleResult.Missing(library == null ? AnimSampleStatus.EmptyLibrary : AnimSampleStatus.MissingClip, AnimLayerKind.Base, AnimStableId.None, _dir);
        }

        public void SetLibrary(AnimLibraryBlob library, bool resetState = true)
        {
            _lib = library;
            if (resetState)
            {
                ResetForPool();
                return;
            }
            EnsureOverrideAlive();
            if (_overrideToken != 0u)
            {
                _overrideSample = _overrideHasPrev
                    ? SampleClip(_overrideLastClipId, _overrideLastDir, _overridePrevTime, AnimLayerKind.ExternalOverride, false)
                    : AnimSampleResult.Missing(library == null ? AnimSampleStatus.EmptyLibrary : AnimSampleStatus.MissingClip, AnimLayerKind.ExternalOverride, AnimStableId.None, _dir);
            }
            RefreshSample();
        }

        public void SetDirection(AnimDirection8 direction)
        {
            if (_dir == direction || (uint)direction > (uint)AnimDirection8.NorthWest) return;
            AnimDirection8 prevDir = _dir;
            _dir = direction;
            ScaleSlotClockForDirectionChange(ref _base, prevDir, direction);
            if (!HasExternalOverride) RefreshSample();
        }

        public void SetBaseClip(AnimStableId clipId)
        {
            if (!clipId.IsValid || (_base.Active && _base.MainClipId == clipId)) return;
            double carry = _base.Active && _lib != null && _lib.TryGetClipIndex(clipId, out int nIdx)
                && _lib.Clips[nIdx].PhaseCarry == AnimPhaseCarryMode.CarryNormalizedPhase && TryGetClipDuration(_base.ActiveClipId, out double cDur)
                ? AnimMath.WrapTime(_base.Clock, cDur) / cDur : 0d;

            _base.Active = true; _base.MainClipId = clipId; _base.Speed = 1d; _base.JustEntered = true;
            if (TryGetEnterClip(clipId, out AnimStableId enterId)) { _base.Phase = SlotPhase.Enter; _base.ActiveClipId = enterId; _base.Clock = 0d; }
            else { _base.Phase = SlotPhase.Main; _base.ActiveClipId = clipId; _base.Clock = carry > 0d && TryGetClipDuration(clipId, out double nDur) ? carry * nDur : 0d; }
            if (!HasExternalOverride && !_action.Active) RefreshSample();
        }

        public AnimActionHandle PlayAction(AnimStableId clipId, int priority = 0, double speed = 1d, bool allowSamePriorityRestart = true)
        {
            if (!HasPlayableActionTracks(clipId, _dir)) return AnimActionHandle.Invalid;
            EnsureOverrideAlive();
            if (_action.Active && (priority < _action.Priority || (priority == _action.Priority && !allowSamePriorityRestart))) return AnimActionHandle.Invalid;

            AnimActionHandle prev = _action.Active ? _action.Handle : AnimActionHandle.Invalid;
            AnimActionHandle dropped = ClearQueuedCancel();
            AnimActionHandle next = AllocHandle(clipId);
            StartActionSlot(next, clipId, priority, SanitizeSpeed(speed));
            if (_overrideToken == 0u) RefreshSample();
            NotifyEnded(prev, AnimEndReason.Interrupted); NotifyEnded(dropped, AnimEndReason.Interrupted);
            return next;
        }

        public bool RequestActionExit(AnimActionHandle handle)
        {
            if (!_action.Active || !handle.IsValid || _action.Handle != handle) return false;
            EnsureOverrideAlive();
            if (_lib == null || !_lib.TryGetClipIndex(_action.ActiveClipId, out int activeIdx) || !_lib.TryGetTrackIndex(activeIdx, _dir, out _))
            {
                CancelAction(AnimEndReason.Interrupted);
                return true;
            }
            if (_lib.TryGetClipIndex(_action.MainClipId, out int idx) && _lib.Clips[idx].ExitClipIndex >= 0)
            {
                if (_action.Phase == SlotPhase.Exit) return true;
                int exitIdx = _lib.Clips[idx].ExitClipIndex;
                if (!_lib.TryGetTrackIndex(exitIdx, _dir, out _))
                {
                    CancelAction(AnimEndReason.Interrupted);
                    return true;
                }
                _action.Phase = SlotPhase.Exit; _action.ActiveClipId = _lib.Clips[exitIdx].ClipId;
                _action.Clock = 0d; _action.JustEntered = true;
                if (_overrideToken == 0u) RefreshSample();
                return true;
            }
            CancelAction(AnimEndReason.Completed);
            return true;
        }

        public AnimActionHandle TryQueueCancelAction(AnimStableId nextClipId, AnimStableId requiredWindowId, int priority = 0, double speed = 1d)
        {
            if (!HasPlayableActionTracks(nextClipId, _dir)) return AnimActionHandle.Invalid;
            double safeSpeed = SanitizeSpeed(speed);
            if (!_action.Active) return PlayAction(nextClipId, priority, safeSpeed, true);
            if (!requiredWindowId.IsValid || IsWindowActive(requiredWindowId)) return PlayAction(nextClipId, Math.Max(priority, _action.Priority), safeSpeed, true);

            AnimActionHandle dropped = ClearQueuedCancel();
            AnimActionHandle queued = AllocHandle(nextClipId);
            _hasQueuedCancel = true; _qClipId = nextClipId; _qWindowId = requiredWindowId;
            _qPriority = Math.Max(priority, _action.Priority); _qSpeed = safeSpeed; _qHandle = queued;
            NotifyEnded(dropped, AnimEndReason.Interrupted);
            return queued;
        }

        public void CancelAction(AnimEndReason reason = AnimEndReason.Interrupted)
        {
            if (!_action.Active) return;
            AnimActionHandle ended = _action.Handle; _action.Clear();
            AnimActionHandle dropped = ClearQueuedCancel();
            if (!HasExternalOverride) RefreshSample();
            NotifyEnded(ended, reason); NotifyEnded(dropped, AnimEndReason.Interrupted);
        }

        public bool IsWindowActive(AnimStableId windowId)
        {
            EnsureOverrideAlive();
            if (_overrideToken != 0u || _lib == null || !windowId.IsValid) return false;
            ref ClipSlot slot = ref (_action.Active ? ref _action : ref _base);
            return slot.Active && _lib.TryGetClipIndex(slot.ActiveClipId, out int idx) && AnimMath.IsWindowActiveAt(_lib, idx, windowId, slot.Clock);
        }

        public AnimSampleResult Advance(double deltaSeconds, Span<AnimMarkerHit> markerBuf, out int markerCount)
            => AdvanceDispatch(deltaSeconds, 0d, false, markerBuf, out markerCount);
        public AnimSampleResult AdvanceDeferred(double deltaSeconds, Span<AnimMarkerHit> markerBuf, out int markerCount, Span<AnimActionEndedNotice> endedBuf, out int endedCount)
            => AdvanceCore(deltaSeconds, 0d, false, markerBuf, out markerCount, endedBuf, out endedCount);
        public AnimSampleResult AdvanceDistance(double distanceMeters, Span<AnimMarkerHit> markerBuf, out int markerCount)
            => AdvanceDispatch(0d, distanceMeters, true, markerBuf, out markerCount);
        public AnimSampleResult AdvanceDistance(double distanceMeters, double fallbackDeltaSeconds, Span<AnimMarkerHit> markerBuf, out int markerCount)
            => AdvanceDispatch(fallbackDeltaSeconds, distanceMeters, true, markerBuf, out markerCount);
        public AnimSampleResult AdvanceDistanceDeferred(double distanceMeters, Span<AnimMarkerHit> markerBuf, out int markerCount, Span<AnimActionEndedNotice> endedBuf, out int endedCount)
            => AdvanceCore(0d, distanceMeters, true, markerBuf, out markerCount, endedBuf, out endedCount);
        public AnimSampleResult AdvanceDistanceDeferred(double distanceMeters, double fallbackDeltaSeconds, Span<AnimMarkerHit> markerBuf, out int markerCount, Span<AnimActionEndedNotice> endedBuf, out int endedCount)
            => AdvanceCore(fallbackDeltaSeconds, distanceMeters, true, markerBuf, out markerCount, endedBuf, out endedCount);

        public float EvaluateCurve(AnimStableId curveId, float fallback = 0f)
        {
            EnsureOverrideAlive();
            return curveId.IsValid && _lib != null && _currentSample.IsValidFrame ? _lib.EvaluateClipCurve(_currentSample.ClipIndex, curveId, _currentSample.ClipTimeSeconds, fallback) : fallback;
        }

        public int GetCurrentFrameBoxes(Span<AnimBoxBlob> buffer)
        {
            EnsureOverrideAlive();
            if (buffer.IsEmpty || !TryGetCurrentFrame(out AnimFrameBlob fr) || _lib.Boxes == null || fr.BoxCount <= 0) return 0;
            int end = Math.Min(_lib.Boxes.Length, fr.BoxStart + Math.Min(buffer.Length, fr.BoxCount)), written = 0;
            bool m = _currentSample.MirrorX;
            for (int i = Math.Max(0, fr.BoxStart); i < end; i++) { AnimBoxBlob b = _lib.Boxes[i]; if (m) b.X = -(b.X + b.Width); buffer[written++] = b; }
            return written;
        }

        public AnimSampleResult SampleAt(AnimStableId clipId, AnimDirection8 dir, double localSeconds) => SampleClip(clipId, dir, localSeconds, AnimLayerKind.Base, false);

        public bool TryGetSocket(AnimStableId socketId, out AnimSocketSample socket)
        {
            EnsureOverrideAlive(); socket = default;
            if (!socketId.IsValid || !TryGetCurrentFrame(out AnimFrameBlob fr) || !_lib.TryGetSocket(in fr, socketId, out AnimSocketBlob raw)) return false;
            bool m = _currentSample.MirrorX;
            socket = new AnimSocketSample(raw.SocketId, m ? -raw.X : raw.X, raw.Y, m ? -raw.RotationDeg : raw.RotationDeg, m);
            return true;
        }

        public AnimSpeedLease AcquireSpeedLease(double multiplier)
        {
            double m = IsFinite(multiplier) && multiplier >= 0d ? multiplier : 1d;
            int slot = -1;
            for (int i = 0; i < _speedLeases.Length; i++) if (_speedLeases[i].Token == 0u) { slot = i; break; }
            if (slot < 0) { slot = _speedLeases.Length; Array.Resize(ref _speedLeases, slot * 2); }
            uint tok = NextNonZero(ref _leaseGen);
            _speedLeases[slot] = new SpeedSlot { Token = tok, Mult = m };
            return new AnimSpeedLease(this, _poolGen, slot, tok);
        }

        public double GetEffectiveSpeed()
        {
            double s = 1d;
            for (int i = 0; i < _speedLeases.Length; i++) if (_speedLeases[i].Token != 0u) s *= _speedLeases[i].Mult;
            return s;
        }

        public AnimExternalOverrideLease AcquireExternalOverride(Func<bool> ownerStillAlive = null)
        {
            _overrideToken = NextNonZero(ref _leaseGen); _overrideAlive = ownerStillAlive; _overrideSample = _currentSample;
            _overrideHasPrev = false; _overridePrevTime = 0d; _overrideLastClipId = AnimStableId.None;
            return new AnimExternalOverrideLease(this, _poolGen, _overrideToken);
        }

        public void SetChannel(AnimStableId id, float v)
        {
            if (!id.IsValid || float.IsNaN(v) || float.IsInfinity(v)) return;
            if (id == AnimKnownIds.ChannelBlink) { _chBlink = v; return; }
            if (id == AnimKnownIds.ChannelBow) { _chBow = v; return; }
            if (id == AnimKnownIds.ChannelOpacity) { _chOpacity = v; return; }
            if (id == AnimKnownIds.ChannelFlash) { _chFlash = v; return; }
            for (int i = 0; i < _channelCount; i++) if (_channels[i].Id == id) { _channels[i].Val = v; return; }
            if (_channelCount >= _channels.Length) Array.Resize(ref _channels, _channels.Length * 2);
            _channels[_channelCount++] = new ChannelSlot { Id = id, Val = v };
        }

        public float GetChannel(AnimStableId id, float def = 0f)
        {
            if (!id.IsValid) return def;
            if (id == AnimKnownIds.ChannelBlink) return _chBlink;
            if (id == AnimKnownIds.ChannelBow) return _chBow;
            if (id == AnimKnownIds.ChannelOpacity) return _chOpacity;
            if (id == AnimKnownIds.ChannelFlash) return _chFlash;
            for (int i = 0; i < _channelCount; i++) if (_channels[i].Id == id) return _channels[i].Val;
            return def;
        }

        public void ResetForPool()
        {
            AnimActionHandle prev = _action.Active ? _action.Handle : AnimActionHandle.Invalid;
            AnimActionHandle dropped = ClearQueuedCancel();
            NextNonZero(ref _poolGen);
            _action.Clear(); _base.Clear(); ClearOverride();
            Array.Clear(_speedLeases, 0, _speedLeases.Length); Array.Clear(_channels, 0, _channels.Length);
            _dir = AnimDirection8.South; _maxStep = DefaultMaxStepSeconds; _chBlink = _chBow = _chFlash = 0f; _chOpacity = 1f; _channelCount = _missingCount = 0;
            _currentSample = AnimSampleResult.Missing(_lib == null ? AnimSampleStatus.EmptyLibrary : AnimSampleStatus.MissingClip, AnimLayerKind.Base, AnimStableId.None, _dir);
            NotifyEnded(prev, AnimEndReason.Reset); NotifyEnded(dropped, AnimEndReason.Reset);
        }

        public AnimPlaybackSnapshot CaptureSnapshot()
        {
            EnsureOverrideAlive();
            return new AnimPlaybackSnapshot(_dir, _base.MainClipId, _base.ActiveClipId, (byte)_base.Phase, _base.Clock,
                _action.Active, _action.MainClipId, _action.ActiveClipId, (byte)_action.Phase, _action.Priority, _action.Speed, _action.Clock, _base.JustEntered, _action.JustEntered);
        }

        public void RestoreSnapshot(in AnimPlaybackSnapshot snap)
        {
            EnsureOverrideAlive();
            AnimActionHandle prev = _action.Active ? _action.Handle : AnimActionHandle.Invalid;
            AnimActionHandle dropped = ClearQueuedCancel();
            _dir = (uint)snap.Direction <= (uint)AnimDirection8.NorthWest ? snap.Direction : AnimDirection8.South;
            RestoreSlot(ref _base, snap.BaseClipId.IsValid, snap.BaseClipId, snap.BaseActiveClipId, snap.BasePhase, snap.BaseClockSeconds, 1d, 0, snap.BaseJustEntered, false);
            RestoreSlot(ref _action, snap.HasAction, snap.ActionClipId, snap.ActionActiveClipId, snap.ActionPhase, snap.ActionClockSeconds, snap.ActionSpeed, snap.ActionPriority, snap.ActionJustEntered, true);
            if (_overrideToken == 0u) RefreshSample();
            NotifyEnded(prev, AnimEndReason.Reset); NotifyEnded(dropped, AnimEndReason.Reset);
        }

        public AnimDebugSnapshot GetDebugSnapshot()
        {
            EnsureOverrideAlive();
            int leases = 0; for (int i = 0; i < _speedLeases.Length; i++) if (_speedLeases[i].Token != 0u) leases++;
            AnimLayerKind layer = _overrideToken != 0u ? AnimLayerKind.ExternalOverride : (_action.Active ? AnimLayerKind.Action : AnimLayerKind.Base);
            return new AnimDebugSnapshot(layer, _base.MainClipId, _action.Active ? _action.MainClipId : AnimStableId.None, _dir, _currentSample.FrameIndex,
                GetEffectiveSpeed(), leases, _action.Active, _overrideToken != 0u, _base.Clock, _action.Clock, _missingCount, _currentSample.Status);
        }

        private AnimSampleResult AdvanceDispatch(double dt, double dist, bool byDist, Span<AnimMarkerHit> markerBuf, out int markerCount)
        {
            int start = _endedInUse;
            Span<AnimActionEndedNotice> slice = start < _endedScratch.Length ? _endedScratch.AsSpan(start) : Span<AnimActionEndedNotice>.Empty;
            AnimSampleResult res = AdvanceCore(dt, dist, byDist, markerBuf, out markerCount, slice, out int endedCount);
            _endedInUse = start + endedCount;
            try { for (int i = 0; i < endedCount; i++) ActionEnded?.Invoke(_endedScratch[start + i].Handle, _endedScratch[start + i].Reason); }
            finally { _endedInUse = start; }
            return res;
        }

        private AnimSampleResult AdvanceCore(double dt, double dist, bool byDist, Span<AnimMarkerHit> markerBuf, out int markerCount, Span<AnimActionEndedNotice> endedBuf, out int endedCount)
        {
            markerCount = endedCount = 0;
            EnsureOverrideAlive();
            if (_overrideToken != 0u) { _currentSample = _overrideSample; return _currentSample; }

            double effSpeed = GetEffectiveSpeed();
            if (byDist)
            {
                AdvanceByDistance(dt, dist, effSpeed, markerBuf, ref markerCount, endedBuf, ref endedCount);
                RefreshSample(); return _currentSample;
            }

            if (!IsFinite(dt) || dt < 0d) { RefreshSample(); return _currentSample; }
            double delta = Math.Min(dt, _maxStep) * effSpeed;
            if (_action.Active) StepSlot(ref _action, true, delta, markerBuf, ref markerCount, endedBuf, ref endedCount, 0);
            else if (_base.Active) StepSlot(ref _base, false, delta, markerBuf, ref markerCount, endedBuf, ref endedCount, 0);
            RefreshSample(); return _currentSample;
        }

        private void AdvanceByDistance(double dt, double dist, double effSpeed, Span<AnimMarkerHit> markerBuf, ref int markerCount, Span<AnimActionEndedNotice> endedBuf, ref int endedCount)
        {
            if (effSpeed <= 0d) return;
            double fb = IsFinite(dt) && dt > 0d ? Math.Min(dt, _maxStep) * effSpeed : 0d;
            if (_action.Active)
            {
                if (fb > 0d) StepSlot(ref _action, true, fb, markerBuf, ref markerCount, endedBuf, ref endedCount, 0);
                return;
            }
            if (!_base.Active) return;
            double step = ResolveBaseDistanceStep(dist, fb);
            if (step > 0d) StepSlot(ref _base, false, step, markerBuf, ref markerCount, endedBuf, ref endedCount, 0);
        }

        private double ResolveBaseDistanceStep(double dist, double fb)
        {
            if (_lib == null || !_lib.TryGetClipIndex(_base.ActiveClipId, out int bIdx) || !_lib.TryGetTrackIndex(bIdx, _dir, out int bTrackIdx)) return fb;
            ref AnimClipBlob bClip = ref _lib.Clips[bIdx];
            ref AnimTrackBlob bTrack = ref _lib.Tracks[bTrackIdx];
            double stride = bTrack.MetersPerCycle > 0d ? bTrack.MetersPerCycle : bClip.MetersPerCycle;
            return stride > 0d && bTrack.TotalDurationSeconds > 0d && IsFinite(dist) && dist > 0d
                ? (dist / stride) * bTrack.TotalDurationSeconds
                : fb;
        }

        private void StepSlot(ref ClipSlot slot, bool isAction, double dt, Span<AnimMarkerHit> markerBuf, ref int markerCount, Span<AnimActionEndedNotice> endedBuf, ref int endedCount, int depth)
        {
            if (depth > 16 || _lib == null || !slot.Active) return;
            if (!_lib.TryGetClipIndex(slot.ActiveClipId, out int cIdx) || !TryGetTrackDuration(cIdx, _dir, out double dur))
            { if (isAction) FinishAction(AnimEndReason.Interrupted, endedBuf, ref endedCount); return; }

            double scaled = dt * slot.Speed, prev = slot.Clock, next = prev + scaled;
            bool includeStart = slot.JustEntered; slot.JustEntered = false;
            double cancelAt = next;
            bool willCancel = isAction && _hasQueuedCancel && AnimMath.TryGetWindowOverlapTime(_lib, cIdx, _qWindowId, prev, next, dur, includeStart, out cancelAt);

            if (scaled > 0d || includeStart)
                markerCount += AnimMath.CollectMarkers(_lib, cIdx, prev, willCancel ? Math.Min(next, Math.Max(prev, cancelAt)) : next, dur, includeStart, markerBuf, markerCount, isAction ? slot.Handle.Generation : 0u);

            if (willCancel)
            {
                ExecuteQueuedCancel(ref slot, prev, scaled, cancelAt, markerBuf, ref markerCount, endedBuf, ref endedCount, depth);
                return;
            }
            if (scaled <= 0d) return;
            AdvanceSlotPhase(ref slot, cIdx, isAction, next, dur, scaled, markerBuf, ref markerCount, endedBuf, ref endedCount, depth);
        }

        private void AdvanceSlotPhase(ref ClipSlot slot, int cIdx, bool isAction, double next, double dur, double scaled, Span<AnimMarkerHit> markerBuf, ref int markerCount, Span<AnimActionEndedNotice> endedBuf, ref int endedCount, int depth)
        {
            if (slot.Phase == SlotPhase.Enter)
            {
                if (next < dur - AnimMath.TimeEpsilon) { slot.Clock = next; return; }
                TransitionSlotPhase(ref slot, SlotPhase.Main, slot.MainClipId, isAction, Math.Clamp(next - dur, 0d, scaled), markerBuf, ref markerCount, endedBuf, ref endedCount, depth);
                return;
            }
            if (slot.Phase == SlotPhase.Main)
            {
                ref AnimClipBlob clip = ref _lib.Clips[cIdx];
                if (clip.LoopMode == AnimLoopMode.Loop) { slot.Clock = AnimMath.WrapTime(next, dur); return; }
                if (clip.LoopMode == AnimLoopMode.HoldLast || !isAction) { slot.Clock = Math.Min(next, dur); return; }
                if (next < dur - AnimMath.TimeEpsilon) { slot.Clock = next; return; }
                if (clip.ExitClipIndex >= 0)
                    TransitionSlotPhase(ref slot, SlotPhase.Exit, _lib.Clips[clip.ExitClipIndex].ClipId, true, Math.Clamp(next - dur, 0d, scaled), markerBuf, ref markerCount, endedBuf, ref endedCount, depth);
                else
                    FinishAction(AnimEndReason.Completed, endedBuf, ref endedCount);
                return;
            }
            if (next >= dur - AnimMath.TimeEpsilon) FinishAction(AnimEndReason.Completed, endedBuf, ref endedCount);
            else slot.Clock = next;
        }

        private void TransitionSlotPhase(ref ClipSlot slot, SlotPhase nextPhase, AnimStableId nextClipId, bool isAction, double overflow, Span<AnimMarkerHit> markerBuf, ref int markerCount, Span<AnimActionEndedNotice> endedBuf, ref int endedCount, int depth)
        {
            slot.Phase = nextPhase; slot.ActiveClipId = nextClipId; slot.Clock = 0d; slot.JustEntered = true;
            if (overflow > 0d && slot.Speed > 0d)
                StepSlot(ref slot, isAction, overflow / slot.Speed, markerBuf, ref markerCount, endedBuf, ref endedCount, depth + 1);
        }

        private void ExecuteQueuedCancel(ref ClipSlot slot, double prev, double scaled, double cancelAt, Span<AnimMarkerHit> markerBuf, ref int markerCount, Span<AnimActionEndedNotice> endedBuf, ref int endedCount, int depth)
        {
            double consumedScaled = Math.Clamp(cancelAt - prev, 0d, scaled);
            double remainingDt = slot.Speed > 0d ? Math.Max(0d, (scaled - consumedScaled) / slot.Speed) : 0d;
            AnimActionHandle prevH = slot.Handle, nextH = _qHandle; AnimStableId nClip = _qClipId; int nPrio = _qPriority; double nSpd = _qSpeed;
            ClearQueuedCancel(); StartActionSlot(nextH, nClip, nPrio, nSpd);
            if (prevH.IsValid && endedCount < endedBuf.Length) endedBuf[endedCount++] = new AnimActionEndedNotice(prevH, AnimEndReason.Interrupted);
            if (remainingDt > 0d)
                StepSlot(ref _action, true, remainingDt, markerBuf, ref markerCount, endedBuf, ref endedCount, depth + 1);
        }

        private void RestoreSlot(ref ClipSlot s, bool active, AnimStableId mainId, AnimStableId activeId, byte phase, double clock, double speed, int prio, bool justEntered, bool isAction)
        {
            s.Active = active; s.MainClipId = mainId; s.ActiveClipId = activeId;
            s.Phase = phase <= (byte)SlotPhase.Exit ? (SlotPhase)phase : SlotPhase.Main;
            s.Priority = prio; s.Speed = IsFinite(speed) && speed >= 0d ? speed : 1d; s.JustEntered = justEntered;
            s.Clock = IsFinite(clock) && clock >= 0d ? clock : 0d;
            if (_lib != null && active && _lib.TryGetClipIndex(activeId, out int idx) && _lib.Clips[idx].LoopMode == AnimLoopMode.Loop && TryGetTrackDuration(idx, _dir, out double dur))
                s.Clock = AnimMath.WrapTime(s.Clock, dur);
            s.Handle = isAction && active ? AllocHandle(mainId) : AnimActionHandle.Invalid;
        }

        private void StartActionSlot(AnimActionHandle h, AnimStableId clipId, int prio, double spd)
        {
            _action.Active = true; _action.Handle = h; _action.MainClipId = clipId; _action.Priority = prio; _action.Speed = spd; _action.Clock = 0d; _action.JustEntered = true;
            if (TryGetEnterClip(clipId, out AnimStableId enterId)) { _action.Phase = SlotPhase.Enter; _action.ActiveClipId = enterId; }
            else { _action.Phase = SlotPhase.Main; _action.ActiveClipId = clipId; }
        }

        private void FinishAction(AnimEndReason reason, Span<AnimActionEndedNotice> endedBuf, ref int endedCount)
        {
            AnimActionHandle ended = _action.Handle; _action.Clear();
            AnimActionHandle dropped = ClearQueuedCancel();
            if (ended.IsValid && endedCount < endedBuf.Length) endedBuf[endedCount++] = new AnimActionEndedNotice(ended, reason);
            if (dropped.IsValid && endedCount < endedBuf.Length) endedBuf[endedCount++] = new AnimActionEndedNotice(dropped, AnimEndReason.Interrupted);
        }

        private void RefreshSample()
        {
            EnsureOverrideAlive();
            _currentSample = _overrideToken != 0u ? _overrideSample
                : (_action.Active ? SampleClip(_action.ActiveClipId, _dir, _action.Clock, AnimLayerKind.Action, true)
                                  : SampleClip(_base.ActiveClipId, _dir, _base.Clock, AnimLayerKind.Base, true));
        }

        private AnimSampleResult SampleClip(AnimStableId clipId, AnimDirection8 dir, double localSec, AnimLayerKind layer, bool countMissing)
        {
            if (_lib == null) { if (countMissing) _missingCount++; return AnimSampleResult.Missing(AnimSampleStatus.EmptyLibrary, layer, clipId, dir); }
            if (!clipId.IsValid || !_lib.TryGetClipIndex(clipId, out int cIdx)) { if (countMissing && clipId.IsValid) _missingCount++; return AnimSampleResult.Missing(AnimSampleStatus.MissingClip, layer, clipId, dir); }
            if (!_lib.TryGetTrackIndex(cIdx, dir, out int tIdx)) { if (countMissing) _missingCount++; return AnimSampleResult.Missing(AnimSampleStatus.MissingDirection, layer, clipId, dir); }

            ref AnimClipBlob clip = ref _lib.Clips[cIdx]; ref AnimTrackBlob tr = ref _lib.Tracks[tIdx];
            double total = tr.TotalDurationSeconds;
            if (tr.FrameCount <= 0 || total <= 0d) { if (countMissing) _missingCount++; return AnimSampleResult.Missing(AnimSampleStatus.MissingDirection, layer, clipId, dir); }

            double safeT = IsFinite(localSec) && localSec >= 0d ? localSec : 0d;
            double resolvedT = clip.LoopMode == AnimLoopMode.Loop ? AnimMath.WrapTime(safeT, total) : Math.Min(safeT, total);
            int fOff = _lib.FindFrameOffset(in tr, resolvedT);
            ref AnimFrameBlob fr = ref _lib.Frames[tr.FrameStart + fOff];
            bool hasNorm = _lib.TryGetAtlas(tr.AtlasIndex, out AnimAtlasBlob at) && at.HasSecondaryMap(AnimSecondaryMapKind.Normal);
            return new AnimSampleResult(clip.IsPlaceholder ? AnimSampleStatus.Placeholder : AnimSampleStatus.Ok, layer, clip.ClipId, cIdx, tIdx, tr.Direction, fOff,
                fr.CellCol, fr.CellRow, tr.MirrorX, tr.InvertNormalTangentX, Math.Clamp(resolvedT / total, 0d, 1d), resolvedT,
                tr.MirrorX ? -fr.RootDeltaX : fr.RootDeltaX, fr.RootDeltaY, hasNorm, tr.AtlasIndex);
        }

        private bool TryGetCurrentFrame(out AnimFrameBlob frame)
        {
            frame = default;
            if (_lib == null || !_currentSample.IsValidFrame || (uint)_currentSample.TrackIndex >= (uint)_lib.Tracks.Length) return false;
            ref AnimTrackBlob tr = ref _lib.Tracks[_currentSample.TrackIndex];
            if ((uint)_currentSample.FrameIndex >= (uint)tr.FrameCount) return false;
            frame = _lib.Frames[tr.FrameStart + _currentSample.FrameIndex];
            return true;
        }

        internal bool IsSpeedLeaseActive(uint gen, int slot, uint tok) => gen == _poolGen && tok != 0u && (uint)slot < (uint)_speedLeases.Length && _speedLeases[slot].Token == tok;
        internal void ReleaseSpeedLease(uint gen, int slot, uint tok) { if (IsSpeedLeaseActive(gen, slot, tok)) _speedLeases[slot] = default; }
        internal bool IsExternalOverrideActive(uint gen, uint tok) { EnsureOverrideAlive(); return gen == _poolGen && tok != 0u && _overrideToken == tok; }

        internal AnimSampleResult ApplyExternalOverride(uint gen, uint tok, AnimStableId clipId, AnimDirection8 dir, double curT, bool emit, Span<AnimMarkerHit> buf, out int count)
        {
            count = 0; EnsureOverrideAlive();
            if (gen != _poolGen || tok == 0u || _overrideToken != tok) return _currentSample;
            double safeT = IsFinite(curT) && curT >= 0d ? curT : 0d;
            if (emit && _lib != null && _lib.TryGetClipIndex(clipId, out int cIdx) && TryGetTrackDuration(cIdx, dir, out double dur))
            {
                if (!(_overrideHasPrev && _overrideLastClipId == clipId)) count = AnimMath.CollectMarkers(_lib, cIdx, 0d, safeT, dur, true, buf);
                else if (safeT > _overridePrevTime) count = AnimMath.CollectMarkers(_lib, cIdx, _overridePrevTime, safeT, dur, false, buf);
            }
            _overrideHasPrev = true; _overridePrevTime = safeT; _overrideLastClipId = clipId; _overrideLastDir = dir;
            return _currentSample = _overrideSample = SampleClip(clipId, dir, safeT, AnimLayerKind.ExternalOverride, false);
        }

        internal void ReleaseExternalOverride(uint gen, uint tok) { if (gen == _poolGen && tok != 0u && _overrideToken == tok) { ClearOverride(); RefreshSample(); } }
        private void EnsureOverrideAlive() { if (_overrideToken != 0u && _overrideAlive != null && !_overrideAlive()) { ClearOverride(); RefreshSample(); } }
        private void ClearOverride() { _overrideToken = 0u; _overrideAlive = null; _overrideSample = default; _overrideHasPrev = false; _overridePrevTime = 0d; _overrideLastClipId = AnimStableId.None; _overrideLastDir = AnimDirection8.South; }

        private bool HasPlayableActionTracks(AnimStableId clipId, AnimDirection8 dir)
        {
            if (!clipId.IsValid || _lib == null || !_lib.TryGetClipIndex(clipId, out int idx) || !TryGetTrackDuration(idx, dir, out _)) return false;
            ref AnimClipBlob c = ref _lib.Clips[idx];
            if (c.EnterClipIndex >= 0 && !TryGetTrackDuration(c.EnterClipIndex, dir, out _)) return false;
            if (c.ExitClipIndex >= 0 && !TryGetTrackDuration(c.ExitClipIndex, dir, out _)) return false;
            return true;
        }

        private void ScaleSlotClockForDirectionChange(ref ClipSlot slot, AnimDirection8 prevDir, AnimDirection8 nextDir)
        {
            if (!slot.Active || _lib == null || !_lib.TryGetClipIndex(slot.ActiveClipId, out int idx)) return;
            if (!TryGetTrackDuration(idx, prevDir, out double oldDur) || !TryGetTrackDuration(idx, nextDir, out double newDur)) return;
            if (Math.Abs(oldDur - newDur) <= 1e-9d) return;
            bool isLoop = _lib.Clips[idx].LoopMode == AnimLoopMode.Loop;
            double norm = isLoop ? AnimMath.WrapTime(slot.Clock, oldDur) / oldDur : Math.Clamp(slot.Clock / oldDur, 0d, 1d);
            slot.Clock = norm * newDur;
        }
        private bool TryGetEnterClip(AnimStableId clipId, out AnimStableId enterId) { if (_lib != null && _lib.TryGetClipIndex(clipId, out int idx) && _lib.Clips[idx].EnterClipIndex >= 0) { enterId = _lib.Clips[_lib.Clips[idx].EnterClipIndex].ClipId; return true; } enterId = AnimStableId.None; return false; }
        private bool TryGetClipDuration(AnimStableId clipId, out double dur) { if (_lib != null && _lib.TryGetClipIndex(clipId, out int idx)) return TryGetTrackDuration(idx, _dir, out dur); dur = 0d; return false; }
        private bool TryGetTrackDuration(int clipIdx, AnimDirection8 dir, out double dur) { if (_lib != null && _lib.TryGetTrackIndex(clipIdx, dir, out int tIdx)) { dur = _lib.Tracks[tIdx].TotalDurationSeconds; return dur > 0d; } dur = 0d; return false; }
        private AnimActionHandle ClearQueuedCancel() { AnimActionHandle d = _hasQueuedCancel ? _qHandle : AnimActionHandle.Invalid; _hasQueuedCancel = false; _qClipId = AnimStableId.None; _qWindowId = AnimStableId.None; _qHandle = AnimActionHandle.Invalid; return d; }
        private void NotifyEnded(AnimActionHandle h, AnimEndReason r) { if (h.IsValid) ActionEnded?.Invoke(h, r); }
        private AnimActionHandle AllocHandle(AnimStableId clipId) => new AnimActionHandle(NextNonZero(ref _handleGen), clipId);
        private static uint NextNonZero(ref uint c) { unchecked { return ++c == 0u ? ++c : c; } }
        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        private static double SanitizeSpeed(double s) => IsFinite(s) && s > 0d ? s : 1d;
    }
}
