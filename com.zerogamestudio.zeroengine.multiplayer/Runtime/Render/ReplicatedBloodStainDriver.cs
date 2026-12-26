#if ZE_MULTIPLAYER_HAS_RENDER_VISUALS
using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Render;

namespace ZeroEngine.Multiplayer.Render
{
    /// <summary>
    /// Retention and reconstruction recipe for <see cref="ReplicatedBloodStainDriver"/>.
    /// </summary>
    public readonly struct BloodStainRecipeConfig
    {
        public float HoldSeconds { get; }
        public float FadeSeconds { get; }
        public bool DoubleDepositForFullCoverage { get; }
        public bool EnableWorldDrips { get; }

        public BloodStainRecipeConfig(
            float holdSeconds,
            float fadeSeconds,
            bool doubleDepositForFullCoverage = true,
            bool enableWorldDrips = true)
        {
            HoldSeconds = holdSeconds;
            FadeSeconds = fadeSeconds;
            DoubleDepositForFullCoverage = doubleDepositForFullCoverage;
            EnableWorldDrips = enableWorldDrips;
        }

        public static readonly BloodStainRecipeConfig DefaultActor = new(3f, 5f, doubleDepositForFullCoverage: true, enableWorldDrips: true);
        public static readonly BloodStainRecipeConfig PlayerActor = new(18f, 10f, doubleDepositForFullCoverage: true, enableWorldDrips: true);

        public static BloodStainRecipeConfig ResolveDefault(byte recipeId) => recipeId switch
        {
            ReplicatedBloodStainState.RecipePlayer => PlayerActor,
            ReplicatedBloodStainState.RecipeFullCoverage => new BloodStainRecipeConfig(18f, 10f, true, true),
            _ => DefaultActor
        };
    }

    /// <summary>
    /// Reconstructs and renders <see cref="BloodSurface"/> ("浴血" / actor body blood stains) on any
    /// replicated actor's <see cref="Renderer"/> list from compact 12-byte <see cref="ReplicatedBloodStainState"/>.
    /// Guarantees immediate GPU mask upload (<see cref="BloodSurface.FlushPending"/>) before first render,
    /// deterministic tier preservation, local decay, and local body drips without per-frame network traffic.
    /// </summary>
    public sealed class ReplicatedBloodStainDriver : IDisposable
    {
        private const float DripMinIntensity = 0.42f;
        private readonly Func<BloodVisualContext> _getContext;
        private readonly Func<byte, BloodFluidProfile> _resolveFluid;
        private readonly Func<byte, BloodStainRecipeConfig> _resolveRecipe;
        private readonly Func<Color, Color> _goreRemap;

        private BloodVisualResources _boundResources;
        private BloodSurface _surface;
        private ReplicatedBloodStainState _appliedState;
        private BloodFluidProfile _activeFluid = BloodFluidProfile.Blood;
        private BloodStainRecipeConfig _activeRecipe = BloodStainRecipeConfig.DefaultActor;
        private uint _surfaceSeed;
        private float _dripTimer;
        private uint _dripSequence;
        private bool _hasState;
        private bool _disposed;

        public ReplicatedBloodStainDriver(
            Func<BloodVisualContext> getContext,
            Func<byte, BloodFluidProfile> resolveFluid = null,
            Func<byte, BloodStainRecipeConfig> resolveRecipe = null,
            Func<Color, Color> goreRemap = null)
        {
            _getContext = getContext ?? throw new ArgumentNullException(nameof(getContext));
            _resolveFluid = resolveFluid ?? DefaultResolveFluid;
            _resolveRecipe = resolveRecipe ?? BloodStainRecipeConfig.ResolveDefault;
            _goreRemap = goreRemap;
        }

        public bool HasActiveStain => _hasState && _surface != null && _surface.Intensity > 0f;
        public float Intensity => _surface?.Intensity ?? 0f;
        public int Tier => _surface?.Tier ?? 0;
        public ReplicatedBloodStainState AppliedState => _appliedState;

