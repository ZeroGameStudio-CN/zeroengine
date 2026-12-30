using System;

namespace ZeroEngine.Animation.Core
{
    public struct AnimSpeedLease : IDisposable
    {
        private LayeredAnimPlayer _owner;
        private uint _ownerGen, _token;
        private int _slot;
        internal AnimSpeedLease(LayeredAnimPlayer o, uint g, int s, uint t) { _owner = o; _ownerGen = g; _slot = s; _token = t; }
        public bool IsActive => _owner != null && _owner.IsSpeedLeaseActive(_ownerGen, _slot, _token);
        public void Dispose() { _owner?.ReleaseSpeedLease(_ownerGen, _slot, _token); _owner = null; _token = 0u; }
    }

    public struct AnimExternalOverrideLease : IDisposable
    {
        private LayeredAnimPlayer _owner;
        private uint _ownerGen, _token;
        internal AnimExternalOverrideLease(LayeredAnimPlayer o, uint g, uint t) { _owner = o; _ownerGen = g; _token = t; }
        public bool IsActive => _owner != null && _owner.IsExternalOverrideActive(_ownerGen, _token);
        public AnimSampleResult Sample(AnimStableId clipId, AnimDirection8 dir, double t)
            => _owner != null ? _owner.ApplyExternalOverride(_ownerGen, _token, clipId, dir, t, false, Span<AnimMarkerHit>.Empty, out _) : AnimSampleResult.Missing(AnimSampleStatus.EmptyLibrary, AnimLayerKind.ExternalOverride, clipId, dir);
        public AnimSampleResult Sample(AnimStableId clipId, AnimDirection8 dir, double localSeconds, bool emitMarkers, Span<AnimMarkerHit> buf, out int count)
        {
            if (_owner == null) { count = 0; return AnimSampleResult.Missing(AnimSampleStatus.EmptyLibrary, AnimLayerKind.ExternalOverride, clipId, dir); }
            return _owner.ApplyExternalOverride(_ownerGen, _token, clipId, dir, localSeconds, emitMarkers, buf, out count);
        }
        public void Dispose() { _owner?.ReleaseExternalOverride(_ownerGen, _token); _owner = null; _token = 0u; }
    }

    /// <summary>
    /// 确定性零 GC 三层逐帧动画内核（ExternalOverride > Action > Base），
    /// 基于统一 ClipSlot 值类型状态槽与扁平 AnimLibraryBlob，零堆分配、因果事件保序。
    /// </summary>
    public sealed class LayeredAnimPlayer
    {
        public const double DefaultMaxStepSeconds = 0.25d;
        private const int InitialSpeedLeases = 16, InitialCustomChannels = 32;

        private enum SlotPhase : byte { Enter = 0, Main = 1, Exit = 2 }

        /// <summary>Base 与 Action 共享的同构值类型播放槽，消除重复状态机代码。</summary>
        private struct ClipSlot
        {
            public bool Active;
            public AnimStableId MainClipId, ActiveClipId;
            public SlotPhase Phase;
            public double Clock, Speed;
            public bool JustEntered;
            public int Priority;
            public AnimActionHandle Handle;

            public void Clear()
            {
                Active = false; MainClipId = AnimStableId.None; ActiveClipId = AnimStableId.None;
                Phase = SlotPhase.Main; Clock = 0d; Speed = 1d; JustEntered = false;
                Priority = 0; Handle = AnimActionHandle.Invalid;
            }
        }

        private struct SpeedSlot { public uint Token; public double Mult; }
        private struct ChannelSlot { public AnimStableId Id; public float Val; }

        private SpeedSlot[] _speedLeases = new SpeedSlot[InitialSpeedLeases];
        private ChannelSlot[] _channels = new ChannelSlot[InitialCustomChannels];
        private readonly AnimActionEndedNotice[] _endedScratch = new AnimActionEndedNotice[8];

        private AnimLibraryBlob _lib;
        private uint _poolGen = 1u, _handleGen, _leaseGen, _overrideToken;
        private Func<bool> _overrideAlive;
        private AnimSampleResult _overrideSample, _currentSample;
        private bool _overrideHasPrev;
        private double _overridePrevTime;
        private AnimStableId _overrideLastClipId;
        private double _maxStep = DefaultMaxStepSeconds;
        private AnimDirection8 _dir = AnimDirection8.South;
        private ClipSlot _base, _action;
        private bool _hasQueuedCancel;
        private AnimStableId _qClipId, _qWindowId;
        private int _qPriority, _channelCount, _missingCount, _endedInUse;
        private double _qSpeed;
        private AnimActionHandle _qHandle;
        private float _chBlink, _chBow, _chOpacity = 1f, _chFlash;

        public event Action<AnimActionHandle, AnimEndReason> ActionEnded;

