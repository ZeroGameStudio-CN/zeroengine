using System;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    /// <summary>
    /// Hero 角色薄表现宿主：托管纯 C# LayeredAnimPlayer，对外实现 IActorAnimationDriver 与 IPixelFramePoseSource。
    /// 可选同步镜像至 SpriteRenderer（供 SceneView 拾取与过渡期渲染兼容），不创建或销毁运行时对象。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PixelAnimationPlayerBehaviour : MonoBehaviour, IActorAnimationDriver, IPixelFramePoseSource
    {
        private const int MarkerBufferCapacity = 32;
        private const int EndedBufferCapacity = 8;

        [Header("动作库与默认状态")]
        [SerializeField, InspectorName("动作库资产")] private AnimLibraryAsset _libraryAsset;
        [SerializeField, InspectorName("初始默认动作 ID")] private string _initialBaseClipId = "idle";
        [SerializeField, InspectorName("自动随 Update 推进")] private bool _autoAdvanceInUpdate = true;

        [Header("可选渲染同步")]
        [SerializeField, InspectorName("同步目标 SpriteRenderer（可选）")] private SpriteRenderer _mirrorSpriteRenderer;
        [SerializeField, InspectorName("渲染染色")] private Color _tint = Color.white;
        [SerializeField, InspectorName("排序层 ID")] private int _sortingLayerId;
        [SerializeField, InspectorName("排序顺序")] private int _sortingOrder;

        private readonly AnimMarkerHit[] _markerScratch = new AnimMarkerHit[MarkerBufferCapacity];
        private readonly AnimActionEndedNotice[] _endedScratch = new AnimActionEndedNotice[EndedBufferCapacity];
        private int _markerScratchInUse;
        private int _endedScratchInUse;
        private LayeredAnimPlayer _player;
        private AtlasResidencyLease _diffuseLease;
        private AtlasResidencyLease _normalLease;
        private bool _initialized;

        public event Action<AnimActionHandle, AnimEndReason> ActionEnded;
        public event Action<AnimMarkerHit> MarkerTriggered;

        public AnimLibraryAsset LibraryAsset => _libraryAsset;
        public AnimLibraryDef ActiveLibrary => EnsurePlayer().Library;
        public AnimSampleResult CurrentSample => EnsurePlayer().CurrentSample;
        public AnimDirection8 Direction => EnsurePlayer().Direction;
        public bool HasActiveAction => EnsurePlayer().HasActiveAction;
        public bool HasExternalOverride => EnsurePlayer().HasExternalOverride;

        public bool AutoAdvanceInUpdate
        {
            get => _autoAdvanceInUpdate;
            set => _autoAdvanceInUpdate = value;
        }

        public Color Tint
        {
            get => _tint;
            set => _tint = value;
        }

        private void Awake()
        {
            EnsureInitialized();
        }

        private void OnDisable()
        {
            ReleaseResidencyLeases();
        }

        private void OnDestroy()
        {
            ReleaseResidencyLeases();
            if (_player != null)
            {
                _player.CancelAction(AnimEndReason.Disposed);
                _player.ActionEnded -= HandlePlayerActionEnded;
            }
        }

        private void Update()
        {
            if (!_autoAdvanceInUpdate)
            {
                return;
            }

            Advance(Time.deltaTime);
        }

        public void SetLibraryAsset(AnimLibraryAsset asset, bool resetState = true)
        {
            if (!ReferenceEquals(_libraryAsset, asset))
            {
                ReleaseResidencyLeases();
            }

            _libraryAsset = asset;
            AnimLibraryDef compiled = asset != null ? asset.GetCompiled() : null;
            EnsurePlayer().SetLibrary(compiled, resetState);
            if (resetState && !string.IsNullOrWhiteSpace(_initialBaseClipId) && compiled != null)
            {
                EnsurePlayer().SetBaseClip(AnimStableId.From(_initialBaseClipId));
            }

            ApplyMirrorFlipIfPresent();
        }

        public void SetLibraryRuntime(AnimLibraryDef library, bool resetState = true)
        {
            ReleaseResidencyLeases();
            _libraryAsset = null;
            EnsurePlayer().SetLibrary(library, resetState);
            ApplyMirrorFlipIfPresent();
        }

        /// <summary>绑定异步贴图驻留租约（停用或回池时自动归还引用；重复传入同一租约不误释放）。</summary>
        public void BindResidencyLeases(AtlasResidencyLease diffuseLease, AtlasResidencyLease normalLease = null)
        {
            if (!ReferenceEquals(_diffuseLease, diffuseLease))
            {
                _diffuseLease?.Dispose();
                _diffuseLease = diffuseLease;
            }

            if (!ReferenceEquals(_normalLease, normalLease))
            {
                _normalLease?.Dispose();
                _normalLease = normalLease;
            }
        }

        public void SetDirection(AnimDirection8 direction)
        {
            EnsurePlayer().SetDirection(direction);
            ApplyMirrorFlipIfPresent();
        }

        public void SetBaseClip(AnimStableId clipId)
        {
            EnsurePlayer().SetBaseClip(clipId);
            ApplyMirrorFlipIfPresent();
        }

        public AnimActionHandle PlayAction(AnimStableId clipId, int priority = 0, double speed = 1d, bool allowSamePriorityRestart = true)
        {
            AnimActionHandle handle = EnsurePlayer().PlayAction(clipId, priority, speed, allowSamePriorityRestart);
            ApplyMirrorFlipIfPresent();
            return handle;
        }

        public bool RequestActionExit(AnimActionHandle handle) => EnsurePlayer().RequestActionExit(handle);

        public AnimActionHandle TryQueueCancelAction(AnimStableId nextClipId, AnimStableId requiredWindowId, int priority = 0, double speed = 1d)
            => EnsurePlayer().TryQueueCancelAction(nextClipId, requiredWindowId, priority, speed);

        public void CancelAction(AnimEndReason reason = AnimEndReason.Interrupted)
        {
            EnsurePlayer().CancelAction(reason);
            ApplyMirrorFlipIfPresent();
        }

        public bool IsWindowActive(AnimStableId windowId) => EnsurePlayer().IsWindowActive(windowId);

        public bool TryGetSocket(AnimStableId socketId, out AnimSocketSample socket) => EnsurePlayer().TryGetSocket(socketId, out socket);

        public AnimSpeedLease AcquireSpeedLease(double multiplier) => EnsurePlayer().AcquireSpeedLease(multiplier);

        public AnimExternalOverrideLease AcquireExternalOverride(Func<bool> ownerStillAlive = null)
            => EnsurePlayer().AcquireExternalOverride(ownerStillAlive);

        public void SetChannel(AnimStableId channelId, float value) => EnsurePlayer().SetChannel(channelId, value);

        public float GetChannel(AnimStableId channelId, float defaultValue = 0f) => EnsurePlayer().GetChannel(channelId, defaultValue);

        public void Advance(double deltaSeconds)
        {
            AdvanceCore(isDistance: false, deltaSeconds);
        }

        public void AdvanceDistance(double distanceMeters)
        {
            AdvanceCore(isDistance: true, distanceMeters);
        }

        private void AdvanceCore(bool isDistance, double value)
        {
            int markerOffset = _markerScratchInUse;
            int endedOffset = _endedScratchInUse;
            Span<AnimMarkerHit> markerSlice = markerOffset < _markerScratch.Length
                ? _markerScratch.AsSpan(markerOffset)
                : Span<AnimMarkerHit>.Empty;
            Span<AnimActionEndedNotice> endedSlice = endedOffset < _endedScratch.Length
                ? _endedScratch.AsSpan(endedOffset)
                : Span<AnimActionEndedNotice>.Empty;

            LayeredAnimPlayer player = EnsurePlayer();
            int markerCount;
            int endedCount;
            if (isDistance)
            {
                player.AdvanceDistanceDeferred(value, markerSlice, out markerCount, endedSlice, out endedCount);
            }
            else
            {
                player.AdvanceDeferred(value, markerSlice, out markerCount, endedSlice, out endedCount);
            }

            _markerScratchInUse = markerOffset + markerCount;
            _endedScratchInUse = endedOffset + endedCount;
            try
            {
                ApplyMirrorFlipIfPresent();
                for (int i = 0; i < markerCount; i++)
                {
                    MarkerTriggered?.Invoke(_markerScratch[markerOffset + i]);
                }

                for (int i = 0; i < endedCount; i++)
                {
                    AnimActionEndedNotice notice = _endedScratch[endedOffset + i];
                    ActionEnded?.Invoke(notice.Handle, notice.Reason);
                }

                ApplyMirrorFlipIfPresent();
            }
            finally
            {
                _markerScratchInUse = markerOffset;
                _endedScratchInUse = endedOffset;
            }
        }

        public void ResetForPool()
        {
            ReleaseResidencyLeases();
            EnsurePlayer().ResetForPool();
            if (_mirrorSpriteRenderer != null)
            {
                _mirrorSpriteRenderer.flipX = false;
            }

            ApplyMirrorFlipIfPresent();
        }

        public AnimDebugSnapshot GetDebugSnapshot() => EnsurePlayer().GetDebugSnapshot();

        /// <summary>供外部（如 Timeline 轨）转发区间采到的事件标记。</summary>
        public void DispatchExternalMarkers(ReadOnlySpan<AnimMarkerHit> markers)
        {
            for (int i = 0; i < markers.Length; i++)
            {
                MarkerTriggered?.Invoke(markers[i]);
            }

            ApplyMirrorFlipIfPresent();
        }

        public bool TryGetPixelFramePose(out PixelFramePose pose)
        {
            LayeredAnimPlayer player = EnsurePlayer();
            AnimSampleResult sample = player.CurrentSample;
            AnimLibraryDef library = player.Library;
            if (!sample.IsValidFrame || library == null || library.Atlas == null)
            {
                pose = default;
                return false;
            }

            Texture2D diffuse = ResolveDiffuseTexture();
            if (_diffuseLease != null && !_diffuseLease.IsReady)
            {
                // Addressables 异步流送尚未就绪：逻辑照常推进，渲染安全跳过。
                pose = default;
                return false;
            }

            if (diffuse == null && !string.IsNullOrWhiteSpace(library.Atlas.DiffuseAssetPath))
            {
                // 已声明外部/流送漫反射图集但尚未绑定就绪：避免输出空贴图姿态。
                pose = default;
                return false;
            }

            AnimAtlasSpec atlas = library.Atlas;
            float invCols = 1f / Mathf.Max(1, atlas.Columns);
            float invRows = 1f / Mathf.Max(1, atlas.Rows);
            // 图集默认从上到下编号 row=0..Rows-1，转 Unity UV（原点左下角）。
            float u = sample.CellCol * invCols;
            float v = (atlas.Rows - 1 - sample.CellRow) * invRows;
            var uvRect = new Rect(u, v, invCols, invRows);
            var pivot = new Vector2(0.5f, atlas.CanvasHeight > 0 ? (float)atlas.FootRow / atlas.CanvasHeight : 0f);
            var nativeSize = new Vector2(atlas.CanvasWidth, atlas.CanvasHeight);

            int sortLayer = _mirrorSpriteRenderer != null ? _mirrorSpriteRenderer.sortingLayerID : _sortingLayerId;
            int sortOrder = _mirrorSpriteRenderer != null ? _mirrorSpriteRenderer.sortingOrder : _sortingOrder;
            Texture2D normal = ResolveSecondaryTexture(AnimSecondaryMapKind.Normal, _normalLease);
            Texture2D emission = _libraryAsset != null ? _libraryAsset.GetDirectSecondaryTexture(AnimSecondaryMapKind.Emission) : null;
            Texture2D mask = _libraryAsset != null ? _libraryAsset.GetDirectSecondaryTexture(AnimSecondaryMapKind.Mask) : null;

            pose = new PixelFramePose(
                true,
                diffuse,
                normal,
                emission,
                mask,
                uvRect,
                pivot,
                nativeSize,
                atlas.PixelsPerUnit,
                sample.MirrorX,
                sample.InvertNormalTangentX,
                _tint,
                sortLayer,
                sortOrder,
                sample);
            return true;
        }

        private void EnsureInitialized()
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            AnimLibraryDef compiled = _libraryAsset != null ? _libraryAsset.GetCompiled() : null;
            _player = new LayeredAnimPlayer(compiled);
            _player.ActionEnded += HandlePlayerActionEnded;
            if (compiled != null && !string.IsNullOrWhiteSpace(_initialBaseClipId))
            {
                _player.SetBaseClip(AnimStableId.From(_initialBaseClipId));
            }
        }

        private LayeredAnimPlayer EnsurePlayer()
        {
            EnsureInitialized();
            return _player;
        }

        private void HandlePlayerActionEnded(AnimActionHandle handle, AnimEndReason reason)
        {
            ActionEnded?.Invoke(handle, reason);
        }

        private void ApplyMirrorFlipIfPresent()
        {
            if (_mirrorSpriteRenderer != null && _player != null && _player.CurrentSample.IsValidFrame)
            {
                _mirrorSpriteRenderer.flipX = _player.CurrentSample.MirrorX;
            }
        }

        private Texture2D ResolveDiffuseTexture()
        {
            if (_diffuseLease != null)
            {
                return _diffuseLease.Texture;
            }

            return _libraryAsset != null ? _libraryAsset.DiffuseTexture : null;
        }

        private Texture2D ResolveSecondaryTexture(AnimSecondaryMapKind kind, AtlasResidencyLease lease)
        {
            if (lease != null)
            {
                return lease.Texture;
            }

            return _libraryAsset != null ? _libraryAsset.GetDirectSecondaryTexture(kind) : null;
        }

        private void ReleaseResidencyLeases()
        {
            _diffuseLease?.Dispose();
            _diffuseLease = null;
            _normalLease?.Dispose();
            _normalLease = null;
        }
    }
}
