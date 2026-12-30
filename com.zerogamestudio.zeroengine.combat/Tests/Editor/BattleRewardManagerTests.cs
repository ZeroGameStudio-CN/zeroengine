using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.RPG.BattleReward;

namespace ZeroEngine.Combat.Tests
{
    [TestFixture]
    public sealed class BattleRewardManagerTests
    {
        private GameObject _host;
        private TestBattleRewardManager _manager;
        private BattleRewardConfigSO _config;
        private BattleRewardConfigSO _fallbackConfig;

        [SetUp]
        public void SetUp()
        {
            _host = new GameObject("ZE_BattleRewardManagerTestHost");
            _manager = _host.AddComponent<TestBattleRewardManager>();
            _config = ScriptableObject.CreateInstance<BattleRewardConfigSO>();
            _config.ExpMode = ExpDistributionMode.EqualSplit;
            _config.JPMode = JPDistributionMode.FullToAll;
            _config.ApplyLevelPenalty = false;
            _config.ApplyLevelBonus = false;
            _config.GoldMultiplier = 1f;
            _config.EliteExpMultiplier = 2f;
            _config.EliteGoldMultiplier = 2f;
            _config.NoDamageExpBonus = 1.5f;
            _config.FullClearGoldBonus = 1.2f;

            _fallbackConfig = ScriptableObject.CreateInstance<BattleRewardConfigSO>();
            _fallbackConfig.ExpMode = ExpDistributionMode.FullToAll;
            _fallbackConfig.JPMode = JPDistributionMode.EqualSplit;
            _fallbackConfig.ApplyLevelPenalty = false;
            _fallbackConfig.ApplyLevelBonus = false;
            _fallbackConfig.GoldMultiplier = 2f;
        }

        [TearDown]
        public void TearDown()
        {
            if (_host != null) UnityEngine.Object.DestroyImmediate(_host);
            if (_config != null) UnityEngine.Object.DestroyImmediate(_config);
            if (_fallbackConfig != null) UnityEngine.Object.DestroyImmediate(_fallbackConfig);
        }

        [Test]
        public void DefaultConfigAndResolveHook_WorkWithoutReflection()
        {
            Assert.That(_manager.DefaultConfig, Is.Null);
            _manager.FallbackConfig = _fallbackConfig;

            _manager.RegisterEnemyReward(new EnemyRewardConfig
            {
                EnemyId = "slime",
                BaseExp = 100,
                BaseGold = 50,
                BaseJP = 20,
                ExpLevelScaling = 0f,
                GoldLevelScaling = 0f
            });

            var result = _manager.Calculate(
                new List<DefeatedEnemyInfo> { new DefeatedEnemyInfo { EnemyId = "slime", Level = 1 } },
                new List<string> { "a", "b" },
                averagePartyLevel: 1,
                randomSource: new StubRandomSource(0.5f, 1));

            Assert.That(result, Is.Not.Null);
            Assert.That(result.TotalGold, Is.EqualTo(100));
            Assert.That(result.ExpPerMember["a"], Is.EqualTo(100));
            Assert.That(result.ExpPerMember["b"], Is.EqualTo(100));
            Assert.That(result.JPPerMember["a"], Is.EqualTo(10));
            Assert.That(result.JPPerMember["b"], Is.EqualTo(10));

            _manager.SetDefaultConfig(_config);
            Assert.That(_manager.DefaultConfig, Is.SameAs(_config));
            _manager.SetProtectedConfig(_fallbackConfig);
            Assert.That(_manager.DefaultConfig, Is.SameAs(_fallbackConfig));
        }

