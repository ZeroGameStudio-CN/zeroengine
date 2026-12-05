using System;
using UnityEngine;

namespace ZeroEngine.Tutorial
{
    /// <summary>Advance when the consumer's quest system reports the requested state, including after a resume.</summary>
    [Serializable]
    public sealed class WaitQuestStep : TutorialStep
    {
        [Tooltip("任务系统负责累计和保存次数；本步骤通过 TutorialContext.QueryQuestState 等待其结果。")]
        public QuestCondition Quest = new QuestCondition();

        public override string StepType => "WaitQuest";
        public override bool SupportsAutomaticCompletion => false;
        public override void OnEnter(TutorialContext ctx) { }
        public override void OnUpdate(TutorialContext ctx) { }
        public override void OnExit(TutorialContext ctx) { }
        public override bool IsCompleted(TutorialContext ctx) => Quest != null && Quest.IsSatisfied(ctx);

        public override bool Validate(out string error)
        {
            error = Quest == null || string.IsNullOrWhiteSpace(Quest.QuestId) ? "A quest ID is required." : null;
            return error == null;
        }
    }
}
