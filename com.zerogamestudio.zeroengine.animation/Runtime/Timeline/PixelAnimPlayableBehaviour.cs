using System;
using UnityEngine;
using UnityEngine.Playables;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Timeline
{
    /// <summary>像素动画 Timeline 轨道混合行为：持有唯一 ExternalOverrideLease，确定性归还控制权，倒拖自动静音。</summary>
    public sealed class PixelAnimMixerBehaviour : PlayableBehaviour
    {
        private readonly AnimMarkerHit[] _markerScratch = new AnimMarkerHit[16];
        private readonly Func<bool> _graphAlivePredicate;
        private PlayableGraph _boundGraph;
        private PixelAnimationPlayerBehaviour _boundTarget;
        private AnimExternalOverrideLease _overrideLease;
        private bool _hasLastSample;
        private double _lastSampleTime;
        private AnimStableId _lastSampleClip;

        public PixelAnimMixerBehaviour() => _graphAlivePredicate = () => _boundGraph.IsValid();

        public override void ProcessFrame(Playable playable, FrameData info, object playerData)
        {
            var target = playerData as PixelAnimationPlayerBehaviour;
            if (!ReferenceEquals(target, _boundTarget)) { ReleaseLease(); _boundTarget = target; }
            if (_boundTarget == null) return;

            int bestIndex = -1; float bestWeight = 0f;
            for (int i = 0, n = playable.GetInputCount(); i < n; i++)
            {
                float w = playable.GetInputWeight(i);
                if (w > bestWeight) { bestWeight = w; bestIndex = i; }
            }
            if (bestIndex < 0 || bestWeight <= 0f) { ReleaseLease(); return; }

            var clipPlayable = (ScriptPlayable<PixelAnimClipBehaviour>)playable.GetInput(bestIndex);
            PixelAnimClipBehaviour clipData = clipPlayable.GetBehaviour();
            if (clipData == null || !clipData.ClipId.IsValid) { ReleaseLease(); return; }

            if (!_overrideLease.IsActive)
            {
                if (_boundTarget.HasExternalOverride) return;
                _boundGraph = playable.GetGraph();
                _overrideLease = _boundTarget.AcquireExternalOverride(_graphAlivePredicate);
            }

            double localSec = clipPlayable.GetTime();
            AnimDirection8 dir = clipData.OverrideDirection ? clipData.Direction : _boundTarget.Direction;
            bool forwardPlay = info.evaluationType == FrameData.EvaluationType.Playback && info.effectiveSpeed > 0f;
            bool forwardEval = info.evaluationType == FrameData.EvaluationType.Evaluate && (!_hasLastSample || _lastSampleClip != clipData.ClipId || localSec > _lastSampleTime + 1e-6d);
            bool emit = clipData.EmitMarkers && Application.isPlaying && (forwardPlay || forwardEval);
            _hasLastSample = true; _lastSampleTime = localSec; _lastSampleClip = clipData.ClipId;

            _overrideLease.Sample(clipData.ClipId, dir, localSec, emit, _markerScratch, out int count);
            if (count > 0) _boundTarget.DispatchExternalMarkers(new ReadOnlySpan<AnimMarkerHit>(_markerScratch, 0, count));
        }

        public override void OnBehaviourPause(Playable playable, FrameData info) => ReleaseLease();
        public override void OnGraphStop(Playable playable) { ReleaseLease(); _boundTarget = null; }
        public override void OnPlayableDestroy(Playable playable) { ReleaseLease(); _boundTarget = null; }

        private void ReleaseLease()
        {
            if (_overrideLease.IsActive) _overrideLease.Dispose();
            _overrideLease = default; _hasLastSample = false; _lastSampleTime = 0d; _lastSampleClip = AnimStableId.None;
        }
    }

    public sealed class PixelAnimClipBehaviour : PlayableBehaviour
    {
        public AnimStableId ClipId { get; set; }
        public bool OverrideDirection { get; set; }
        public AnimDirection8 Direction { get; set; }
        public bool EmitMarkers { get; set; }
    }
}
