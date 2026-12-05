using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Tutorial;

namespace ZeroEngine.Quest.Tests.Editor
{
    public sealed class TutorialQuestBridgeTests
    {
        [Test]
        public void WaitQuestUsesTheSavedCountAndFinishesOnlyAfterTheThirdMatchingAction()
        {
            var owner = new GameObject("Counted quest source");
            var resumedOwner = new GameObject("Resumed quest source");
            owner.SetActive(false);
            resumedOwner.SetActive(false);
            var quest = ScriptableObject.CreateInstance<QuestConfigSO>();
            try
            {
                quest.questId = "tutorial.three-actions";
                quest.repetitionLimit = 1;
                quest.autoSubmit = false;
                var condition = new CustomCondition { EventType = "practice.performed", TargetId = "dash", RequiredCount = 3 };
                quest.Conditions.Add(condition);
                var manager = owner.AddComponent<QuestManager>();
                manager.RegisterConfig(quest);
                var context = new TutorialContext { QueryQuestState = manager.GetTutorialState };
                var step = new WaitQuestStep();
                step.Quest.QuestId = quest.questId;
                Assert.That(context.QueryQuestState("missing"), Is.Null);
                Assert.That(context.QueryQuestState(quest.questId), Is.EqualTo(QuestRequiredState.NotStarted));
                Assert.That(manager.AcceptQuest(quest.questId), Is.True);

                var progress = manager.GetActiveQuests()[0];
                manager.ProcessConditionEvent("other", new ConditionEventData("dash", 1));
                manager.ProcessConditionEvent(condition.EventType, new ConditionEventData("other", 1));
                Assert.That(condition.GetCurrentProgress(progress), Is.Zero);
                for (int count = 1; count <= 2; count++)
                {
                    manager.ProcessConditionEvent(condition.EventType, new ConditionEventData("dash", 1));
                    Assert.That(condition.GetCurrentProgress(progress), Is.EqualTo(count));
                    Assert.That(step.IsCompleted(context), Is.False);
                }

                var resumed = resumedOwner.AddComponent<QuestManager>();
                resumed.RegisterConfig(quest);
                resumed.ImportSaveData(manager.ExportSaveData());
                context.QueryQuestState = resumed.GetTutorialState;
                Assert.That(condition.GetCurrentProgress(resumed.GetActiveQuests()[0]), Is.EqualTo(2));
                Assert.That(step.IsCompleted(context), Is.False);
                resumed.ProcessConditionEvent(condition.EventType, new ConditionEventData("dash", 1));
                Assert.That(condition.GetCurrentProgress(resumed.GetActiveQuests()[0]), Is.EqualTo(3));
                Assert.That(step.IsCompleted(context), Is.True);
                resumed.SubmitQuest(quest.questId);
                Assert.That(resumed.GetQuestState(quest.questId), Is.EqualTo(QuestState.TheEnd));
                Assert.That(step.IsCompleted(context), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(resumedOwner);
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(quest);
            }
        }
    }
}
