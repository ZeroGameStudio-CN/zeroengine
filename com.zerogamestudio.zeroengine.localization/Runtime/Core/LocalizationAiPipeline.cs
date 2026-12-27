using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ZeroEngine.Localization
{
    /// <summary>Dialogue node payload used by <see cref="LocalizationPromptPackCodec"/> to build context-aware translation/de-AI packs.</summary>
    public sealed class DialoguePromptNode
    {
        public DialoguePromptNode(
            string conversationId,
            string entryId,
            string fieldType,
            string actorId,
            string actorName,
            bool isPlayer,
            string referenceText,
            string currentTargetText,
            string listenerActorId = null,
            string listenerActorName = null)
        {
            ConversationId = conversationId ?? "";
            EntryId = entryId ?? "";
            FieldType = string.IsNullOrWhiteSpace(fieldType) ? "DialogueText" : fieldType.Trim();
            ActorId = actorId ?? "";
            ActorName = actorName ?? "";
            IsPlayer = isPlayer;
            ReferenceText = referenceText ?? "";
            CurrentTargetText = currentTargetText ?? "";
            ListenerActorId = listenerActorId ?? "";
            ListenerActorName = listenerActorName ?? "";
        }

        public string ConversationId { get; }
        public string EntryId { get; }
        public string FieldType { get; }
        public string ActorId { get; }
        public string ActorName { get; }
        public bool IsPlayer { get; }
        public string ReferenceText { get; }
        public string CurrentTargetText { get; }
        public string ListenerActorId { get; }
        public string ListenerActorName { get; }
    }

    public sealed class PromptPackGlossaryHit
    {
        public PromptPackGlossaryHit(string conceptId, string sourceCanonical, string targetCanonical, IReadOnlyList<string> allowed, IReadOnlyList<string> forbidden)
        {
            ConceptId = conceptId ?? ""; SourceCanonical = sourceCanonical ?? ""; TargetCanonical = targetCanonical ?? "";
            Allowed = allowed ?? Array.Empty<string>(); Forbidden = forbidden ?? Array.Empty<string>();
        }
        public string ConceptId { get; }
        public string SourceCanonical { get; }
        public string TargetCanonical { get; }
        public IReadOnlyList<string> Allowed { get; }
        public IReadOnlyList<string> Forbidden { get; }
    }

    /// <summary>Self-contained context-rich item exported to JSONL for two-pass AI translation &amp; native de-AI editing.</summary>
    public sealed class LocalizationPromptPackItem
    {
        public string Id { get; set; } = "";
        public string SourceKind { get; set; } = "table";
        public string TableOrConversation { get; set; } = "";
        public string EntryKey { get; set; } = "";
        public string FieldType { get; set; } = "";
        public LocalizationTableRole Role { get; set; } = LocalizationTableRole.General;
        public string ReferenceLocale { get; set; } = "zh-CN";
        public string TargetLocale { get; set; } = "en-US";
        public string ReferenceText { get; set; } = "";
        public string CurrentText { get; set; } = "";
        public string SourceHash { get; set; } = "";
        public string SpeakerSummary { get; set; } = "";
        public string ListenerSummary { get; set; } = "";
        public List<string> ContextBefore { get; set; } = new List<string>();
        public List<string> ContextAfter { get; set; } = new List<string>();
        public List<PromptPackGlossaryHit> MatchedGlossary { get; set; } = new List<PromptPackGlossaryHit>();
        public List<string> ProtectedTokens { get; set; } = new List<string>();
        public int? MaxUiChars { get; set; }
        public List<string> StyleFlags { get; set; } = new List<string>();
        public string ProjectTone { get; set; } = "";
        public string CategoryTone { get; set; } = "";
        public List<string> LocaleGuidelines { get; set; } = new List<string>();
    }

    /// <summary>Builds lossless JSONL prompt packs combining style bible, voice sheet, conversation window, matched glossary, and protected tokens.</summary>
    public static class LocalizationPromptPackCodec
    {
        private static readonly Regex TokenRx = new Regex(
            @"\{[0-9]+(?:[^}]*)\}|\{(?:plural|ko|fr):[^}]+\}|</?[a-zA-Z][\w=-]*(?:\s*=\s*[^<>]*)?>",
            RegexOptions.Compiled);

        public static List<string> ExtractProtectedTokens(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (Match m in TokenRx.Matches(text)) list.Add(m.Value);
            return list;
        }

        public static List<LocalizationPromptPackItem> BuildTablePromptPack(
            ILocalizationCatalog catalog,
            string targetLocale,
            LocalizationStyleGuide styleGuide = null,
            LocalizationGlossary glossary = null,
            LocalizationAuditManifest manifest = null,
            bool onlyFlaggedOrEmpty = false,
            IReadOnlyList<LocalizationAuditFinding> auditFindings = null,
            string onlyTableId = null,
            int contextWindow = 2)
        {
            var items = new List<LocalizationPromptPackItem>();
            if (catalog == null) return items;

            string loc = LocaleId.Normalize(targetLocale);
            string refLoc = LocaleId.Normalize(manifest?.ReferenceLocale ?? catalog.ReferenceLocale);
            if (string.IsNullOrEmpty(refLoc)) refLoc = "zh-CN";
            var guide = styleGuide ?? LocalizationStyleGuide.Default;
            var flagsByKey = IndexFindings(auditFindings, loc);

            foreach (var tid in catalog.TableIds)
            {
                if (!string.IsNullOrWhiteSpace(onlyTableId) && !tid.Equals(onlyTableId.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!catalog.TryGetTable(tid, out var tbl)) continue;
                var spec = manifest?.FindTableSpec(tid);
                var role = spec?.Role ?? LocalizationTableRole.General;
                int? maxUi = role == LocalizationTableRole.UiLabel ? (int?)(spec?.MaxUiLabelChars ?? 28) : null;

                var keys = tbl.Keys;
                for (int i = 0; i < keys.Count; i++)
                {
                    string key = keys[i];
                    tbl.TryGetExact(key, refLoc, out string refText);
                    if (string.IsNullOrWhiteSpace(refText)) continue;
                    tbl.TryGetExact(key, loc, out string curText);
                    curText ??= "";

                    string fid = tid + "/" + key;
                    flagsByKey.TryGetValue(fid, out var flags);
                    if (onlyFlaggedOrEmpty && !string.IsNullOrWhiteSpace(curText) && (flags == null || flags.Count == 0)) continue;

                    var item = new LocalizationPromptPackItem
                    {
                        Id = fid,
                        SourceKind = "table",
                        TableOrConversation = tid,
                        EntryKey = key,
                        Role = role,
                        ReferenceLocale = refLoc,
                        TargetLocale = loc,
                        ReferenceText = refText,
                        CurrentText = curText,
                        SourceHash = LocalizationSyncCodec.ComputeSourceHash(refText),
                        ProtectedTokens = ExtractProtectedTokens(refText),
                        MaxUiChars = maxUi,
                        MatchedGlossary = MatchGlossary(glossary, refText, refLoc, loc, isDialogue: false),
                        StyleFlags = flags != null ? new List<string>(flags) : new List<string>()
                    };
                    PopulateStyleHints(item, guide, role, loc);
                    if (contextWindow > 0)
                    {
                        for (int b = Math.Max(0, i - contextWindow); b < i; b++)
                            if (tbl.TryGetExact(keys[b], refLoc, out string bt) && !string.IsNullOrWhiteSpace(bt))
                                item.ContextBefore.Add($"{keys[b]}: {bt}");
                        for (int a = i + 1; a <= Math.Min(keys.Count - 1, i + contextWindow); a++)
                            if (tbl.TryGetExact(keys[a], refLoc, out string at) && !string.IsNullOrWhiteSpace(at))
                                item.ContextAfter.Add($"{keys[a]}: {at}");
                    }
                    items.Add(item);
                }
            }
            return items;
        }

        public static List<LocalizationPromptPackItem> BuildDialoguePromptPack(
            IReadOnlyList<DialoguePromptNode> nodes,
            string targetLocale,
            LocalizationStyleGuide styleGuide = null,
            LocalizationVoiceSheet voiceSheet = null,
            LocalizationGlossary glossary = null,
            string referenceLocale = "zh-CN",
            bool onlyFlaggedOrEmpty = false,
            IReadOnlyList<LocalizationAuditFinding> auditFindings = null,
            string onlyConversationPrefix = null,
            int contextWindow = 3)
        {
            var items = new List<LocalizationPromptPackItem>();
            if (nodes == null || nodes.Count == 0) return items;

            string loc = LocaleId.Normalize(targetLocale);
            string refLoc = LocaleId.Normalize(referenceLocale);
            var guide = styleGuide ?? LocalizationStyleGuide.Default;
            var voices = voiceSheet ?? LocalizationVoiceSheet.Empty;
            var flagsByKey = IndexFindings(auditFindings, loc);

            // Group by conversation to preserve exact turn order for context windows
            var byConv = new Dictionary<string, List<DialoguePromptNode>>(StringComparer.OrdinalIgnoreCase);
            var convOrder = new List<string>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n == null) continue;
                if (!byConv.TryGetValue(n.ConversationId, out var list)) { list = new List<DialoguePromptNode>(); byConv[n.ConversationId] = list; convOrder.Add(n.ConversationId); }
                list.Add(n);
            }

            foreach (var cid in convOrder)
            {
                if (!string.IsNullOrWhiteSpace(onlyConversationPrefix) && !cid.StartsWith(onlyConversationPrefix.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var list = byConv[cid];
                for (int i = 0; i < list.Count; i++)
                {
                    var n = list[i];
                    if (string.IsNullOrWhiteSpace(n.ReferenceText)) continue;
                    string nodeKey = $"{n.ConversationId}:{n.EntryId}" + (string.Equals(n.FieldType, "MenuText", StringComparison.OrdinalIgnoreCase) ? "#menu" : "");
                    string id = $"Dialogue/{nodeKey}";
                    flagsByKey.TryGetValue(nodeKey, out var flags);
                    if (flags == null) flagsByKey.TryGetValue("POBDialogueDatabase/" + nodeKey, out flags);
                    if (onlyFlaggedOrEmpty && !string.IsNullOrWhiteSpace(n.CurrentTargetText) && (flags == null || flags.Count == 0)) continue;

                    var item = new LocalizationPromptPackItem
                    {
                        Id = id,
                        SourceKind = "dialogue",
                        TableOrConversation = n.ConversationId,
                        EntryKey = n.EntryId,
                        FieldType = n.FieldType,
                        Role = LocalizationTableRole.Dialogue,
                        ReferenceLocale = refLoc,
                        TargetLocale = loc,
                        ReferenceText = n.ReferenceText,
                        CurrentText = n.CurrentTargetText,
                        SourceHash = LocalizationSyncCodec.ComputeSourceHash(n.ReferenceText),
                        ProtectedTokens = ExtractProtectedTokens(n.ReferenceText),
                        MatchedGlossary = MatchGlossary(glossary, n.ReferenceText, refLoc, loc, isDialogue: true),
                        StyleFlags = flags != null ? new List<string>(flags) : new List<string>(),
                        SpeakerSummary = FormatVoiceSummary(voices, n.ActorId, n.ActorName, loc),
                        ListenerSummary = FormatVoiceSummary(voices, n.ListenerActorId, n.ListenerActorName, loc)
                    };
                    PopulateStyleHints(item, guide, LocalizationTableRole.Dialogue, loc);
                    if (contextWindow > 0)
                    {
                        for (int b = Math.Max(0, i - contextWindow); b < i; b++)
                            item.ContextBefore.Add($"{list[b].ActorName}: {list[b].ReferenceText}");
                        for (int a = i + 1; a <= Math.Min(list.Count - 1, i + contextWindow); a++)
                            item.ContextAfter.Add($"{list[a].ActorName}: {list[a].ReferenceText}");
                    }
                    items.Add(item);
                }
            }
            return items;
        }

        public static string ToJsonLines(IReadOnlyList<LocalizationPromptPackItem> items)
        {
            if (items == null || items.Count == 0) return "";
            var sb = new StringBuilder(items.Count * 256);
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                var d = new Dictionary<string, object>
                {
                    ["id"] = it.Id,
                    ["sourceKind"] = it.SourceKind,
                    ["tableOrConversation"] = it.TableOrConversation,
                    ["entryKey"] = it.EntryKey,
                    ["fieldType"] = it.FieldType,
                    ["role"] = it.Role.ToString(),
                    ["referenceLocale"] = it.ReferenceLocale,
                    ["targetLocale"] = it.TargetLocale,
                    ["referenceText"] = it.ReferenceText,
                    ["currentText"] = it.CurrentText,
                    ["sourceHash"] = it.SourceHash,
                    ["speaker"] = it.SpeakerSummary,
                    ["listener"] = it.ListenerSummary,
                    ["contextBefore"] = it.ContextBefore.Cast<object>().ToList(),
                    ["contextAfter"] = it.ContextAfter.Cast<object>().ToList(),
                    ["protectedTokens"] = it.ProtectedTokens.Cast<object>().ToList(),
                    ["styleFlags"] = it.StyleFlags.Cast<object>().ToList(),
                    ["projectTone"] = it.ProjectTone,
                    ["categoryTone"] = it.CategoryTone,
                    ["localeGuidelines"] = it.LocaleGuidelines.Cast<object>().ToList(),
                    ["matchedGlossary"] = it.MatchedGlossary.Select(g => (object)new Dictionary<string, object>
                    {
                        ["conceptId"] = g.ConceptId,
                        ["source"] = g.SourceCanonical,
                        ["target"] = g.TargetCanonical,
                        ["allowed"] = g.Allowed.Cast<object>().ToList(),
                        ["forbidden"] = g.Forbidden.Cast<object>().ToList()
                    }).ToList()
                };
                if (it.MaxUiChars.HasValue) d["maxUiChars"] = it.MaxUiChars.Value;
                sb.AppendLine(LocalizationJsonCodec.Serialize(d, indented: false));
            }
            return sb.ToString();
        }

        public static List<LocalizationPromptPackItem> FromJsonLines(string jsonl)
        {
            var list = new List<LocalizationPromptPackItem>();
            if (string.IsNullOrWhiteSpace(jsonl)) return list;
            foreach (var rawLine in jsonl.Replace("\r\n", "\n").Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                if (!(LocalizationJsonCodec.Parse(line) is Dictionary<string, object> o)) continue;
                var item = new LocalizationPromptPackItem
                {
                    Id = S(o, "id"),
                    SourceKind = S(o, "sourceKind", "table"),
                    TableOrConversation = S(o, "tableOrConversation"),
                    EntryKey = S(o, "entryKey"),
                    FieldType = S(o, "fieldType"),
                    Role = Enum.TryParse(S(o, "role"), true, out LocalizationTableRole r) ? r : LocalizationTableRole.General,
                    ReferenceLocale = S(o, "referenceLocale", "zh-CN"),
                    TargetLocale = S(o, "targetLocale", "en-US"),
                    ReferenceText = S(o, "referenceText"),
                    CurrentText = S(o, "currentText"),
                    SourceHash = S(o, "sourceHash"),
                    SpeakerSummary = S(o, "speaker"),
                    ListenerSummary = S(o, "listener"),
                    ContextBefore = SL(o, "contextBefore"),
                    ContextAfter = SL(o, "contextAfter"),
                    ProtectedTokens = SL(o, "protectedTokens"),
                    StyleFlags = SL(o, "styleFlags"),
                    ProjectTone = S(o, "projectTone"),
                    CategoryTone = S(o, "categoryTone"),
                    LocaleGuidelines = SL(o, "localeGuidelines"),
                    MaxUiChars = o.TryGetValue("maxUiChars", out var mc) && mc != null ? (int?)Convert.ToInt32(mc, CultureInfo.InvariantCulture) : null
                };
                if (o.TryGetValue("matchedGlossary", out var mg) && mg is List<object> gl)
                    foreach (var go in gl.OfType<Dictionary<string, object>>())
                        item.MatchedGlossary.Add(new PromptPackGlossaryHit(S(go, "conceptId"), S(go, "source"), S(go, "target"), SL(go, "allowed"), SL(go, "forbidden")));
                list.Add(item);
            }
            return list;
        }

        private static Dictionary<string, List<string>> IndexFindings(IReadOnlyList<LocalizationAuditFinding> findings, string targetLocale)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (findings == null) return map;
            foreach (var f in findings)
            {
                if (f == null) continue;
                if (f.Locale != "*" && !LocaleId.Normalize(f.Locale).Equals(targetLocale, StringComparison.OrdinalIgnoreCase)) continue;
                string k1 = f.TableId + "/" + f.EntryKey;
                AddFlag(map, k1, $"{f.GateId}:{f.RuleCode}");
                AddFlag(map, f.EntryKey, $"{f.GateId}:{f.RuleCode}");
            }
            return map;
        }

        private static void AddFlag(Dictionary<string, List<string>> map, string key, string flag)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!map.TryGetValue(key, out var list)) { list = new List<string>(); map[key] = list; }
            if (!list.Contains(flag)) list.Add(flag);
        }

        private static List<PromptPackGlossaryHit> MatchGlossary(LocalizationGlossary glossary, string refText, string refLoc, string targetLoc, bool isDialogue)
        {
            var hits = new List<PromptPackGlossaryHit>();
            if (glossary == null || glossary.Count == 0 || string.IsNullOrWhiteSpace(refText)) return hits;
            foreach (var t in glossary.Terms)
            {
                if (isDialogue && !t.AppliesToDialogues) continue;
                if (!isDialogue && t.IsDialogueOnlyDomain) continue;
                if (!t.TryGetCanonical(refLoc, out string rc) || string.IsNullOrWhiteSpace(rc)) continue;
                if (refText.IndexOf(rc, StringComparison.OrdinalIgnoreCase) < 0) continue;
                t.TryGetCanonical(targetLoc, out string tc);
                hits.Add(new PromptPackGlossaryHit(t.ConceptId, rc, tc ?? "", t.GetAllowedVariants(targetLoc), t.GetForbiddenTerms(targetLoc)));
            }
            return hits;
        }

        private static void PopulateStyleHints(LocalizationPromptPackItem item, LocalizationStyleGuide guide, LocalizationTableRole role, string loc)
        {
            if (guide == null) return;
            item.ProjectTone = guide.ProjectTone;
            if (guide.TryGetCategoryRule(role, out var cat))
            {
                item.CategoryTone = cat.Tone;
                if (cat.MaxCharsHint.HasValue && !item.MaxUiChars.HasValue) item.MaxUiChars = cat.MaxCharsHint;
            }
            if (guide.TryGetLocaleRule(loc, out var lr))
            {
                if (!string.IsNullOrWhiteSpace(lr.Register)) item.LocaleGuidelines.Add("Register: " + lr.Register);
                item.LocaleGuidelines.AddRange(lr.Guidelines);
            }
        }

        private static string FormatVoiceSummary(LocalizationVoiceSheet sheet, string actorId, string actorName, string loc)
        {
            if (string.IsNullOrWhiteSpace(actorId) && string.IsNullOrWhiteSpace(actorName)) return "";
            if (!sheet.TryGetByIdOrName(actorId, actorName, out var v)) return string.IsNullOrWhiteSpace(actorName) ? actorId : actorName;
            var parts = new List<string> { v.ActorName.Length > 0 ? v.ActorName : v.ActorId };
            if (v.Archetype.Length > 0) parts.Add($"Archetype={v.Archetype}");
            if (loc.StartsWith("ja", StringComparison.OrdinalIgnoreCase))
            {
                if (v.RegisterJa.Length > 0) parts.Add($"jaRegister={v.RegisterJa}");
                if (v.SelfPronounJa.Length > 0) parts.Add($"self={v.SelfPronounJa}");
                if (v.SecondPersonJa.Length > 0) parts.Add($"you={v.SecondPersonJa}");
            }
            else if (loc.StartsWith("ko", StringComparison.OrdinalIgnoreCase))
            {
                if (v.RegisterKo.Length > 0) parts.Add($"koRegister={v.RegisterKo}");
            }
            else if (v.ToneEn.Length > 0)
            {
                parts.Add($"tone={v.ToneEn}");
            }
            if (v.Catchphrase.Length > 0) parts.Add($"catchphrase={v.Catchphrase}");
            if (v.AddressingRules.Length > 0) parts.Add($"addressing={v.AddressingRules}");
            if (v.ForbiddenWords.Count > 0) parts.Add($"forbid={string.Join("/", v.ForbiddenWords)}");
            return string.Join("; ", parts);
        }

        private static string S(Dictionary<string, object> o, string k, string def = "") => o.TryGetValue(k, out var v) && v != null ? v.ToString() : def;
        private static List<string> SL(Dictionary<string, object> o, string k) => o.TryGetValue(k, out var v) && v is List<object> l ? l.Where(x => x != null).Select(x => x.ToString()).ToList() : new List<string>();
    }

    /// <summary>Proposed change produced by the Translator + De-AI Critic two-pass workflow for human/automated acceptance.</summary>
    public sealed class LocalizationReviewDiffEntry
    {
        public string ItemId { get; set; } = "";
        public string TableOrConversation { get; set; } = "";
        public string EntryKey { get; set; } = "";
        public string FieldType { get; set; } = "";
        public string Locale { get; set; } = "";
        public string ReferenceText { get; set; } = "";
        public string SourceHash { get; set; } = "";
        public string OldText { get; set; } = "";
        public string NewText { get; set; } = "";
        public string ChangeTag { get; set; } = "de-ai";
        public string Rationale { get; set; } = "";
        public bool Approved { get; set; } = false;
    }

    public readonly struct LocalizationReviewApplyResult
    {
        public LocalizationReviewApplyResult(int appliedCount, int skippedUnapproved, int rejectedStaleHash, int rejectedBrokenTokens, IReadOnlyList<string> warnings)
        {
            AppliedCount = appliedCount; SkippedUnapproved = skippedUnapproved;
            RejectedStaleHash = rejectedStaleHash; RejectedBrokenTokens = rejectedBrokenTokens;
            Warnings = warnings ?? Array.Empty<string>();
        }
        public int AppliedCount { get; }
        public int SkippedUnapproved { get; }
        public int RejectedStaleHash { get; }
        public int RejectedBrokenTokens { get; }
        public IReadOnlyList<string> Warnings { get; }
    }

    /// <summary>Serializes, reviews, validates, and atomically applies two-pass AI localization diffs back into single-source tables.</summary>
    public static class LocalizationReviewDiffCodec
    {
        private static readonly string[] Header =
        {
            "ItemId", "TableOrConversation", "EntryKey", "FieldType", "Locale",
            "ReferenceText", "SourceHash", "OldText", "NewText", "ChangeTag", "Rationale", "Approved"
        };

        public static string ToCsv(IReadOnlyList<LocalizationReviewDiffEntry> entries)
        {
            var rows = new List<IReadOnlyList<string>> { Header };
            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    rows.Add(new[]
                    {
                        e.ItemId, e.TableOrConversation, e.EntryKey, e.FieldType, e.Locale,
                        e.ReferenceText, e.SourceHash, e.OldText, e.NewText, e.ChangeTag, e.Rationale,
                        e.Approved ? "true" : "false"
                    });
                }
            }
            return LocalizationCsvCodec.SerializeRows(rows);
        }

        public static List<LocalizationReviewDiffEntry> FromCsv(string csv)
        {
            var rows = LocalizationCsvCodec.ParseRows(csv);
            var list = new List<LocalizationReviewDiffEntry>();
            if (rows.Count < 2) return list;
            var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows[0].Length; i++)
                if (!string.IsNullOrWhiteSpace(rows[0][i])) col[rows[0][i].Trim()] = i;

            for (int r = 1; r < rows.Count; r++)
            {
                var row = rows[r];
                string key = Get(row, col, "EntryKey");
                if (key.Length == 0) continue;
                string app = Get(row, col, "Approved");
                list.Add(new LocalizationReviewDiffEntry
                {
                    ItemId = Get(row, col, "ItemId"),
                    TableOrConversation = Get(row, col, "TableOrConversation"),
                    EntryKey = key,
                    FieldType = Get(row, col, "FieldType"),
                    Locale = LocaleId.Normalize(Get(row, col, "Locale")),
                    ReferenceText = Get(row, col, "ReferenceText"),
                    SourceHash = Get(row, col, "SourceHash"),
                    OldText = Get(row, col, "OldText"),
                    NewText = Get(row, col, "NewText"),
                    ChangeTag = Get(row, col, "ChangeTag"),
                    Rationale = Get(row, col, "Rationale"),
                    Approved = app.Equals("true", StringComparison.OrdinalIgnoreCase) || app == "1" || app.Equals("yes", StringComparison.OrdinalIgnoreCase)
                });
            }
            return list;
        }

        public static string ToMarkdownReviewTable(IReadOnlyList<LocalizationReviewDiffEntry> entries, int maxRows = 100)
        {
            var sb = new StringBuilder(1024);
            sb.AppendLine("| ID | Locale | 原文 | 原译文 (Before) | 润色后 (After) | 改动标签 & 理由 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            if (entries != null)
            {
                int count = Math.Min(entries.Count, Math.Max(0, maxRows));
                for (int i = 0; i < count; i++)
                {
                    var e = entries[i];
                    sb.AppendLine($"| `{EscMd(e.ItemId)}` | `{e.Locale}` | {EscMd(e.ReferenceText)} | {EscMd(e.OldText)} | {EscMd(e.NewText)} | `{e.ChangeTag}` {EscMd(e.Rationale)} |");
                }
            }
            return sb.ToString();
        }

        public static InMemoryLocalizationTable ApplyApprovedDiffToTable(
            ILocalizationTableSnapshot baseTable,
            IReadOnlyList<LocalizationReviewDiffEntry> entries,
            string targetLocale,
            out LocalizationReviewApplyResult result,
            string referenceLocale = "zh-CN",
            bool requireApproved = true,
            bool verifySourceHash = true,
            bool validateProtectedTokens = true)
        {
            if (baseTable == null) throw new ArgumentNullException(nameof(baseTable));
            string loc = LocaleId.Normalize(targetLocale);
            string refLoc = LocaleId.Normalize(referenceLocale);

            var locales = baseTable.Locales.Select(LocaleId.Normalize).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!locales.Contains(loc, StringComparer.OrdinalIgnoreCase)) locales.Add(loc);

            var map = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var k in baseTable.Keys)
            {
                order.Add(k);
                var vals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in locales) if (baseTable.TryGetExact(k, l, out string v)) vals[l] = v ?? "";
                map[k] = vals;
            }

            int applied = 0, skippedUnapproved = 0, rejectedStale = 0, rejectedTokens = 0;
            var warnings = new List<string>();

            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (e == null || string.IsNullOrWhiteSpace(e.EntryKey)) continue;
                    if (!string.IsNullOrWhiteSpace(e.TableOrConversation) && !e.TableOrConversation.Equals(baseTable.TableId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrWhiteSpace(e.Locale) && !LocaleId.Normalize(e.Locale).Equals(loc, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!map.TryGetValue(e.EntryKey, out var vals)) continue;
                    if (requireApproved && !e.Approved) { skippedUnapproved++; continue; }
                    if (string.IsNullOrWhiteSpace(e.NewText)) { warnings.Add($"Skipped empty NewText for '{e.EntryKey}'."); continue; }

                    vals.TryGetValue(refLoc, out string liveRef);
                    liveRef ??= "";
                    if (verifySourceHash && !string.IsNullOrWhiteSpace(e.SourceHash) && !string.IsNullOrWhiteSpace(liveRef))
                    {
                        string liveHash = LocalizationSyncCodec.ComputeSourceHash(liveRef);
                        if (!string.Equals(e.SourceHash.Trim(), liveHash, StringComparison.OrdinalIgnoreCase))
                        {
                            rejectedStale++;
                            warnings.Add($"Rejected stale SourceHash for '{baseTable.TableId}/{e.EntryKey}' (diff={e.SourceHash}, live={liveHash}).");
                            continue;
                        }
                    }

                    if (validateProtectedTokens && !ProtectedTokensMatch(liveRef, e.NewText, out string tokenErr))
                    {
                        rejectedTokens++;
                        warnings.Add($"Rejected '{baseTable.TableId}/{e.EntryKey}' due to protected token mismatch: {tokenErr}");
                        continue;
                    }

                    string prev = vals.TryGetValue(loc, out string pv) ? pv : "";
                    if (!string.Equals(prev, e.NewText, StringComparison.Ordinal))
                    {
                        vals[loc] = e.NewText;
                        applied++;
                    }
                }
            }

            result = new LocalizationReviewApplyResult(applied, skippedUnapproved, rejectedStale, rejectedTokens, warnings);
            return new InMemoryLocalizationTable(baseTable.TableId, locales, order.Select(k => new LocalizationEntryRecord(k, map[k])).ToList());
        }

        private static bool ProtectedTokensMatch(string referenceText, string candidateText, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(referenceText)) return true;
            var refArgs = new HashSet<int>();
            LocalizationMessageFormatter.AnalyzeTemplate(referenceText, refArgs, new List<string>());
            var candArgs = new HashSet<int>();
            var fmtErrs = new List<string>();
            LocalizationMessageFormatter.AnalyzeTemplate(candidateText, candArgs, fmtErrs);
            if (fmtErrs.Count > 0) { error = string.Join("; ", fmtErrs); return false; }
            if (refArgs.Count > 0 && !refArgs.SetEquals(candArgs))
            {
                error = $"placeholders {{{string.Join(",", candArgs.OrderBy(x => x))}}} != {{{string.Join(",", refArgs.OrderBy(x => x))}}}";
                return false;
            }
            var unbalanced = LinguisticLinters.FindUnbalancedRichTextTags(candidateText);
            if (unbalanced.Count > 0) { error = string.Join("; ", unbalanced); return false; }
            if (LinguisticLinters.ContainsLiteralEscapeArtifact(candidateText, out string art))
            {
                error = $"literal escape '{art}'";
                return false;
            }
            return true;
        }

        private static string Get(string[] row, Dictionary<string, int> col, string name) =>
            col.TryGetValue(name, out int idx) && idx < row.Length && row[idx] != null ? row[idx] : "";

        private static string EscMd(string s) => (s ?? "").Replace("\r\n", "\n").Replace("\n", "<br>").Replace("|", "\\|");
    }
}
