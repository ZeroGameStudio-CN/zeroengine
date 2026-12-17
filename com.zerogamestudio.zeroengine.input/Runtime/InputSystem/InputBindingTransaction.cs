using System;
using System.Collections.Generic;
using UnityEngine.InputSystem;

namespace ZeroEngine.InputSystem
{
    /// <summary>Policy for one player's runtime action asset. The save callback must persist the batch atomically.</summary>
    public sealed class InputRebindOptions
    {
        public InputBindingConflictPolicy ConflictPolicy { get; set; } = InputBindingConflictPolicy.Swap;
        public Func<InputAction, InputBinding, bool> CanEdit { get; set; }
        /// <summary>Optional collision filter, applied to both legs of a swap. Exclude only contextual bindings.</summary>
        public Func<InputAction, InputBinding, bool> IsConflictCandidate { get; set; }
        /// <summary>Allow a button action and a button-valued 2DVector part to exchange controls.</summary>
        public bool AllowDirectionalButtonSwap { get; set; }
        /// <summary>Wait for a single eligible button rather than choosing between simultaneous presses.</summary>
        public bool RequireSingleButton { get; set; }
        public Func<IReadOnlyList<InputAction>, bool> TrySave { get; set; }
        public Predicate<InputDevice> AcceptDevice { get; set; }
        public IReadOnlyList<string> CancelPaths { get; set; } = new[] { "<Keyboard>/escape", "<Gamepad>/start" };
        public IReadOnlyList<string> ExcludedPaths { get; set; }
        public string ExpectedControlPath { get; set; }
        public bool DirectionButtonsOnly { get; set; }
        public bool RequireSwapConfirmation { get; set; }
        public float TimeoutSeconds { get; set; } = 10f;
    }

    public sealed partial class InputBindingService
    {
        private bool committing;
        public InputActionAsset Actions => _asset;
        /// <summary>Raised once after a successful batch. Refresh hints from this asset, never a saved template.</summary>
        public event Action Changed;

        private sealed class Swap
        {
            public readonly Guid Id = Guid.NewGuid();
            public InputRebindResult Result;
            public string Path, Original;
            public InputControl Control;
            public InputRebindOptions Options;
        }

        private Swap pendingSwap;
        public bool HasPendingSwap => pendingSwap != null;
        public Guid PendingSwapId => pendingSwap?.Id ?? Guid.Empty;

        public void CancelSwap() => pendingSwap = null;

        public InputRebindResult ConfirmSwap()
        {
            var swap = pendingSwap;
            pendingSwap = null;
            if (swap == null) return new InputRebindResult(InputRebindStatus.StaleProposal, default, default);
            return Apply(swap.Result.ActionId, swap.Result.BindingId, swap.Path, swap.Options, swap.Control, swap);
        }

        private bool refreshAfterCapture;
        private void NotifyBindingsChanged()
        {
            if (IsCapturing) refreshAfterCapture = true;
            else Changed?.Invoke();
        }

        public InputRebindResult TryRebind(Guid actionId, Guid bindingId, string path,
            InputRebindOptions options, InputControl control = null)
        {
            if (IsCapturing || HasPendingSwap || disposed || committing)
                return new InputRebindResult(InputRebindStatus.Busy, actionId, bindingId);
            return Apply(actionId, bindingId, path, options, control, null);
        }