        public AnimLibraryBlob Library => _lib;
        public AnimDirection8 Direction => _dir;
        public AnimSampleResult CurrentSample { get { EnsureOverrideAlive(); return _currentSample; } }
        public bool HasActiveAction => _action.Active;
        public bool HasExternalOverride { get { EnsureOverrideAlive(); return _overrideToken != 0u; } }
        public int MissingLookupCount => _missingCount;
        public double MaxStepSeconds { get => _maxStep; set => _maxStep = IsFinite(value) && value > 0d ? value : DefaultMaxStepSeconds; }

        public LayeredAnimPlayer(AnimLibraryBlob library = null)
        {
            _lib = library;
            _base.Speed = 1d;
            _action.Speed = 1d;
            _currentSample = AnimSampleResult.Missing(library == null ? AnimSampleStatus.EmptyLibrary : AnimSampleStatus.MissingClip, AnimLayerKind.Base, AnimStableId.None, _dir);
        }

        public void SetLibrary(AnimLibraryBlob library, bool resetState = true)
        {
            _lib = library;
            if (resetState) ResetForPool();
            else RefreshSample();
        }

        public void SetDirection(AnimDirection8 direction)
        {
            if (!Enum.IsDefined(typeof(AnimDirection8), direction) || _dir == direction) return;
            _dir = direction;
            if (!HasExternalOverride) RefreshSample();
        }

        public void SetBaseClip(AnimStableId clipId)
        {
            if (!clipId.IsValid) return;
            if (_base.Active && _base.MainClipId == clipId) return;

            double carryNorm = 0d;
            if (_base.Active && _lib != null && _lib.TryGetClipIndex(clipId, out int nextIdx)
                && _lib.Clips[nextIdx].PhaseCarry == AnimPhaseCarryMode.CarryNormalizedPhase
                && TryGetClipDuration(_base.ActiveClipId, out double curDur))
                carryNorm = AnimMath.WrapTime(_base.Clock, curDur) / curDur;

            _base.Active = true;
            _base.MainClipId = clipId;
            _base.Speed = 1d;
            if (TryGetEnterClip(clipId, out AnimStableId enterId))
            {
                _base.Phase = SlotPhase.Enter; _base.ActiveClipId = enterId; _base.Clock = 0d;
            }
            else
            {
                _base.Phase = SlotPhase.Main; _base.ActiveClipId = clipId;
                _base.Clock = carryNorm > 0d && TryGetClipDuration(clipId, out double nDur) ? carryNorm * nDur : 0d;
            }
            _base.JustEntered = true;
            if (!HasExternalOverride && !_action.Active) RefreshSample();
        }

        public AnimActionHandle PlayAction(AnimStableId clipId, int priority = 0, double speed = 1d, bool allowSamePriorityRestart = true)
        {
            if (!clipId.IsValid || _lib == null || !_lib.TryGetClipIndex(clipId, out _)) return AnimActionHandle.Invalid;
            EnsureOverrideAlive();
            if (_action.Active && (priority < _action.Priority || (priority == _action.Priority && !allowSamePriorityRestart)))
                return AnimActionHandle.Invalid;

            AnimActionHandle prev = _action.Active ? _action.Handle : AnimActionHandle.Invalid;
            AnimActionHandle dropped = ClearQueuedCancel();
            AnimActionHandle next = AllocHandle(clipId);
            StartActionSlot(next, clipId, priority, SanitizeSpeed(speed));
            if (_overrideToken == 0u) RefreshSample();
            if (prev.IsValid) ActionEnded?.Invoke(prev, AnimEndReason.Interrupted);
            if (dropped.IsValid) ActionEnded?.Invoke(dropped, AnimEndReason.Interrupted);
            return next;
        }

        public bool RequestActionExit(AnimActionHandle handle)
        {
            if (!_action.Active || !handle.IsValid || _action.Handle != handle) return false;
            EnsureOverrideAlive();
            if (_lib != null && _lib.TryGetClipIndex(_action.MainClipId, out int idx)
                && _lib.Clips[idx].ExitClipIndex >= 0)
            {
                if (_action.Phase == SlotPhase.Exit) return true;
                _action.Phase = SlotPhase.Exit;
                _action.ActiveClipId = _lib.Clips[_lib.Clips[idx].ExitClipIndex].ClipId;
                _action.Clock = 0d;
                _action.JustEntered = true;
                if (_overrideToken == 0u) RefreshSample();
                return true;
            }
            CancelAction(AnimEndReason.Completed);
            return true;
        }

