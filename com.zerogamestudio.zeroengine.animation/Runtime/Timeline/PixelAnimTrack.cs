using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace ZeroEngine.Animation.Timeline
{
    [TrackColor(0.24f, 0.72f, 0.56f)]
    [TrackClipType(typeof(PixelAnimPlayableAsset))]
    [TrackBindingType(typeof(PixelAnimationPlayerBehaviour))]
    public sealed class PixelAnimTrack : TrackAsset
    {
        public override Playable CreateTrackMixer(PlayableGraph graph, GameObject go, int inputCount)
            => ScriptPlayable<PixelAnimMixerBehaviour>.Create(graph, inputCount);
    }
}
