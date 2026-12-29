using System;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    /// <summary>
    /// 零 GC 角色单帧渲染姿态（直接供 URP pixel character renderer features、残影与状态叠加读取）。
    /// </summary>
    public readonly struct PixelFramePose
    {
        public bool IsValid { get; }
        public Texture2D DiffuseTexture { get; }
        public Texture2D NormalTexture { get; }
        public Texture2D EmissionTexture { get; }
        public Texture2D MaskTexture { get; }
        public Rect UvRect { get; }
        public Vector2 PivotNormalized { get; }
        public Vector2 NativePixelSize { get; }
        public float PixelsPerUnit { get; }
        public bool FlipX { get; }
        public bool InvertNormalTangentX { get; }
        public Color Tint { get; }
        public int SortingLayerId { get; }
        public int SortingOrder { get; }
        public AnimSampleResult Sample { get; }

        public PixelFramePose(
            bool isValid,
            Texture2D diffuseTexture,
            Texture2D normalTexture,
            Texture2D emissionTexture,
            Texture2D maskTexture,
            Rect uvRect,
            Vector2 pivotNormalized,
            Vector2 nativePixelSize,
            float pixelsPerUnit,
            bool flipX,
            bool invertNormalTangentX,
            Color tint,
            int sortingLayerId,
            int sortingOrder,
            AnimSampleResult sample)
        {
            IsValid = isValid;
            DiffuseTexture = diffuseTexture;
            NormalTexture = normalTexture;
            EmissionTexture = emissionTexture;
            MaskTexture = maskTexture;
            UvRect = uvRect;
            PivotNormalized = pivotNormalized;
            NativePixelSize = nativePixelSize;
            PixelsPerUnit = pixelsPerUnit;
            FlipX = flipX;
            InvertNormalTangentX = invertNormalTangentX;
            Tint = tint;
            SortingLayerId = sortingLayerId;
            SortingOrder = sortingOrder;
            Sample = sample;
        }
    }

    /// <summary>统一像素帧姿态读取接口（Hero 后端实现，屏蔽 SpriteRenderer 耦合）。</summary>
    public interface IPixelFramePoseSource
    {
        bool TryGetPixelFramePose(out PixelFramePose pose);
    }

    /// <summary>
    /// 业务层统一角色动画驱动窄接口（探索/战斗/演出/AI 仅依赖此契约，未来可扩展 Spine 或 3D PlayableGraph 适配器）。
    /// </summary>
    public interface IActorAnimationDriver
    {
        event Action<AnimActionHandle, AnimEndReason> ActionEnded;
        event Action<AnimMarkerHit> MarkerTriggered;

        AnimSampleResult CurrentSample { get; }
        AnimDirection8 Direction { get; }
        bool HasActiveAction { get; }
        bool HasExternalOverride { get; }

        void SetDirection(AnimDirection8 direction);
        void SetBaseClip(AnimStableId clipId);
        AnimActionHandle PlayAction(AnimStableId clipId, int priority = 0, double speed = 1d, bool allowSamePriorityRestart = true);
        bool RequestActionExit(AnimActionHandle handle);
        AnimActionHandle TryQueueCancelAction(AnimStableId nextClipId, AnimStableId requiredWindowId, int priority = 0, double speed = 1d);
        void CancelAction(AnimEndReason reason = AnimEndReason.Interrupted);
        bool IsWindowActive(AnimStableId windowId);
        bool TryGetSocket(AnimStableId socketId, out AnimSocketSample socket);
        AnimSpeedLease AcquireSpeedLease(double multiplier);
        AnimExternalOverrideLease AcquireExternalOverride(Func<bool> ownerStillAlive = null);
        void SetChannel(AnimStableId channelId, float value);
        float GetChannel(AnimStableId channelId, float defaultValue = 0f);
        void Advance(double deltaSeconds);
        void AdvanceDistance(double distanceMeters);
        void ResetForPool();
        AnimDebugSnapshot GetDebugSnapshot();
    }
}