        public AnimActionHandle TryQueueCancelAction(AnimStableId nextClipId, AnimStableId requiredWindowId, int priority = 0, double speed = 1d)
        {
            if (!nextClipId.IsValid || _lib == null || !_lib.TryGetClipIndex(nextClipId, out _)) return AnimActionHandle.Invalid;
            double safeSpeed = SanitizeSpeed(speed);
            if (!_action.Active) return PlayAction(nextClipId, priority, safeSpeed, true);
            if (!requiredWindowId.IsValid || IsWindowActive(requiredWindowId))
                return PlayAction(nextClipId, Math.Max(priority, _action.Priority), safeSpeed, true);

            AnimActionHandle dropped = ClearQueuedCancel();
            AnimActionHandle queued = AllocHandle(nextClipId);
            _hasQueuedCancel = true; _qClipId = nextClipId; _qWindowId = requiredWindowId;
            _qPriority = Math.Max(priority, _action.Priority); _qSpeed = safeSpeed; _qHandle = queued;
            if (dropped.IsValid) ActionEnded?.Invoke(dropped, AnimEndReason.Interrupted);
            return queued;
        }

        public void CancelAction(AnimEndReason reason = AnimEndReason.Interrupted)
        {
            if (!_action.Active) return;
            AnimActionHandle ended = _action.Handle;
            _action.Clear();
            AnimActionHandle dropped = ClearQueuedCancel();
            if (!HasExternalOverride) RefreshSample();
            if (ended.IsValid) ActionEnded?.Invoke(ended, reason);
            if (dropped.IsValid) ActionEnded?.Invoke(dropped, AnimEndReason.Interrupted);
        }

        public bool IsWindowActive(AnimStableId windowId)
        {
            EnsureOverrideAlive();
            if (_overrideToken != 0u || _lib == null || !windowId.IsValid) return false;
            ref ClipSlot slot = ref (_action.Active ? ref _action : ref _base);
            if (!slot.Active || !_lib.TryGetClipIndex(slot.ActiveClipId, out int idx)) return false;
            return AnimMath.IsWindowActiveAt(_lib, idx, windowId, slot.Clock);
        }

        public AnimSampleResult Advance(double deltaSeconds, Span<AnimMarkerHit> markerBuf, out int markerCount)
        {
            int start = _endedInUse;
            Span<AnimActionEndedNotice> slice = start < _endedScratch.Length ? _endedScratch.AsSpan(start) : Span<AnimActionEndedNotice>.Empty;
            AnimSampleResult res = AdvanceCore(deltaSeconds, 0d, false, markerBuf, out markerCount, slice, out int endedCount);
            _endedInUse = start + endedCount;
            try { for (int i = 0; i < endedCount; i++) ActionEnded?.Invoke(_endedScratch[start + i].Handle, _endedScratch[start + i].Reason); }
            finally { _endedInUse = start; }
            return res;
        }

        public AnimSampleResult AdvanceDeferred(double deltaSeconds, Span<AnimMarkerHit> markerBuf, out int markerCount, Span<AnimActionEndedNotice> endedBuf, out int endedCount)
            => AdvanceCore(deltaSeconds, 0d, false, markerBuf, out markerCount, endedBuf, out endedCount);

        public AnimSampleResult AdvanceDistance(double distanceMeters, Span<AnimMarkerHit> markerBuf, out int markerCount)
            => AdvanceDistance(distanceMeters, 0d, markerBuf, out markerCount);

        /// <summary>步距驱动防滑步推进；若当前存在 Action 或无步距 Enter 阶段，自动按 fallbackDeltaSeconds 推进避免冻结。</summary>
        public AnimSampleResult AdvanceDistance(double distanceMeters, double fallbackDeltaSeconds, Span<AnimMarkerHit> markerBuf, out int markerCount)
        {
            int start = _endedInUse;
            Span<AnimActionEndedNotice> slice = start < _endedScratch.Length ? _endedScratch.AsSpan(start) : Span<AnimActionEndedNotice>.Empty;
            AnimSampleResult res = AdvanceCore(fallbackDeltaSeconds, distanceMeters, true, markerBuf, out markerCount, slice, out int endedCount);
            _endedInUse = start + endedCount;
            try { for (int i = 0; i < endedCount; i++) ActionEnded?.Invoke(_endedScratch[start + i].Handle, _endedScratch[start + i].Reason); }
            finally { _endedInUse = start; }
            return res;
        }

        public AnimSampleResult AdvanceDistanceDeferred(double distanceMeters, Span<AnimMarkerHit> markerBuf, out int markerCount, Span<AnimActionEndedNotice> endedBuf, out int endedCount)
            => AdvanceCore(0d, distanceMeters, true, markerBuf, out markerCount, endedBuf, out endedCount);

        public AnimSampleResult AdvanceDistanceDeferred(double distanceMeters, double fallbackDeltaSeconds, Span<AnimMarkerHit> markerBuf, out int markerCount, Span<AnimActionEndedNotice> endedBuf, out int endedCount)
            => AdvanceCore(fallbackDeltaSeconds, distanceMeters, true, markerBuf, out markerCount, endedBuf, out endedCount);

