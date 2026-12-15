using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ZeroEngine.InputSystem
{
    public enum InputBindingConflictPolicy
    {
        Swap,
        Reject,
        Allow
    }

    public enum InputRebindStatus
    {
        Applied,
        Cancelled,
        TimedOut,
        ConflictRejected,
        InvalidAction,
        InvalidBinding,
        IncompatibleControl,
        PersistenceFailed,
        Busy,
        ConfirmationRequired,
        StaleProposal
    }

    public readonly struct InputRebindResult
    {
        public InputRebindResult(InputRebindStatus status, Guid actionId, Guid bindingId, Guid conflictingBindingId = default)
        {
            Status = status;
            ActionId = actionId;
            BindingId = bindingId;
            ConflictingBindingId = conflictingBindingId;
        }

        public InputRebindStatus Status { get; }
        public Guid ActionId { get; }
        public Guid BindingId { get; }
        public Guid ConflictingBindingId { get; }
        public bool Success => Status == InputRebindStatus.Applied;
    }

    public sealed partial class InputBindingService
    {
        private readonly InputActionAsset _asset;

        private readonly Predicate<InputDevice> deviceFilter;

        public InputBindingService(InputActionAsset asset) : this(asset, null) { }

        internal InputBindingService(InputActionAsset asset, Predicate<InputDevice> deviceFilter)
        {
            _asset = asset ?? throw new ArgumentNullException(nameof(asset));
            this.deviceFilter = deviceFilter;
        }

        public string SaveOverrides() => _asset.SaveBindingOverridesAsJson();

        public string GetBindingDisplayString(Guid actionId, Guid bindingId)
        {
            return TryFindAction(actionId, out var action)
                   && FindBindingIndex(action, bindingId) is var index
                   && index >= 0
                ? action.GetBindingDisplayString(index)
                : string.Empty;
        }

        public string GetBindingDisplayString(
            Guid actionId,
            IReadOnlyList<Guid> bindingIds,
            string separator = " + ")
        {
            if (bindingIds == null || bindingIds.Count == 0)
            {
                return string.Empty;
            }

            var parts = new List<string>(bindingIds.Count);
            foreach (Guid bindingId in bindingIds)
            {
                string part = GetBindingDisplayString(actionId, bindingId);
                if (!string.IsNullOrWhiteSpace(part))
                {
                    parts.Add(part);
                }
            }

            return string.Join(separator ?? " + ", parts);
        }

        public string GetEffectivePath(Guid actionId, Guid bindingId)
        {
            return TryFindAction(actionId, out var action)
                   && FindBindingIndex(action, bindingId) is var index
                   && index >= 0
                ? action.bindings[index].effectivePath
                : string.Empty;
        }

        [Serializable]
        private sealed class SavedBindings
        {
            public SavedBinding[] bindings = null;
        }

        [Serializable]
        private sealed class SavedBinding
        {
            public string id = null;
        }

        /// <summary>Migration path: reject malformed, duplicate or missing binding IDs before touching live overrides.</summary>
        public bool TryLoadOverridesStrict(string json, out string invalidBinding)
        {
            invalidBinding = null;
            if (string.IsNullOrWhiteSpace(json)) return TryLoadOverrides(json);
            SavedBindings saved;
            try { saved = UnityEngine.JsonUtility.FromJson<SavedBindings>(json); }
            catch (ArgumentException) { return false; }
            if (saved?.bindings == null) return false;
            var valid = new HashSet<Guid>();
            foreach (var map in _asset.actionMaps)
                foreach (var binding in map.bindings) valid.Add(binding.id);
            foreach (var entry in saved.bindings)
            {
                if (!Guid.TryParse(entry?.id, out var id) || id == Guid.Empty || !valid.Remove(id))
                {
                    invalidBinding = entry?.id;
                    return false;
                }
            }
            return TryLoadOverrides(json);
        }

        public bool TryLoadOverrides(string json)
        {
            if (committing || IsCapturing || disposed) return false;
            pendingSwap = null;
            string before = SaveOverrides();
            try
            {
                if (string.IsNullOrWhiteSpace(json)) _asset.RemoveAllBindingOverrides();
                else _asset.LoadBindingOverridesFromJson(json, true);
            }
            catch
            {
                _asset.RemoveAllBindingOverrides();
                if (!string.IsNullOrEmpty(before)) _asset.LoadBindingOverridesFromJson(before, true);
                return false;
            }
            if (before != SaveOverrides()) NotifyBindingsChanged();
            return true;
        }

        public InputRebindResult TryApplyOverride(Guid actionId, Guid bindingId, string controlPath,
            InputBindingConflictPolicy conflictPolicy = InputBindingConflictPolicy.Swap) =>
            TryRebind(actionId, bindingId, controlPath, new InputRebindOptions { ConflictPolicy = conflictPolicy });

        public InputActionRebindingExtensions.RebindingOperation BeginInteractiveRebind(
            Guid actionId, Guid bindingId, Action<InputRebindResult> completed,
            string expectedControlPath = null, float timeoutSeconds = 10f,
            InputBindingConflictPolicy conflictPolicy = InputBindingConflictPolicy.Swap,
            IReadOnlyList<string> excludedControlPaths = null) =>
            BeginCapture(actionId, bindingId, new InputRebindOptions
            {
                ExpectedControlPath = expectedControlPath, TimeoutSeconds = timeoutSeconds,
                ConflictPolicy = conflictPolicy, ExcludedPaths = excludedControlPaths
            }, completed);

        public bool ResetBinding(Guid actionId, Guid bindingId) =>
            TryResetBindings(actionId, new[] { bindingId });

        public bool ResetBindings(Guid actionId, IReadOnlyList<Guid> bindingIds) =>
            TryResetBindings(actionId, bindingIds);

        public void ResetAll() => TryLoadOverrides(string.Empty);

        private bool TryFindAction(Guid actionId, out InputAction action)
        {
            foreach (var map in _asset.actionMaps)
            {
                foreach (var candidate in map.actions)
                {
                    if (candidate.id == actionId)
                    {
                        action = candidate;
                        return true;
                    }
                }
            }

            action = null;
            return false;
        }

        private static int FindBindingIndex(InputAction action, Guid bindingId)
        {
            for (var i = 0; i < action.bindings.Count; i++)
            {
                if (action.bindings[i].id == bindingId)
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool GroupsOverlap(string first, string second)
        {
            if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second))
            {
                return true;
            }

            var groups = new HashSet<string>(first.Split(';'), StringComparer.OrdinalIgnoreCase);
            foreach (var group in second.Split(';'))
            {
                if (groups.Contains(group))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool CanSwap(InputBinding target, InputBinding conflict)
        {
            return !target.isComposite && !conflict.isComposite &&
                   target.isPartOfComposite == conflict.isPartOfComposite;
        }

        private static bool IsBindablePath(string path)
        {
            return !string.IsNullOrWhiteSpace(path) &&
                   path.IndexOf("/delta", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/position", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("<Touchscreen>", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/touch", StringComparison.OrdinalIgnoreCase) < 0;
        }
    }
}
