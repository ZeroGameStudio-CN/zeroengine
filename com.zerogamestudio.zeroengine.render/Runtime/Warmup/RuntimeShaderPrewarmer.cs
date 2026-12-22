using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render.Warmup
{
    public readonly struct ShaderWarmupJobSpec
    {
        public ShaderWarmupJobSpec(
            Shader shader,
            string shaderName,
            int passIndex,
            string[] keywords,
            bool parallelFullscreen = false,
            int fallbackPassCount = 1)
        {
            Shader = shader;
            ShaderName = shader ? shader.name : (shaderName ?? string.Empty);
            PassIndex = passIndex;
            Keywords = keywords ?? Array.Empty<string>();
            ParallelFullscreen = parallelFullscreen;
            FallbackPassCount = Math.Max(1, fallbackPassCount);
        }

        public Shader Shader { get; }
        public string ShaderName { get; }
        public int PassIndex { get; }
        public string[] Keywords { get; }
        public bool ParallelFullscreen { get; }
        public int FallbackPassCount { get; }
    }

    public readonly struct AsyncShaderWarmupSpec
    {
        public AsyncShaderWarmupSpec(string resourcePath, int passCount, params string[] localKeywords)
        {
            ResourcePath = resourcePath ?? string.Empty;
            PassCount = Math.Max(1, passCount);
            LocalKeywords = localKeywords ?? Array.Empty<string>();
        }

        public string ResourcePath { get; }
        public int PassCount { get; }
        public string[] LocalKeywords { get; }
    }

    /// <summary>
    /// Host callbacks injected by a consumer game so ZeroEngine.Render stays decoupled from Addressables,
    /// URP-specific blit passes, and game-specific loading or fullscreen effect state.
    /// </summary>
    public sealed class RuntimeShaderPrewarmerHooks
    {
        public Func<bool> IsBootGateReleased { get; set; }
        public Func<bool> IsProductionEffectPlaying { get; set; }
        public Func<Mesh> CreateFullscreenMesh { get; set; }
        public Action<Material> BindFallbackTextures { get; set; }
#if UNITY_6000_0_OR_NEWER
        public Action<GraphicsStateCollection, Material> PostProcessGraphicsStates { get; set; }
#endif
        public Func<bool> PollExternalCollectionReady { get; set; }
        public Func<ShaderVariantCollection> GetExternalCollection { get; set; }
        public Func<bool> DidExternalCollectionFail { get; set; }
        public Action ReleaseExternalCollection { get; set; }
        public Action<string> DiagnosticWarning { get; set; }
    }

    /// <summary>
    /// Unity main-thread shader/SVC/PSO warmup executor backed by <see cref="ShaderWarmupScheduler{TJob}"/>
    /// and <see cref="GraphicsStateWarmupBackend"/>.
    /// </summary>
    public sealed class RuntimeShaderPrewarmer : IDisposable
    {
        private const int OffscreenSize = 4;

        private readonly ShaderWarmupScheduler<ShaderWarmupJobSpec> _scheduler = new ShaderWarmupScheduler<ShaderWarmupJobSpec>();
        private readonly GraphicsStateWarmupBackend _parallelBackend = new GraphicsStateWarmupBackend();
        private readonly List<ResourceRequest> _pendingTextureLoads = new List<ResourceRequest>(8);
        private readonly List<(AsyncShaderWarmupSpec spec, ResourceRequest request)> _pendingShaderLoads =
            new List<(AsyncShaderWarmupSpec, ResourceRequest)>(16);
        private readonly List<UnityEngine.Object> _retainedResources = new List<UnityEngine.Object>(32);

        private RuntimeShaderPrewarmerHooks _hooks = new RuntimeShaderPrewarmerHooks();
        private ShaderVariantCollection _capturedSvc;
        private bool _externalSvcTracked;
        private bool _runnerActive;
        private double _ticksToMs = 1000.0 / Stopwatch.Frequency;

        public WarmupBudget Budget { get; set; } = WarmupBudget.ForPlatform(Application.isMobilePlatform);
        public int RetainedResourceCount => _retainedResources.Count;
        public bool HasPendingAsyncResourceLoads => _pendingTextureLoads.Count > 0 || _pendingShaderLoads.Count > 0;

        public WarmupProgress GetProgress()
        {
            bool playing = _hooks?.IsProductionEffectPlaying != null && _hooks.IsProductionEffectPlaying();
            return _scheduler.GetProgress(_runnerActive, playing);
        }

        public void BeginBootWarmup(
            RuntimeShaderPrewarmerHooks hooks,
            IReadOnlyList<string> preloadTextureResources,
            IReadOnlyList<AsyncShaderWarmupSpec> fullscreenShaderSpecs,
            IReadOnlyList<string> coreShaderNames,
            bool hasBootGate,
            bool hasExternalCollection)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                return;

            _hooks = hooks ?? new RuntimeShaderPrewarmerHooks();
            _externalSvcTracked = hasExternalCollection;
            _runnerActive = true;

            if (preloadTextureResources != null)
            {
                for (int i = 0; i < preloadTextureResources.Count; i++)
                {
                    string path = preloadTextureResources[i];
                    if (string.IsNullOrEmpty(path)) continue;
                    ResourceRequest req = Resources.LoadAsync<Texture2D>(path);
                    if (req != null)
                        _pendingTextureLoads.Add(req);
                }
            }

            int shaderLoadCount = 0;
            if (fullscreenShaderSpecs != null)
            {
                for (int i = 0; i < fullscreenShaderSpecs.Count; i++)
                {
                    AsyncShaderWarmupSpec spec = fullscreenShaderSpecs[i];
                    if (string.IsNullOrEmpty(spec.ResourcePath)) continue;
                    ResourceRequest req = Resources.LoadAsync<Shader>(spec.ResourcePath);
                    if (req != null)
                    {
                        _pendingShaderLoads.Add((spec, req));
                        shaderLoadCount++;
                    }
                }
            }

            _scheduler.BeginBootSession(hasBootGate, hasExternalCollection, shaderLoadCount);

            if (coreShaderNames != null)
            {
                for (int i = 0; i < coreShaderNames.Count; i++)
                {
                    string shaderName = coreShaderNames[i];
                    if (!string.IsNullOrEmpty(shaderName))
                        EnqueueJob(new ShaderWarmupJobSpec(null, shaderName, 0, Array.Empty<string>()), isBootBatch: true);
                }
            }
        }

        public bool EnqueueMaterialWarmup(Material material, bool isBootBatch = false)
        {
            if (!material || !material.shader || !material.shader.isSupported)
                return false;

            string[] keywords = material.shaderKeywords ?? Array.Empty<string>();
            bool added = EnqueueJob(
                new ShaderWarmupJobSpec(material.shader, material.shader.name, 0, keywords),
                isBootBatch);
            if (added && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                _runnerActive = true;
            return added;
        }

        public int UpdateStep(int frameCount)
        {
            if (!_runnerActive || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                return 0;

            DrainAsyncLoads();

            bool gateReleased = _hooks?.IsBootGateReleased == null || _hooks.IsBootGateReleased();
            bool playing = _hooks?.IsProductionEffectPlaying != null && _hooks.IsProductionEffectPlaying();
            double nowMs = Stopwatch.GetTimestamp() * _ticksToMs;

            int executed = _scheduler.Tick(
                frame: frameCount,
                nowMs: nowMs,
                budget: Budget,
                bootGateReleased: gateReleased,
                productionEffectPlaying: playing,
                hasAsyncJobInFlight: _parallelBackend.HasActiveJob,
                isAsyncJobCompleted: _parallelBackend.IsCompleted,
                stepCollection: StepCapturedSvcWarmup,
                executeJob: ExecuteJob,
                finishAsyncJob: FinishAsyncJob,
                getNowMs: () => Stopwatch.GetTimestamp() * _ticksToMs,
                onAsyncJobFailed: HandleFailedAsyncFallback);

            WarmupProgress progress = _scheduler.GetProgress(_runnerActive, playing);
            if (progress.PendingJobCount == 0 &&
                _pendingShaderLoads.Count == 0 &&
                _pendingTextureLoads.Count == 0 &&
                progress.IsCollectionTerminal &&
                !_parallelBackend.HasActiveJob)
            {
                _runnerActive = false;
            }

            return executed;
        }

        public void Reset()
        {
            // Always complete any active parallel PSO JobHandle before releasing native objects or handles.
            _parallelBackend.Dispose();

            if (_externalSvcTracked)
            {
                try { _hooks?.ReleaseExternalCollection?.Invoke(); }
                catch { }
            }

            _externalSvcTracked = false;
            _capturedSvc = null;
            _runnerActive = false;
            _pendingTextureLoads.Clear();
            _pendingShaderLoads.Clear();
            _retainedResources.Clear();
            _scheduler.Reset();
        }

        public void Dispose() => Reset();

        private bool EnqueueJob(ShaderWarmupJobSpec job, bool isBootBatch)
        {
            string resolvedName = job.Shader ? job.Shader.name : job.ShaderName;
            if (string.IsNullOrEmpty(resolvedName))
                return false;

            string baseKey = ShaderWarmupScheduler<ShaderWarmupJobSpec>.BuildVariantKey(
                resolvedName, job.PassIndex, job.Keywords);
#if UNITY_6000_3_OR_NEWER
            string key = job.Shader ? $"{job.Shader.GetEntityId()}#{baseKey}" : $"name#{baseKey}";
#else
            string key = job.Shader ? $"{job.Shader.GetInstanceID()}#{baseKey}" : $"name#{baseKey}";
#endif
            return _scheduler.Enqueue(key, job, isBootBatch, Budget.MaxPendingJobs);
        }

        private void DrainAsyncLoads()
        {
            if (_externalSvcTracked && !_capturedSvc)
            {
                if (_hooks?.DidExternalCollectionFail != null && _hooks.DidExternalCollectionFail())
                {
                    _scheduler.SetCollectionStatus(WarmupCollectionStatus.Failed);
                }
                else if (_hooks?.PollExternalCollectionReady != null && _hooks.PollExternalCollectionReady())
                {
                    ShaderVariantCollection svc = _hooks.GetExternalCollection?.Invoke();
                    if (svc)
                    {
                        _capturedSvc = svc;
                        _scheduler.SetCollectionStatus(svc.isWarmedUp
                            ? WarmupCollectionStatus.Completed
                            : WarmupCollectionStatus.Warming);
                    }
                    else
                    {
                        _scheduler.SetCollectionStatus(WarmupCollectionStatus.Failed);
                    }
                }
            }

            for (int i = _pendingTextureLoads.Count - 1; i >= 0; i--)
            {
                ResourceRequest req = _pendingTextureLoads[i];
                if (req != null && !req.isDone) continue;
                if (req != null && req.asset)
                    _retainedResources.Add(req.asset);
                _pendingTextureLoads.RemoveAt(i);
            }

            // Submit ready shaders in declaration order without letting a slower load block ready ones.
            for (int i = 0; i < _pendingShaderLoads.Count;)
            {
                (AsyncShaderWarmupSpec spec, ResourceRequest req) = _pendingShaderLoads[i];
                if (req != null && !req.isDone)
                {
                    i++;
                    continue;
                }

                var shader = req?.asset as Shader;
                if (shader)
                {
                    _retainedResources.Add(shader);
                    EnqueueSpecJobs(shader, spec);
                }

                _pendingShaderLoads.RemoveAt(i);
                _scheduler.MarkAsyncBootLoadCompleted(1);
            }
        }

        private void EnqueueSpecJobs(Shader shader, AsyncShaderWarmupSpec spec)
        {
            bool parallel = GraphicsStateWarmupBackend.UseParallelFullscreenWarmup(
                Application.platform,
                SystemInfo.graphicsDeviceType,
                SystemInfo.supportsParallelPSOCreation);
            int passes = parallel ? 1 : Math.Max(1, spec.PassCount);

            if (spec.LocalKeywords != null && spec.LocalKeywords.Length > 0)
            {
                for (int k = 0; k < spec.LocalKeywords.Length; k++)
                {
                    string kw = spec.LocalKeywords[k];
                    string[] kwArr = string.IsNullOrEmpty(kw) ? Array.Empty<string>() : new[] { kw };
                    EnqueueJob(
                        new ShaderWarmupJobSpec(shader, shader.name, 0, kwArr, parallel, spec.PassCount),
                        isBootBatch: true);
                }
            }
            else
            {
                EnqueueJob(
                    new ShaderWarmupJobSpec(shader, shader.name, 0, Array.Empty<string>(), parallel, spec.PassCount),
                    isBootBatch: true);
            }

            for (int p = 1; p < passes; p++)
            {
                EnqueueJob(
                    new ShaderWarmupJobSpec(shader, shader.name, p, Array.Empty<string>(), parallelFullscreen: false),
                    isBootBatch: true);
            }
        }

        private bool StepCapturedSvcWarmup()
        {
            if (!_capturedSvc)
                return false;
            if (_capturedSvc.isWarmedUp)
            {
                _scheduler.SetCollectionStatus(WarmupCollectionStatus.Completed);
                return false;
            }

            try
            {
                bool done = _capturedSvc.WarmUpProgressively(Budget.SvcVariantsPerFrame);
                if (done || _capturedSvc.isWarmedUp)
                    _scheduler.SetCollectionStatus(WarmupCollectionStatus.Completed);
                return true;
            }
            catch (Exception ex)
            {
                // Distinct terminal Failed state: allow boot handoff to drain without falsely reporting Completed.
                _scheduler.SetCollectionStatus(WarmupCollectionStatus.Failed);
                _hooks?.DiagnosticWarning?.Invoke($"[ShaderWarmup] SVC step failed: {ex.Message}");
                return false;
            }
        }

        private ShaderWarmupDispatchOutcome ExecuteJob(ShaderWarmupJobSpec job)
        {
            Shader shader = job.Shader ? job.Shader : Shader.Find(job.ShaderName);
            if (!shader || !shader.isSupported)
                return ShaderWarmupDispatchOutcome.CompletedFailed;

            Material material = null;
            RenderTexture dstLdr = null;
            RenderTexture dstHdr = null;
            RenderTexture previousActive = job.ParallelFullscreen ? null : RenderTexture.active;
            try
            {
                material = new Material(shader)
                {
                    name = "ZE PSO Warmup (transient)",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                if (job.PassIndex < 0 || job.PassIndex >= material.passCount)
                    return ShaderWarmupDispatchOutcome.CompletedFailed;

                if (job.Keywords != null)
                {
                    for (int i = 0; i < job.Keywords.Length; i++)
                    {
                        string kw = job.Keywords[i];
                        if (!string.IsNullOrEmpty(kw))
                            material.EnableKeyword(kw);
                    }
                }

                _hooks?.BindFallbackTextures?.Invoke(material);

                if (job.ParallelFullscreen)
                {
#if UNITY_6000_0_OR_NEWER
                    Action<GraphicsStateCollection, Material> postProcess = _hooks?.PostProcessGraphicsStates;
#else
                    Action<GraphicsStateCollection, Material> postProcess = null;
#endif
                    if (_parallelBackend.TryStart(material, _hooks?.CreateFullscreenMesh, postProcess, out Exception psoErr))
                        return ShaderWarmupDispatchOutcome.InFlightAsync;

                    _hooks?.DiagnosticWarning?.Invoke(
                        $"[ShaderWarmup] Parallel PSO start failed for '{job.ShaderName}', falling back to offscreen passes: {psoErr?.Message}");
                    return ExecuteOffscreenFallbackPasses(shader, material, job);
                }

                return BlitOffscreenSinglePass(material, job.PassIndex, out dstLdr, out dstHdr)
                    ? ShaderWarmupDispatchOutcome.CompletedWarm
                    : ShaderWarmupDispatchOutcome.CompletedFailed;
            }
            catch (Exception ex)
            {
                _hooks?.DiagnosticWarning?.Invoke($"[ShaderWarmup] '{job.ShaderName}' pass {job.PassIndex}: {ex.Message}");
                return ShaderWarmupDispatchOutcome.CompletedFailed;
            }
            finally
            {
                if (!job.ParallelFullscreen)
                    RenderTexture.active = previousActive;
                if (dstHdr) RenderTexture.ReleaseTemporary(dstHdr);
                if (dstLdr) RenderTexture.ReleaseTemporary(dstLdr);
                if (material) UnityEngine.Object.DestroyImmediate(material);
            }
        }

        private bool FinishAsyncJob(ShaderWarmupJobSpec job) => _parallelBackend.CompleteAndDispose();

        private void HandleFailedAsyncFallback(ShaderWarmupJobSpec job)
        {
            if (!job.ParallelFullscreen || !job.Shader)
                return;

            // Parallel PSO failed on driver: re-enqueue full offscreen pass fallback AFTER head dequeue
            // so pass 0 is not deduplicated against the failed parallel job and boot drain waits for fallback.
            for (int p = 0; p < job.FallbackPassCount; p++)
            {
                EnqueueJob(
                    new ShaderWarmupJobSpec(job.Shader, job.ShaderName, p, p == 0 ? job.Keywords : Array.Empty<string>(), parallelFullscreen: false),
                    isBootBatch: true);
            }
        }

        private ShaderWarmupDispatchOutcome ExecuteOffscreenFallbackPasses(Shader shader, Material material, ShaderWarmupJobSpec job)
        {
            RenderTexture prev = RenderTexture.active;
            RenderTexture dstLdr = null;
            RenderTexture dstHdr = null;
            try
            {
                bool pass0Ok = BlitOffscreenSinglePass(material, 0, out dstLdr, out dstHdr);
                for (int p = 1; p < job.FallbackPassCount && p < material.passCount; p++)
                {
                    EnqueueJob(
                        new ShaderWarmupJobSpec(shader, job.ShaderName, p, Array.Empty<string>(), parallelFullscreen: false),
                        isBootBatch: true);
                }
                return pass0Ok ? ShaderWarmupDispatchOutcome.CompletedWarm : ShaderWarmupDispatchOutcome.CompletedFailed;
            }
            finally
            {
                RenderTexture.active = prev;
                if (dstHdr) RenderTexture.ReleaseTemporary(dstHdr);
                if (dstLdr) RenderTexture.ReleaseTemporary(dstLdr);
            }
        }

        private static bool BlitOffscreenSinglePass(Material material, int passIndex, out RenderTexture dstLdr, out RenderTexture dstHdr)
        {
            dstLdr = null;
            dstHdr = null;
            Texture2D src = Texture2D.blackTexture;
            dstLdr = RenderTexture.GetTemporary(OffscreenSize, OffscreenSize, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(src, dstLdr, material, passIndex);
            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.DefaultHDR))
            {
                dstHdr = RenderTexture.GetTemporary(OffscreenSize, OffscreenSize, 0, RenderTextureFormat.DefaultHDR);
                Graphics.Blit(src, dstHdr, material, passIndex);
            }
            return true;
        }
    }
}
