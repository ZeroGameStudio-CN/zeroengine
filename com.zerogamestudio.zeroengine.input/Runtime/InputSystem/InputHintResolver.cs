using System;
using System.Collections.Generic;
using UnityEngine.InputSystem;

namespace ZeroEngine.InputSystem
{
    public sealed partial class InputBindingService
    {
        /// <summary>
        /// Resolve the runtime action by GUID and write one display slot (or all parts of one chord).
        /// A part such as "up" selects just that logical part, even when rebound to a different control.
        /// </summary>
        public bool ResolveHint(Guid actionId, string group, List<InputBinding> output,
            string part = null, int slot = 0)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            output.Clear();
            if (slot < 0 || string.IsNullOrWhiteSpace(group) || !TryFindAction(actionId, out var action)) return false;
            var mask = InputBinding.MaskByGroup(group);
            var bindings = action.bindings;
            for (int i = 0; i < bindings.Count; i++)
            {
                var binding = bindings[i];
                if (!binding.isComposite)
                {
                    if (string.IsNullOrEmpty(part) && !binding.isPartOfComposite && mask.Matches(binding) &&
                        !string.IsNullOrEmpty(binding.effectivePath) && slot-- == 0)
                    {
                        output.Add(binding);
                        return true;
                    }
                    continue;
                }

                for (++i; i < bindings.Count && bindings[i].isPartOfComposite; ++i)
                {
                    var member = bindings[i];
                    if (string.IsNullOrEmpty(member.effectivePath) ||
                        !(string.IsNullOrEmpty(member.groups) ? mask.Matches(binding) : mask.Matches(member))) continue;
                    if (string.IsNullOrEmpty(part)) output.Add(member);
                    else if (string.Equals(member.name, part, StringComparison.OrdinalIgnoreCase) && slot-- == 0)
                    {
                        output.Add(member);
                        return true;
                    }
                }
                --i;
                if (output.Count == 0) continue;
                if (slot-- == 0) return true;
                output.Clear();
            }
            return false;
        }

        /// <summary>
        /// Resolves a specific binding ID into either itself or all parts of its owning OneModifier/TwoModifiers chord.
        /// </summary>
        public bool ResolveBindingGroup(Guid actionId, Guid bindingId, string group, List<InputBinding> output)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            output.Clear();
            if (bindingId == Guid.Empty || !TryFindAction(actionId, out var action)) return false;
            int index = FindBindingIndex(action, bindingId);
            if (index < 0) return false;

            bool hasGroup = !string.IsNullOrWhiteSpace(group);
            var mask = hasGroup ? InputBinding.MaskByGroup(group) : default;
            if (!IsModifierComposite(action, index, out int header))
            {
                var single = action.bindings[index];
                if (string.IsNullOrEmpty(single.effectivePath)) return false;
                if (hasGroup && !MatchesBindingGroupOrPath(single, default, mask, group))
                    return false;
                output.Add(single);
                return true;
            }

            var headerBinding = action.bindings[header];
            for (int i = header + 1; i < action.bindings.Count && action.bindings[i].isPartOfComposite; ++i)
            {
                var member = action.bindings[i];
                if (string.IsNullOrEmpty(member.effectivePath)) continue;
                if (!hasGroup || MatchesBindingGroupOrPath(member, headerBinding, mask, group))
                {
                    output.Add(member);
                }
            }
            return output.Count > 0;
        }

        private static bool MatchesBindingGroupOrPath(
            InputBinding binding,
            InputBinding headerBinding,
            InputBinding mask,
            string group)
        {
            if (string.IsNullOrEmpty(binding.groups))
            {
                if (!string.IsNullOrEmpty(headerBinding.groups))
                    return mask.Matches(headerBinding);
                return true;
            }
            if (mask.Matches(binding))
                return true;
            var effectivePath = binding.effectivePath;
            return !string.IsNullOrEmpty(effectivePath) &&
                   effectivePath.IndexOf($"<{group}>", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Returns true when the binding at index is a part of a OneModifier or TwoModifiers composite.</summary>
        public static bool IsModifierComposite(InputAction action, int bindingIndex, out int compositeIndex)
        {
            compositeIndex = -1;
            if (action == null || bindingIndex < 0 || bindingIndex >= action.bindings.Count) return false;
            if (!action.bindings[bindingIndex].isPartOfComposite) return false;

            int header = bindingIndex;
            do { --header; }
            while (header >= 0 && action.bindings[header].isPartOfComposite);

            if (header < 0) return false;
            var candidate = action.bindings[header];
            if (!candidate.isComposite) return false;
            var path = candidate.effectivePath;
            if (string.Equals(path, "OneModifier", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, "TwoModifiers", StringComparison.OrdinalIgnoreCase) ||
                path?.StartsWith("OneModifier(", StringComparison.OrdinalIgnoreCase) == true ||
                path?.StartsWith("TwoModifiers(", StringComparison.OrdinalIgnoreCase) == true)
            {
                compositeIndex = header;
                return true;
            }
            return false;
        }
    }
}
