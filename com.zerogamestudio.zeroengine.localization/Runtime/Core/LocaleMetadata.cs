using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;

namespace ZeroEngine.Localization
{
    public enum LocaleScript { Unknown = 0, Latin = 1, Hans = 2, Hant = 3, Jpan = 4, Kore = 5, Cyrl = 6, Thai = 7 }
    public enum LocaleDirection { LeftToRight = 0, RightToLeft = 1 }
    public enum LocalePluralCategory { Zero = 0, One = 1, Two = 2, Few = 3, Many = 4, Other = 5 }

    /// <summary>Canonical BCP-47 locale identifier with strict Hans/Hant script separation.</summary>
    public readonly struct LocaleId : IEquatable<LocaleId>
    {
        private const int MaxNormalizedCacheEntries = 256;
        private static readonly char[] DashSeparator = { '-' };
        private static readonly ConcurrentDictionary<string, LocaleId> NormalizedCache =
            new ConcurrentDictionary<string, LocaleId>(StringComparer.Ordinal);

        public LocaleId(string rawCode)
        {
            if (string.IsNullOrEmpty(rawCode))
            {
                CanonicalCode = ""; Language = ""; Script = LocaleScript.Unknown; Region = "";
                return;
            }
            if (NormalizedCache.TryGetValue(rawCode, out var cached))
            {
                CanonicalCode = cached.CanonicalCode; Language = cached.Language; Script = cached.Script; Region = cached.Region;
                return;
            }
            CanonicalCode = NormalizeTag(rawCode, out string lang, out LocaleScript script, out string region);
            Language = lang; Script = script; Region = region;
            if (NormalizedCache.Count < MaxNormalizedCacheEntries) NormalizedCache.TryAdd(rawCode, this);
        }

        public string CanonicalCode { get; }
        public string Language { get; }
        public LocaleScript Script { get; }
        public string Region { get; }
        public bool IsValid => !string.IsNullOrEmpty(CanonicalCode);
        public static string Normalize(string rawCode)
        {
            if (string.IsNullOrEmpty(rawCode)) return "";
            return NormalizedCache.TryGetValue(rawCode, out var cached) ? cached.CanonicalCode : new LocaleId(rawCode).CanonicalCode;
        }

        public bool IsScriptCompatibleWith(LocaleId other) =>
            IsValid && other.IsValid && string.Equals(Language, other.Language, StringComparison.OrdinalIgnoreCase) &&
            (Script == LocaleScript.Unknown || other.Script == LocaleScript.Unknown || Script == other.Script);

        public bool Equals(LocaleId other) => string.Equals(CanonicalCode, other.CanonicalCode, StringComparison.OrdinalIgnoreCase);
        public override bool Equals(object obj) => obj is LocaleId other && Equals(other);
        public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(CanonicalCode ?? "");
        public override string ToString() => CanonicalCode ?? "";
        public static bool operator ==(LocaleId a, LocaleId b) => a.Equals(b);
        public static bool operator !=(LocaleId a, LocaleId b) => !a.Equals(b);

        private static string NormalizeTag(string raw, out string lang, out LocaleScript script, out string region)
        {
            lang = ""; script = LocaleScript.Unknown; region = "";
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string[] parts = raw.Trim().Replace('_', '-').Split(DashSeparator, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "";

            lang = parts[0].ToLowerInvariant();
            string scriptTok = "";
            for (int i = 1; i < parts.Length; i++)
            {
                string p = parts[i];
                if (p.Length == 4 && scriptTok.Length == 0)
                {
                    scriptTok = char.ToUpperInvariant(p[0]) + p.Substring(1).ToLowerInvariant();
                    script = scriptTok switch { "Hans" => LocaleScript.Hans, "Hant" => LocaleScript.Hant, "Jpan" => LocaleScript.Jpan, "Kore" => LocaleScript.Kore, "Cyrl" => LocaleScript.Cyrl, "Thai" => LocaleScript.Thai, "Latn" => LocaleScript.Latin, _ => LocaleScript.Unknown };
                }
                else if ((p.Length == 2 || (p.Length == 3 && int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _))) && region.Length == 0)
                    region = p.ToUpperInvariant();
            }

            if (lang == "zh")
            {
                if (script == LocaleScript.Hant || region is "TW" or "HK" or "MO") { script = LocaleScript.Hant; if (region.Length == 0) region = "TW"; return "zh-" + region; }
                if (script == LocaleScript.Hans || region is "CN" or "SG") { script = LocaleScript.Hans; if (region.Length == 0) region = "CN"; return "zh-" + region; }
                script = LocaleScript.Hans; return "zh";
            }

            if (script == LocaleScript.Unknown)
                script = lang switch { "ja" => LocaleScript.Jpan, "ko" => LocaleScript.Kore, "ru" or "uk" or "bg" => LocaleScript.Cyrl, "th" => LocaleScript.Thai, _ => LocaleScript.Latin };
            return scriptTok.Length > 0 && region.Length > 0 ? $"{lang}-{scriptTok}-{region}" : region.Length > 0 ? $"{lang}-{region}" : scriptTok.Length > 0 ? $"{lang}-{scriptTok}" : lang;
        }
    }

