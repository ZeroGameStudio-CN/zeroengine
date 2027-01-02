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

        [Test]
        public void SanitizeRichTextTags_StripsUnityMarkup_AndPreservesGenericsAndComparisons()
        {
            Assert.That(ConsoleVisualCatalogHelper.SanitizeRichTextTags("<color=#8888FF>[Scene] Loading</color>"),
                Is.EqualTo("[Scene] Loading"));
            Assert.That(ConsoleVisualCatalogHelper.SanitizeRichTextTags("<b>Warn</b><br/><size=12>Detail</size>"),
                Is.EqualTo("Warn Detail"));
            Assert.That(ConsoleVisualCatalogHelper.SanitizeRichTextTags("echo<int> List<string> List<Color> GetComponent<Material>() Resources.Load<Sprite>() <id>"),
                Is.EqualTo("echo<int> List<string> List<Color> GetComponent<Material>() Resources.Load<Sprite>() <id>"));
            Assert.That(ConsoleVisualCatalogHelper.SanitizeRichTextTags("if (x<i && i>0) return;"),
                Is.EqualTo("if (x<i && i>0) return;"));
            Assert.That(ConsoleVisualCatalogHelper.SanitizeRichTextTags("plain text"), Is.EqualTo("plain text"));
        }

        [Test]
        public void VisualCatalogHelper_ResolvesVerbPrefixedCommands_IntoSemanticChineseDomains()
        {
            var commands = new[]
            {
                new ConsoleCommand("pob.add.weapon", "pob-add-weapon", "pob", "切换武器"),
                new ConsoleCommand("pob.add.buff", "pob-add-buff", "pob", "添加 Buff"),
                new ConsoleCommand("pob.change.room", "pob-change-room", "pob", "切换房间"),
                new ConsoleCommand("pob.clear.ach", "pob-clear-all-achievements", "pob", "清空成就"),
                new ConsoleCommand("pob.open.panel", "pob-open-panel", "pob", "打开面板"),
                new ConsoleCommand("pob.max.talents", "pob-max-all-talents", "pob", "满级天赋")
            };

            var groups = ConsoleVisualCatalogHelper.FilterAndGroup(commands);
            var map = groups.ToDictionary(g => g.Key, g => g.DisplayName);
            Assert.That(map["economy"], Is.EqualTo("道具与经济"));
            Assert.That(map["battle"], Is.EqualTo("战斗调试"));
            Assert.That(map["scenario"], Is.EqualTo("场景与路线"));
            Assert.That(map["platform"], Is.EqualTo("平台与联机"));
            Assert.That(map["ui"], Is.EqualTo("界面与事件"));
            Assert.That(map["party"], Is.EqualTo("队伍与角色"));
            Assert.That(map.ContainsKey("add"), Is.False);
            Assert.That(map.ContainsKey("change"), Is.False);
            Assert.That(map.ContainsKey("clear"), Is.False);
        }

        [Test]
        public void FormatChipLabel_AndEllipsizeEnd_PreserveDistinguishingTails_AndSurrogatePairs()
        {
            var weapons = new[]
            {
                "Extraction_Weapon_Primary_Katana",
                "Extraction_Weapon_Primary_Rifle",
                "Extraction_Weapon_Primary_Pistol"
            };
            int prefix = ConsoleVisualCatalogHelper.ComputeCommonPrefixLength(weapons);
            Assert.That(prefix, Is.EqualTo("Extraction_Weapon_Primary_".Length));

            var formatted = weapons.Select(w => ConsoleVisualCatalogHelper.FormatChipLabel(w, prefix, 24)).ToArray();
            Assert.That(formatted.Distinct().Count(), Is.EqualTo(3), "Formatted chips must remain distinct.");
            Assert.That(formatted[0], Does.EndWith("Katana"));
            Assert.That(formatted[1], Does.EndWith("Rifle"));
            Assert.That(formatted[2], Does.EndWith("Pistol"));
            Assert.That(formatted.All(s => ConsoleVisualCatalogHelper.MeasureDisplayUnits(s) <= 24), Is.True);

            string ellipsized = ConsoleVisualCatalogHelper.EllipsizeEnd("pob-quest-reset-runtime-extra-long", 18);
            Assert.That(ellipsized, Does.EndWith("…"));
            Assert.That(ConsoleVisualCatalogHelper.MeasureDisplayUnits(ellipsized), Is.LessThanOrEqualTo(18));

            string emoji = ConsoleVisualCatalogHelper.EllipsizeEnd("😀🔥🚀测试命令", 6);
            Assert.That(emoji, Does.EndWith("…"));
            Assert.That(char.IsHighSurrogate(emoji[emoji.Length - 2]), Is.False, "Must never split UTF-16 surrogate pairs.");

            Assert.That(ConsoleVisualCatalogHelper.FormatChipLabel(null, 8, 12), Is.EqualTo(string.Empty));
            Assert.That(ConsoleVisualCatalogHelper.FormatChipLabel(string.Empty, 8, 12), Is.EqualTo(string.Empty));
            foreach (int tiny in new[] { 2, 4, 5 })
            {
                string tinyChip = ConsoleVisualCatalogHelper.FormatChipLabel("PrefixLong_SuperLongTail", 11, tiny);
                Assert.That(ConsoleVisualCatalogHelper.MeasureDisplayUnits(tinyChip), Is.LessThanOrEqualTo(tiny),
                    $"FormatChipLabel must respect tiny maxUnits={tiny}");
            }
        }

        [Test]
        public void HighlightMatchRichText_AndCompactSignature_CoverPrefixAcronymSubsequenceAndReadOnly()
        {
            Assert.That(ConsoleVisualCatalogHelper.HighlightMatchRichText("pob-stat-forge", "pob-st", "#80A8FF"),
                Is.EqualTo("<color=#80A8FF><b>pob-st</b></color>at-forge"));
            Assert.That(ConsoleVisualCatalogHelper.HighlightMatchRichText("pob-add-weapon", "paw", "#80A8FF"),
                Is.EqualTo("<color=#80A8FF><b>p</b></color>ob-<color=#80A8FF><b>a</b></color>dd-<color=#80A8FF><b>w</b></color>eapon"));
            Assert.That(ConsoleVisualCatalogHelper.HighlightMatchRichText("pob-add-stat", "pob-st", "#80A8FF"),
                Is.EqualTo("<color=#80A8FF><b>pob-</b></color>add-<color=#80A8FF><b>st</b></color>at"));
            Assert.That(ConsoleVisualCatalogHelper.HighlightMatchRichText("无敌测试命令", "无敌", "#80A8FF"),
                Is.EqualTo("<color=#80A8FF><b>无敌</b></color>测试命令"));
            Assert.That(ConsoleVisualCatalogHelper.HighlightMatchRichText("echo<int>", "echo", "#80A8FF"),
                Is.EqualTo("<color=#80A8FF><b>echo</b></color>‹int›"));

            var readOnlyCmd = ConsoleCommand.Create("ze.snap", "ze-snapshot", "ze", "Snapshot", ConsoleCommandEffect.ReadOnly);
            Assert.That(ConsoleVisualCatalogHelper.FormatCompactSignature(readOnlyCmd), Is.EqualTo("只读"));

            var paramCmd = new ConsoleCommand("pob.ach", "pob-unlock-achievement", "pob", "Unlock",
                new[]
                {
                    new ConsoleParameter("id", typeof(string)),
                    new ConsoleParameter("force", typeof(bool), optional: true, defaultValue: false)
                });
            Assert.That(ConsoleVisualCatalogHelper.FormatCompactSignature(paramCmd), Is.EqualTo("<id> [force]"));
        }
    }
}
