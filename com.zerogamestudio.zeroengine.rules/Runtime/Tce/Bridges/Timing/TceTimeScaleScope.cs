#if ZE_TCE_HAS_CORE
using System;
using System.Collections.Generic;
using ZeroEngine.Timing;

namespace ZeroEngine.TCE.Timing
{
    /// <summary>
    /// Scoped, generation-safe owner of <see cref="ITimeScaleHandle"/> leases acquired from
    /// <see cref="ITimeControlService"/>. Rolls back partially acquired domains on failure,
    /// detaches state before releasing handles to prevent reentrancy bugs, and binds cleanly
    /// into <see cref="TceEffectScope"/>.
    /// </summary>
    public sealed class TceTimeScaleScope : IDisposable
    {
        private readonly List<ITimeScaleHandle> _handles = new();
        private readonly float _defaultRecoveryDuration;
        private int _releaseGeneration;
        private bool _disposed;

        public TceTimeScaleScope(float defaultRecoveryDuration = 0f)
        {
            if (!float.IsFinite(defaultRecoveryDuration) || defaultRecoveryDuration < 0f)
                throw new ArgumentOutOfRangeException(nameof(defaultRecoveryDuration), "Recovery duration must be finite and non-negative.");
            _defaultRecoveryDuration = defaultRecoveryDuration;
        }

        public int ActiveCount => _handles.Count;
        public bool IsDisposed => _disposed;

        /// <summary>
        /// Atomically freezes all specified domains. If any domain is invalid, returns an inactive handle,
        /// is synchronously disposed/released or invalidated during listener callbacks, or throws, all partial
        /// requests are rolled back with zero recovery duration and original exceptions are preserved.
        /// </summary>
        public bool TryFreezeDomains(
            ITimeControlService service,
            IReadOnlyList<TimeDomainId> domains,
            object token = null,
            string reason = null)
        {
            if (service == null) throw new ArgumentNullException(nameof(service));
            if (domains == null) throw new ArgumentNullException(nameof(domains));
            if (_disposed || domains.Count == 0) return false;

            for (int i = 0; i < domains.Count; i++)
            {
                if (!domains[i].IsValid) return false;
            }

            int startGeneration = _releaseGeneration;
            var acquired = new List<ITimeScaleHandle>(domains.Count);
            object leaseToken = token ?? new object();
            TimeDomainId currentDomain = default;
            try
            {
                for (int i = 0; i < domains.Count; i++)
                {
                    currentDomain = domains[i];
                    if (ContainsEarlier(domains, i, currentDomain)) continue;

                    var handle = service.Freeze(leaseToken, currentDomain, durationSeconds: 0f, recoveryDuration: 0f, reason: reason);
                    if (handle == null || !handle.IsActive)
                    {
                        RollbackFailedAcquisition(service, leaseToken, currentDomain, acquired, releaseCurrentDomain: false);
                        return false;
                    }
                    acquired.Add(handle);

                    if (_disposed || _releaseGeneration != startGeneration || !AllHandlesActive(acquired))
                    {
                        RollbackFailedAcquisition(service, leaseToken, default, acquired, releaseCurrentDomain: false);
                        return false;
                    }
                }
            }
            catch (Exception acquireError)
            {
                Exception rollbackError = null;
                try
                {
                    RollbackFailedAcquisition(service, leaseToken, currentDomain, acquired, releaseCurrentDomain: true);
                }
                catch (Exception ex)
                {
                    rollbackError = ex;
                }

                if (rollbackError != null)
                    throw new AggregateException("Time scale freeze acquisition and rollback failed.", acquireError, rollbackError);
                throw;
            }

            if (_disposed || _releaseGeneration != startGeneration || !AllHandlesActive(acquired))
            {
                RollbackFailedAcquisition(service, leaseToken, default, acquired, releaseCurrentDomain: false);
                return false;
            }

            _handles.AddRange(acquired);
            return true;
        }

