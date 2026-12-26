using System;
using UnityEngine;

namespace ZeroEngine.Render
{
    public enum BloodFootstepKind : byte
    {
        Walk = 0,
        Sprint = 1,
        Land = 2,
        Jump = 3
    }

    public readonly struct BloodFootstepAudioCue
    {
        public bool PlayBloodClip { get; }
        public bool SuppressDryTerrainAudio { get; }
        public bool IsWetBlood { get; }
        public int StickyStepIndex { get; }
        public int StepSequence { get; }
        public float Pitch { get; }
        public float Volume { get; }

        public BloodFootstepAudioCue(
            bool playBloodClip,
            bool suppressDryTerrainAudio,
            bool isWetBlood,
            int stickyStepIndex,
            int stepSequence,
            float pitch,
            float volume)
        {
            PlayBloodClip = playBloodClip;
            SuppressDryTerrainAudio = suppressDryTerrainAudio;
            IsWetBlood = isWetBlood;
            StickyStepIndex = stickyStepIndex;
            StepSequence = stepSequence;
            Pitch = pitch;
            Volume = volume;
        }
    }

    /// <summary>
    /// Reusable visual and behavioral profile for any 16-PPU pixel fluid (blood, ink, robot oil, slime, acid).
    /// Drives 3D airborne droplets, wall/floor impact decals, body stains, wet footprints, and footstep audio.
    /// </summary>
    public readonly struct BloodFluidProfile : IEquatable<BloodFluidProfile>
    {
        public byte Id { get; }
        /// <summary>RGB pigment multiplier in PixelBlood16/BloodDecal shaders; A > 0.5 obeys global InkBlack palette.</summary>
        public Color PigmentColor { get; }
        /// <summary>Body-surface tint passed into SurfaceBlood shader.</summary>
        public Color StainColor { get; }
        public bool RespectsInkPalette => PigmentColor.a > 0.5f;
        public float GravityRunSpeed { get; }
        public int FootprintSteps { get; }
        public float FootprintLifeSeconds { get; }
        public bool AllowBodyStain { get; }
        public bool AllowLensOverlay { get; }
        public bool EnableFootstepAudio { get; }

        public BloodFluidProfile(
            byte id,
            Color pigmentColor,
            Color stainColor,
            bool respectsInkPalette = true,
            float gravityRunSpeed = 1f,
            int footprintSteps = 4,
            float footprintLifeSeconds = 3.5f,
            bool allowBodyStain = true,
            bool allowLensOverlay = true,
            bool enableFootstepAudio = true)
        {
            Id = id;
            PigmentColor = new Color(
                Mathf.Clamp01(pigmentColor.r),
                Mathf.Clamp01(pigmentColor.g),
                Mathf.Clamp01(pigmentColor.b),
                respectsInkPalette ? 1f : 0f);
            StainColor = new Color(
                Mathf.Clamp01(stainColor.r),
                Mathf.Clamp01(stainColor.g),
                Mathf.Clamp01(stainColor.b),
                1f);
            GravityRunSpeed = Mathf.Clamp(float.IsFinite(gravityRunSpeed) ? gravityRunSpeed : 1f, 0.25f, 2f);
            FootprintSteps = Mathf.Clamp(footprintSteps, 0, 8);
            FootprintLifeSeconds = Mathf.Clamp(float.IsFinite(footprintLifeSeconds) ? footprintLifeSeconds : 3.5f, 0.5f, 12f);
            AllowBodyStain = allowBodyStain;
            AllowLensOverlay = allowLensOverlay;
            EnableFootstepAudio = enableFootstepAudio;
        }

        /// <summary>Calibrated arterial red blood (automatically remaps to InkBlack when UseInkPalette is active).</summary>
        public static readonly BloodFluidProfile Blood = new(
            id: 0,
            pigmentColor: new Color(1.0f, 0.012f, 0.016f, 1f),
            stainColor: new Color(0.90f, 0.012f, 0.032f, 1f),
            respectsInkPalette: true,
            gravityRunSpeed: 1.0f,
            footprintSteps: 4,
            footprintLifeSeconds: 3.5f,
            allowBodyStain: true,
            allowLensOverlay: true,
            enableFootstepAudio: true);

        /// <summary>Calibrated viscous golden-amber robot/hydraulic oil (immune to gore InkBlack remapping, no red lens blood).</summary>
        public static readonly BloodFluidProfile Oil = new(
            id: 1,
            pigmentColor: new Color(1.0f, 0.48f, 0.02f, 0f),
            stainColor: new Color(0.95f, 0.50f, 0.04f, 1f),
            respectsInkPalette: false,
            gravityRunSpeed: 0.72f,
            footprintSteps: 4,
            footprintLifeSeconds: 3.5f,
            allowBodyStain: true,
            allowLensOverlay: false,
            enableFootstepAudio: true);

        public static BloodFluidProfile ResolveBuiltIn(byte id) => id == Oil.Id ? Oil : Blood;

        public Color ResolveShaderPigment() => Id == 0 && PigmentColor.r <= 0f && PigmentColor.g <= 0f && PigmentColor.b <= 0f
            ? Blood.PigmentColor
            : PigmentColor;

        public Color ResolveStainColor(Func<Color, Color> goreRemap)
        {
            Color c = (Id == 0 && StainColor.r <= 0f && StainColor.g <= 0f && StainColor.b <= 0f) ? Blood.StainColor : StainColor;
            return RespectsInkPalette && goreRemap != null ? goreRemap(c) : c;
        }

        public bool Equals(BloodFluidProfile other) =>
            Id == other.Id && PigmentColor == other.PigmentColor && StainColor == other.StainColor;
        public override bool Equals(object obj) => obj is BloodFluidProfile other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Id, PigmentColor, StainColor);
    }
}
