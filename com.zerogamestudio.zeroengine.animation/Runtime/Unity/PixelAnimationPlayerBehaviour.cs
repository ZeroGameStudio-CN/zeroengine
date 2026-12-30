using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    /// <summary>
    /// 角色逐帧动画宿主（v2.1）：零 GC 托管 LayeredAnimPlayer，支持多图集独立次级贴图与流式驻留、
    /// 紧密裁剪帧、受击盒/作者曲线、内置像素打击感 Juice 与纸娃娃从层同步。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PixelAnimationPlayerBehaviour : MonoBehaviour, IActorAnimationDriver, IPixelFramePoseSource
    {
        [Header("动作库与默认状态")]
        [SerializeField] private AnimLibraryAsset _libraryAsset;
        [SerializeField] private string _initialBaseClipId = "idle";
        [SerializeField] private bool _autoAdvanceInUpdate = true;

        [Header("渲染与调色板")]
        [SerializeField] private SpriteRenderer _mirrorSpriteRenderer;
        [SerializeField] private Color _tint = Color.white;
        [SerializeField] private int _sortingLayerId;
        [SerializeField] private int _sortingOrder;
        [SerializeField] private Texture2D _paletteLutOverride;
        [SerializeField] private float _paletteRow = -1f;

        private readonly AnimMarkerHit[] _markerScratch = new AnimMarkerHit[64];
        private readonly AnimActionEndedNotice[] _endedScratch = new AnimActionEndedNotice[16];
        private int _markerCursor, _endedCursor;
        private LayeredAnimPlayer _player;
        private AtlasResidencyLease _diffuseLease0, _normalLease0;
        private Dictionary<int, AtlasResidencyLease> _extraDiffuseLeases, _extraNormalLeases;
        private bool? _externalFlipXOverride;
        private bool _initialized;

        // 内置零 GC 像素 Juice 状态
        private Vector2 _squashTarget = Vector2.one;
        private float _squashTime, _squashDur;
        private float _shakeAmpPx, _shakeTime, _shakeDur;
        private float _flashTime, _flashDur;

        public event Action<AnimActionHandle, AnimEndReason> ActionEnded;
        public event Action<AnimMarkerHit> MarkerTriggered;

        public AnimLibraryAsset LibraryAsset => _libraryAsset;
        public AnimLibraryBlob ActiveLibrary => EnsurePlayer().Library;
        public AnimSampleResult CurrentSample => EnsurePlayer().CurrentSample;
        public AnimDirection8 Direction => EnsurePlayer().Direction;
        public bool HasActiveAction => EnsurePlayer().HasActiveAction;
        public bool HasExternalOverride => EnsurePlayer().HasExternalOverride;
        public bool AutoAdvanceInUpdate { get => _autoAdvanceInUpdate; set => _autoAdvanceInUpdate = value; }
        public Color Tint { get => _tint; set => _tint = value; }
        public float PaletteRow { get => _paletteRow; set => _paletteRow = value; }
        public Texture2D PaletteLutOverride { get => _paletteLutOverride; set => _paletteLutOverride = value; }
        public bool? ExternalFlipXOverride { get => _externalFlipXOverride; set { _externalFlipXOverride = value; ApplyMirrorFlip(); } }

        private void Awake() => EnsureInitialized();
        private void OnDisable() => ReleaseLeases();
        private void OnDestroy()
        {
            ReleaseLeases();
            if (_player != null) { _player.CancelAction(AnimEndReason.Disposed); _player.ActionEnded -= OnPlayerEnded; }
        }
        private void Update() { if (_autoAdvanceInUpdate) Advance(Time.deltaTime); }

        public void SetLibraryAsset(AnimLibraryAsset asset, bool resetState = true)
        {
            if (!ReferenceEquals(_libraryAsset, asset)) ReleaseLeases();
            _libraryAsset = asset;
            AnimLibraryBlob blob = asset != null ? asset.GetCompiled() : null;
            EnsurePlayer().SetLibrary(blob, resetState);
            if (resetState && blob != null && !string.IsNullOrWhiteSpace(_initialBaseClipId))
                EnsurePlayer().SetBaseClip(AnimStableId.From(_initialBaseClipId));
            ApplyMirrorFlip();
        }

        public void SetLibraryRuntime(AnimLibraryBlob blob, bool resetState = true)
        {
            if (_libraryAsset != null || !ReferenceEquals(EnsurePlayer().Library, blob)) ReleaseLeases();
            _libraryAsset = null;
            EnsurePlayer().SetLibrary(blob, resetState);
            ApplyMirrorFlip();
        }

        public void BindResidencyLeases(AtlasResidencyLease diffuseLease, AtlasResidencyLease normalLease = null)
            => BindResidencyLeases(0, diffuseLease, normalLease);

        /// <summary>按图集索引绑定异步驻留租约，完整支持多图集流式加载。</summary>
        public void BindResidencyLeases(int atlasIndex, AtlasResidencyLease diffuseLease, AtlasResidencyLease normalLease = null)
        {
            if (atlasIndex <= 0)
            {
                if (!ReferenceEquals(_diffuseLease0, diffuseLease)) { _diffuseLease0?.Dispose(); _diffuseLease0 = diffuseLease; }
                if (!ReferenceEquals(_normalLease0, normalLease)) { _normalLease0?.Dispose(); _normalLease0 = normalLease; }
                return;
            }
            _extraDiffuseLeases ??= new Dictionary<int, AtlasResidencyLease>();
            if (_extraDiffuseLeases.TryGetValue(atlasIndex, out AtlasResidencyLease prevD) && !ReferenceEquals(prevD, diffuseLease))
                prevD?.Dispose();
            if (diffuseLease != null) _extraDiffuseLeases[atlasIndex] = diffuseLease;
            else _extraDiffuseLeases.Remove(atlasIndex);

            _extraNormalLeases ??= new Dictionary<int, AtlasResidencyLease>();
            if (_extraNormalLeases.TryGetValue(atlasIndex, out AtlasResidencyLease prevN) && !ReferenceEquals(prevN, normalLease))
                prevN?.Dispose();
            if (normalLease != null) _extraNormalLeases[atlasIndex] = normalLease;
            else _extraNormalLeases.Remove(atlasIndex);
        }

        // ─────────────── 像素打击感 Juice API（零分配） ───────────────

        public void TriggerSquashStretch(float scaleX, float scaleY, float durationSeconds = 0.14f)
        {
            _squashTarget = new Vector2(Mathf.Clamp(scaleX, 0.4f, 1.8f), Mathf.Clamp(scaleY, 0.4f, 1.8f));
            _squashDur = Mathf.Max(0.01f, durationSeconds);
            _squashTime = _squashDur;
        }

        public void TriggerShake(float amplitudePixels, float durationSeconds = 0.16f)
        {
            _shakeAmpPx = Mathf.Max(0f, amplitudePixels);
            _shakeDur = Mathf.Max(0.01f, durationSeconds);
            _shakeTime = _shakeDur;
        }

        public void TriggerFlash(float durationSeconds = 0.08f)
        {
            _flashDur = Mathf.Max(0.01f, durationSeconds);
            _flashTime = _flashDur;
        }

        public PixelJuiceState CurrentJuiceState()
        {
            Vector2 sc = Vector2.one;
            if (_squashTime > 0f && _squashDur > 0f)
            {
                float k = _squashTime / _squashDur;
                sc = Vector2.LerpUnclamped(Vector2.one, _squashTarget, k * k);
            }
            Vector2 shake = Vector2.zero;
            if (_shakeTime > 0f && _shakeDur > 0f && _shakeAmpPx > 0f)
            {
                float k = _shakeTime / _shakeDur;
                float osc = Mathf.Sin((1f - k) * 42f);
                shake.x = Mathf.Round(osc * _shakeAmpPx * k);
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
            TickJuice((float)Math.Max(0d, dt));
            AdvanceCommon(dt, 0d, false);
        }

        public void AdvanceDistance(double meters) => AdvanceDistance(meters, 0d);

        /// <summary>确定性步距推进：同时传 fallbackDeltaSeconds 保证 Action 层、Enter 过渡与像素 Juice 永不冻结。</summary>
        public void AdvanceDistance(double meters, double fallbackDeltaSeconds)
        {
            if (fallbackDeltaSeconds > 0d) TickJuice((float)fallbackDeltaSeconds);
            AdvanceCommon(fallbackDeltaSeconds, meters, true);
        }

        public void DispatchExternalMarkers(ReadOnlySpan<AnimMarkerHit> markers)
        {
            for (int i = 0; i < markers.Length; i++) MarkerTriggered?.Invoke(markers[i]);
            ApplyMirrorFlip();
        }

        public void ResetForPool()
        {
            _externalFlipXOverride = null;
            _squashTime = _shakeTime = _flashTime = 0f;
            ReleaseLeases();
            EnsurePlayer().ResetForPool();
            if (_mirrorSpriteRenderer != null) _mirrorSpriteRenderer.flipX = false;
            ApplyMirrorFlip();
        }

        public bool TryGetPixelFramePose(out PixelFramePose pose)
        {
            LayeredAnimPlayer p = EnsurePlayer();
            AnimSampleResult sample = p.CurrentSample;
            AtlasResidencyLease dLease = GetDiffuseLease(sample.AtlasIndex);
            AtlasResidencyLease nLease = GetNormalLease(sample.AtlasIndex);
            return TryBuildPoseFromSample(_libraryAsset, p.Library, in sample, dLease, nLease,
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

            Texture2D diffuse = diffLease != null ? diffLease.Texture : (asset != null ? asset.GetDiffuseTexture(sample.AtlasIndex) : null);
            if (diffuse == null && asset != null && (!string.IsNullOrWhiteSpace(atlas.DiffuseAssetPath) || !string.IsNullOrWhiteSpace(asset.GetDiffuseAddress(sample.AtlasIndex))))
                return false;

            Rect uv;
            Vector2 nativeSize = new Vector2(atlas.CanvasWidth, atlas.CanvasHeight);
            if ((uint)sample.TrackIndex < (uint)lib.Tracks.Length)
            {
                ref AnimTrackBlob tr = ref lib.Tracks[sample.TrackIndex];
                int fIdx = tr.FrameStart + sample.FrameIndex;
                if ((uint)fIdx < (uint)lib.Frames.Length && lib.Frames[fIdx].HasCustomRect)
                {
                    ref AnimFrameBlob fr = ref lib.Frames[fIdx];
                    float texW = diffuse != null ? diffuse.width : Mathf.Max(1, atlas.CanvasWidth * atlas.Columns);
                    float texH = diffuse != null ? diffuse.height : Mathf.Max(1, atlas.CanvasHeight * atlas.Rows);
                    uv = new Rect(fr.PixelX / texW, (texH - fr.PixelY - fr.PixelH) / texH, fr.PixelW / texW, fr.PixelH / texH);
                    nativeSize = new Vector2(fr.PixelW, fr.PixelH);
                }
                else
                {
                    float invC = 1f / Mathf.Max(1, atlas.Columns), invR = 1f / Mathf.Max(1, atlas.Rows);
                    uv = new Rect(sample.CellCol * invC, (atlas.Rows - 1 - sample.CellRow) * invR, invC, invR);
                }
            }
            else
            {
                float invC = 1f / Mathf.Max(1, atlas.Columns), invR = 1f / Mathf.Max(1, atlas.Rows);
                uv = new Rect(sample.CellCol * invC, (atlas.Rows - 1 - sample.CellRow) * invR, invC, invR);
            }

            var pivot = new Vector2(0.5f, nativeSize.y > 0f ? atlas.FootRow / nativeSize.y : 0f);
            bool flipX = flipOverride ?? sample.MirrorX;
            bool invNormalX = flipOverride ?? sample.InvertNormalTangentX;

            // 严格按 sample.AtlasIndex 解析次级贴图，杜绝 Atlas 0 法线/自发光错绑到附加图集
            Texture2D normal = normLease != null ? normLease.Texture : (asset != null ? asset.GetDirectSecondaryTexture(sample.AtlasIndex, AnimSecondaryMapKind.Normal) : null);
            Texture2D emission = asset != null ? asset.GetDirectSecondaryTexture(sample.AtlasIndex, AnimSecondaryMapKind.Emission) : null;
            Texture2D mask = asset != null ? asset.GetDirectSecondaryTexture(sample.AtlasIndex, AnimSecondaryMapKind.Mask) : null;
            Texture2D pal = paletteOverride != null ? paletteOverride : (asset != null ? asset.GetDirectSecondaryTexture(sample.AtlasIndex, AnimSecondaryMapKind.Palette) : null);

            pose = new PixelFramePose(true, diffuse, normal, emission, mask, uv, pivot,
                nativeSize, atlas.PixelsPerUnit, flipX, invNormalX,
                tint, mirrorSr != null ? mirrorSr.sortingLayerID : fallbackLayer,
                mirrorSr != null ? mirrorSr.sortingOrder : fallbackOrder, sample, pal, juice);
            return true;
        }

        private AtlasResidencyLease GetDiffuseLease(int atlasIndex)
            => atlasIndex <= 0 ? _diffuseLease0 : (_extraDiffuseLeases != null && _extraDiffuseLeases.TryGetValue(atlasIndex, out var l) ? l : null);

        private AtlasResidencyLease GetNormalLease(int atlasIndex)
            => atlasIndex <= 0 ? _normalLease0 : (_extraNormalLeases != null && _extraNormalLeases.TryGetValue(atlasIndex, out var l) ? l : null);

        private void AdvanceCommon(double dt, double dist, bool byDist)
        {
            int mStart = _markerCursor, eStart = _endedCursor;
            Span<AnimMarkerHit> mSlice = mStart < _markerScratch.Length ? _markerScratch.AsSpan(mStart) : Span<AnimMarkerHit>.Empty;
            Span<AnimActionEndedNotice> eSlice = eStart < _endedScratch.Length ? _endedScratch.AsSpan(eStart) : Span<AnimActionEndedNotice>.Empty;
            int mCount, eCount;
            if (byDist) EnsurePlayer().AdvanceDistanceDeferred(dist, dt, mSlice, out mCount, eSlice, out eCount);
            else EnsurePlayer().AdvanceDeferred(dt, mSlice, out mCount, eSlice, out eCount);

            _markerCursor = mStart + mCount; _endedCursor = eStart + eCount;
            try
            {
                ApplyMirrorFlip();
                for (int i = 0; i < mCount; i++) MarkerTriggered?.Invoke(_markerScratch[mStart + i]);
                for (int i = 0; i < eCount; i++) ActionEnded?.Invoke(_endedScratch[eStart + i].Handle, _endedScratch[eStart + i].Reason);
            }
            finally { _markerCursor = mStart; _endedCursor = eStart; }
        }

        private void TickJuice(float dt)
        {
            if (!float.IsFinite(dt) || dt <= 0f) return;
            if (_squashTime > 0f) _squashTime = Mathf.Max(0f, _squashTime - dt);
            if (_shakeTime > 0f) _shakeTime = Mathf.Max(0f, _shakeTime - dt);
            if (_flashTime > 0f) _flashTime = Mathf.Max(0f, _flashTime - dt);
        }

        private void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;
            AnimLibraryBlob blob = _libraryAsset != null ? _libraryAsset.GetCompiled() : null;
            _player = new LayeredAnimPlayer(blob);
            _player.ActionEnded += OnPlayerEnded;
            if (blob != null && !string.IsNullOrWhiteSpace(_initialBaseClipId))
                _player.SetBaseClip(AnimStableId.From(_initialBaseClipId));
        }

        private LayeredAnimPlayer EnsurePlayer() { EnsureInitialized(); return _player; }
        private void OnPlayerEnded(AnimActionHandle h, AnimEndReason r) => ActionEnded?.Invoke(h, r);
        private void ApplyMirrorFlip() { if (_mirrorSpriteRenderer != null && _player != null && _player.CurrentSample.IsValidFrame) _mirrorSpriteRenderer.flipX = _externalFlipXOverride ?? _player.CurrentSample.MirrorX; }

        private void ReleaseLeases()
        {
            _diffuseLease0?.Dispose(); _diffuseLease0 = null;
            _normalLease0?.Dispose(); _normalLease0 = null;
            if (_extraDiffuseLeases != null) { foreach (var l in _extraDiffuseLeases.Values) l?.Dispose(); _extraDiffuseLeases.Clear(); }
            if (_extraNormalLeases != null) { foreach (var l in _extraNormalLeases.Values) l?.Dispose(); _extraNormalLeases.Clear(); }
        }
    }

    /// <summary>
    /// 零错位纸娃娃从层（武器 / 披风 / 头饰 / 护甲）：共享宿主时钟、方向、翻转与像素 Juice，零额外状态机开销。
    /// </summary>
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

        public void Configure(PixelAnimationPlayerBehaviour master, AnimLibraryAsset layerLibrary, int sortingOrderOffset = 1)
        { _master = master; _layerLibrary = layerLibrary; _sortingOrderOffset = sortingOrderOffset; }

        public bool TryGetPixelFramePose(out PixelFramePose pose)
        {
            pose = default;
            if (_master == null || _layerLibrary == null) return false;
            AnimLibraryBlob layerBlob = _layerLibrary.GetCompiled();
            AnimSampleResult ms = _master.CurrentSample;
            if (layerBlob == null || !ms.IsValidFrame) return false;
            if (!layerBlob.TryGetClipIndex(ms.ClipId, out int cIdx) || !layerBlob.TryGetTrackIndex(cIdx, ms.Direction, out int tIdx))
                return false;

            ref AnimClipBlob clip = ref layerBlob.Clips[cIdx];
            ref AnimTrackBlob tr = ref layerBlob.Tracks[tIdx];
            double dur = tr.TotalDurationSeconds;
            if (tr.FrameCount <= 0 || dur <= 0d) return false;
            double t = clip.LoopMode == AnimLoopMode.Loop ? AnimMath.WrapTime(ms.ClipTimeSeconds, dur) : Math.Min(ms.ClipTimeSeconds, dur);
            int fOff = layerBlob.FindFrameOffset(in tr, t);
            ref AnimFrameBlob fr = ref layerBlob.Frames[tr.FrameStart + fOff];

            var layerSample = new AnimSampleResult(
                AnimSampleStatus.Ok, ms.ActiveLayer, clip.ClipId, cIdx, tIdx, tr.Direction, fOff,
                fr.CellCol, fr.CellRow, tr.MirrorX, tr.InvertNormalTangentX,
                Math.Min(1d, Math.Max(0d, t / dur)), t, 0f, 0f,
                layerBlob.TryGetAtlas(tr.AtlasIndex, out AnimAtlasBlob at) && at.HasSecondaryMap(AnimSecondaryMapKind.Normal), tr.AtlasIndex);

            PixelJuiceState mJuice = _master.CurrentJuiceState();
            PixelJuiceState juice = _paletteRow >= 0f ? new PixelJuiceState(mJuice.ScaleMultiplier, mJuice.PixelOffset, mJuice.FlashAmount, _paletteRow) : mJuice;
            int sortOrder = _master.TryGetPixelFramePose(out PixelFramePose mPose) ? mPose.SortingOrder + _sortingOrderOffset : _sortingOrderOffset;
            int sortLayer = mPose.IsValid ? mPose.SortingLayerId : 0;

            return PixelAnimationPlayerBehaviour.TryBuildPoseFromSample(_layerLibrary, layerBlob, in layerSample,
                null, null, _master.ExternalFlipXOverride, _tint * _master.Tint, null, sortLayer, sortOrder,
                _paletteLutOverride, in juice, out pose);
        }
    }
}