        private InputRebindResult Apply(Guid actionId, Guid bindingId, string path,
            InputRebindOptions options, InputControl control, Swap confirmed)
        {
            InputRebindResult Result(InputRebindStatus status, Guid other = default) =>
                new(status, actionId, bindingId, other);

            if (!TryFindAction(actionId, out var action)) return Result(InputRebindStatus.InvalidAction);
            int index = FindBindingIndex(action, bindingId);
            if (index < 0) return Result(InputRebindStatus.InvalidBinding);
            var target = action.bindings[index];
            if (target.isComposite || options?.CanEdit?.Invoke(action, target) == false)
                return Result(InputRebindStatus.InvalidBinding);

            path = path?.Trim();
            if (!IsBindablePath(path) || !AllowedPath(path, control, options) || (control != null &&
                (deviceFilter?.Invoke(control.device) == false ||
                 options?.AcceptDevice?.Invoke(control.device) == false || !InputControlPath.Matches(path, control))))
                return Result(InputRebindStatus.IncompatibleControl);
            if (confirmed != null && (target.effectivePath != confirmed.Original ||
                (control != null && !control.device.added))) return Result(InputRebindStatus.StaleProposal);
            if (Matches(target.effectivePath, path, control)) return Result(InputRebindStatus.Applied);

            var policy = options?.ConflictPolicy ?? InputBindingConflictPolicy.Swap;
            InputAction otherAction = null;
            int otherIndex = -1;
            if (policy != InputBindingConflictPolicy.Allow)
            {
                foreach (var candidate in action.actionMap.actions)
                {
                    for (int j = 0; j < candidate.bindings.Count; ++j)
                    {
                        var binding = candidate.bindings[j];
                        if (binding.id == bindingId || binding.isComposite ||
                            !GroupsOverlap(binding.groups, target.groups) || !Matches(binding.effectivePath, path, control) ||
                            options?.IsConflictCandidate?.Invoke(candidate, binding) == false)
                            continue;
                        if (policy != InputBindingConflictPolicy.Swap || otherAction != null ||
                            !CanExchange(action, index, candidate, j, options) || string.IsNullOrEmpty(target.effectivePath) ||
                            options?.CanEdit?.Invoke(candidate, binding) == false)
                            return Result(InputRebindStatus.ConflictRejected, binding.id);
                        otherAction = candidate;
                        otherIndex = j;
                    }
                }
            }

            if (confirmed != null && (otherAction == null ||
                otherAction.bindings[otherIndex].id != confirmed.Result.ConflictingBindingId))
                return Result(InputRebindStatus.StaleProposal);
            var edits = new List<Edit>(2) { new(action, index, path) };
            Guid conflictId = default;
            if (otherAction != null)
            {
                var other = otherAction.bindings[otherIndex];
                conflictId = other.id;
                // The return leg must not create a second collision in an overlapping binding group.
                foreach (var candidate in action.actionMap.actions)
                {
                    foreach (var binding in candidate.bindings)
                        if (!binding.isComposite && binding.id != bindingId && binding.id != conflictId &&
                            GroupsOverlap(binding.groups, other.groups) &&
                            Matches(binding.effectivePath, target.effectivePath, null) &&
                            options?.IsConflictCandidate?.Invoke(candidate, binding) != false)
                            return Result(InputRebindStatus.ConflictRejected, binding.id);
                }
                if (confirmed == null && options?.RequireSwapConfirmation == true)
                {
                    pendingSwap = new Swap
                    {
                        Original = target.effectivePath, Path = path, Options = options, Control = control,
                        Result = Result(InputRebindStatus.ConfirmationRequired, conflictId)
                    };
                    return pendingSwap.Result;
                }
                edits.Add(new Edit(otherAction, otherIndex, target.effectivePath));
            }
            return Result(Commit(edits, options?.TrySave) ? InputRebindStatus.Applied :
                InputRebindStatus.PersistenceFailed, conflictId);
        }

        private static bool CanExchange(InputAction action, int index, InputAction other, int otherIndex,
            InputRebindOptions options)
        {
            var first = action.bindings[index];
            var second = other.bindings[otherIndex];
            if (first.isComposite || second.isComposite) return false;
            if (first.isPartOfComposite && second.isPartOfComposite)
            {
                string typeA = CompositeBaseName(action, index);
                string typeB = CompositeBaseName(other, otherIndex);
                if (string.IsNullOrEmpty(typeA) || string.IsNullOrEmpty(typeB)) return false;
                if (string.Equals(typeA, typeB, StringComparison.OrdinalIgnoreCase)) return true;
                return IsButtonCompositePart(typeA) && IsButtonCompositePart(typeB);
            }
            if (!first.isPartOfComposite && !second.isPartOfComposite)
            {
                if (action.type != other.type) return false;
                string expectedA = action.expectedControlType ?? string.Empty;
                string expectedB = other.expectedControlType ?? string.Empty;
                return expectedA.Length == 0 || expectedB.Length == 0 ||
                       string.Equals(expectedA, expectedB, StringComparison.OrdinalIgnoreCase);
            }
            if (options?.AllowDirectionalButtonSwap != true) return false;
            var partAction = first.isPartOfComposite ? action : other;
            var button = first.isPartOfComposite ? other : action;
            if (button.type != InputActionType.Button) return false;
            int header = first.isPartOfComposite ? index : otherIndex;
            return string.Equals(CompositeBaseName(partAction, header), "2DVector", StringComparison.OrdinalIgnoreCase);
        }

        private static string CompositeBaseName(InputAction action, int partIndex)
        {
            int header = partIndex;
            while (header >= 0 && action.bindings[header].isPartOfComposite) --header;
            if (header < 0 || !action.bindings[header].isComposite) return null;
            var path = action.bindings[header].effectivePath;
            if (string.IsNullOrEmpty(path)) return null;
            int paren = path.IndexOf('(');
            return paren > 0 ? path.Substring(0, paren).Trim() : path.Trim();
        }