        /// <summary>评估当前活跃动作的作者浮点曲线（零 GC）。</summary>
        public float EvaluateCurve(AnimStableId curveId, float fallback = 0f)
        {
            EnsureOverrideAlive();
            if (!curveId.IsValid || _lib == null || !_currentSample.IsValidFrame) return fallback;
            return _lib.EvaluateClipCurve(_currentSample.ClipIndex, curveId, _currentSample.ClipTimeSeconds, fallback);
        }

        /// <summary>读取当前帧的受击/攻击判定盒切片（已按 MirrorX 镜像水平坐标，零 GC）。</summary>
        public int GetCurrentFrameBoxes(Span<AnimBoxBlob> buffer)
        {
            EnsureOverrideAlive();
            if (buffer.IsEmpty || _lib == null || !_currentSample.IsValidFrame || _lib.Boxes == null || _lib.Boxes.Length == 0) return 0;
            if ((uint)_currentSample.TrackIndex >= (uint)_lib.Tracks.Length) return 0;
            ref AnimTrackBlob tr = ref _lib.Tracks[_currentSample.TrackIndex];
            if ((uint)_currentSample.FrameIndex >= (uint)tr.FrameCount) return 0;
            ref AnimFrameBlob fr = ref _lib.Frames[tr.FrameStart + _currentSample.FrameIndex];
            int count = Math.Min(buffer.Length, Math.Max(0, fr.BoxCount));
            int end = Math.Min(_lib.Boxes.Length, fr.BoxStart + count);
            int written = 0;
            bool m = _currentSample.MirrorX;
            for (int i = Math.Max(0, fr.BoxStart); i < end; i++)
            {
                AnimBoxBlob b = _lib.Boxes[i];
                if (m) b.X = -(b.X + b.Width);
                buffer[written++] = b;
            }
            return written;
        }

        public AnimSampleResult SampleAt(AnimStableId clipId, AnimDirection8 dir, double localSeconds)
            => SampleClip(clipId, dir, localSeconds, AnimLayerKind.Base, false);

        public bool TryGetSocket(AnimStableId socketId, out AnimSocketSample socket)
        {
            EnsureOverrideAlive();
            socket = default;
            if (!socketId.IsValid || _lib == null || !_currentSample.IsValidFrame) return false;
            if ((uint)_currentSample.TrackIndex >= (uint)_lib.Tracks.Length) return false;
            ref AnimTrackBlob tr = ref _lib.Tracks[_currentSample.TrackIndex];
            if ((uint)_currentSample.FrameIndex >= (uint)tr.FrameCount) return false;
            if (!_lib.TryGetSocket(in _lib.Frames[tr.FrameStart + _currentSample.FrameIndex], socketId, out AnimSocketBlob raw)) return false;
            bool m = _currentSample.MirrorX;
            socket = new AnimSocketSample(raw.SocketId, m ? -raw.X : raw.X, raw.Y, m ? -raw.RotationDeg : raw.RotationDeg, m);
            return true;
        }

        public AnimSpeedLease AcquireSpeedLease(double multiplier)
        {
            double m = IsFinite(multiplier) && multiplier >= 0d ? multiplier : 1d;
            for (int i = 0; i < _speedLeases.Length; i++)
                if (_speedLeases[i].Token == 0u)
                {
                    uint tok = NextNonZero(ref _leaseGen);
                    _speedLeases[i] = new SpeedSlot { Token = tok, Mult = m };
                    return new AnimSpeedLease(this, _poolGen, i, tok);
                }
            int oldLen = _speedLeases.Length;
            Array.Resize(ref _speedLeases, oldLen * 2);
            uint newTok = NextNonZero(ref _leaseGen);
            _speedLeases[oldLen] = new SpeedSlot { Token = newTok, Mult = m };
            return new AnimSpeedLease(this, _poolGen, oldLen, newTok);
        }

        public double GetEffectiveSpeed()
        {
            double s = 1d;
            for (int i = 0; i < _speedLeases.Length; i++) if (_speedLeases[i].Token != 0u) s *= _speedLeases[i].Mult;
            return s;
        }

        public AnimExternalOverrideLease AcquireExternalOverride(Func<bool> ownerStillAlive = null)
        {
            _overrideToken = NextNonZero(ref _leaseGen);
            _overrideAlive = ownerStillAlive;
            _overrideSample = _currentSample;
            _overrideHasPrev = false;
            _overridePrevTime = 0d;
            _overrideLastClipId = AnimStableId.None;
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
            _action.Clear(); _base.Clear(); _base.Speed = 1d; _action.Speed = 1d;
            Array.Clear(_speedLeases, 0, _speedLeases.Length);
            _overrideToken = 0u; _overrideAlive = null; _overrideSample = default;
            _overrideHasPrev = false; _overridePrevTime = 0d; _overrideLastClipId = AnimStableId.None;
            _dir = AnimDirection8.South; _maxStep = DefaultMaxStepSeconds;
            _chBlink = 0f; _chBow = 0f; _chOpacity = 1f; _chFlash = 0f;
            Array.Clear(_channels, 0, _channels.Length); _channelCount = 0; _missingCount = 0;
            _currentSample = AnimSampleResult.Missing(_lib == null ? AnimSampleStatus.EmptyLibrary : AnimSampleStatus.MissingClip, AnimLayerKind.Base, AnimStableId.None, _dir);
            if (prev.IsValid) ActionEnded?.Invoke(prev, AnimEndReason.Reset);
            if (dropped.IsValid) ActionEnded?.Invoke(dropped, AnimEndReason.Reset);
        }

