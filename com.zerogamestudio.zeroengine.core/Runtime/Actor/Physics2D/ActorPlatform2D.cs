using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Actor.Physics2D
{
    /// <summary>
    /// Optional explicit world-space surface velocity provider for moving 2D platforms
    /// (such as MovePosition/MoveRotation-driven kinematic parts) so riders get zero-lag carry velocity.
    /// </summary>
    public interface IActorPlatformVelocity2D
    {
        Vector2 SamplePointVelocity(Vector2 worldPoint);
    }

    /// <summary>
    /// Rider callback executed by <see cref="ActorPlatformCarryScheduler2D"/> late in FixedUpdate,
    /// after default-order platform drivers (DOTween, Animator, kinematic scripts) and actor logic
    /// have finished, right before Physics2D simulates the step.
    /// </summary>
    public interface IActorPlatformCarryRider2D
    {
        void SyncPlatformCarryBeforePhysics();
    }

    /// <summary>
    /// Deterministic late-FixedUpdate coordinator that synchronizes registered riders with the
    /// current fixed step's moving platform velocities before Physics2D steps. Eliminates
    /// instantiation-order races between actors and MovePosition-driven kinematic platforms.
    /// </summary>
    [DefaultExecutionOrder(2000)]
    public sealed class ActorPlatformCarryScheduler2D : MonoBehaviour
    {
        private static readonly List<IActorPlatformCarryRider2D> Riders = new(16);
        private static readonly List<IActorPlatformCarryRider2D> PendingAdd = new(4);
        private static readonly List<IActorPlatformCarryRider2D> PendingRemove = new(4);
        private static ActorPlatformCarryScheduler2D host;
        private static bool isStepping;
        private static bool isQuitting;

        public static int RegisteredCount => Riders.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Riders.Clear();
            PendingAdd.Clear();
            PendingRemove.Clear();
            host = null;
            isStepping = false;
            isQuitting = false;
        }

        public static void Register(IActorPlatformCarryRider2D rider)
        {
            if (IsNullOrDestroyed(rider)) return;
            if (isStepping)
            {
                PendingRemove.Remove(rider);
                if (!Riders.Contains(rider) && !PendingAdd.Contains(rider))
                    PendingAdd.Add(rider);
                return;
            }
            if (!Riders.Contains(rider))
                Riders.Add(rider);
            EnsureHost();
        }

        public static void Unregister(IActorPlatformCarryRider2D rider)
        {
            if (rider == null) return;
            if (isStepping)
            {
                PendingAdd.Remove(rider);
                if (!PendingRemove.Contains(rider))
                    PendingRemove.Add(rider);
                return;
            }
            Riders.Remove(rider);
        }

        public static void StepAll()
        {
            if (isStepping || Riders.Count == 0) return;
            isStepping = true;
            try
            {
                for (int i = 0; i < Riders.Count; i++)
                {
                    var rider = Riders[i];
                    if (IsNullOrDestroyed(rider))
                    {
                        if (rider != null && !PendingRemove.Contains(rider))
                            PendingRemove.Add(rider);
                        continue;
                    }
                    if (PendingRemove.Count > 0 && PendingRemove.Contains(rider))
                        continue;
                    try
                    {
                        rider.SyncPlatformCarryBeforePhysics();
                    }
                    catch (Exception ex)
                    {
                        Debug.LogException(ex);
                    }
                }
            }
            finally
            {
                isStepping = false;
                if (PendingRemove.Count > 0)
                {
                    for (int i = 0; i < PendingRemove.Count; i++)
                        Riders.Remove(PendingRemove[i]);
                    PendingRemove.Clear();
                }
                for (int i = Riders.Count - 1; i >= 0; i--)
                {
                    if (IsNullOrDestroyed(Riders[i]))
                        Riders.RemoveAt(i);
                }
                if (PendingAdd.Count > 0)
                {
                    for (int i = 0; i < PendingAdd.Count; i++)
                    {
                        var add = PendingAdd[i];
                        if (!IsNullOrDestroyed(add) && !Riders.Contains(add))
                            Riders.Add(add);
                    }
                    PendingAdd.Clear();
                    EnsureHost();
                }
            }
        }

        private static bool IsNullOrDestroyed(IActorPlatformCarryRider2D rider) =>
            rider == null || (rider is UnityEngine.Object unityObj && !unityObj);

        private static bool HasActiveRiders()
        {
            for (int i = 0; i < Riders.Count; i++)
                if (!IsNullOrDestroyed(Riders[i]) && !PendingRemove.Contains(Riders[i]))
                    return true;
            for (int i = 0; i < PendingAdd.Count; i++)
                if (!IsNullOrDestroyed(PendingAdd[i]))
                    return true;
            return false;
        }

        private static void EnsureHost(ActorPlatformCarryScheduler2D exclude = null)
        {
            if (!Application.isPlaying || isQuitting) return;
            if (host != null && host && host != exclude) return;
            var existing = FindObjectsByType<ActorPlatformCarryScheduler2D>(FindObjectsSortMode.None);
            for (int i = 0; i < existing.Length; i++)
            {
                var candidate = existing[i];
                if (candidate && candidate != exclude && candidate.isActiveAndEnabled)
                {
                    host = candidate;
                    return;
                }
            }
            var go = new GameObject("[ZeroEngine] ActorPlatformCarryScheduler2D")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            DontDestroyOnLoad(go);
            host = go.AddComponent<ActorPlatformCarryScheduler2D>();
        }

        private void Awake()
        {
            if (host != null && host && host != this)
            {
                Destroy(this);
                return;
            }
            host = this;
        }

        private void FixedUpdate()
        {
            if (host != this) return;
            StepAll();
        }

        private void OnApplicationQuit()
        {
            isQuitting = true;
        }

        private void OnDestroy()
        {
            if (host == this)
            {
                host = null;
                if (Application.isPlaying && !isQuitting && HasActiveRiders())
                    EnsureHost(exclude: this);
            }
        }
    }

    /// <summary>
    /// Lightweight surface velocity component for kinematic 2D platforms driven by MovePosition or MoveRotation.
    /// Reports explicit current-fixed-step linear and angular velocity while active, aligns RigidbodyInterpolation2D
    /// to match interpolated dynamic riders, and falls back to Rigidbody2D.GetPointVelocity otherwise.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class KinematicPlatformVelocity2D : MonoBehaviour, IActorPlatformVelocity2D
    {
        private const double StepTimeTolerance = 1e-6;

        [SerializeField] private bool alignBodyInterpolation = true;

        private Rigidbody2D cachedBody;
        private Vector2 drivenLinearVelocity;
        private bool hasDrivenLinearVelocity;
        private double linearDrivenFixedTime;
        private float drivenAngularVelocityDegrees;
        private bool hasDrivenAngularVelocity;
        private double angularDrivenFixedTime;

        public bool AlignBodyInterpolation
        {
            get => alignBodyInterpolation;
            set
            {
                alignBodyInterpolation = value;
                if (value) EnsureBodyInterpolationAligned();
            }
        }

        public bool HasDrivenVelocity => IsLinearFresh() || IsAngularFresh();
        public Vector2 DrivenLinearVelocity => IsLinearFresh() ? drivenLinearVelocity : Vector2.zero;
        public float DrivenAngularVelocityDegrees => IsAngularFresh() ? drivenAngularVelocityDegrees : 0f;

        private void OnEnable()
        {
            cachedBody = null;
            EnsureBodyInterpolationAligned();
        }

        private void OnTransformParentChanged()
        {
            cachedBody = null;
            if (isActiveAndEnabled) EnsureBodyInterpolationAligned();
        }

        public void SetDrivenVelocity(Vector2 linearVelocity)
        {
            EnsureBodyInterpolationAligned();
            if (float.IsFinite(linearVelocity.x) && float.IsFinite(linearVelocity.y))
            {
                drivenLinearVelocity = linearVelocity;
                hasDrivenLinearVelocity = true;
                linearDrivenFixedTime = Time.fixedTimeAsDouble;
            }
            else
            {
                ClearDrivenLinearVelocity();
            }
        }

        public void SetDrivenAngularVelocity(float angularVelocityDegreesPerSecond)
        {
            EnsureBodyInterpolationAligned();
            if (float.IsFinite(angularVelocityDegreesPerSecond))
            {
                drivenAngularVelocityDegrees = angularVelocityDegreesPerSecond;
                hasDrivenAngularVelocity = true;
                angularDrivenFixedTime = Time.fixedTimeAsDouble;
            }
            else
            {
                ClearDrivenAngularVelocity();
            }
        }

        /// <summary>
        /// Keeps the current fixed step's driven linear velocity valid through late-FixedUpdate riders
        /// in this step (e.g. when a tween's final MovePosition and OnComplete fire in the same FixedUpdate),
        /// then expires automatically on the next fixed step.
        /// </summary>
        public void ClearDrivenVelocityAfterCurrentStep()
        {
            // Driven velocity is already strictly scoped to the single FixedUpdate step in which
            // SetDrivenVelocity was called; prune immediately if it was written in a previous step.
            IsLinearFresh();
        }

        public void ClearDrivenAngularVelocityAfterCurrentStep()
        {
            IsAngularFresh();
        }

        public void ClearDrivenLinearVelocity()
        {
            drivenLinearVelocity = Vector2.zero;
            hasDrivenLinearVelocity = false;
            linearDrivenFixedTime = 0d;
        }

        public void ClearDrivenAngularVelocity()
        {
            drivenAngularVelocityDegrees = 0f;
            hasDrivenAngularVelocity = false;
            angularDrivenFixedTime = 0d;
        }

        public void ClearDrivenVelocity()
        {
            ClearDrivenLinearVelocity();
            ClearDrivenAngularVelocity();
        }

        private void OnDisable() => ClearDrivenVelocity();

        private bool IsLinearFresh()
        {
            if (!hasDrivenLinearVelocity) return false;
            if (Math.Abs(Time.fixedTimeAsDouble - linearDrivenFixedTime) <= StepTimeTolerance)
                return true;
            ClearDrivenLinearVelocity();
            return false;
        }

        private bool IsAngularFresh()
        {
            if (!hasDrivenAngularVelocity) return false;
            if (Math.Abs(Time.fixedTimeAsDouble - angularDrivenFixedTime) <= StepTimeTolerance)
                return true;
            ClearDrivenAngularVelocity();
            return false;
        }

        private Rigidbody2D ResolveBody()
        {
            if (!cachedBody || !transform.IsChildOf(cachedBody.transform))
                cachedBody = GetComponentInParent<Rigidbody2D>();
            return cachedBody;
        }

        private void EnsureBodyInterpolationAligned()
        {
            if (!alignBodyInterpolation) return;
            var body = ResolveBody();
            if (body && body.bodyType == RigidbodyType2D.Kinematic &&
                body.interpolation == RigidbodyInterpolation2D.None)
            {
                body.interpolation = RigidbodyInterpolation2D.Interpolate;
            }
        }

        public Vector2 SamplePointVelocity(Vector2 worldPoint)
        {
            if (!isActiveAndEnabled) return Vector2.zero;
            var body = ResolveBody();
            if (body && (body.bodyType == RigidbodyType2D.Static || !body.simulated))
                return Vector2.zero;

            bool linearFresh = IsLinearFresh();
            bool angularFresh = IsAngularFresh();
            if (linearFresh || angularFresh)
            {
                Vector2 result = linearFresh
                    ? drivenLinearVelocity
                    : (body ? body.linearVelocity : Vector2.zero);
                float angularDeg = angularFresh
                    ? drivenAngularVelocityDegrees
                    : (body ? body.angularVelocity : 0f);
                if (angularDeg != 0f)
                {
                    float omegaRad = angularDeg * Mathf.Deg2Rad;
                    Vector2 pivot = body ? body.worldCenterOfMass : (Vector2)transform.position;
                    Vector2 r = worldPoint - pivot;
                    result += new Vector2(-omegaRad * r.y, omegaRad * r.x);
                }
                return result;
            }

            if (!body) return Vector2.zero;
            return body.GetPointVelocity(worldPoint);
        }
    }

    /// <summary>
    /// Zero-allocation helper that resolves a supporting 2D collider's world velocity
    /// at a contact or foot point without reparenting the rider's Transform.
    /// </summary>
    public static class ActorPlatformUtility2D
    {
        private static readonly List<KinematicPlatformVelocity2D> TeleportScratch = new(4);

        public static ActorVector3 SamplePointVelocity(Collider2D supportCollider, Vector2 worldPoint, Rigidbody2D ignoreBody = null)
        {
            if (!supportCollider) return ActorVector3.Zero;

            Rigidbody2D body = supportCollider.attachedRigidbody;
            if (body && body == ignoreBody) return ActorVector3.Zero;
            if (body && (body.bodyType == RigidbodyType2D.Static || !body.simulated))
                return ActorVector3.Zero;

            if (supportCollider.TryGetComponent<IActorPlatformVelocity2D>(out var directProvider))
                return ToPlanarActorVector(directProvider.SamplePointVelocity(worldPoint));

            if (!body) return ActorVector3.Zero;

            if (body.TryGetComponent<IActorPlatformVelocity2D>(out var bodyProvider))
                return ToPlanarActorVector(bodyProvider.SamplePointVelocity(worldPoint));

            return ToPlanarActorVector(body.GetPointVelocity(worldPoint));
        }

        /// <summary>
        /// Immediately teleports a kinematic Rigidbody2D without leaving a 1-frame interpolation smear,
        /// clearing any KinematicPlatformVelocity2D providers on the body or its child colliders.
        /// </summary>
        public static void TeleportBodyImmediate(Rigidbody2D body, Vector2 worldPosition, float worldRotationDegrees)
        {
            if (!body) return;
            TeleportScratch.Clear();
            body.GetComponentsInChildren(true, TeleportScratch);
            for (int i = 0; i < TeleportScratch.Count; i++)
            {
                if (TeleportScratch[i]) TeleportScratch[i].ClearDrivenVelocity();
            }
            TeleportScratch.Clear();

            body.linearVelocity = Vector2.zero;
            body.angularVelocity = 0f;
            var prevInterpolation = body.interpolation;
            if (prevInterpolation != RigidbodyInterpolation2D.None)
                body.interpolation = RigidbodyInterpolation2D.None;
            body.position = worldPosition;
            body.rotation = worldRotationDegrees;
            if (prevInterpolation != RigidbodyInterpolation2D.None)
                body.interpolation = prevInterpolation;
        }

        private static ActorVector3 ToPlanarActorVector(Vector2 v) =>
            new(float.IsFinite(v.x) ? v.x : 0f, float.IsFinite(v.y) ? v.y : 0f, 0f);
    }
}
