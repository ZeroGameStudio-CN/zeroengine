using System;

namespace ZeroEngine.Animation.Core
{
    /// <summary>
    /// 乘性倍速租约（支持顿帧 speed=0 及多来源叠加，带代次防呆）。
    /// </summary>
    public readonly struct AnimSpeedLease : IDisposable
    {
        private readonly LayeredAnimPlayer _owner;
        private readonly uint _ownerGeneration;
        private readonly int _slotIndex;
        private readonly uint _leaseToken;

        internal AnimSpeedLease(LayeredAnimPlayer owner, uint ownerGeneration, int slotIndex, uint leaseToken)
        {
            _owner = owner;
            _ownerGeneration = ownerGeneration;
            _slotIndex = slotIndex;
            _leaseToken = leaseToken;
        }

        public bool IsActive => _owner != null && _owner.IsSpeedLeaseActive(_ownerGeneration, _slotIndex, _leaseToken);

        public void Dispose()
        {
            _owner?.ReleaseSpeedLease(_ownerGeneration, _slotIndex, _leaseToken);
        }
    }

    /// <summary>
    /// 外部演出覆盖租约（Timeline / 过场使用，高于 Action 层，释放即安全归还控制权）。
    /// </summary>
    public readonly struct AnimExternalOverrideLease : IDisposable
    {
        private readonly LayeredAnimPlayer _owner;
        private readonly uint _ownerGeneration;
        private readonly uint _overrideToken;

        internal AnimExternalOverrideLease(LayeredAnimPlayer owner, uint ownerGeneration, uint overrideToken)
        {
            _owner = owner;
            _ownerGeneration = ownerGeneration;
            _overrideToken = overrideToken;
        }

        public bool IsActive => _owner != null && _owner.IsExternalOverrideActive(_ownerGeneration, _overrideToken);

        public AnimSampleResult Sample(AnimStableId clipId, AnimDirection8 direction, double localSeconds)
        {
            return Sample(clipId, direction, localSeconds, emitMarkers: false, markerBuffer: default, out _);
        }

        public AnimSampleResult Sample(
            AnimStableId clipId,
            AnimDirection8 direction,
            double localSeconds,
            bool emitMarkers,
            Span<AnimMarkerHit> markerBuffer,
            out int markerCount)
        {
            if (_owner == null)
            {
                markerCount = 0;
                return AnimSampleResult.Missing(AnimSampleStatus.EmptyLibrary, AnimLayerKind.ExternalOverride, clipId, direction);
            }

            return _owner.SampleExternalOverride(
                _ownerGeneration,
                _overrideToken,
                clipId,
                direction,
                localSeconds,
                emitMarkers,
                markerBuffer,
                out markerCount);
        }

        public void Dispose()
        {
            _owner?.ReleaseExternalOverride(_ownerGeneration, _overrideToken);
        }
    }

    /// <summary>
    /// 纯 C# 确定性三层角色动画播放内核（零 Unity 依赖、零热路径 GC）。
    /// 优先级：ExternalOverrideLease > Action > Base。
    /// </summary>
    public sealed class LayeredAnimPlayer
    {
        private const int MaxSpeedLeases = 16;
        private const int MaxCustomChannels = 16;
        private const double DefaultMaxStepSeconds = 0.25d;

        private enum ClipPhase : byte
        {
            Enter = 0,
            Main = 1,
            Exit = 2
        }

        private struct SpeedSlot
        {
            public uint Token;
            public double Multiplier;
        }

        private struct CustomChannelSlot
        {
            public AnimStableId Id;
            public float Value;
        }

        private readonly SpeedSlot[] _speedLeases = new SpeedSlot[MaxSpeedLeases];
        private readonly CustomChannelSlot[] _customChannels = new CustomChannelSlot[MaxCustomChannels];

        private AnimLibraryDef _library;
        private uint _poolGeneration = 1u;
        private uint _nextActionGeneration = 1u;
        private uint _nextSpeedToken = 1u;
        private uint _nextOverrideToken = 1u;

        // 方向与时钟参数
        private AnimDirection8 _direction = AnimDirection8.South;
        private double _baseSpeed = 1d;
        private double _maxStepSeconds = DefaultMaxStepSeconds;

        // Base 层状态
        private AnimStableId _baseClipId;
        private AnimStableId _baseActiveClipId;
        private ClipPhase _basePhase = ClipPhase.Main;
        private double _baseClock;
        private bool _baseJustEntered;

        // Action 层状态
        private bool _hasAction;
        private AnimActionHandle _actionHandle;
        private AnimStableId _actionClipId;
        private AnimStableId _actionActiveClipId;
        private ClipPhase _actionPhase = ClipPhase.Main;
        private int _actionPriority;
        private double _actionSpeed = 1d;
        private double _actionClock;
        private bool _actionJustEntered;

        // 连段/取消窗口缓冲
        private bool _hasQueuedCancel;
        private AnimStableId _queuedCancelClipId;
        private AnimStableId _queuedCancelWindowId;
        private int _queuedCancelPriority;
        private double _queuedCancelSpeed;
        private AnimActionHandle _queuedCancelHandle;

        // ExternalOverride 层状态（Timeline / 演出）
        private uint _activeOverrideToken;
        private Func<bool> _overrideAliveCheck;
        private AnimStableId _overrideEmittedClipId;
        private double _overrideEmittedPrevTime;
        private bool _overrideHasEmittedPrevTime;
        private AnimSampleResult _overrideSample;

        // Advance 内联延迟回执零 GC 缓冲（支持回调重入切片）
        private readonly AnimActionEndedNotice[] _advanceEndedScratch = new AnimActionEndedNotice[8];
        private int _advanceEndedInUse;

        // 内置高频程序化通道
        private float _channelBlink;
        private float _channelBow;
        private float _channelOpacity = 1f;
        private float _channelFlash;
        private int _customChannelCount;