        public AnimPlaybackSnapshot CaptureSnapshot()
        {
            EnsureOverrideAlive();
            return new AnimPlaybackSnapshot(_dir, _base.MainClipId, _base.ActiveClipId, (byte)_base.Phase, _base.Clock,
                _action.Active, _action.MainClipId, _action.ActiveClipId, (byte)_action.Phase, _action.Priority,
                _action.Speed, _action.Clock, _base.JustEntered, _action.JustEntered);
        }

        public void RestoreSnapshot(in AnimPlaybackSnapshot snap)
        {
            EnsureOverrideAlive();
            AnimActionHandle prev = _action.Active ? _action.Handle : AnimActionHandle.Invalid;
            AnimActionHandle dropped = ClearQueuedCancel();
            _dir = Enum.IsDefined(typeof(AnimDirection8), snap.Direction) ? snap.Direction : AnimDirection8.South;
            _base.Active = snap.BaseClipId.IsValid; _base.MainClipId = snap.BaseClipId; _base.ActiveClipId = snap.BaseActiveClipId;
            _base.Phase = snap.BasePhase <= (byte)SlotPhase.Exit ? (SlotPhase)snap.BasePhase : SlotPhase.Main;
            _base.Clock = IsFinite(snap.BaseClockSeconds) && snap.BaseClockSeconds >= 0d ? snap.BaseClockSeconds : 0d;
            if (_lib != null && _base.Active && _lib.TryGetClipIndex(_base.ActiveClipId, out int bClipIdx)
                && _lib.Clips[bClipIdx].LoopMode == AnimLoopMode.Loop && TryGetTrackDuration(bClipIdx, _dir, out double bLoopDur))
                _base.Clock = AnimMath.WrapTime(_base.Clock, bLoopDur);
            _base.JustEntered = snap.BaseJustEntered; _base.Speed = 1d;

            _action.Active = snap.HasAction; _action.MainClipId = snap.ActionClipId; _action.ActiveClipId = snap.ActionActiveClipId;
            _action.Phase = snap.ActionPhase <= (byte)SlotPhase.Exit ? (SlotPhase)snap.ActionPhase : SlotPhase.Main;
            _action.Priority = snap.ActionPriority;
            _action.Speed = IsFinite(snap.ActionSpeed) && snap.ActionSpeed >= 0d ? snap.ActionSpeed : 1d;
            _action.Clock = IsFinite(snap.ActionClockSeconds) && snap.ActionClockSeconds >= 0d ? snap.ActionClockSeconds : 0d;
            if (_lib != null && _action.Active && _lib.TryGetClipIndex(_action.ActiveClipId, out int aClipIdx)
                && _lib.Clips[aClipIdx].LoopMode == AnimLoopMode.Loop && TryGetTrackDuration(aClipIdx, _dir, out double aLoopDur))
                _action.Clock = AnimMath.WrapTime(_action.Clock, aLoopDur);
            _action.JustEntered = snap.ActionJustEntered;
            _action.Handle = _action.Active ? AllocHandle(_action.MainClipId) : AnimActionHandle.Invalid;
            if (_overrideToken == 0u) RefreshSample();
            if (prev.IsValid) ActionEnded?.Invoke(prev, AnimEndReason.Reset);
            if (dropped.IsValid) ActionEnded?.Invoke(dropped, AnimEndReason.Reset);
        }

        public AnimDebugSnapshot GetDebugSnapshot()
        {
            EnsureOverrideAlive();
            int leases = 0; for (int i = 0; i < _speedLeases.Length; i++) if (_speedLeases[i].Token != 0u) leases++;
            AnimLayerKind layer = _overrideToken != 0u ? AnimLayerKind.ExternalOverride : (_action.Active ? AnimLayerKind.Action : AnimLayerKind.Base);
            return new AnimDebugSnapshot(layer, _base.MainClipId, _action.Active ? _action.MainClipId : AnimStableId.None,
                _dir, _currentSample.FrameIndex, GetEffectiveSpeed(), leases, _action.Active, _overrideToken != 0u,
                _base.Clock, _action.Clock, _missingCount, _currentSample.Status);
        }

        // ─────────────── 内部统一核心（单份状态推进，消除 Base/Action 重复代码） ───────────────

