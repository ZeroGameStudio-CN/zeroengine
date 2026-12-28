using System;
using UnityEngine;
using ZeroEngine.TCE;

namespace ZeroEngine.TCE.Presentation
{
    public interface ITcePresentationEffectSettings
    {
        TcePresentationPlaybackSettings Settings { get; }
    }

    public abstract class TcePresentationEffect<TData> : TceEffect<TData>
        where TData : TceEffectData, ITcePresentationEffectSettings
    {
        private static readonly TcePresentationPlaybackSettings DefaultSettings = new();
        private TcePresentationPlayer cachedPlayer;

        public override void Execute(ITceActor target, object source)
        {
            ITceActor resolved = ResolveTarget(target, source);
            TcePresentationPlaybackSettings settings = Data.Settings ?? DefaultSettings;
            var request = new TceVisualSnapshotRequest(settings.Offset, settings.Direction, settings.CopyMainTexture);
            if (!TryCaptureSnapshot(resolved, source, request, out TceVisualSnapshot snapshot))
                return;

            TcePresentationPlayer player = cachedPlayer;
            if (player == null || !player.IsAlive)
                cachedPlayer = player = new TcePresentationPlayer();

            player.PlayDetached(snapshot, settings, Context.Clock);
        }

        private static bool TryCaptureSnapshot(
            ITceActor resolved,
            object source,
            TceVisualSnapshotRequest request,
            out TceVisualSnapshot snapshot)
        {
            if (TryResolveAndCapture(resolved, request, out snapshot))
                return snapshot != null;

            object resolvedNative = resolved?.NativeObject;
            if (!ReferenceEquals(resolvedNative, resolved) && TryResolveAndCapture(resolvedNative, request, out snapshot))
                return snapshot != null;

            if (TryResolveAndCapture(source, request, out snapshot))
                return snapshot != null;

            if (source is ITceActor sourceActor)
            {
                object sourceNative = sourceActor.NativeObject;
                if (!ReferenceEquals(sourceNative, source) && TryResolveAndCapture(sourceNative, request, out snapshot))
                    return snapshot != null;
            }

            snapshot = null;
            return false;
        }

        private static bool TryResolveAndCapture(
            object candidate,
            TceVisualSnapshotRequest request,
            out TceVisualSnapshot snapshot)
        {
            switch (candidate)
            {
                case ITcePresentationSource customSource:
                    if (!customSource.TryCaptureSnapshot(request, out snapshot))
                        snapshot = null;
                    return true;
                case GameObject gameObject when gameObject:
                    if (!TceRendererSnapshotSource.TryCaptureFromGameObject(gameObject, request, out snapshot))
                        snapshot = null;
                    return true;
                case Component component when component:
                    if (!TceRendererSnapshotSource.TryCaptureFromGameObject(component.gameObject, request, out snapshot))
                        snapshot = null;
                    return true;
                default:
                    snapshot = null;
                    return false;
            }
        }
    }

    public sealed class SpawnSnapshotEffect : TcePresentationEffect<SpawnSnapshotEffectData>
    {
    }

    [Serializable]
    [TceComponentDoc(
        TceComponentDocCategory.Effect,
        "zeroengine.tce.presentation.effect.spawn_snapshot",
        "Spawn Snapshot",
        "Captures and plays a visual-only snapshot of the resolved target.",
        "Use this effect for generic afterimages and visual echoes. It never applies gameplay damage, spawns projectiles, changes stats, or dispatches gameplay events.")]
    public sealed class SpawnSnapshotEffectData : TceEffectData<SpawnSnapshotEffect>, ITcePresentationEffectSettings
    {
        [TceFieldDoc("Visual playback settings used by this presentation effect.")]
        public TcePresentationPlaybackSettings Settings = new();

        TcePresentationPlaybackSettings ITcePresentationEffectSettings.Settings => Settings;
    }

    public sealed class SpawnSoulGhostEffect : TcePresentationEffect<SpawnSoulGhostEffectData>
    {
    }

    [Serializable]
    [TceComponentDoc(
        TceComponentDocCategory.Effect,
        "zeroengine.tce.presentation.effect.spawn_soul_ghost",
        "Spawn Soul Ghost",
        "Captures and plays a soul-ghost style visual snapshot of the resolved target.",
        "Use this effect for hit ghosts and stylized mesh echoes. The effect is visual-only and keeps gameplay replay in project adapters.")]
    public sealed class SpawnSoulGhostEffectData : TceEffectData<SpawnSoulGhostEffect>, ITcePresentationEffectSettings
    {
        public SpawnSoulGhostEffectData()
        {
            Settings.Style = TcePresentationStyle.SoulGhost;
        }

        [TceFieldDoc("Visual playback settings used by this soul ghost presentation effect.")]
        public TcePresentationPlaybackSettings Settings = new();

        TcePresentationPlaybackSettings ITcePresentationEffectSettings.Settings => Settings;
    }
}
