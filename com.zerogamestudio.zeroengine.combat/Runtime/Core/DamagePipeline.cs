using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

[assembly: InternalsVisibleTo("ZeroEngine.Combat.Physics2D")]
[assembly: InternalsVisibleTo("ZeroEngine.Combat.Physics3D")]

namespace ZeroEngine.Combat.Core
{
    // Per hurtbox, never per actor: two colliders may borrow the same pipeline.
    // Retain method delegates across enable/disable cycles instead of allocating on each transition.
    internal struct HurtboxBinding
    {
        private readonly Action<bool> dodge, visible;
        private readonly Action<CombatHitReceipt> hit;
        private bool owned, subscribed;
        public DamagePipeline Pipeline { get; private set; }

        public HurtboxBinding(Action<bool> dodge, Action<bool> visible, Action<CombatHitReceipt> hit)
        {
            this = default;
            this.dodge = dodge;
            this.visible = visible;
            this.hit = hit;
        }

        public void Bind(DamagePipeline pipeline, bool ownsPipeline, bool active)
        {
            Unsubscribe();
            Pipeline = pipeline;
            owned = ownsPipeline;
            if (active) Subscribe();
        }

        public void Subscribe()
        {
            if (subscribed) return;
            Pipeline.Dodge.EffectiveDodgeChanged += dodge;
            Pipeline.Immunity.VisibleImmunityChanged += visible;
            Pipeline.HitResolved += hit;
            subscribed = true;
        }

        public void Unsubscribe()
        {
            if (!subscribed) return;
            Pipeline.Dodge.EffectiveDodgeChanged -= dodge;
            Pipeline.Immunity.VisibleImmunityChanged -= visible;
            Pipeline.HitResolved -= hit;
            subscribed = false;
        }

        public void ClearOwnedSources()
        {
            if (!owned) return;
            // A dodge listener can rebind the driver. Never clear the replacement's immunity.
            var ownedPipeline = Pipeline;
            ownedPipeline.Dodge.ClearAllSources();
            ownedPipeline.Immunity.ClearAllSources();
        }
    }

    public interface IDamageVitalSink
    {
        float CurrentHealth { get; }
        float MaxHealth { get; }
        float CurrentShield { get; }
        float MaxShield { get; }
        bool IsDying { get; }

        void ApplyHeal(float amount);
        void ApplyDamage(float amount, bool bypassShield);
    }

    public struct DamageApplicationRequest
    {
        public CombatActorId SourceActor;
        public float Amount;
        public float FinalDamageMultiplier;
        public CombatDamageFlags Flags;
        public CombatVector3 HitPoint;
        public CombatVector3 HitNormal;
        public CombatFeedbackId FeedbackId;
        public bool IsDestructibleTarget;
        public bool CanReceiveDamage;
        public float DestructibleFlatDamage;
        public AttackAttribution Attribution;
        public AttackGeometry Geometry;
        public AttackIdentity Identity;

        public static DamageApplicationRequest CreateDefault(float amount, CombatActorId sourceActor = default) => new()
        {
            SourceActor = sourceActor,
            Amount = amount,
            FinalDamageMultiplier = 1f,
            Flags = CombatDamageFlags.None,
            CanReceiveDamage = true,
            DestructibleFlatDamage = 1f
        };
    }

    public readonly struct DamagePipelineResult
    {
        public readonly bool Processed;
        public readonly bool BlockedByDodge;
        public readonly bool BlockedByImmunity;
        public readonly CombatHitReceipt Receipt;

        public DamagePipelineResult(bool processed, bool blockedByDodge, bool blockedByImmunity, CombatHitReceipt receipt)
        {
            Processed = processed;
            BlockedByDodge = blockedByDodge;
            BlockedByImmunity = blockedByImmunity;
            Receipt = receipt;
        }
    }

    /// <summary>
    /// Pure C# dimension-agnostic authoritative damage settlement pipeline.
    /// Isolates per-sink reentrant delta accounting by reference identity using decimal precision (avoiding float/double
    /// cancellation even at huge vital pools), tracks exact child exit states for Lethal/ShieldBroken attribution
    /// across exceptions and refills, snapshots Epoch/TargetActorId at entry, guards LastReceipt monotonicity,
    /// and delivers HitResolved receipts in strict FIFO sequence order even when subscribers throw.
    /// </summary>
    public sealed class DamagePipeline
    {
        private sealed class ReferenceComparer : IEqualityComparer<IDamageVitalSink>
        {
            public bool Equals(IDamageVitalSink x, IDamageVitalSink y) => ReferenceEquals(x, y);
            public int GetHashCode(IDamageVitalSink obj) => RuntimeHelpers.GetHashCode(obj);
        }

