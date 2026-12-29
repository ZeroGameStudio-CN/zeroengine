using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.Console.Tests
{
    public sealed class ConsoleGraduationTests
    {
        private static readonly ConsoleCaller Editor = new ConsoleCaller(ConsoleEnvironment.Editor);

        [Test]
        public void CommandEffect_DefaultsToUnspecifiedAndMarksBuiltinsAccurately()
        {
            var defaultCmd = new ConsoleCommand("demo.run", "demo-run", "demo", "Default effect");
            Assert.That(defaultCmd.Effect, Is.EqualTo(ConsoleCommandEffect.Unspecified));
            Assert.That(defaultCmd.IsReadOnly, Is.False);

            var readOnlyCmd = new ConsoleCommand("demo.read", "demo-read", "demo", "Read state",
                effect: ConsoleCommandEffect.ReadOnly);
            Assert.That(readOnlyCmd.Effect, Is.EqualTo(ConsoleCommandEffect.ReadOnly));
            Assert.That(readOnlyCmd.IsReadOnly, Is.True);

            using var registry = new ConsoleRegistry();
            using var session = new ConsoleSession(registry);
            using var common = ConsoleCommonCommands.Register(session);
            var commands = session.GetCommands(Editor).ToDictionary(c => c.Name, StringComparer.Ordinal);
            Assert.That(commands["ze-help"].Effect, Is.EqualTo(ConsoleCommandEffect.ReadOnly));
            Assert.That(commands["ze-session"].Effect, Is.EqualTo(ConsoleCommandEffect.ReadOnly));
            Assert.That(commands["ze-snapshot"].Effect, Is.EqualTo(ConsoleCommandEffect.ReadOnly));
            Assert.That(commands["ze-clear"].Effect, Is.EqualTo(ConsoleCommandEffect.MutatesSession));
        }

        [Test]
        public async Task SnapshotProtocol_CapturesAllSections_IsolatesProviderErrors_AndCompletesSections()
        {
            using var registry = new ConsoleRegistry();
            using var session = new ConsoleSession(registry);
            using var common = ConsoleCommonCommands.Register(session);

            using var gameplayLease = session.Snapshots.Register(
                "gameplay",
                caller => new Dictionary<string, object> { ["room"] = "BaseShip", ["hp"] = 100 },
                "当前关卡与角色运行态");
            using var brokenLease = session.Snapshots.Register(
                "broken",
                _ => throw new InvalidOperationException("simulated failure"),
                "故障探针");

            var completions = await session.CompleteAsync("ze-snapshot ", 12, Editor);
            Assert.That(completions.Items.Select(i => i.Value), Is.EqualTo(new[] { "broken", "gameplay" }));

            var all = await session.ExecuteLineAsync("ze-snapshot", Editor);
            Assert.That(all.IsSuccess, Is.True);
            var map = all.Data as Dictionary<string, object>;
            Assert.That(map, Is.Not.Null);
            Assert.That(map.ContainsKey("_meta"), Is.True);
            Assert.That(map.ContainsKey("gameplay"), Is.True);
            Assert.That(map["broken"], Is.Null);
            var errors = map["_errors"] as Dictionary<string, string>;
            Assert.That(errors, Is.Not.Null);
            Assert.That(errors["broken"], Is.EqualTo("simulated failure"));

            var single = await session.ExecuteLineAsync("ze-snapshot gameplay", Editor);
            Assert.That(single.IsSuccess, Is.True);
            var gameplay = single.Data as Dictionary<string, object>;
            Assert.That(gameplay["room"], Is.EqualTo("BaseShip"));

            var missing = await session.ExecuteLineAsync("ze-snapshot nonexistent", Editor);
            Assert.That(missing.IsSuccess, Is.False);
            Assert.That(missing.Code, Is.EqualTo("unknown-snapshot-section"));

            brokenLease.Dispose();
            Assert.That(session.Snapshots.GetSections(), Is.EqualTo(new[] { "gameplay" }));
        }

        [Test]
        public async Task FuzzyAndChineseDescriptionCompletion_RanksPrefixBeforeSubstringAcronymAndDescription()
        {
            using var registry = new ConsoleRegistry();
            using var session = new ConsoleSession(registry);
            using var lease = registry.Register("pob", new[]
            {
                new ConsoleBinding(
                    new ConsoleCommand("pob.god", "pob-yue-god-mode", "pob", "启用或禁用 Yue 无敌模式，可指定属性值。"),
                    (_, _, _) => Task.FromResult(ConsoleResult.Success())),
                new ConsoleBinding(
                    new ConsoleCommand("pob.weapon", "pob-add-weapon", "pob", "将玩家武器切换为指定 ID。",
                        new[] { new ConsoleParameter("id", typeof(string), "武器 ID") }),
                    (_, _, _) => Task.FromResult(ConsoleResult.Success()),
                    (_, _) => Task.FromResult<IReadOnlyList<ConsoleCompletionItem>>(new[]
                    {
                        new ConsoleCompletionItem("w1", "Weapon_BloodKatana", "Weapon_BloodKatana", "血刃"),
                        new ConsoleCompletionItem("w2", "Blood_Bow", "Blood_Bow", "血弓"),
                        new ConsoleCompletionItem("w3", "Iron_Sword", "Iron_Sword", "铁剑")
                    })),
                new ConsoleBinding(
                    new ConsoleCommand("pob.room", "pob-change-room", "pob", "切换当前游戏关卡和房间。"),
                    (_, _, _) => Task.FromResult(ConsoleResult.Success()))
            });

            // Chinese description search finds commands without remembering English prefix.
            var godByChinese = await session.CompleteAsync("无敌", 2, Editor);
            Assert.That(godByChinese.Items.Select(i => i.Value), Is.EqualTo(new[] { "pob-yue-god-mode" }));
            Assert.That(godByChinese.Apply("无敌", 0), Is.EqualTo("pob-yue-god-mode"));

            var weaponByChinese = await session.CompleteAsync("武器", 2, Editor);
            Assert.That(weaponByChinese.Items.Select(i => i.Value), Is.EqualTo(new[] { "pob-add-weapon" }));

            // Acronym matching ("paw" -> pob-add-weapon, "pygm" -> pob-yue-god-mode).
            var byAcronym = await session.CompleteAsync("paw", 3, Editor);
            Assert.That(byAcronym.Items.Select(i => i.Value), Does.Contain("pob-add-weapon"));

            // Argument substring matching ranks prefix ("Blood_Bow") ahead of substring ("Weapon_BloodKatana").
            var argSubstr = await session.CompleteAsync("pob-add-weapon blood", "pob-add-weapon blood".Length, Editor);
            Assert.That(argSubstr.Items.Select(i => i.Value), Is.EqualTo(new[] { "Blood_Bow", "Weapon_BloodKatana" }));

            // Argument Chinese description matching ("铁剑" -> Iron_Sword).
            var argChinese = await session.CompleteAsync("pob-add-weapon 铁剑", "pob-add-weapon 铁剑".Length, Editor);
            Assert.That(argChinese.Items.Select(i => i.Value), Is.EqualTo(new[] { "Iron_Sword" }));
        }

        [Test]
        public async Task SeedHistory_AndPreferencesNormalize_DeduplicateAndPreserveBounds()
        {
            var store = new InMemoryConsolePreferencesStore();
            store.Save(new ConsolePreferencesData
            {
                FontSize = 99,
                PanelWidth = 100f,
                PanelHeight = 900f,
                HasCustomPosition = true,
                PanelX = 120f,
                PanelY = 80f,
                IsMaximized = true,
                OutputLevelFilter = (int)ConsoleOutputLevelFilter.WarningsAndErrors,
                History = new List<string> { "ze-help", "ze-help", "  ze-snapshot  ", "", "ze-session" },
                PinnedCommands = new List<string> { "快照|ze-snapshot", "快照|ze-snapshot", "ze-help" }
            });

            Assert.That(store.TryLoad(out var loaded), Is.True);
            Assert.That(loaded.FontSize, Is.EqualTo(28));
            Assert.That(loaded.PanelWidth, Is.EqualTo(ConsolePreferencesData.DefaultPanelWidth));
            Assert.That(loaded.PanelHeight, Is.EqualTo(900f));
            Assert.That(loaded.IsMaximized, Is.True);
            Assert.That(loaded.History, Is.EqualTo(new[] { "ze-help", "ze-snapshot", "ze-session" }));
            Assert.That(loaded.PinnedCommands, Is.EqualTo(new[] { "快照|ze-snapshot", "ze-help" }));

            using var registry = new ConsoleRegistry();
            using var session = new ConsoleSession(registry, historyCapacity: 4);
            session.SeedHistory(loaded.History);
            Assert.That(session.GetHistory(), Is.EqualTo(new[] { "ze-help", "ze-snapshot", "ze-session" }));

            using var common = ConsoleCommonCommands.Register(session);
            await session.ExecuteLineAsync("ze-clear", Editor);
            Assert.That(session.GetHistory(), Is.EqualTo(new[] { "ze-help", "ze-snapshot", "ze-session", "ze-clear" }));
        }
    }
}
