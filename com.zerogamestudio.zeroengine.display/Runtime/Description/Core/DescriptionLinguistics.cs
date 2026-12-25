using System;
using System.Collections.Generic;
using System.Globalization;

namespace ZeroEngine.Description
{
    public enum DescriptionGrammarKind { KoreanParticle = 0, FrenchElision = 1 }

    public readonly struct DescriptionGrammarDirective
    {
        public DescriptionGrammarDirective(DescriptionGrammarKind kind, string spec) { Kind = kind; Spec = (spec ?? "").Trim(); }
        public DescriptionGrammarKind Kind { get; }
        public string Spec { get; }
        public bool IsValid => !string.IsNullOrEmpty(Spec);
        public override string ToString() => (Kind == DescriptionGrammarKind.KoreanParticle ? "ko:" : "fr:") + Spec;
    }

    public sealed class DescriptionPluralSpec
    {
        private readonly Dictionary<string, string> _branches = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public DescriptionPluralSpec(string slotId, bool isPositional, int positionalIndex, IReadOnlyDictionary<string, string> branches)
        {
            SlotId = (slotId ?? "").Trim(); IsPositional = isPositional; PositionalIndex = positionalIndex;
            if (branches != null) foreach (var p in branches) if (!string.IsNullOrWhiteSpace(p.Key)) _branches[p.Key.Trim()] = p.Value ?? "";
        }

        public string SlotId { get; }
        public bool IsPositional { get; }
        public int PositionalIndex { get; }
        public IReadOnlyDictionary<string, string> Branches => _branches;
        public bool IsValid => SlotId.Length > 0 && _branches.Count > 0;

        public string SelectBranch(double value, string localeCode)
        {
            long rounded = (long)Math.Truncate(value);
            if (Math.Abs(value - rounded) <= 1e-9 && _branches.TryGetValue("=" + rounded.ToString(CultureInfo.InvariantCulture), out string exact)) return exact;
            if (_branches.TryGetValue(DescriptionGrammarEvaluator.GetCldrPluralCategoryName(localeCode, value), out string matched)) return matched;
            if (_branches.TryGetValue("other", out string other)) return other;
            foreach (var p in _branches) return p.Value;
            return "";
        }
    }

    public readonly struct DescriptionInputHintRef
    {
        public DescriptionInputHintRef(string actionId, string fallbackLabel = null)
        { ActionId = (actionId ?? "").Trim(); FallbackLabel = string.IsNullOrEmpty(fallbackLabel) ? "[" + ActionId + "]" : fallbackLabel; }
        public string ActionId { get; }
        public string FallbackLabel { get; }
        public bool IsValid => !string.IsNullOrEmpty(ActionId);
    }

    public interface IInputHintResolver { bool TryResolveInputHint(string actionId, IDescriptionResolveContext context, out string displayText); }

    /// <summary>Optional single-source linguistic provider injected automatically when ZeroEngine.Localization.Core is installed.</summary>
    public interface IDescriptionLinguisticProvider
    {
        string EvaluateKoreanParticle(string precedingText, string spec);
        string EvaluateFrenchElision(string followingText, string spec);
        string GetCldrPluralCategoryName(string localeCode, double value);
    }

    /// <summary>Evaluates Korean particles, French elision, and CLDR plural categories (delegating to Localization.Core when installed).</summary>
    public static class DescriptionGrammarEvaluator
    {
        public static IDescriptionLinguisticProvider ExternalProvider { get; set; }

        private static readonly HashSet<string> AspiratedH = new HashSet<string>(
            "hache haches haie haine haler hall halls halo halos halte hamac hameau hanche handicap hangar hanter happer harangue harasser harceler hardi hareng haricot harnais harpe harpon harpons hasard hâte hâter hausse hausser haut haute hauteur havre heaume heaumes hennir héraut hérisser hérisson hernie héron héros hêtre heurter hibou hideux hiérarchie hisser hochet hollande homard honte honteux hoquet horde hors hotte houblon houe houille houle houppe houx hub hubs hublot huche hud huer huit huitième hurler hutte".Split(' '),
            StringComparer.OrdinalIgnoreCase);

        public static bool IsSupportedKoreanSpec(string spec) => !string.IsNullOrWhiteSpace(spec) && spec.Trim() is
            "을/를" or "를/을" or "이/가" or "가/이" or "은/는" or "는/은" or "과/와" or "와/과" or
            "으로/로" or "로/으로" or "아/야" or "야/아" or "이랑/랑" or "랑/이랑" or "이나/나" or "나/이나";

        public static bool IsSupportedFrenchSpec(string spec) => !string.IsNullOrWhiteSpace(spec) &&
            spec.Trim().ToLowerInvariant() is "de" or "le" or "la" or "que" or "du" or "au";