        private sealed class FrameNode
        {
            public bool InApplyWindow;
            public bool UseDecimal = true;
            public decimal ChildHealthDeltaDec;
            public decimal ChildShieldDeltaDec;
            public double ChildHealthDeltaDbl;
            public double ChildShieldDeltaDbl;
            public bool LastChildCausedHealthZero;
            public bool LastChildCausedShieldZero;
        }

        private const double DecimalSafeThreshold = 1e27d;

        /// <summary>
        /// Converts a finite IEEE-754 float within [-1e27, +1e27] into its exact mathematical decimal value
        /// without C#'s default 7-digit float-to-decimal rounding (preserving exact integer deltas even at 2^54).
        /// </summary>
        private static bool TryFloatToExactDecimal(float value, out decimal result)
        {
            result = 0m;
            if (!CombatVector3.IsFiniteScalar(value)) return false;
            double d = value;
            if (Math.Abs(d) > DecimalSafeThreshold) return false;
            if (value == 0f) return true;

            int bits = BitConverter.SingleToInt32Bits(value);
            bool negative = (bits & unchecked((int)0x80000000)) != 0;
            int rawExp = (bits >> 23) & 0xFF;
            int frac = bits & 0x7FFFFF;

            int mantissa;
            int exp2;
            if (rawExp == 0)
            {
                // Subnormal float: exact value is tiny (< 1e-37), safely representable via double cast.
                result = (decimal)d;
                return true;
            }

            mantissa = (1 << 23) | frac;
            exp2 = rawExp - 127 - 23;

            decimal acc = mantissa;
            if (exp2 > 0)
            {
                while (exp2 >= 30) { acc *= 1073741824m; exp2 -= 30; }
                if (exp2 > 0) acc *= (1m * (1 << exp2));
            }
            else if (exp2 < 0)
            {
                int negExp = -exp2;
                if (negExp > 28)
                {
                    result = (decimal)d;
                    return true;
                }
                acc /= (1m * (1 << negExp));
            }

            result = negative ? -acc : acc;
            return true;
        }

        private readonly CombatReceiptSequenceGenerator sequenceGenerator;
        private readonly Dictionary<IDamageVitalSink, Stack<FrameNode>> sinkStacks = new(new ReferenceComparer());
        private readonly Stack<Stack<FrameNode>> sinkStackPool = new(4);
        private readonly Stack<FrameNode> frameNodePool = new(4);
        private readonly Queue<CombatHitReceipt> pendingReceipts = new();
        private readonly object hitResolvedSync = new();
        private Action<CombatHitReceipt> hitResolved;
        private Delegate[] cachedHitResolvedList;
        private int totalApplicationDepth;
        private bool isDispatchingReceipts;

        internal int SinkStackAllocationsForTest { get; private set; }
        internal int FrameNodeAllocationsForTest { get; private set; }
        internal int HitResolvedSnapshotBuildsForTest { get; private set; }

        private Stack<FrameNode> RentSinkStack()
        {
            if (sinkStackPool.Count > 0) return sinkStackPool.Pop();
            SinkStackAllocationsForTest++;
            return new Stack<FrameNode>(2);
        }

        private void ReturnSinkStack(Stack<FrameNode> stack)
        {
            if (stack == null) return;
            stack.Clear();
            if (sinkStackPool.Count < 16)
                sinkStackPool.Push(stack);
        }

        private FrameNode RentFrameNode(bool useDecimal)
        {
            FrameNode node;
            if (frameNodePool.Count > 0)
            {
                node = frameNodePool.Pop();
            }
            else
            {
                FrameNodeAllocationsForTest++;
                node = new FrameNode();
            }
            node.InApplyWindow = false;
            node.UseDecimal = useDecimal;
            node.ChildHealthDeltaDec = 0m;
            node.ChildShieldDeltaDec = 0m;
            node.ChildHealthDeltaDbl = 0d;
            node.ChildShieldDeltaDbl = 0d;
            node.LastChildCausedHealthZero = false;
            node.LastChildCausedShieldZero = false;
            return node;
        }