        private static bool IsButtonCompositePart(string compositeName) =>
            string.Equals(compositeName, "2DVector", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(compositeName, "1DAxis", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(compositeName, "OneModifier", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(compositeName, "TwoModifiers", StringComparison.OrdinalIgnoreCase);

        private static bool AllowedPath(string path, InputControl control, InputRebindOptions options)
        {
            if (options == null) return true;
            bool MatchesFilter(string filter)
            {
                if (string.IsNullOrWhiteSpace(filter)) return false;
                if (control != null) return InputControlPath.MatchesPrefix(filter, control);
                return string.Equals(filter, path, StringComparison.OrdinalIgnoreCase) ||
                       path.StartsWith(filter.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);
            }
            if (!string.IsNullOrWhiteSpace(options.ExpectedControlPath) && !MatchesFilter(options.ExpectedControlPath))
                return false;
            if (options.ExcludedPaths != null)
                foreach (string excluded in options.ExcludedPaths)
                    if (MatchesFilter(excluded)) return false;
            return true;
        }

        private static bool Matches(string bindingPath, string path, InputControl control) =>
            !string.IsNullOrEmpty(bindingPath) &&
            (string.Equals(bindingPath, path, StringComparison.OrdinalIgnoreCase) ||
             (control != null && InputControlPath.Matches(bindingPath, control)));

        public bool TryResetGroup(InputActionMap map, string group = null,
            Func<IReadOnlyList<InputAction>, bool> trySave = null, InputAction additional = null,
            Func<InputAction, InputBinding, bool> canEdit = null)
        {
            if (IsCapturing || HasPendingSwap || map == null || map.asset != _asset || additional != null && additional.actionMap?.asset != _asset)
                return false;
            var edits = new List<Edit>();
            void Collect(InputAction action)
            {
                for (int i = 0; i < action.bindings.Count; ++i)
                {
                    var binding = action.bindings[i];
                    if (!string.IsNullOrEmpty(group) && !InputBinding.MaskByGroup(group).Matches(binding)) continue;
                    if (binding.hasOverrides && canEdit?.Invoke(action, binding) != false) edits.Add(new Edit(action, i, null));
                }
            }
            foreach (var action in map.actions) Collect(action);
            if (additional != null && additional.actionMap != map) Collect(additional);
            return Commit(edits, trySave);
        }

        public bool TryResetBindings(Guid actionId, IReadOnlyList<Guid> ids,
            Func<IReadOnlyList<InputAction>, bool> trySave = null,
            Func<InputAction, InputBinding, bool> canEdit = null)
        {
            if (IsCapturing || HasPendingSwap || ids == null || ids.Count == 0 || !TryFindAction(actionId, out var action)) return false;
            var edits = new List<Edit>(ids.Count);
            var resetIds = new HashSet<Guid>();
            var pendingChecks = new Queue<(InputAction Action, int Index)>();
            foreach (var id in ids)
            {
                if (!resetIds.Add(id)) continue;
                int index = FindBindingIndex(action, id);
                if (index < 0 || canEdit?.Invoke(action, action.bindings[index]) == false) return false;
                if (action.bindings[index].hasOverrides)
                {
                    edits.Add(new Edit(action, index, null));
                    pendingChecks.Enqueue((action, index));
                }
            }

            if (edits.Count == 0) return true;

            // If resetting a previously swapped binding restores a default path currently held by an
            // overridden sibling in the same map, reset that sibling atomically rather than persisting duplicates.
            var map = action.actionMap;
            while (map != null && pendingChecks.Count > 0)
            {
                var (owner, idx) = pendingChecks.Dequeue();
                var target = owner.bindings[idx];
                string restoredPath = target.path;
                if (string.IsNullOrEmpty(restoredPath)) continue;

                foreach (var candidate in map.actions)
                {
                    for (int j = 0; j < candidate.bindings.Count; ++j)
                    {
                        var other = candidate.bindings[j];
                        if (other.isComposite || resetIds.Contains(other.id) ||
                            !GroupsOverlap(other.groups, target.groups))
                            continue;
                        if (!Matches(other.effectivePath, restoredPath, null))
                            continue;
                        if (!other.hasOverrides)
                            continue;
                        if (canEdit?.Invoke(candidate, other) == false)
                            return false;
                        resetIds.Add(other.id);
                        edits.Add(new Edit(candidate, j, null));
                        pendingChecks.Enqueue((candidate, j));
                    }
                }
            }

            return Commit(edits, trySave);
        }

        private readonly struct Edit
        {
            public readonly InputAction Action;
            private readonly int index;
            private readonly InputBinding original;
            private readonly string path;

            public Edit(InputAction action, int index, string path)
            {
                Action = action;
                this.index = index;
                original = action.bindings[index];
                this.path = path;
            }

            public void Apply()
            {
                if (path == null) Action.RemoveBindingOverride(index);
                else
                {
                    var updated = original;
                    updated.overridePath = path;
                    Action.ApplyBindingOverride(index, updated);
                }
            }

            public void Undo() => Action.ApplyBindingOverride(index, original);
        }

        private bool Commit(List<Edit> edits, Func<IReadOnlyList<InputAction>, bool> trySave)
        {
            if (committing || disposed) return false;
            if (edits.Count == 0) return true;
            var changed = new List<InputAction>();
            int applied = 0;
            bool success = false;
            committing = true;
            try
            {
                foreach (var edit in edits)
                {
                    ++applied;
                    edit.Apply();
                    if (!changed.Contains(edit.Action)) changed.Add(edit.Action);
                }
                success = trySave?.Invoke(changed) ?? true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                try
                {
                    if (!success)
                        while (applied > 0) edits[--applied].Undo();
                }
                finally { committing = false; }
            }
            if (success) NotifyBindingsChanged();
            return success;
        }
    }
}
