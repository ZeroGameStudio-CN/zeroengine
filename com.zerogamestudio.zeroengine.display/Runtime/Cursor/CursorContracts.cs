using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.Display
{
    public static class CursorBuiltInIds
    {
        public const string SystemDefaultStyleId = "SystemDefault";
        public const string ParticleNoneId = "None";
        public const string ParticleMatchCursorId = "MatchCursor";
        public const string AccessoryNoneId = "None";
        public const string AccessoryMatchCursorId = "MatchCursor";
    }

    public enum CursorSemanticState
    {
        Default = 0, Hover = 1, Aim = 2, Grab = 3, Pressed = 4, Busy = 5, Disabled = 6, Hidden = 7,
    }

    public enum CursorUnlockKind { None = 0, Custom = 1 }

    [Serializable]
    public sealed class CursorUnlockRule
    {
        [SerializeField] private CursorUnlockKind kind = CursorUnlockKind.None;
        [SerializeField] private string category = string.Empty;
        [SerializeField] private string targetId = string.Empty;
        [SerializeField] private int threshold;
        [SerializeField] private CursorLocalizedText lockedHint = new CursorLocalizedText();

        public CursorUnlockRule() { }

        public CursorUnlockRule(CursorUnlockKind kind, string category, string targetId, int threshold, CursorLocalizedText lockedHint = null)
        {
            this.kind = kind;
            this.category = category ?? string.Empty;
            this.targetId = targetId ?? string.Empty;
            this.threshold = threshold;
            this.lockedHint = lockedHint ?? new CursorLocalizedText();
        }

        public CursorUnlockKind Kind => kind;
        public string Category => category ?? string.Empty;
        public string TargetId => targetId ?? string.Empty;
        public int Threshold => threshold;
        public CursorLocalizedText LockedHint => lockedHint;
        public bool RequiresEvaluation => kind != CursorUnlockKind.None;

        public string ResolveLockedHint(string languageCode, string fallback = "") =>
            lockedHint != null ? lockedHint.Resolve(languageCode, fallback) : (fallback ?? string.Empty);
    }

    public readonly struct CursorUnlockStatus : IEquatable<CursorUnlockStatus>
    {
        public static readonly CursorUnlockStatus Unlocked = new CursorUnlockStatus(true, string.Empty);

        public CursorUnlockStatus(bool isUnlocked, string lockReason)
        {
            IsUnlocked = isUnlocked;
            LockReason = isUnlocked ? string.Empty : (lockReason ?? string.Empty);
        }

        public bool IsUnlocked { get; }
        public string LockReason { get; }
        public static CursorUnlockStatus Locked(string reason = "") => new CursorUnlockStatus(false, reason);
        public bool Equals(CursorUnlockStatus other) => IsUnlocked == other.IsUnlocked && string.Equals(LockReason, other.LockReason, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is CursorUnlockStatus other && Equals(other);
        public override int GetHashCode() { unchecked { return (IsUnlocked.GetHashCode() * 397) ^ (LockReason != null ? StringComparer.Ordinal.GetHashCode(LockReason) : 0); } }
    }

    public interface ICursorUnlockEvaluator
    {
        CursorUnlockStatus EvaluateStyle(CursorStyleEntry style, string languageCode);
        CursorUnlockStatus EvaluateParticle(CursorParticleEntry particle, string languageCode);
        CursorUnlockStatus EvaluateAccessory(CursorAccessoryEntry accessory, string languageCode) => CursorUnlockStatus.Unlocked;
    }

    public sealed class AlwaysUnlockedCursorEvaluator : ICursorUnlockEvaluator
    {
        public static readonly AlwaysUnlockedCursorEvaluator Instance = new AlwaysUnlockedCursorEvaluator();
        private AlwaysUnlockedCursorEvaluator() { }
        public CursorUnlockStatus EvaluateStyle(CursorStyleEntry style, string languageCode) => CursorUnlockStatus.Unlocked;
        public CursorUnlockStatus EvaluateParticle(CursorParticleEntry particle, string languageCode) => CursorUnlockStatus.Unlocked;
        public CursorUnlockStatus EvaluateAccessory(CursorAccessoryEntry accessory, string languageCode) => CursorUnlockStatus.Unlocked;
    }

    public readonly struct CursorOptionView
    {
        public CursorOptionView(string id, string displayName, bool isUnlocked, string lockReason, bool isBuiltInSpecial, string category, string previewAssetKey = "")
        {
            Id = id ?? string.Empty;
            DisplayName = displayName ?? Id;
            IsUnlocked = isUnlocked;
            LockReason = isUnlocked ? string.Empty : (lockReason ?? string.Empty);
            IsBuiltInSpecial = isBuiltInSpecial;
            Category = category ?? string.Empty;
            PreviewAssetKey = previewAssetKey ?? string.Empty;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public bool IsUnlocked { get; }
        public string LockReason { get; }
        public bool IsBuiltInSpecial { get; }
        public string Category { get; }
        public string PreviewAssetKey { get; }
    }

    public readonly struct CursorPreferences : IEquatable<CursorPreferences>
    {
        public CursorPreferences(string styleId, string particlePresetId) : this(styleId, particlePresetId, string.Empty, true, true) { }
        public CursorPreferences(string styleId, string particlePresetId, string accessoryId) : this(styleId, particlePresetId, accessoryId, true, true) { }
        public CursorPreferences(string styleId, string particlePresetId, string accessoryId, bool animationsEnabled) : this(styleId, particlePresetId, accessoryId, animationsEnabled, true) { }

        public CursorPreferences(string styleId, string particlePresetId, string accessoryId, bool animationsEnabled, bool accessoryElasticityEnabled)
        {
            StyleId = styleId ?? string.Empty;
            ParticlePresetId = particlePresetId ?? string.Empty;
            AccessoryId = accessoryId ?? string.Empty;
            AnimationsEnabled = animationsEnabled;
            AccessoryElasticityEnabled = accessoryElasticityEnabled;
        }

        public string StyleId { get; }
        public string ParticlePresetId { get; }
        public string AccessoryId { get; }
        public bool AnimationsEnabled { get; }
        public bool AccessoryElasticityEnabled { get; }

        public bool Equals(CursorPreferences other) =>
            string.Equals(StyleId, other.StyleId, StringComparison.Ordinal) &&
            string.Equals(ParticlePresetId, other.ParticlePresetId, StringComparison.Ordinal) &&
            string.Equals(AccessoryId, other.AccessoryId, StringComparison.Ordinal) &&
            AnimationsEnabled == other.AnimationsEnabled &&
            AccessoryElasticityEnabled == other.AccessoryElasticityEnabled;

        public override bool Equals(object obj) => obj is CursorPreferences other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = StyleId != null ? StringComparer.Ordinal.GetHashCode(StyleId) : 0;
                h = (h * 397) ^ (ParticlePresetId != null ? StringComparer.Ordinal.GetHashCode(ParticlePresetId) : 0);
                h = (h * 397) ^ (AccessoryId != null ? StringComparer.Ordinal.GetHashCode(AccessoryId) : 0);
                h = (h * 397) ^ AnimationsEnabled.GetHashCode();
                return (h * 397) ^ AccessoryElasticityEnabled.GetHashCode();
            }
        }
    }

    public interface ICursorSettingsStore
    {
        bool TryLoad(out CursorPreferences preferences);
        void Save(CursorPreferences preferences);
    }

    public sealed class InMemoryCursorSettingsStore : ICursorSettingsStore
    {
        private bool _hasValue;
        private CursorPreferences _value;
        public bool HasSavedValue => _hasValue;
        public int SaveCount { get; private set; }
        public bool TryLoad(out CursorPreferences preferences) { preferences = _value; return _hasValue; }
        public void Save(CursorPreferences preferences) { _value = preferences; _hasValue = true; SaveCount++; }
    }

    public sealed class PlayerPrefsCursorSettingsStore : ICursorSettingsStore
    {
        private readonly string _styleKey, _particleKey, _accessoryKey, _animationsKey, _elasticityKey;

        public PlayerPrefsCursorSettingsStore(
            string styleKey = "ZeroEngine.Display.Cursor.StyleId",
            string particleKey = "ZeroEngine.Display.Cursor.ParticlePresetId",
            string accessoryKey = "ZeroEngine.Display.Cursor.AccessoryId",
            string animationsKey = "ZeroEngine.Display.Cursor.AnimationsEnabled",
            string elasticityKey = "ZeroEngine.Display.Cursor.AccessoryElasticityEnabled")
        {
            _styleKey = OrDefault(styleKey, "ZeroEngine.Display.Cursor.StyleId");
            _particleKey = OrDefault(particleKey, "ZeroEngine.Display.Cursor.ParticlePresetId");
            _accessoryKey = OrDefault(accessoryKey, "ZeroEngine.Display.Cursor.AccessoryId");
            _animationsKey = OrDefault(animationsKey, "ZeroEngine.Display.Cursor.AnimationsEnabled");
            _elasticityKey = OrDefault(elasticityKey, "ZeroEngine.Display.Cursor.AccessoryElasticityEnabled");
        }

        private static string OrDefault(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;

        public bool TryLoad(out CursorPreferences preferences)
        {
            bool hs = PlayerPrefs.HasKey(_styleKey), hp = PlayerPrefs.HasKey(_particleKey), ha = PlayerPrefs.HasKey(_accessoryKey);
            bool han = PlayerPrefs.HasKey(_animationsKey), hel = PlayerPrefs.HasKey(_elasticityKey);
            if (!hs && !hp && !ha && !han && !hel) { preferences = default; return false; }
            preferences = new CursorPreferences(
                hs ? PlayerPrefs.GetString(_styleKey, string.Empty) : string.Empty,
                hp ? PlayerPrefs.GetString(_particleKey, string.Empty) : string.Empty,
                ha ? PlayerPrefs.GetString(_accessoryKey, string.Empty) : string.Empty,
                !han || PlayerPrefs.GetInt(_animationsKey, 1) != 0,
                !hel || PlayerPrefs.GetInt(_elasticityKey, 1) != 0);
            return true;
        }

        public void Save(CursorPreferences preferences)
        {
            PlayerPrefs.SetString(_styleKey, preferences.StyleId ?? string.Empty);
            PlayerPrefs.SetString(_particleKey, preferences.ParticlePresetId ?? string.Empty);
            PlayerPrefs.SetString(_accessoryKey, preferences.AccessoryId ?? string.Empty);
            PlayerPrefs.SetInt(_animationsKey, preferences.AnimationsEnabled ? 1 : 0);
            PlayerPrefs.SetInt(_elasticityKey, preferences.AccessoryElasticityEnabled ? 1 : 0);
            PlayerPrefs.Save();
        }
    }

    public readonly struct CursorPointerSample
    {
        public CursorPointerSample(bool isAvailable, Vector2 screenPosition, bool primaryPressedThisFrame = false, bool primaryHeld = false)
        {
            IsAvailable = isAvailable;
            ScreenPosition = screenPosition;
            PrimaryPressedThisFrame = primaryPressedThisFrame;
            PrimaryHeld = primaryHeld;
        }

        public bool IsAvailable { get; }
        public Vector2 ScreenPosition { get; }
        public bool PrimaryPressedThisFrame { get; }
        public bool PrimaryHeld { get; }
    }

    public abstract class CursorLeasedAssetResult : IDisposable
    {
        private IDisposable _lease;
        private bool _disposed;
        protected CursorLeasedAssetResult(IDisposable lease) => _lease = lease;
        public void Dispose() { if (_disposed) return; _disposed = true; _lease?.Dispose(); _lease = null; }
    }

    public sealed class CursorLoadedFramesResult : CursorLeasedAssetResult
    {
        public CursorLoadedFramesResult(Texture2D[] frames, bool animationIncomplete = false, IDisposable lease = null) : base(lease)
        {
            Frames = frames ?? Array.Empty<Texture2D>();
            AnimationIncomplete = animationIncomplete;
        }

        public Texture2D[] Frames { get; }
        public bool AnimationIncomplete { get; }
        public bool HasValidBaseFrame => Frames != null && Frames.Length > 0 && Frames[0] != null;
    }

    public sealed class CursorLoadedSpriteResult : CursorLeasedAssetResult
    {
        public CursorLoadedSpriteResult(Sprite sprite, IDisposable lease = null) : base(lease) => Sprite = sprite;
        public Sprite Sprite { get; }
    }

    public sealed class CursorLoadedSpritesResult : CursorLeasedAssetResult
    {
        public CursorLoadedSpritesResult(Sprite[] sprites, IDisposable lease = null) : base(lease) => Sprites = sprites ?? Array.Empty<Sprite>();
        public Sprite[] Sprites { get; }
        public bool HasValidBaseSprite => Sprites != null && Sprites.Length > 0 && Sprites[0] != null;
    }

    public interface ICursorAssetProvider
    {
        Task<CursorLoadedFramesResult> LoadCursorFramesAsync(IReadOnlyList<string> assetKeys, CancellationToken cancellationToken);
        Task<CursorLoadedSpriteResult> LoadParticleSpriteAsync(string assetKey, CancellationToken cancellationToken);
        Task<CursorLoadedSpritesResult> LoadAccessorySpritesAsync(IReadOnlyList<string> assetKeys, CancellationToken cancellationToken) =>
            Task.FromResult(new CursorLoadedSpritesResult(Array.Empty<Sprite>()));
    }

    public interface IHardwareCursorBackend
    {
        bool IsSupported { get; }
        void SetCursor(Texture2D texture, Vector2 hotspot, CursorMode mode);
        void RestoreSystemCursor();
        void SetCursorVisible(bool visible);
    }

    public sealed class UnityHardwareCursorBackend : IHardwareCursorBackend
    {
        private readonly RuntimePlatform _platform;
        private readonly Action<Texture2D, Vector2, CursorMode> _setCursor;
        private readonly Action<bool> _setVisible;
        private bool _restoreFailureLogged;

        public UnityHardwareCursorBackend()
            : this(Application.platform, UnityEngine.Cursor.SetCursor, v => UnityEngine.Cursor.visible = v) { }

        public UnityHardwareCursorBackend(RuntimePlatform platform, Action<Texture2D, Vector2, CursorMode> setCursor, Action<bool> setVisible = null)
        {
            _platform = platform;
            _setCursor = setCursor ?? UnityEngine.Cursor.SetCursor;
            _setVisible = setVisible ?? (v => UnityEngine.Cursor.visible = v);
        }

        public bool IsSupported => SupportsCustomCursor(_platform);

        public static bool SupportsCustomCursor(RuntimePlatform platform) =>
            platform is RuntimePlatform.WindowsEditor or RuntimePlatform.WindowsPlayer
                or RuntimePlatform.OSXEditor or RuntimePlatform.OSXPlayer
                or RuntimePlatform.LinuxEditor or RuntimePlatform.LinuxPlayer;

        public void SetCursor(Texture2D texture, Vector2 hotspot, CursorMode mode) { if (IsSupported) _setCursor(texture, hotspot, mode); }

        public void RestoreSystemCursor()
        {
            if (!IsSupported) return;
            try { _setCursor(null, Vector2.zero, CursorMode.Auto); }
            catch (Exception ex)
            {
                if (_restoreFailureLogged) return;
                _restoreFailureLogged = true;
                Debug.LogWarning($"[ZeroEngine.Display.Cursor] Failed to restore system cursor: {ex.Message}");
            }
        }

        public void SetCursorVisible(bool visible) { if (IsSupported) _setVisible(visible); }
    }

    public interface ICursorParticlePresenter
    {
        bool IsPlaying { get; }
        void Play(CursorParticleProfile profile, Sprite spriteOverride);
        void TriggerClickBurst(Vector2 screenPosition);
        void Stop();
    }

    public enum CursorAccessoryMotionState { Active = 0, Idle = 1, Click = 2 }

    public interface ICursorAccessoryPresenter
    {
        bool IsShowing { get; }
        CursorAccessoryMotionState CurrentMotionState { get; }
        int ActiveFrameIndex { get; }
        void Show(CursorAccessoryProfile profile, Sprite[] activeFrames, Sprite[] idleFrames = null, Sprite[] clickFrames = null);
        void TriggerClick();
        void Hide();
        void SetAnimationsEnabled(bool enabled) { }
        void SetElasticityEnabled(bool enabled) { }
    }
}