        private AnimSampleResult AdvanceCore(
            double dt, double distMeters, bool byDistance,
            Span<AnimMarkerHit> markerBuf, out int markerCount,
            Span<AnimActionEndedNotice> endedBuf, out int endedCount)
        {
            markerCount = 0; endedCount = 0;
            EnsureOverrideAlive();
            if (_overrideToken != 0u) { _currentSample = _overrideSample; return _currentSample; }

            double effSpeed = GetEffectiveSpeed();
            if (byDistance)
            {
                if (effSpeed <= 0d) { RefreshSample(); return _currentSample; }
                double safeFallback = IsFinite(dt) && dt > 0d ? Math.Min(dt, _maxStep) * effSpeed : 0d;
                if (_action.Active)
                {
                    if (safeFallback > 0d) StepSlot(ref _action, true, safeFallback, markerBuf, ref markerCount, endedBuf, ref endedCount, 0);
                    RefreshSample();
                    return _currentSample;
                }
                if (_base.Active && _lib != null
                    && _lib.TryGetClipIndex(_base.ActiveClipId, out int bIdx) && _lib.Clips[bIdx].MetersPerCycle > 0d
                    && TryGetTrackDuration(bIdx, _dir, out double bDur))
                {
                    if (IsFinite(distMeters) && distMeters > 0d)
                    {
                        double rawDt = (distMeters / _lib.Clips[bIdx].MetersPerCycle) * bDur;
                        if (rawDt > 0d) StepSlot(ref _base, false, rawDt, markerBuf, ref markerCount, endedBuf, ref endedCount, 0);
                    }
                    else if (safeFallback > 0d)
                    {
                        StepSlot(ref _base, false, safeFallback, markerBuf, ref markerCount, endedBuf, ref endedCount, 0);
                    }
                    RefreshSample();
                    return _currentSample;
                }
                if (_base.Active && safeFallback > 0d)
                    StepSlot(ref _base, false, safeFallback, markerBuf, ref markerCount, endedBuf, ref endedCount, 0);
                RefreshSample();
                return _currentSample;
            }

            if (!IsFinite(dt) || dt < 0d) { RefreshSample(); return _currentSample; }
            double step = Math.Min(dt, _maxStep) * effSpeed;
            if (_action.Active) StepSlot(ref _action, true, step, markerBuf, ref markerCount, endedBuf, ref endedCount, 0);
            else if (_base.Active) StepSlot(ref _base, false, step, markerBuf, ref markerCount, endedBuf, ref endedCount, 0);
            RefreshSample();
            return _currentSample;
        }

        private void StepSlot(
            ref ClipSlot slot, bool isAction, double dt,
            Span<AnimMarkerHit> markerBuf, ref int markerCount,
            Span<AnimActionEndedNotice> endedBuf, ref int endedCount, int depth)
        {
            if (depth > 4 || _lib == null || !slot.Active) return;
            if (!_lib.TryGetClipIndex(slot.ActiveClipId, out int cIdx) || !TryGetTrackDuration(cIdx, out double dur))
            {
                if (isAction) FinishAction(AnimEndReason.Completed, endedBuf, ref endedCount);
                return;
            }

            double scaled = dt * slot.Speed;
            double prev = slot.Clock, next = prev + scaled;
            bool includeStart = slot.JustEntered;
            slot.JustEntered = false;

            double cancelAt = next;
            bool willCancel = isAction && _hasQueuedCancel
                && AnimMath.TryGetWindowOverlapTime(_lib, cIdx, _qWindowId, prev, next, dur, includeStart, out cancelAt);

            if (scaled > 0d || includeStart)
            {
                double markerEnd = willCancel ? Math.Min(next, Math.Max(prev, cancelAt)) : next;
                markerCount += AnimMath.CollectMarkers(_lib, cIdx, prev, markerEnd, dur, includeStart, markerBuf, markerCount);
            }

            if (willCancel)
            {
                AnimActionHandle prevH = slot.Handle, nextH = _qHandle;
                AnimStableId nClip = _qClipId; int nPrio = _qPriority; double nSpd = _qSpeed;
                _hasQueuedCancel = false; _qClipId = AnimStableId.None; _qWindowId = AnimStableId.None; _qHandle = AnimActionHandle.Invalid;
                StartActionSlot(nextH, nClip, nPrio, nSpd);
                if (prevH.IsValid && endedCount < endedBuf.Length) endedBuf[endedCount++] = new AnimActionEndedNotice(prevH, AnimEndReason.Interrupted);
                return;
            }

            if (slot.Phase == SlotPhase.Enter)
            {
                if (next >= dur)
                {
                    double over = next - dur;
                    slot.Phase = SlotPhase.Main; slot.ActiveClipId = slot.MainClipId; slot.Clock = 0d; slot.JustEntered = true;
                    if (over > 0d && slot.Speed > 0d) StepSlot(ref slot, isAction, over / slot.Speed, markerBuf, ref markerCount, endedBuf, ref endedCount, depth + 1);
                }
                else slot.Clock = next;
                return;
            }

            if (slot.Phase == SlotPhase.Main)
            {
                ref AnimClipBlob clip = ref _lib.Clips[cIdx];
                if (clip.LoopMode == AnimLoopMode.Loop) { slot.Clock = AnimMath.WrapTime(next, dur); return; }
                if (clip.LoopMode == AnimLoopMode.HoldLast) { slot.Clock = Math.Min(next, dur); return; }
                if (next >= dur)
                {
                    if (!isAction) { slot.Clock = dur; return; }
                    if (clip.ExitClipIndex >= 0)
                    {
                        double over = next - dur;
                        slot.Phase = SlotPhase.Exit; slot.ActiveClipId = _lib.Clips[clip.ExitClipIndex].ClipId; slot.Clock = 0d; slot.JustEntered = true;
                        if (over > 0d && slot.Speed > 0d) StepSlot(ref slot, true, over / slot.Speed, markerBuf, ref markerCount, endedBuf, ref endedCount, depth + 1);
                    }
                    else FinishAction(AnimEndReason.Completed, endedBuf, ref endedCount);
                }
                else slot.Clock = next;
                return;
            }

            // SlotPhase.Exit
            if (next >= dur) FinishAction(AnimEndReason.Completed, endedBuf, ref endedCount);
            else slot.Clock = next;
        }

