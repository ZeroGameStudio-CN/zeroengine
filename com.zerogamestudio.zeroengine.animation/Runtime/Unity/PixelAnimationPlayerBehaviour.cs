using System;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    /// <summary>
    /// 角色逐帧动画宿主（v2.2.1）：零 GC 托管 LayeredAnimPlayer，支持可插拔 DeltaTimeProvider（独立时间域）、
    /// 声明式自动像素打击感/定帧标记（AutoApplyJuiceMarkers）、O(1) 多图集流式驻留与纸娃娃从层同步。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PixelAnimationPlayerBehaviour : MonoBehaviour, IActorAnimationDriver, IPixelFramePoseSource
    {
        private const int MaxAtlasSlots = 64;

        [Header("动作库与默认状态")]
        [SerializeField] private AnimLibraryAsset _libraryAsset;
        [SerializeField] private string _initialBaseClipId = "idle";
        [SerializeField] private bool _autoAdvanceInUpdate = true;
        [SerializeField] private bool _autoApplyJuiceMarkers = true;

        [Header("渲染与调色板")]
        [SerializeField] private SpriteRenderer _mirrorSpriteRenderer;
        [SerializeField] private Color _tint = Color.white;
        [SerializeField] private int _sortingLayerId, _sortingOrder;
        [SerializeField] private Texture2D _paletteLutOverride;
        [SerializeField] private float _paletteRow = -1f;

        private readonly AnimMarkerHit[] _markerScratch = new AnimMarkerHit[64];
        private readonly AnimActionEndedNotice[] _endedScratch = new AnimActionEndedNotice[16];
        private readonly bool[] _endedDispatched = new bool[16];
        private int _markerCursor, _endedCursor;
        private uint _lifecycleGen, _libraryBindVersion;
        private LayeredAnimPlayer _player;
        private AtlasResidencyLease[] _diffuseLeases, _normalLeases;
        private bool? _externalFlipXOverride;
        private bool _initialized;

        private Vector2 _squashTarget = Vector2.one;
        private float _squashTime, _squashDur, _shakeAmpPx, _shakeTime, _shakeDur, _flashTime, _flashDur, _hitstopTime;

        public event Action<AnimActionHandle, AnimEndReason> ActionEnded;
        public event Action<AnimMarkerHit> MarkerTriggered;

        public AnimLibraryAsset LibraryAsset => _libraryAsset;
        public AnimLibraryBlob ActiveLibrary => EnsurePlayer().Library;
        public AnimSampleResult CurrentSample => EnsurePlayer().CurrentSample;
        public AnimDirection8 Direction => EnsurePlayer().Direction;
        public bool HasActiveAction => EnsurePlayer().HasActiveAction;
        public AnimActionHandle ActiveActionHandle => EnsurePlayer().ActiveActionHandle;
        public bool CanPlayAction(AnimStableId clipId) => EnsurePlayer().CanPlayAction(clipId);
        public bool HasExternalOverride => EnsurePlayer().HasExternalOverride;
        public bool AutoAdvanceInUpdate { get => _autoAdvanceInUpdate; set => _autoAdvanceInUpdate = value; }
        public bool AutoApplyJuiceMarkers { get => _autoApplyJuiceMarkers; set => _autoApplyJuiceMarkers = value; }
        public bool IsHitstopActive => _hitstopTime > 0f;
        public Func<float> DeltaTimeProvider { get; set; }
        public Color Tint { get => _tint; set => _tint = value; }
        public float PaletteRow { get => _paletteRow; set => _paletteRow = value; }
        public Texture2D PaletteLutOverride { get => _paletteLutOverride; set => _paletteLutOverride = value; }
        public bool? ExternalFlipXOverride { get => _externalFlipXOverride; set { _externalFlipXOverride = value; ApplyMirrorFlip(); } }

        private void Awake() => EnsureInitialized();
        private void OnDisable() => ReleaseLeases();
        private void OnDestroy()
        {
            FlushPendingEndedNotices(0, _endedCursor);
            unchecked { _lifecycleGen++; }
            ClearJuiceAndHitstop();
            ReleaseLeases();
            if (_player != null) { _player.CancelAction(AnimEndReason.Disposed); _player.ActionEnded -= OnPlayerEnded; }
        }

        private void Update()
        {
            if (!_autoAdvanceInUpdate) return;
            float dt = DeltaTimeProvider != null ? DeltaTimeProvider() : Time.deltaTime;
            if (float.IsFinite(dt) && dt >= 0f) Advance(dt);
        }

        public void SetLibraryAsset(AnimLibraryAsset asset, bool resetState = true)
        {
            if (resetState)
            {
                uint genBefore = _lifecycleGen, bindBefore = _libraryBindVersion;
                FlushPendingEndedNotices(0, _endedCursor);
                if (_lifecycleGen != genBefore || _libraryBindVersion != bindBefore) return;
                unchecked { _lifecycleGen++; }
                ClearJuiceAndHitstop();
            }
            uint expectedBind = unchecked(++_libraryBindVersion);
            if (!ReferenceEquals(_libraryAsset, asset)) ReleaseLeases();
            _libraryAsset = asset;
            AnimLibraryBlob blob = asset != null ? asset.GetCompiled() : null;
            EnsurePlayer().SetLibrary(blob, resetState);
            if (_libraryBindVersion != expectedBind) return;
            if (resetState && blob != null && !string.IsNullOrWhiteSpace(_initialBaseClipId))
                EnsurePlayer().SetBaseClip(AnimStableId.From(_initialBaseClipId));
            ApplyMirrorFlip();
        }

        public void SetLibraryRuntime(AnimLibraryBlob blob, bool resetState = true)
        {
            if (resetState)
            {
                uint genBefore = _lifecycleGen, bindBefore = _libraryBindVersion;
                FlushPendingEndedNotices(0, _endedCursor);
                if (_lifecycleGen != genBefore || _libraryBindVersion != bindBefore) return;
                unchecked { _lifecycleGen++; }
                ClearJuiceAndHitstop();
            }
            uint expectedBind = unchecked(++_libraryBindVersion);
            if (_libraryAsset != null || !ReferenceEquals(EnsurePlayer().Library, blob)) ReleaseLeases();
            _libraryAsset = null;
            EnsurePlayer().SetLibrary(blob, resetState);
            if (_libraryBindVersion != expectedBind) return;
            ApplyMirrorFlip();
        }

        public void BindResidencyLeases(AtlasResidencyLease diffuseLease, AtlasResidencyLease normalLease = null) => BindResidencyLeases(0, diffuseLease, normalLease);

        public void BindResidencyLeases(int atlasIndex, AtlasResidencyLease diffuseLease, AtlasResidencyLease normalLease = null)
        {
            if ((uint)atlasIndex >= (uint)MaxAtlasSlots)
            {
                diffuseLease?.Dispose();
                normalLease?.Dispose();
                return;
            }
            SetLeaseSlot(ref _diffuseLeases, atlasIndex, diffuseLease);
            SetLeaseSlot(ref _normalLeases, atlasIndex, normalLease);
        }

        // ─────────────── 像素打击感 Juice 与局部定帧 API（零分配） ───────────────

        public void TriggerSquashStretch(float scaleX, float scaleY, float durationSeconds = 0.14f)
        {
            if (!float.IsFinite(scaleX) || !float.IsFinite(scaleY) || !float.IsFinite(durationSeconds)) return;
            _squashTarget = new Vector2(Mathf.Clamp(scaleX, 0.4f, 1.8f), Mathf.Clamp(scaleY, 0.4f, 1.8f));
            _squashTime = _squashDur = Mathf.Max(0.01f, durationSeconds);
        }

        public void TriggerShake(float amplitudePixels, float durationSeconds = 0.16f)
        {
            if (!float.IsFinite(amplitudePixels) || !float.IsFinite(durationSeconds)) return;
            _shakeAmpPx = Mathf.Clamp(amplitudePixels, 0f, 64f);
            _shakeTime = _shakeDur = Mathf.Max(0.01f, durationSeconds);
        }

        public void TriggerFlash(float durationSeconds = 0.08f)
        {
            if (!float.IsFinite(durationSeconds)) return;
            _flashTime = _flashDur = Mathf.Max(0.01f, durationSeconds);
        }

        public void TriggerHitstop(float durationSeconds = 0.06f)
        {
            if (float.IsFinite(durationSeconds) && durationSeconds > 0f)
                _hitstopTime = Mathf.Max(_hitstopTime, Mathf.Min(durationSeconds, 2f));
        }

        public PixelJuiceState CurrentJuiceState()
        {
            Vector2 sc = _squashTime > 0f && _squashDur > 0f
                ? Vector2.LerpUnclamped(Vector2.one, _squashTarget, (_squashTime / _squashDur) * (_squashTime / _squashDur))
                : Vector2.one;
            Vector2 shake = Vector2.zero;
            if (_shakeTime > 0f && _shakeDur > 0f && _shakeAmpPx > 0f)
            {
                float k = _shakeTime / _shakeDur;
                shake.x = Mathf.Round(Mathf.Sin((1f - k) * 42f) * _shakeAmpPx * k);
            }
            float flash = _flashTime > 0f && _flashDur > 0f ? Mathf.Clamp01(_flashTime / _flashDur) : 0f;
            float chFlash = _player != null ? Mathf.Clamp01(_player.GetChannel(AnimKnownIds.ChannelFlash, 0f)) : 0f;
            return new PixelJuiceState(sc, shake, Mathf.Max(flash, chFlash), _paletteRow);
        }

        // ─────────────── IActorAnimationDriver ───────────────

        public void SetDirection(AnimDirection8 d) { EnsurePlayer().SetDirection(d); ApplyMirrorFlip(); }
        public void SetBaseClip(AnimStableId c) { EnsurePlayer().SetBaseClip(c); ApplyMirrorFlip(); }
        public AnimActionHandle PlayAction(AnimStableId c, int p = 0, double s = 1d, bool r = true) { var h = EnsurePlayer().PlayAction(c, p, s, r); ApplyMirrorFlip(); return h; }
        public bool RequestActionExit(AnimActionHandle h) => EnsurePlayer().RequestActionExit(h);
        public AnimActionHandle TryQueueCancelAction(AnimStableId n, AnimStableId w, int p = 0, double s = 1d) => EnsurePlayer().TryQueueCancelAction(n, w, p, s);
        public void CancelAction(AnimEndReason r = AnimEndReason.Interrupted) { EnsurePlayer().CancelAction(r); ApplyMirrorFlip(); }
        public bool IsWindowActive(AnimStableId w) => EnsurePlayer().IsWindowActive(w);
        public bool TryGetSocket(AnimStableId s, out AnimSocketSample sample) => EnsurePlayer().TryGetSocket(s, out sample);
        public AnimSpeedLease AcquireSpeedLease(double m) => EnsurePlayer().AcquireSpeedLease(m);
        public AnimExternalOverrideLease AcquireExternalOverride(Func<bool> alive = null) => EnsurePlayer().AcquireExternalOverride(alive);
        public void SetChannel(AnimStableId id, float v) => EnsurePlayer().SetChannel(id, v);
        public float GetChannel(AnimStableId id, float def = 0f) => EnsurePlayer().GetChannel(id, def);
        public float EvaluateCurve(AnimStableId curveId, float fallback = 0f) => EnsurePlayer().EvaluateCurve(curveId, fallback);
        public int GetCurrentFrameBoxes(Span<AnimBoxBlob> buffer) => EnsurePlayer().GetCurrentFrameBoxes(buffer);
        public AnimDebugSnapshot GetDebugSnapshot() => EnsurePlayer().GetDebugSnapshot();

        public void Advance(double dt)
        {
            LayeredAnimPlayer p = EnsurePlayer();
            bool validPos = !double.IsNaN(dt) && !double.IsInfinity(dt) && dt > 0d;
            double clamped = validPos ? Math.Min(dt, p.MaxStepSeconds) : 0d;
            if (clamped > 0d) TickJuice((float)clamped);
            if (_hitstopTime > 0f)
            {
                if (!validPos || p.GetEffectiveSpeed() <= 0d) return;
                double rem = ConsumeHitstop(clamped);
                if (!(rem > 0d)) return;
                dt = rem;
            }
            AdvanceCommon(dt, 0d, false, allowHitstop: true);
        }

        public void AdvanceDistance(double meters) => AdvanceDistanceInternal(meters, 0d, hasFallbackTime: false);

        public void AdvanceDistance(double meters, double fallbackDeltaSeconds) => AdvanceDistanceInternal(meters, fallbackDeltaSeconds, hasFallbackTime: true);

        private void AdvanceDistanceInternal(double meters, double fallbackDeltaSeconds, bool hasFallbackTime)
        {
            LayeredAnimPlayer p = EnsurePlayer();
            bool validFb = hasFallbackTime && !double.IsNaN(fallbackDeltaSeconds) && !double.IsInfinity(fallbackDeltaSeconds) && fallbackDeltaSeconds > 0d;
            double clampedFb = validFb ? Math.Min(fallbackDeltaSeconds, p.MaxStepSeconds) : 0d;
            if (clampedFb > 0d) TickJuice((float)clampedFb);
            if (_hitstopTime > 0f)
            {
                if (p.GetEffectiveSpeed() <= 0d) return;
                double hitDt = hasFallbackTime ? clampedFb : ComputeDistanceHitstopFallbackDt(p, meters);
                if (!(hitDt > 0d)) return;
                double rem = ConsumeHitstop(hitDt);
                if (!(rem > 0d)) return;
                meters *= rem / hitDt;
                if (validFb) fallbackDeltaSeconds = rem;
            }
            AdvanceCommon(fallbackDeltaSeconds, meters, true, allowHitstop: validFb);
        }

        private double ComputeDistanceHitstopFallbackDt(LayeredAnimPlayer p, double meters)
        {
            if (DeltaTimeProvider != null)
            {
                float d = DeltaTimeProvider();
                if (float.IsFinite(d) && d > 0f) return Math.Min(d, p.MaxStepSeconds);
            }
            if (double.IsNaN(meters) || double.IsInfinity(meters) || meters <= 0d) return 0d;
            AnimLibraryBlob lib = p.Library;
            AnimSampleResult cur = p.CurrentSample;
            if (lib != null && cur.IsValidFrame && (uint)cur.ClipIndex < (uint)lib.ClipCount && (uint)cur.TrackIndex < (uint)lib.Tracks.Length)
            {
                ref AnimClipBlob clip = ref lib.Clips[cur.ClipIndex];
                ref AnimTrackBlob tr = ref lib.Tracks[cur.TrackIndex];
                double stride = tr.MetersPerCycle > 0d ? tr.MetersPerCycle : clip.MetersPerCycle;
                if (stride > 0d && tr.TotalDurationSeconds > 0d)
                    return Math.Min((meters / stride) * tr.TotalDurationSeconds, p.MaxStepSeconds);
            }
            return Math.Min(meters, p.MaxStepSeconds);
        }

        public void DispatchExternalMarkers(ReadOnlySpan<AnimMarkerHit> markers)
        {
            uint gen = _lifecycleGen;
            for (int i = 0; i < markers.Length; i++)
            {
                DispatchMarker(in markers[i], allowHitstop: false);
                if (_lifecycleGen != gen) return;
            }
            ApplyMirrorFlip();
        }

        public void ResetForPool()
        {
            uint genBefore = _lifecycleGen, bindBefore = _libraryBindVersion;
            FlushPendingEndedNotices(0, _endedCursor);
            if (_lifecycleGen != genBefore || _libraryBindVersion != bindBefore) return;
            unchecked { _lifecycleGen++; }
            uint expectedBind = unchecked(++_libraryBindVersion);
            _externalFlipXOverride = null;
            ClearJuiceAndHitstop();
            ReleaseLeases();
            EnsurePlayer().ResetForPool();
            if (_libraryBindVersion != expectedBind) return;
            if (_mirrorSpriteRenderer != null) _mirrorSpriteRenderer.flipX = false;
            ApplyMirrorFlip();
        }

        public bool TryGetPixelFramePose(out PixelFramePose pose)
        {
            LayeredAnimPlayer p = EnsurePlayer();
            AnimSampleResult sample = p.CurrentSample;
            return TryBuildPoseFromSample(_libraryAsset, p.Library, in sample,
                GetLeaseSlot(_diffuseLeases, sample.AtlasIndex),
                GetLeaseSlot(_normalLeases, sample.AtlasIndex),
                _externalFlipXOverride, _tint, _mirrorSpriteRenderer, _sortingLayerId, _sortingOrder,
                _paletteLutOverride, CurrentJuiceState(), out pose);
        }

        internal static bool TryBuildPoseFromSample(
            AnimLibraryAsset asset, AnimLibraryBlob lib, in AnimSampleResult sample,
            AtlasResidencyLease diffLease, AtlasResidencyLease normLease,
            bool? flipOverride, Color tint, SpriteRenderer mirrorSr, int fallbackLayer, int fallbackOrder,
            Texture2D paletteOverride, in PixelJuiceState juice, out PixelFramePose pose)
        {
            pose = default;
            if (!sample.IsValidFrame || lib == null || !lib.TryGetAtlas(sample.AtlasIndex, out AnimAtlasBlob atlas)) return false;
            if (diffLease != null && !diffLease.IsReady) return false;
            bool hasAsset = asset != null;
            Texture2D diffuse = diffLease != null ? diffLease.Texture : (hasAsset ? asset.GetDiffuseTexture(sample.AtlasIndex) : null);
            if (diffuse == null && hasAsset && (!string.IsNullOrWhiteSpace(atlas.DiffuseAssetPath) || !string.IsNullOrWhiteSpace(asset.GetDiffuseAddress(sample.AtlasIndex))))
                return false;

            float invC = 1f / Mathf.Max(1, atlas.Columns), invR = 1f / Mathf.Max(1, atlas.Rows);
            Rect uv = new Rect(sample.CellCol * invC, (atlas.Rows - 1 - sample.CellRow) * invR, invC, invR);
            Vector2 nativeSize = new Vector2(atlas.CanvasWidth, atlas.CanvasHeight);
            if ((uint)sample.TrackIndex < (uint)lib.Tracks.Length)
            {
                int fIdx = lib.Tracks[sample.TrackIndex].FrameStart + sample.FrameIndex;
                if ((uint)fIdx < (uint)lib.Frames.Length && lib.Frames[fIdx].HasCustomRect)
                {
                    ref AnimFrameBlob fr = ref lib.Frames[fIdx];
                    float tw = diffuse != null ? diffuse.width : Mathf.Max(1, atlas.CanvasWidth * atlas.Columns);
                    float th = diffuse != null ? diffuse.height : Mathf.Max(1, atlas.CanvasHeight * atlas.Rows);
                    uv = new Rect(fr.PixelX / tw, (th - fr.PixelY - fr.PixelH) / th, fr.PixelW / tw, fr.PixelH / th);
                    nativeSize = new Vector2(fr.PixelW, fr.PixelH);
                }
            }

            var pivot = new Vector2(0.5f, nativeSize.y > 0f ? atlas.FootRow / nativeSize.y : 0f);
            Texture2D normal = normLease != null ? normLease.Texture : (hasAsset ? asset.GetDirectSecondaryTexture(sample.AtlasIndex, AnimSecondaryMapKind.Normal) : null);
            Texture2D emission = hasAsset ? asset.GetDirectSecondaryTexture(sample.AtlasIndex, AnimSecondaryMapKind.Emission) : null;
            Texture2D mask = hasAsset ? asset.GetDirectSecondaryTexture(sample.AtlasIndex, AnimSecondaryMapKind.Mask) : null;
            Texture2D pal = paletteOverride != null ? paletteOverride : (hasAsset ? asset.GetDirectSecondaryTexture(sample.AtlasIndex, AnimSecondaryMapKind.Palette) : null);
            pose = new PixelFramePose(true, diffuse, normal, emission, mask, uv, pivot, nativeSize, atlas.PixelsPerUnit,
                flipOverride ?? sample.MirrorX, flipOverride ?? sample.InvertNormalTangentX, tint,
                mirrorSr != null ? mirrorSr.sortingLayerID : fallbackLayer, mirrorSr != null ? mirrorSr.sortingOrder : fallbackOrder, sample, pal, juice);
            return true;
        }

        private void AdvanceCommon(double dt, double dist, bool byDist, bool allowHitstop)
        {
            uint gen = _lifecycleGen;
            int mStart = _markerCursor, eStart = _endedCursor;
            Span<AnimMarkerHit> mSlice = mStart < _markerScratch.Length ? _markerScratch.AsSpan(mStart) : Span<AnimMarkerHit>.Empty;
            Span<AnimActionEndedNotice> eSlice = eStart < _endedScratch.Length ? _endedScratch.AsSpan(eStart) : Span<AnimActionEndedNotice>.Empty;
            int mCount, eCount;
            if (byDist) EnsurePlayer().AdvanceDistanceDeferred(dist, dt, mSlice, out mCount, eSlice, out eCount);
            else EnsurePlayer().AdvanceDeferred(dt, mSlice, out mCount, eSlice, out eCount);

            for (int i = 0; i < eCount; i++) _endedDispatched[eStart + i] = false;
            _markerCursor = mStart + mCount; _endedCursor = eStart + eCount;
            try
            {
                ApplyMirrorFlip();
                for (int i = 0; i < mCount; i++)
                {
                    if (_lifecycleGen != gen) return;
                    DispatchMarker(in _markerScratch[mStart + i], allowHitstop: allowHitstop);
                }
                if (_lifecycleGen != gen) return;
                FlushPendingEndedNotices(eStart, eStart + eCount);
            }
            finally { _markerCursor = mStart; _endedCursor = eStart; }
        }

        private void FlushPendingEndedNotices(int start, int end)
        {
            int limit = Math.Min(end, _endedScratch.Length);
            for (int i = Math.Max(0, start); i < limit; i++)
            {
                if (_endedDispatched[i]) continue;
                _endedDispatched[i] = true;
                ActionEnded?.Invoke(_endedScratch[i].Handle, _endedScratch[i].Reason);
            }
        }

        private void DispatchMarker(in AnimMarkerHit hit, bool allowHitstop)
        {
            if (_autoApplyJuiceMarkers && IsLocalJuiceMarker(hit.MarkerId) && hit.TryParseDirective(out AnimMarkerDirective dir))
            {
                switch (dir.Kind)
                {
                    case AnimMarkerDirectiveKind.JuiceSquash: TriggerSquashStretch(dir.Arg0, dir.Arg1, dir.Arg2); break;
                    case AnimMarkerDirectiveKind.JuiceFlash: TriggerFlash(dir.Arg0); break;
                    case AnimMarkerDirectiveKind.JuiceShake: TriggerShake(dir.Arg0, dir.Arg1); break;
                    case AnimMarkerDirectiveKind.Hitstop: if (allowHitstop && !HasExternalOverride) TriggerHitstop(dir.Arg0); break;
                }
            }
            MarkerTriggered?.Invoke(hit);
        }

        private static bool IsLocalJuiceMarker(AnimStableId id)
            => id == AnimKnownIds.MarkerHitstop || id == AnimKnownIds.MarkerJuiceSquash
            || id == AnimKnownIds.MarkerJuiceFlash || id == AnimKnownIds.MarkerJuiceShake;

        private double ConsumeHitstop(double dt)
        {
            if (double.IsNaN(dt) || double.IsInfinity(dt) || dt <= 0d) return 0d;
            if (_hitstopTime <= 0f) return dt;
            if (dt <= _hitstopTime) { _hitstopTime -= (float)dt; return 0d; }
            double rem = dt - _hitstopTime; _hitstopTime = 0f; return rem;
        }

        private void TickJuice(float dt)
        {
            if (!float.IsFinite(dt) || dt <= 0f) return;
            if (_squashTime > 0f) _squashTime = Mathf.Max(0f, _squashTime - dt);
            if (_shakeTime > 0f) _shakeTime = Mathf.Max(0f, _shakeTime - dt);
            if (_flashTime > 0f) _flashTime = Mathf.Max(0f, _flashTime - dt);
        }

        private void ClearJuiceAndHitstop() => _squashTime = _shakeTime = _flashTime = _hitstopTime = 0f;

        private void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;
            AnimLibraryBlob blob = _libraryAsset != null ? _libraryAsset.GetCompiled() : null;
            _player = new LayeredAnimPlayer(blob);
            _player.ActionEnded += OnPlayerEnded;
            if (blob != null && !string.IsNullOrWhiteSpace(_initialBaseClipId)) _player.SetBaseClip(AnimStableId.From(_initialBaseClipId));
        }

        private LayeredAnimPlayer EnsurePlayer() { EnsureInitialized(); return _player; }
        private void OnPlayerEnded(AnimActionHandle h, AnimEndReason r) => ActionEnded?.Invoke(h, r);
        private void ApplyMirrorFlip() { if (_mirrorSpriteRenderer != null && _player != null && _player.CurrentSample.IsValidFrame) _mirrorSpriteRenderer.flipX = _externalFlipXOverride ?? _player.CurrentSample.MirrorX; }
        private static AtlasResidencyLease GetLeaseSlot(AtlasResidencyLease[] arr, int idx) => arr != null && (uint)idx < (uint)arr.Length ? arr[idx] : null;
        private static void SetLeaseSlot(ref AtlasResidencyLease[] arr, int idx, AtlasResidencyLease next)
        {
            if (arr == null) { if (next == null) return; arr = new AtlasResidencyLease[idx + 1]; }
            else if (idx >= arr.Length) { if (next == null) return; Array.Resize(ref arr, idx + 1); }
            if (!ReferenceEquals(arr[idx], next)) { arr[idx]?.Dispose(); arr[idx] = next; }
        }
        private void ReleaseLeases() { ReleaseLeaseArray(_diffuseLeases); ReleaseLeaseArray(_normalLeases); }
        private static void ReleaseLeaseArray(AtlasResidencyLease[] arr) { if (arr == null) return; for (int i = 0; i < arr.Length; i++) { arr[i]?.Dispose(); arr[i] = null; } }
    }

    /// <summary>零错位纸娃娃从层（武器/披风/头饰/护甲）：共享宿主时钟、方向、翻转与像素 Juice。</summary>
    [DisallowMultipleComponent]
    public sealed class PixelPaperDollLayer : MonoBehaviour, IPixelFramePoseSource
    {
        [SerializeField] private PixelAnimationPlayerBehaviour _master;
        [SerializeField] private AnimLibraryAsset _layerLibrary;
        [SerializeField] private Color _tint = Color.white;
        [SerializeField] private int _sortingOrderOffset = 1;
        [SerializeField] private Texture2D _paletteLutOverride;
        [SerializeField] private float _paletteRow = -1f;

        public PixelAnimationPlayerBehaviour Master => _master;
        public int SortingOrderOffset => _sortingOrderOffset;
        public void Configure(PixelAnimationPlayerBehaviour master, AnimLibraryAsset layerLibrary, int sortingOrderOffset = 1) { _master = master; _layerLibrary = layerLibrary; _sortingOrderOffset = sortingOrderOffset; }

        public bool TryGetPixelFramePose(out PixelFramePose pose)
        {
            pose = default;
            AnimLibraryBlob blob = _layerLibrary != null ? _layerLibrary.GetCompiled() : null;
            if (_master == null || blob == null) return false;
            AnimSampleResult ms = _master.CurrentSample;
            if (!ms.IsValidFrame || !blob.TryGetClipIndex(ms.ClipId, out int cIdx) || !blob.TryGetTrackIndex(cIdx, ms.Direction, out int tIdx)) return false;

            ref AnimClipBlob clip = ref blob.Clips[cIdx]; ref AnimTrackBlob tr = ref blob.Tracks[tIdx];
            double dur = tr.TotalDurationSeconds;
            if (tr.FrameCount <= 0 || dur <= 0d) return false;
            double t = clip.LoopMode == AnimLoopMode.Loop ? AnimMath.WrapTime(ms.ClipTimeSeconds, dur) : Math.Min(ms.ClipTimeSeconds, dur);
            int fOff = blob.FindFrameOffset(in tr, t); ref AnimFrameBlob fr = ref blob.Frames[tr.FrameStart + fOff];
            var layerSample = new AnimSampleResult(AnimSampleStatus.Ok, ms.ActiveLayer, clip.ClipId, cIdx, tIdx, tr.Direction, fOff, fr.CellCol, fr.CellRow,
                tr.MirrorX, tr.InvertNormalTangentX, Math.Clamp(t / dur, 0d, 1d), t, 0f, 0f, blob.TryGetAtlas(tr.AtlasIndex, out var at) && at.HasSecondaryMap(AnimSecondaryMapKind.Normal), tr.AtlasIndex);

            PixelJuiceState mj = _master.CurrentJuiceState();
            PixelJuiceState juice = _paletteRow >= 0f ? new PixelJuiceState(mj.ScaleMultiplier, mj.PixelOffset, mj.FlashAmount, _paletteRow) : mj;
            int sortOrder = _master.TryGetPixelFramePose(out PixelFramePose mp) ? mp.SortingOrder + _sortingOrderOffset : _sortingOrderOffset;
            return PixelAnimationPlayerBehaviour.TryBuildPoseFromSample(_layerLibrary, blob, in layerSample, null, null,
                _master.ExternalFlipXOverride, _tint * _master.Tint, null, mp.IsValid ? mp.SortingLayerId : 0, sortOrder, _paletteLutOverride, in juice, out pose);
        }
    }
}