        /// <summary>
        /// Atomically applies a time-scale modifier across all specified domains.
        /// </summary>
        public bool TryApplyScaleModifiers(
            ITimeControlService service,
            IReadOnlyList<TimeDomainId> domains,
            float scale,
            object token = null,
            string reason = null)
        {
            if (service == null) throw new ArgumentNullException(nameof(service));
            if (domains == null) throw new ArgumentNullException(nameof(domains));
            if (!float.IsFinite(scale) || scale < 0f)
                throw new ArgumentOutOfRangeException(nameof(scale), "Scale must be finite and non-negative.");
            if (_disposed || domains.Count == 0) return false;

            for (int i = 0; i < domains.Count; i++)
            {
                if (!domains[i].IsValid) return false;
            }

            int startGeneration = _releaseGeneration;
            var acquired = new List<ITimeScaleHandle>(domains.Count);
            object leaseToken = token ?? new object();
            TimeDomainId currentDomain = default;
            try
            {
                for (int i = 0; i < domains.Count; i++)
                {
                    currentDomain = domains[i];
                    if (ContainsEarlier(domains, i, currentDomain)) continue;

                    var handle = service.SetScaleModifier(leaseToken, currentDomain, scale, durationSeconds: 0f, recoveryDuration: 0f, reason: reason);
                    if (handle == null || !handle.IsActive)
                    {
                        RollbackFailedAcquisition(service, leaseToken, currentDomain, acquired, releaseCurrentDomain: false);
                        return false;
                    }
                    acquired.Add(handle);

                    if (_disposed || _releaseGeneration != startGeneration || !AllHandlesActive(acquired))
                    {
                        RollbackFailedAcquisition(service, leaseToken, default, acquired, releaseCurrentDomain: false);
                        return false;
                    }
                }
            }
            catch (Exception acquireError)
            {
                Exception rollbackError = null;
                try
                {
                    RollbackFailedAcquisition(service, leaseToken, currentDomain, acquired, releaseCurrentDomain: true);
                }
                catch (Exception ex)
                {
                    rollbackError = ex;
                }

                if (rollbackError != null)
                    throw new AggregateException("Time scale modifier acquisition and rollback failed.", acquireError, rollbackError);
                throw;
            }

            if (_disposed || _releaseGeneration != startGeneration || !AllHandlesActive(acquired))
            {
                RollbackFailedAcquisition(service, leaseToken, default, acquired, releaseCurrentDomain: false);
                return false;
            }

            _handles.AddRange(acquired);
            return true;
        }

        private static bool ContainsEarlier(IReadOnlyList<TimeDomainId> domains, int index, TimeDomainId candidate)
        {
            for (int i = 0; i < index; i++)
            {
                if (domains[i].Equals(candidate)) return true;
            }
            return false;
        }

        private static bool AllHandlesActive(List<ITimeScaleHandle> handles)
        {
            for (int i = 0; i < handles.Count; i++)
            {
                if (handles[i] == null || !handles[i].IsActive) return false;
            }
            return true;
        }

        private static void RollbackFailedAcquisition(
            ITimeControlService service,
            object leaseToken,
            TimeDomainId failedDomain,
            List<ITimeScaleHandle> acquired,
            bool releaseCurrentDomain)
        {
            List<Exception> errors = null;
            if (releaseCurrentDomain && failedDomain.IsValid)
            {
                try { service.Release(leaseToken, failedDomain, recoveryDuration: 0f); }
                catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
            }

            for (int i = acquired.Count - 1; i >= 0; i--)
            {
                try { acquired[i]?.Release(0f); }
                catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
            }
            acquired.Clear();

            if (errors != null && errors.Count == 1)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors != null && errors.Count > 1)
                throw new AggregateException("One or more time scale handles failed during rollback.", errors);
        }

        /// <summary>
        /// Detaches and idempotently releases all currently held handles using the given recovery duration.
        /// </summary>
        public void ReleaseAll(float recoveryDuration = 0f)
        {
            unchecked { _releaseGeneration++; }
            if (_handles.Count == 0) return;
            float clampedRecovery = float.IsFinite(recoveryDuration) && recoveryDuration > 0f ? recoveryDuration : 0f;
            var snapshot = new List<ITimeScaleHandle>(_handles);
            _handles.Clear();
            ReleaseHandles(snapshot, clampedRecovery);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseAll(_defaultRecoveryDuration);
        }

        /// <summary>
        /// Helper for binding a multi-domain freeze directly into a <see cref="TceEffectScope"/>.
        /// </summary>
        public static bool TryBindFreezeToEffectScope(
            TceEffectScope effectScope,
            TceObjectRef receiver,
            ITimeControlService service,
            IReadOnlyList<TimeDomainId> domains,
            float recoveryDuration = 0f,
            string reason = null)
        {
            if (effectScope == null) throw new ArgumentNullException(nameof(effectScope));
            if (service == null) throw new ArgumentNullException(nameof(service));
            if (domains == null) throw new ArgumentNullException(nameof(domains));

            return effectScope.Replace(receiver, () =>
            {
                var scope = new TceTimeScaleScope(recoveryDuration);
                try
                {
                    if (!scope.TryFreezeDomains(service, domains, token: scope, reason: reason))
                    {
                        scope.Dispose();
                        return null;
                    }
                    return scope;
                }
                catch
                {
                    scope.ReleaseAll(0f);
                    scope.Dispose();
                    throw;
                }
            });
        }

        private static void ReleaseHandles(List<ITimeScaleHandle> handles, float recoveryDuration)
        {
            List<Exception> errors = null;
            for (int i = handles.Count - 1; i >= 0; i--)
            {
                try
                {
                    handles[i]?.Release(recoveryDuration);
                }
                catch (Exception ex)
                {
                    (errors ??= new List<Exception>()).Add(ex);
                }
            }

            if (errors != null && errors.Count == 1)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors != null && errors.Count > 1)
                throw new AggregateException("One or more time scale handles failed during release.", errors);
        }
    }
}
#endif
