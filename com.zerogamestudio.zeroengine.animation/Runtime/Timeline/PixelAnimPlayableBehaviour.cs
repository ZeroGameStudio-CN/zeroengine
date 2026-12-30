using System;
using UnityEngine;
using UnityEngine.Playables;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Timeline
{
    /// <summary>
    /// 像素动画 Timeline 轨道混合行为：
    /// 持有唯一 ExternalOverrideLease，在 OnBehaviourPause / OnPlayableDestroy / OnGraphStop 确定性归还控制权，
    /// 消除 [DefaultExecutionOrder] LateUpdate 强盖 Sprite 与倒拖/暂停重复触发事件的隐患。
    /// </summary>
    public sealed class PixelAnimMixerBehaviour : PlayableBehaviour
    {
        private const int MarkerScratchCapacity = 16;

        private readonly AnimMarkerHit[] _markerScratch = new AnimMarkerHit[MarkerScratchCapacity];
        private readonly Func<bool> _graphAlivePredicate;
        private PlayableGraph _boundGraph;
        private PixelAnimationPlayerBehaviour _boundTarget;
        private AnimExternalOverrideLease _overrideLease;
        private bool _hasLastSample;
        private double _lastSampleTime;
        private AnimStableId _lastSampleClip;

        public PixelAnimMixerBehaviour()
        {
            _graphAlivePredicate = IsBoundGraphAlive;
        }

        private bool IsBoundGraphAlive() => _boundGraph.IsValid();

        public override void ProcessFrame(Playable playable, FrameData info, object playerData)
        {
            var target = playerData as PixelAnimationPlayerBehaviour;
            if (!ReferenceEquals(target, _boundTarget))
            {
                ReleaseLease();
                _boundTarget = target;
            }

            if (_boundTarget == null)
            {
                return;
            }

            int inputCount = playable.GetInputCount();
            int bestIndex = -1;
            float bestWeight = 0f;

            for (int i = 0; i < inputCount; i++)
            {
                float weight = playable.GetInputWeight(i);
                if (weight > bestWeight)
                {
                    bestWeight = weight;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0 || bestWeight <= 0f)
            {
                ReleaseLease();
                return;
            }

            var clipPlayable = (ScriptPlayable<PixelAnimClipBehaviour>)playable.GetInput(bestIndex);
            PixelAnimClipBehaviour clipData = clipPlayable.GetBehaviour();
            if (clipData == null || !clipData.ClipId.IsValid)
            {
                ReleaseLease();
                return;
            }

            if (!_overrideLease.IsActive)
            {
                if (_boundTarget.HasExternalOverride)
                {
                    // 外部已被另一独立轨道持有时保持安全拒绝，不破坏原所有者。
                    return;
                }

                _boundGraph = playable.GetGraph();
                _overrideLease = _boundTarget.AcquireExternalOverride(_graphAlivePredicate);
            }

            double localSeconds = clipPlayable.GetTime();
            AnimDirection8 direction = clipData.OverrideDirection ? clipData.Direction : _boundTarget.Direction;
            bool forwardPlayback = info.evaluationType == FrameData.EvaluationType.Playback && info.effectiveSpeed > 0f;
            bool forwardManualEvaluate = info.evaluationType == FrameData.EvaluationType.Evaluate
                && (!_hasLastSample || _lastSampleClip != clipData.ClipId || localSeconds > _lastSampleTime + 1e-6d);
            bool emitMarkers = clipData.EmitMarkers && Application.isPlaying && (forwardPlayback || forwardManualEvaluate);
            _hasLastSample = true;
            _lastSampleTime = localSeconds;
            _lastSampleClip = clipData.ClipId;

            _overrideLease.Sample(
                clipData.ClipId,
                direction,
                localSeconds,
                emitMarkers,
                _markerScratch,
                out int markerCount);

            if (markerCount > 0)
            {
                _boundTarget.DispatchExternalMarkers(new ReadOnlySpan<AnimMarkerHit>(_markerScratch, 0, markerCount));
            }
        }

        public override void OnBehaviourPause(Playable playable, FrameData info)
        {
            ReleaseLease();
        }

        public override void OnGraphStop(Playable playable)
        {
            ReleaseLease();
            _boundTarget = null;
        }

        public override void OnPlayableDestroy(Playable playable)
        {
            ReleaseLease();
            _boundTarget = null;
        }

        private void ReleaseLease()
        {
            if (_overrideLease.IsActive)
            {
                _overrideLease.Dispose();
            }

            _overrideLease = default;
            _hasLastSample = false;
            _lastSampleTime = 0d;
            _lastSampleClip = AnimStableId.None;
        }
    }

    /// <summary>单段 Timeline 像素动画片段的运行时参数。</summary>
    public sealed class PixelAnimClipBehaviour : PlayableBehaviour
    {
        public AnimStableId ClipId { get; set; }
        public bool OverrideDirection { get; set; }
        public AnimDirection8 Direction { get; set; }
        public bool EmitMarkers { get; set; }
    }
}