        // 诊断计数与当前采样缓存
        private int _missingLookupCount;
        private AnimSampleResult _currentSample;

        /// <summary>Action 结束通知（先提交内部状态变更再回调，保证重入调用 PlayAction 安全）。</summary>
        public event Action<AnimActionHandle, AnimEndReason> ActionEnded;

        public AnimLibraryDef Library => _library;
        public AnimDirection8 Direction => _direction;
        public AnimSampleResult CurrentSample
        {
            get
            {
                EnsureExternalOverrideAlive();
                return _currentSample;
            }
        }
        public bool HasActiveAction => _hasAction;
        public bool HasExternalOverride
        {
            get
            {
                EnsureExternalOverrideAlive();
                return _activeOverrideToken != 0u;
            }
        }
        public double MaxStepSeconds
        {
            get => _maxStepSeconds;
            set => _maxStepSeconds = IsFinite(value) && value > 0d ? value : DefaultMaxStepSeconds;
        }

        public double BaseSpeed
        {
            get => _baseSpeed;
            set => _baseSpeed = IsFinite(value) && value >= 0d ? value : 1d;
        }

        public LayeredAnimPlayer(AnimLibraryDef library = null)
        {
            _library = library;
            _currentSample = AnimSampleResult.Missing(
                library == null ? AnimSampleStatus.EmptyLibrary : AnimSampleStatus.MissingClip,
                AnimLayerKind.Base,
                AnimStableId.None,
                _direction);
        }

        public void SetLibrary(AnimLibraryDef library, bool resetState = true)
        {
            _library = library;
            if (resetState)
            {
                ResetForPool();
            }
            else
            {
                RefreshCurrentSample();
            }
        }

        public void SetDirection(AnimDirection8 direction)
        {
            EnsureExternalOverrideAlive();
            if (_direction == direction)
            {
                return;
            }

            _direction = direction;
            if (_activeOverrideToken == 0u)
            {
                RefreshCurrentSample();
            }
        }

        /// <summary>设置 Base 持续态动作，支持相位衔接策略与 EnterClip 过渡。</summary>
        public void SetBaseClip(AnimStableId clipId)
        {
            EnsureExternalOverrideAlive();
            if (_baseClipId == clipId)
            {
                return;
            }

            double prevNormalized = ComputeCurrentNormalized(_baseActiveClipId, _baseClock);
            _baseClipId = clipId;

            if (_library != null && _library.TryGetClip(clipId, out AnimClipDef target))
            {
                if (target.EnterClipId.IsValid && _library.TryGetClip(target.EnterClipId, out _))
                {
                    _baseActiveClipId = target.EnterClipId;
                    _basePhase = ClipPhase.Enter;
                    _baseClock = 0d;
                }
                else
                {
                    _baseActiveClipId = clipId;
                    _basePhase = ClipPhase.Main;
                    if (target.PhaseCarry == AnimPhaseCarryMode.CarryNormalizedPhase
                        && TryGetTrackDuration(target, _direction, out double targetDuration)
                        && targetDuration > 0d)
                    {
                        _baseClock = AnimIntervalSampler.WrapTime(prevNormalized * targetDuration, targetDuration);
                    }
                    else
                    {
                        _baseClock = 0d;
                    }
                }
            }
            else
            {
                _baseActiveClipId = clipId;
                _basePhase = ClipPhase.Main;
                _baseClock = 0d;
            }

            _baseJustEntered = true;
            if (!_hasAction && _activeOverrideToken == 0u)
            {
                RefreshCurrentSample();
            }
        }

        /// <summary>请求在 Action 覆盖层播放一次性动作；若被当前更高优先级动作阻止则返回 Invalid 句柄。</summary>
        public AnimActionHandle PlayAction(
            AnimStableId clipId,
            int priority = 0,
            double speed = 1d,
            bool allowSamePriorityRestart = true)
        {
            EnsureExternalOverrideAlive();
            if (!clipId.IsValid)
            {
                return AnimActionHandle.Invalid;
            }

            if (_hasAction)
            {
                if (priority < _actionPriority || (priority == _actionPriority && !allowSamePriorityRestart))
                {
                    return AnimActionHandle.Invalid;
                }
            }

            double sanitizedSpeed = IsFinite(speed) && speed >= 0d ? speed : 1d;
            AnimActionHandle prevHandle = _hasAction ? _actionHandle : AnimActionHandle.Invalid;
            AnimActionHandle newHandle = AllocateActionHandle(clipId);

            // 先完整提交新动作状态并刷新采样，再派发旧动作与被丢弃缓冲动作的 Interrupted 回调。
            AnimActionHandle droppedQueued = ClearQueuedCancelInternal();
            CommitStartAction(newHandle, clipId, priority, sanitizedSpeed);
            if (_activeOverrideToken == 0u)
            {
                RefreshCurrentSample();
            }

            if (prevHandle.IsValid)
            {
                ActionEnded?.Invoke(prevHandle, AnimEndReason.Interrupted);
            }

            if (droppedQueued.IsValid)
            {
                ActionEnded?.Invoke(droppedQueued, AnimEndReason.Interrupted);
            }

            return newHandle;
        }