        private void ReturnFrameNode(FrameNode node)
        {
            if (node != null && frameNodePool.Count < 16)
                frameNodePool.Push(node);
        }

        public DamagePipeline(
            CombatActorId targetActorId = default,
            bool defaultDodge = false,
            CombatReceiptSequenceGenerator sharedSequence = null)
        {
            TargetActorId = targetActorId;
            Dodge = new DodgeOwnershipLedger(defaultDodge);
            Immunity = new DamageImmunityLedger();
            sequenceGenerator = sharedSequence ?? new CombatReceiptSequenceGenerator();
            Epoch = 1u;
        }

        public CombatActorId TargetActorId { get; set; }
        public uint Epoch { get; set; }
        public DodgeOwnershipLedger Dodge { get; }
        public DamageImmunityLedger Immunity { get; }
        public int ApplicationDepth => totalApplicationDepth;
        public CombatHitReceipt LastReceipt { get; private set; }
        public event Action<CombatHitReceipt> HitResolved
        {
            add
            {
                lock (hitResolvedSync)
                {
                    hitResolved += value;
                    cachedHitResolvedList = null;
                }
            }
            remove
            {
                lock (hitResolvedSync)
                {
                    hitResolved -= value;
                    cachedHitResolvedList = null;
                }
            }
        }

        private Delegate[] GetHitResolvedSnapshot()
        {
            lock (hitResolvedSync)
            {
                if (hitResolved == null) return null;
                if (cachedHitResolvedList == null)
                {
                    HitResolvedSnapshotBuildsForTest++;
                    cachedHitResolvedList = hitResolved.GetInvocationList();
                }
                return cachedHitResolvedList;
            }
        }

        public void ResetLifecycle(uint nextEpoch)
        {
            Epoch = nextEpoch == 0u ? 1u : nextEpoch;
            Dodge.ClearAllSources();
            Immunity.ClearAllSources();
            if (totalApplicationDepth == 0)
                sinkStacks.Clear();
        }