        public static string EvaluateKoreanParticle(string precedingText, string spec)
        {
            if (ExternalProvider != null) return ExternalProvider.EvaluateKoreanParticle(precedingText, spec);
            if (string.IsNullOrWhiteSpace(spec)) return "";
            bool b = HasBatchim(precedingText, out bool r);
            return spec.Trim() switch
            {
                "을/를" or "를/을" => b ? "을" : "를", "이/가" or "가/이" => b ? "이" : "가",
                "은/는" or "는/은" => b ? "은" : "는", "과/와" or "와/과" => b ? "과" : "와",
                "으로/로" or "로/으로" => (b && !r) ? "으로" : "로", "아/야" or "야/아" => b ? "아" : "야",
                "이랑/랑" or "랑/이랑" => b ? "이랑" : "랑", "이나/나" or "나/이나" => b ? "이나" : "나",
                _ => spec.Trim()
            };
        }

        public static string EvaluateFrenchElision(string followingText, string spec)
        {
            if (ExternalProvider != null) return ExternalProvider.EvaluateFrenchElision(followingText, spec);
            if (string.IsNullOrWhiteSpace(spec)) return "";
            bool elide = ShouldElide(followingText);
            string raw = spec.Trim();
            string res = raw.ToLowerInvariant() switch { "de" => elide ? "d'" : "de ", "le" or "la" => elide ? "l'" : raw.ToLowerInvariant() + " ", "que" => elide ? "qu'" : "que ", "du" => elide ? "de l'" : "du ", "au" => elide ? "à l'" : "au ", _ => raw + " " };
            return raw.Length > 0 && char.IsUpper(raw[0]) && res.Length > 0 ? char.ToUpperInvariant(res[0]) + res.Substring(1) : res;
        }

        public static string GetCldrPluralCategoryName(string localeCode, double value)
        {
            if (ExternalProvider != null) return ExternalProvider.GetCldrPluralCategoryName(localeCode, value);
            string lang = string.IsNullOrWhiteSpace(localeCode) ? "en" : localeCode.Trim().Replace('_', '-').Split('-')[0].ToLowerInvariant();
            double abs = Math.Abs(value);
            bool isInt = Math.Abs(abs - Math.Floor(abs)) < 1e-9;
            long i = (long)Math.Floor(abs);
            if (lang is "zh" or "ja" or "ko" or "th" or "vi" or "id") return "other";
            if (lang is "fr" or "pt") return (i == 0 || i == 1) ? "one" : "other";
            if (lang is "ru" or "uk") { if (!isInt) return "other"; long m10 = i % 10, m100 = i % 100; return (m10 == 1 && m100 != 11) ? "one" : (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) ? "few" : "many"; }
            if (lang == "pl") { if (!isInt) return "other"; if (i == 1) return "one"; long m10 = i % 10, m100 = i % 100; return (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) ? "few" : "many"; }
            return (isInt && i == 1) ? "one" : "other";
        }

        private static bool HasBatchim(string text, out bool isRieul)
        {
            isRieul = false;
            if (string.IsNullOrEmpty(text)) return false;
            bool inAngle = false;
            for (int i = text.Length - 1; i >= 0; i--)
            {
                char c = text[i];
                if (c == '>') { inAngle = true; continue; }
                if (c == '<') { inAngle = false; continue; }
                if (inAngle) continue;
                if (c >= 0xAC00 && c <= 0xD7A3) { int j = (c - 0xAC00) % 28; isRieul = j == 8; return j != 0; }
                if (c >= '0' && c <= '9') { isRieul = c is '1' or '7' or '8'; return c is '0' or '1' or '3' or '6' or '7' or '8'; }
                if (char.IsLetter(c)) { char u = char.ToUpperInvariant(c); isRieul = u == 'L'; return u is 'L' or 'M' or 'N' or 'R'; }
            }
            return false;
        }

        private static bool ShouldElide(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            int i = 0;
            while (i < text.Length)
            {
                if (text[i] == '<') { int cl = text.IndexOf('>', i + 1); i = cl >= 0 ? cl + 1 : text.Length; continue; }
                if (char.IsLetter(text[i]))
                {
                    int st = i; while (i < text.Length && (char.IsLetter(text[i]) || text[i] is '-' or '\'')) i++;
                    string w = text.Substring(st, i - st);
                    char f = char.ToLowerInvariant(w[0]);
                    if (f == 'h')
                    {
                        bool allUpper = true; for (int k = 0; k < w.Length; k++) if (char.IsLetter(w[k]) && !char.IsUpper(w[k])) { allUpper = false; break; }
                        return !allUpper && !AspiratedH.Contains(w);
                    }
                    if (f is 'y' or 'ÿ') return w.Length == 1 || "aàâæeéèêëiîïoôœuùûü".IndexOf(char.ToLowerInvariant(w[1])) < 0;
                    return "aàâæeéèêëiîïoôœuùûü".IndexOf(f) >= 0;
                }
                if (char.IsDigit(text[i])) return false;
                i++;
            }
            return false;
        }
    }
}