        /// <summary>请求当前 HoldLast/Loop Action 播放其 ExitClip 后退出；若无 ExitClip 则立即结束。</summary>
        public bool RequestActionExit(AnimActionHandle handle)
        {
            EnsureExternalOverrideAlive();
            if (!_hasAction || _actionHandle != handle)
            {
                return false;
            }

            if (_library != null
                && _library.TryGetClip(_actionClipId, out AnimClipDef mainClip)
                && mainClip.ExitClipId.IsValid
                && _library.TryGetClip(mainClip.ExitClipId, out _))
            {
                AnimActionHandle droppedQueued = ClearQueuedCancelInternal();
                if (_actionPhase != ClipPhase.Exit)
                {
                    _actionPhase = ClipPhase.Exit;
                    _actionActiveClipId = mainClip.ExitClipId;
                    _actionClock = 0d;
                    _actionJustEntered = true;
                    if (_activeOverrideToken == 0u)
                    {
                        RefreshCurrentSample();
                    }
                }

                if (droppedQueued.IsValid)
                {
                    ActionEnded?.Invoke(droppedQueued, AnimEndReason.Interrupted);
                }

                return true;
            }

            AnimActionHandle ended = _actionHandle;
            AnimActionHandle dropped = ClearQueuedCancelInternal();
            ClearActionSlotInternal();
            if (_activeOverrideToken == 0u)
            {
                RefreshCurrentSample();
            }

            ActionEnded?.Invoke(ended, AnimEndReason.Completed);
            if (dropped.IsValid)
            {
                ActionEnded?.Invoke(dropped, AnimEndReason.Interrupted);
            }

            return true;
        }

        /// <summary>在指定连段取消窗口激活时立即切换（否则缓冲至窗口打开那一刻自动消费）。</summary>
        public AnimActionHandle TryQueueCancelAction(
            AnimStableId nextClipId,
            AnimStableId requiredWindowId,
            int priority = 0,
            double speed = 1d)
        {
            EnsureExternalOverrideAlive();
            if (!_hasAction || !nextClipId.IsValid)
            {
                return PlayAction(nextClipId, priority, speed);
            }

            if (IsWindowActive(requiredWindowId))
            {
                return PlayAction(nextClipId, Math.Max(priority, _actionPriority), speed, allowSamePriorityRestart: true);
            }

            AnimActionHandle superseded = ClearQueuedCancelInternal();
            AnimActionHandle queuedHandle = AllocateActionHandle(nextClipId);
            _hasQueuedCancel = true;
            _queuedCancelClipId = nextClipId;
            _queuedCancelWindowId = requiredWindowId;
            _queuedCancelPriority = Math.Max(priority, _actionPriority);
            _queuedCancelSpeed = IsFinite(speed) && speed >= 0d ? speed : 1d;
            _queuedCancelHandle = queuedHandle;

            if (superseded.IsValid)
            {
                ActionEnded?.Invoke(superseded, AnimEndReason.Interrupted);
            }

            return queuedHandle;
        }

        /// <summary>主动取消当前 Action 并立即以指定原因回执（同时终结任何缓冲中的取消句柄）。</summary>
        public void CancelAction(AnimEndReason reason = AnimEndReason.Interrupted)
        {
            EnsureExternalOverrideAlive();
            if (!_hasAction && !_hasQueuedCancel)
            {
                return;
            }

            AnimActionHandle prev = _hasAction ? _actionHandle : AnimActionHandle.Invalid;
            ClearActionSlotInternal();
            AnimActionHandle droppedQueued = ClearQueuedCancelInternal();
            if (_activeOverrideToken == 0u)
            {
                RefreshCurrentSample();
            }

            if (prev.IsValid)
            {
                ActionEnded?.Invoke(prev, reason);
            }

            if (droppedQueued.IsValid)
            {
                ActionEnded?.Invoke(droppedQueued, reason);
            }
        }

        /// <summary>查询当前激活层的判定窗口是否处于开启状态。</summary>
        public bool IsWindowActive(AnimStableId windowId)
        {
            EnsureExternalOverrideAlive();
            if (_library == null || !windowId.IsValid)
            {
                return false;
            }

            AnimStableId clipId = _activeOverrideToken != 0u
                ? _overrideSample.ClipId
                : (_hasAction ? _actionActiveClipId : _baseActiveClipId);
            double clock = _activeOverrideToken != 0u
                ? _overrideSample.ClipTimeSeconds
                : (_hasAction ? _actionClock : _baseClock);

            return _library.TryGetClip(clipId, out AnimClipDef clip) && clip.IsWindowActive(windowId, clock);
        }

        /// <summary>按时间推进状态机并采集当前步跨越的语义事件标记（回调前保证 CurrentSample 已提交刷新）。</summary>
        public AnimSampleResult Advance(double deltaSeconds, Span<AnimMarkerHit> markerBuffer, out int markerCount)
        {
            int offset = _advanceEndedInUse;
            Span<AnimActionEndedNotice> ended = offset < _advanceEndedScratch.Length
                ? _advanceEndedScratch.AsSpan(offset)
                : Span<AnimActionEndedNotice>.Empty;
            AnimSampleResult sample = AdvanceDeferred(deltaSeconds, markerBuffer, out markerCount, ended, out int endedCount);
            _advanceEndedInUse = offset + endedCount;
            try
            {
                for (int i = 0; i < endedCount; i++)
                {
                    ActionEnded?.Invoke(_advanceEndedScratch[offset + i].Handle, _advanceEndedScratch[offset + i].Reason);
                }
            }
            finally
            {
                _advanceEndedInUse = offset;
            }

            return sample;
        }

        /// <summary>
        /// 延迟派发版时间推进：仅写入 markerBuffer 与 endedBuffer，不直接触发 ActionEnded 事件，
        /// 供宿主严格按「先 MarkerTriggered，后 ActionEnded」的因果顺序派发。
        /// </summary>
        public AnimSampleResult AdvanceDeferred(
            double deltaSeconds,
            Span<AnimMarkerHit> markerBuffer,
            out int markerCount,
            Span<AnimActionEndedNotice> endedBuffer,
            out int endedCount)
        {
            markerCount = 0;
            endedCount = 0;
            EnsureExternalOverrideAlive();
            if (_activeOverrideToken != 0u)
            {
                return _overrideSample;
            }

            double dt = SanitizeDelta(deltaSeconds);
            double effectiveSpeed = GetEffectiveSpeed();
            double scaledDt = dt * effectiveSpeed;

            if (_hasAction)
            {
                AdvanceAction(scaledDt, markerBuffer, ref markerCount, endedBuffer, ref endedCount);
            }
            else
            {
                AdvanceBase(scaledDt, isDistance: false, markerBuffer, ref markerCount);
            }

            RefreshCurrentSample();
            return _currentSample;
        }

