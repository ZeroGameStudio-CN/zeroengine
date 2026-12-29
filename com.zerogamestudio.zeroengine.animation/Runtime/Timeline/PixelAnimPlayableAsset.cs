using System;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Timeline
{
    /// <summary>Timeline 像素动画片段配置资产。</summary>
    [Serializable]
    public sealed class PixelAnimPlayableAsset : PlayableAsset, ITimelineClipAsset
    {
        [Header("动作与朝向")]
        [SerializeField, InspectorName("语义动作 ID"), Tooltip("对应 .animlib 中的规范小写 clipId，例如 attack.basic / idle / interact。")]
        private string _clipId = "idle";

        [SerializeField, InspectorName("覆写角色朝向"), Tooltip("勾选后按指定方向采样；不勾选则沿用角色当前逻辑朝向。")]
        private bool _overrideDirection;

        [SerializeField, InspectorName("指定朝向")]
        private AnimDirection8 _direction = AnimDirection8.South;

        [Header("事件控制")]
        [SerializeField, InspectorName("允许触发帧事件"), Tooltip("仅在运行时向前播放触发；EditMode 拖轴与倒拖自动静音防误触。")]
        private bool _emitMarkers = true;

        public ClipCaps clipCaps => ClipCaps.None;

        public string ClipId
        {
            get => _clipId;
            set => _clipId = value ?? string.Empty;
        }

        public bool OverrideDirection
        {
            get => _overrideDirection;
            set => _overrideDirection = value;
        }

        public AnimDirection8 Direction
        {
            get => _direction;
            set => _direction = value;
        }

        public bool EmitMarkers
        {
            get => _emitMarkers;
            set => _emitMarkers = value;
        }

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            var playable = ScriptPlayable<PixelAnimClipBehaviour>.Create(graph);
            PixelAnimClipBehaviour behaviour = playable.GetBehaviour();
            behaviour.ClipId = AnimStableId.From(_clipId);
            behaviour.OverrideDirection = _overrideDirection;
            behaviour.Direction = _direction;
            behaviour.EmitMarkers = _emitMarkers;
            return playable;
        }
    }
}