        /// <summary>
        /// Executes one authoritative hit or heal against <paramref name="sink"/>, optionally invoking
        /// <paramref name="beforeApply"/> before vital mutation and <paramref name="customApply"/> instead of default sink calls.
        /// </summary>
        public DamagePipelineResult Apply(
            in DamageApplicationRequest request,
            IDamageVitalSink sink,
            Action<float, CombatDamageFlags> beforeApply = null,
            Action<float, CombatDamageFlags, bool> customApply = null)
        {
            if (sink == null) throw new ArgumentNullException(nameof(sink));

            float entryHealthF = sink.CurrentHealth;
            float entryShieldF = sink.CurrentShield;
            decimal entryHealthDec = 0m;
            decimal entryShieldDec = 0m;
            bool entryDecSafe = TryFloatToExactDecimal(entryHealthF, out entryHealthDec)
                             && TryFloatToExactDecimal(entryShieldF, out entryShieldDec);

            if (!sinkStacks.TryGetValue(sink, out var stack))
            {
                stack = RentSinkStack();
                sinkStacks[sink] = stack;
            }

            var node = RentFrameNode(entryDecSafe);
            stack.Push(node);
            totalApplicationDepth++;

            CombatHitReceipt producedReceipt = default;
            bool shouldPublishReceipt = false;

            try
            {
                var result = ApplyCore(request, sink, node, beforeApply, customApply);
                if (result.Processed)
                {
                    producedReceipt = result.Receipt;
                    shouldPublishReceipt = true;
                }
                return result;
            }
            finally
            {
                Exception dispatchException = null;
                if (shouldPublishReceipt)
                {
                    if (!LastReceipt.IsValid ||
                        CombatOrdering.IsNewerReceipt(producedReceipt.Epoch, producedReceipt.ReceiptSequence, LastReceipt.Epoch, LastReceipt.ReceiptSequence))
                    {
                        LastReceipt = producedReceipt;
                    }

                    // Dispatch receipt while this frame is still on stack (InApplyWindow == false) so any vital
                    // side-effects performed by HitResolved listeners (e.g. shield refill) are reflected in
                    // exitHealthF / exitShieldF propagated to an enclosing parent frame.
                    try
                    {
                        EnqueueAndDispatchReceipt(producedReceipt);
                    }
                    catch (Exception ex)
                    {
                        dispatchException = ex;
                    }
                }

                float exitHealthF = sink.CurrentHealth;
                float exitShieldF = sink.CurrentShield;

                stack.Pop();
                totalApplicationDepth--;

                if (stack.Count > 0)
                {
                    var parent = stack.Peek();
                    if (parent.InApplyWindow)
                    {
                        decimal exitHealthDec = 0m;
                        decimal exitShieldDec = 0m;
                        bool exitDecSafe = entryDecSafe && parent.UseDecimal
                            && TryFloatToExactDecimal(exitHealthF, out exitHealthDec)
                            && TryFloatToExactDecimal(exitShieldF, out exitShieldDec);
                        if (exitDecSafe)
                        {
                            parent.ChildHealthDeltaDec += entryHealthDec - exitHealthDec;
                            parent.ChildShieldDeltaDec += entryShieldDec - exitShieldDec;
                        }
                        else
                        {
                            if (parent.UseDecimal)
                            {
                                parent.ChildHealthDeltaDbl = (double)parent.ChildHealthDeltaDec;
                                parent.ChildShieldDeltaDbl = (double)parent.ChildShieldDeltaDec;
                                parent.UseDecimal = false;
                            }
                            parent.ChildHealthDeltaDbl += (double)entryHealthF - exitHealthF;
                            parent.ChildShieldDeltaDbl += (double)entryShieldF - exitShieldF;
                        }

                        // Update state-transition attribution only when this child actually transitioned >0 -> <=0
                        // (or restored >0), leaving parent's attribution untouched if the vital was already <=0 on child entry.
                        if (entryHealthF > 0f && exitHealthF <= 0f)
                            parent.LastChildCausedHealthZero = true;
                        else if (exitHealthF > 0f)
                            parent.LastChildCausedHealthZero = false;

                        if (entryShieldF > 0f && exitShieldF <= 0f)
                            parent.LastChildCausedShieldZero = true;
                        else if (exitShieldF > 0f)
                            parent.LastChildCausedShieldZero = false;
                    }
                }
                else
                {
                    sinkStacks.Remove(sink);
                    ReturnSinkStack(stack);
                }

                ReturnFrameNode(node);

                if (dispatchException != null)
                    ExceptionDispatchInfo.Capture(dispatchException).Throw();
            }
        }