        [Test]
        public void Calculate_WithDeterministicRandomSource_RollsDropsPredictablyAndRaisesEvent()
        {
            _manager.SetDefaultConfig(_config);
            _manager.RegisterEnemyReward(new EnemyRewardConfig
            {
                EnemyId = "bandit",
                BaseExp = 100,
                BaseGold = 50,
                BaseJP = 12,
                ExpLevelScaling = 0f,
                GoldLevelScaling = 0f,
                FixedDrops = new List<ItemDropEntry>
                {
                    new ItemDropEntry { ItemId = "always_drop", MinAmount = 2, MaxAmount = 2, DropChance = 1f },
                    new ItemDropEntry { ItemId = "maybe_drop", MinAmount = 1, MaxAmount = 4, DropChance = 0.5f },
                    new ItemDropEntry { ItemId = "missed_drop", MinAmount = 1, MaxAmount = 3, DropChance = 0.25f },
                    new ItemDropEntry { ItemId = "zero_drop", MinAmount = 1, MaxAmount = 1, DropChance = 0f },
                    new ItemDropEntry { ItemId = " ", MinAmount = 1, MaxAmount = 1, DropChance = 1f }
                }
            });

            var rng = new StubRandomSource(next01: 0.4f, nextRange: 3);
            BattleRewardResult observedEvent = null;
            _manager.OnRewardCalculated += r => observedEvent = r;

            var result = _manager.Calculate(
                new List<DefeatedEnemyInfo> { new DefeatedEnemyInfo { EnemyId = "bandit", Level = 1, IsElite = true } },
                new List<string> { "p1", "p2" },
                averagePartyLevel: 1,
                randomSource: rng,
                noDamageClear: true,
                fullClear: true);

            Assert.That(result, Is.Not.Null);
            Assert.That(observedEvent, Is.SameAs(result));
            Assert.That(result.TotalExp, Is.EqualTo(300)); // 100 * 2 (elite) * 1.5 (noDamage)
            Assert.That(result.TotalGold, Is.EqualTo(120)); // 50 * 2 (elite) * 1.2 (fullClear)
            Assert.That(result.TotalJP, Is.EqualTo(12));
            Assert.That(result.ExpPerMember["p1"], Is.EqualTo(150));
            Assert.That(result.ExpPerMember["p2"], Is.EqualTo(150));
            Assert.That(result.JPPerMember["p1"], Is.EqualTo(12));

            Assert.That(result.DroppedItems, Has.Count.EqualTo(2));
            Assert.That(result.DroppedItems[0].ItemId, Is.EqualTo("always_drop"));
            Assert.That(result.DroppedItems[0].Amount, Is.EqualTo(2));
            Assert.That(result.DroppedItems[1].ItemId, Is.EqualTo("maybe_drop"));
            Assert.That(result.DroppedItems[1].Amount, Is.EqualTo(3));
            Assert.That(result.DroppedItems[1].SourceEnemyId, Is.EqualTo("bandit"));

            Assert.That(rng.Next01Keys, Is.EqualTo(new[]
            {
                "reward.drop.chance.bandit.always_drop",
                "reward.drop.chance.bandit.maybe_drop",
                "reward.drop.chance.bandit.missed_drop",
                "reward.drop.chance.bandit.zero_drop"
            }));
            Assert.That(rng.NextRangeKeys, Is.EqualTo(new[]
            {
                "reward.drop.amount.bandit.maybe_drop"
            }));
        }

        [Test]
        public void CalculateAndGrant_WithRandomSource_GrantsRewardsAndRaisesAllProtectedEvents()
        {
            _manager.SetDefaultConfig(_config);
            _manager.RegisterEnemyReward(new EnemyRewardConfig
            {
                EnemyId = "wolf",
                BaseExp = 80,
                BaseGold = 40,
                BaseJP = 15,
                ExpLevelScaling = 0f,
                GoldLevelScaling = 0f,
                FixedDrops = new List<ItemDropEntry>
                {
                    new ItemDropEntry { ItemId = "fang", MinAmount = 1, MaxAmount = 1, DropChance = 1f }
                }
            });

            BattleRewardResult calculated = null;
            BattleRewardResult granted = null;
            LevelUpInfo? levelUp = null;
            JobLevelUpInfo? jobLevelUp = null;
            _manager.OnRewardCalculated += r => calculated = r;
            _manager.OnRewardGranted += r => granted = r;
            _manager.OnLevelUp += info => levelUp = info;
            _manager.OnJobLevelUp += info => jobLevelUp = info;

            var result = _manager.CalculateAndGrant(
                new List<DefeatedEnemyInfo> { new DefeatedEnemyInfo { EnemyId = "wolf", Level = 1 } },
                new List<string> { "hero" },
                averagePartyLevel: 1,
                randomSource: new StubRandomSource(0.1f, 1));

            Assert.That(calculated, Is.SameAs(result));
            Assert.That(granted, Is.SameAs(result));
            Assert.That(_manager.GrantedGold, Is.EqualTo(40));
            Assert.That(_manager.GrantedItems, Is.EqualTo(new[] { ("fang", 1) }));
            Assert.That(levelUp.HasValue, Is.True);
            Assert.That(levelUp.Value.MemberId, Is.EqualTo("hero"));
            Assert.That(jobLevelUp.HasValue, Is.True);
            Assert.That(jobLevelUp.Value.MemberId, Is.EqualTo("hero"));
        }

