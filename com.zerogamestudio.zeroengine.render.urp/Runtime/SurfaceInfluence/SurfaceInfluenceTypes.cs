using System;
using UnityEngine;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Resolved world-space landmark anchor fed into <see cref="SurfaceInfluenceMap.Bake"/>.
    /// </summary>
    public readonly struct SurfaceInfluenceAnchor
    {
        public readonly string AnchorId;
        public readonly string AnchorTag;
        public readonly Vector3 WorldPosition;

        public SurfaceInfluenceAnchor(string anchorId, string anchorTag, Vector3 worldPosition)
        {
            AnchorId = anchorId ?? string.Empty;
            AnchorTag = anchorTag ?? string.Empty;
            WorldPosition = worldPosition;
        }
    }

    /// <summary>
    /// Tag-matched rule describing how anchors with <see cref="anchorTag"/> affect a ground surface
    /// (contact AO, snow/petal coverage removal or addition, and two-lobe HDR bounce lighting).
    /// </summary>
    [Serializable]
    public struct SurfaceInfluenceRule
    {
        public string anchorTag;

        [Header("Contact AO")]
        [Range(0f, 1f)] public float contactAO;
        public Vector2 aoOffsetXZ;
        public Vector2 aoRadiusXZ;

        [Header("Coverage Removal / Melt (Smooth Union)")]
        [Range(0f, 1.5f)] public float coverageRemoval;
        public Vector2 removalOffsetXZ;
        public Vector2 removalRadiusXZ;

        [Header("Coverage Addition / Pile-up")]
        [Range(0f, 1.5f)] public float coverageAddition;
        public Vector2 additionOffsetXZ;
        public Vector2 additionRadiusXZ;

        [Header("Inner Bounce Light Pool")]
        [ColorUsage(false, true)] public Color innerBounceColor;
        [Range(0f, 2f)] public float innerBounceIntensity;
        public Vector2 innerBounceOffsetXZ;
        public Vector2 innerBounceRadiusXZ;

        [Header("Outer Directional Bounce Glow")]
        [ColorUsage(false, true)] public Color outerBounceColor;
        [Range(0f, 2f)] public float outerBounceIntensity;
        public Vector2 outerBounceOffsetXZ;
        public Vector2 outerBounceRadiusXZ;
    }

    /// <summary>
    /// Direct surface-influence emitter used for both static theme spots and dynamically placed decorations.
    /// Coordinates are interpreted as room-local XZ or world XZ depending on the list passed to
    /// <see cref="SurfaceInfluenceMap.Bake"/>.
    /// </summary>
    [Serializable]
    public struct SurfaceInfluenceEmitter
    {
        public string emitterId;
        public Vector2 positionXZ;

        [Header("Contact AO")]
        [Range(0f, 1f)] public float contactAO;
        public Vector2 aoRadiusXZ;

        [Header("Coverage Removal / Melt")]
        [Range(0f, 1.5f)] public float coverageRemoval;
        public Vector2 removalRadiusXZ;

        [Header("Coverage Addition")]
        [Range(0f, 1.5f)] public float coverageAddition;
        public Vector2 additionRadiusXZ;

        [Header("Bounce Light Pool")]
        [ColorUsage(false, true)] public Color bounceColor;
        [Range(0f, 2f)] public float bounceIntensity;
        public Vector2 bounceRadiusXZ;

        public SurfaceInfluenceEmitter WithPositionXZ(Vector2 newPositionXZ)
        {
            var copy = this;
            copy.positionXZ = newPositionXZ;
            return copy;
        }
    }

    /// <summary>
    /// Resolution, smooth-union, and optional walkway compaction parameters for <see cref="SurfaceInfluenceMap"/>.
    /// </summary>
    [Serializable]
    public struct SurfaceInfluenceBakeSettings
    {
        [Range(64, 512)] public int textureWidth;
        [Range(32, 256)] public int textureHeight;
        [Range(0.02f, 0.8f)] public float removalSmoothUnionK;

        public bool enableBackWalkwayLipAO;
        public float backWalkwayLipLocalZ;
        [Range(0f, 0.5f)] public float backWalkwayLipAOStrength;

        public bool enableWalkLaneCompaction;
        public float walkLaneCenterLocalZ;
        public float walkLaneHalfWidth;

        public static SurfaceInfluenceBakeSettings Default => new SurfaceInfluenceBakeSettings
        {
            textureWidth = 256,
            textureHeight = 96,
            removalSmoothUnionK = 0.24f,
            enableBackWalkwayLipAO = false,
            backWalkwayLipLocalZ = 1.95f,
            backWalkwayLipAOStrength = 0.16f,
            enableWalkLaneCompaction = false,
            walkLaneCenterLocalZ = -0.35f,
            walkLaneHalfWidth = 1.65f
        };

        public int ClampedWidth => Mathf.Clamp(textureWidth > 0 ? textureWidth : 256, 64, 512);
        public int ClampedHeight => Mathf.Clamp(textureHeight > 0 ? textureHeight : 96, 32, 256);
        public float ClampedSmoothUnionK => Mathf.Clamp(removalSmoothUnionK > 0f ? removalSmoothUnionK : 0.24f, 0.02f, 0.8f);
        public float ClampedWalkLaneHalfWidth => Mathf.Max(0.25f, walkLaneHalfWidth > 0f ? walkLaneHalfWidth : 1.65f);
    }
}
