using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render.Urp.Cutaway
{
    /// <summary>
    /// Explicit draw command entry emitted for depth-preserving cutaway shells.
    /// </summary>
    public readonly struct CutawayDepthPreservingDrawCommand
    {
        public Renderer Renderer { get; }
        public Material Material { get; }
        public int SubmeshIndex { get; }

        public CutawayDepthPreservingDrawCommand(Renderer renderer, Material material, int submeshIndex)
        {
            Renderer = renderer;
            Material = material;
            SubmeshIndex = submeshIndex;
        }
    }

    /// <summary>
    /// Registry tracking active <see cref="CutawayRendererPipeline"/> transition states and
    /// depth-preserving shell draw commands for URP render features without scene-wide scans.
    /// </summary>
    public sealed class CutawayRenderRegistry
    {
        private readonly HashSet<CutawayRendererPipeline> _activeTransitions = new();
        private readonly HashSet<CutawayRendererPipeline> _activeDepthPreservingTransitions = new();
        private readonly HashSet<CutawayRendererPipeline> _activeDepthPreservingCutawayTransitions = new();
        private readonly List<CutawayRendererPipeline> _depthPreservingPipelines = new();

        public static CutawayRenderRegistry Default { get; } = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetDefault() => Default.Clear();

        public bool HasActiveTransition => _activeTransitions.Count > 0;
        public bool HasActiveDepthPreservingTransition => _activeDepthPreservingTransitions.Count > 0;
        public bool HasActiveDepthPreservingCutawayTransition => _activeDepthPreservingCutawayTransitions.Count > 0;

        public int ActiveTransitionCount => _activeTransitions.Count;
        public int ActiveDepthPreservingTransitionCount => _activeDepthPreservingTransitions.Count;
        public int ActiveDepthPreservingCutawayTransitionCount => _activeDepthPreservingCutawayTransitions.Count;
        public int RegisteredDepthPreservingCount => _depthPreservingPipelines.Count;

        public void SetTransitionState(
            CutawayRendererPipeline pipeline,
            bool active,
            bool preserveDepthDuringFade,
            bool isActiveDepthPreservingCutaway)
        {
            if (pipeline == null) return;

            if (active)
            {
                _activeTransitions.Add(pipeline);
                if (preserveDepthDuringFade)
                {
                    _activeDepthPreservingTransitions.Add(pipeline);
                    if (isActiveDepthPreservingCutaway)
                        _activeDepthPreservingCutawayTransitions.Add(pipeline);
                    else
                        _activeDepthPreservingCutawayTransitions.Remove(pipeline);
                }
                else
                {
                    _activeDepthPreservingTransitions.Remove(pipeline);
                    _activeDepthPreservingCutawayTransitions.Remove(pipeline);
                }
            }
            else
            {
                _activeTransitions.Remove(pipeline);
                _activeDepthPreservingTransitions.Remove(pipeline);
                _activeDepthPreservingCutawayTransitions.Remove(pipeline);
            }
        }

        public void SetDepthPreservingRegistration(CutawayRendererPipeline pipeline, bool active)
        {
            if (pipeline == null) return;
            if (active)
            {
                if (!_depthPreservingPipelines.Contains(pipeline))
                    _depthPreservingPipelines.Add(pipeline);
            }
            else
            {
                _depthPreservingPipelines.Remove(pipeline);
            }
        }

        public void CollectDepthPreservingDrawCommands(List<CutawayDepthPreservingDrawCommand> destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            destination.Clear();
            for (int i = 0; i < _depthPreservingPipelines.Count; i++)
                _depthPreservingPipelines[i]?.AppendDepthPreservingDrawCommands(destination);
        }

        public void Clear()
        {
            _activeTransitions.Clear();
            _activeDepthPreservingTransitions.Clear();
            _activeDepthPreservingCutawayTransitions.Clear();
            _depthPreservingPipelines.Clear();
        }
    }
}