        [Test]
        public void ProtectedEventInvokersAndGuards_BehaveSafely()
        {
            _manager.SetDefaultConfig(_config);

            Assert.Throws<ArgumentNullException>(() =>
                _manager.Calculate(new List<DefeatedEnemyInfo>(), new List<string>(), 1, randomSource: null));
            Assert.Throws<ArgumentNullException>(() =>
                new ItemDropEntry { ItemId = "herb" }.RollDrop(null, "k"));
            Assert.Throws<ArgumentNullException>(() =>
                new ItemDropEntry { ItemId = "herb" }.GetRandomAmount(null, "k"));

            Assert.That(_manager.GetEnemyRewardConfig(null), Is.Null);
            Assert.That(_manager.GetEnemyRewardConfig(string.Empty), Is.Null);

            // Null enemy list should safely produce an empty zero-reward result.
            var empty = _manager.Calculate(null, new List<string> { "hero" }, 1, new StubRandomSource(0f, 1));
            Assert.That(empty, Is.Not.Null);
            Assert.That(empty.TotalExp, Is.Zero);
            Assert.That(empty.TotalGold, Is.Zero);

            // Protected event raisers can be invoked by custom subclass flows without reflection.
            var manualResult = new BattleRewardResult { TotalExp = 7 };
            BattleRewardResult observed = null;
            _manager.OnRewardCalculated += r => observed = r;
            _manager.InvokeRaiseRewardCalculated(manualResult);
            Assert.That(observed, Is.SameAs(manualResult));
        }

        private sealed class StubRandomSource : IBattleRewardRandomSource
        {
            private readonly float _next01;
            private readonly int _nextRange;

            public List<string> Next01Keys { get; } = new();
            public List<string> NextRangeKeys { get; } = new();

            public StubRandomSource(float next01, int nextRange)
            {
                _next01 = next01;
                _nextRange = nextRange;
            }

            public float Next01(string contextKey)
            {
                Next01Keys.Add(contextKey);
                return _next01;
            }

            public int NextRange(int minInclusive, int maxExclusive, string contextKey)
            {
                NextRangeKeys.Add(contextKey);
                return Mathf.Clamp(_nextRange, minInclusive, maxExclusive - 1);
            }
        }

        private sealed class TestBattleRewardManager : BattleRewardManager
        {
            public BattleRewardConfigSO FallbackConfig { get; set; }
            public int GrantedGold { get; private set; }
            public List<(string ItemId, int Amount)> GrantedItems { get; } = new();

            public void SetProtectedConfig(BattleRewardConfigSO config) => DefaultConfig = config;
            public void InvokeRaiseRewardCalculated(BattleRewardResult result) => RaiseRewardCalculated(result);

            protected override BattleRewardConfigSO ResolveDefaultConfig() => DefaultConfig ?? FallbackConfig;

            protected override LevelUpInfo? GrantExpToMember(string memberId, int exp) =>
                exp > 0 ? new LevelUpInfo { MemberId = memberId, OldLevel = 1, NewLevel = 2 } : (LevelUpInfo?)null;

            protected override JobLevelUpInfo? GrantJPToMember(string memberId, int jp) =>
                jp > 0 ? new JobLevelUpInfo { MemberId = memberId, JobType = "Warrior", OldLevel = 1, NewLevel = 2 } : (JobLevelUpInfo?)null;

            protected override void GrantGold(int amount) => GrantedGold += amount;
            protected override void GrantItem(string itemId, int amount) => GrantedItems.Add((itemId, amount));
        }
    }
}
