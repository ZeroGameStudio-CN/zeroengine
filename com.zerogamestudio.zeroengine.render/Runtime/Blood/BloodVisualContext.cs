using System;
using UnityEngine;
namespace ZeroEngine.Render
{
    /// <summary>Caller-owned visual session. No actor lookup, damage, save or room manager.</summary>
    public sealed class BloodVisualContext : IDisposable
    {
        private static readonly int ZeroBloodPaletteId = Shader.PropertyToID("_ZeroBloodPalette");
        private bool useInkPalette;
        public bool IsDisposed {get;private set;}

        public BloodVisualResources Resources {get;}
        public BloodSurfaceUploadQueue Uploads {get;} = new();
        public BloodGeometryProbe GeometryProbe {get;} = new();
        public Func<float> DeltaTime {get;set;} = () => Time.deltaTime;
        public Func<float> RealtimeDeltaTime {get;set;} = () => Time.unscaledDeltaTime;
        public Func<float> GameplayNow {get;set;} = () => Time.time;
        public Func<Camera> ViewCamera {get;set;} = () => Camera.main;
        public Func<Color,Color> RemapBlood {get;set;} = value => value;
        public Action<GameObject> PrepareAuthoredSpray {get;set;}
        public Func<Renderer, bool> IsExcludedBackdropRenderer {get;set;}
        public Func<bool> SuppressHitLensOverlay {get;set;}
        public Func<bool> ExternalVignetteActive {get;set;}
        public Transform ResidueParent {get;set;}
        public int TerrainMask {get;set;} = ~0;
        public int ExcludedWallMask {get;set;} = 1 << 5;
        public int OneWayLayer {get;set;} = -1;
        public bool WorldEnabled {get;set;}
        public bool DebrisEnabled {get;set;} = true;
        public bool RetainResidue {get;set;} = true;
        /// <summary>Seconds settled flesh/bone chunks stay on the floor before smoothly sinking and pixel-dissolving (&lt;= 0 disables auto-TTL).</summary>
        public float ResidueHoldSeconds {get;set;} = 7.5f;
        public float WallProbeMaxDistance {get;set;} = 6.5f;
        public float WallDepthFadeEnd {get;set;} = 5.6f;
        public bool WallProbeFallbackOffsets {get;set;}
        public int DeathWallSplatterCount {get;set;} = 1;
        public bool DeathFloorPuddleEnabled {get;set;} = true;
        /// <summary>Death floor puddles also scatter satellites in front of / behind the actor (world Z). 0 keeps the legacy single puddle.</summary>
        public float FloorDepthSpread {get;set;}
        public BloodArtDirection ArtDirection {get;private set;} = BloodArtDirection.Baseline;
        public bool UseInkPalette
        {
            get => useInkPalette;
            set
            {
                if (IsDisposed || useInkPalette == value) return;
                useInkPalette = value;
                Shader.SetGlobalFloat(ZeroBloodPaletteId, useInkPalette ? 1f : 0f);
                BloodWorldSplatterPool.RefreshPalette(this);
                FluidTracksInstance?.RefreshPalette(useInkPalette);
                if (DeathLens) DeathLens.RefreshUniforms();
            }
        }
        public int ScopeVersion {get;private set;}
        public int ActiveBursts {get;set;}
        public int CollisionCount {get;set;}
        public int SettledCount {get;set;}
        internal BloodResidueStore Residue;
        internal BloodWorldSplatterPool WorldSplatters;
        internal BloodDeathLensOverlay DeathLens;
        internal BloodFluidTracks FluidTracksInstance;
        public BloodFluidTracks FluidTracks => FluidTracksInstance;
        public event Action PaletteChanged;
        public event Action ArtDirectionChanged;

        public int ActiveFloorPuddles => WorldSplatters ? WorldSplatters.ActiveFloorPuddles : 0;
        public int ActiveKeyedFloorResidues => WorldSplatters ? WorldSplatters.ActiveKeyedFloorResidues : 0;
        public int ActiveWallSplatters => WorldSplatters ? WorldSplatters.ActiveWallSplatters : 0;
        public int ActiveFootprints => WorldSplatters ? WorldSplatters.ActiveFootprints : 0;
        public int ActiveDrips => WorldSplatters ? WorldSplatters.ActiveDrips : 0;
        public int AllocatedSplatterSlotObjects => WorldSplatters ? WorldSplatters.AllocatedSlotObjects : 0;
        public int CachedBackdropCount => WorldSplatters ? WorldSplatters.CachedBackdropCount : 0;
        public bool IsLensOverlayPlaying => DeathLens && DeathLens.IsPlaying;

        public BloodVisualContext(BloodVisualResources resources)
        {
            Resources = resources ?? throw new ArgumentNullException(nameof(resources));
            Shader.SetGlobalFloat(ZeroBloodPaletteId, 0f);
        }

        public void SetArtDirection(BloodArtDirection direction)
        {
            if (IsDisposed) return;
            if (!Enum.IsDefined(typeof(BloodArtDirection), direction))
                throw new ArgumentOutOfRangeException(nameof(direction));
            if (ArtDirection == direction) return;
            ArtDirection = direction;
            if (direction == BloodArtDirection.Baseline)
            {
                BloodWorldSplatterPool.Clear(this);
                BloodDeathLensOverlay.StopAndClear(this);
            }
            ArtDirectionChanged?.Invoke();
        }

