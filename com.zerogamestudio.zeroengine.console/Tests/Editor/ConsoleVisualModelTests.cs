using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace ZeroEngine.Console.Tests
{
    public sealed class ConsoleVisualModelTests
    {
        [Test]
        public void QuickPanelRegistry_OrdersTabs_RejectsDuplicates_AndDisposesCleanly()
        {
            var registry = new ConsoleQuickPanelRegistry();
            Assert.That(registry.GetTabs(), Is.Empty);
            long rev0 = registry.Revision;

            var tabB = new ConsoleQuickTab("tab.battle", "战斗", order: 20);
            var tabA = new ConsoleQuickTab("tab.world", "世界", order: 10);
            using var lease = registry.RegisterTabs("p5", new[] { tabB, tabA });

            Assert.That(registry.Revision, Is.GreaterThan(rev0));
            Assert.That(registry.GetTabs().Select(t => t.Id), Is.EqualTo(new[] { "tab.world", "tab.battle" }));

            Assert.Throws<InvalidOperationException>(() =>
                registry.RegisterTab("other", new ConsoleQuickTab("tab.world", "重复", order: 5)));

            long rev1 = registry.Revision;
            lease.Dispose();
            Assert.That(registry.Revision, Is.GreaterThan(rev1));
            Assert.That(registry.GetTabs(), Is.Empty);
        }

        [Test]
        public void QuickSection_MergesStaticAndDynamicItems_AndIsolatesProviderExceptions()
        {
            var caller = new ConsoleCaller(ConsoleEnvironment.Editor);
            var okSection = new ConsoleQuickSection(
                "sec.ok",
                "传送",
                items: new[] { ConsoleQuickItem.Action("回城", "dev-world-tp 0 0 0") },
                dynamicItemsProvider: _ => new[] { ConsoleQuickItem.LiveReadout("位置", "(1, 2, 3)") });

            var resolved = okSection.ResolveItems(caller);
            Assert.That(resolved.Count, Is.EqualTo(2));
            Assert.That(resolved[0].Kind, Is.EqualTo(ConsoleQuickItemKind.Action));
            Assert.That(resolved[1].Kind, Is.EqualTo(ConsoleQuickItemKind.LiveReadout));

            var brokenSection = new ConsoleQuickSection(
                "sec.err",
                "异常隔离",
                dynamicItemsProvider: _ => throw new InvalidOperationException("boom"));
            var safeItems = brokenSection.ResolveItems(caller);
            Assert.That(safeItems.Count, Is.EqualTo(1));
            Assert.That(safeItems[0].Kind, Is.EqualTo(ConsoleQuickItemKind.LiveReadout));
            Assert.That(safeItems[0].Description, Does.Contain("boom"));
        }

        [Test]
        public void VisualCatalogHelper_GroupsByDomain_AndFiltersWithChineseOrAcronymQuery()
        {
            var commands = new[]
            {
                new ConsoleCommand("p5.world.tp", "dev-world-tp", "p5", "传送到指定世界坐标"),
                new ConsoleCommand("p5.battle.start", "dev-battle-start", "p5", "开启测试战斗"),
                new ConsoleCommand("p5.inv.add", "dev-inv-add", "p5", "向背包发放物品"),
                new ConsoleCommand("ze.help", "ze-help", "ze", "列出命令")
            };

            var allGroups = ConsoleVisualCatalogHelper.FilterAndGroup(commands);
            Assert.That(allGroups.Select(g => g.Key), Is.EqualTo(new[] { "world", "battle", "economy", "system" }));
            Assert.That(allGroups[0].DisplayName, Is.EqualTo("世界与传送"));
            Assert.That(allGroups[1].DisplayName, Is.EqualTo("战斗调试"));

            var filtered = ConsoleVisualCatalogHelper.FilterAndGroup(commands, "背包");
            Assert.That(filtered.Count, Is.EqualTo(1));
            Assert.That(filtered[0].Commands.Select(c => c.Name), Is.EqualTo(new[] { "dev-inv-add" }));

            var acronym = ConsoleVisualCatalogHelper.FilterAndGroup(commands, "dbs");
            Assert.That(acronym.Count, Is.EqualTo(1));
            Assert.That(acronym[0].Commands[0].Name, Is.EqualTo("dev-battle-start"));
        }

        [Test]
        public void TryBuildCommandLine_ValidatesRequired_QuotesSpaces_AndTrimsTrailingDefaults()
        {
            var cmd = new ConsoleCommand(
                "p5.demo.say",
                "dev-say",
                "p5",
                "Speak",
                new[]
                {
                    new ConsoleParameter("speaker", typeof(string)),
                    new ConsoleParameter("text", typeof(string)),
                    new ConsoleParameter("count", typeof(int), optional: true, defaultValue: 1),
                    new ConsoleParameter("loud", typeof(bool), optional: true, defaultValue: false)
                });

            Assert.That(ConsoleVisualCatalogHelper.TryBuildCommandLine(cmd, new[] { "", "hi" }, out _, out string err), Is.False);
            Assert.That(err, Does.Contain("speaker"));

            // Trailing defaults omitted, spaces quoted cleanly and round-trippable through ConsoleLexer.
            Assert.That(ConsoleVisualCatalogHelper.TryBuildCommandLine(cmd, new[] { "shen qing", "hello world", "1", "false" }, out string line, out _), Is.True);
            Assert.That(line, Is.EqualTo("dev-say \"shen qing\" \"hello world\""));
            Assert.That(ConsoleLexer.TryRead(line, out var tokens, out _), Is.True);
            Assert.That(tokens.Select(t => t.Text), Is.EqualTo(new[] { "dev-say", "shen qing", "hello world" }));

            // Non-default last optional keeps intermediate default value.
            Assert.That(ConsoleVisualCatalogHelper.TryBuildCommandLine(cmd, new[] { "hero", "go", "1", "true" }, out string fullLine, out _), Is.True);
            Assert.That(fullLine, Is.EqualTo("dev-say hero go 1 true"));
        }

        [Test]
        public void Preferences_ActiveViewMode_NormalizesAndClonesSafely()
        {
            var prefs = new ConsolePreferencesData { ActiveViewMode = (int)ConsoleViewMode.Quick };
            prefs.Normalize();
            Assert.That(prefs.ActiveViewMode, Is.EqualTo((int)ConsoleViewMode.Quick));
            Assert.That(prefs.Clone().ActiveViewMode, Is.EqualTo((int)ConsoleViewMode.Quick));

            prefs.ActiveViewMode = 99;
            prefs.Normalize();
            Assert.That(prefs.ActiveViewMode, Is.EqualTo((int)ConsoleViewMode.Terminal));
        }

        [Test]
        public void FormatArgumentToken_HardensGroupedAndSpecialTokensAgainstInjection()
        {
            Assert.That(ConsoleVisualCatalogHelper.FormatArgumentToken(string.Empty), Is.EqualTo("\"\""));
            Assert.That(ConsoleVisualCatalogHelper.FormatArgumentToken("simple_id"), Is.EqualTo("simple_id"));
            Assert.That(ConsoleVisualCatalogHelper.FormatArgumentToken("hello world"), Is.EqualTo("\"hello world\""));
            Assert.That(ConsoleVisualCatalogHelper.FormatArgumentToken("a\"b\\c"), Does.StartWith("\""));

            // Balanced single-token grouped vectors stay unquoted.
            Assert.That(ConsoleVisualCatalogHelper.FormatArgumentToken("(1, 2, 3)"), Is.EqualTo("(1, 2, 3)"));
            Assert.That(ConsoleVisualCatalogHelper.FormatArgumentToken("[10, 20]"), Is.EqualTo("[10, 20]"));

            // Multi-token grouped injection like "(1) (2)" or unbalanced "(1, 2" must be quoted to remain one token.
            string injected = ConsoleVisualCatalogHelper.FormatArgumentToken("(1) (2)");
            Assert.That(ConsoleLexer.TryRead("cmd " + injected, out var injectedTokens, out _), Is.True);
            Assert.That(injectedTokens.Count, Is.EqualTo(2));
            Assert.That(injectedTokens[1].Text, Is.EqualTo("(1) (2)"));

            string unbalanced = ConsoleVisualCatalogHelper.FormatArgumentToken("(1, 2");
            Assert.That(ConsoleLexer.TryRead("cmd " + unbalanced, out var unbalancedTokens, out _), Is.True);
            Assert.That(unbalancedTokens.Count, Is.EqualTo(2));
            Assert.That(unbalancedTokens[1].Text, Is.EqualTo("(1, 2"));

            // Spaceless unclosed group opener "(foo" must also be quoted so it cannot swallow following tokens.
            string spacelessOpener = ConsoleVisualCatalogHelper.FormatArgumentToken("(foo");
            Assert.That(ConsoleLexer.TryRead("cmd " + spacelessOpener + " nextArg", out var smuggleTokens, out _), Is.True);
            Assert.That(smuggleTokens.Count, Is.EqualTo(3));
            Assert.That(smuggleTokens[1].Text, Is.EqualTo("(foo"));
            Assert.That(smuggleTokens[2].Text, Is.EqualTo("nextArg"));

            // Variadic pass-through preserves multiple space-separated arguments.
            Assert.That(ConsoleVisualCatalogHelper.FormatArgumentToken("a b c", isVariadic: true), Is.EqualTo("a b c"));
        }

        [Test]
        public void QuickPanelRegistry_RejectsDuplicateIdsWithinSameBatch_AndLeavesStateUnchanged()
        {
            var registry = new ConsoleQuickPanelRegistry();
            long revBefore = registry.Revision;
            Assert.Throws<InvalidOperationException>(() => registry.RegisterTabs("p5", new[]
            {
                new ConsoleQuickTab("dup", "A", order: 1),
                new ConsoleQuickTab("DUP", "B", order: 2)
            }));
            Assert.That(registry.Revision, Is.EqualTo(revBefore));
            Assert.That(registry.GetTabs(), Is.Empty);
        }
    }
}
