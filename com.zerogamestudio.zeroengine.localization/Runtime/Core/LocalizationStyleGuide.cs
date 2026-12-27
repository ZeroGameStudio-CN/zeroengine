using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ZeroEngine.Localization
{
    /// <summary>Declarative style or de-AI lint rule evaluated by Gate 12 (<see cref="LocalizationAuditGateId.StyleAndDeAi"/>).</summary>
    public sealed class LocalizationStyleRule
    {
        private Regex _compiled;

        public LocalizationStyleRule(
            string ruleId,
            string locale,
            string pattern,
            LocalizationAuditSeverity severity = LocalizationAuditSeverity.Warning,
            string tag = "de-ai",
            string suggestion = null,
            string reason = null,
            bool ignoreCase = true,
            IReadOnlyList<LocalizationTableRole> appliesToRoles = null)
        {
            RuleId = (ruleId ?? "").Trim();
            Locale = string.IsNullOrWhiteSpace(locale) || locale.Trim() == "*" ? "*" : LocaleId.Normalize(locale);
            Pattern = pattern ?? "";
            Severity = severity;
            Tag = string.IsNullOrWhiteSpace(tag) ? "de-ai" : tag.Trim();
            Suggestion = suggestion ?? "";
            Reason = reason ?? "";
            IgnoreCase = ignoreCase;
            AppliesToRoles = appliesToRoles != null ? appliesToRoles.Distinct().ToArray() : Array.Empty<LocalizationTableRole>();
        }

        public string RuleId { get; }
        public string Locale { get; }
        public string Pattern { get; }
        public LocalizationAuditSeverity Severity { get; }
        public string Tag { get; }
        public string Suggestion { get; }
        public string Reason { get; }
        public bool IgnoreCase { get; }
        public IReadOnlyList<LocalizationTableRole> AppliesToRoles { get; }

        public bool AppliesTo(string localeCode, LocalizationTableRole role)
        {
            if (Locale != "*")
            {
                string norm = LocaleId.Normalize(localeCode);
                if (!norm.Equals(Locale, StringComparison.OrdinalIgnoreCase))
                {
                    var ruleId = new LocaleId(Locale);
                    var targetId = new LocaleId(norm);
                    bool langOnly = string.IsNullOrEmpty(ruleId.Region) && ruleId.Script == LocaleScript.Unknown;
                    if (!langOnly || !ruleId.Language.Equals(targetId.Language, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
            }

            if (AppliesToRoles != null && AppliesToRoles.Count > 0)
            {
                for (int i = 0; i < AppliesToRoles.Count; i++)
                    if (AppliesToRoles[i] == role) return true;
                return false;
            }
            return true;
        }

        public bool TryMatch(string text, out string matched)
        {
            matched = null;
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(Pattern)) return false;
            var rx = _compiled ?? (_compiled = new Regex(
                Pattern,
                (IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant | RegexOptions.Compiled));
            var m = rx.Match(text);
            if (!m.Success) return false;
            matched = m.Value;
            return true;
        }
    }

    public sealed class LocalizationCategoryStyleRule
    {
        public LocalizationCategoryStyleRule(
            LocalizationTableRole role,
            string tone = null,
            IReadOnlyList<string> guidelines = null,
            IReadOnlyList<string> doNotList = null,
            int? maxCharsHint = null)
        {
            Role = role;
            Tone = tone ?? "";
            Guidelines = guidelines != null ? guidelines.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray() : Array.Empty<string>();
            DoNotList = doNotList != null ? doNotList.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray() : Array.Empty<string>();
            MaxCharsHint = maxCharsHint;
        }

        public LocalizationTableRole Role { get; }
        public string Tone { get; }
        public IReadOnlyList<string> Guidelines { get; }
        public IReadOnlyList<string> DoNotList { get; }
        public int? MaxCharsHint { get; }
    }

    public sealed class LocalizationAntiPatternExample
    {
        public LocalizationAntiPatternExample(string bad, string good, string why = null)
        { Bad = bad ?? ""; Good = good ?? ""; Why = why ?? ""; }
        public string Bad { get; }
        public string Good { get; }
        public string Why { get; }
    }

    public sealed class LocalizationLocaleStyleRule
    {
        public LocalizationLocaleStyleRule(
            string locale,
            string register = null,
            IReadOnlyList<string> guidelines = null,
            IReadOnlyDictionary<string, string> preferredReplacements = null,
            IReadOnlyList<LocalizationAntiPatternExample> antiPatternExamples = null)
        {
            Locale = LocaleId.Normalize(locale);
            Register = register ?? "";
            Guidelines = guidelines != null ? guidelines.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray() : Array.Empty<string>();
            var repl = new Dictionary<string, string>(StringComparer.Ordinal);
            if (preferredReplacements != null)
                foreach (var p in preferredReplacements)
                    if (!string.IsNullOrWhiteSpace(p.Key) && p.Value != null) repl[p.Key.Trim()] = p.Value.Trim();
            PreferredReplacements = repl;
            AntiPatternExamples = antiPatternExamples != null ? antiPatternExamples.Where(e => e != null).ToArray() : Array.Empty<LocalizationAntiPatternExample>();
        }

        public string Locale { get; }
        public string Register { get; }
        public IReadOnlyList<string> Guidelines { get; }
        public IReadOnlyDictionary<string, string> PreferredReplacements { get; }
        public IReadOnlyList<LocalizationAntiPatternExample> AntiPatternExamples { get; }
    }

    /// <summary>Declarative style &amp; de-AI bible loaded from JSON (<c>style-guide.json</c>).</summary>
    public sealed class LocalizationStyleGuide
    {
        public static LocalizationStyleGuide Default { get; } = new LocalizationStyleGuide(
            projectName: "Default",
            projectTone: "Natural, idiomatic, player-facing game localization free of literal machine-translation and generic LLM phrasing.",
            includeDefaultDeAiRules: true);

        private readonly Dictionary<LocalizationTableRole, LocalizationCategoryStyleRule> _categories = new Dictionary<LocalizationTableRole, LocalizationCategoryStyleRule>();
        private readonly Dictionary<string, LocalizationLocaleStyleRule> _locales = new Dictionary<string, LocalizationLocaleStyleRule>(StringComparer.OrdinalIgnoreCase);

        public LocalizationStyleGuide(
            string projectName = null,
            string projectTone = null,
            bool includeDefaultDeAiRules = true,
            IEnumerable<LocalizationCategoryStyleRule> categoryRules = null,
            IEnumerable<LocalizationLocaleStyleRule> localeRules = null,
            IEnumerable<LocalizationStyleRule> customRules = null,
            IEnumerable<string> disabledDefaultRuleIds = null)
        {
            ProjectName = (projectName ?? "").Trim();
            ProjectTone = projectTone ?? "";
            IncludeDefaultDeAiRules = includeDefaultDeAiRules;

            var catList = new List<LocalizationCategoryStyleRule>();
            if (categoryRules != null)
                foreach (var c in categoryRules) if (c != null) { _categories[c.Role] = c; catList.Add(c); }
            CategoryRules = catList;

            var locList = new List<LocalizationLocaleStyleRule>();
            if (localeRules != null)
                foreach (var l in localeRules) if (l != null && l.Locale.Length > 0) { _locales[l.Locale] = l; locList.Add(l); }
            LocaleRules = locList;

            CustomRules = customRules != null ? customRules.Where(r => r != null && r.RuleId.Length > 0).ToArray() : Array.Empty<LocalizationStyleRule>();
            DisabledDefaultRuleIds = new HashSet<string>(
                (disabledDefaultRuleIds ?? Array.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()),
                StringComparer.OrdinalIgnoreCase);
        }

        public string ProjectName { get; }
        public string ProjectTone { get; }
        public bool IncludeDefaultDeAiRules { get; }
        public IReadOnlyList<LocalizationCategoryStyleRule> CategoryRules { get; }
        public IReadOnlyList<LocalizationLocaleStyleRule> LocaleRules { get; }
        public IReadOnlyList<LocalizationStyleRule> CustomRules { get; }
        public IReadOnlyCollection<string> DisabledDefaultRuleIds { get; }

        public bool TryGetCategoryRule(LocalizationTableRole role, out LocalizationCategoryStyleRule rule) => _categories.TryGetValue(role, out rule);
        public bool TryGetLocaleRule(string localeCode, out LocalizationLocaleStyleRule rule) => _locales.TryGetValue(LocaleId.Normalize(localeCode), out rule);

        public List<LocalizationStyleRule> ResolveActiveRules()
        {
            var result = new List<LocalizationStyleRule>();
            var overridden = new HashSet<string>(CustomRules.Select(r => r.RuleId), StringComparer.OrdinalIgnoreCase);
            if (IncludeDefaultDeAiRules)
            {
                foreach (var def in LocalizationDefaultDeAiRules.All)
                    if (!DisabledDefaultRuleIds.Contains(def.RuleId) && !overridden.Contains(def.RuleId))
                        result.Add(def);
            }
            result.AddRange(CustomRules);
            return result;
        }
    }

    /// <summary>Built-in cross-game de-AI and machine-translation hygiene rules (all Warning by default).</summary>
    public static class LocalizationDefaultDeAiRules
    {
        private static readonly LocalizationTableRole[] DialogueAndLore = { LocalizationTableRole.Dialogue, LocalizationTableRole.NarrativeLore };
        private static readonly LocalizationTableRole[] DialogueOnly = { LocalizationTableRole.Dialogue };

        public static IReadOnlyList<LocalizationStyleRule> All { get; } = new[]
        {
            new LocalizationStyleRule(
                "deai-en-buzzwords", "en-US",
                @"\b(delve|tapestry|testament|seamlessly|furthermore|moreover|henceforth|whereby|utilize|commence|endeavor|unleash the power|embark on a journey)\b",
                LocalizationAuditSeverity.Warning, "de-ai",
                "Replace generic LLM buzzwords with concise, idiomatic game English.",
                "Generic AI/formal vocabulary weakens game tone."),
            new LocalizationStyleRule(
                "deai-en-cn-interjection", "en-US",
                @"(?<![A-Za-z])(Hehe+|Haha+|Eh\?)(?![A-Za-z])",
                LocalizationAuditSeverity.Warning, "mt-cliche",
                "Express tone naturally through wording or brief reactions instead of literal Chinese interjections.",
                "Literal translation of Chinese '嘿嘿/哈哈/呵呵/诶？' reads unnatural in English dialogue.",
                ignoreCase: true, appliesToRoles: DialogueAndLore),
            new LocalizationStyleRule(
                "deai-en-stiff-opener", "en-US",
                @"\b(It seems that you|It appears that|Allow me to|Let us )\b",
                LocalizationAuditSeverity.Warning, "de-ai",
                "Use natural spoken contractions (e.g. 'Looks like you...', 'Let me...', 'Let's...').",
                "Overly formal textbook/AI dialogue phrasing.",
                ignoreCase: true, appliesToRoles: DialogueOnly),
            new LocalizationStyleRule(
                "deai-ja-anata-overuse", "ja-JP",
                @"あなたは|あなたが|あなたを|あなたに|あなたの",
                LocalizationAuditSeverity.Warning, "mt-cliche",
                "Omit redundant subject pronouns or use the character's defined second-person pronoun/name from VoiceSheet.",
                "Direct machine translation of Chinese '你' into 'あなた' sounds stiff or overly intimate/distant in Japanese.",
                ignoreCase: false, appliesToRoles: DialogueOnly),
            new LocalizationStyleRule(
                "deai-ja-cn-calque", "ja-JP",
                @"アイドルモード|機能専用|主武器|副武器|この飲料",
                LocalizationAuditSeverity.Warning, "regional-term",
                "Use authentic Japanese game/natural terms (放置モード, バイタル専用, メイン武器, サブ武器, ドリンク/飲み物).",
                "Literal Chinese-to-Japanese machine-translation calque.",
                ignoreCase: false),
            new LocalizationStyleRule(
                "deai-ja-stiff-koresore", "ja-JP",
                @"^(これは|それは).+(です|ます)[。．]?$",
                LocalizationAuditSeverity.Warning, "mt-cliche",
                "Use natural conversational Japanese matching the speaker's register.",
                "Textbook 'これは〜です' structure reads like raw machine translation in dialogue.",
                ignoreCase: false, appliesToRoles: DialogueOnly),
            new LocalizationStyleRule(
                "deai-tw-mainland-terms", "zh-TW",
                @"菜單|默認|激活|視頻|鼠標|信息|軟件|硬件|文件夾|進程|內存|屏幕|網絡|模塊",
                LocalizationAuditSeverity.Warning, "regional-term",
                "Use authentic Taiwan gaming terms (選單/預設/啟用/影片/滑鼠/資訊/軟體/硬體/資料夾/程序/記憶體/螢幕/網路/模組).",
                "Mainland Chinese term mechanically converted to Traditional characters.",
                ignoreCase: false),
            new LocalizationStyleRule(
                "deai-ko-mt-pronoun", "ko-KR",
                @"당신은|당신이|당신을",
                LocalizationAuditSeverity.Warning, "mt-cliche",
                "Omit redundant '당신' or use the speaker's natural Korean address/name from VoiceSheet.",
                "Machine-translated '당신' feels confrontational or unnatural in most Korean dialogue.",
                ignoreCase: false, appliesToRoles: DialogueOnly),
            new LocalizationStyleRule(
                "deai-excessive-emdash", "*",
                @"(?:——|—)[^—\n]+(?:——|—)[^—\n]+(?:——|—)",
                LocalizationAuditSeverity.Warning, "punctuation",
                "Split into crisp sentences instead of chaining 3+ em-dashes in a single line.",
                "Repeated em-dash chaining is a common LLM prose cadence artifact.",
                ignoreCase: false)
        };
    }

    /// <summary>Character persona &amp; voice card keyed by ActorId / ActorName for context-rich dialogue translation.</summary>
    public sealed class LocalizationCharacterVoice
    {
        public LocalizationCharacterVoice(
            string actorId,
            string actorName,
            string archetype = null,
            string toneEn = null,
            string registerJa = null,
            string selfPronounJa = null,
            string secondPersonJa = null,
            string registerKo = null,
            string catchphrase = null,
            string addressingRules = null,
            IReadOnlyList<string> forbiddenWords = null,
            IReadOnlyList<string> goldenExamples = null)
        {
            ActorId = (actorId ?? "").Trim();
            ActorName = (actorName ?? "").Trim();
            Archetype = archetype ?? "";
            ToneEn = toneEn ?? "";
            RegisterJa = registerJa ?? "";
            SelfPronounJa = selfPronounJa ?? "";
            SecondPersonJa = secondPersonJa ?? "";
            RegisterKo = registerKo ?? "";
            Catchphrase = catchphrase ?? "";
            AddressingRules = addressingRules ?? "";
            ForbiddenWords = forbiddenWords != null ? forbiddenWords.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray() : Array.Empty<string>();
            GoldenExamples = goldenExamples != null ? goldenExamples.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray() : Array.Empty<string>();
        }

        public string ActorId { get; }
        public string ActorName { get; }
        public string Archetype { get; }
        public string ToneEn { get; }
        public string RegisterJa { get; }
        public string SelfPronounJa { get; }
        public string SecondPersonJa { get; }
        public string RegisterKo { get; }
        public string Catchphrase { get; }
        public string AddressingRules { get; }
        public IReadOnlyList<string> ForbiddenWords { get; }
        public IReadOnlyList<string> GoldenExamples { get; }
    }

    public sealed class LocalizationVoiceSheet
    {
        public static LocalizationVoiceSheet Empty { get; } = new LocalizationVoiceSheet(Array.Empty<LocalizationCharacterVoice>());
        private readonly Dictionary<string, LocalizationCharacterVoice> _byId = new Dictionary<string, LocalizationCharacterVoice>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LocalizationCharacterVoice> _byName = new Dictionary<string, LocalizationCharacterVoice>(StringComparer.OrdinalIgnoreCase);

        public LocalizationVoiceSheet(IEnumerable<LocalizationCharacterVoice> voices)
        {
            var list = new List<LocalizationCharacterVoice>();
            if (voices != null)
            {
                foreach (var v in voices)
                {
                    if (v == null || (v.ActorId.Length == 0 && v.ActorName.Length == 0)) continue;
                    list.Add(v);
                    if (v.ActorId.Length > 0) _byId[v.ActorId] = v;
                    if (v.ActorName.Length > 0) _byName[v.ActorName] = v;
                }
            }
            Voices = list;
        }

        public IReadOnlyList<LocalizationCharacterVoice> Voices { get; }
        public int Count => Voices.Count;

        public bool TryGetByIdOrName(string actorId, string actorName, out LocalizationCharacterVoice voice)
        {
            if (!string.IsNullOrWhiteSpace(actorId) && _byId.TryGetValue(actorId.Trim(), out voice)) return true;
            if (!string.IsNullOrWhiteSpace(actorName) && _byName.TryGetValue(actorName.Trim(), out voice)) return true;
            voice = null;
            return false;
        }
    }

    public static class LocalizationVoiceSheetCodec
    {
        private static readonly string[] Header =
        {
            "ActorId", "ActorName", "Archetype", "Tone_en", "Register_ja", "SelfPronoun_ja",
            "SecondPerson_ja", "Register_ko", "Catchphrase", "AddressingRules", "ForbiddenWords", "GoldenExamples"
        };

        public static LocalizationVoiceSheet FromCsv(string csv)
        {
            var rows = LocalizationCsvCodec.ParseRows(csv);
            if (rows.Count < 2) return LocalizationVoiceSheet.Empty;
            var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows[0].Length; i++)
                if (!string.IsNullOrWhiteSpace(rows[0][i])) col[rows[0][i].Trim()] = i;

            var list = new List<LocalizationCharacterVoice>();
            for (int r = 1; r < rows.Count; r++)
            {
                var row = rows[r];
                string id = Get(row, col, "ActorId");
                string name = Get(row, col, "ActorName");
                if (id.Length == 0 && name.Length == 0) continue;
                list.Add(new LocalizationCharacterVoice(
                    id, name,
                    Get(row, col, "Archetype"),
                    Get(row, col, "Tone_en"),
                    Get(row, col, "Register_ja"),
                    Get(row, col, "SelfPronoun_ja"),
                    Get(row, col, "SecondPerson_ja"),
                    Get(row, col, "Register_ko"),
                    Get(row, col, "Catchphrase"),
                    Get(row, col, "AddressingRules"),
                    SplitPipe(Get(row, col, "ForbiddenWords")),
                    SplitPipe(Get(row, col, "GoldenExamples"))));
            }
            return new LocalizationVoiceSheet(list);
        }

        public static string ToCsv(LocalizationVoiceSheet sheet)
        {
            var rows = new List<IReadOnlyList<string>> { Header };
            if (sheet != null)
            {
                foreach (var v in sheet.Voices)
                {
                    rows.Add(new[]
                    {
                        v.ActorId, v.ActorName, v.Archetype, v.ToneEn, v.RegisterJa, v.SelfPronounJa,
                        v.SecondPersonJa, v.RegisterKo, v.Catchphrase, v.AddressingRules,
                        string.Join("|", v.ForbiddenWords), string.Join("|", v.GoldenExamples)
                    });
                }
            }
            return LocalizationCsvCodec.SerializeRows(rows);
        }

        private static string Get(string[] row, Dictionary<string, int> col, string name) =>
            col.TryGetValue(name, out int idx) && idx < row.Length && row[idx] != null ? row[idx].Trim() : "";

        private static string[] SplitPipe(string s) =>
            string.IsNullOrWhiteSpace(s) ? Array.Empty<string>() : s.Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
    }

    public static class LocalizationStyleGuideCodec
    {
        public static LocalizationStyleGuide FromJson(string json)
        {
            if (!(LocalizationJsonCodec.Parse(json) is Dictionary<string, object> root)) return LocalizationStyleGuide.Default;
            string name = Str(root, "projectName");
            string tone = Str(root, "projectTone");
            bool incDef = !root.TryGetValue("includeDefaultDeAiRules", out var idv) || !(idv is bool b) || b;

            var cats = new List<LocalizationCategoryStyleRule>();
            if (root.TryGetValue("categoryRules", out var cr) && cr is List<object> cl)
            {
                foreach (var o in cl.OfType<Dictionary<string, object>>())
                {
                    if (!Enum.TryParse(Str(o, "role"), true, out LocalizationTableRole role)) continue;
                    int? maxH = o.TryGetValue("maxCharsHint", out var mh) && mh != null ? (int?)Convert.ToInt32(mh, CultureInfo.InvariantCulture) : null;
                    cats.Add(new LocalizationCategoryStyleRule(role, Str(o, "tone"), StrList(o, "guidelines"), StrList(o, "doNotList"), maxH));
                }
            }

            var locs = new List<LocalizationLocaleStyleRule>();
            if (root.TryGetValue("localeRules", out var lr) && lr is List<object> ll)
            {
                foreach (var o in ll.OfType<Dictionary<string, object>>())
                {
                    string loc = Str(o, "locale");
                    if (string.IsNullOrWhiteSpace(loc)) continue;
                    var exs = new List<LocalizationAntiPatternExample>();
                    if (o.TryGetValue("antiPatternExamples", out var ap) && ap is List<object> apl)
                        foreach (var eo in apl.OfType<Dictionary<string, object>>())
                            exs.Add(new LocalizationAntiPatternExample(Str(eo, "bad"), Str(eo, "good"), Str(eo, "why")));
                    locs.Add(new LocalizationLocaleStyleRule(loc, Str(o, "register"), StrList(o, "guidelines"), StrMap(o, "preferredReplacements"), exs));
                }
            }

            var rules = new List<LocalizationStyleRule>();
            if (root.TryGetValue("customRules", out var ur) && ur is List<object> ul)
            {
                foreach (var o in ul.OfType<Dictionary<string, object>>())
                {
                    var sev = Enum.TryParse(Str(o, "severity"), true, out LocalizationAuditSeverity s) ? s : LocalizationAuditSeverity.Warning;
                    bool ic = !o.TryGetValue("ignoreCase", out var icv) || !(icv is bool icb) || icb;
                    var roles = StrList(o, "appliesToRoles")
                        .Select(r => Enum.TryParse(r, true, out LocalizationTableRole tr) ? (LocalizationTableRole?)tr : null)
                        .Where(r => r.HasValue).Select(r => r.Value).ToArray();
                    rules.Add(new LocalizationStyleRule(Str(o, "ruleId"), Str(o, "locale", "*"), Str(o, "pattern"), sev, Str(o, "tag", "de-ai"), Str(o, "suggestion"), Str(o, "reason"), ic, roles));
                }
            }

            return new LocalizationStyleGuide(name, tone, incDef, cats, locs, rules, StrList(root, "disabledDefaultRuleIds"));
        }

        public static string ToJson(LocalizationStyleGuide guide, bool indented = true)
        {
            guide ??= LocalizationStyleGuide.Default;
            var obj = new Dictionary<string, object>
            {
                ["schemaVersion"] = 1,
                ["projectName"] = guide.ProjectName,
                ["projectTone"] = guide.ProjectTone,
                ["includeDefaultDeAiRules"] = guide.IncludeDefaultDeAiRules,
                ["disabledDefaultRuleIds"] = guide.DisabledDefaultRuleIds.Cast<object>().ToList(),
                ["categoryRules"] = guide.CategoryRules.Select(c =>
                {
                    var d = new Dictionary<string, object>
                    {
                        ["role"] = c.Role.ToString(),
                        ["tone"] = c.Tone,
                        ["guidelines"] = c.Guidelines.Cast<object>().ToList(),
                        ["doNotList"] = c.DoNotList.Cast<object>().ToList()
                    };
                    if (c.MaxCharsHint.HasValue) d["maxCharsHint"] = c.MaxCharsHint.Value;
                    return (object)d;
                }).ToList(),
                ["localeRules"] = guide.LocaleRules.Select(l => (object)new Dictionary<string, object>
                {
                    ["locale"] = l.Locale,
                    ["register"] = l.Register,
                    ["guidelines"] = l.Guidelines.Cast<object>().ToList(),
                    ["preferredReplacements"] = l.PreferredReplacements.ToDictionary(p => p.Key, p => (object)p.Value),
                    ["antiPatternExamples"] = l.AntiPatternExamples.Select(e => (object)new Dictionary<string, object> { ["bad"] = e.Bad, ["good"] = e.Good, ["why"] = e.Why }).ToList()
                }).ToList(),
                ["customRules"] = guide.CustomRules.Select(r => (object)new Dictionary<string, object>
                {
                    ["ruleId"] = r.RuleId,
                    ["locale"] = r.Locale,
                    ["pattern"] = r.Pattern,
                    ["severity"] = r.Severity.ToString(),
                    ["tag"] = r.Tag,
                    ["ignoreCase"] = r.IgnoreCase,
                    ["appliesToRoles"] = r.AppliesToRoles.Select(x => (object)x.ToString()).ToList(),
                    ["suggestion"] = r.Suggestion,
                    ["reason"] = r.Reason
                }).ToList()
            };
            return LocalizationJsonCodec.Serialize(obj, indented);
        }

        private static string Str(Dictionary<string, object> o, string k, string def = "") => o.TryGetValue(k, out var v) && v != null ? v.ToString() : def;
        private static string[] StrList(Dictionary<string, object> o, string k) => o.TryGetValue(k, out var v) && v is List<object> l ? l.Where(x => x != null).Select(x => x.ToString()).ToArray() : Array.Empty<string>();
        private static Dictionary<string, string> StrMap(Dictionary<string, object> o, string k) => o.TryGetValue(k, out var v) && v is Dictionary<string, object> m ? m.Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal) : new Dictionary<string, string>();
    }

    /// <summary>Gate 12 (<c>gate.style-deai</c>) evaluator checking tables and dialogues against default and project style/de-AI rules.</summary>
    public static class LocalizationStyleAuditEvaluator
    {
        public static void Evaluate(LocalizationAuditContext ctx)
        {
            if (ctx == null || !ctx.Manifest.IsGateEnabled(LocalizationAuditGateId.StyleAndDeAi)) return;
            var guide = ctx.Input.StyleGuide ?? LocalizationStyleGuide.Default;
            var rules = guide.ResolveActiveRules();
            if (rules.Count == 0) return;

            string refLoc = LocaleId.Normalize(ctx.Manifest.ReferenceLocale);

            if (ctx.ActiveCatalog != null)
            {
                foreach (var tid in ctx.ActiveCatalog.TableIds)
                {
                    if (!ctx.ActiveCatalog.TryGetTable(tid, out var tbl)) continue;
                    var role = ctx.Manifest.FindTableSpec(tid)?.Role ?? LocalizationTableRole.General;
                    foreach (var key in tbl.Keys)
                    {
                        foreach (var loc in ctx.ReleaseLocales)
                        {
                            if (loc.Equals(refLoc, StringComparison.OrdinalIgnoreCase)) continue;
                            if (!tbl.TryGetExact(key, loc, out string cell) || string.IsNullOrWhiteSpace(cell)) continue;
                            EvalCell(ctx, rules, tid, key, loc, role, cell);
                        }
                    }
                }
            }

            if (ctx.Input.DialogueSources != null)
            {
                foreach (var src in ctx.Input.DialogueSources.Where(s => s != null))
                {
                    string srcName = string.IsNullOrEmpty(src.SourceName) ? "Dialogue" : src.SourceName;
                    foreach (var n in src.EnumerateNodes().Where(n => n != null))
                    {
                        string nodeKey = $"{n.ConversationId}:{n.EntryId}";
                        foreach (var loc in ctx.ReleaseLocales)
                        {
                            if (loc.Equals(refLoc, StringComparison.OrdinalIgnoreCase)) continue;
                            if (n.LocalizedDialogueText.TryGetValue(loc, out string d) && !string.IsNullOrWhiteSpace(d))
                                EvalCell(ctx, rules, srcName, nodeKey, loc, LocalizationTableRole.Dialogue, d);
                            if (n.IsPlayerNode && n.LocalizedMenuText.TryGetValue(loc, out string m) && !string.IsNullOrWhiteSpace(m))
                                EvalCell(ctx, rules, srcName, nodeKey + "#menu", loc, LocalizationTableRole.Dialogue, m);
                        }
                    }
                }
            }
        }

        private static void EvalCell(LocalizationAuditContext ctx, List<LocalizationStyleRule> rules, string tableId, string key, string loc, LocalizationTableRole role, string text)
        {
            for (int i = 0; i < rules.Count; i++)
            {
                var r = rules[i];
                if (!r.AppliesTo(loc, role)) continue;
                if (!r.TryMatch(text, out string matched)) continue;
                string hint = r.Suggestion.Length > 0 ? $" Suggestion: {r.Suggestion}" : "";
                ctx.Emit(r.Severity, LocalizationAuditGateId.StyleAndDeAi, r.RuleId, tableId, key, loc, $"[{r.Tag}] Matched '{matched}'.{hint}");
            }
        }
    }

    /// <summary>Summarizes Gate 12 style/de-AI findings by locale, rule, and hotspot bucket (table or dialogue conversation).</summary>
    public sealed class LocalizationStyleDensityReport
    {
        public LocalizationStyleDensityReport(
            int totalFindings,
            IReadOnlyDictionary<string, int> byLocale,
            IReadOnlyDictionary<string, int> byRule,
            IReadOnlyList<KeyValuePair<string, int>> topHotspots)
        {
            TotalFindings = totalFindings;
            ByLocale = byLocale;
            ByRule = byRule;
            TopHotspots = topHotspots;
        }

        public int TotalFindings { get; }
        public IReadOnlyDictionary<string, int> ByLocale { get; }
        public IReadOnlyDictionary<string, int> ByRule { get; }
        public IReadOnlyList<KeyValuePair<string, int>> TopHotspots { get; }

        public static LocalizationStyleDensityReport Build(LocalizationAuditReport report, int maxHotspots = 25)
        {
            var byLoc = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var byRule = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var byBucket = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int total = 0;

            if (report != null)
            {
                foreach (var f in report.Findings)
                {
                    if (!string.Equals(f.GateId, LocalizationAuditGateId.StyleAndDeAi, StringComparison.OrdinalIgnoreCase)) continue;
                    total++;
                    byLoc[f.Locale] = byLoc.TryGetValue(f.Locale, out int lc) ? lc + 1 : 1;
                    byRule[f.RuleCode] = byRule.TryGetValue(f.RuleCode, out int rc) ? rc + 1 : 1;

                    string bucket = f.TableId;
                    if (f.EntryKey != null && f.EntryKey.IndexOf(':') > 0)
                        bucket = f.TableId + "/" + f.EntryKey.Substring(0, f.EntryKey.IndexOf(':'));
                    byBucket[bucket] = byBucket.TryGetValue(bucket, out int bc) ? bc + 1 : 1;
                }
            }

            var top = byBucket.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Take(Math.Max(1, maxHotspots)).ToList();
            return new LocalizationStyleDensityReport(total, byLoc, byRule, top);
        }

        public string ToMarkdown()
        {
            var sb = new StringBuilder(512).AppendLine($"# Style & De-AI Density Report (Gate 12)\n\n- **Total Style/De-AI Findings**: {TotalFindings}\n");
            if (ByLocale.Count > 0)
            {
                sb.AppendLine("## By Locale\n| Locale | Findings |\n| --- | ---: |");
                foreach (var p in ByLocale.OrderByDescending(x => x.Value)) sb.AppendLine($"| `{p.Key}` | {p.Value} |");
                sb.AppendLine();
            }
            if (ByRule.Count > 0)
            {
                sb.AppendLine("## By Rule\n| Rule | Findings |\n| --- | ---: |");
                foreach (var p in ByRule.OrderByDescending(x => x.Value)) sb.AppendLine($"| `{p.Key}` | {p.Value} |");
                sb.AppendLine();
            }
            if (TopHotspots.Count > 0)
            {
                sb.AppendLine("## Top Hotspots\n| Table / Conversation | Findings |\n| --- | ---: |");
                foreach (var p in TopHotspots) sb.AppendLine($"| `{p.Key}` | {p.Value} |");
            }
            return sb.ToString();
        }
    }
}
