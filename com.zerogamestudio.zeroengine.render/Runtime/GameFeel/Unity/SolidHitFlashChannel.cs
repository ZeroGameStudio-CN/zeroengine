using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.GameFeel.Unity
{
    public enum SolidHitFlashPriority
    {
        Low = 0,
        Normal = 1,
        High = 2,
        Critical = 3,
    }

    /// <summary>
    /// Reusable, game-agnostic solid-silhouette hit-flash channel backed by MaterialPropertyBlock.
    /// Drives dedicated flash color/amount properties without clobbering unrelated MPB entries or
    /// exterior warning outlines, with peak-hold + cubic decay, priority replacement, multi-renderer
    /// synchronization, bounded hit-stop hold, pause freezing, overlap moderation, and built-in
    /// per-target anti-strobe fatigue via <see cref="FeedbackFlashFatigue{TKey}"/>.
    /// </summary>
    public sealed class SolidHitFlashChannel
    {
        private sealed class Entry
        {
            public Renderer Primary;
            public readonly List<Renderer> SolidTargets = new(4);
            public readonly RendererFlashPulse FallbackPulse;
            public int FallbackPulseId;
            public bool HasFallback;
            public Color FlashColor;
            public float PeakAmount;
            public float Elapsed;
            public float HoldSeconds;
            public float Duration;
            public float HitStopHoldUsed;
            public float LastWeight;
            public SolidHitFlashPriority Priority;
            public bool UseUnscaledTime;

            public Entry(int? fallbackGlowPropertyId)
            {
                if (fallbackGlowPropertyId.HasValue)
                    FallbackPulse = new RendererFlashPulse(fallbackGlowPropertyId.Value);
            }
        }

        private readonly int flashColorPropertyId;
        private readonly int flashAmountPropertyId;
        private readonly int? fallbackGlowPropertyId;
        private readonly float maxHitStopHoldSeconds;
        private readonly float overlapFlashGain;

        private readonly Dictionary<Renderer, Entry> activeByPrimary = new();
        private readonly Dictionary<Renderer, Entry> solidOwnerByRenderer = new();
        private readonly List<Entry> activeList = new();
        private readonly Stack<Entry> pool = new();
        private readonly FeedbackFlashFatigue<Renderer> fatigue;
        private MaterialPropertyBlock sharedBlock;
        private double fatigueClockSeconds;

        public Func<Renderer, bool> IsOverlapActive { get; set; }
        public int ActiveCount => activeList.Count;
        public float MaxHitStopHoldSeconds => maxHitStopHoldSeconds;
        public float OverlapFlashGain => overlapFlashGain;

        public SolidHitFlashChannel(
            int flashColorPropertyId,
            int flashAmountPropertyId,
            int? fallbackGlowPropertyId = null,
            float maxHitStopHoldSeconds = 0.055f,
            float overlapFlashGain = 0.60f,
            FeedbackFlashFatiguePolicy? fatiguePolicy = null)
        {
            this.flashColorPropertyId = flashColorPropertyId;
            this.flashAmountPropertyId = flashAmountPropertyId;
            this.fallbackGlowPropertyId = fallbackGlowPropertyId;
            this.maxHitStopHoldSeconds = float.IsFinite(maxHitStopHoldSeconds) ? Mathf.Max(0f, maxHitStopHoldSeconds) : 0.055f;
            this.overlapFlashGain = float.IsFinite(overlapFlashGain) ? Mathf.Clamp01(overlapFlashGain) : 0.60f;
            fatigue = new FeedbackFlashFatigue<Renderer>(fatiguePolicy, isAlive: static r => r != null);
        }

        public bool IsPlaying(Renderer primaryRenderer)
        {
            if (!primaryRenderer) return false;
            return activeByPrimary.TryGetValue(primaryRenderer, out var entry) && entry.Elapsed < entry.Duration;
        }

        public void Stop(Renderer primaryRenderer)
        {
            if (ReferenceEquals(primaryRenderer, null)) return;
            fatigue.Clear(primaryRenderer);
            if (!activeByPrimary.TryGetValue(primaryRenderer, out var entry)) return;
            RemoveEntry(entry);
        }

        public bool Start(
            Renderer primaryRenderer,
            Color flashColor,
            float peakAmount,
            float duration,
            float holdSeconds = 0.03f,
            SolidHitFlashPriority priority = SolidHitFlashPriority.Normal,
            IReadOnlyList<Renderer> syncedRenderers = null,
            bool useUnscaledTime = true)
        {
            if (!primaryRenderer) return false;
            float clampedPeak = float.IsNaN(peakAmount) || float.IsInfinity(peakAmount) ? 0f : Mathf.Clamp01(peakAmount);
            if (!(duration > 0f) || float.IsNaN(duration) || float.IsInfinity(duration) || clampedPeak <= 0f)
            {
                Stop(primaryRenderer);
                return false;
            }

            if (activeByPrimary.TryGetValue(primaryRenderer, out var existing))
            {
                bool allowReplace = priority > existing.Priority
                    || (priority == existing.Priority && (existing.Elapsed >= existing.HoldSeconds || existing.LastWeight <= 0.45f))
                    || (priority < existing.Priority && existing.LastWeight <= 0.25f);
                if (!allowReplace)
                    return false;

                ClearEntryVisuals(existing);
            }
            else
            {
                existing = pool.Count > 0 ? pool.Pop() : new Entry(fallbackGlowPropertyId);
                existing.Primary = primaryRenderer;
                activeByPrimary[primaryRenderer] = existing;
                activeList.Add(existing);
            }

            float repeatGain = fatigue.Evaluate(primaryRenderer, (int)priority, fatigueClockSeconds, out var fatigueTicket);
            float effectivePeak = clampedPeak * repeatGain;

            existing.FlashColor = flashColor;
            existing.PeakAmount = effectivePeak;
            existing.Elapsed = 0f;
            existing.Duration = duration;
            existing.HoldSeconds = float.IsNaN(holdSeconds) || float.IsInfinity(holdSeconds)
                ? 0f
                : Mathf.Clamp(holdSeconds, 0f, duration);
            existing.HitStopHoldUsed = 0f;
            existing.LastWeight = 1f;
            existing.Priority = priority;
            existing.UseUnscaledTime = useUnscaledTime;
            existing.HasFallback = false;

            RegisterTarget(existing, primaryRenderer);
            if (syncedRenderers != null)
            {
                for (int i = 0; i < syncedRenderers.Count; i++)
                {
                    var extra = syncedRenderers[i];
                    if (extra && extra != primaryRenderer)
                        RegisterTarget(existing, extra);
                }
            }

            if (existing.SolidTargets.Count == 0 && !existing.HasFallback)
            {
                RemoveEntry(existing);
                return false;
            }

            fatigue.Commit(primaryRenderer, in fatigueTicket);
            ApplySolidTargets(existing, effectivePeak);
            return true;
        }

        public void Advance(
            float unscaledDeltaTime,
            float scaledDeltaTime = -1f,
            bool isPaused = false,
            bool isHitStopActive = false)
        {
            if (isPaused) return;

            float stepUnscaled = unscaledDeltaTime > 0f && !float.IsNaN(unscaledDeltaTime) && !float.IsInfinity(unscaledDeltaTime)
                ? unscaledDeltaTime
                : 0f;
            if (stepUnscaled > 0f)
                fatigueClockSeconds += stepUnscaled;

            if (activeList.Count == 0) return;

            float stepScaled = scaledDeltaTime >= 0f && !float.IsNaN(scaledDeltaTime) && !float.IsInfinity(scaledDeltaTime)
                ? scaledDeltaTime
                : stepUnscaled;

            for (int i = activeList.Count - 1; i >= 0; i--)
            {
                var entry = activeList[i];
                if (!entry.Primary)
                {
                    RemoveEntryAt(i);
                    continue;
                }

                float step = entry.UseUnscaledTime ? stepUnscaled : stepScaled;
                if (isHitStopActive && entry.Elapsed <= entry.HoldSeconds && entry.HitStopHoldUsed < maxHitStopHoldSeconds)
                {
                    float remainingCap = maxHitStopHoldSeconds - entry.HitStopHoldUsed;
                    float holdConsume = Mathf.Min(step, remainingCap);
                    entry.HitStopHoldUsed += holdConsume;
                    step -= holdConsume;
                }

                entry.Elapsed += step;
                if (entry.Elapsed >= entry.Duration)
                {
                    RemoveEntryAt(i);
                    continue;
                }

                float weight = ImpactEnvelopes.SolidFlashWeight(entry.Elapsed, entry.HoldSeconds, entry.Duration);
                entry.LastWeight = weight;
                ApplySolidTargets(entry, entry.PeakAmount * weight);

                if (entry.HasFallback && entry.FallbackPulse != null)
                {
                    float decayProgress = entry.Elapsed <= entry.HoldSeconds
                        ? 0f
                        : Mathf.Clamp01((entry.Elapsed - entry.HoldSeconds) / Mathf.Max(1e-5f, entry.Duration - entry.HoldSeconds));
                    entry.FallbackPulse.Sample(entry.FallbackPulseId, decayProgress);
                }
            }
        }

        public void Clear()
        {
            for (int i = activeList.Count - 1; i >= 0; i--)
            {
                var entry = activeList[i];
                ClearEntryVisuals(entry);
                entry.Primary = null;
                pool.Push(entry);
            }
            activeList.Clear();
            activeByPrimary.Clear();
            solidOwnerByRenderer.Clear();
            fatigue.Reset();
            fatigueClockSeconds = 0d;
        }

        private void RegisterTarget(Entry entry, Renderer renderer)
        {
            if (!renderer) return;
            var mat = renderer.sharedMaterial;
            // Production materials must declare both dedicated flash properties; null material stays
            // supported for headless synthetic renderer unit tests.
            bool useSolid = !mat
                || (mat.HasProperty(flashAmountPropertyId) && mat.HasProperty(flashColorPropertyId));
            if (useSolid)
            {
                if (!entry.SolidTargets.Contains(renderer))
                    entry.SolidTargets.Add(renderer);
                solidOwnerByRenderer[renderer] = entry;
                return;
            }

            if (!fallbackGlowPropertyId.HasValue || entry.FallbackPulse == null)
                return;
            if (!mat.HasProperty(fallbackGlowPropertyId.Value) || CheckOverlapActive(renderer))
                return;

            if (!entry.HasFallback)
            {
                Color fallbackPeak = Color.LerpUnclamped(Color.white, entry.FlashColor, entry.PeakAmount);
                entry.FallbackPulseId = entry.FallbackPulse.Begin(fallbackPeak);
                entry.HasFallback = true;
            }
            entry.FallbackPulse.Include(renderer);
        }

        private bool CheckOverlapActive(Renderer renderer) =>
            renderer && IsOverlapActive != null && IsOverlapActive(renderer);

        private void ApplySolidTargets(Entry entry, float amount)
        {
            if (entry.SolidTargets.Count == 0) return;
            sharedBlock ??= new MaterialPropertyBlock();
            bool primaryOverlap = CheckOverlapActive(entry.Primary);
            for (int i = 0; i < entry.SolidTargets.Count; i++)
            {
                var r = entry.SolidTargets[i];
                if (!r) continue;
                if (!solidOwnerByRenderer.TryGetValue(r, out var owner) || !ReferenceEquals(owner, entry))
                    continue;
                Color appliedColor = primaryOverlap || (r != entry.Primary && CheckOverlapActive(r))
                    ? new Color(
                        entry.FlashColor.r * overlapFlashGain,
                        entry.FlashColor.g * overlapFlashGain,
                        entry.FlashColor.b * overlapFlashGain,
                        entry.FlashColor.a)
                    : entry.FlashColor;
                r.GetPropertyBlock(sharedBlock);
                sharedBlock.SetColor(flashColorPropertyId, appliedColor);
                sharedBlock.SetFloat(flashAmountPropertyId, amount);
                r.SetPropertyBlock(sharedBlock);
            }
        }

        private void ClearEntryVisuals(Entry entry)
        {
            if (entry.SolidTargets.Count > 0)
            {
                sharedBlock ??= new MaterialPropertyBlock();
                for (int i = 0; i < entry.SolidTargets.Count; i++)
                {
                    var r = entry.SolidTargets[i];
                    if (ReferenceEquals(r, null)) continue;
                    bool ownsRenderer = solidOwnerByRenderer.TryGetValue(r, out var owner) && ReferenceEquals(owner, entry);
                    if (ownsRenderer)
                        solidOwnerByRenderer.Remove(r);
                    if (!ownsRenderer || !r) continue;
                    r.GetPropertyBlock(sharedBlock);
                    sharedBlock.SetFloat(flashAmountPropertyId, 0f);
                    r.SetPropertyBlock(sharedBlock);
                }
                entry.SolidTargets.Clear();
            }

            if (entry.HasFallback && entry.FallbackPulse != null)
            {
                entry.FallbackPulse.Clear(entry.FallbackPulseId);
                entry.HasFallback = false;
            }
        }

        private void RemoveEntry(Entry entry)
        {
            int index = activeList.IndexOf(entry);
            if (index >= 0) RemoveEntryAt(index);
            else
            {
                ClearEntryVisuals(entry);
                if (!ReferenceEquals(entry.Primary, null))
                    activeByPrimary.Remove(entry.Primary);
                entry.Primary = null;
                pool.Push(entry);
            }
        }

        private void RemoveEntryAt(int index)
        {
            var entry = activeList[index];
            int last = activeList.Count - 1;
            activeList[index] = activeList[last];
            activeList.RemoveAt(last);

            if (!ReferenceEquals(entry.Primary, null))
                activeByPrimary.Remove(entry.Primary);
            ClearEntryVisuals(entry);
            entry.Primary = null;
            pool.Push(entry);
        }
    }
}
