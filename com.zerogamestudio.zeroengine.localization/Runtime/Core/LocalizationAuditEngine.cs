using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ZeroEngine.Localization
{
    public enum LocalizationAuditSeverity { Info = 0, Warning = 1, Error = 2 }
    public enum LocalizationTableRole { General = 0, UiLabel = 1, GameplayDescription = 2, Dialogue = 3, GlossarySource = 4, NarrativeLore = 5, SystemMessage = 6 }

    public static class LocalizationAuditGateId
    {
        public const string SourceRuntimeDrift = "gate.source-runtime-drift";
        public const string LiteralEscape = "gate.literal-escape";
        public const string Completeness = "gate.completeness";
        public const string RequiredKeyContract = "gate.required-key-contract";
        public const string GlossaryConsistency = "gate.glossary-consistency";
        public const string PlaceholderAndSemantic = "gate.placeholder-semantic";
        public const string LinguisticQuality = "gate.linguistic-quality";
        public const string UiLengthBudget = "gate.ui-length-budget";
        public const string DialogueMenuFallback = "gate.dialogue-menu-fallback";
        public const string FontCoverage = "gate.font-coverage";
        public const string SourceGovernance = "gate.source-governance";
        public const string StyleAndDeAi = "gate.style-deai";
    }

    public sealed class LocalizationAuditAllowlistEntry
    {
        public LocalizationAuditAllowlistEntry(string gateId, string tableId = "*", string entryKey = "*", string locale = "*", string reason = null)
        { GateId = (gateId ?? "*").Trim(); TableId = OrStar(tableId); EntryKey = OrStar(entryKey); Locale = OrStar(locale); Reason = reason ?? ""; }
        public string GateId { get; } public string TableId { get; } public string EntryKey { get; } public string Locale { get; } public string Reason { get; }
        public bool Matches(string g, string t, string k, string l) => Eq(GateId, g) && Eq(TableId, t) && Eq(EntryKey, k) && Eq(Locale, l);
        private static string OrStar(string s) => string.IsNullOrWhiteSpace(s) ? "*" : s.Trim();
        private static bool Eq(string p, string v) => p == "*" || string.Equals(p, v ?? "", StringComparison.OrdinalIgnoreCase);
    }

    public sealed class LocalizationTableAuditSpec
    {
        public LocalizationTableAuditSpec(string tableId, LocalizationTableRole role = LocalizationTableRole.General, int maxUiLabelChars = 28, double maxUiExpansionRatio = 2.2)
        { TableId = (tableId ?? "").Trim(); Role = role; MaxUiLabelChars = maxUiLabelChars; MaxUiExpansionRatio = maxUiExpansionRatio; }
        public string TableId { get; } public LocalizationTableRole Role { get; } public int MaxUiLabelChars { get; } public double MaxUiExpansionRatio { get; }
    }

    public sealed class LocalizationAuditManifest
    {
        public string ReferenceLocale { get; set; } = "zh-CN";
        public List<string> ReleaseLocales { get; set; } = new List<string>();
        public List<LocalizationTableAuditSpec> Tables { get; set; } = new List<LocalizationTableAuditSpec>();
        public List<LocKey> RequiredKeys { get; set; } = new List<LocKey>();
        public List<LocalizationAuditAllowlistEntry> Allowlist { get; set; } = new List<LocalizationAuditAllowlistEntry>();
        public HashSet<string> EnabledGates { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IsGateEnabled(string gateId) => EnabledGates == null || EnabledGates.Count == 0 || EnabledGates.Contains(gateId);
        public bool IsAllowlisted(string gateId, string tableId, string key, string locale) => Allowlist != null && Allowlist.Any(a => a.Matches(gateId, tableId, key, locale));
        public LocalizationTableAuditSpec FindTableSpec(string tableId) => Tables?.FirstOrDefault(s => string.Equals(s.TableId, tableId, StringComparison.OrdinalIgnoreCase));
    }

    public sealed class LocalizationAuditFinding
    {
        public LocalizationAuditFinding(LocalizationAuditSeverity severity, string gateId, string ruleCode, string tableId, string entryKey, string locale, string message)
        { Severity = severity; GateId = gateId ?? ""; RuleCode = ruleCode ?? ""; TableId = tableId ?? ""; EntryKey = entryKey ?? ""; Locale = locale ?? ""; Message = message ?? ""; }
        public LocalizationAuditSeverity Severity { get; } public string GateId { get; } public string RuleCode { get; }
        public string TableId { get; } public string EntryKey { get; } public string Locale { get; } public string Message { get; }
        public override string ToString() => $"[{Severity}][{GateId}:{RuleCode}] {TableId}/{EntryKey} [{Locale}] {Message}";
    }

    public readonly struct LocalizationAuditCoverage
    {
        public LocalizationAuditCoverage(int tablesAudited, int keysAudited, int dialogueNodesAudited, int sourceFilesAudited, int glossaryTermsLoaded, int glossaryAnchorsChecked)
        {
            TablesAudited = tablesAudited; KeysAudited = keysAudited; DialogueNodesAudited = dialogueNodesAudited;
            SourceFilesAudited = sourceFilesAudited; GlossaryTermsLoaded = glossaryTermsLoaded; GlossaryAnchorsChecked = glossaryAnchorsChecked;
        }
        public int TablesAudited { get; }
        public int KeysAudited { get; }
        public int DialogueNodesAudited { get; }
        public int SourceFilesAudited { get; }
        public int GlossaryTermsLoaded { get; }
        public int GlossaryAnchorsChecked { get; }
    }

    public sealed class LocalizationAuditReport
    {
        public LocalizationAuditReport(IReadOnlyList<LocalizationAuditFinding> findings, LocalizationAuditCoverage coverage = default)
        {
            Findings = findings ?? Array.Empty<LocalizationAuditFinding>();
            Coverage = coverage;
            var byGate = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Findings)
            {
                if (f.Severity == LocalizationAuditSeverity.Error) ErrorCount++;
                else if (f.Severity == LocalizationAuditSeverity.Warning) WarningCount++;
                else InfoCount++;
                byGate[f.GateId] = byGate.TryGetValue(f.GateId, out int p) ? p + 1 : 1;
            }
            CountsByGate = byGate;
        }
        public IReadOnlyList<LocalizationAuditFinding> Findings { get; }
        public LocalizationAuditCoverage Coverage { get; }
        public int ErrorCount { get; } public int WarningCount { get; } public int InfoCount { get; }
        public bool HasBlockingErrors => ErrorCount > 0;
        public IReadOnlyDictionary<string, int> CountsByGate { get; }

        public string ToJson(bool indented = true) => LocalizationJsonCodec.Serialize(new Dictionary<string, object>
        {
            ["schemaVersion"] = 2, ["errorCount"] = ErrorCount, ["warningCount"] = WarningCount, ["infoCount"] = InfoCount,
            ["coverage"] = new Dictionary<string, object>
            {
                ["tablesAudited"] = Coverage.TablesAudited, ["keysAudited"] = Coverage.KeysAudited,
                ["dialogueNodesAudited"] = Coverage.DialogueNodesAudited, ["sourceFilesAudited"] = Coverage.SourceFilesAudited,
                ["glossaryTermsLoaded"] = Coverage.GlossaryTermsLoaded, ["glossaryAnchorsChecked"] = Coverage.GlossaryAnchorsChecked
            },
            ["countsByGate"] = CountsByGate.ToDictionary(p => p.Key, p => (object)p.Value),
            ["findings"] = Findings.Select(f => (object)new Dictionary<string, object> { ["severity"] = f.Severity.ToString(), ["gate"] = f.GateId, ["code"] = f.RuleCode, ["table"] = f.TableId, ["key"] = f.EntryKey, ["locale"] = f.Locale, ["message"] = f.Message }).ToList()
        }, indented);

        public string ToMarkdownSummary(int maxFindings = 50)
        {
            var sb = new StringBuilder(512).AppendLine($"# Localization Audit Report\n\n- **Errors**: {ErrorCount}\n- **Warnings**: {WarningCount}\n- **Info**: {InfoCount}\n");
            if (CountsByGate.Count > 0) { sb.AppendLine("| Gate | Findings |\n| --- | ---: |"); foreach (var p in CountsByGate) sb.AppendLine($"| `{p.Key}` | {p.Value} |"); sb.AppendLine(); }
            foreach (var f in Findings.Take(Math.Max(0, maxFindings))) sb.AppendLine("- " + f);
            if (Findings.Count > maxFindings) sb.AppendLine($"- ... ({Findings.Count - maxFindings} more omitted)");
            return sb.ToString();
        }
    }

    public interface ILocalizationEntryValidator { void ValidateEntry(string tableId, string entryKey, LocalizationTableRole role, string referenceLocale, string referenceText, IReadOnlyDictionary<string, string> translationsByLocale, ICollection<LocalizationAuditFinding> findings); }
    public interface IDialogueAuditSource { string SourceName { get; } IEnumerable<DialogueAuditNode> EnumerateNodes(); }
    public interface IFontCoverageAuditSource { void ValidateFontCoverage(IReadOnlyDictionary<string, IReadOnlyList<string>> textsByLocale, ICollection<LocalizationAuditFinding> findings); }
    public interface ILocalizationAuditRule { string GateId { get; } void Evaluate(LocalizationAuditContext context); }
    public readonly struct SourceGovernanceFile { public SourceGovernanceFile(string path, string content) { Path = path ?? ""; Content = content ?? ""; } public string Path { get; } public string Content { get; } }

    public sealed class DialogueAuditNode
    {
        public DialogueAuditNode(string conversationId, string entryId, bool isPlayerNode, string defaultMenuText, string defaultDialogueText, IReadOnlyDictionary<string, string> localizedMenuText, IReadOnlyDictionary<string, string> localizedDialogueText)
        { ConversationId = conversationId ?? ""; EntryId = entryId ?? ""; IsPlayerNode = isPlayerNode; DefaultMenuText = defaultMenuText ?? ""; DefaultDialogueText = defaultDialogueText ?? ""; LocalizedMenuText = localizedMenuText ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); LocalizedDialogueText = localizedDialogueText ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); }
        public string ConversationId { get; } public string EntryId { get; } public bool IsPlayerNode { get; }
        public string DefaultMenuText { get; } public string DefaultDialogueText { get; }
        public IReadOnlyDictionary<string, string> LocalizedMenuText { get; } public IReadOnlyDictionary<string, string> LocalizedDialogueText { get; }
    }

    public sealed class LocalizationAuditInput
    {
        public ILocalizationCatalog SourceCatalog { get; set; }
        public ILocalizationCatalog RuntimeCatalog { get; set; }
        public LocalizationGlossary Glossary { get; set; }
        public LocaleRegistry Registry { get; set; }
        public IReadOnlyList<ILocalizationEntryValidator> EntryValidators { get; set; }
        public IReadOnlyList<IDialogueAuditSource> DialogueSources { get; set; }
        public IFontCoverageAuditSource FontCoverageSource { get; set; }
        public IReadOnlyList<SourceGovernanceFile> SourceFiles { get; set; }
        public IReadOnlyList<string> UntrackedSourceTables { get; set; }
        public IReadOnlyList<string> UntrackedRuntimeTables { get; set; }
        public LocalizationStyleGuide StyleGuide { get; set; }
        public IReadOnlyList<ILocalizationAuditRule> ExtraRules { get; set; }
    }

    public sealed class LocalizationAuditContext
    {
        public LocalizationAuditContext(LocalizationAuditManifest manifest, LocalizationAuditInput input, ILocalizationCatalog activeCatalog, IReadOnlyList<string> releaseLocales, LocaleRegistry registry, ICollection<LocalizationAuditFinding> findings)
        {
            Manifest = manifest; Input = input; ActiveCatalog = activeCatalog; ReleaseLocales = releaseLocales; Registry = registry; Findings = findings;
            TextsByLocale = releaseLocales.ToDictionary(l => l, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        }
        public LocalizationAuditManifest Manifest { get; } public LocalizationAuditInput Input { get; }
        public ILocalizationCatalog ActiveCatalog { get; } public IReadOnlyList<string> ReleaseLocales { get; }
        public LocaleRegistry Registry { get; } public ICollection<LocalizationAuditFinding> Findings { get; }
        public Dictionary<string, List<string>> TextsByLocale { get; }
        internal int TablesAuditedCount { get; private set; }
        internal int KeysAuditedCount { get; private set; }
        internal int DialogueNodesAuditedCount { get; private set; }
        internal int SourceFilesAuditedCount { get; private set; }
        internal int GlossaryTermsLoadedCount { get; private set; }
        internal int GlossaryAnchorsCheckedCount { get; private set; }

        internal void RecordTableAudited(int keyCount) { TablesAuditedCount++; KeysAuditedCount += keyCount; }
        internal void RecordDialogueNodeAudited() { DialogueNodesAuditedCount++; }
        internal void RecordSourceFileAudited() { SourceFilesAuditedCount++; }
        internal void RecordGlossaryCoverage(int termsLoaded, int anchorsChecked) { GlossaryTermsLoadedCount = termsLoaded; GlossaryAnchorsCheckedCount = anchorsChecked; }
        internal LocalizationAuditCoverage BuildCoverage() => new LocalizationAuditCoverage(TablesAuditedCount, KeysAuditedCount, DialogueNodesAuditedCount, SourceFilesAuditedCount, GlossaryTermsLoadedCount, GlossaryAnchorsCheckedCount);

        public void Emit(LocalizationAuditSeverity sev, string gateId, string code, string table, string key, string loc, string msg)
        { if (Manifest.IsGateEnabled(gateId) && !Manifest.IsAllowlisted(gateId, table, key, loc)) Findings.Add(new LocalizationAuditFinding(sev, gateId, code, table, key, loc, msg)); }
    }

    /// <summary>Composable 11-gate localization quality runner shared identically by Unity Editor and headless .NET CI.</summary>
    public static class LocalizationAuditRunner
    {
        private static readonly Regex SysLangRx = new Regex(@"\bApplication\.systemLanguage\b", RegexOptions.Compiled);
        private static readonly Regex ZhPrefixRx = new Regex(@"\.StartsWith\s*\(\s*""zh""\s*(?:,|\))", RegexOptions.Compiled);

        public static LocalizationAuditReport Run(LocalizationAuditManifest manifest, LocalizationAuditInput input)
        {
            manifest ??= new LocalizationAuditManifest(); input ??= new LocalizationAuditInput();
            var reg = input.Registry ?? LocaleRegistry.Default;
            var active = input.RuntimeCatalog ?? input.SourceCatalog;
            var locales = (manifest.ReleaseLocales.Count > 0 ? manifest.ReleaseLocales : (active?.SupportedLocales ?? input.SourceCatalog?.SupportedLocales ?? Array.Empty<string>())).Select(LocaleId.Normalize).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var findings = new List<LocalizationAuditFinding>();
            var ctx = new LocalizationAuditContext(manifest, input, active, locales, reg, findings);

            RunDrift(ctx);
            RunRequiredKeys(ctx);
            if (active != null) RunContent(ctx);
            if (manifest.IsGateEnabled(LocalizationAuditGateId.GlossaryConsistency) && input.Glossary != null) input.Glossary.Validate(ctx);
            RunDialogues(ctx);
            LocalizationStyleAuditEvaluator.Evaluate(ctx);
            RunFonts(ctx);
            RunSourceGov(ctx);
            if (input.ExtraRules != null) foreach (var r in input.ExtraRules) if (r != null && manifest.IsGateEnabled(r.GateId)) r.Evaluate(ctx);
            return new LocalizationAuditReport(findings, ctx.BuildCoverage());
        }

        private static void RunDrift(LocalizationAuditContext ctx)
        {
            if (!ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.SourceRuntimeDrift)) return;
            const string G = LocalizationAuditGateId.SourceRuntimeDrift;
            foreach (var cat in new[] { ctx.Input.SourceCatalog, ctx.Input.RuntimeCatalog }.Where(c => c != null))
                foreach (var tid in cat.TableIds)
                    if (cat.TryGetTable(tid, out var t) && t is ILocalizationDuplicateKeyProvider dp)
                        foreach (var d in dp.DuplicateKeys) ctx.Emit(LocalizationAuditSeverity.Error, G, "duplicate-key", tid, d.Key, "*", $"Duplicate key '{d.Key}' (rows {d.FirstRowIndex}, {d.DuplicateRowIndex}).");
            if (ctx.Input.UntrackedSourceTables != null) foreach (var p in ctx.Input.UntrackedSourceTables) ctx.Emit(LocalizationAuditSeverity.Error, G, "untracked-source-table", p, "*", "*", $"Untracked source CSV '{p}'.");
            if (ctx.Input.UntrackedRuntimeTables != null) foreach (var p in ctx.Input.UntrackedRuntimeTables) ctx.Emit(LocalizationAuditSeverity.Error, G, "untracked-runtime-table", p, "*", "*", $"Untracked runtime table '{p}'.");

            var sCat = ctx.Input.SourceCatalog; var rCat = ctx.Input.RuntimeCatalog;
            if (sCat == null || rCat == null) return;
            foreach (var tid in sCat.TableIds.Concat(rCat.TableIds).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                bool hasS = sCat.TryGetTable(tid, out var st), hasR = rCat.TryGetTable(tid, out var rt);
                if (hasS && !hasR) { ctx.Emit(LocalizationAuditSeverity.Error, G, "source-table-not-compiled", tid, "*", "*", $"Source table '{tid}' not compiled."); continue; }
                if (!hasS && hasR) { ctx.Emit(LocalizationAuditSeverity.Error, G, "runtime-table-without-source", tid, "*", "*", $"Runtime table '{tid}' has no CSV source."); continue; }
                var sKeys = new HashSet<string>(st.Keys, StringComparer.Ordinal); var rKeys = new HashSet<string>(rt.Keys, StringComparer.Ordinal);
                foreach (var k in sKeys.Where(k => !rKeys.Contains(k))) ctx.Emit(LocalizationAuditSeverity.Error, G, "source-only-key", tid, k, "*", $"Key '{k}' missing in runtime.");
                foreach (var k in rKeys.Where(k => !sKeys.Contains(k))) ctx.Emit(LocalizationAuditSeverity.Error, G, "runtime-only-key", tid, k, "*", $"Key '{k}' missing in CSV source.");
                foreach (var k in sKeys.Where(rKeys.Contains))
                    foreach (var loc in ctx.ReleaseLocales)
                    {
                        st.TryGetExact(k, loc, out string sv); rt.TryGetExact(k, loc, out string rv);
                        if (!string.Equals((sv ?? "").Replace("\r\n", "\n"), (rv ?? "").Replace("\r\n", "\n"), StringComparison.Ordinal))
                            ctx.Emit(LocalizationAuditSeverity.Error, G, "source-runtime-value-drift", tid, k, loc, $"Source/runtime drift for '{tid}/{k}' [{loc}].");
                    }
            }
        }

        private static void RunRequiredKeys(LocalizationAuditContext ctx)
        {
            if (ctx.ActiveCatalog == null || !ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.RequiredKeyContract)) return;
            foreach (var req in ctx.Manifest.RequiredKeys.Where(k => k.IsValid))
            {
                if (!ctx.ActiveCatalog.TryGetTable(req.TableId, out var tbl)) { ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.RequiredKeyContract, "required-table-missing", req.TableId, req.EntryKey, "*", $"Missing required table '{req.TableId}'."); continue; }
                foreach (var loc in ctx.ReleaseLocales)
                    if (!tbl.TryGetExact(req.EntryKey, loc, out string v) || string.IsNullOrWhiteSpace(v))
                        ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.RequiredKeyContract, "required-key-missing", req.TableId, req.EntryKey, loc, $"Required key '{req}' missing in [{loc}].");
            }
        }

        private static void RunContent(LocalizationAuditContext ctx)
        {
            string refLoc = LocaleId.Normalize(ctx.Manifest.ReferenceLocale);
            bool chkPh = ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.PlaceholderAndSemantic), chkLing = ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.LinguisticQuality), chkLen = ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.UiLengthBudget);

            foreach (var tid in ctx.ActiveCatalog.TableIds)
            {
                if (!ctx.ActiveCatalog.TryGetTable(tid, out var tbl)) continue;
                ctx.RecordTableAudited(tbl.Keys.Count);
                var spec = ctx.Manifest.FindTableSpec(tid);
                var role = spec?.Role ?? LocalizationTableRole.General; int maxUi = spec?.MaxUiLabelChars ?? 28; double maxRatio = spec?.MaxUiExpansionRatio ?? 2.2;

                foreach (var key in tbl.Keys)
                {
                    tbl.TryGetExact(key, refLoc, out string refText); refText ??= "";
                    bool refHas = !string.IsNullOrWhiteSpace(refText);
                    var refArgs = new HashSet<int>(); if (chkPh && refHas) LocalizationMessageFormatter.AnalyzeTemplate(refText, refArgs, new List<string>());
                    var transMap = new Dictionary<string, string>(ctx.ReleaseLocales.Count, StringComparer.OrdinalIgnoreCase);

                    foreach (var loc in ctx.ReleaseLocales)
                    {
                        tbl.TryGetExact(key, loc, out string cell); cell ??= "";
                        bool isRef = loc.Equals(refLoc, StringComparison.OrdinalIgnoreCase);
                        if (!isRef) transMap[loc] = cell;
                        if (cell.Length > 0 && ctx.TextsByLocale.TryGetValue(loc, out var b)) b.Add(cell);

                        if (LinguisticLinters.ContainsLiteralEscapeArtifact(cell, out string art)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LiteralEscape, "literal-escape-artifact", tid, key, loc, $"Contains literal escape '{art}'.");
                        if (refHas && string.IsNullOrWhiteSpace(cell)) { ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.Completeness, "empty-translation", tid, key, loc, $"Empty translation while [{refLoc}] has content."); continue; }
                        if (string.IsNullOrWhiteSpace(cell)) continue;

                        if (chkPh)
                        {
                            foreach (var rt in LinguisticLinters.FindUnbalancedRichTextTags(cell)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.PlaceholderAndSemantic, "unbalanced-richtext-tag", tid, key, loc, $"Malformed TMP markup: {rt}.");
                            var cellArgs = new HashSet<int>(); var fmtErrs = new List<string>();
                            LocalizationMessageFormatter.AnalyzeTemplate(cell, cellArgs, fmtErrs);
                            foreach (var fe in fmtErrs) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.PlaceholderAndSemantic, "format-syntax-error", tid, key, loc, $"Template syntax issue: {fe}.");
                            if (refArgs.Count > 0 && !isRef && !refArgs.SetEquals(cellArgs)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.PlaceholderAndSemantic, "placeholder-index-mismatch", tid, key, loc, $"Placeholders {{{string.Join(",", cellArgs.OrderBy(x => x))}}} differ from [{refLoc}] {{{string.Join(",", refArgs.OrderBy(x => x))}}}.");
                        }

                        var prof = ctx.Registry.GetProfileOrDefault(loc);
                        if (chkLing)
                        {
                            if (!prof.Typography.UsesFullWidthPunctuation && LinguisticLinters.ContainsCjkPunctuation(cell, out string p)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LinguisticQuality, "cjk-punctuation-in-non-cjk", tid, key, loc, $"Contains full-width CJK punctuation '{p}'.");
                            if (LinguisticLinters.ContainsUntranslatedCjkInNonCjk(cell, prof)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LinguisticQuality, "untranslated-cjk-leak", tid, key, loc, "Contains untranslated CJK ideographs.");
                            if (prof.Id.Script == LocaleScript.Hant) { var sc = LinguisticLinters.FindSimplifiedTokensInTraditionalChinese(cell); if (sc.Count > 0) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LinguisticQuality, "simplified-in-traditional-chinese", tid, key, loc, $"Simplified chars in zh-TW: {string.Join(", ", sc)}."); }
                            if (prof.Grammar.HasPostpositionBatchim)
                            {
                                foreach (var km in LinguisticLinters.FindKoreanBracketParticleMismatches(cell)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LinguisticQuality, "korean-batchim-mismatch", tid, key, loc, $"Korean particle mismatch: {km}.");
                                foreach (var kt in LinguisticLinters.FindKoreanHardcodedParticlesAfterTags(cell)) ctx.Emit(LocalizationAuditSeverity.Warning, LocalizationAuditGateId.LinguisticQuality, "korean-hardcoded-particle-after-tag", tid, key, loc, $"Hardcoded Korean particle '{kt}' after tag; prefer {{ko:...}}.");
                            }
                            if (prof.Grammar.HasFrenchElision) foreach (var fc in LinguisticLinters.FindFrenchElisionClashes(cell)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LinguisticQuality, "french-elision-clash", tid, key, loc, $"Un-elided French '{fc}'.");
                            foreach (var u in LinguisticLinters.FindUnfinishedPlaceholderTokens(cell, refText)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LinguisticQuality, "unfinished-placeholder-token", tid, key, loc, $"Unfinished placeholder '{u}'.");
                            foreach (var ob in LinguisticLinters.FindObliqueCaseInflectionRisks(cell, prof)) ctx.Emit(LocalizationAuditSeverity.Warning, LocalizationAuditGateId.LinguisticQuality, "oblique-case-inflection-risk", tid, key, loc, $"Preposition + bare tag '{ob}' risks case mismatch.");
                        }

                        if (chkLen && role == LocalizationTableRole.UiLabel && !isRef && refHas)
                        {
                            int cellLen = cell.Trim().Length, refLen = Math.Max(1, refText.Trim().Length);
                            if (cellLen > maxUi && cellLen / (double)refLen > maxRatio)
                                ctx.Emit(LocalizationAuditSeverity.Warning, LocalizationAuditGateId.UiLengthBudget, "ui-label-length-overflow", tid, key, loc, $"Short UI label ({cellLen} chars, {(cellLen / (double)refLen):0.0}x) exceeds budget ({maxUi}, {maxRatio:0.0}x).");
                        }
                    }

                    if (chkPh && ctx.Input.EntryValidators != null)
                        foreach (var v in ctx.Input.EntryValidators.Where(x => x != null))
                        { var tmp = new List<LocalizationAuditFinding>(); v.ValidateEntry(tid, key, role, refLoc, refText, transMap, tmp); foreach (var f in tmp) ctx.Emit(f.Severity, f.GateId, f.RuleCode, f.TableId, f.EntryKey, f.Locale, f.Message); }
                }
            }
        }

        private static void RunDialogues(LocalizationAuditContext ctx)
        {
            if (ctx.Input.DialogueSources == null) return;
            bool chkMenu = ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.DialogueMenuFallback);
            bool chkComp = ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.Completeness);
            bool chkLit = ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.LiteralEscape);
            bool chkLing = ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.LinguisticQuality);
            if (!chkMenu && !chkComp && !chkLit && !chkLing) return;

            string refLoc = LocaleId.Normalize(ctx.Manifest.ReferenceLocale);
            foreach (var src in ctx.Input.DialogueSources.Where(s => s != null))
            {
                string srcName = string.IsNullOrEmpty(src.SourceName) ? "Dialogue" : src.SourceName;
                foreach (var n in src.EnumerateNodes().Where(n => n != null))
                {
                    ctx.RecordDialogueNodeAudited();
                    bool hasMenu = !string.IsNullOrWhiteSpace(n.DefaultMenuText) && n.DefaultMenuText.Any(char.IsLetter);
                    bool hasBody = !string.IsNullOrWhiteSpace(n.DefaultDialogueText);
                    string nodeKey = $"{n.ConversationId}:{n.EntryId}";
                    foreach (var loc in ctx.ReleaseLocales)
                    {
                        if (loc.Equals(refLoc, StringComparison.OrdinalIgnoreCase)) continue;
                        var prof = ctx.Registry.GetProfileOrDefault(loc);

                        n.LocalizedMenuText.TryGetValue(loc, out string m);
                        if (chkMenu && hasMenu && string.IsNullOrWhiteSpace(m))
                        {
                            if (n.IsPlayerNode)
                                ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.DialogueMenuFallback, "dialogue-menu-fallback-to-default", srcName, nodeKey, loc, $"Empty MenuText in [{loc}] while Default is '{n.DefaultMenuText}'.");
                            else
                                ctx.Emit(LocalizationAuditSeverity.Warning, LocalizationAuditGateId.DialogueMenuFallback, "dialogue-nonplayer-menu-empty", srcName, nodeKey, loc, $"Non-player node has empty MenuText in [{loc}] while Default is '{n.DefaultMenuText}'.");
                        }

                        n.LocalizedDialogueText.TryGetValue(loc, out string d);
                        if (chkComp && hasBody && string.IsNullOrWhiteSpace(d))
                            ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.Completeness, "dialogue-body-empty", srcName, nodeKey, loc, $"Empty dialogue text in [{loc}] while [{refLoc}] has content.");

                        CheckDialogueTextQuality(ctx, chkLit, chkLing, prof, srcName, nodeKey, loc, n.DefaultDialogueText, d);
                        if (n.IsPlayerNode) CheckDialogueTextQuality(ctx, chkLit, chkLing, prof, srcName, nodeKey + "#menu", loc, n.DefaultMenuText, m);
                    }
                }
            }
        }

        private static void CheckDialogueTextQuality(LocalizationAuditContext ctx, bool chkLit, bool chkLing, LocaleProfile prof, string srcName, string nodeKey, string loc, string refText, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (chkLit && LinguisticLinters.ContainsLiteralEscapeArtifact(text, out string art))
                ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LiteralEscape, "dialogue-literal-escape", srcName, nodeKey, loc, $"Dialogue contains literal escape '{art}'.");
            if (!chkLing || prof == null) return;
            if (!prof.Typography.UsesFullWidthPunctuation && LinguisticLinters.ContainsCjkPunctuation(text, out string p))
                ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LinguisticQuality, "dialogue-cjk-punctuation-in-non-cjk", srcName, nodeKey, loc, $"Dialogue text contains full-width CJK punctuation '{p}'.");
            if (LinguisticLinters.ContainsUntranslatedCjkInNonCjk(text, prof))
                ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LinguisticQuality, "dialogue-untranslated-cjk", srcName, nodeKey, loc, "Dialogue text contains untranslated CJK ideographs.");
            if (prof.Id.Script == LocaleScript.Hant)
            {
                var sc = LinguisticLinters.FindSimplifiedTokensInTraditionalChinese(text);
                if (sc.Count > 0) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LinguisticQuality, "dialogue-simplified-in-traditional-chinese", srcName, nodeKey, loc, $"Dialogue zh-TW contains Simplified chars: {string.Join(", ", sc)}.");
            }
            foreach (var u in LinguisticLinters.FindUnfinishedPlaceholderTokens(text, refText))
                ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.LinguisticQuality, "dialogue-unfinished-placeholder", srcName, nodeKey, loc, $"Dialogue contains unfinished placeholder '{u}'.");
        }

        private static void RunFonts(LocalizationAuditContext ctx)
        {
            if (ctx.Input.FontCoverageSource == null || !ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.FontCoverage)) return;
            var tmp = new List<LocalizationAuditFinding>();
            ctx.Input.FontCoverageSource.ValidateFontCoverage(ctx.TextsByLocale.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.OrdinalIgnoreCase), tmp);
            foreach (var f in tmp) ctx.Emit(f.Severity, f.GateId, f.RuleCode, f.TableId, f.EntryKey, f.Locale, f.Message);
        }

        private static void RunSourceGov(LocalizationAuditContext ctx)
        {
            if (ctx.Input.SourceFiles == null || !ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.SourceGovernance)) return;
            foreach (var file in ctx.Input.SourceFiles.Where(f => !string.IsNullOrEmpty(f.Content)))
            {
                ctx.RecordSourceFileAudited();
                var lines = file.Content.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i];
                    if (ln.TrimStart().StartsWith("//", StringComparison.Ordinal) || ln.IndexOf("loc-audit-ignore", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    string key = "L" + (i + 1);
                    if (SysLangRx.IsMatch(ln)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.SourceGovernance, "direct-system-language-check", file.Path, key, "*", "Direct Application.systemLanguage check; use RuntimeLocalizationHub.DetectBootLocale.");
                    if (ZhPrefixRx.IsMatch(ln)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.SourceGovernance, "ambiguous-zh-prefix-check", file.Path, key, "*", "Ambiguous StartsWith(\"zh\") conflates zh-Hans/zh-Hant; use LocaleId.Script.");
                    if (ln.Contains("\"繁体中文\"")) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.SourceGovernance, "simplified-traditional-chinese-endonym", file.Path, key, "zh-TW", "Uses Simplified '繁体中文'; use '繁體中文' or LocaleRegistry.GetNativeName.");
                }
            }
        }
    }

    public static class LocalizationAuditManifestCodec
    {
        public static LocalizationAuditManifest FromJson(string json)
        {
            var m = new LocalizationAuditManifest();
            if (!(LocalizationJsonCodec.Parse(json) is Dictionary<string, object> r)) return m;
            if (r.TryGetValue("referenceLocale", out var rl) && rl != null) m.ReferenceLocale = rl.ToString();
            if (r.TryGetValue("releaseLocales", out var rls) && rls is List<object> l1) m.ReleaseLocales = l1.Where(x => x != null).Select(x => x.ToString()).ToList();
            if (r.TryGetValue("enabledGates", out var eg) && eg is List<object> l2) m.EnabledGates = new HashSet<string>(l2.Where(x => x != null).Select(x => x.ToString()), StringComparer.OrdinalIgnoreCase);
            if (r.TryGetValue("requiredKeys", out var rk) && rk is List<object> l3) foreach (var x in l3) if (LocKey.TryParse(x?.ToString(), out var k)) m.RequiredKeys.Add(k);
            if (r.TryGetValue("tables", out var tb) && tb is List<object> l4)
                foreach (Dictionary<string, object> o in l4.OfType<Dictionary<string, object>>())
                    m.Tables.Add(new LocalizationTableAuditSpec(S(o, "tableId"), Enum.TryParse(S(o, "role"), true, out LocalizationTableRole role) ? role : LocalizationTableRole.General, o.TryGetValue("maxUiLabelChars", out var mc) && mc != null ? Convert.ToInt32(mc, CultureInfo.InvariantCulture) : 28, o.TryGetValue("maxUiExpansionRatio", out var mr) && mr != null ? Convert.ToDouble(mr, CultureInfo.InvariantCulture) : 2.2));
            if (r.TryGetValue("allowlist", out var al) && al is List<object> l5)
                foreach (Dictionary<string, object> o in l5.OfType<Dictionary<string, object>>())
                    m.Allowlist.Add(new LocalizationAuditAllowlistEntry(S(o, "gate", "*"), S(o, "table", "*"), S(o, "key", "*"), S(o, "locale", "*"), S(o, "reason")));
            return m;
        }

        public static string ToJson(LocalizationAuditManifest m, bool indented = true) => LocalizationJsonCodec.Serialize(new Dictionary<string, object>
        {
            ["schemaVersion"] = 1, ["referenceLocale"] = m.ReferenceLocale,
            ["releaseLocales"] = m.ReleaseLocales.Cast<object>().ToList(), ["enabledGates"] = m.EnabledGates.Cast<object>().ToList(),
            ["requiredKeys"] = m.RequiredKeys.Select(k => (object)k.CanonicalId).ToList(),
            ["tables"] = m.Tables.Select(s => (object)new Dictionary<string, object> { ["tableId"] = s.TableId, ["role"] = s.Role.ToString(), ["maxUiLabelChars"] = s.MaxUiLabelChars, ["maxUiExpansionRatio"] = s.MaxUiExpansionRatio }).ToList(),
            ["allowlist"] = m.Allowlist.Select(a => (object)new Dictionary<string, object> { ["gate"] = a.GateId, ["table"] = a.TableId, ["key"] = a.EntryKey, ["locale"] = a.Locale, ["reason"] = a.Reason }).ToList()
        }, indented);

        private static string S(Dictionary<string, object> o, string k, string def = "") => o.TryGetValue(k, out var v) && v != null ? v.ToString() : def;
    }
}
