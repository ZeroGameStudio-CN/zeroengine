using System;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    /// <summary>统一调色板换色模式契约（供 ZE 通用着色器与项目自定义着色器共享语义）。</summary>
    public enum AnimPaletteMode : byte
    {
        Disabled = 0,
        IndexedR8 = 1,
        GradientLuminance = 2
    }

    /// <summary>零 GC 程序化像素表现层（挤压拉伸、像素对齐受击震动、受击闪白、调色板行号）。</summary>
    public readonly struct PixelJuiceState
    {
        public static readonly PixelJuiceState Identity = new PixelJuiceState(Vector2.one, Vector2.zero, 0f, -1f);

        public readonly Vector2 ScaleMultiplier;
        public readonly Vector2 PixelOffset;
        public readonly float FlashAmount;
        public readonly float PaletteRow;

        public bool HasPaletteRow => PaletteRow >= 0f;

        public PixelJuiceState(Vector2 scaleMultiplier, Vector2 pixelOffset, float flashAmount, float paletteRow = -1f)
        {
            ScaleMultiplier = scaleMultiplier;
            PixelOffset = pixelOffset;
            FlashAmount = flashAmount;
            PaletteRow = paletteRow;
        }
    }

    /// <summary>零 GC 逐帧渲染姿态快照（直接对接 URP 渲染特性、法线/自发光/遮罩贴图、调色板换色与像素 Juice）。</summary>
    public readonly struct PixelFramePose
    {
        public readonly bool IsValid;
        public readonly Texture2D DiffuseTexture;
        public readonly Texture2D NormalTexture;
        public readonly Texture2D EmissionTexture;
        public readonly Texture2D MaskTexture;
        public readonly Texture2D PaletteLutTexture;
        public readonly Rect UvRect;
        public readonly Vector2 PivotNormalized;
        public readonly Vector2 NativePixelSize;
        public readonly float PixelsPerUnit;
        public readonly bool FlipX;
        public readonly bool InvertNormalTangentX;
        public readonly Color Tint;
        public readonly int SortingLayerId;
        public readonly int SortingOrder;
        public readonly PixelJuiceState Juice;
        public readonly AnimSampleResult Sample;

        public PixelFramePose(
            bool isValid, Texture2D diffuse, Texture2D normal, Texture2D emission, Texture2D mask,
            Rect uvRect, Vector2 pivot, Vector2 nativeSize, float ppu, bool flipX, bool invertNormalX,
            Color tint, int sortingLayerId, int sortingOrder, AnimSampleResult sample,
            Texture2D paletteLut = null, PixelJuiceState? juice = null)
        {
            IsValid = isValid; DiffuseTexture = diffuse; NormalTexture = normal; EmissionTexture = emission;
            MaskTexture = mask; PaletteLutTexture = paletteLut; UvRect = uvRect; PivotNormalized = pivot;
            NativePixelSize = nativeSize; PixelsPerUnit = ppu; FlipX = flipX; InvertNormalTangentX = invertNormalX;
            Tint = tint; SortingLayerId = sortingLayerId; SortingOrder = sortingOrder; Sample = sample;
            Juice = juice ?? PixelJuiceState.Identity;
        }
    }

    public interface IPixelFramePoseSource
    {
        bool TryGetPixelFramePose(out PixelFramePose pose);
    }

    /// <summary>业务层与具体动画后端（逐帧 / 骨骼 / Spine）解耦的统一驱动契约。</summary>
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
        float EvaluateCurve(AnimStableId curveId, float fallback = 0f);
        int GetCurrentFrameBoxes(Span<AnimBoxBlob> buffer);
        void Advance(double deltaSeconds);
        void AdvanceDistance(double distanceMeters);
        void AdvanceDistance(double distanceMeters, double fallbackDeltaSeconds);
        void ResetForPool();
        AnimDebugSnapshot GetDebugSnapshot();
    }
}
