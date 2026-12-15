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
    }
}