    public sealed class LocaleTypographyRules
    {
        public LocaleTypographyRules(string listSeparator, string keyValueFormat, string secondsUnit, string formulaTag, bool usesSpaceBetweenWords, bool usesFullWidthPunctuation, bool allowLatinWordWrap)
        { ListSeparator = listSeparator ?? ", "; KeyValueFormat = keyValueFormat ?? "{0}: {1}"; SecondsUnit = secondsUnit ?? "s"; FormulaTag = formulaTag ?? "Formula"; UsesSpaceBetweenWords = usesSpaceBetweenWords; UsesFullWidthPunctuation = usesFullWidthPunctuation; AllowLatinWordWrap = allowLatinWordWrap; }
        public string ListSeparator { get; }
        public string KeyValueFormat { get; }
        public string SecondsUnit { get; }
        public string FormulaTag { get; }
        public bool UsesSpaceBetweenWords { get; }
        public bool UsesFullWidthPunctuation { get; }
        public bool AllowLatinWordWrap { get; }
    }

    public sealed class LocaleGrammarFeatures
    {
        public LocaleGrammarFeatures(bool hasPostpositionBatchim = false, bool hasFrenchElision = false, bool hasObliqueCaseInflection = false, bool hasPluralDeclension = true)
        { HasPostpositionBatchim = hasPostpositionBatchim; HasFrenchElision = hasFrenchElision; HasObliqueCaseInflection = hasObliqueCaseInflection; HasPluralDeclension = hasPluralDeclension; }
        public bool HasPostpositionBatchim { get; }
        public bool HasFrenchElision { get; }
        public bool HasObliqueCaseInflection { get; }
        public bool HasPluralDeclension { get; }
    }

    public sealed class LocaleProfile
    {
        private CultureInfo _culture;
        public LocaleProfile(string canonicalCode, string nativeName, string englishName, LocaleTypographyRules typography, LocaleGrammarFeatures grammar = null, LocaleDirection direction = LocaleDirection.LeftToRight, string cultureName = null, IReadOnlyList<string> aliases = null)
        {
            Id = new LocaleId(canonicalCode); CanonicalCode = Id.CanonicalCode; NativeName = nativeName ?? CanonicalCode; EnglishName = englishName ?? CanonicalCode;
            Typography = typography ?? new LocaleTypographyRules(", ", "{0}: {1}", "s", "Formula", true, false, true);
            Grammar = grammar ?? new LocaleGrammarFeatures(); Direction = direction;
            CultureName = string.IsNullOrWhiteSpace(cultureName) ? CanonicalCode : cultureName.Trim(); Aliases = aliases ?? Array.Empty<string>();
        }
        public LocaleId Id { get; }
        public string CanonicalCode { get; }
        public string NativeName { get; }
        public string EnglishName { get; }
        public LocaleTypographyRules Typography { get; }
        public LocaleGrammarFeatures Grammar { get; }
        public LocaleDirection Direction { get; }
        public string CultureName { get; }
        public IReadOnlyList<string> Aliases { get; }
        public bool IsCjk => Id.Script is LocaleScript.Hans or LocaleScript.Hant or LocaleScript.Jpan or LocaleScript.Kore;
        public CultureInfo Culture { get { if (_culture != null) return _culture; try { return _culture = CultureInfo.GetCultureInfo(CultureName); } catch { return _culture = CultureInfo.InvariantCulture; } } }
    }

    /// <summary>Single source of truth for locale resolution, native endonyms, and SystemLanguage mapping across 17 built-in locales.</summary>
    public sealed class LocaleRegistry
    {
        public static LocaleRegistry Default { get; } = CreateDefault();

