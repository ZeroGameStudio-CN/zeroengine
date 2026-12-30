using System;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Timeline
{
    [Serializable]
    public sealed class PixelAnimPlayableAsset : PlayableAsset, ITimelineClipAsset
    {
        [SerializeField, InspectorName("语义动作 ID")] private string _clipId = "idle";
        [SerializeField, InspectorName("覆写角色朝向")] private bool _overrideDirection;
        [SerializeField, InspectorName("指定朝向")] private AnimDirection8 _direction = AnimDirection8.South;
        [SerializeField, InspectorName("允许触发帧事件")] private bool _emitMarkers = true;

        public ClipCaps clipCaps => ClipCaps.None;
        public string ClipId { get => _clipId; set => _clipId = value ?? string.Empty; }
        public bool OverrideDirection { get => _overrideDirection; set => _overrideDirection = value; }
        public AnimDirection8 Direction { get => _direction; set => _direction = value; }
        public bool EmitMarkers { get => _emitMarkers; set => _emitMarkers = value; }

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            var playable = ScriptPlayable<PixelAnimClipBehaviour>.Create(graph);
            PixelAnimClipBehaviour b = playable.GetBehaviour();
            b.ClipId = AnimStableId.From(_clipId); b.OverrideDirection = _overrideDirection; b.Direction = _direction; b.EmitMarkers = _emitMarkers;
            return playable;
        }
    }
}