        private void StartActionSlot(AnimActionHandle h, AnimStableId clipId, int prio, double spd)
        {
            _action.Active = true; _action.Handle = h; _action.MainClipId = clipId;
            _action.Priority = prio; _action.Speed = spd; _action.Clock = 0d; _action.JustEntered = true;
            if (TryGetEnterClip(clipId, out AnimStableId enterId)) { _action.Phase = SlotPhase.Enter; _action.ActiveClipId = enterId; }
            else { _action.Phase = SlotPhase.Main; _action.ActiveClipId = clipId; }
        }

        private void FinishAction(AnimEndReason reason, Span<AnimActionEndedNotice> endedBuf, ref int endedCount)
        {
            AnimActionHandle ended = _action.Handle;
            _action.Clear();
            AnimActionHandle dropped = ClearQueuedCancel();
            if (ended.IsValid && endedCount < endedBuf.Length) endedBuf[endedCount++] = new AnimActionEndedNotice(ended, reason);
            if (dropped.IsValid && endedCount < endedBuf.Length) endedBuf[endedCount++] = new AnimActionEndedNotice(dropped, AnimEndReason.Interrupted);
        }

        private void RefreshSample()
        {
            EnsureOverrideAlive();
            if (_overrideToken != 0u) { _currentSample = _overrideSample; return; }
            if (_action.Active) _currentSample = SampleClip(_action.ActiveClipId, _dir, _action.Clock, AnimLayerKind.Action, true);
            else _currentSample = SampleClip(_base.ActiveClipId, _dir, _base.Clock, AnimLayerKind.Base, true);
        }

        private AnimSampleResult SampleClip(AnimStableId clipId, AnimDirection8 dir, double localSec, AnimLayerKind layer, bool countMissing)
        {
            if (_lib == null) { if (countMissing) _missingCount++; return AnimSampleResult.Missing(AnimSampleStatus.EmptyLibrary, layer, clipId, dir); }
            if (!clipId.IsValid || !_lib.TryGetClipIndex(clipId, out int cIdx)) { if (countMissing && clipId.IsValid) _missingCount++; return AnimSampleResult.Missing(AnimSampleStatus.MissingClip, layer, clipId, dir); }
            if (!_lib.TryGetTrackIndex(cIdx, dir, out int tIdx)) { if (countMissing) _missingCount++; return AnimSampleResult.Missing(AnimSampleStatus.MissingDirection, layer, clipId, dir); }

            ref AnimClipBlob clip = ref _lib.Clips[cIdx];
            ref AnimTrackBlob tr = ref _lib.Tracks[tIdx];
            double total = tr.TotalDurationSeconds;
            if (tr.FrameCount <= 0 || total <= 0d) { if (countMissing) _missingCount++; return AnimSampleResult.Missing(AnimSampleStatus.MissingDirection, layer, clipId, dir); }

            double safeT = IsFinite(localSec) && localSec >= 0d ? localSec : 0d;
            double resolvedT = clip.LoopMode == AnimLoopMode.Loop ? AnimMath.WrapTime(safeT, total) : Math.Min(safeT, total);
            int fOff = _lib.FindFrameOffset(in tr, resolvedT);
            ref AnimFrameBlob fr = ref _lib.Frames[tr.FrameStart + fOff];
            bool hasNorm = _lib.TryGetAtlas(tr.AtlasIndex, out AnimAtlasBlob at) && at.HasSecondaryMap(AnimSecondaryMapKind.Normal);
            return new AnimSampleResult(
                clip.IsPlaceholder ? AnimSampleStatus.Placeholder : AnimSampleStatus.Ok,
                layer, clip.ClipId, cIdx, tIdx, tr.Direction, fOff, fr.CellCol, fr.CellRow,
                tr.MirrorX, tr.InvertNormalTangentX, Math.Min(1d, Math.Max(0d, resolvedT / total)), resolvedT,
                tr.MirrorX ? -fr.RootDeltaX : fr.RootDeltaX, fr.RootDeltaY, hasNorm, tr.AtlasIndex);
        }