        private static readonly Dictionary<string, string> SysLangMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ChineseSimplified"] = "zh-CN", ["Chinese"] = "zh-CN", ["ChineseTraditional"] = "zh-TW", ["English"] = "en-US",
            ["Japanese"] = "ja-JP", ["Korean"] = "ko-KR", ["French"] = "fr-FR", ["German"] = "de-DE", ["Spanish"] = "es-ES",
            ["Russian"] = "ru-RU", ["Portuguese"] = "pt-BR", ["Italian"] = "it-IT", ["Dutch"] = "nl-NL", ["Polish"] = "pl-PL",
            ["Turkish"] = "tr-TR", ["Thai"] = "th-TH", ["Vietnamese"] = "vi-VN", ["Indonesian"] = "id-ID"
        };

        private readonly Dictionary<string, LocaleProfile> _byCode = new Dictionary<string, LocaleProfile>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<LocaleProfile> _ordered = new List<LocaleProfile>();

        public LocaleRegistry(IEnumerable<LocaleProfile> profiles = null) { if (profiles != null) foreach (var p in profiles) Register(p); }
        public IReadOnlyList<LocaleProfile> Profiles => _ordered;

        public void Register(LocaleProfile p)
        {
            if (p == null || !p.Id.IsValid) return;
            if (!_byCode.ContainsKey(p.CanonicalCode)) _ordered.Add(p);
            _byCode[p.CanonicalCode] = p; _aliases[p.CanonicalCode] = p.CanonicalCode;
            foreach (var raw in p.Aliases)
            {
                string a = (raw ?? "").Trim(); if (a.Length == 0) continue;
                _aliases[a] = p.CanonicalCode;
                string n = LocaleId.Normalize(a); if (n.Length > 0 && !_aliases.ContainsKey(n)) _aliases[n] = p.CanonicalCode;
            }
        }

        public bool TryGetProfile(string code, out LocaleProfile profile)
        {
            profile = null;
            if (string.IsNullOrWhiteSpace(code)) return false;
            if (_byCode.TryGetValue(code, out profile) || (_aliases.TryGetValue(code, out string m) && _byCode.TryGetValue(m, out profile)))
                return true;
            string t = code.Trim();
            if (!ReferenceEquals(t, code) && (_byCode.TryGetValue(t, out profile) || (_aliases.TryGetValue(t, out m) && _byCode.TryGetValue(m, out profile))))
                return true;
            string n = LocaleId.Normalize(t);
            return _byCode.TryGetValue(n, out profile) || (_aliases.TryGetValue(n, out m) && _byCode.TryGetValue(m, out profile));
        }

        public LocaleProfile GetProfileOrDefault(string code, string fallback = "en-US") =>
            TryGetProfile(code, out var p) ? p : (TryGetProfile(fallback, out var fb) ? fb : (_ordered.Count > 0 ? _ordered[0] : null));

        public string GetNativeName(string code) => TryGetProfile(code, out var p) ? p.NativeName : (code ?? "");

        public string ResolveCanonical(string raw, IReadOnlyList<string> supported = null, string fallback = "en-US", bool strictScriptSeparation = true)
        {
            string fbNorm = LocaleId.Normalize(fallback);
            string fb = supported != null && supported.Count > 0 ? (FindExact(supported, fbNorm) ?? fbNorm) : fbNorm;
            if (string.IsNullOrWhiteSpace(raw)) return fb;

            string cand = TryGetProfile(raw, out var prof) ? prof.CanonicalCode : LocaleId.Normalize(raw);
            if (supported == null || supported.Count == 0) return string.IsNullOrEmpty(cand) ? fb : cand;
            string exact = FindExact(supported, cand);
            if (exact != null) return exact;

            var cid = new LocaleId(cand);
            string unique = null;
            for (int i = 0; i < supported.Count; i++)
            {
                var sid = new LocaleId(supported[i]);
                if (!sid.IsValid || !string.Equals(sid.Language, cid.Language, StringComparison.OrdinalIgnoreCase)) continue;
                if (strictScriptSeparation && !cid.IsScriptCompatibleWith(sid)) continue;
                if (unique == null) unique = sid.CanonicalCode;
                else if (!string.Equals(unique, sid.CanonicalCode, StringComparison.OrdinalIgnoreCase)) return fb;
            }
            return unique ?? fb;
        }

        public string ResolveFromSystemLanguageName(string sysLang, IReadOnlyList<string> supported = null, string fallback = "en-US") =>
            ResolveCanonical(MapSystemLanguageNameToBcp47(sysLang), supported, fallback, strictScriptSeparation: true);

