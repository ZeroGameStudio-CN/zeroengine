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

        private bool ownsGameObject;

        private static void DestroySchedulerTarget(ActorPlatformCarryScheduler2D target)
        {
            if (target == null) return;
            UnityEngine.Object toDestroy = target.ownsGameObject ? (UnityEngine.Object)target.gameObject : target;
            if (Application.isPlaying)
                Destroy(toDestroy);
            else
                DestroyImmediate(toDestroy);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Riders.Clear();
            PendingAdd.Clear();
            PendingRemove.Clear();
            isStepping = false;
            isQuitting = true;
            var existing = host;
            host = null;
            if (existing != null)
                DestroySchedulerTarget(existing);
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
                hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild
            };
            DontDestroyOnLoad(go);
            host = go.AddComponent<ActorPlatformCarryScheduler2D>();
            host.ownsGameObject = true;
        }

        private void Awake()
        {
            if (host != null && host && host != this)
            {
                DestroySchedulerTarget(this);
                return;
            }
            host = this;
        }

        private void FixedUpdate()
        {
            if (!ReferenceEquals(host, this))
            {
                DestroySchedulerTarget(this);
                return;
            }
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

        /// <summary>
        /// Ensures a <see cref="KinematicPlatformVelocity2D"/> exists on <paramref name="body"/>'s GameObject
        /// and aligns kinematic body interpolation to match interpolated dynamic riders.
        /// </summary>
        public static KinematicPlatformVelocity2D Ensure(Rigidbody2D body)
        {
            if (!body) return null;
            if (!body.TryGetComponent<KinematicPlatformVelocity2D>(out var provider))
                provider = body.gameObject.AddComponent<KinematicPlatformVelocity2D>();
            provider.EnsureBodyInterpolationAligned();
            return provider;
        }

        /// <summary>
        /// Drives a kinematic Rigidbody2D to <paramref name="targetWorldPosition"/> via MovePosition while
        /// publishing exact same-step linear velocity for zero-lag platform carry.
        /// </summary>
        public void MovePosition(Vector2 targetWorldPosition, float deltaTime = -1f)
        {
            var body = ResolveBody();
            if (!body) return;
            EnsureBodyInterpolationAligned();
            float dt = Mathf.Max(deltaTime > 0f ? deltaTime : Time.fixedDeltaTime, 1e-4f);
            SetDrivenVelocity((targetWorldPosition - body.position) / dt);
            body.MovePosition(targetWorldPosition);
        }

        /// <summary>
        /// Drives a kinematic Rigidbody2D to <paramref name="targetWorldRotationDegrees"/> via MoveRotation while
        /// publishing exact same-step angular velocity for rotating platform carry.
        /// </summary>
        public void MoveRotation(float targetWorldRotationDegrees, float deltaTime = -1f)
        {
            var body = ResolveBody();
            if (!body) return;
            EnsureBodyInterpolationAligned();
            float dt = Mathf.Max(deltaTime > 0f ? deltaTime : Time.fixedDeltaTime, 1e-4f);
            SetDrivenAngularVelocity(Mathf.DeltaAngle(body.rotation, targetWorldRotationDegrees) / dt);
            body.MoveRotation(targetWorldRotationDegrees);
        }

        public void StopLinear(bool preserveCurrentStepCarry = false)
        {
            if (preserveCurrentStepCarry) ClearDrivenVelocityAfterCurrentStep();
            else ClearDrivenLinearVelocity();
            var body = ResolveBody();
            if (body && body.bodyType == RigidbodyType2D.Kinematic)
                body.linearVelocity = Vector2.zero;
        }

        public void StopAngular(bool preserveCurrentStepCarry = false)
        {
            if (preserveCurrentStepCarry) ClearDrivenAngularVelocityAfterCurrentStep();
            else ClearDrivenAngularVelocity();
            var body = ResolveBody();
            if (body && body.bodyType == RigidbodyType2D.Kinematic)
                body.angularVelocity = 0f;
        }

        public void StopAll(bool preserveCurrentStepCarry = false)
        {
            StopLinear(preserveCurrentStepCarry);
            StopAngular(preserveCurrentStepCarry);
        }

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

        /// <summary>
        /// Stops a kinematic Rigidbody2D's linear motion and clears or step-scopes its platform velocity provider.
        /// </summary>
        public static void StopKinematicLinear(Rigidbody2D body, bool preserveCurrentStepCarry = false)
        {
            if (!body) return;
            if (body.TryGetComponent<KinematicPlatformVelocity2D>(out var provider))
            {
                if (preserveCurrentStepCarry) provider.ClearDrivenVelocityAfterCurrentStep();
                else provider.ClearDrivenLinearVelocity();
            }
            if (body.bodyType == RigidbodyType2D.Kinematic)
                body.linearVelocity = Vector2.zero;
        }

        /// <summary>
        /// Stops a kinematic Rigidbody2D's angular motion and clears or step-scopes its platform velocity provider.
        /// </summary>
        public static void StopKinematicAngular(Rigidbody2D body, bool preserveCurrentStepCarry = false)
        {
            if (!body) return;
            if (body.TryGetComponent<KinematicPlatformVelocity2D>(out var provider))
            {
                if (preserveCurrentStepCarry) provider.ClearDrivenAngularVelocityAfterCurrentStep();
                else provider.ClearDrivenAngularVelocity();
            }
            if (body.bodyType == RigidbodyType2D.Kinematic)
                body.angularVelocity = 0f;
        }

        /// <summary>
        /// Stops both linear and angular kinematic motion on <paramref name="body"/> and its platform velocity provider.
        /// </summary>
        public static void StopKinematicBody(Rigidbody2D body, bool preserveCurrentStepCarry = false)
        {
            StopKinematicLinear(body, preserveCurrentStepCarry);
            StopKinematicAngular(body, preserveCurrentStepCarry);
        }

        private static ActorVector3 ToPlanarActorVector(Vector2 v) =>
            new(float.IsFinite(v.x) ? v.x : 0f, float.IsFinite(v.y) ? v.y : 0f, 0f);
    }

    /// <summary>
    /// Normalized 2D ground-support contact sample used by <see cref="ActorPlatformSupport2D"/>.
    /// </summary>
    public readonly struct ActorSupportContactSample2D
    {
        public readonly Collider2D Collider;
        public readonly Vector2 Point;
        public readonly float NormalImpulse;

        public ActorSupportContactSample2D(Collider2D collider, Vector2 point, float normalImpulse)
        {
            Collider = collider;
            Point = point;
            NormalImpulse = normalImpulse;
        }
    }

    /// <summary>
    /// Zero-allocation Box2D load-bearing ground-support contact sampler, one-way disabled-contact guard,
    /// and nearest-hit raycast helper for moving/rotating 2D platforms and edge overhangs.
    /// </summary>
    public static class ActorPlatformSupport2D
    {
        private static readonly List<ContactPoint2D> ContactScratch = new(8);
        private static readonly RaycastHit2D[] RayHitScratch = new RaycastHit2D[16];
        private static readonly RaycastHit2D[] RayHitOverflowScratch = new RaycastHit2D[64];
        private static ActorSupportContactSample2D[] sampleBuffer = new ActorSupportContactSample2D[8];

        /// <summary>
        /// Computes the world-space collider bounds aligned to the attached <see cref="Rigidbody2D"/> physics position
        /// so interpolated <see cref="Transform"/> lag or unsynced <see cref="Rigidbody2D.position"/> updates do not
        /// skew containment or sensor bounds.
        /// </summary>
        public static bool TryGetPhysicsBodyBounds(Collider2D bodyCollider, out Bounds bounds)
        {
            if (!bodyCollider)
            {
                bounds = default;
                return false;
            }

            bounds = bodyCollider.bounds;
            Rigidbody2D rb = bodyCollider.attachedRigidbody;
            if (rb && (bodyCollider is BoxCollider2D || bodyCollider is CircleCollider2D || bodyCollider is CapsuleCollider2D))
            {
                Vector2 worldCenter = bodyCollider.transform.TransformPoint(bodyCollider.offset);
                Vector2 delta = rb.position - (Vector2)rb.transform.position;
                if (float.IsFinite(worldCenter.x) && float.IsFinite(worldCenter.y) &&
                    float.IsFinite(delta.x) && float.IsFinite(delta.y))
                {
                    worldCenter += delta;
                    bounds.center = new Vector3(worldCenter.x, worldCenter.y, bounds.center.z);
                }
            }

            Vector3 size = bounds.size;
            if (!float.IsFinite(size.x) || !float.IsFinite(size.y) || size.x <= 0f || size.y <= 0f)
            {
                bounds = default;
                return false;
            }

            return true;
        }

        public static bool HasSupportingGroundContact(
            Collider2D bodyCollider,
            LayerMask supportMask,
            Collider2D expectedCollider = null,
            float minNormalAngle = 30f,
            float maxNormalAngle = 150f)
        {
            if (!bodyCollider) return false;
            var filter = CreateSupportFilter(supportMask, minNormalAngle, maxNormalAngle);
            int count = bodyCollider.GetContacts(filter, ContactScratch);
            if (count <= 0) return false;

            float centerY = bodyCollider.bounds.center.y;
            int collLayer = bodyCollider.gameObject.layer;
            for (int i = 0; i < count; i++)
            {
                var contact = ContactScratch[i];
                var col = contact.collider;
                if (!contact.enabled || !col || contact.point.y >= centerY) continue;
                if (expectedCollider && col != expectedCollider) continue;
                if (UnityEngine.Physics2D.GetIgnoreCollision(bodyCollider, col) ||
                    UnityEngine.Physics2D.GetIgnoreLayerCollision(collLayer, col.gameObject.layer))
                    continue;
                return true;
            }

            return false;
        }

        public static bool TryGetSupportingGroundContact(
            Collider2D bodyCollider,
            LayerMask supportMask,
            out Collider2D supportCollider,
            out Vector2 contactPoint,
            Collider2D preferredCollider = null,
            float minNormalAngle = 30f,
            float maxNormalAngle = 150f)
        {
            supportCollider = null;
            contactPoint = default;
            if (!bodyCollider) return false;

            var filter = CreateSupportFilter(supportMask, minNormalAngle, maxNormalAngle);
            int count = bodyCollider.GetContacts(filter, ContactScratch);
            if (count <= 0) return false;

            if (sampleBuffer.Length < count)
                sampleBuffer = new ActorSupportContactSample2D[Mathf.Max(8, count)];

            float centerY = bodyCollider.bounds.center.y;
            int collLayer = bodyCollider.gameObject.layer;
            int validCount = 0;

            for (int i = 0; i < count; i++)
            {
                var contact = ContactScratch[i];
                var col = contact.collider;
                if (!contact.enabled || !col || contact.point.y >= centerY) continue;
                if (UnityEngine.Physics2D.GetIgnoreCollision(bodyCollider, col) ||
                    UnityEngine.Physics2D.GetIgnoreLayerCollision(collLayer, col.gameObject.layer))
                    continue;
                sampleBuffer[validCount++] = new ActorSupportContactSample2D(col, contact.point, contact.normalImpulse);
            }

            if (validCount <= 0) return false;
            return TrySelectSupportingContact(sampleBuffer.AsSpan(0, validCount), preferredCollider,
                out supportCollider, out contactPoint);
        }

        /// <summary>
        /// Aggregates total load-bearing normal impulse per collider (handling multi-contact seams),
        /// ranks by total impulse with preferred-collider and elevation tie-breakers, and returns the
        /// impulse-weighted contact point (falling back to upper-most contacts when all impulses are zero).
        /// </summary>
        public static bool TrySelectSupportingContact(
            ReadOnlySpan<ActorSupportContactSample2D> samples,
            Collider2D preferredCollider,
            out Collider2D supportCollider,
            out Vector2 contactPoint)
        {
            supportCollider = null;
            contactPoint = default;
            if (samples.Length <= 0) return false;

            Collider2D bestCollider = null;
            float bestTotalImpulse = float.NegativeInfinity;
            float bestMaxY = float.NegativeInfinity;
            bool bestIsPreferred = false;

            for (int i = 0; i < samples.Length; i++)
            {
                var col = samples[i].Collider;
                if (!col) continue;

                bool seen = false;
                for (int prev = 0; prev < i; prev++)
                {
                    if (samples[prev].Collider == col)
                    {
                        seen = true;
                        break;
                    }
                }
                if (seen) continue;

                float totalImpulse = 0f;
                float maxY = float.NegativeInfinity;
                for (int j = i; j < samples.Length; j++)
                {
                    if (samples[j].Collider != col) continue;
                    float imp = samples[j].NormalImpulse;
                    if (float.IsFinite(imp) && imp > 0f) totalImpulse += imp;
                    if (samples[j].Point.y > maxY) maxY = samples[j].Point.y;
                }

                bool isPreferred = preferredCollider && col == preferredCollider;
                bool better = bestCollider == null
                    || totalImpulse > bestTotalImpulse + 1e-4f
                    || (Mathf.Abs(totalImpulse - bestTotalImpulse) <= 1e-4f && isPreferred && !bestIsPreferred)
                    || (Mathf.Abs(totalImpulse - bestTotalImpulse) <= 1e-4f && isPreferred == bestIsPreferred && maxY > bestMaxY);

                if (better)
                {
                    bestCollider = col;
                    bestTotalImpulse = totalImpulse;
                    bestMaxY = maxY;
                    bestIsPreferred = isPreferred;
                }
            }

            if (!bestCollider) return false;

            if (bestTotalImpulse > 1e-4f)
            {
                Vector2 weightedSum = Vector2.zero;
                for (int i = 0; i < samples.Length; i++)
                {
                    if (samples[i].Collider != bestCollider) continue;
                    float imp = samples[i].NormalImpulse;
                    if (float.IsFinite(imp) && imp > 0f)
                        weightedSum += samples[i].Point * imp;
                }
                supportCollider = bestCollider;
                contactPoint = weightedSum / bestTotalImpulse;
                return true;
            }

            Vector2 topSum = Vector2.zero;
            int topCount = 0;
            for (int i = 0; i < samples.Length; i++)
            {
                if (samples[i].Collider != bestCollider) continue;
                if (samples[i].Point.y >= bestMaxY - 1e-3f)
                {
                    topSum += samples[i].Point;
                    topCount++;
                }
            }

            if (topCount <= 0) return false;
            supportCollider = bestCollider;
            contactPoint = topSum / topCount;
            return true;
        }

        /// <summary>
        /// True when Box2D currently holds a disabled contact (such as an upward pass-through on a
        /// PlatformEffector2D) between <paramref name="bodyCollider"/> and <paramref name="expectedCollider"/>.
        /// </summary>
        public static bool HasDisabledContact(Collider2D bodyCollider, Collider2D expectedCollider, LayerMask supportMask)
        {
            if (!bodyCollider || !expectedCollider) return false;
            var filter = new ContactFilter2D { useTriggers = false };
            filter.SetLayerMask(supportMask);
            int count = bodyCollider.GetContacts(filter, ContactScratch);
            for (int i = 0; i < count; i++)
            {
                var contact = ContactScratch[i];
                if (contact.collider == expectedCollider && !contact.enabled)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Sweeps <paramref name="rayCount"/> downward rays across [<paramref name="rayStart"/>, <paramref name="rayEnd"/>]
        /// and returns the nearest valid hit on <paramref name="expectedCollider"/>, skipping self and foreground colliders
        /// ignored via <see cref="UnityEngine.Physics2D.GetIgnoreCollision"/> or
        /// <see cref="UnityEngine.Physics2D.GetIgnoreLayerCollision"/>, while still letting solid non-ignored foregrounds
        /// occlude <paramref name="expectedCollider"/> and rejecting disabled one-way contacts.
        /// </summary>
        public static bool TryRaycastSupportingCollider(
            Collider2D bodyCollider,
            Collider2D expectedCollider,
            Vector2 rayStart,
            Vector2 rayEnd,
            int rayCount,
            float maxDistance,
            LayerMask supportMask,
            out RaycastHit2D matchedHit,
            float minNormalY = 0.5f)
        {
            matchedHit = default;
            if (!bodyCollider || !expectedCollider || !float.IsFinite(maxDistance) || maxDistance <= 0f) return false;
            int bodyLayer = bodyCollider.gameObject.layer;
            if (UnityEngine.Physics2D.GetIgnoreCollision(bodyCollider, expectedCollider) ||
                UnityEngine.Physics2D.GetIgnoreLayerCollision(bodyLayer, expectedCollider.gameObject.layer))
                return false;
            if (HasDisabledContact(bodyCollider, expectedCollider, supportMask))
                return false;

            int count = Mathf.Max(1, rayCount);
            var physicsScene = bodyCollider.gameObject.scene.GetPhysicsScene2D();
            var filter = new ContactFilter2D { useTriggers = false };
            filter.SetLayerMask(supportMask);
            float bestDistance = float.PositiveInfinity;
            bool found = false;

            for (int i = 0; i < count; i++)
            {
                float t = count > 1 ? (float)i / (count - 1) : 0.5f;
                Vector2 origin = Vector2.Lerp(rayStart, rayEnd, t);
                if (TryRaycastSupportingSingleRay(
                        physicsScene, origin, maxDistance, filter, bodyCollider, bodyLayer,
                        expectedCollider, minNormalY, out RaycastHit2D hit) &&
                    hit.distance < bestDistance)
                {
                    bestDistance = hit.distance;
                    matchedHit = hit;
                    found = true;
                }
            }

            return found;
        }

        private static bool TryRaycastSupportingSingleRay(
            PhysicsScene2D physicsScene,
            Vector2 origin,
            float maxDistance,
            ContactFilter2D filter,
            Collider2D bodyCollider,
            int bodyLayer,
            Collider2D expectedCollider,
            float minNormalY,
            out RaycastHit2D matchedHit)
        {
            if (TryScanSupportingRayBuffer(
                    physicsScene, origin, maxDistance, filter, bodyCollider, bodyLayer,
                    expectedCollider, minNormalY, RayHitScratch, out matchedHit, out bool resolvedOrOccluded))
            {
                return true;
            }

            if (resolvedOrOccluded)
                return false;

            return TryScanSupportingRayBuffer(
                physicsScene, origin, maxDistance, filter, bodyCollider, bodyLayer,
                expectedCollider, minNormalY, RayHitOverflowScratch, out matchedHit, out _);
        }

        private static bool TryScanSupportingRayBuffer(
            PhysicsScene2D physicsScene,
            Vector2 origin,
            float maxDistance,
            ContactFilter2D filter,
            Collider2D bodyCollider,
            int bodyLayer,
            Collider2D expectedCollider,
            float minNormalY,
            RaycastHit2D[] buffer,
            out RaycastHit2D matchedHit,
            out bool resolvedOrOccluded)
        {
            matchedHit = default;
            int hitCount = physicsScene.Raycast(origin, Vector2.down, maxDistance, filter, buffer);
            for (int h = 0; h < hitCount; h++)
            {
                RaycastHit2D hit = buffer[h];
                Collider2D hitCol = hit.collider;
                if (!hitCol || hitCol == bodyCollider) continue;
                if (UnityEngine.Physics2D.GetIgnoreCollision(bodyCollider, hitCol) ||
                    UnityEngine.Physics2D.GetIgnoreLayerCollision(bodyLayer, hitCol.gameObject.layer))
                    continue;

                resolvedOrOccluded = true;
                if (hitCol == expectedCollider && hit.normal.y >= minNormalY)
                {
                    matchedHit = hit;
                    return true;
                }
                return false;
            }

            resolvedOrOccluded = hitCount < buffer.Length;
            return false;
        }

        /// <summary>
        /// Physics-body-aligned nearest-hit downward raycast against <paramref name="expectedCollider"/>,
        /// deriving foot ray origins directly from <paramref name="bodyCollider"/>'s attached Rigidbody2D position
        /// so interpolated Transform lag cannot cause false ground drops.
        /// </summary>
        public static bool TryRaycastSupportingCollider(
            Collider2D bodyCollider,
            Collider2D expectedCollider,
            float maxDistance,
            LayerMask supportMask,
            out RaycastHit2D matchedHit,
            int rayCount = 3,
            float rayHorizontalMargin = 0f,
            float minNormalY = 0.5f)
        {
            matchedHit = default;
            if (!bodyCollider) return false;
            Bounds bounds = bodyCollider.bounds;
            Vector2 extents = bounds.extents;
            Vector2 worldCenter = bodyCollider.transform.TransformPoint(bodyCollider.offset);
            Rigidbody2D rb = bodyCollider.attachedRigidbody;
            if (rb)
                worldCenter += rb.position - (Vector2)rb.transform.position;
            Vector2 rayStart = new(worldCenter.x - extents.x - rayHorizontalMargin, worldCenter.y - extents.y);
            Vector2 rayEnd = new(worldCenter.x + extents.x + rayHorizontalMargin, worldCenter.y - extents.y);
            return TryRaycastSupportingCollider(
                bodyCollider, expectedCollider, rayStart, rayEnd, rayCount, maxDistance, supportMask, out matchedHit, minNormalY);
        }

        private static ContactFilter2D CreateSupportFilter(LayerMask supportMask, float minNormalAngle, float maxNormalAngle)
        {
            var filter = new ContactFilter2D { useTriggers = false };
            filter.SetLayerMask(supportMask);
            filter.SetNormalAngle(minNormalAngle, maxNormalAngle);
            return filter;
        }
    }

    /// <summary>
    /// Reusable per-actor moving-platform carry tracker handling Box2D load-bearing contact selection,
    /// fast-descent tight raycast follow grace, and reverse-order intra-step carry grace so interpolated
    /// ground sensors stay aligned to the physics body before late-FixedUpdate platform drivers complete.
    /// </summary>
    public sealed class ActorPlatformCarryTracker2D
    {
        public delegate bool SupportRaycastFallback(Collider2D expectedCollider, float maxDistance, out RaycastHit2D matchedHit);

        private const double StepGraceTimeTolerance = 1e-6;
        private const float CarryActiveSqrThreshold = 1e-8f;

        private Collider2D carriedCollider;
        private Collider2D stepStartCarriedCollider;
        private double stepStartCarryFixedTime;

        public Collider2D CarriedCollider => carriedCollider;
        public Collider2D StepStartCarriedCollider => stepStartCarriedCollider;
        public float FollowRaycastDistance { get; set; } = 0.15f;
        public float MinNormalAngle { get; set; } = 30f;
        public float MaxNormalAngle { get; set; } = 150f;
        public float MinRaycastNormalY { get; set; } = 0.5f;
        public int FallbackRayCount { get; set; } = 3;
        public float FallbackRayHorizontalMargin { get; set; }

        public bool HasLiveCarry(ActorMotionState state) =>
            state != null &&
            (state.PlatformVelocity.SqrMagnitude > CarryActiveSqrThreshold ||
             state.AppliedPlatformVelocity.SqrMagnitude > CarryActiveSqrThreshold);

        public bool HasStepStartGrace(ActorMotionState state, Rigidbody2D body, float timeScale, bool enabled = true) =>
            enabled &&
            state != null &&
            stepStartCarriedCollider != null &&
            Math.Abs(Time.fixedTimeAsDouble - stepStartCarryFixedTime) <= StepGraceTimeTolerance &&
            body && body.bodyType == RigidbodyType2D.Dynamic &&
            timeScale > 0f &&
            !state.IsActivitySuspendedAny &&
            !state.HasVelocityOverride &&
            !state.IsPlatformCarryDetached;

        public bool HasCarryForCurrentStep(ActorMotionState state, Rigidbody2D body, float timeScale, bool enabled = true) =>
            HasLiveCarry(state) || HasStepStartGrace(state, body, timeScale, enabled);

        public void ClearStepStartGrace()
        {
            stepStartCarriedCollider = null;
            stepStartCarryFixedTime = 0d;
        }

        public void Reset()
        {
            carriedCollider = null;
            ClearStepStartGrace();
        }

        /// <summary>
        /// Clears live platform carry or current-step carry grace only when owned by <paramref name="platformCollider"/>.
        /// When live carry matched and <paramref name="stripBodyVelocity"/> is true on a dynamic <paramref name="body"/>,
        /// strips applied carry from <paramref name="state"/> and writes back relative velocity to <paramref name="body"/>.
        /// When <paramref name="stripBodyVelocity"/> is false (e.g. externally simulated or replay actors), resets tracker
        /// ownership and clears desired platform carry without overwriting authoritative rigidbody velocity.
        /// When only step-start grace matched, clears grace only without disturbing unrelated live carry or body velocity.
        /// </summary>
        public bool ClearCarryForCollider(
            Collider2D platformCollider,
            ActorMotionState state,
            Rigidbody2D body,
            float timeScale,
            bool enabled = true,
            bool stripBodyVelocity = true)
        {
            if (!platformCollider || state == null) return false;

            bool hasLive = HasLiveCarry(state) && carriedCollider == platformCollider;
            bool hasGrace = stepStartCarriedCollider == platformCollider &&
                HasStepStartGrace(state, body, timeScale, enabled);
            if (!hasLive && !hasGrace) return false;

            if (hasLive)
            {
                Reset();
                if (stripBodyVelocity && body && body.bodyType == RigidbodyType2D.Dynamic)
                {
                    var observed = body.linearVelocity;
                    if (state.StripPlatformVelocity(new ActorVector3(observed.x, observed.y, 0f), timeScale, out var relative))
                        body.linearVelocity = new Vector2(relative.X, relative.Y);
                }
                else
                {
                    state.ClearPlatformVelocity();
                }
                return true;
            }

            ClearStepStartGrace();
            return true;
        }

        /// <summary>
        /// Captures or prunes intra-step reverse-order carry grace at the start of an actor's physics step
        /// before <see cref="ActorMotionState.ObserveBodyVelocity"/> and early platform sampling run.
        /// Calling multiple times in the same fixed step preserves an already-captured grace window.
        /// </summary>
        public void BeginPhysicsStep(ActorMotionState state, Rigidbody2D body, float timeScale, bool enabled = true)
        {
            bool canCarry = enabled && state != null && timeScale > 0f &&
                body && body.bodyType == RigidbodyType2D.Dynamic &&
                !state.IsActivitySuspendedAny && !state.HasVelocityOverride &&
                !state.IsPlatformCarryDetached;
            if (canCarry && HasLiveCarry(state) && carriedCollider != null)
            {
                stepStartCarriedCollider = carriedCollider;
                stepStartCarryFixedTime = Time.fixedTimeAsDouble;
            }
            else if (!canCarry || !HasStepStartGrace(state, body, timeScale, enabled))
            {
                ClearStepStartGrace();
            }
        }

        /// <summary>
        /// Samples supporting platform world velocity for the actor using load-bearing Box2D contacts first,
        /// then falling back to a tight downward raycast on the already-carried collider during fast descent.
        /// </summary>
        public ActorVector3 SampleCarryVelocity(
            ActorMotionState state,
            Rigidbody2D body,
            Collider2D bodyCollider,
            LayerMask supportMask,
            float timeScale,
            bool enabled = true,
            SupportRaycastFallback raycastFallback = null)
        {
            if (!enabled || state == null || !body || !bodyCollider || timeScale <= 0f ||
                state.IsActivitySuspendedAny || state.HasVelocityOverride ||
                state.IsPlatformCarryDetached || body.bodyType != RigidbodyType2D.Dynamic)
            {
                carriedCollider = null;
                return ActorVector3.Zero;
            }

            Collider2D preferredCollider = carriedCollider != null
                ? carriedCollider
                : (HasStepStartGrace(state, body, timeScale, enabled) ? stepStartCarriedCollider : null);

            if (ActorPlatformSupport2D.TryGetSupportingGroundContact(
                    bodyCollider, supportMask, out var contactCollider, out var contactPoint,
                    preferredCollider, MinNormalAngle, MaxNormalAngle))
            {
                carriedCollider = contactCollider;
                return ActorPlatformUtility2D.SamplePointVelocity(contactCollider, contactPoint, ignoreBody: body);
            }

            Collider2D expectedCarried = carriedCollider != null && HasLiveCarry(state)
                ? carriedCollider
                : (HasStepStartGrace(state, body, timeScale, enabled) ? stepStartCarriedCollider : null);
            if (expectedCarried && FollowRaycastDistance > 0f)
            {
                bool hitOk = raycastFallback != null
                    ? raycastFallback(expectedCarried, FollowRaycastDistance, out var followHit)
                    : ActorPlatformSupport2D.TryRaycastSupportingCollider(
                        bodyCollider, expectedCarried, FollowRaycastDistance, supportMask,
                        out followHit, FallbackRayCount, FallbackRayHorizontalMargin, MinRaycastNormalY);
                if (hitOk && followHit.collider)
                {
                    carriedCollider = followHit.collider;
                    return ActorPlatformUtility2D.SamplePointVelocity(followHit.collider, followHit.point, ignoreBody: body);
                }
            }

            carriedCollider = null;
            return ActorVector3.Zero;
        }

        /// <summary>
        /// Samples supporting platform velocity, reconciles it into <paramref name="state"/>, and clears
        /// the tracked collider when the motion kernel rejects carry (e.g. external upward launch).
        /// </summary>
        public ActorVector3 SyncCarry(
            ActorMotionState state,
            Rigidbody2D body,
            Collider2D bodyCollider,
            LayerMask supportMask,
            float timeScale,
            bool enabled = true,
            bool clearStepStartGrace = false,
            SupportRaycastFallback raycastFallback = null)
        {
            if (state == null) return ActorVector3.Zero;
            ActorVector3 carry = SampleCarryVelocity(state, body, bodyCollider, supportMask, timeScale, enabled, raycastFallback);
            state.SetPlatformVelocity(carry, timeScale);
            if (carry.SqrMagnitude > CarryActiveSqrThreshold && state.PlatformVelocity.SqrMagnitude <= CarryActiveSqrThreshold)
            {
                carriedCollider = null;
                ClearStepStartGrace();
            }
            else if (clearStepStartGrace)
            {
                ClearStepStartGrace();
            }
            return state.PlatformVelocity;
        }

        /// <summary>
        /// Full late-FixedUpdate rider synchronization: samples supporting platform carry, reconciles into
        /// <paramref name="state"/>, clears intra-step grace, and writes back <paramref name="body"/>.linearVelocity
        /// when carry changed or clamping is required.
        /// </summary>
        public bool SyncAndApplyCarry(
            ActorMotionState state,
            Rigidbody2D body,
            Collider2D bodyCollider,
            LayerMask supportMask,
            float timeScale,
            bool enabled = true,
            bool clearStepStartGrace = true,
            SupportRaycastFallback raycastFallback = null)
        {
            if (state == null || !body || body.bodyType != RigidbodyType2D.Dynamic)
            {
                ClearStepStartGrace();
                return false;
            }
            if (!enabled && !HasLiveCarry(state))
            {
                ClearStepStartGrace();
                return false;
            }
            if (timeScale <= 0f || state.IsActivitySuspendedAny || state.HasVelocityOverride)
            {
                ClearStepStartGrace();
                return false;
            }

            SyncCarry(state, body, bodyCollider, supportMask, timeScale, enabled, clearStepStartGrace, raycastFallback);
            var observed = body.linearVelocity;
            var observedVec = new ActorVector3(observed.x, observed.y, 0f);
            if (!state.ShouldWriteBodyVelocity(observedVec, timeScale, out var corrected))
                return false;
            body.linearVelocity = new Vector2(corrected.X, corrected.Y);
            return true;
        }
    }
}
