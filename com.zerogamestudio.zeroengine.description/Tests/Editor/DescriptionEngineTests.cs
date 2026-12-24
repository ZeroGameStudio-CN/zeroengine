using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace ZeroEngine.Description.Tests
{
    public sealed class DescriptionEngineTests
    {
        private sealed class DictionaryNamespaceHandler : ISemanticNamespaceHandler
        {
            private readonly Dictionary<string, SemanticReferenceResolution> _entries;

            public DictionaryNamespaceHandler(string ns, Dictionary<string, SemanticReferenceResolution> entries)
            {
                Namespace = ns;
                _entries = new Dictionary<string, SemanticReferenceResolution>(entries, StringComparer.OrdinalIgnoreCase);
            }

            public string Namespace { get; }

            public bool TryResolve(SemanticRef reference, IDescriptionResolveContext context, out SemanticReferenceResolution resolution)
            {
                return _entries.TryGetValue(reference.Id, out resolution);
            }
        }

        private sealed class SampleLegacyAdapter : ILegacySyntaxAdapter
        {
            public bool TryMatch(string template, int offset, out int consumedLength, out MessageSegment segment)
            {
                consumedLength = 0;
                segment = default;
                if (template[offset] != '<') return false;
                int close = template.IndexOf('>', offset + 1);
                if (close <= offset + 1) return false;
                string inner = template.Substring(offset + 1, close - offset - 1);
                if (inner.StartsWith("buff=", StringComparison.Ordinal))
                {
                    consumedLength = close - offset + 1;
                    segment = new MessageSegment(new SemanticRef("buff", inner.Substring(5)), offset, consumedLength);
                    return true;
                }
                if (inner == "BLEED")
                {
                    consumedLength = close - offset + 1;
                    segment = new MessageSegment(new SemanticRef("term", "BLEED"), offset, consumedLength);
                    return true;
                }
                return false;
            }
        }

        private static DescriptionRegistry CreateSampleRegistry()
        {
            var reg = new DescriptionRegistry();
            reg.RegisterLegacyAdapter(new SampleLegacyAdapter());
            reg.RegisterAlias("term", "BLEED", new SemanticRef("buff", "Bleed"));

            reg.RegisterNamespace(new DictionaryNamespaceHandler("buff", new Dictionary<string, SemanticReferenceResolution>
            {
                ["Bleed"] = new SemanticReferenceResolution(
                    new SemanticRef("buff", "Bleed"),
                    "流血",
                    "semantic.debuff",
                    "每 {value:buff.tick} 秒造成 {value:buff.dmg} 点 {damage:Bleed}，持续 {value:buff.duration} 秒。"),
                ["SubA"] = new SemanticReferenceResolution(
                    new SemanticRef("buff", "SubA"),
                    "子状态A",
                    "semantic.buff",
                    "触发 {buff:SubB}。"),
                ["SubB"] = new SemanticReferenceResolution(
                    new SemanticRef("buff", "SubB"),
                    "子状态B",
                    "semantic.mechanic",
                    "循环引用 {buff:SubA}。"),
            }));

            reg.RegisterNamespace(new DictionaryNamespaceHandler("damage", new Dictionary<string, SemanticReferenceResolution>
            {
                ["Bleed"] = new SemanticReferenceResolution(
                    new SemanticRef("damage", "Bleed"),
                    "流血伤害",
                    "semantic.damage.bleed",
                    "受攻击力加成，仅受一半护甲减免。",
                    expandInGlossary: true,
                    expandNestedRefs: false),
            }));

            reg.RegisterValueSlot(new ValueSlotDescriptor(
                "buff.duration",
                ResolvedValueType.Float,
                (ctx, _) => ResolvedValue.KnownNumber(5.0, ResolvedValueType.Float, "秒", tone: ValueTone.Modified),
                unit: "秒",
                dependencies: new[] { new DependencyKey("stats", "player") },
                allowInExternalMods: true));

            reg.RegisterValueSlot(new ValueSlotDescriptor(
                "buff.tick",
                ResolvedValueType.Float,
                (ctx, _) => ResolvedValue.KnownNumber(0.5, ResolvedValueType.Float),
                allowInExternalMods: true));

            reg.RegisterValueSlot(new ValueSlotDescriptor(
                "buff.dmg",
                ResolvedValueType.Int,
                (ctx, _) => ctx.Mode == ProjectionMode.Definition
                    ? ResolvedValue.Missing("10 + 20% 攻击力")
                    : ResolvedValue.KnownNumber(18, ResolvedValueType.Int, tone: ValueTone.Positive),
                allowInExternalMods: false));

            return reg;
        }

        [Test]
        public void CompileAndResolve_LegacyAliasAndModernSyntax_ShareCanonicalIdentityAndTransitiveGlossary()
        {
            var reg = CreateSampleRegistry();
            var engine = new DescriptionEngine(reg);
            var ctx = new DescriptionResolveContext { LocaleCode = "zh-CN", Mode = ProjectionMode.Preview };

            var plan = engine.Compile("命中施加 <BLEED> 并刷新 <buff=Bleed> 与 {buff:Bleed}。");
            Assert.That(plan.HasErrors, Is.False);
            Assert.That(plan.SemanticRefs.Count, Is.EqualTo(3));
            Assert.That(plan.SemanticRefs.All(r => r.CanonicalKey == "buff:Bleed"), Is.True);

            var resolved = engine.Resolve(plan, ctx);
            Assert.That(resolved.Glossary.Count, Is.EqualTo(2));
            Assert.That(resolved.Glossary[0].Reference.CanonicalKey, Is.EqualTo("buff:Bleed"));
            Assert.That(resolved.Glossary[1].Reference.CanonicalKey, Is.EqualTo("damage:Bleed"));
            Assert.That(resolved.Glossary[0].PlainDefinition, Does.Contain("18"));
            Assert.That(resolved.Glossary[0].PlainDefinition, Does.Contain("5秒"));
            Assert.That(resolved.Dependencies.Contains(new DependencyKey("stats", "player")), Is.True);
        }

        [Test]
        public void SurfaceTextOverride_PreservesInflectedRussianDisplayAndCanonicalGlossary()
        {
            var reg = CreateSampleRegistry();
            var engine = new DescriptionEngine(reg);
            var ctx = new DescriptionResolveContext { LocaleCode = "ru-RU", Mode = ProjectionMode.Preview };

            var plan = engine.Compile("При {buff:Bleed|text=кровотечении} цель получает урон.");
            Assert.That(plan.HasErrors, Is.False);

            var resolved = engine.Resolve(plan, ctx);
            string text = DescriptionEngine.FlattenSpans(resolved.Spans);
            Assert.That(text, Does.Contain("[кровотечении]"));
            Assert.That(resolved.Glossary.Count, Is.EqualTo(2));
            Assert.That(resolved.Glossary[0].Reference.CanonicalKey, Is.EqualTo("buff:Bleed"));
        }

        [Test]
        public void CyclicReferences_TerminateCleanlyWithWarningAndNoStackOverflow()
        {
            var reg = CreateSampleRegistry();
            var engine = new DescriptionEngine(reg, new DescriptionEngineOptions { MaxExpansionDepth = 4 });
            var ctx = new DescriptionResolveContext();

            var plan = engine.Compile("效果：{buff:SubA}");
            var resolved = engine.Resolve(plan, ctx);

            Assert.That(resolved.Glossary.Count, Is.EqualTo(2));
            Assert.That(resolved.Diagnostics.Any(d => d.Code == "cyclic-semantic-ref"), Is.True);
        }

        [Test]
        public void FourStateValueAvailability_DefinitionModeRendersFormulaFallbackNotZero()
        {
            var reg = CreateSampleRegistry();
            var engine = new DescriptionEngine(reg);
            var defCtx = new DescriptionResolveContext { Mode = ProjectionMode.Definition };

            var plan = engine.Compile("造成 {value:buff.dmg} 伤害");
            var resolved = engine.Resolve(plan, defCtx);
            Assert.That(DescriptionEngine.FlattenSpans(resolved.Spans), Is.EqualTo("造成 10 + 20% 攻击力 伤害"));
            Assert.That(resolved.Spans.First(s => s.Kind == InlineSpanKind.Value).Value.Value.Availability,
                Is.EqualTo(ValueAvailability.Missing));
        }

        [Test]
        public void ExternalModSchema_BlocksDisallowedSlotsAndUnsafeSurfaceText()
        {
            var reg = CreateSampleRegistry();
            var engine = new DescriptionEngine(reg);

            var badSurface = engine.Compile("Mod {buff:Bleed|text=<color=red>hack</color>}");
            Assert.That(badSurface.HasErrors, Is.True);
            Assert.That(badSurface.Diagnostics.Any(d => d.Code == "unsafe-surface-text"), Is.True);

            var modCtx = new DescriptionResolveContext { IsExternalModContent = true, Mode = ProjectionMode.Preview };
            var plan = engine.Compile("Mod {value:buff.duration} / {value:buff.dmg}");
            var resolved = engine.Resolve(plan, modCtx);
            Assert.That(resolved.Diagnostics.Any(d => d.Code == "mod-disallowed-slot"), Is.True);
            Assert.That(DescriptionEngine.FlattenSpans(resolved.Spans), Does.Contain("5秒"));
            Assert.That(DescriptionEngine.FlattenSpans(resolved.Spans), Does.Contain("?"));
        }

        [Test]
        public void CrossLocaleValidator_AllowsInflectionsAndWordOrder_CatchesMissingDuplicatePlaceholders()
        {
            var reg = CreateSampleRegistry();
            var issues = DescriptionTemplateValidator.ValidateEntryAcrossLocales(
                "Card.BleedTest",
                "施加 {0} 层 {buff:Bleed}，再次施加 {0} 层。",
                new Dictionary<string, string>
                {
                    ["ru-RU"] = "Накладывает {0} зарядов {buff:Bleed|text=кровотечения} и ещё {0}.",
                    ["de-DE"] = "Verursacht {0} Stapel {buff:Bleed}.", // Missing second {0}!
                    ["fr-FR"] = "Inflige {0} et {0} de {buff:UnknownId}." // Unknown ID + missing Bleed!
                },
                reg);

            Assert.That(issues.Any(i => i.Source.Contains("ru-RU")), Is.False, "Valid Russian inflection must pass.");
            Assert.That(issues.Any(i => i.Source.Contains("de-DE") && i.Code == "missing-value-slot"), Is.True);
            Assert.That(issues.Any(i => i.Source.Contains("fr-FR") && i.Code == "unknown-semantic-id"), Is.True);
            Assert.That(issues.Any(i => i.Source.Contains("fr-FR") && i.Code == "missing-semantic-ref"), Is.True);
        }

        [Test]
        public void PresentationPolicy_SummaryLazilySkipsGlossaryWhilePreservingCanExpand()
        {
            var reg = CreateSampleRegistry();
            var engine = new DescriptionEngine(reg);
            var ctx = new DescriptionResolveContext { Mode = ProjectionMode.Preview };
            var summaryPolicy = DescriptionPresentationPolicy.CreateActionRoguelikeSummary();

            var plan = engine.Compile("命中施加 {buff:Bleed}。");
            var resolved = engine.Resolve(plan, ctx, summaryPolicy);

            Assert.That(resolved.Glossary, Is.Empty, "Folded summary policy must lazily skip glossary compilation.");
            Assert.That(resolved.HasExpandableReferences, Is.True, "CanExpand signal must survive lazy skip.");

            var doc = engine.Compose(new DescriptionComposeInput
            {
                Header = new DescriptionHeader("Test"),
                Summary = resolved
            }, summaryPolicy);
            Assert.That(doc.CanExpand, Is.True);

            var proj = DescriptionViewProjection.Apply(doc, summaryPolicy);
            Assert.That(proj.CanExpand, Is.True);
            Assert.That(proj.Glossary, Is.Empty);
        }

        [Test]
        public void ViewProjection_FiltersChipsSalienceAndMissingFallbackAcrossPresets()
        {
            var doc = new DescriptionDocument(
                new DescriptionHeader("Test Weapon"),
                new[]
                {
                    new DescriptionChip("scaling", "ATK", "攻击加成", "semantic.scaling.attack", ChipVisualState.Normal, priority: 0),
                    new DescriptionChip("damage", "Physical", "物理", "semantic.damage.physical", ChipVisualState.Normal, priority: 0),
                    new DescriptionChip("build-tag", "bleed", "流血构筑", "semantic.tag", ChipVisualState.Highlighted, priority: 0),
                    new DescriptionChip("build-tag", "unmatched", "未匹配", "semantic.tag", ChipVisualState.Normal, priority: 1),
                    new DescriptionChip("risk", "SelfHarm", "自伤风险", "semantic.risk", ChipVisualState.Warning, priority: 0),
                },
                new[] { new InlineSpan(InlineSpanKind.Plain, "Summary") },
                new[]
                {
                    new DescriptionSection("key-diff", SectionVisibility.Expanded, "关键差异", rows: new[] { new DescriptionRow("精准蓄力", "218") }, categoryId: SectionCategoryIds.KeyDifference),
                    new DescriptionSection("build-sources", SectionVisibility.Expanded, "构筑来源", rows: new[] { new DescriptionRow("流血", "血刃") }, categoryId: SectionCategoryIds.BuildSources),
                },
                new[]
                {
                    new GlossaryEntry(new SemanticRef("buff", "Bleed"), "流血", "semantic.debuff", new[] { new InlineSpan(InlineSpanKind.Plain, "DoT") }, "DoT", salience: GlossarySalience.KeyMechanic, depth: 1),
                    new GlossaryEntry(new SemanticRef("damage", "Physical"), "物理", "semantic.damage.physical", new[] { new InlineSpan(InlineSpanKind.Plain, "Armor") }, "Armor", salience: GlossarySalience.BasicReference, depth: 1),
                },
                DependencySet.Empty,
                Array.Empty<DescriptionDiagnostic>());

            // 1. POB ActionRoguelike Pure Default Detail: InlineText, no Damage chip, no unmatched BuildTag, Risk preserved, BasicReference [Physical] hidden, zero breakdown sections (glossary only!)
            var pobProj = DescriptionViewProjection.Apply(doc, DescriptionPresentationPolicy.CreateActionRoguelikeDetail());
            Assert.That(pobProj.InlineMetaLine, Is.EqualTo("攻击加成 · 流血构筑"));
            Assert.That(pobProj.MandatoryWarningChips.Count, Is.EqualTo(1));
            Assert.That(pobProj.Chips.Any(c => c.GroupId == "damage"), Is.False);
            Assert.That(pobProj.Chips.Any(c => c.Id == "unmatched"), Is.False);
            Assert.That(pobProj.Sections, Is.Empty, "Pure Action-Roguelike default suppresses attack breakdown sections.");
            Assert.That(pobProj.Glossary.Select(g => g.Reference.CanonicalKey), Is.EquivalentTo(new[] { "buff:Bleed" }));

            // 1b. Optional ActionRoguelike Detailed Numbers: keeps restrained InlineText + adds concise key-diff section
            var detailNumProj = DescriptionViewProjection.Apply(doc, DescriptionPresentationPolicy.CreateActionRoguelikeDetailedNumbers());
            Assert.That(detailNumProj.InlineMetaLine, Is.EqualTo("攻击加成 · 流血构筑"));
            Assert.That(detailNumProj.Sections.Select(s => s.SectionId), Is.EquivalentTo(new[] { "key-diff" }));
            Assert.That(detailNumProj.Glossary.Select(g => g.Reference.CanonicalKey), Is.EquivalentTo(new[] { "buff:Bleed" }));

            // 2. Loot ARPG Full: FullPills, all chips, BuildSources & [Physical] visible
            var lootProj = DescriptionViewProjection.Apply(doc, DescriptionPresentationPolicy.CreateLootArpgFull());
            Assert.That(lootProj.Policy.ChipDisplayMode, Is.EqualTo(ChipDisplayModeIds.FullPills));
            Assert.That(lootProj.Chips.Count, Is.EqualTo(5));
            Assert.That(lootProj.Sections.Any(s => s.SectionId == "build-sources"), Is.True);
            Assert.That(lootProj.Glossary.Count, Is.EqualTo(2));

            // 3. Missing value fallback discipline: Dash mode suppresses formula leakage
            var missing = ResolvedValue.Missing("10 + 20% ATK");
            Assert.That(missing.FormatDisplay(null, null, NumberDisplayModeIds.LiveOnly, MissingValueFallbackIds.Dash), Is.EqualTo("—"));
            Assert.That(missing.FormatDisplay(null, null, NumberDisplayModeIds.Formula, MissingValueFallbackIds.Formula), Is.EqualTo("10 + 20% ATK"));
        }

        [Test]
        public void LegacyCompatibleSchema_PreservesUnknownTagsUnboundPlaceholdersEscapedBracesAndNoParse()
        {
            var reg = CreateSampleRegistry();
            reg.RegisterLegacyAdapter(new BareTagAdapter());
            var engine = new DescriptionEngine(reg);
            var ctx = new DescriptionResolveContext { LocaleCode = "zh-CN", Mode = ProjectionMode.Preview };

            string input = "Keep <UnknownTag>, {0}, {amount}, {...}, {{keep}}, }, <noparse><BLEED></noparse>, resolve <BLEED>!";
            var plan = engine.Compile(input, MessageSchema.LegacyCompatible);
            Assert.That(plan.HasErrors, Is.False);

            var resolved = engine.Resolve(plan, ctx);
            string flat = DescriptionEngine.FlattenSpans(resolved.Spans);
            Assert.That(flat, Is.EqualTo("Keep <UnknownTag>, {0}, {amount}, {...}, {{keep}}, }, <noparse><BLEED></noparse>, resolve [流血]!"));
            Assert.That(resolved.Glossary.Select(g => g.Reference.CanonicalKey), Does.Contain("buff:Bleed"));
        }

        private sealed class BareTagAdapter : ILegacySyntaxAdapter
        {
            public bool TryMatch(string template, int offset, out int consumedLength, out MessageSegment segment)
            {
                consumedLength = 0;
                segment = default;
                if (template[offset] != '<') return false;
                int close = template.IndexOf('>', offset + 1);
                if (close <= offset + 1) return false;
                string inner = template.Substring(offset + 1, close - offset - 1);
                if (inner.IndexOf(' ') >= 0 || inner.StartsWith("/", StringComparison.Ordinal)) return false;
                consumedLength = close - offset + 1;
                segment = new MessageSegment(new SemanticRef("term", inner), offset, consumedLength);
                return true;
            }
        }

        [Test]
        public void NestedGlossaryExpansion_IsOrderIndependentAtMaxDepth_AndCollectsCanonicalReferences()
        {
            var reg = new DescriptionRegistry();
            reg.RegisterLegacyAdapter(new SampleLegacyAdapter());
            reg.RegisterAlias("term", "BLEED", new SemanticRef("buff", "Root"));
            reg.RegisterNamespace(new DictionaryNamespaceHandler("buff", new Dictionary<string, SemanticReferenceResolution>
            {
                ["Root"] = new SemanticReferenceResolution(new SemanticRef("buff", "Root"), "根", "semantic.buff", "引用 {buff:Jack}"),
                ["Jack"] = new SemanticReferenceResolution(new SemanticRef("buff", "Jack"), "中层", "semantic.buff", "引用 {buff:Gamma}"),
                ["Gamma"] = new SemanticReferenceResolution(new SemanticRef("buff", "Gamma"), "叶", "semantic.mechanic", "最终说明")
            }));

            var engine = new DescriptionEngine(reg, new DescriptionEngineOptions { MaxExpansionDepth = 2 });
            var ctx = new DescriptionResolveContext();

            // Order 1: <Root><Jack> — Jack first encountered at depth 1 (cannot expand Gamma), then at depth 0 (MUST expand Gamma!)
            var resRootFirst = engine.Resolve(engine.Compile("{buff:Root} 与 {buff:Jack}"), ctx);
            // Order 2: <Jack><Root> — Jack first encountered at depth 0
            var resJackFirst = engine.Resolve(engine.Compile("{buff:Jack} 与 {buff:Root}"), ctx);

            Assert.That(resRootFirst.Glossary.Select(g => g.Reference.CanonicalKey),
                Is.EquivalentTo(new[] { "buff:Root", "buff:Jack", "buff:Gamma" }));
            Assert.That(resJackFirst.Glossary.Select(g => g.Reference.CanonicalKey),
                Is.EquivalentTo(new[] { "buff:Root", "buff:Jack", "buff:Gamma" }));

            // CollectCanonicalReferences traverses aliases + nested definitions cleanly
            var collected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            engine.CollectCanonicalReferences("触发 <BLEED>", "buff", collected, ctx, maxDepth: 3);
            Assert.That(collected, Is.EquivalentTo(new[] { "Root", "Jack", "Gamma" }));

            // F13: Re-encountering Jack at top-level depth must update Jack.Depth from 2 -> 1 in-place
            // so re-projecting the document with MaxGlossaryDepth = 1 still retains Jack!
            var jackEntry = resRootFirst.Glossary.First(g => g.Reference.CanonicalKey == "buff:Jack");
            Assert.That(jackEntry.Depth, Is.EqualTo(1), "Shallower re-encounter must update GlossaryEntry.Depth in-place.");
            var doc = engine.Compose(new DescriptionComposeInput { Summary = resRootFirst });
            var shallowProj = DescriptionViewProjection.Apply(doc, new DescriptionPresentationPolicy(
                policyId: "shallow-test",
                tier: DescriptionTier.Detail,
                includeGlossary: true,
                maxGlossaryEntries: 6,
                maxGlossaryDepth: 1));
            Assert.That(shallowProj.Glossary.Select(g => g.Reference.CanonicalKey),
                Is.EquivalentTo(new[] { "buff:Root", "buff:Jack" }));
        }

        [Test]
        public void CollectCanonicalReferences_IsOrderIndependentAcrossDeepThenShallowChainAndCycles()
        {
            var reg = new DescriptionRegistry();
            reg.RegisterNamespace(new DictionaryNamespaceHandler("buff", new Dictionary<string, SemanticReferenceResolution>
            {
                ["A"] = new SemanticReferenceResolution(new SemanticRef("buff", "A"), "A", "semantic.buff", "{buff:B}"),
                ["B"] = new SemanticReferenceResolution(new SemanticRef("buff", "B"), "B", "semantic.buff", "{buff:C}"),
                ["C"] = new SemanticReferenceResolution(new SemanticRef("buff", "C"), "C", "semantic.buff", "{buff:D}"),
                ["D"] = new SemanticReferenceResolution(new SemanticRef("buff", "D"), "D", "semantic.buff", "{buff:E}"),
                ["E"] = new SemanticReferenceResolution(new SemanticRef("buff", "E"), "E", "semantic.buff", "{buff:A}")
            }));

            var engine = new DescriptionEngine(reg);
            var ctx = new DescriptionResolveContext();

            // F05: D first hit at depth=3 (maxDepth=3) then hit at depth=0 -> MUST still collect E!
            var orderDeepThenShallow = new List<string>();
            engine.CollectCanonicalReferences("{buff:A} {buff:D}", "buff", orderDeepThenShallow, ctx, maxDepth: 3);
            var orderShallowThenDeep = new List<string>();
            engine.CollectCanonicalReferences("{buff:D} {buff:A}", "buff", orderShallowThenDeep, ctx, maxDepth: 3);

            Assert.That(orderDeepThenShallow, Is.EqualTo(new[] { "A", "B", "C", "D", "E" }));
            Assert.That(orderShallowThenDeep, Is.EqualTo(new[] { "A", "B", "C", "D", "E" }));
        }

        [Test]
        public void LegacyCompatibleMode_PreservesRawTokenForRegisteredUnboundSlot()
        {
            var reg = new DescriptionRegistry();
            reg.RegisterValueSlot(new ValueSlotDescriptor(
                "buff.duration",
                ResolvedValueType.Float,
                (c, _) => c.TryGetContextObject<double>("buff.dur", out var secs)
                    ? ResolvedValue.KnownNumber(secs, ResolvedValueType.Float, "s")
                    : ResolvedValue.UnboundSlot("Missing buff.dur")));

            var engine = new DescriptionEngine(reg);
            var unboundCtx = new DescriptionResolveContext();

            // F09: Generic LegacyCompatible parsing without bound object preserves raw placeholder verbatim
            var legacyRes = engine.Resolve(engine.Compile("持续 {buff.duration} 和 {amount}", MessageSchema.LegacyCompatible), unboundCtx);
            Assert.That(DescriptionEngine.FlattenSpans(legacyRes.Spans), Is.EqualTo("持续 {buff.duration} 和 {amount}"));

            // Default schema still formats unbound slot as Missing ("—")
            var defaultRes = engine.Resolve(engine.Compile("持续 {buff.duration}"), unboundCtx);
            Assert.That(DescriptionEngine.FlattenSpans(defaultRes.Spans), Is.EqualTo("持续 —"));

            // Bound context resolves cleanly in both schemas
            var boundCtx = new DescriptionResolveContext().SetObject("buff.dur", 5.0);
            var boundLegacy = engine.Resolve(engine.Compile("持续 {buff.duration}", MessageSchema.LegacyCompatible), boundCtx);
            Assert.That(DescriptionEngine.FlattenSpans(boundLegacy.Spans), Is.EqualTo("持续 5s"));
        }

        [Test]
        public void NestedSemanticReference_UsesIsolatedChildScopeWithoutLeakingParentValues()
        {
            var reg = new DescriptionRegistry();
            reg.RegisterNamespace(new DictionaryNamespaceHandler("buff", new Dictionary<string, SemanticReferenceResolution>
            {
                ["Child"] = new SemanticReferenceResolution(
                    new SemanticRef("buff", "Child"),
                    "子状态",
                    "semantic.buff",
                    "持续 {value:buff.duration}",
                    childContextFactory: parent => DescriptionResolveContext.CreateChildScopeFrom(parent)
                        .SetObject("buff.durationValue", 8.0))
            }));
            reg.RegisterValueSlot(new ValueSlotDescriptor(
                "buff.duration",
                ResolvedValueType.Float,
                (c, _) => c.TryGetContextObject<double>("buff.durationValue", out var secs)
                    ? ResolvedValue.KnownNumber(secs, ResolvedValueType.Float, "s")
                    : ResolvedValue.Missing()));

            var engine = new DescriptionEngine(reg);
            var parentCtx = new DescriptionResolveContext();
            parentCtx.SetValue("buff.duration", ResolvedValue.KnownNumber(3.0, ResolvedValueType.Float, "s"));

            var resolved = engine.Resolve(engine.Compile("父状态 {value:buff.duration} 触发 {buff:Child}"), parentCtx);
            Assert.That(DescriptionEngine.FlattenSpans(resolved.Spans), Does.Contain("3s"));
            Assert.That(resolved.Glossary.Count, Is.EqualTo(1));
            Assert.That(resolved.Glossary[0].PlainDefinition, Is.EqualTo("持续 8s"),
                "Child Buff definition must read its own 8s duration, never leaking parent's 3s scoped value.");
        }

        [Test]
        public void FormatNumeric_HandlesInvalidFormatSafelyAndAvoidsDoublePercentScaling()
        {
            var reg = new DescriptionRegistry();
            reg.RegisterValueSlot(new ValueSlotDescriptor(
                "rate",
                ResolvedValueType.Percent,
                (_, __) => ResolvedValue.KnownNumber(0.5, ResolvedValueType.Percent)));

            var engine = new DescriptionEngine(reg);
            var ctx = new DescriptionResolveContext { PositionalArguments = new object[] { 42 } };

            // Invalid positional format {0:Q} and invalid slot format must NOT throw FormatException!
            var badRes = engine.Resolve(engine.Compile("A={0:Q} B={value:rate|fmt=Q}"), ctx);
            Assert.That(DescriptionEngine.FlattenSpans(badRes.Spans), Is.EqualTo("A=42 B=50%"));
            Assert.That(badRes.Diagnostics.Count(d => d.Code == "invalid-value-format"), Is.EqualTo(2));

            // Percent with P0 / P1 / 0% / escaped 0\% / quoted 0'%' / 0"%" must NEVER double-multiply by 100 or emit "%%"
            var pctRes = engine.Resolve(engine.Compile("P0={value:rate|fmt=P0} P1={value:rate|fmt=P1} Custom={value:rate|fmt=0%} Esc={value:rate|fmt=0\\%} Sq={value:rate|fmt=0'%'} Dq={value:rate|fmt=0\"%\"}"), ctx);
            Assert.That(DescriptionEngine.FlattenSpans(pctRes.Spans), Is.EqualTo("P0=50% P1=50.0% Custom=50% Esc=50% Sq=50% Dq=50%"));
            Assert.That(pctRes.Diagnostics.Any(d => d.Code == "invalid-value-format"), Is.False);
        }

        [Test]
        public void PlanCache_SkipsOversizedTruncatedTemplates()
        {
            var engine = new DescriptionEngine(new DescriptionRegistry());
            string huge = new string('A', MessageSchema.Default.MaxTemplateLength + 128);
            var plan = engine.Compile(huge);
            Assert.That(plan.HasErrors, Is.True);
            Assert.That(engine.CachedPlanCount, Is.EqualTo(0), "Oversized templates must not enter the plan cache.");

            // F16: Template exceeding MaxCachedTemplateChars (even if <= MaxTemplateLength) must bypass cache without evicting smaller entries
            var tinyCacheEngine = new DescriptionEngine(new DescriptionRegistry(), new DescriptionEngineOptions
            {
                MaxCachedPlans = 16,
                MaxCachedTemplateChars = 4
            });
            tinyCacheEngine.Compile("ok");
            Assert.That(tinyCacheEngine.CachedPlanCount, Is.EqualTo(1));
            tinyCacheEngine.Compile("abcde");
            tinyCacheEngine.Compile("abcde", MessageSchema.LegacyCompatible);
            Assert.That(tinyCacheEngine.CachedPlanCount, Is.EqualTo(1),
                "Templates larger than MaxCachedTemplateChars must bypass both caches without evicting existing cached plans.");
        }

        [Test]
        public void Round3Regressions_RowBudgetAlerts_NestedNoParse_FullBudgetShallowDepth_AndMixedPercentSections()
        {
            // I-R3-02: MaxRowsPerSection=8 must NEVER silently drop a 9th value.error or value.missing row!
            var rows = new List<DescriptionRow>();
            for (int i = 1; i <= 8; i++)
                rows.Add(new DescriptionRow($"Hit #{i}", $"{i * 10}", valueRole: "value.positive"));
            rows.Add(new DescriptionRow("Hit #9", "?", valueRole: "value.error"));
            var sec = new DescriptionSection("damage-breakdown", SectionVisibility.Expanded, "Breakdown", "semantic.mechanic", rows: rows, categoryId: SectionCategoryIds.ActionBreakdown);
            var doc = new DescriptionDocument(default, Array.Empty<DescriptionChip>(), Array.Empty<InlineSpan>(), new[] { sec }, Array.Empty<GlossaryEntry>(), DependencySet.Empty, Array.Empty<DescriptionDiagnostic>(), canExpand: true);
            var lootPolicy = DescriptionPresentationPolicy.CreateLootArpgFull();
            var proj = DescriptionViewProjection.Apply(doc, lootPolicy);
            Assert.That(proj.Sections.Count, Is.EqualTo(1));
            Assert.That(proj.Sections[0].Rows.Count, Is.EqualTo(8));
            Assert.That(proj.Sections[0].Rows.Any(r => r.Label == "Hit #9" && r.ValueRole == "value.error"), Is.True,
                "9th value.error row must survive MaxRowsPerSection=8 projection.");
            Assert.That(proj.Sections[0].Rows[7].Label, Is.EqualTo("Hit #9"), "Preserved row order must keep Hit #9 at the end.");

            // I-R3-05: Nested and multi-line <noparse> must remain verbatim in DescriptionCompiler
            var reg = new DescriptionRegistry();
            reg.RegisterNamespace(new DictionaryNamespaceHandler("term", new Dictionary<string, SemanticReferenceResolution>
            {
                ["X"] = new SemanticReferenceResolution(new SemanticRef("term", "X"), "ResolvedX", "semantic.mechanic", "def")
            }));
            var compilerEngine = new DescriptionEngine(reg);
            string nestedNoParse = "<noparse>outer <noparse>{term:X}</noparse>\r\n{term:X}</noparse> {term:X}";
            var npRes = compilerEngine.Resolve(compilerEngine.Compile(nestedNoParse, MessageSchema.LegacyCompatible), new DescriptionResolveContext());
            Assert.That(DescriptionEngine.FlattenSpans(npRes.Spans),
                Is.EqualTo("<noparse>outer <noparse>{term:X}</noparse>\r\n{term:X}</noparse> [ResolvedX]"));

            // M-R3-07: Full glossary budget still propagates shallower depth to existing descendants + Compose cross-message min depth
            var depthReg = new DescriptionRegistry();
            depthReg.RegisterNamespace(new DictionaryNamespaceHandler("term", new Dictionary<string, SemanticReferenceResolution>
            {
                ["A"] = new SemanticReferenceResolution(new SemanticRef("term", "A"), "A", "semantic.mechanic", "{term:B}"),
                ["B"] = new SemanticReferenceResolution(new SemanticRef("term", "B"), "B", "semantic.mechanic", "{term:C}"),
                ["C"] = new SemanticReferenceResolution(new SemanticRef("term", "C"), "C", "semantic.mechanic", "leaf")
            }));
            var cappedEngine = new DescriptionEngine(depthReg, new DescriptionEngineOptions { MaxExpansionDepth = 3, MaxGlossaryEntries = 3 });
            var abRes = cappedEngine.Resolve(cappedEngine.Compile("{term:A} {term:B}"), new DescriptionResolveContext());
            Assert.That(abRes.Glossary.Select(g => (g.Reference.Id, g.Depth)).ToArray(),
                Is.EqualTo(new[] { ("A", 1), ("B", 1), ("C", 2) }),
                "At full entry budget (3/3), re-encountering B at top level must still propagate depth 2 to existing C.");

            var onlyARes = cappedEngine.Resolve(cappedEngine.Compile("{term:A}"), new DescriptionResolveContext());
            var onlyBRes = cappedEngine.Resolve(cappedEngine.Compile("{term:B}"), new DescriptionResolveContext());
            var composed = cappedEngine.Compose(new DescriptionComposeInput
            {
                Summary = onlyARes,
                ExtraMessages = new[] { onlyBRes }
            });
            Assert.That(composed.Glossary.Select(g => (g.Reference.Id, g.Depth)).ToArray(),
                Is.EqualTo(new[] { ("A", 1), ("B", 1), ("C", 2) }),
                "Compose across Summary + ExtraMessages must preserve first-appearance order while updating to shallowest depth.");
            var depth2Proj = DescriptionViewProjection.Apply(composed, new DescriptionPresentationPolicy(
                policyId: "d2", tier: DescriptionTier.Detail, includeGlossary: true, maxGlossaryEntries: 3, maxGlossaryDepth: 2));
            Assert.That(depth2Proj.Glossary.Select(g => g.Reference.Id), Is.EqualTo(new[] { "A", "B", "C" }));

            // M-R3-08: Mixed custom percent format sections "0\\%;(0%)" and "0%;(0\\%)"
            var posPct = ResolvedValue.KnownNumber(0.25, ResolvedValueType.Percent);
            var negPct = ResolvedValue.KnownNumber(-0.25, ResolvedValueType.Percent);
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            Assert.That(posPct.FormatDisplay("0\\%;(0%)", ci), Is.EqualTo("25%"));
            Assert.That(negPct.FormatDisplay("0\\%;(0%)", ci), Is.EqualTo("(25%)"));
            Assert.That(posPct.FormatDisplay("0%;(0\\%)", ci), Is.EqualTo("25%"));
            Assert.That(negPct.FormatDisplay("0%;(0\\%)", ci), Is.EqualTo("(25%)"));
        }
    }
}
