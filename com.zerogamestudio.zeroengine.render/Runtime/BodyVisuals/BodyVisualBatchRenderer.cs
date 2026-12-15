using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Batches steady-state BodyVisual silhouette draws and BodyVisibleBounds GPU reductions into
    /// a single SRP CommandBuffer executed once per frame at RenderPipelineManager.beginCameraRendering,
    /// avoiding mid-LateUpdate Graphics.ExecuteCommandBuffer / Graphics.Blit sync stalls.
    /// </summary>
    internal static class BodyVisualBatchRenderer
    {
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int FlipId = Shader.PropertyToID("_Flip");
        private static readonly int RendererColorId = Shader.PropertyToID("_RendererColor");
        private static readonly int TempTilesId = Shader.PropertyToID("_ZeroEngineBodyBoundsTiles");

        internal readonly struct SpriteMaskDrawOp
        {
            public readonly Mesh Mesh;
            public readonly Matrix4x4 Matrix;
            public readonly Material Material;
            public readonly Texture MainTex;
            public readonly Vector4 Flip;
            public readonly Color RendererColor;

            public SpriteMaskDrawOp(Mesh mesh, Matrix4x4 matrix, Material material, Texture mainTex, Vector4 flip, Color rendererColor)
            {
                Mesh = mesh;
                Matrix = matrix;
                Material = material;
                MainTex = mainTex;
                Flip = flip;
                RendererColor = rendererColor;
            }
        }

        private struct SilhouettePass
        {
            public RenderTexture Target;
            public int OpStart;
            public int OpCount;
            public bool Superseded;
            public int Token;
            public BodyVisual.SharedSilhouette SharedOwner;
            public BodyVisual OwnOwner;
            public ulong PendingSignature;
            public int PendingFrame;
        }

        private struct BoundsReducePass
        {
            public RenderTexture Mask;
            public RenderTexture Extent;
            public Material Reducer;
            public BodyVisibleBounds.Layout Layout;
            public uint PassId;
        }

        private static readonly List<SilhouettePass> SilhouettePasses = new(16);
        private static readonly List<SpriteMaskDrawOp> DrawOps = new(32);
        private static readonly List<BoundsReducePass> BoundsPasses = new(16);
        private static readonly MaterialPropertyBlock SharedMpb = new();
        private static CommandBuffer sharedCmd;
        private static bool subscribed;
        private static int nextToken = 1;
        private static int lastQueuedFrame = -1;

        public static bool IsDeferredBatchAvailable =>
            Application.isPlaying && GraphicsSettings.currentRenderPipeline != null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            if (subscribed)
            {
                RenderPipelineManager.beginCameraRendering -= HandleBeginCameraRendering;
                subscribed = false;
            }
            DiscardUnflushed();
            nextToken = 1;
            lastQueuedFrame = -1;
            if (sharedCmd != null)
            {
                sharedCmd.Release();
                sharedCmd = null;
            }
        }

        private static void EnsureSubscribed()
        {
            if (subscribed) return;
            RenderPipelineManager.beginCameraRendering += HandleBeginCameraRendering;
            subscribed = true;
        }

        private static void PruneStaleFrameIfNeeded()
        {
            int frame = Time.frameCount;
            if (lastQueuedFrame != -1 && lastQueuedFrame != frame && (SilhouettePasses.Count > 0 || BoundsPasses.Count > 0))
                DiscardUnflushed();
            lastQueuedFrame = frame;
        }

        private static void DiscardUnflushed()
        {
            for (int i = 0; i < SilhouettePasses.Count; i++)
            {
                var pass = SilhouettePasses[i];
                if (pass.Superseded) continue;
                pass.SharedOwner?.CancelDeferredRender(pass.Token);
                pass.OwnOwner?.CancelDeferredRender(pass.Token);
            }
            for (int i = 0; i < BoundsPasses.Count; i++)
            {
                var bp = BoundsPasses[i];
                if (bp.Layout != null)
                {
                    bp.Layout.QueuedForCurrentFrame = false;
                    bp.Layout.Rendered = false;
                }
            }
            SilhouettePasses.Clear();
            DrawOps.Clear();
            BoundsPasses.Clear();
        }

        public static void Invalidate(RenderTexture target)
        {
            if (target is null) return;
            for (int i = 0; i < SilhouettePasses.Count; i++)
            {
                var pass = SilhouettePasses[i];
                if (!pass.Superseded && ReferenceEquals(pass.Target, target))
                {
                    pass.Superseded = true;
                    SilhouettePasses[i] = pass;
                    pass.SharedOwner?.CancelDeferredRender(pass.Token);
                    pass.OwnOwner?.CancelDeferredRender(pass.Token);
                }
            }
            for (int i = BoundsPasses.Count - 1; i >= 0; i--)
            {
                var bp = BoundsPasses[i];
                if (ReferenceEquals(bp.Mask, target) || ReferenceEquals(bp.Extent, target))
                {
                    if (bp.Layout != null)
                    {
                        bp.Layout.QueuedForCurrentFrame = false;
                        bp.Layout.Rendered = false;
                    }
                    BoundsPasses.RemoveAt(i);
                }
            }
        }

        public static int BeginSilhouette(
            RenderTexture target,
            BodyVisual.SharedSilhouette sharedOwner,
            BodyVisual ownOwner,
            ulong pendingSignature,
            int pendingFrame,
            out int token)
        {
            EnsureSubscribed();
            PruneStaleFrameIfNeeded();

            // Supersede any earlier queued pass targeting the same RT in this frame.
            for (int i = 0; i < SilhouettePasses.Count; i++)
            {
                var existing = SilhouettePasses[i];
                if (!existing.Superseded && ReferenceEquals(existing.Target, target))
                {
                    existing.Superseded = true;
                    SilhouettePasses[i] = existing;
                    existing.SharedOwner?.CancelDeferredRender(existing.Token);
                    existing.OwnOwner?.CancelDeferredRender(existing.Token);
                }
            }

            token = nextToken++;
            if (nextToken <= 0) nextToken = 1;

            int passIndex = SilhouettePasses.Count;
            SilhouettePasses.Add(new SilhouettePass
            {
                Target = target,
                OpStart = DrawOps.Count,
                OpCount = 0,
                Superseded = false,
                Token = token,
                SharedOwner = sharedOwner,
                OwnOwner = ownOwner,
                PendingSignature = pendingSignature,
                PendingFrame = pendingFrame
            });
            return passIndex;
        }

        public static void AddSpriteMaskDraw(in SpriteMaskDrawOp op)
        {
            DrawOps.Add(op);
        }

        public static void EndSilhouette(int passIndex)
        {
            if (passIndex < 0 || passIndex >= SilhouettePasses.Count) return;
            var pass = SilhouettePasses[passIndex];
            pass.OpCount = DrawOps.Count - pass.OpStart;
            SilhouettePasses[passIndex] = pass;
        }

        public static bool IsMaskQueued(RenderTexture mask)
        {
            if (!mask) return false;
            int frame = Time.frameCount;
            if (lastQueuedFrame != frame) return false;
            for (int i = 0; i < SilhouettePasses.Count; i++)
            {
                var pass = SilhouettePasses[i];
                if (!pass.Superseded && ReferenceEquals(pass.Target, mask))
                    return true;
            }
            return false;
        }

        public static void EnqueueBoundsReduce(
            RenderTexture mask,
            RenderTexture extent,
            Material reducer,
            BodyVisibleBounds.Layout layout,
            uint passId)
        {
            if (!mask || !extent || !reducer) return;
            EnsureSubscribed();
            PruneStaleFrameIfNeeded();
            if (layout != null) layout.QueuedForCurrentFrame = true;
            for (int i = 0; i < BoundsPasses.Count; i++)
            {
                if (ReferenceEquals(BoundsPasses[i].Mask, mask) && ReferenceEquals(BoundsPasses[i].Extent, extent))
                {
                    BoundsPasses[i] = new BoundsReducePass
                    {
                        Mask = mask,
                        Extent = extent,
                        Reducer = reducer,
                        Layout = layout,
                        PassId = passId
                    };
                    return;
                }
            }
            BoundsPasses.Add(new BoundsReducePass
            {
                Mask = mask,
                Extent = extent,
                Reducer = reducer,
                Layout = layout,
                PassId = passId
            });
        }

        private static void HandleBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (SilhouettePasses.Count == 0 && BoundsPasses.Count == 0) return;
            if (!camera || camera.cameraType == CameraType.Preview || camera.cameraType == CameraType.Reflection) return;

            sharedCmd ??= new CommandBuffer { name = "BodyVisualBatchedUpdate" };
            sharedCmd.Clear();

            bool recorded = false;
            for (int i = 0; i < SilhouettePasses.Count; i++)
            {
                var pass = SilhouettePasses[i];
                if (pass.Superseded) continue;
                if (!pass.Target || !pass.Target.IsCreated())
                {
                    pass.SharedOwner?.CancelDeferredRender(pass.Token);
                    pass.OwnOwner?.CancelDeferredRender(pass.Token);
                    continue;
                }

                sharedCmd.SetRenderTarget(pass.Target);
                sharedCmd.ClearRenderTarget(false, true, Color.clear);
                int end = pass.OpStart + pass.OpCount;
                bool allOpsValid = true;
                for (int k = pass.OpStart; k < end; k++)
                {
                    var op = DrawOps[k];
                    if (!op.Mesh || !op.Material || !op.MainTex)
                    {
                        allOpsValid = false;
                        continue;
                    }
                    SharedMpb.Clear();
                    SharedMpb.SetTexture(MainTexId, op.MainTex);
                    SharedMpb.SetVector(FlipId, op.Flip);
                    SharedMpb.SetColor(RendererColorId, op.RendererColor);
                    sharedCmd.DrawMesh(op.Mesh, op.Matrix, op.Material, 0, 1, SharedMpb);
                }

                if (allOpsValid)
                {
                    pass.SharedOwner?.CommitDeferredRender(pass.Token, pass.PendingSignature, pass.PendingFrame);
                    pass.OwnOwner?.CommitDeferredRender(pass.Token, pass.PendingSignature, pass.PendingFrame);
                }
                else
                {
                    pass.SharedOwner?.CancelDeferredRender(pass.Token);
                    pass.OwnOwner?.CancelDeferredRender(pass.Token);
                }
                recorded = true;
            }

            if (BoundsPasses.Count > 0)
            {
                var format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                    ? RenderTextureFormat.ARGBHalf
                    : RenderTextureFormat.ARGB32;
                for (int i = 0; i < BoundsPasses.Count; i++)
                {
                    var bp = BoundsPasses[i];
                    if (bp.Layout != null) bp.Layout.QueuedForCurrentFrame = false;
                    if (!bp.Mask || !bp.Mask.IsCreated() || !bp.Extent || !bp.Extent.IsCreated() ||
                        !bp.Reducer || !bp.Reducer.shader || !bp.Reducer.shader.isSupported)
                    {
                        if (bp.Layout != null) bp.Layout.Rendered = false;
                        continue;
                    }

                    int width = Mathf.CeilToInt(bp.Mask.width / 16f);
                    int height = Mathf.CeilToInt(bp.Mask.height / 16f);
                    sharedCmd.GetTemporaryRT(TempTilesId, width, height, 0, FilterMode.Point, format, RenderTextureReadWrite.Linear);
                    sharedCmd.Blit(bp.Mask, TempTilesId, bp.Reducer, 0);
                    sharedCmd.Blit(TempTilesId, bp.Extent, bp.Reducer, 1);
                    sharedCmd.ReleaseTemporaryRT(TempTilesId);
                    if (bp.Layout != null)
                    {
                        bp.Layout.Rendered = true;
                        bp.Layout.RenderedPass = bp.PassId;
                    }
                    recorded = true;
                }
            }

            SilhouettePasses.Clear();
            DrawOps.Clear();
            BoundsPasses.Clear();

            if (recorded)
            {
                context.ExecuteCommandBuffer(sharedCmd);
                sharedCmd.Clear();
            }
        }
    }
}