        /// <summary>按移动步距（米）推进 Base 层（用于步行/奔跑防滑步）；若处于 Action/Override 层则回退时间零步。</summary>
        public AnimSampleResult AdvanceDistance(double distanceMeters, Span<AnimMarkerHit> markerBuffer, out int markerCount)
        {
            return AdvanceDistanceDeferred(distanceMeters, markerBuffer, out markerCount, default, out _);
        }

        public AnimSampleResult AdvanceDistanceDeferred(
            double distanceMeters,
            Span<AnimMarkerHit> markerBuffer,
            out int markerCount,
            Span<AnimActionEndedNotice> endedBuffer,
            out int endedCount)
        {
            markerCount = 0;
            endedCount = 0;
            EnsureExternalOverrideAlive();
            if (_activeOverrideToken != 0u)
            {
                return _overrideSample;
            }

            if (_hasAction || !IsFinite(distanceMeters) || distanceMeters <= 0d)
            {
                RefreshCurrentSample();
                return _currentSample;
            }

            if (_library != null
                && _library.TryGetClip(_baseActiveClipId, out AnimClipDef clip)
                && clip.MetersPerCycle > 0d
                && TryGetTrackDuration(clip, _direction, out double duration)
                && duration > 0d)
            {
                double equivalentDt = (distanceMeters / clip.MetersPerCycle) * duration;
                double clampedDt = Math.Min(equivalentDt, duration * 2d);
                AdvanceBase(clampedDt, isDistance: true, markerBuffer, ref markerCount);
            }

            RefreshCurrentSample();
            return _currentSample;
        }

        /// <summary>无状态采样：不改动内部时钟，供预览器或单元测试使用。</summary>
        public AnimSampleResult SampleAt(AnimStableId clipId, AnimDirection8 direction, double localSeconds)
        {
            return SampleClipInternal(clipId, direction, localSeconds, AnimLayerKind.Base, countMissing: false);
        }

        /// <summary>查询当前帧上的命名挂点（自动按当前方向 MirrorX 镜像 X 坐标与旋转）。</summary>
        public bool TryGetSocket(AnimStableId socketId, out AnimSocketSample socket)
        {
            EnsureExternalOverrideAlive();
            socket = default;
            if (_library == null || !socketId.IsValid || !_currentSample.IsValidFrame)
            {
                return false;
            }

            if (_currentSample.ClipIndex < 0 || _currentSample.ClipIndex >= _library.Clips.Count)
            {
                return false;
            }

            AnimClipDef clip = _library.GetClip(_currentSample.ClipIndex);
            if (!clip.TryGetTrack(_currentSample.Direction, out AnimDirectionTrackDef track)
                || _currentSample.FrameIndex < 0
                || _currentSample.FrameIndex >= track.Frames.Count)
            {
                return false;
            }

            AnimFrameDef frame = track.GetFrame(_currentSample.FrameIndex);
            if (!frame.TryGetSocket(socketId, out AnimSocketDef def))
            {
                return false;
            }

            bool mirrored = _currentSample.MirrorX;
            socket = new AnimSocketSample(
                def.SocketId,
                mirrored ? -def.X : def.X,
                def.Y,
                mirrored ? -def.RotationDeg : def.RotationDeg,
                mirrored);
            return true;
        }

        /// <summary>申请一个乘性倍速租约（传入 0 即为顿帧）。</summary>
        public AnimSpeedLease AcquireSpeedLease(double multiplier)
        {
            double clamped = IsFinite(multiplier) && multiplier >= 0d ? multiplier : 1d;
            for (int i = 0; i < _speedLeases.Length; i++)
            {
                if (_speedLeases[i].Token == 0u)
                {
                    uint token = NextNonZero(ref _nextSpeedToken);
                    _speedLeases[i] = new SpeedSlot { Token = token, Multiplier = clamped };
                    return new AnimSpeedLease(this, _poolGeneration, i, token);
                }
            }

            throw new InvalidOperationException($"并发倍速租约超过上限 {MaxSpeedLeases}。");
        }

        public double GetEffectiveSpeed()
        {
            double result = _baseSpeed;
            for (int i = 0; i < _speedLeases.Length; i++)
            {
                if (_speedLeases[i].Token != 0u)
                {
                    result *= _speedLeases[i].Multiplier;
                }
            }

            return result;
        }

        /// <summary>申请外部演出覆盖租约（Timeline / 对白 / 技能过场）；支持可选存活探针以应对异步销毁图。</summary>
        public AnimExternalOverrideLease AcquireExternalOverride(Func<bool> ownerStillAlive = null)
        {
            EnsureExternalOverrideAlive();
            if (_activeOverrideToken != 0u)
            {
                throw new InvalidOperationException("外部覆盖租约已被其他演出持有，禁止重叠抢占。");
            }

            uint token = NextNonZero(ref _nextOverrideToken);
            _activeOverrideToken = token;
            _overrideAliveCheck = ownerStillAlive;
            _overrideEmittedClipId = AnimStableId.None;
            _overrideEmittedPrevTime = 0d;
            _overrideHasEmittedPrevTime = false;
            _overrideSample = _currentSample;
            return new AnimExternalOverrideLease(this, _poolGeneration, token);
        }