        internal bool IsSpeedLeaseActive(uint gen, int slot, uint tok) => gen == _poolGen && tok != 0u && (uint)slot < (uint)_speedLeases.Length && _speedLeases[slot].Token == tok;
        internal void ReleaseSpeedLease(uint gen, int slot, uint tok) { if (IsSpeedLeaseActive(gen, slot, tok)) _speedLeases[slot] = default; }
        internal bool IsExternalOverrideActive(uint gen, uint tok) { EnsureOverrideAlive(); return gen == _poolGen && tok != 0u && _overrideToken == tok; }

        internal AnimSampleResult ApplyExternalOverride(uint gen, uint tok, AnimStableId clipId, AnimDirection8 dir, double curT, bool emit, Span<AnimMarkerHit> buf, out int count)
        {
            count = 0; EnsureOverrideAlive();
            if (gen != _poolGen || tok == 0u || _overrideToken != tok) return _currentSample;
            double safeT = IsFinite(curT) && curT >= 0d ? curT : 0d;
            bool sameClip = _overrideHasPrev && _overrideLastClipId == clipId;
            if (emit && _lib != null && _lib.TryGetClipIndex(clipId, out int cIdx) && TryGetTrackDuration(cIdx, dir, out double dur))
            {
                if (!sameClip) count = AnimMath.CollectMarkers(_lib, cIdx, 0d, safeT, dur, true, buf);
                else if (safeT > _overridePrevTime) count = AnimMath.CollectMarkers(_lib, cIdx, _overridePrevTime, safeT, dur, false, buf);
            }
            _overrideHasPrev = true; _overridePrevTime = safeT; _overrideLastClipId = clipId;
            _overrideSample = SampleClip(clipId, dir, safeT, AnimLayerKind.ExternalOverride, false);
            _currentSample = _overrideSample;
            return _overrideSample;
        }

        internal void ReleaseExternalOverride(uint gen, uint tok) { if (gen == _poolGen && tok != 0u && _overrideToken == tok) { ClearOverride(); RefreshSample(); } }
        private void EnsureOverrideAlive() { if (_overrideToken != 0u && _overrideAlive != null && !_overrideAlive()) { ClearOverride(); RefreshSample(); } }
        private void ClearOverride() { _overrideToken = 0u; _overrideAlive = null; _overrideSample = default; _overrideHasPrev = false; _overridePrevTime = 0d; _overrideLastClipId = AnimStableId.None; }

        private bool TryGetEnterClip(AnimStableId clipId, out AnimStableId enterId)
        {
            if (_lib != null && _lib.TryGetClipIndex(clipId, out int idx) && _lib.Clips[idx].EnterClipIndex >= 0)
            { enterId = _lib.Clips[_lib.Clips[idx].EnterClipIndex].ClipId; return true; }
            enterId = AnimStableId.None; return false;
        }

        private bool TryGetClipDuration(AnimStableId clipId, out double dur)
        {
            if (_lib != null && _lib.TryGetClipIndex(clipId, out int idx)) return TryGetTrackDuration(idx, _dir, out dur);
            dur = 0d; return false;
        }

        private bool TryGetTrackDuration(int clipIdx, out double dur) => TryGetTrackDuration(clipIdx, _dir, out dur);

        private bool TryGetTrackDuration(int clipIdx, AnimDirection8 dir, out double dur)
        {
            if (_lib != null && _lib.TryGetTrackIndex(clipIdx, dir, out int tIdx)) { dur = _lib.Tracks[tIdx].TotalDurationSeconds; return dur > 0d; }
            dur = 0d; return false;
        }

        private AnimActionHandle ClearQueuedCancel() { AnimActionHandle d = _hasQueuedCancel ? _qHandle : AnimActionHandle.Invalid; _hasQueuedCancel = false; _qClipId = AnimStableId.None; _qWindowId = AnimStableId.None; _qHandle = AnimActionHandle.Invalid; return d; }
        private AnimActionHandle AllocHandle(AnimStableId clipId) => new AnimActionHandle(NextNonZero(ref _handleGen), clipId);
        private static uint NextNonZero(ref uint c) { unchecked { c++; if (c == 0u) c = 1u; return c; } }
        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        private static double SanitizeSpeed(double s) => IsFinite(s) && s > 0d ? s : 1d;
    }
}