        public static string MapSystemLanguageNameToBcp47(string name) =>
            !string.IsNullOrWhiteSpace(name) && SysLangMap.TryGetValue(name.Trim(), out string b) ? b : "";

        private static string FindExact(IReadOnlyList<string> list, string target)
        { for (int i = 0; i < list.Count; i++) { string n = LocaleId.Normalize(list[i]); if (string.Equals(n, target, StringComparison.OrdinalIgnoreCase)) return n; } return null; }

        private static LocaleProfile P(string c, string nat, string eng, string sep, string kv, string sec, string fm, bool sp, bool fp, bool lw, bool bat = false, bool el = false, bool ob = false, bool pl = true, string aliasStr = "") =>
            new LocaleProfile(c, nat, eng, new LocaleTypographyRules(sep, kv, sec, fm, sp, fp, lw), new LocaleGrammarFeatures(bat, el, ob, pl), aliases: aliasStr.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries));

        public static LocaleRegistry CreateDefault() => new LocaleRegistry(new[]
        {
            P("zh-CN", "简体中文", "Chinese (Simplified)", "、", "{0}：{1}", "秒", "公式", false, true, false, pl: false, aliasStr: "zh-Hans|zh-Hans-CN|zh_CN|zh-SG|Chinese (Simplified)|ChineseSimplified|chs|sc"),
            P("zh-TW", "繁體中文", "Chinese (Traditional)", "、", "{0}：{1}", "秒", "公式", false, true, false, pl: false, aliasStr: "zh-Hant|zh-Hant-TW|zh_TW|zh-HK|zh-MO|Chinese (Traditional)|ChineseTraditional|cht|tc"),
            P("en-US", "English", "English", ", ", "{0}: {1}", "s", "Formula", true, false, true, aliasStr: "en|en-GB|en-AU|en-CA|English|Default"),
            P("ja-JP", "日本語", "Japanese", "、", "{0}：{1}", "秒", "式", false, true, false, pl: false, aliasStr: "ja|jp|Japanese"),
            P("ko-KR", "한국어", "Korean", ", ", "{0}: {1}", "초", "공식", true, false, false, bat: true, pl: false, aliasStr: "ko|kr|Korean"),
            P("fr-FR", "Français", "French", ", ", "{0} : {1}", "s", "Formule", true, false, true, el: true, aliasStr: "fr|fr-CA|French"),
            P("de-DE", "Deutsch", "German", ", ", "{0}: {1}", "s", "Formel", true, false, true, ob: true, aliasStr: "de|de-AT|de-CH|German"),
            P("es-ES", "Español", "Spanish", ", ", "{0}: {1}", "s", "Fórmula", true, false, true, aliasStr: "es|es-419|es-MX|Spanish"),
            P("ru-RU", "Русский", "Russian", ", ", "{0}: {1}", "с", "Формула", true, false, true, ob: true, aliasStr: "ru|Russian"),
            P("pt-BR", "Português (Brasil)", "Portuguese (Brazil)", ", ", "{0}: {1}", "s", "Fórmula", true, false, true, aliasStr: "pt|pt-PT|Portuguese|Portuguese (Brazil)"),
            P("it-IT", "Italiano", "Italian", ", ", "{0}: {1}", "s", "Formula", true, false, true, aliasStr: "it|Italian"),
            P("nl-NL", "Nederlands", "Dutch", ", ", "{0}: {1}", "s", "Formule", true, false, true, aliasStr: "nl|nl-BE|Dutch"),
            P("pl-PL", "Polski", "Polish", ", ", "{0}: {1}", "s", "Wzór", true, false, true, ob: true, aliasStr: "pl|Polish"),
            P("tr-TR", "Türkçe", "Turkish", ", ", "{0}: {1}", "sn", "Formül", true, false, true, aliasStr: "tr|Turkish"),
            P("th-TH", "ไทย", "Thai", ", ", "{0}: {1}", "วิ", "สูตร", false, false, false, pl: false, aliasStr: "th|Thai"),
            P("vi-VN", "Tiếng Việt", "Vietnamese", ", ", "{0}: {1}", "giây", "Công thức", true, false, true, pl: false, aliasStr: "vi|Vietnamese"),
            P("id-ID", "Bahasa Indonesia", "Indonesian", ", ", "{0}: {1}", "dtk", "Rumus", true, false, true, pl: false, aliasStr: "id|Indonesian"),
        });
    }
}