        public void SetChannel(AnimStableId channelId, float value)
        {
            if (!IsFinite(value) || !channelId.IsValid)
            {
                return;
            }

            if (channelId == AnimKnownIds.ChannelBlink) { _channelBlink = value; return; }
            if (channelId == AnimKnownIds.ChannelBow) { _channelBow = value; return; }
            if (channelId == AnimKnownIds.ChannelOpacity) { _channelOpacity = value; return; }
            if (channelId == AnimKnownIds.ChannelFlash) { _channelFlash = value; return; }

            for (int i = 0; i < _customChannelCount; i++)
            {
                if (_customChannels[i].Id == channelId)
                {
                    _customChannels[i].Value = value;
                    return;
                }
            }

            if (_customChannelCount < MaxCustomChannels)
            {
                _customChannels[_customChannelCount++] = new CustomChannelSlot { Id = channelId, Value = value };
            }
        }

        public float GetChannel(AnimStableId channelId, float defaultValue = 0f)
        {
            if (!channelId.IsValid) return defaultValue;
            if (channelId == AnimKnownIds.ChannelBlink) return _channelBlink;
            if (channelId == AnimKnownIds.ChannelBow) return _channelBow;
            if (channelId == AnimKnownIds.ChannelOpacity) return _channelOpacity;
            if (channelId == AnimKnownIds.ChannelFlash) return _channelFlash;

            for (int i = 0; i < _customChannelCount; i++)
            {
                if (_customChannels[i].Id == channelId)
                {
                    return _customChannels[i].Value;
                }
            }

            return defaultValue;
        }

        /// <summary>对象池回池/角色重建前调用：原子清空所有时钟、朝向、租约、通道并通知未结动作。</summary>
        public void ResetForPool()
        {
            AnimActionHandle pendingAction = _hasAction ? _actionHandle : AnimActionHandle.Invalid;
            AnimActionHandle droppedQueued = ClearQueuedCancelInternal();

            // 先提交完整清理并递增池代次，旧租约与旧回调无法污染新生命期。
            NextNonZero(ref _poolGeneration);
            ClearActionSlotInternal();

            for (int i = 0; i < _speedLeases.Length; i++)
            {
                _speedLeases[i] = default;
            }

            ClearExternalOverrideInternal();

            _direction = AnimDirection8.South;
            _maxStepSeconds = DefaultMaxStepSeconds;
            _baseClipId = AnimStableId.None;
            _baseActiveClipId = AnimStableId.None;
            _basePhase = ClipPhase.Main;
            _baseClock = 0d;
            _baseJustEntered = false;
            _baseSpeed = 1d;

            _channelBlink = 0f;
            _channelBow = 0f;
            _channelOpacity = 1f;
            _channelFlash = 0f;
            Array.Clear(_customChannels, 0, _customChannels.Length);
            _customChannelCount = 0;
            _missingLookupCount = 0;

            _currentSample = AnimSampleResult.Missing(
                _library == null ? AnimSampleStatus.EmptyLibrary : AnimSampleStatus.MissingClip,
                AnimLayerKind.Base,
                AnimStableId.None,
                _direction);

            if (pendingAction.IsValid)
            {
                ActionEnded?.Invoke(pendingAction, AnimEndReason.Reset);
            }

            if (droppedQueued.IsValid)
            {
                ActionEnded?.Invoke(droppedQueued, AnimEndReason.Reset);
            }
        }

        public AnimPlaybackSnapshot CaptureSnapshot()
        {
            EnsureExternalOverrideAlive();
            return new AnimPlaybackSnapshot(
                _direction,
                _baseClipId,
                _baseActiveClipId,
                (byte)_basePhase,
                _baseClock,
                _hasAction,
                _actionClipId,
                _actionActiveClipId,
                (byte)_actionPhase,
                _actionPriority,
                _actionSpeed,
                _actionClock,
                _baseJustEntered,
                _actionJustEntered);
        }

        public void RestoreSnapshot(in AnimPlaybackSnapshot snapshot)
        {
            EnsureExternalOverrideAlive();
            AnimActionHandle prevAction = _hasAction ? _actionHandle : AnimActionHandle.Invalid;
            AnimActionHandle droppedQueued = ClearQueuedCancelInternal();

            _direction = Enum.IsDefined(typeof(AnimDirection8), snapshot.Direction) ? snapshot.Direction : AnimDirection8.South;
            _baseClipId = snapshot.BaseClipId;
            _baseActiveClipId = snapshot.BaseActiveClipId;
            _basePhase = snapshot.BasePhase <= (byte)ClipPhase.Exit ? (ClipPhase)snapshot.BasePhase : ClipPhase.Main;
            _baseClock = IsFinite(snapshot.BaseClockSeconds) && snapshot.BaseClockSeconds >= 0d ? snapshot.BaseClockSeconds : 0d;
            _baseJustEntered = snapshot.BaseJustEntered;

            _hasAction = snapshot.HasAction;
            _actionClipId = snapshot.ActionClipId;
            _actionActiveClipId = snapshot.ActionActiveClipId;
            _actionPhase = snapshot.ActionPhase <= (byte)ClipPhase.Exit ? (ClipPhase)snapshot.ActionPhase : ClipPhase.Main;
            _actionPriority = snapshot.ActionPriority;
            _actionSpeed = IsFinite(snapshot.ActionSpeed) && snapshot.ActionSpeed >= 0d ? snapshot.ActionSpeed : 1d;
            _actionClock = IsFinite(snapshot.ActionClockSeconds) && snapshot.ActionClockSeconds >= 0d ? snapshot.ActionClockSeconds : 0d;
            _actionJustEntered = snapshot.ActionJustEntered;
            _actionHandle = _hasAction ? AllocateActionHandle(_actionClipId) : AnimActionHandle.Invalid;

            if (_activeOverrideToken == 0u)
            {
                RefreshCurrentSample();
            }

            if (prevAction.IsValid)
            {
                ActionEnded?.Invoke(prevAction, AnimEndReason.Reset);
            }

            if (droppedQueued.IsValid)
            {
                ActionEnded?.Invoke(droppedQueued, AnimEndReason.Reset);
            }
        }

