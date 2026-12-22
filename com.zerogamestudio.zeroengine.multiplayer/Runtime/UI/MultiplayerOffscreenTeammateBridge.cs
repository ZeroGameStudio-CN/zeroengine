#if ZE_MULTIPLAYER_HAS_UI
using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.UI.Offscreen;

namespace ZeroEngine.Multiplayer.UI
{
    /// <summary>
    /// Snapshot describing one remote teammate candidate for <see cref="OffscreenMarkerOverlay"/>.
    /// </summary>
    public readonly struct MultiplayerOffscreenTeammateMarker
    {
        public readonly int SeatIndex;
        public readonly Vector3 WorldPosition;
        public readonly bool IsDowned;
        public readonly bool IsBeingRescued;
        public readonly Sprite Icon;
        public readonly Color? ColorOverride;

        public MultiplayerOffscreenTeammateMarker(
            int seatIndex,
            Vector3 worldPosition,
            bool isDowned = false,
            bool isBeingRescued = false,
            Sprite icon = null,
            Color? colorOverride = null)
        {
            SeatIndex = seatIndex;
            WorldPosition = worldPosition;
            IsDowned = isDowned;
            IsBeingRescued = isBeingRescued;
            Icon = icon;
            ColorOverride = colorOverride;
        }
    }

    /// <summary>
    /// Reusable inter-package bridge between <c>ZeroEngine.Multiplayer</c> and <c>ZeroEngine.UI.Offscreen</c>.
    /// Submits off-screen living and downed teammates directly into the shared <see cref="OffscreenMarkerOverlay"/>
    /// with deterministic per-seat target IDs, rescue priority escalation, and zero game-HUD coupling.
    /// </summary>
    public static class MultiplayerOffscreenTeammateBridge
    {
        public const int TargetIdBase = 0x5A454D50;
        public const int TeammatePriority = 140;
        public const int TeammateDownedPriority = 220;

        private static readonly Color FallbackTeammateColor = new(0.32f, 0.78f, 1.00f, 0.94f);
        private static readonly Color FallbackTeammateDownedColor = new(1.00f, 0.24f, 0.30f, 1.00f);

        public static int ResolveTargetId(int seatIndex) => unchecked(TargetIdBase + seatIndex);

