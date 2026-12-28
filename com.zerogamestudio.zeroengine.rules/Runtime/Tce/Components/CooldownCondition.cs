using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.TCE
{
    public sealed class CooldownCondition : TceCondition<CooldownConditionData>, ITceViewCondition, ITceViewExecutionAcceptedObserver
    {
        private float nextAllowedTime = float.NegativeInfinity;

        public override bool Check(ITceActor target, object source)
        {
            return Context.Clock.Now >= nextAllowedTime;
        }

        public TceCheckResult CheckView(in TceEventView view)
        {
            return Context.Clock.Now >= nextAllowedTime ? TceCheckResult.Pass : TceCheckResult.Reject;
        }

        public void OnExecutionAccepted(ITceActor target, object source)
        {
            nextAllowedTime = Context.Clock.Now + Mathf.Max(0f, Data.Duration);
        }

        public void OnExecutionAcceptedView(in TceEventView view)
        {
            nextAllowedTime = Context.Clock.Now + Mathf.Max(0f, Data.Duration);
        }
    }

    [Serializable]
    [TceComponentDoc(TceComponentDocCategory.Condition, "zeroengine.tce.condition.cooldown", "Cooldown", "Prevents repeated accepted executions for a duration.", "Cooldown starts only after every condition has passed, then before effects run, so failed later conditions do not consume cooldown and synchronous reentry is blocked.")]
    public sealed class CooldownConditionData : TceConditionData<CooldownCondition>, ITceComponentDataValidator
    {
        [TceFieldDoc("Cooldown duration in domain time seconds.")]
        public float Duration = 1f;

        public void Validate(TceComponentValidationContext context, List<TceValidationIssue> issues)
        {
            if (Duration < 0f)
                issues.Add(new TceValidationIssue(TceValidationSeverity.Error, TceValidationCodes.InvalidField, $"{context.Path}.Duration", "Duration must not be negative."));
        }
    }
}
