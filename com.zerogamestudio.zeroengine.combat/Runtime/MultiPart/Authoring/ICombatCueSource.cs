using System;
using UnityEngine;

namespace ZeroEngine.Combat.MultiPart
{
    /// <summary>
    /// Gameplay-agnostic combat cue and part-transform source interface.
    /// Allows presentation runners (afterimages, lock-on rings, origin flares) to consume
    /// multi-part cues without depending on any game-specific rig or entity class.
    /// </summary>
    public interface ICombatCueSource
    {
        event Action<CombatCue> CueEmitted;
        float CueDeltaTime { get; }
        bool TryGetPartTransform(string slotId, out Transform partTransform);
    }
}