        public AnimDebugSnapshot GetDebugSnapshot()
        {
            EnsureExternalOverrideAlive();
            int leaseCount = 0;
            for (int i = 0; i < _speedLeases.Length; i++)
            {
                if (_speedLeases[i].Token != 0u) leaseCount++;
            }

            return new AnimDebugSnapshot(
                _baseClipId,
                _hasAction ? _actionClipId : AnimStableId.None,
                _activeOverrideToken != 0u,
                _currentSample.ActiveLayer,
                _currentSample.Status,
                _currentSample.Direction,
                _currentSample.FrameIndex,
                _currentSample.ClipTimeSeconds,
                GetEffectiveSpeed(),
                leaseCount,
                _missingLookupCount,
                _hasQueuedCancel);
        }

        internal bool IsSpeedLeaseActive(uint ownerGeneration, int slotIndex, uint leaseToken)
        {
            return ownerGeneration == _poolGeneration
                && leaseToken != 0u
                && slotIndex >= 0
                && slotIndex < _speedLeases.Length
                && _speedLeases[slotIndex].Token == leaseToken;
        }

        internal void ReleaseSpeedLease(uint ownerGeneration, int slotIndex, uint leaseToken)
        {
            if (IsSpeedLeaseActive(ownerGeneration, slotIndex, leaseToken))
            {
                _speedLeases[slotIndex] = default;
            }
        }

        internal bool IsExternalOverrideActive(uint ownerGeneration, uint overrideToken)
        {
            EnsureExternalOverrideAlive();
            return ownerGeneration == _poolGeneration && overrideToken != 0u && _activeOverrideToken == overrideToken;
        }

        internal void ReleaseExternalOverride(uint ownerGeneration, uint overrideToken)
        {
            if (ownerGeneration != _poolGeneration || overrideToken == 0u || _activeOverrideToken != overrideToken)
            {
                return;
            }

            ClearExternalOverrideInternal();
            RefreshCurrentSample();
        }

        private void EnsureExternalOverrideAlive()
        {
            if (_activeOverrideToken != 0u && _overrideAliveCheck != null && !_overrideAliveCheck())
            {
                ClearExternalOverrideInternal();
                RefreshCurrentSample();
            }
        }

        private void ClearExternalOverrideInternal()
        {
            _activeOverrideToken = 0u;
            _overrideAliveCheck = null;
            _overrideEmittedClipId = AnimStableId.None;
            _overrideEmittedPrevTime = 0d;
            _overrideHasEmittedPrevTime = false;
        }

        internal AnimSampleResult SampleExternalOverride(
            uint ownerGeneration,
            uint overrideToken,
            AnimStableId clipId,
            AnimDirection8 direction,
            double localSeconds,
            bool emitMarkers,
            Span<AnimMarkerHit> markerBuffer,
            out int markerCount)
        {
            markerCount = 0;
            if (!IsExternalOverrideActive(ownerGeneration, overrideToken))
            {
                return AnimSampleResult.Missing(AnimSampleStatus.EmptyLibrary, AnimLayerKind.ExternalOverride, clipId, direction);
            }

            double safeTime = IsFinite(localSeconds) && localSeconds >= 0d ? localSeconds : 0d;
            AnimSampleResult result = SampleClipInternal(clipId, direction, safeTime, AnimLayerKind.ExternalOverride, countMissing: true);

            if (emitMarkers && _library != null && _library.TryGetClip(clipId, out AnimClipDef clip)
                && TryGetTrackDuration(clip, direction, out double duration) && duration > 0d)
            {
                bool clipChanged = !_overrideHasEmittedPrevTime || _overrideEmittedClipId != clipId;
                double prev = clipChanged ? 0d : _overrideEmittedPrevTime;
                markerCount = AnimIntervalSampler.CollectMarkersInInterval(
                    clip,
                    prev,
                    safeTime,
                    clip.LoopMode,
                    duration,
                    markerBuffer,
                    includeZeroBoundary: clipChanged);

                _overrideEmittedClipId = clipId;
                _overrideEmittedPrevTime = safeTime;
                _overrideHasEmittedPrevTime = true;
            }

            _overrideSample = result;
            _currentSample = result;
            return result;
        }

        private void AdvanceBase(double scaledDt, bool isDistance, Span<AnimMarkerHit> markerBuffer, ref int markerCount)
        {
            if (_library == null || !_library.TryGetClip(_baseActiveClipId, out AnimClipDef clip)
                || !TryGetTrackDuration(clip, _direction, out double duration)
                || duration <= 0d)
            {
                return;
            }

            double prev = _baseClock;
            double next = prev + scaledDt;
            bool includeZero = _baseJustEntered && prev == 0d;
            _baseJustEntered = false;
            AnimLoopMode effectiveLoop = _basePhase == ClipPhase.Enter ? AnimLoopMode.Once : clip.LoopMode;

            if (markerBuffer.Length > markerCount)
            {
                markerCount += AnimIntervalSampler.CollectMarkersInInterval(
                    clip,
                    prev,
                    next,
                    effectiveLoop,
                    duration,
                    markerBuffer.Slice(markerCount),
                    includeZeroBoundary: includeZero);
            }

            if (_basePhase == ClipPhase.Enter)
            {
                if (next >= duration)
                {
                    double overflow = next - duration;
                    _basePhase = ClipPhase.Main;
                    _baseActiveClipId = _baseClipId;
                    _baseClock = 0d;
                    _baseJustEntered = true;
                    if (!isDistance && overflow > 0d)
                    {
                        AdvanceBase(overflow, isDistance: false, markerBuffer, ref markerCount);
                    }
                }
                else
                {
                    _baseClock = next;
                }

                return;
            }

            if (clip.LoopMode == AnimLoopMode.Loop)
            {
                _baseClock = AnimIntervalSampler.WrapTime(next, duration);
            }
            else
            {
                _baseClock = Math.Min(next, duration);
            }
        }