        /// <summary>
        /// Applies a replicated 12-byte blood stain state, reconstructing the mask deterministically
        /// and advancing elapsed presentation clock time so late-joiners match host decay timing.
        /// </summary>
        public void ApplyState(in ReplicatedBloodStainState state, uint currentClockMs)
        {
            if (_disposed) return;

            if (!state.IsActive)
            {
                Clear();
                return;
            }

            BloodVisualContext ctx = _getContext();
            if (ctx == null || ctx.IsDisposed || ctx.Resources == null)
                return;

            BloodFluidProfile fluid = _resolveFluid(state.FluidId);
            BloodStainRecipeConfig recipe = _resolveRecipe(state.RecipeId);
            uint seed = state.PatternSeed == 0u ? 1u : state.PatternSeed;

            float elapsedSeconds = 0f;
            if (currentClockMs >= state.LastDepositClockMs)
                elapsedSeconds = (currentClockMs - state.LastDepositClockMs) * 0.001f;

            if (elapsedSeconds >= recipe.HoldSeconds + recipe.FadeSeconds)
            {
                Clear();
                return;
            }

            EnsureSurface(ctx.Resources, seed);
            _surface.ConfigureRetention(recipe.HoldSeconds, recipe.FadeSeconds);
            _surface.Bind();

            float targetLoad = state.Load;
            // Re-seed surface cleanly when seed changed, load decreased, or this is a baseline jump.
            bool needsRebuild = !_hasState ||
                                _surfaceSeed != seed ||
                                targetLoad < _surface.Intensity - 0.005f ||
                                _appliedState.LastDepositClockMs != state.LastDepositClockMs ||
                                _appliedState.FluidId != state.FluidId ||
                                _appliedState.RecipeId != state.RecipeId;

            if (needsRebuild)
            {
                // Recreate with exact patternSeed so ResetForPool's splashSequence increment never perturbs baseline determinism.
                _surface.Dispose();
                _surface = new BloodSurface(ctx.Resources, seed);
                _boundResources = ctx.Resources;
                _surfaceSeed = seed;
                _surface.ConfigureRetention(recipe.HoldSeconds, recipe.FadeSeconds);
                _surface.Bind();

                if (recipe.DoubleDepositForFullCoverage && targetLoad >= ReplicatedBloodStainState.Tier1UpperExclusive)
                {
                    // Two half-deposits cover all 8 color groups in BloodStainMask consistently.
                    float half = targetLoad * 0.5f;
                    _surface.Add(half);
                    _surface.Add(half);
                }
                else
                {
                    _surface.Add(targetLoad);
                }
            }
            else if (targetLoad > _surface.Intensity + 0.005f)
            {
                _surface.Add(targetLoad - _surface.Intensity);
            }

            if (elapsedSeconds > 0f)
                _surface.Advance(elapsedSeconds);

            // Mandatory upload flush so the first Render() displays the mask rather than staying invisible.
            _surface.FlushPending();

            _activeFluid = fluid;
            _activeRecipe = recipe;
            _appliedState = state;
            _hasState = true;
            if (_surface.Intensity >= DripMinIntensity && _dripTimer <= 0f)
                _dripTimer = 0.14f;
        }

        /// <summary>
        /// Advances local stain decay, renders onto the actor's active renderers, and emits local
        /// body drips when heavily soaked.
        /// </summary>
        public void TickAndRender(
            float deltaTime,
            IReadOnlyList<Renderer> renderers,
            Vector3 actorWorldPosition,
            Vector2 pixelSize,
            bool allowWorldDrips = true)
        {
            if (_disposed || !_hasState || _surface == null)
                return;

            BloodVisualContext ctx = _getContext();
            if (ctx == null || ctx.IsDisposed)
                return;

            if (float.IsFinite(deltaTime) && deltaTime > 0f)
                _surface.Advance(deltaTime);

            if (_surface.Intensity <= 0f)
            {
                Clear();
                return;
            }

            if (_surface.HasPending)
                _surface.FlushPending();

            if (renderers != null && renderers.Count > 0)
            {
                Color color = _activeFluid.ResolveStainColor(_goreRemap ?? ctx.RemapBlood);
                _surface.Render(renderers, color, ctx.ArtDirection, _appliedState.HitDirBias);
            }

            if (allowWorldDrips &&
                _activeRecipe.EnableWorldDrips &&
                ctx.ArtDirection != BloodArtDirection.Baseline &&
                _surface.Intensity >= DripMinIntensity &&
                float.IsFinite(deltaTime) && deltaTime > 0f)
            {
                _dripTimer -= Mathf.Min(deltaTime, 0.05f);
                if (_dripTimer <= 0f)
                {
                    _dripSequence++;
                    float h1 = ((_dripSequence * 747796405u + 2891336453u) >> 16) / 65535f;
                    float h2 = ((_dripSequence * 277803737u + 1442695041u) >> 16) / 65535f;
                    float offX = Mathf.Lerp(-0.24f, 0.24f, h1) + _appliedState.HitDirBias * 0.08f;
                    float offY = Mathf.Lerp(-0.18f, 0.26f, h2);
                    Vector3 origin = actorWorldPosition + new Vector3(offX, offY, -0.06f);
                    ctx.SpawnBodyDrip(origin, pixelSize, _dripSequence, _activeFluid);
                    var profile = BloodArtProfile.For(ctx.ArtDirection);
                    float factor = Mathf.Lerp(1f, 0.58f, Mathf.Clamp01((_surface.Intensity - DripMinIntensity) / (1f - DripMinIntensity)));
                    _dripTimer = Mathf.Lerp(profile.DripIntervalMin, profile.DripIntervalMax, h2) * factor;
                }
            }
        }

        public void Clear()
        {
            _hasState = false;
            _appliedState = default;
            _dripTimer = 0f;
            _surface?.ResetForPool();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _hasState = false;
            _surface?.Dispose();
            _surface = null;
            _boundResources = null;
        }

        private void EnsureSurface(BloodVisualResources resources, uint seed)
        {
            if (_surface != null && _boundResources == resources)
                return;
            _surface?.Dispose();
            _surface = new BloodSurface(resources, seed);
            _boundResources = resources;
            _surfaceSeed = seed;
        }

        private static BloodFluidProfile DefaultResolveFluid(byte fluidId) =>
            fluidId == BloodFluidProfile.Oil.Id ? BloodFluidProfile.Oil : BloodFluidProfile.Blood;
    }
}
#endif