        private DamagePipelineResult ApplyCore(
            in DamageApplicationRequest request,
            IDamageVitalSink sink,
            FrameNode node,
            Action<float, CombatDamageFlags> beforeApply,
            Action<float, CombatDamageFlags, bool> customApply)
        {
            if (!request.CanReceiveDamage) return default;
            if (sink.CurrentHealth <= 0f || sink.IsDying) return default;
            if (!CombatVector3.IsFiniteScalar(request.Amount)) return default;

            bool isDestructible = request.IsDestructibleTarget || (request.Flags & CombatDamageFlags.Destructible) != 0;
            bool isHeal = (request.Flags & CombatDamageFlags.Heal) != 0;
            bool isWeaponHit = (request.Flags & CombatDamageFlags.WeaponHit) != 0;
            if (isDestructible && !isWeaponHit) return default;

            // Capture epoch and target actor at entry so lifecycle resets/rebinds inside callbacks cannot mutate an in-flight receipt.
            uint capturedEpoch = Epoch == 0u ? 1u : Epoch;
            CombatActorId capturedTarget = TargetActorId;

            CombatDamageFlags flags = request.Flags;
            if (isDestructible) flags |= CombatDamageFlags.Destructible;
            if (request.Attribution.NoReflect) flags |= CombatDamageFlags.NoReflect;

            float requestedDamage = request.Amount;
            float resolvedDamage = requestedDamage;
            bool immuneBlocked = Immunity.IsImmune && !isHeal;

            // Dodge primarily disables the physical hurtbox collider; direct non-collider calls (e.g. DoTs)
            // still resolve unless Immunity is active, and Immunity+Dodge suppresses immune hit receipts/feedback.
            if (immuneBlocked)
            {
                resolvedDamage = 0f;
                flags |= CombatDamageFlags.Immune;
                if (isDestructible) flags &= ~CombatDamageFlags.Critical;
                if (Dodge.EffectiveDodge)
                {
                    return new DamagePipelineResult(false, blockedByDodge: true, blockedByImmunity: true, default);
                }
            }
            else if (isDestructible)
            {
                resolvedDamage = CombatVector3.IsFiniteScalar(request.DestructibleFlatDamage) && request.DestructibleFlatDamage > 0f
                    ? request.DestructibleFlatDamage
                    : 1f;
                flags &= ~CombatDamageFlags.Critical;
            }
            else if (!isHeal && request.FinalDamageMultiplier != 1f)
            {
                float multiplied = resolvedDamage * request.FinalDamageMultiplier;
                if (CombatVector3.IsFiniteScalar(multiplied))
                    resolvedDamage = multiplied;
            }

            if (resolvedDamage < 0f) resolvedDamage = 0f;

            beforeApply?.Invoke(resolvedDamage, flags);

            float directHealthBeforeF = sink.CurrentHealth;
            float directShieldBeforeF = sink.CurrentShield;
            decimal directHealthBeforeDec = 0m;
            decimal directShieldBeforeDec = 0m;
            bool useDec = TryFloatToExactDecimal(directHealthBeforeF, out directHealthBeforeDec)
                       && TryFloatToExactDecimal(directShieldBeforeF, out directShieldBeforeDec);
            node.UseDecimal = useDec;
            node.ChildHealthDeltaDec = 0m;
            node.ChildShieldDeltaDec = 0m;
            node.ChildHealthDeltaDbl = 0d;
            node.ChildShieldDeltaDbl = 0d;
            node.LastChildCausedHealthZero = false;
            node.LastChildCausedShieldZero = false;
            node.InApplyWindow = true;

            try
            {
                if (customApply != null)
                {
                    customApply(resolvedDamage, flags, immuneBlocked);
                }
                else if (isHeal)
                {
                    if (resolvedDamage > 0f)
                        sink.ApplyHeal(resolvedDamage);
                }
                else if (!immuneBlocked && resolvedDamage > 0f)
                {
                    bool bypassShield = (flags & CombatDamageFlags.BypassShield) != 0 || isDestructible;
                    sink.ApplyDamage(resolvedDamage, bypassShield);
                }
            }
            finally
            {
                node.InApplyWindow = false;
            }

            float actualHealthAfterF = sink.CurrentHealth;
            float actualShieldAfterF = sink.CurrentShield;

            float directHealthAfterF;
            float directShieldAfterF;
            float exactHealthDeltaF;
            float exactShieldDeltaF;
            bool healthReducedDirectly;
            bool shieldReducedDirectly;

            if (node.UseDecimal
                && TryFloatToExactDecimal(actualHealthAfterF, out decimal actualHealthAfterDec)
                && TryFloatToExactDecimal(actualShieldAfterF, out decimal actualShieldAfterDec))
            {
                decimal directHealthDropDec = (directHealthBeforeDec - actualHealthAfterDec) - node.ChildHealthDeltaDec;
                decimal directShieldDropDec = (directShieldBeforeDec - actualShieldAfterDec) - node.ChildShieldDeltaDec;
                decimal directHealthAfterDec = directHealthBeforeDec - directHealthDropDec;
                decimal directShieldAfterDec = directShieldBeforeDec - directShieldDropDec;

                directHealthAfterF = (float)directHealthAfterDec;
                directShieldAfterF = (float)directShieldAfterDec;
                exactHealthDeltaF = (float)(-directHealthDropDec);
                exactShieldDeltaF = (float)(-directShieldDropDec);
                healthReducedDirectly = directHealthDropDec > 0m;
                shieldReducedDirectly = directShieldDropDec > 0m;
            }
            else
            {
                double childH = node.UseDecimal ? (double)node.ChildHealthDeltaDec : node.ChildHealthDeltaDbl;
                double childS = node.UseDecimal ? (double)node.ChildShieldDeltaDec : node.ChildShieldDeltaDbl;
                double directHealthDropDbl = ((double)directHealthBeforeF - actualHealthAfterF) - childH;
                double directShieldDropDbl = ((double)directShieldBeforeF - actualShieldAfterF) - childS;

                directHealthAfterF = (float)((double)directHealthBeforeF - directHealthDropDbl);
                directShieldAfterF = (float)((double)directShieldBeforeF - directShieldDropDbl);
                exactHealthDeltaF = (float)(-directHealthDropDbl);
                exactShieldDeltaF = (float)(-directShieldDropDbl);
                healthReducedDirectly = directHealthDropDbl > 0d;
                shieldReducedDirectly = directShieldDropDbl > 0d;
            }

            if (!isHeal &&
                actualShieldAfterF <= 0f &&
                !node.LastChildCausedShieldZero &&
                shieldReducedDirectly)
            {
                flags |= CombatDamageFlags.ShieldBroken;
            }

            if (!isHeal &&
                actualHealthAfterF <= 0f &&
                !node.LastChildCausedHealthZero &&
                healthReducedDirectly)
            {
                flags |= CombatDamageFlags.Lethal;
            }

            // Prefer explicit 3.1 AttackAttribution when supplied; when only legacy SourceActor is provided,
            // preserve unknown generation (0) and merge any caller-supplied attribution flags/fields cleanly.
            CombatActorId resolvedSourceActor = request.Attribution.SourceActor.IsValid
                ? request.Attribution.SourceActor.ActorId
                : request.SourceActor;
            AttackAttribution resolvedAttribution = request.Attribution;
            if (!resolvedAttribution.SourceActor.IsValid && resolvedSourceActor.IsValid)
            {
                var legacySource = CombatActorLifetime.FromLegacyUnknownGeneration(resolvedSourceActor);
                resolvedAttribution.SourceActor = legacySource;
                if (!resolvedAttribution.CreditActor.IsValid)
                    resolvedAttribution.CreditActor = legacySource;
                if (!resolvedAttribution.OriginalActor.IsValid)
                    resolvedAttribution.OriginalActor = legacySource;
            }

            // Keep Flags.NoReflect and Attribution.NoReflect strictly synchronized in both directions.
            bool noReflect = resolvedAttribution.NoReflect || (flags & CombatDamageFlags.NoReflect) != 0;
            if (noReflect)
            {
                flags |= CombatDamageFlags.NoReflect;
                resolvedAttribution.NoReflect = true;
            }

            CombatVector3 resolvedHitPoint = request.Geometry.HasHitPoint
                ? request.Geometry.HitPoint
                : request.HitPoint;
            CombatVector3 resolvedHitNormal = request.Geometry.HasHitNormal
                ? request.Geometry.HitNormal
                : request.HitNormal;

            var receipt = new CombatHitReceipt(
                sequenceGenerator.Next(),
                capturedEpoch,
                resolvedSourceActor,
                capturedTarget,
                requestedDamage,
                resolvedDamage,
                directHealthBeforeF,
                directHealthAfterF,
                directShieldBeforeF,
                directShieldAfterF,
                flags,
                resolvedHitPoint,
                resolvedHitNormal,
                request.FeedbackId,
                exactDirectHealthDelta: exactHealthDeltaF,
                exactDirectShieldDelta: exactShieldDeltaF,
                attribution: resolvedAttribution,
                geometry: request.Geometry,
                identity: request.Identity);

            return new DamagePipelineResult(true, blockedByDodge: false, blockedByImmunity: immuneBlocked, receipt);
        }

        private void EnqueueAndDispatchReceipt(CombatHitReceipt receipt)
        {
            pendingReceipts.Enqueue(receipt);
            if (isDispatchingReceipts) return;

            isDispatchingReceipts = true;
            List<Exception> exceptions = null;
            try
            {
                while (pendingReceipts.Count > 0)
                {
                    var next = pendingReceipts.Dequeue();
                    var list = GetHitResolvedSnapshot();
                    if (list == null) continue;
                    for (int i = 0; i < list.Length; i++)
                    {
                        try { ((Action<CombatHitReceipt>)list[i])(next); }
                        catch (Exception ex) { (exceptions ??= new List<Exception>()).Add(ex); }
                    }
                }
            }
            finally
            {
                isDispatchingReceipts = false;
            }

            if (exceptions != null)
            {
                if (exceptions.Count == 1)
                    ExceptionDispatchInfo.Capture(exceptions[0]).Throw();
                throw new AggregateException(exceptions);
            }
        }
    }
}