        private void AdvanceAction(
            double scaledDt,
            Span<AnimMarkerHit> markerBuffer,
            ref int markerCount,
            Span<AnimActionEndedNotice> endedBuffer,
            ref int endedCount)
        {
            if (_library == null || !_library.TryGetClip(_actionActiveClipId, out AnimClipDef clip)
                || !TryGetTrackDuration(clip, _direction, out double duration)
                || duration <= 0d)
            {
                AnimActionHandle invalidEnded = _actionHandle;
                ClearActionSlotInternal();
                AnimActionHandle droppedQueued = ClearQueuedCancelInternal();
                RecordEndedNotice(endedBuffer, ref endedCount, invalidEnded, AnimEndReason.Completed);
                if (droppedQueued.IsValid)
                {
                    RecordEndedNotice(endedBuffer, ref endedCount, droppedQueued, AnimEndReason.Interrupted);
                }

                return;
            }

            double prev = _actionClock;
            double next = prev + scaledDt * _actionSpeed;
            bool includeZero = _actionJustEntered && prev == 0d;
            _actionJustEntered = false;
            AnimLoopMode effectiveLoop = _actionPhase == ClipPhase.Main ? clip.LoopMode : AnimLoopMode.Once;

            if (markerBuffer.Length > markerCount)
            {
                markerCount += AnimIntervalSampler.CollectMarkersInInterval(
                    clip,
                    prev,
                    next,
                    effectiveLoop,
                    duration,
                    markerBuffer.Slice(markerCount),
                    includeZeroBoundary: includeZero);
            }

            // 按步进区间重叠检查缓冲的连段取消窗口，防止帧率波动跨过整个窗口漏判。
            if (_hasQueuedCancel && clip.IsWindowOverlapping(_queuedCancelWindowId, prev, next, effectiveLoop, duration))
            {
                AnimActionHandle prevHandle = _actionHandle;
                AnimActionHandle nextHandle = _queuedCancelHandle;
                AnimStableId nextClipId = _queuedCancelClipId;
                int nextPriority = _queuedCancelPriority;
                double nextSpeed = _queuedCancelSpeed;

                ClearQueuedCancelInternal();
                CommitStartAction(nextHandle, nextClipId, nextPriority, nextSpeed);
                RecordEndedNotice(endedBuffer, ref endedCount, prevHandle, AnimEndReason.Interrupted);
                return;
            }

            if (_actionPhase == ClipPhase.Enter)
            {
                if (next >= duration)
                {
                    double overflow = next - duration;
                    _actionPhase = ClipPhase.Main;
                    _actionActiveClipId = _actionClipId;
                    _actionClock = 0d;
                    _actionJustEntered = true;
                    if (overflow > 0d && _actionSpeed > 0d)
                    {
                        AdvanceAction(overflow / _actionSpeed, markerBuffer, ref markerCount, endedBuffer, ref endedCount);
                    }
                }
                else
                {
                    _actionClock = next;
                }

                return;
            }

            if (_actionPhase == ClipPhase.Main)
            {
                if (clip.LoopMode == AnimLoopMode.Loop)
                {
                    _actionClock = AnimIntervalSampler.WrapTime(next, duration);
                    return;
                }

                if (clip.LoopMode == AnimLoopMode.HoldLast)
                {
                    _actionClock = Math.Min(next, duration);
                    return;
                }

                // Once 播完：若有 ExitClip 则顺接 Exit，否则结束 Action。
                if (next >= duration)
                {
                    if (clip.ExitClipId.IsValid && _library.TryGetClip(clip.ExitClipId, out _))
                    {
                        double overflow = next - duration;
                        _actionPhase = ClipPhase.Exit;
                        _actionActiveClipId = clip.ExitClipId;
                        _actionClock = 0d;
                        _actionJustEntered = true;
                        if (overflow > 0d && _actionSpeed > 0d)
                        {
                            AdvanceAction(overflow / _actionSpeed, markerBuffer, ref markerCount, endedBuffer, ref endedCount);
                        }
                    }
                    else
                    {
                        FinishCurrentAction(AnimEndReason.Completed, endedBuffer, ref endedCount);
                    }
                }
                else
                {
                    _actionClock = next;
                }

                return;
            }

            // ClipPhase.Exit
            if (next >= duration)
            {
                FinishCurrentAction(AnimEndReason.Completed, endedBuffer, ref endedCount);
            }
            else
            {
                _actionClock = next;
            }
        }

        private void FinishCurrentAction(AnimEndReason reason, Span<AnimActionEndedNotice> endedBuffer, ref int endedCount)
        {
            AnimActionHandle ended = _actionHandle;
            ClearActionSlotInternal();
            AnimActionHandle droppedQueued = ClearQueuedCancelInternal();
            RecordEndedNotice(endedBuffer, ref endedCount, ended, reason);
            if (droppedQueued.IsValid)
            {
                RecordEndedNotice(endedBuffer, ref endedCount, droppedQueued, AnimEndReason.Interrupted);
            }
        }

        private static void RecordEndedNotice(
            Span<AnimActionEndedNotice> endedBuffer,
            ref int endedCount,
            AnimActionHandle handle,
            AnimEndReason reason)
        {
            if (handle.IsValid && endedCount < endedBuffer.Length)
            {
                endedBuffer[endedCount++] = new AnimActionEndedNotice(handle, reason);
            }
        }

