using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.Console.Tests
{
    public sealed class ConsoleGraduationTests
    {
        private static readonly ConsoleCaller Editor = new ConsoleCaller(ConsoleEnvironment.Editor);

        [Test]
        public void CommandEffect_DefaultsToUnspecified_MarksBuiltins_AndPreserves130BinarySignatures()
        {
            var defaultCmd = new ConsoleCommand("demo.run", "demo-run", "demo", "Default effect");
            Assert.That(defaultCmd.Effect, Is.EqualTo(ConsoleCommandEffect.Unspecified));
            Assert.That(defaultCmd.IsReadOnly, Is.False);

            var readOnlyCmd = ConsoleCommand.Create("demo.read", "demo-read", "demo", "Read state",
                effect: ConsoleCommandEffect.ReadOnly);
            Assert.That(readOnlyCmd.Effect, Is.EqualTo(ConsoleCommandEffect.ReadOnly));
            Assert.That(readOnlyCmd.IsReadOnly, Is.True);

            // R2-M4: Verify 1.3.0 source call idioms compile unambiguously (no CS0121) AND 1.3.0 binary signatures remain intact.
            var defaultParamCall = new ConsoleCommand("m.c", "m-c", "m", "desc", default);
            Assert.That(defaultParamCall.Parameters, Is.Empty);

            var legacyCtor = typeof(ConsoleCommand).GetConstructor(new[]
            {
                typeof(string), typeof(string), typeof(string), typeof(string),
                typeof(IEnumerable<ConsoleParameter>), typeof(IEnumerable<string>),
                typeof(ConsoleEnvironment), typeof(IEnumerable<string>),
                typeof(IEnumerable<string>), typeof(string)
            });
            Assert.That(legacyCtor, Is.Not.Null, "1.3.0 10-parameter ConsoleCommand constructor must remain binary-compatible.");

            var legacyCreate = typeof(ConsoleMethodBinding).GetMethod(nameof(ConsoleMethodBinding.Create), new[]
            {
                typeof(string), typeof(string), typeof(string), typeof(MethodInfo),
                typeof(object), typeof(string), typeof(ConsoleEnvironment), typeof(IEnumerable<string>)
            });
            Assert.That(legacyCreate, Is.Not.Null, "1.3.0 ConsoleMethodBinding.Create overload must remain binary-compatible.");

            var legacyCreateGeneric = typeof(ConsoleMethodBinding).GetMethod(nameof(ConsoleMethodBinding.CreateGeneric), new[]
            {
                typeof(string), typeof(string), typeof(string), typeof(MethodInfo), typeof(Type[]),
                typeof(object), typeof(string), typeof(ConsoleEnvironment), typeof(IEnumerable<string>)
            });
            Assert.That(legacyCreateGeneric, Is.Not.Null, "1.3.0 ConsoleMethodBinding.CreateGeneric overload must remain binary-compatible.");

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
        public async Task ExecuteLineAsync_ReadOnlyOnly_BlocksMutatingOverloadAfterSelection()
        {
            using var registry = new ConsoleRegistry();
            int mutatingCalls = 0;
            int readOnlyCalls = 0;
            using var lease = registry.RegisterOverloads("demo", new[]
            {
                new ConsoleBinding(
                    ConsoleCommand.Create("demo.mixed.mutate", "demo-mixed", "demo", "Zero-arg mutator", ConsoleCommandEffect.MutatesSession),
                    (_, _, _) => { mutatingCalls++; return Task.FromResult(ConsoleResult.Success("mutated")); }),
                new ConsoleBinding(
                    ConsoleCommand.Create("demo.mixed.read", "demo-mixed", "demo", "One-arg reader", ConsoleCommandEffect.ReadOnly,
                        new[] { new ConsoleParameter("key", typeof(string), optional: true, defaultValue: "all") }),
                    (_, args, _) => { readOnlyCalls++; return Task.FromResult(ConsoleResult.Success("read:" + args.Get<string>(0))); })
            });

            using var session = new ConsoleSession(registry);
            // R2-M4: Verify default CancellationToken call compiles without CS0121.
            var normalCall = await session.ExecuteLineAsync("demo-mixed hp", Editor, default);
            Assert.That(normalCall.IsSuccess, Is.True);
            Assert.That(readOnlyCalls, Is.EqualTo(1));

            // Bare name selects fixed zero-arg mutating overload; ExecuteLineReadOnlyAsync must block it before invoking handler.
            var blocked = await session.ExecuteLineReadOnlyAsync("demo-mixed", Editor);
            Assert.That(blocked.IsSuccess, Is.False);
            Assert.That(blocked.Code, Is.EqualTo("read-only-only"));
            Assert.That(mutatingCalls, Is.Zero);

            // Explicit arg selects read-only overload and succeeds under ExecuteLineReadOnlyAsync.
            var allowed = await session.ExecuteLineReadOnlyAsync("demo-mixed hp", Editor);
            Assert.That(allowed.IsSuccess, Is.True);
            Assert.That(readOnlyCalls, Is.EqualTo(2));
        }

        [Test]
        public void CommandEcho_DistinguishesOrdinaryLogs_PreservesLongReplay_AndNormalizesDefaultOutput()
        {
            using var registry = new ConsoleRegistry();
            using var session = new ConsoleSession(registry, messageLimit: 64);

            session.Write(default);
            session.Write(new ConsoleOutput("unity", ConsoleOutputLevel.Info, "> ze-session"));
            string longCommand = "ze-help " + new string('a', 200);
            session.Write(ConsoleOutput.CommandEcho(longCommand));

            var entries = session.GetOutput();
            Assert.That(entries, Has.Length.EqualTo(3));

            // M13: default(ConsoleOutput) normalized to non-null empty string with unique monotonic sequence.
            Assert.That(entries[0].Message, Is.EqualTo(string.Empty));
            Assert.That(entries[0].IsCommandEcho, Is.False);
            Assert.That(entries[0].Sequence, Is.GreaterThan(0L));

            // I1: Ordinary log starting with "> " is NEVER a command echo.
            Assert.That(entries[1].Message, Is.EqualTo("> ze-session"));
            Assert.That(entries[1].IsCommandEcho, Is.False);
            Assert.That(entries[1].ReplayCommand, Is.Null);
            Assert.That(entries[1].Sequence, Is.GreaterThan(entries[0].Sequence));

            // I1: Long command echo truncates display message at messageLimit but retains exact untruncated ReplayCommand.
            Assert.That(entries[2].Message.Length, Is.EqualTo(65));
            Assert.That(entries[2].Message.EndsWith("…", StringComparison.Ordinal), Is.True);
            Assert.That(entries[2].IsCommandEcho, Is.True);
            Assert.That(entries[2].ReplayCommand, Is.EqualTo(longCommand));
            Assert.That(entries[2].Sequence, Is.GreaterThan(entries[1].Sequence));
        }

        [Test]
        public async Task SnapshotProtocol_DistinguishesErrors_EnforcesAccess_ForbidsReservedNames_AndFormatsSingleSection()
        {
            using var registry = new ConsoleRegistry();
            using var session = new ConsoleSession(registry);
            session.ResultFormatter = new SimpleMapFormatter();
            using var common = ConsoleCommonCommands.Register(session);

            // M10: Reserved protocol keys are rejected.
            Assert.Throws<ArgumentException>(() => session.Snapshots.Register("_meta", _ => 1));
            Assert.Throws<ArgumentException>(() => session.Snapshots.Register("_ERRORS", _ => 1));

            using var gameplayLease = session.Snapshots.Register(
                "gameplay",
                caller => new Dictionary<string, object> { ["room"] = "BaseShip", ["hp"] = 100 },
                "当前关卡与角色运行态");
            using var secretLease = session.Snapshots.Register(
                "secret",
                _ => new Dictionary<string, object> { ["token"] = "ok" },
                "受限分组",
                canAccess: caller => caller.HasCapability("qa.readonly"));
            using var brokenLease = session.Snapshots.Register(
                "broken",
                _ => throw new InvalidOperationException("simulated failure"),
                "故障探针");

            // R2-M8: Parameterless GetSections() hides restricted providers (fail-closed).
            Assert.That(session.Snapshots.GetSections(), Is.EqualTo(new[] { "broken", "gameplay" }));
            // M1: Caller without qa.readonly cannot discover, complete, or capture 'secret'.
            Assert.That(session.Snapshots.GetSections(Editor), Is.EqualTo(new[] { "broken", "gameplay" }));
            var completions = await session.CompleteAsync("ze-snapshot ", 12, Editor);
            Assert.That(completions.Items.Select(i => i.Value), Is.EqualTo(new[] { "broken", "gameplay" }));

            // R2-M10: Null single section emits explicit diagnostic output rather than silent empty success.
            using var nullLease = session.Snapshots.Register("empty", _ => null, "空探针");
            session.ClearOutput();
            var nullSingle = await session.ExecuteLineAsync("ze-snapshot empty", Editor);
            Assert.That(nullSingle.IsSuccess, Is.True);
            Assert.That(string.Join("\n", session.GetOutput().Select(o => o.Message)), Does.Contain("snapshot[empty]: (null)"));
            nullLease.Dispose();

            var denied = await session.ExecuteLineAsync("ze-snapshot secret", Editor);
            Assert.That(denied.IsSuccess, Is.False);
            Assert.That(denied.Code, Is.EqualTo("snapshot-access-denied"));

            var privileged = new ConsoleCaller(ConsoleEnvironment.Editor, capabilities: new[] { "qa.readonly" });
            Assert.That(session.Snapshots.GetSections(privileged), Is.EqualTo(new[] { "broken", "gameplay", "secret" }));

            // I5: Broken single section returns snapshot-provider-failed, NOT unknown-snapshot-section.
            var failedSingle = await session.ExecuteLineAsync("ze-snapshot broken", Editor);
            Assert.That(failedSingle.IsSuccess, Is.False);
            Assert.That(failedSingle.Code, Is.EqualTo("snapshot-provider-failed"));

            var missing = await session.ExecuteLineAsync("ze-snapshot nonexistent", Editor);
            Assert.That(missing.IsSuccess, Is.False);
            Assert.That(missing.Code, Is.EqualTo("unknown-snapshot-section"));

            // I4: Single section returns data-only so session ResultFormatter renders actual state fields into output.
            session.ClearOutput();
            var single = await session.ExecuteLineAsync("ze-snapshot gameplay", Editor);
            Assert.That(single.IsSuccess, Is.True);
            Assert.That(single.Message, Is.Empty);
            var gameplay = single.Data as Dictionary<string, object>;
            Assert.That(gameplay["room"], Is.EqualTo("BaseShip"));
            Assert.That(string.Join("\n", session.GetOutput().Select(o => o.Message)), Does.Contain("room=BaseShip"));

            // I5: Aggregate capture tracks capturedCount/errorCount/partial accurately and excludes failed keys from data.
            var batch = session.Snapshots.CaptureAllDetailed(Editor);
            Assert.That(batch.CapturedCount, Is.EqualTo(1));
            Assert.That(batch.ErrorCount, Is.EqualTo(1));
            Assert.That(batch.Partial, Is.True);
            Assert.That(batch.Succeeded, Is.False);
            Assert.That(batch.Data.ContainsKey("gameplay"), Is.True);
            Assert.That(batch.Data.ContainsKey("broken"), Is.False);
            Assert.That(batch.Errors["broken"], Is.EqualTo("simulated failure"));

            var all = await session.ExecuteLineAsync("ze-snapshot", Editor);
            Assert.That(all.IsSuccess, Is.True);
            var map = all.Data as Dictionary<string, object>;
            Assert.That(map.ContainsKey("_meta"), Is.True);
            Assert.That(map.ContainsKey("gameplay"), Is.True);
            Assert.That(map.ContainsKey("broken"), Is.False);

            // M10: Disposing lease B during A's capture prevents B from being invoked.
            IDisposable leaseB = null;
            int bCalls = 0;
            using var leaseA = session.Snapshots.Register("a_first", _ => { leaseB?.Dispose(); return "a_ok"; });
            leaseB = session.Snapshots.Register("z_second", _ => { bCalls++; return "b_ok"; });
            var atomicBatch = session.Snapshots.CaptureAllDetailed(Editor);
            Assert.That(bCalls, Is.Zero);
            Assert.That(atomicBatch.Sections, Does.Not.Contain("z_second"));
            Assert.That(atomicBatch.Data.ContainsKey("z_second"), Is.False);

            brokenLease.Dispose();
            Assert.That(session.Snapshots.GetSections(Editor), Is.EqualTo(new[] { "a_first", "gameplay" }));
        }

        [Test]
        public async Task FuzzyAndChineseDescriptionCompletion_RanksPrefixBeforeSubstring_AndTopKSurvives512WeakMatches()
        {
            using var registry = new ConsoleRegistry();
            using var session = new ConsoleSession(registry);

            // M12: 512 weak description matches followed by a 513th exact/prefix match "FireBow".
            var bigList = new List<ConsoleCompletionItem>(513);
            for (int i = 0; i < 512; i++)
                bigList.Add(new ConsoleCompletionItem("o" + i, "Other_" + i, "Other_" + i, "fire resistance item"));
            bigList.Add(new ConsoleCompletionItem("fb", "FireBow", "FireBow", "火焰弓"));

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
                    new ConsoleCommand("pob.big", "pob-big-arg", "pob", "大候选集排序测试",
                        new[] { new ConsoleParameter("item", typeof(string)) }),
                    (_, _, _) => Task.FromResult(ConsoleResult.Success()),
                    (_, _) => Task.FromResult<IReadOnlyList<ConsoleCompletionItem>>(bigList))
            });

            var godByChinese = await session.CompleteAsync("无敌", 2, Editor);
            Assert.That(godByChinese.Items.Select(i => i.Value), Is.EqualTo(new[] { "pob-yue-god-mode" }));
            Assert.That(godByChinese.Apply("无敌", 0), Is.EqualTo("pob-yue-god-mode"));

            var byAcronym = await session.CompleteAsync("paw", 3, Editor);
            Assert.That(byAcronym.Items.Select(i => i.Value), Does.Contain("pob-add-weapon"));

            var argSubstr = await session.CompleteAsync("pob-add-weapon blood", "pob-add-weapon blood".Length, Editor);
            Assert.That(argSubstr.Items.Select(i => i.Value), Is.EqualTo(new[] { "Blood_Bow", "Weapon_BloodKatana" }));

            var argChinese = await session.CompleteAsync("pob-add-weapon 铁剑", "pob-add-weapon 铁剑".Length, Editor);
            Assert.That(argChinese.Items.Select(i => i.Value), Is.EqualTo(new[] { "Iron_Sword" }));

            // M12: Prefix match "FireBow" at index 512 must rank #1 even with limit=32.
            var topK = await session.CompleteAsync("pob-big-arg fire", "pob-big-arg fire".Length, Editor, limit: 32);
            Assert.That(topK.Items[0].Value, Is.EqualTo("FireBow"));

            // R2-M7: Overloaded completion deduplicates by Value before Top-K cap so duplicate values never evict distinct items.
            using var overloadLease = registry.RegisterOverloads("dup", new[]
            {
                new ConsoleBinding(
                    new ConsoleCommand("dup.a", "dup-arg", "dup", "Overload A", new[] { new ConsoleParameter("v", typeof(string)) }),
                    (_, _, _) => Task.FromResult(ConsoleResult.Success()),
                    (_, _) => Task.FromResult<IReadOnlyList<ConsoleCompletionItem>>(new[]
                    {
                        new ConsoleCompletionItem("id1", "Alpha", "Alpha"),
                        new ConsoleCompletionItem("id2", "Alpha", "Alpha"),
                        new ConsoleCompletionItem("id3", "Beta", "Beta")
                    })),
                new ConsoleBinding(
                    new ConsoleCommand("dup.b", "dup-arg", "dup", "Overload B", new[] { new ConsoleParameter("v", typeof(string)), new ConsoleParameter("n", typeof(int)) }),
                    (_, _, _) => Task.FromResult(ConsoleResult.Success()),
                    (_, _) => Task.FromResult<IReadOnlyList<ConsoleCompletionItem>>(Array.Empty<ConsoleCompletionItem>()))
            });
            var dedupTopK = await session.CompleteAsync("dup-arg ", "dup-arg ".Length, Editor, limit: 2);
            Assert.That(dedupTopK.Items.Select(i => i.Value), Is.EqualTo(new[] { "Alpha", "Beta" }));
        }

        [Test]
        public async Task SeedHistory_AndPreferencesNormalize_PreserveStructuredPinsAndLegacyMigration()
        {
            var store = new InMemoryConsolePreferencesStore();
            store.Save(new ConsolePreferencesData
            {
                SchemaVersion = 1,
                FontSize = 99,
                PanelWidth = 100f,
                PanelHeight = 900f,
                HasCustomPosition = true,
                PanelX = 120f,
                PanelY = 80f,
                IsMaximized = true,
                OutputLevelFilter = (int)ConsoleOutputLevelFilter.WarningsAndErrors,
                History = new List<string> { "ze-help", "ze-help", "  ze-snapshot  ", "", "ze-session" },
                PinnedCommands = new List<string> { "快照|ze-snapshot", "快照|ze-snapshot", "ze-help \"a|b\"", "ze-help a|ze-clear", "echo |ze-clear" }
            });

            Assert.That(store.TryLoad(out var loaded), Is.True);
            Assert.That(loaded.FontSize, Is.EqualTo(28));
            Assert.That(loaded.PanelWidth, Is.EqualTo(ConsolePreferencesData.DefaultPanelWidth));
            Assert.That(loaded.PanelHeight, Is.EqualTo(900f));
            Assert.That(loaded.IsMaximized, Is.True);
            Assert.That(loaded.HasCustomizedPins, Is.True);
            Assert.That(loaded.History, Is.EqualTo(new[] { "ze-help", "ze-snapshot", "ze-session" }));
            // R2-I4 + R3-M1: Unquoted pipe commands ("ze-help a|ze-clear" & "echo |ze-clear") must stay verbatim as Command.
            Assert.That(loaded.PinnedEntries.Select(p => p.Command), Is.EqualTo(new[] { "ze-snapshot", "ze-help \"a|b\"", "ze-help a|ze-clear", "echo |ze-clear" }));
            Assert.That(loaded.PinnedEntries[0].Label, Is.EqualTo("快照"));
            Assert.That(loaded.PinnedEntries[1].Label, Is.Empty);
            Assert.That(loaded.PinnedEntries[2].Label, Is.Empty);
            Assert.That(loaded.PinnedEntries[3].Label, Is.Empty);

            using var registry = new ConsoleRegistry();
            using var session = new ConsoleSession(registry, historyCapacity: 4);
            session.SeedHistory(loaded.History);
            Assert.That(session.GetHistory(), Is.EqualTo(new[] { "ze-help", "ze-snapshot", "ze-session" }));

            using var common = ConsoleCommonCommands.Register(session);
            await session.ExecuteLineAsync("ze-clear", Editor);
            Assert.That(session.GetHistory(), Is.EqualTo(new[] { "ze-help", "ze-snapshot", "ze-session", "ze-clear" }));
        }

        private sealed class SimpleMapFormatter : IConsoleValueFormatter
        {
            public string Format(object value)
            {
                if (value is Dictionary<string, object> dict)
                    return string.Join(", ", dict.Select(kv => kv.Key + "=" + kv.Value));
                return value?.ToString() ?? string.Empty;
            }
        }
    }
}