        public static int Submit(
            OffscreenMarkerOverlay overlay,
            Camera camera,
            Vector3 referenceWorldPosition,
            IReadOnlyList<MultiplayerOffscreenTeammateMarker> teammates,
            float minDistance = 5f,
            float maxDistance = 50f,
            Func<Vector3, bool> visibilityFilter = null)
        {
            if (!overlay || !camera || teammates == null || teammates.Count == 0)
                return 0;

            float span = Mathf.Max(0.01f, maxDistance - minDistance);
            int submitted = 0;
            for (int i = 0; i < teammates.Count; i++)
            {
                MultiplayerOffscreenTeammateMarker mate = teammates[i];
                if (visibilityFilter != null && !visibilityFilter(mate.WorldPosition))
                    continue;

                Vector3 vp = camera.WorldToViewportPoint(mate.WorldPosition);
                if (!IsOffScreenViewport(vp))
                    continue;

                float distance = Vector3.Distance(referenceWorldPosition, mate.WorldPosition);
                float distNorm = Mathf.Clamp01((distance - minDistance) / span);
                float alpha = mate.IsDowned ? 1f : Mathf.Lerp(1f, 0.65f, distNorm);
                float urgency = mate.IsDowned ? (mate.IsBeingRescued ? 0.35f : 0.92f) : 0f;
                float scale = mate.IsDowned ? 1.08f : 0.96f;
                int priority = mate.IsDowned ? TeammateDownedPriority : TeammatePriority;

#if ZE_MULTIPLAYER_HAS_UI_OFFSCREEN_TEAMMATE
                OffscreenMarkerKind kind = mate.IsDowned
                    ? OffscreenMarkerKind.TeammateDowned
                    : OffscreenMarkerKind.Teammate;
                Color? colorOverride = mate.ColorOverride;
#else
                OffscreenMarkerKind kind = OffscreenMarkerKind.Guidance;
                Color? colorOverride = mate.ColorOverride ?? (mate.IsDowned ? FallbackTeammateDownedColor : FallbackTeammateColor);
#endif

                overlay.Submit(new OffscreenMarkerRequest(
                    targetId: ResolveTargetId(mate.SeatIndex),
                    worldPosition: mate.WorldPosition,
                    kind: kind,
                    priority: priority,
                    alpha: alpha,
                    icon: mate.Icon,
                    pulseAge: 0f,
                    scaleMultiplier: scale,
                    ignoreViewportOnScreenTest: true,
                    urgency: urgency,
                    distanceNormalized: distNorm,
                    colorOverride: colorOverride));
                submitted++;
            }

            return submitted;
        }

#if ZE_MULTIPLAYER_HAS_UI_OFFSCREEN_TEAMMATE
        /// <summary>
        /// Binds a zero-allocation teammate contributor onto the shared <see cref="OffscreenMarkerOverlay"/> singleton.
        /// Dispose the returned lease when the multiplayer session ends to detach cleanly.
        /// </summary>
        public static IDisposable BindSharedOverlay(
            Func<Vector3?> referencePositionProvider,
            Action<List<MultiplayerOffscreenTeammateMarker>> teammateCollector,
            float minDistance = 5f,
            float maxDistance = 50f,
            Func<Vector3, bool> visibilityFilter = null)
        {
            if (referencePositionProvider == null)
                throw new ArgumentNullException(nameof(referencePositionProvider));
            if (teammateCollector == null)
                throw new ArgumentNullException(nameof(teammateCollector));

            return new SharedOverlayBinding(
                referencePositionProvider,
                teammateCollector,
                minDistance,
                maxDistance,
                visibilityFilter);
        }

        private sealed class SharedOverlayBinding : IDisposable
        {
            private readonly Func<Vector3?> referencePositionProvider;
            private readonly Action<List<MultiplayerOffscreenTeammateMarker>> teammateCollector;
            private readonly float minDistance;
            private readonly float maxDistance;
            private readonly Func<Vector3, bool> visibilityFilter;
            private readonly List<MultiplayerOffscreenTeammateMarker> scratch = new(4);
            private readonly Action<OffscreenMarkerOverlay, Camera> callback;
            private bool disposed;

            public SharedOverlayBinding(
                Func<Vector3?> referencePositionProvider,
                Action<List<MultiplayerOffscreenTeammateMarker>> teammateCollector,
                float minDistance,
                float maxDistance,
                Func<Vector3, bool> visibilityFilter)
            {
                this.referencePositionProvider = referencePositionProvider;
                this.teammateCollector = teammateCollector;
                this.minDistance = minDistance;
                this.maxDistance = maxDistance;
                this.visibilityFilter = visibilityFilter;
                callback = HandleOverlayRender;
                OffscreenMarkerOverlay.RegisterSharedContributor(callback);
            }

            private void HandleOverlayRender(OffscreenMarkerOverlay overlay, Camera camera)
            {
                if (disposed || !overlay || !camera) return;
                Vector3? reference = referencePositionProvider();
                if (!reference.HasValue) return;
                scratch.Clear();
                teammateCollector(scratch);
                if (scratch.Count == 0) return;
                Submit(overlay, camera, reference.Value, scratch, minDistance, maxDistance, visibilityFilter);
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                OffscreenMarkerOverlay.UnregisterSharedContributor(callback);
                scratch.Clear();
            }
        }
#endif

        private static bool IsOffScreenViewport(Vector3 vp)
            => vp.z < 0f || vp.x < -0.01f || vp.x > 1.01f || vp.y < -0.01f || vp.y > 1.01f;
    }
}
#endif