        private void CommitStartAction(AnimActionHandle handle, AnimStableId clipId, int priority, double speed)
        {
            _hasAction = true;
            _actionHandle = handle;
            _actionClipId = clipId;
            _actionPriority = priority;
            _actionSpeed = speed;
            _actionClock = 0d;
            _actionJustEntered = true;

            if (_library != null
                && _library.TryGetClip(clipId, out AnimClipDef mainClip)
                && mainClip.EnterClipId.IsValid
                && _library.TryGetClip(mainClip.EnterClipId, out _))
            {
                _actionPhase = ClipPhase.Enter;
                _actionActiveClipId = mainClip.EnterClipId;
            }
            else
            {
                _actionPhase = ClipPhase.Main;
                _actionActiveClipId = clipId;
            }
        }

        private void ClearActionSlotInternal()
        {
            _hasAction = false;
            _actionHandle = AnimActionHandle.Invalid;
            _actionClipId = AnimStableId.None;
            _actionActiveClipId = AnimStableId.None;
            _actionPhase = ClipPhase.Main;
            _actionPriority = 0;
            _actionSpeed = 1d;
            _actionClock = 0d;
            _actionJustEntered = false;
        }

        private AnimActionHandle ClearQueuedCancelInternal()
        {
            AnimActionHandle dropped = _hasQueuedCancel ? _queuedCancelHandle : AnimActionHandle.Invalid;
            _hasQueuedCancel = false;
            _queuedCancelClipId = AnimStableId.None;
            _queuedCancelWindowId = AnimStableId.None;
            _queuedCancelPriority = 0;
            _queuedCancelSpeed = 1d;
            _queuedCancelHandle = AnimActionHandle.Invalid;
            return dropped;
        }

        private void RefreshCurrentSample()
        {
            EnsureExternalOverrideAlive();
            if (_activeOverrideToken != 0u)
            {
                _currentSample = _overrideSample;
                return;
            }

            if (_hasAction)
            {
                _currentSample = SampleClipInternal(_actionActiveClipId, _direction, _actionClock, AnimLayerKind.Action, countMissing: true);
            }
            else
            {
                _currentSample = SampleClipInternal(_baseActiveClipId, _direction, _baseClock, AnimLayerKind.Base, countMissing: true);
            }
        }

        private AnimSampleResult SampleClipInternal(
            AnimStableId clipId,
            AnimDirection8 direction,
            double localSeconds,
            AnimLayerKind layer,
            bool countMissing)
        {
            if (_library == null)
            {
                if (countMissing) _missingLookupCount++;
                return AnimSampleResult.Missing(AnimSampleStatus.EmptyLibrary, layer, clipId, direction);
            }

            if (!clipId.IsValid || !_library.TryGetClipIndex(clipId, out int clipIndex))
            {
                if (countMissing && clipId.IsValid) _missingLookupCount++;
                return AnimSampleResult.Missing(AnimSampleStatus.MissingClip, layer, clipId, direction);
            }

            AnimClipDef clip = _library.GetClip(clipIndex);
            if (!clip.TryGetTrack(direction, out AnimDirectionTrackDef track) || track.Frames.Count == 0 || track.TotalDurationSeconds <= 0d)
            {
                if (countMissing) _missingLookupCount++;
                return AnimSampleResult.Missing(AnimSampleStatus.MissingDirection, layer, clipId, direction);
            }

            double total = track.TotalDurationSeconds;
            double safeTime = IsFinite(localSeconds) && localSeconds >= 0d ? localSeconds : 0d;
            double resolvedTime = clip.LoopMode == AnimLoopMode.Loop
                ? AnimIntervalSampler.WrapTime(safeTime, total)
                : Math.Min(safeTime, total);

            int frameIndex = track.FindFrameIndex(resolvedTime);
            AnimFrameDef frame = track.GetFrame(frameIndex);
            double normalized = total > 0d ? Math.Min(1d, Math.Max(0d, resolvedTime / total)) : 0d;

            AnimSampleStatus status = clip.IsPlaceholder ? AnimSampleStatus.Placeholder : AnimSampleStatus.Ok;
            float rootDx = track.MirrorX ? -frame.RootDeltaX : frame.RootDeltaX;
            bool hasNormal = _library.Atlas != null && _library.Atlas.HasNormalMap;

            return new AnimSampleResult(
                status,
                layer,
                clip.ClipId,
                clipIndex,
                track.Direction,
                frameIndex,
                frame.CellCol,
                frame.CellRow,
                track.MirrorX,
                track.InvertNormalTangentX,
                normalized,
                resolvedTime,
                rootDx,
                frame.RootDeltaY,
                hasNormal);
        }

        private double ComputeCurrentNormalized(AnimStableId clipId, double clock)
        {
            if (_library == null || !_library.TryGetClip(clipId, out AnimClipDef clip)
                || !TryGetTrackDuration(clip, _direction, out double duration)
                || duration <= 0d)
            {
                return 0d;
            }

            return AnimIntervalSampler.WrapTime(clock, duration) / duration;
        }

        private static bool TryGetTrackDuration(AnimClipDef clip, AnimDirection8 direction, out double duration)
        {
            if (clip != null && clip.TryGetTrack(direction, out AnimDirectionTrackDef track))
            {
                duration = track.TotalDurationSeconds;
                return duration > 0d;
            }

            duration = 0d;
            return false;
        }

        private AnimActionHandle AllocateActionHandle(AnimStableId clipId)
        {
            uint gen = NextNonZero(ref _nextActionGeneration);
            return new AnimActionHandle(gen, clipId);
        }

        private double SanitizeDelta(double dt)
        {
            if (!IsFinite(dt) || dt <= 0d)
            {
                return 0d;
            }

            return dt > _maxStepSeconds ? _maxStepSeconds : dt;
        }

        private static uint NextNonZero(ref uint counter)
        {
            unchecked
            {
                counter++;
                if (counter == 0u) counter = 1u;
                return counter;
            }
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
