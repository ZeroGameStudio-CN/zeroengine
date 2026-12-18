using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.GameFeel.Unity
{
    /// <summary>
    /// Render-only multi-layer camera-shake host backed by <see cref="CameraShakeMixer"/>.
    /// Zero Cinemachine dependency: works with any Unity Camera (Perspective or Orthographic,
    /// SRP/URP or Built-in RP) by borrowing and restoring the camera's world pose around rendering
    /// via <see cref="RenderPipelineManager.beginContextRendering"/> / <see cref="RenderPipelineManager.endContextRendering"/>,
    /// so all per-camera render hooks read a frame-consistent shaken matrix while gameplay and
    /// Cinemachine / confiner systems always operate on the clean unshaken pose.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Camera))]
    public sealed class CameraShakeHost : MonoBehaviour
    {
        public const float DefaultPerspectiveReferenceDistance = 10f;

        private Camera view;
        private CameraShakeCurveTable curveTable;
        private CameraShakeMixer mixer;
        private Dictionary<AnimationCurve, int> bakedCurves;

        private Vector3 cleanPosition;
        private Quaternion cleanRotation = Quaternion.identity;
        private Vector3 appliedPosition;
        private Quaternion appliedRotation = Quaternion.identity;
        private bool hasAppliedPose;
        private bool hasAppliedPosition;
        private bool hasAppliedRotation;
        private int borrowDepth;
        private int srpContextDepth;
        private uint srpBorrowMask;
        private int builtInDepth;
        private uint builtInBorrowMask;
        private int lastBorrowFrame = -1;
        private int lastAdvancedFrame = -1;
        private CameraShakeSample lastSample;
        private Vector2 lastAppliedWorldOffset;

        public Camera TargetCamera => view ? view : (view = GetComponent<Camera>());
        public CameraShakeMixer Mixer => EnsureMixer();
        public CameraShakeCurveTable CurveTable
        {
            get
            {
                EnsureMixer();
                return curveTable;
            }
        }

        /// <summary>Optional pause predicate (e.g. UI pause menu). When true, clock freezes and render offset mutes immediately.</summary>
        public Func<bool> IsPausedProvider { get; set; }

        /// <summary>Optional hit-stop predicate. Enables full-speed initial onset followed by damped hold during hit-stop.</summary>
        public Func<bool> IsHitStopActiveProvider { get; set; }

        /// <summary>Optional reference distance (world units from camera to gameplay plane) for Perspective viewport height normalization.</summary>
        public Func<Camera, float> ReferenceDistanceProvider { get; set; }

        /// <summary>
        /// Optional camera-plane offset clamper invoked with (camera, cleanPosition, desiredCameraPlaneOffsetXY)
        /// where X aligns with <c>camera.transform.right</c> and Y with <c>camera.transform.up</c>
        /// (identical to world XY for 2D/unrotated cameras), so games with room boundaries/confiners can
        /// clamp shake within available viewport margin without mutating virtual cameras.
        /// </summary>
        public Func<Camera, Vector3, Vector2, Vector2> WorldOffsetClampProvider { get; set; }

        /// <summary>Optional camera participation predicate. Defaults to active Game cameras only.</summary>
        public Func<Camera, bool> ShouldApplyToCameraProvider { get; set; }

        public bool IsPoseBorrowed => hasAppliedPose;
        public bool HasActiveShakes => mixer != null && mixer.HasActiveShakes;
        public int ActiveCount => mixer?.ActiveCount ?? 0;
        public CameraShakeSample LastSample => lastSample;
        public Vector2 LastAppliedWorldOffset => lastAppliedWorldOffset;

        public Vector3 CleanPosition
        {
            get
            {
                if (hasAppliedPose) return cleanPosition;
                var cam = TargetCamera;
                return cam ? cam.transform.position : transform.position;
            }
        }

        public Quaternion CleanRotation
        {
            get
            {
                if (hasAppliedPose) return cleanRotation;
                var cam = TargetCamera;
                return cam ? cam.transform.rotation : transform.rotation;
            }
        }

        public void ConfigurePolicy(CameraShakeMixerPolicy policy)
        {
            RestorePoseImmediate();
            curveTable = new CameraShakeCurveTable();
            bakedCurves?.Clear();
            mixer = new CameraShakeMixer(policy, curveTable);
            lastAdvancedFrame = -1;
            lastSample = CameraShakeSample.Zero;
            lastAppliedWorldOffset = Vector2.zero;
        }

        public CameraShakeHandle Submit(in CameraShakeRequest request)
        {
            var activeMixer = EnsureMixer();
            if (IsPausedProvider != null)
                activeMixer.SetPaused(IsPausedProvider());
            return activeMixer.Submit(in request);
        }
        public bool TryUpgrade(CameraShakeHandle handle, float newAmplitude) => EnsureMixer().TryUpgrade(handle, newAmplitude);
        public bool Cancel(CameraShakeHandle handle) => EnsureMixer().Cancel(handle);
        public bool IsPlaying(CameraShakeHandle handle) => EnsureMixer().IsPlaying(handle);

        public void ClearCombat(bool includePresentation = false)
        {
            EnsureMixer().ClearCombat(includePresentation);
            if (!mixer.HasActiveShakes)
            {
                lastSample = CameraShakeSample.Zero;
                lastAppliedWorldOffset = Vector2.zero;
            }
        }

        public void ResetShake()
        {
            RestorePoseImmediate();
            EnsureMixer().Reset();
            lastAdvancedFrame = -1;
            lastSample = CameraShakeSample.Zero;
            lastAppliedWorldOffset = Vector2.zero;
        }

        public int BakeDecayCurve(AnimationCurve curve)
        {
            if (curve == null || curve.length < 2)
                return -1;

            EnsureMixer();
            bakedCurves ??= new Dictionary<AnimationCurve, int>(8);
            if (bakedCurves.TryGetValue(curve, out int existing))
                return existing;

            var lut = new float[CameraShakeCurveTable.DefaultSampleCount];
            float inv = 1f / (lut.Length - 1);
            for (int i = 0; i < lut.Length; i++)
                lut[i] = Mathf.Clamp01(curve.Evaluate(i * inv));

            int id = curveTable.Register(lut);
            bakedCurves[curve] = id;
            return id;
        }

        public float ResolveViewportWorldHeight() => ComputeViewportWorldHeight(TargetCamera);

        public float ComputeViewportWorldHeight(Camera cam)
        {
            if (!cam) return 10f;
            if (cam.orthographic)
                return 2f * Mathf.Max(0.01f, cam.orthographicSize);

            float distance = ReferenceDistanceProvider != null
                ? ReferenceDistanceProvider(cam)
                : float.NaN;
            if (!float.IsFinite(distance) || distance <= 0f)
            {
                float zDist = Mathf.Abs(cam.transform.position.z);
                distance = zDist > 0.1f ? zDist : DefaultPerspectiveReferenceDistance;
            }

            float halfFovRad = Mathf.Clamp(cam.fieldOfView, 1f, 175f) * 0.5f * Mathf.Deg2Rad;
            return 2f * distance * Mathf.Tan(halfFovRad);
        }

        /// <summary>
        /// Explicitly advances the mixer once for the current frame (or with an explicit delta in tests)
        /// and borrows the camera pose if non-zero. Returns true if and only if a borrow was acquired
        /// and must be paired with a matching <see cref="EndRenderBorrow"/> call. Supports re-entrant nesting safely.
        /// </summary>
        public bool BeginRenderBorrow(float? explicitUnscaledDelta = null, int? explicitFrame = null)
        {
            var cam = TargetCamera;
            if (!isActiveAndEnabled || !cam || !cam.isActiveAndEnabled)
                return false;
            if (!CanApplyToCamera(cam))
                return false;

            if (borrowDepth > 0)
            {
                borrowDepth++;
                return true;
            }

            AdvanceOnceForFrame(explicitUnscaledDelta, explicitFrame);
            var activeMixer = EnsureMixer();
            CameraShakeSample sample = activeMixer.Sample();
            if (!activeMixer.IsPaused)
                activeMixer.ConsumeFreshOnset();
            lastSample = sample;

            var pose = cam.transform;
            cleanPosition = pose.position;
            cleanRotation = pose.rotation;

            if (sample.IsZero)
            {
                lastAppliedWorldOffset = Vector2.zero;
                hasAppliedPose = false;
                return false;
            }

            float viewportHeight = ComputeViewportWorldHeight(cam);
            Vector2 worldOffset = new(sample.OffsetX * viewportHeight, sample.OffsetY * viewportHeight);
            if (WorldOffsetClampProvider != null)
            {
                Vector2 clamped = WorldOffsetClampProvider(cam, cleanPosition, worldOffset);
                worldOffset = new Vector2(
                    float.IsFinite(clamped.x) ? clamped.x : 0f,
                    float.IsFinite(clamped.y) ? clamped.y : 0f);
            }

            lastAppliedWorldOffset = worldOffset;
            bool applyPos = worldOffset.sqrMagnitude > 1e-12f;
            bool applyRot = Mathf.Abs(sample.RollDegrees) > 1e-6f;
            if (!applyPos && !applyRot)
            {
                hasAppliedPose = false;
                hasAppliedPosition = false;
                hasAppliedRotation = false;
                return false;
            }

            if (applyPos && applyRot)
            {
                Vector3 targetPos = cleanPosition + pose.right * worldOffset.x + pose.up * worldOffset.y;
                Quaternion targetRot = cleanRotation * Quaternion.Euler(0f, 0f, sample.RollDegrees);
                pose.SetPositionAndRotation(targetPos, targetRot);
            }
            else if (applyPos)
            {
                pose.position = cleanPosition + pose.right * worldOffset.x + pose.up * worldOffset.y;
            }
            else
            {
                pose.rotation = cleanRotation * Quaternion.Euler(0f, 0f, sample.RollDegrees);
            }
            // Read back post-transform world pose so rotated/scaled parents or large coordinates
            // do not cause float round-trip mismatches during ownership verification.
            appliedPosition = pose.position;
            appliedRotation = pose.rotation;
            hasAppliedPosition = applyPos;
            hasAppliedRotation = applyRot;
            hasAppliedPose = true;
            borrowDepth = 1;
            lastBorrowFrame = explicitFrame ?? Time.frameCount;
            return true;
        }

        public void EndRenderBorrow()
        {
            if (borrowDepth <= 0)
                return;

            borrowDepth--;
            if (borrowDepth == 0)
                RestorePoseIfOwned();
        }

        private void OnEnable()
        {
            view = GetComponent<Camera>();
            EnsureMixer();
            RenderPipelineManager.beginContextRendering -= BeginSrpContext;
            RenderPipelineManager.beginContextRendering += BeginSrpContext;
            RenderPipelineManager.endContextRendering -= EndSrpContext;
            RenderPipelineManager.endContextRendering += EndSrpContext;
            Camera.onPreCull -= BeginBuiltIn;
            Camera.onPreCull += BeginBuiltIn;
            Camera.onPostRender -= EndBuiltIn;
            Camera.onPostRender += EndBuiltIn;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginContextRendering -= BeginSrpContext;
            RenderPipelineManager.endContextRendering -= EndSrpContext;
            Camera.onPreCull -= BeginBuiltIn;
            Camera.onPostRender -= EndBuiltIn;
            RestorePoseImmediate();
        }

        private void OnDestroy()
        {
            RenderPipelineManager.beginContextRendering -= BeginSrpContext;
            RenderPipelineManager.endContextRendering -= EndSrpContext;
            Camera.onPreCull -= BeginBuiltIn;
            Camera.onPostRender -= EndBuiltIn;
            RestorePoseImmediate();
            mixer?.Reset();
        }

        private void BeginSrpContext(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (cameras == null || !view) return;
            for (int i = 0; i < cameras.Count; i++)
            {
                if (ReferenceEquals(cameras[i], view))
                {
                    if (borrowDepth > 0 && lastBorrowFrame != Time.frameCount)
                        RestorePoseImmediate();

                    int depth = srpContextDepth++;
                    bool borrowed = BeginRenderBorrow();
                    if (depth < 32)
                    {
                        if (borrowed) srpBorrowMask |= 1u << depth;
                        else srpBorrowMask &= ~(1u << depth);
                    }
                    return;
                }
            }
        }

        private void EndSrpContext(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (srpContextDepth <= 0 || cameras == null || !view) return;
            for (int i = 0; i < cameras.Count; i++)
            {
                if (ReferenceEquals(cameras[i], view))
                {
                    int depth = --srpContextDepth;
                    bool wasBorrowed = depth < 32 && (srpBorrowMask & (1u << depth)) != 0u;
                    if (depth < 32) srpBorrowMask &= ~(1u << depth);
                    if (wasBorrowed) EndRenderBorrow();
                    return;
                }
            }
        }

        private void BeginBuiltIn(Camera cam)
        {
            if (GraphicsSettings.currentRenderPipeline == null && ReferenceEquals(cam, view))
            {
                if (borrowDepth > 0 && lastBorrowFrame != Time.frameCount)
                    RestorePoseImmediate();

                int depth = builtInDepth++;
                bool borrowed = BeginRenderBorrow();
                if (depth < 32)
                {
                    if (borrowed) builtInBorrowMask |= 1u << depth;
                    else builtInBorrowMask &= ~(1u << depth);
                }
            }
        }

        private void EndBuiltIn(Camera cam)
        {
            if (builtInDepth > 0 && GraphicsSettings.currentRenderPipeline == null && ReferenceEquals(cam, view))
            {
                int depth = --builtInDepth;
                bool wasBorrowed = depth < 32 && (builtInBorrowMask & (1u << depth)) != 0u;
                if (depth < 32) builtInBorrowMask &= ~(1u << depth);
                if (wasBorrowed) EndRenderBorrow();
            }
        }

        private void AdvanceOnceForFrame(float? explicitUnscaledDelta, int? explicitFrame)
        {
            int frame = explicitFrame ?? Time.frameCount;
            if (!explicitUnscaledDelta.HasValue && frame == lastAdvancedFrame)
                return;

            lastAdvancedFrame = frame;
            float dt = explicitUnscaledDelta ?? Time.unscaledDeltaTime;
            bool paused = IsPausedProvider != null && IsPausedProvider();
            bool hitStop = !paused && IsHitStopActiveProvider != null && IsHitStopActiveProvider();
            EnsureMixer().Advance(dt, paused, hitStop, preserveFreshOnset: true);
        }

        private bool CanApplyToCamera(Camera cam)
        {
            if (ShouldApplyToCameraProvider != null)
                return ShouldApplyToCameraProvider(cam);
            return cam.cameraType == CameraType.Game;
        }

        private void RestorePoseIfOwned()
        {
            if (!hasAppliedPose) return;
            bool restorePos = hasAppliedPosition;
            bool restoreRot = hasAppliedRotation;
            hasAppliedPose = false;
            hasAppliedPosition = false;
            hasAppliedRotation = false;

            if (!view) return;
            var pose = view.transform;
            bool posMatches = restorePos && (pose.position - appliedPosition).sqrMagnitude < 1e-6f;
            bool rotMatches = restoreRot && Mathf.Abs(Quaternion.Dot(pose.rotation, appliedRotation)) > 0.999999f;
            if (posMatches && rotMatches)
            {
                pose.SetPositionAndRotation(cleanPosition, cleanRotation);
            }
            else if (posMatches)
            {
                pose.position = cleanPosition;
            }
            else if (rotMatches)
            {
                pose.rotation = cleanRotation;
            }
        }

        private void RestorePoseImmediate()
        {
            borrowDepth = 0;
            srpContextDepth = 0;
            srpBorrowMask = 0u;
            builtInDepth = 0;
            builtInBorrowMask = 0u;
            RestorePoseIfOwned();
        }

        private CameraShakeMixer EnsureMixer()
        {
            if (mixer == null)
            {
                curveTable ??= new CameraShakeCurveTable();
                mixer = new CameraShakeMixer(CameraShakeMixerPolicy.Default, curveTable);
            }
            return mixer;
        }
    }
}