        public void RefreshPalette()
        {
            if (IsDisposed) return;
            Shader.SetGlobalFloat(ZeroBloodPaletteId, useInkPalette ? 1f : 0f);
            BloodWorldSplatterPool.RefreshPalette(this);
            FluidTracksInstance?.RefreshPalette(useInkPalette);
            if (DeathLens) DeathLens.RefreshUniforms();
            PaletteChanged?.Invoke();
        }

        public BloodFluidTracks GetOrCreateFluidTracks(Transform parent = null)
        {
            if (IsDisposed) return null;
            if (FluidTracksInstance != null) return FluidTracksInstance;
            if (!Resources.Pixel16Shader || !Resources.Pixel16Shader.isSupported) return null;
            FluidTracksInstance = new BloodFluidTracks(parent, Resources.Pixel16Shader, this);
            return FluidTracksInstance;
        }

        public void ReleaseFluidTracks()
        {
            FluidTracksInstance?.Dispose();
            FluidTracksInstance = null;
        }

        public void OnDeathBurst(Vector3 origin, Vector2 direction, Vector2 pixelSize, uint seed) =>
            BloodWorldSplatterPool.OnDeathBurst(this, origin, direction, pixelSize, seed);

        public void OnHitSpray(Vector3 origin, Vector2 direction, Vector2 pixelSize, uint seed) =>
            BloodWorldSplatterPool.OnHitSpray(this, origin, direction, pixelSize, seed);

        public void SpawnCrowdFloorPuddle(Vector3 floorPoint, Vector2 floorNormal, Vector2 pixelSize, uint seed) =>
            BloodWorldSplatterPool.SpawnCrowdFloorPuddle(this, floorPoint, new Vector3(floorNormal.x, floorNormal.y, 0f), pixelSize, seed);

        public void SpawnCrowdFloorPuddle(Vector3 floorPoint, Vector3 floorNormal, Vector2 pixelSize, uint seed) =>
            BloodWorldSplatterPool.SpawnCrowdFloorPuddle(this, floorPoint, floorNormal, pixelSize, seed);

        public void SpawnBodyDrip(Vector3 origin, Vector2 pixelSize, uint seed) =>
            BloodWorldSplatterPool.SpawnBodyDrip(this, origin, pixelSize, seed);

        public void SpawnBodyDrip(Vector3 origin, Vector2 pixelSize, uint seed, BloodFluidProfile fluid) =>
            BloodWorldSplatterPool.SpawnBodyDrip(this, origin, pixelSize, seed, fluid);

        public void SpawnFootprint(Vector3 footWorldPos, float facingDirX, Vector2 pixelSize, float opacityScale, uint seed) =>
            BloodWorldSplatterPool.SpawnFootprint(this, footWorldPos, facingDirX, pixelSize, opacityScale, seed);

        public bool UpsertFloorResidue(in BloodFloorResidue state) =>
            BloodWorldSplatterPool.UpsertFloorResidue(this, in state);

        public bool RemoveFloorResidue(uint localId) =>
            BloodWorldSplatterPool.RemoveFloorResidue(this, localId);

        public void PlayLensOverlay(Vector2 hitDirection, uint seed, bool isDeath = true) =>
            BloodDeathLensOverlay.Play(this, hitDirection, seed, isDeath);

        public void StopLensOverlay() => BloodDeathLensOverlay.StopAndClear(this);
        public void ClearWorldSplatters() => BloodWorldSplatterPool.Clear(this);
        public bool TryProbeBackdrop(Vector3 origin, float maxDist, out float wallZ) =>
            BloodWorldSplatterPool.TryProbeBackdrop(this, origin, maxDist, out wallZ);

        public bool TryProbeBackdropSurface(Vector3 origin, float maxDist, out float wallZ, out Vector3 hitNormal, out Quaternion rotation, out Vector4 clipRect) =>
            BloodWorldSplatterPool.TryProbeBackdropSurface(this, origin, maxDist, out wallZ, out hitNormal, out rotation, out clipRect);

        public bool TryProbeWallSurface(Vector3 origin, Vector2 direction, float maxDist, bool allowFallbacks, out Vector3 hitPoint, out Vector3 hitNormal, out Quaternion rotation, out Vector4 clipRect) =>
            BloodWorldSplatterPool.TryProbeWallSurface(this, origin, direction, maxDist, allowFallbacks, out hitPoint, out hitNormal, out rotation, out clipRect);

        public bool TryProbeSideWall(Vector3 origin, Vector2 direction, float maxDist, out Vector3 hitPoint, out Vector3 hitNormal, out Vector4 clipRect) =>
            BloodWorldSplatterPool.TryProbeSideWall(this, origin, direction, maxDist, out hitPoint, out hitNormal, out clipRect);

        public bool HasFloorBloodNear(Vector2 worldPos, float radius = 0.25f) =>
            BloodWorldSplatterPool.HasFloorBloodNear(this, worldPos, radius);

        public void ClearScope()
        {
            ScopeVersion++;
            GeometryProbe.Invalidate();
            BloodResidueStore.Clear(this);
            BloodWorldSplatterPool.Clear(this);
            BloodDeathLensOverlay.StopAndClear(this);
            FluidTracksInstance?.ClearRoom();
            Uploads.Clear();
        }

        public void Dispose()
        {
            if (IsDisposed)
            {
                Resources.Dispose();
                return;
            }
            IsDisposed = true;
            WorldEnabled = false;
            ArtDirection = BloodArtDirection.Baseline;
            useInkPalette = false;
            ClearScope();
            ReleaseFluidTracks();
            PaletteChanged = null;
            ArtDirectionChanged = null;
            Resources.Dispose();
        }
    }
}
