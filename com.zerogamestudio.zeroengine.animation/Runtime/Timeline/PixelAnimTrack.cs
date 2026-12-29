using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace ZeroEngine.Animation.Timeline
{
    /// <summary>
    /// 绑定到 PixelAnimationPlayerBehaviour 的轻量像素动画轨道（替代绑定 Animator 的传统 AnimationTrack）。
    /// </summary>
    [TrackColor(0.24f, 0.72f, 0.56f)]
    [TrackClipType(typeof(PixelAnimPlayableAsset))]
    [TrackBindingType(typeof(PixelAnimationPlayerBehaviour))]
    public sealed class PixelAnimTrack : TrackAsset
    {
        public override Playable CreateTrackMixer(PlayableGraph graph, GameObject go, int inputCount)
        {
            return ScriptPlayable<PixelAnimMixerBehaviour>.Create(graph, inputCount);
        }
    }
}
