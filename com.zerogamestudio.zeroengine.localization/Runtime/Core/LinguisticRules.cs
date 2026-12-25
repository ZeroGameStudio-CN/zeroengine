using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ZeroEngine.Localization
{
    /// <summary>Korean postposition (조사) engine supporting Hangul batchim, ㄹ exception, and numeric endings.</summary>
    public static class KoreanGrammar
    {
        public static bool IsHangulSyllable(char c) => c >= 0xAC00 && c <= 0xD7A3;

        public static bool TryGetLastPronouncedCharacter(string text, out char ch)
        {
            ch = '\0'; if (string.IsNullOrEmpty(text)) return false;
            bool inAngle = false;
            for (int i = text.Length - 1; i >= 0; i--)
            {
                char c = text[i];
                if (c == '>') { inAngle = true; continue; }
                if (c == '<') { inAngle = false; continue; }
                if (!inAngle && (IsHangulSyllable(c) || char.IsLetterOrDigit(c))) { ch = c; return true; }
            }
            return false;
        }

        public static bool HasBatchim(string text, out bool isRieul)
        {
            isRieul = false; if (!TryGetLastPronouncedCharacter(text, out char c)) return false;
            if (IsHangulSyllable(c)) { int j = (c - 0xAC00) % 28; isRieul = j == 8; return j != 0; }
            if (c >= '0' && c <= '9') { isRieul = c is '1' or '7' or '8'; return c is '0' or '1' or '3' or '6' or '7' or '8'; }
            char u = char.ToUpperInvariant(c); isRieul = u == 'L'; return u is 'L' or 'M' or 'N' or 'R';
        }

        public static bool IsSupportedSpec(string spec) => !string.IsNullOrWhiteSpace(spec) && spec.Trim() is
            "을/를" or "를/을" or "이/가" or "가/이" or "은/는" or "는/은" or "과/와" or "와/과" or
            "으로/로" or "로/으로" or "아/야" or "야/아" or "이랑/랑" or "랑/이랑" or "이나/나" or "나/이나";

        public static string SelectParticle(string precedingText, string spec)
        {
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
    }

    /// <summary>French elision engine handling vowels, mute h, calibrated aspirated h, H-acronyms, and consonantal y+vowel.</summary>
    public static class FrenchGrammar
    {
        private static readonly HashSet<string> DefaultAspiratedH = new HashSet<string>(
            ("hache haches haie haine haler hall halls halo halos halte hamac hameau hanche handicap hangar hanter happer harangue harasser harceler hardi hareng haricot harnais harpe harpon harpons hasard hâte hâter hausse hausser haut haute hauteur havre heaume heaumes hennir héraut hérisser hérisson hernie héron héros hêtre heurter hibou hideux hiérarchie hisser hochet hollande homard honte honteux hoquet horde hors hotte houblon houe houille houle houppe houx hub hubs hublot huche hud huer huit huitième hurler hutte").Split(' '),
            StringComparer.OrdinalIgnoreCase);

        public static bool IsSupportedSpec(string spec) => !string.IsNullOrWhiteSpace(spec) && spec.Trim().ToLowerInvariant() is "de" or "le" or "la" or "que" or "du" or "au";

        public static bool ShouldElideBefore(string followingText, ISet<string> extraAspiratedH = null)
        {
            string word = ExtractFirstVisibleWord(followingText);
            if (string.IsNullOrEmpty(word)) return false;
            char f = char.ToLowerInvariant(word[0]);
            if (f == 'h')
            {
                bool allUp = true, anyL = false;
                foreach (char ch in word) if (char.IsLetter(ch)) { anyL = true; if (!char.IsUpper(ch)) { allUp = false; break; } }
                return !(anyL && allUp) && !DefaultAspiratedH.Contains(word) && (extraAspiratedH == null || !extraAspiratedH.Contains(word));
            }
            if (f is 'y' or 'ÿ') return word.Length == 1 || "aàâæeéèêëiîïoôœuùûü".IndexOf(char.ToLowerInvariant(word[1])) < 0;
            return "aàâæeéèêëiîïoôœuùûü".IndexOf(f) >= 0;
        }

        public static string SelectElision(string followingText, string spec, ISet<string> extraAspiratedH = null)
        {
            if (string.IsNullOrWhiteSpace(spec)) return "";
            bool elide = ShouldElideBefore(followingText, extraAspiratedH);
            string raw = spec.Trim();
            string res = raw.ToLowerInvariant() switch { "de" => elide ? "d'" : "de ", "le" or "la" => elide ? "l'" : raw.ToLowerInvariant() + " ", "que" => elide ? "qu'" : "que ", "du" => elide ? "de l'" : "du ", "au" => elide ? "à l'" : "au ", _ => raw + " " };
            return raw.Length > 0 && char.IsUpper(raw[0]) && res.Length > 0 ? char.ToUpperInvariant(res[0]) + res.Substring(1) : res;
        }

        public static string ExtractFirstVisibleWord(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int i = 0;
            while (i < text.Length)
            {
                if (text[i] == '<') { int cl = text.IndexOf('>', i + 1); i = cl >= 0 ? cl + 1 : text.Length; continue; }
                if (char.IsLetter(text[i])) { int st = i; while (i < text.Length && (char.IsLetter(text[i]) || text[i] is '-' or '\'')) i++; return text.Substring(st, i - st); }
                if (char.IsDigit(text[i])) return "";
                i++;
            }
            return "";
        }
    }

    public static class CldrPluralRules
    {
        public static LocalePluralCategory GetCardinalCategory(string localeCode, double value)
        {
            string lang = new LocaleId(localeCode).Language; if (string.IsNullOrEmpty(lang)) lang = "en";
            double abs = Math.Abs(value); bool isInt = Math.Abs(abs - Math.Floor(abs)) < 1e-9; long i = (long)Math.Floor(abs);
            if (lang is "zh" or "ja" or "ko" or "th" or "vi" or "id") return LocalePluralCategory.Other;
            if (lang is "fr" or "pt") return (i == 0 || i == 1) ? LocalePluralCategory.One : LocalePluralCategory.Other;
            if (lang is "ru" or "uk" or "pl")
            {
                if (!isInt) return LocalePluralCategory.Other;
                if (lang == "pl" && i == 1) return LocalePluralCategory.One;
                long m10 = i % 10, m100 = i % 100;
                if (lang != "pl" && m10 == 1 && m100 != 11) return LocalePluralCategory.One;
                return (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) ? LocalePluralCategory.Few : LocalePluralCategory.Many;
            }
            return (isInt && i == 1) ? LocalePluralCategory.One : LocalePluralCategory.Other;
        }
    }

    /// <summary>Unified UI formatter supporting {0}/{0:fmt}, CLDR {plural:0|...}, Korean {ko:...}, and French {fr:...}.</summary>
    public static class LocalizationMessageFormatter
    {
        public static string Format(string template, string localeCode, params object[] args) { TryFormat(template, localeCode, out string r, out _, args); return r; }

        public static bool TryFormat(string template, string localeCode, out string formatted, out string error, params object[] args)
        {
            error = null;
            if (string.IsNullOrEmpty(template)) { formatted = template ?? ""; return true; }
            var culture = LocaleRegistry.Default.GetProfileOrDefault(localeCode)?.Culture ?? CultureInfo.InvariantCulture;
            var segs = new List<(int Kind, string Text)>(8);
            var plain = new StringBuilder(template.Length);
            int i = 0;

            while (i < template.Length)
            {
                char c = template[i];
                if (c == '{')
                {
                    if (i + 1 < template.Length && template[i + 1] == '{') { plain.Append('{'); i += 2; continue; }
                    int close = FindBrace(template, i);
                    if (close < 0) { error = "Unclosed '{'."; formatted = template; return false; }
                    string inner = template.Substring(i + 1, close - i - 1); i = close + 1;

                    if (inner.StartsWith("ko:", StringComparison.OrdinalIgnoreCase) || inner.StartsWith("fr:", StringComparison.OrdinalIgnoreCase))
                    {
                        if (plain.Length > 0) { segs.Add((0, plain.ToString())); plain.Clear(); }
                        segs.Add((inner.StartsWith("ko:", StringComparison.OrdinalIgnoreCase) ? 1 : 2, inner.Substring(3).Trim()));
                        continue;
                    }
                    if (inner.StartsWith("plural:", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!EvalPlural(inner.Substring(7), localeCode, culture, args, out string br, out error)) { formatted = template; return false; }
                        plain.Append(br); continue;
                    }
                    int col = inner.IndexOf(':');
                    string head = (col >= 0 ? inner.Substring(0, col) : inner).Trim(), fmt = col >= 0 ? inner.Substring(col + 1) : null;
                    if (!int.TryParse(head, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) || idx < 0 || args == null || idx >= args.Length)
                    { error = $"Invalid or missing arg '{{{inner}}}'."; formatted = template; return false; }
                    object v = args[idx];
                    plain.Append(v == null ? "" : (!string.IsNullOrEmpty(fmt) && v is IFormattable fm ? fm.ToString(fmt, culture) : Convert.ToString(v, culture)));
                    continue;
                }
                if (c == '}' && i + 1 < template.Length && template[i + 1] == '}') { plain.Append('}'); i += 2; continue; }
                plain.Append(c); i++;
            }
            if (plain.Length > 0) segs.Add((0, plain.ToString()));

            var sb = new StringBuilder(template.Length + 8);
            for (int s = 0; s < segs.Count; s++)
            {
                if (segs[s].Kind == 0) sb.Append(segs[s].Text);
                else if (segs[s].Kind == 1) sb.Append(KoreanGrammar.SelectParticle(sb.ToString(), segs[s].Text));
                else { string nxt = ""; for (int n = s + 1; n < segs.Count; n++) if (segs[n].Kind == 0 && !string.IsNullOrWhiteSpace(segs[n].Text)) { nxt = segs[n].Text; break; } sb.Append(FrenchGrammar.SelectElision(nxt, segs[s].Text)); }
            }
            formatted = sb.ToString(); return true;
        }

        public static void AnalyzeTemplate(string template, HashSet<int> argIndices, List<string> errors)
        {
            if (string.IsNullOrEmpty(template)) return;
            for (int i = 0; i < template.Length; i++)
            {
                if (template[i] != '{') continue;
                if (i + 1 < template.Length && template[i + 1] == '{') { i++; continue; }
                int close = FindBrace(template, i);
                if (close < 0) { errors.Add("unclosed-format-brace"); return; }
                string inner = template.Substring(i + 1, close - i - 1); i = close;

                if (inner.StartsWith("ko:", StringComparison.OrdinalIgnoreCase)) { if (!KoreanGrammar.IsSupportedSpec(inner.Substring(3))) errors.Add($"unsupported-ko-spec:{inner}"); continue; }
                if (inner.StartsWith("fr:", StringComparison.OrdinalIgnoreCase)) { if (!FrenchGrammar.IsSupportedSpec(inner.Substring(3))) errors.Add($"unsupported-fr-spec:{inner}"); continue; }
                if (inner.StartsWith("plural:", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = SplitTop(inner.Substring(7), '|');
                    string sel = parts.Count > 0 ? parts[0].Trim() : "";
                    if (parts.Count < 2 || sel.Length == 0) { errors.Add($"invalid-plural-spec:{inner}"); continue; }
                    if (int.TryParse(sel, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) && idx >= 0) argIndices.Add(idx);
                    bool hasOther = false;
                    for (int p = 1; p < parts.Count; p++) { int eq = parts[p].IndexOf('='); if (eq <= 0) continue; if (parts[p].Substring(0, eq).Trim().Equals("other", StringComparison.OrdinalIgnoreCase)) hasOther = true; AnalyzeTemplate(parts[p].Substring(eq + 1), argIndices, errors); }
                    if (!hasOther) errors.Add("missing-plural-other-branch");
                    continue;
                }
                int col = inner.IndexOf(':');
                if (int.TryParse((col >= 0 ? inner.Substring(0, col) : inner).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pos) && pos >= 0) argIndices.Add(pos);
            }
        }

        private static bool EvalPlural(string body, string loc, CultureInfo culture, object[] args, out string text, out string err)
        {
            err = null; text = null;
            var parts = SplitTop(body, '|');
            if (parts.Count < 2 || !int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) || args == null || idx < 0 || idx >= args.Length) { err = $"Invalid plural '{body}'."; return false; }
            double num = Convert.ToDouble(args[idx], CultureInfo.InvariantCulture);
            string cat = CldrPluralRules.GetCardinalCategory(loc, num).ToString().ToLowerInvariant(), exact = "=" + num.ToString("0.########", CultureInfo.InvariantCulture);
            string chosen = null, other = null;
            for (int p = 1; p < parts.Count; p++)
            {
                int eq = parts[p].IndexOf('='); if (eq <= 0) continue;
                string k = parts[p].Substring(0, eq).Trim().ToLowerInvariant(), v = parts[p].Substring(eq + 1);
                if (k == exact) { chosen = v; break; }
                if (k == cat && chosen == null) chosen = v;
                if (k == "other") other = v;
            }
            string numStr = args[idx] is IFormattable fm ? fm.ToString("0.########", culture) : Convert.ToString(args[idx], culture);
            return TryFormat((chosen ?? other ?? "").Replace("#", numStr), loc, out text, out err, args);
        }

        private static int FindBrace(string s, int open) { int d = 0; for (int i = open; i < s.Length; i++) { if (s[i] == '{') d++; else if (s[i] == '}' && --d == 0) return i; } return -1; }
        private static List<string> SplitTop(string s, char sep) { var l = new List<string>(); int d = 0, st = 0; for (int i = 0; i < s.Length; i++) { if (s[i] == '{') d++; else if (s[i] == '}' && d > 0) d--; else if (s[i] == sep && d == 0) { l.Add(s.Substring(st, i - st)); st = i + 1; } } l.Add(s.Substring(st)); return l; }
    }

    /// <summary>Calibrated pure-C# linguistic and structural quality linters shared by CI and Editor gates.</summary>
    public static class LinguisticLinters
    {
        private static readonly Regex KoBracketRx = new Regex(@"\[([^\]\r\n]+)\](을|를|이|가|은|는|과|와|으로|로)(?=[\s.,!?;:\)\]\r\n]|$)", RegexOptions.Compiled);
        private static readonly Regex KoTagParticleRx = new Regex(@"(\{[a-zA-Z][a-zA-Z0-9_-]*:[^}]+\}|<[^/\s>][^>]*>)(을|를|이|가|은|는|과|와|으로|로)(?=[\s.,!?;:\)\]\r\n]|$)", RegexOptions.Compiled);
        private static readonly Regex TagStripRx = new Regex(@"<[^>]+>|\{[a-zA-Z][a-zA-Z0-9_-]*:[^}|]+(?:\|[^}]*)?\}", RegexOptions.Compiled);
        private static readonly Regex SurfaceTextRx = new Regex(@"\|text=([^|}]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex FrClashRx = new Regex(@"\b(de|le|la|que)\s+([aàâæeéèêëiîïoôœuùûüyÿh][a-zàâæéèêëîïôœùûüÿ-]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex CjkPunctRx = new Regex(@"[【】「」『』（）《》〈〉，。、：；！？]", RegexOptions.Compiled);
        private static readonly Regex CjkIdeoRx = new Regex(@"[\u4E00-\u9FFF]", RegexOptions.Compiled);
        private static readonly Regex UnfinishedRx = new Regex(@"(?<![A-Za-z0-9_])(?:TODO|TBD|FIXME|WIP|XXX)(?![A-Za-z0-9_])|\[MISSING\]|\?\?\?+", RegexOptions.Compiled);
        private static readonly Regex BareTagRx = new Regex(@"\{([a-zA-Z][a-zA-Z0-9_-]*):([^}|]+)\}|<([a-zA-Z][a-zA-Z0-9_=-]*)>", RegexOptions.Compiled);
        private static readonly HashSet<string> TmpTags = new HashSet<string>("b i u s color size nobr noparse mark align link style alpha cspace indent line-height line-indent margin mspace pos rotate scale smallcaps uppercase lowercase sub sup voffset width".Split(' '), StringComparer.OrdinalIgnoreCase);

        // 489 verified Simplified-only characters (471 GB2312-minus-Big5 + 18 core SC-only UI/game chars)
        private static readonly HashSet<char> VerifiedScOnly = new HashSet<char>(
            "设装伤击续层术换载档语钮显战敌护闪叠减获动杀词标签键长详数来态变剧冻烧铁银铜枪剑弹药币钻经验级务奖励库图关难开暂频画质帧认删应领购锻锁选简单双点个为进无时间说讲话读写见观觉记忆识习练测计统总轻远边际线区场馆营镇岛陆矿树叶鸟兽龙凤鱼灵电风雾尘炽灭终顶侧环链笼门墙桥车轮马骑飞跃斩挥掷诱猎潜侦捡弃赠买卖赚赔费税贷债账证铭纹阵仪约联帮团编阶职勋誉衔称声恶赏悬缉狱罚审辩传伟伪伦侠侨储倾亿仅仓们会伞俩俪俭偿备国围圆块坚坛坝坞坟坠垄垒垫头夹夺奋妆妇妈娱学宝实宪宫对将届书权楼汉汇灯执扩扫扬抢报拟拥拦拧拨择挡挣挤损捣摊撑撵攒从众产亲侣宠宽宾寝寻导寿尔尽属岗峡帅师帐帜带广庆庙庞废张弥弯当录彻径忧恋恳恼悦悯惧惨惩惫惬惭惮惯愤慑戏敛斋断旧晋晓畅杂条杨枫柠栈栋栏样梦检椭榄荣桨横樱橱欢欧歼殁残殒殓殡殴毁毕毙毡氢汤汹沟沧沪泽济浏浑浓浜涛涝涞涟涡涣涤润涧涨涩渊渐渔渗温湾湿溃溅滤滥滨滩滞渍澜濒灾灿炉炜炼烂烦热焕焖焘页项顺须顽顾顿颁颂预颅颇颈颗题颜额飘饥饭饮饰饱饲饵饶饺饼饿馁馋驯驰驱驳驴驶驻驼驾驿骂骄骆骇骋骏骗骚骤髅鬓鲁鲜鲤鲸鳄鸡鸣鸥鸦鸭鸯鸳鸿鸽鹅鹤鹰麦黄齐齿龄龟体确与听气圣网价优坏宁机怀惊愿极构柜");

        public static string ExtractVisibleProse(string text) => string.IsNullOrEmpty(text) ? "" : TagStripRx.Replace(text, m => { var sm = SurfaceTextRx.Match(m.Value); return sm.Success ? " " + sm.Groups[1].Value + " " : " "; });

        public static bool ContainsLiteralEscapeArtifact(string text, out string artifact)
        { artifact = null; if (!string.IsNullOrEmpty(text)) for (int i = 0; i < text.Length - 1; i++) if (text[i] == '\\' && text[i + 1] is 'n' or 'r' or 't') { artifact = "\\" + text[i + 1]; return true; } return false; }

        public static List<string> FindKoreanBracketParticleMismatches(string text)
        {
            var list = new List<string>(); if (string.IsNullOrEmpty(text)) return list;
            foreach (Match m in KoBracketRx.Matches(text))
            {
                string n = m.Groups[1].Value, p = m.Groups[2].Value;
                string exp = KoreanGrammar.SelectParticle(n, p switch { "을" or "를" => "을/를", "이" or "가" => "이/가", "은" or "는" => "은/는", "과" or "와" => "과/와", _ => "으로/로" });
                if (p != exp) list.Add($"[{n}]{p} -> [{n}]{exp}");
            }
            return list;
        }

        public static List<string> FindKoreanHardcodedParticlesAfterTags(string text)
        {
            var list = new List<string>(); if (string.IsNullOrEmpty(text)) return list;
            foreach (Match m in KoTagParticleRx.Matches(text))
            {
                string tag = m.Groups[1].Value;
                if (tag.StartsWith("{ko:", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("{fr:", StringComparison.OrdinalIgnoreCase)) continue;
                if (tag[0] == '<' && TmpTags.Contains(TagName(tag.Substring(1, tag.Length - 2)))) continue;
                list.Add(m.Value);
            }
            return list;
        }

        public static List<string> FindFrenchElisionClashes(string text)
        {
            var list = new List<string>(); if (string.IsNullOrEmpty(text)) return list;
            foreach (Match m in FrClashRx.Matches(text)) if (FrenchGrammar.ShouldElideBefore(m.Groups[2].Value)) list.Add(m.Value);
            return list;
        }

        public static bool ContainsCjkPunctuation(string text, out string sample) { sample = null; if (string.IsNullOrEmpty(text)) return false; var m = CjkPunctRx.Match(text); if (!m.Success) return false; sample = m.Value; return true; }
        public static bool ContainsUntranslatedCjkInNonCjk(string text, LocaleProfile p) => !string.IsNullOrEmpty(text) && (p == null || p.Id.Script is not (LocaleScript.Hans or LocaleScript.Hant or LocaleScript.Jpan)) && CjkIdeoRx.IsMatch(ExtractVisibleProse(text));

        public static List<string> FindSimplifiedTokensInTraditionalChinese(string text)
        {
            var res = new List<string>(); if (string.IsNullOrEmpty(text)) return res;
            var seen = new HashSet<char>();
            foreach (char c in ExtractVisibleProse(text)) if (VerifiedScOnly.Contains(c) && seen.Add(c)) res.Add(c.ToString());
            return res;
        }

        public static List<string> FindUnbalancedRichTextTags(string text)
        {
            var issues = new List<string>(); if (string.IsNullOrEmpty(text) || text.IndexOf('<') < 0) return issues;
            var stack = new Stack<string>(); bool noParse = false; int i = 0;
            while (i < text.Length)
            {
                int o = text.IndexOf('<', i); if (o < 0) break;
                int c = text.IndexOf('>', o + 1); if (c < 0) break;
                string inner = text.Substring(o + 1, c - o - 1).Trim(); i = c + 1;
                if (inner.Length == 0 || inner.EndsWith("/", StringComparison.Ordinal)) continue;
                bool closing = inner[0] == '/'; string name = TagName(closing ? inner.Substring(1) : inner);
                if (!TmpTags.Contains(name)) continue;
                if (noParse) { if (closing && name.Equals("noparse", StringComparison.OrdinalIgnoreCase)) { noParse = false; if (stack.Count > 0) stack.Pop(); } continue; }
                if (!closing) { stack.Push(name); if (name.Equals("noparse", StringComparison.OrdinalIgnoreCase)) noParse = true; }
                else if (stack.Count == 0) issues.Add($"orphan-closing:</{name}>");
                else if (!stack.Peek().Equals(name, StringComparison.OrdinalIgnoreCase)) issues.Add($"mismatched-closing:</{name}>(expected </{stack.Peek()}>)");
                else stack.Pop();
            }
            while (stack.Count > 0) issues.Add($"unclosed-tag:<{stack.Pop()}>");
            return issues;
        }

        public static List<string> FindUnfinishedPlaceholderTokens(string text, string refText = null)
        {
            var hits = new List<string>(); if (string.IsNullOrEmpty(text)) return hits;
            foreach (Match m in UnfinishedRx.Matches(text)) if (string.IsNullOrEmpty(refText) || refText.IndexOf(m.Value, StringComparison.Ordinal) < 0) hits.Add(m.Value);
            return hits;
        }

        public static List<string> FindObliqueCaseInflectionRisks(string text, LocaleProfile prof)
        {
            var risks = new List<string>(); if (string.IsNullOrEmpty(text) || prof == null || !prof.Grammar.HasObliqueCaseInflection) return risks;
            string[] preps = prof.Id.Language switch { "ru" => "от для при после из-за против с к на под без".Split(' '), "pl" => "od dla przy po przez z na do bez".Split(' '), "de" => "mit durch von für bei nach gegen aus".Split(' '), _ => Array.Empty<string>() };
            foreach (Match m in BareTagRx.Matches(text))
            {
                if (m.Value.StartsWith("{ko:", StringComparison.OrdinalIgnoreCase) || m.Value.StartsWith("{fr:", StringComparison.OrdinalIgnoreCase) || m.Value.StartsWith("{plural:", StringComparison.OrdinalIgnoreCase) || m.Value.StartsWith("{input:", StringComparison.OrdinalIgnoreCase)) continue;
                if (m.Value[0] == '<' && TmpTags.Contains(TagName(m.Value.Substring(1, m.Value.Length - 2)))) continue;
                int end = m.Index - 1; while (end >= 0 && (char.IsWhiteSpace(text[end]) || text[end] is '[' or '(')) end--;
                int st = end; while (st >= 0 && (char.IsLetter(text[st]) || text[st] == '-')) st--;
                if (end < st + 1) continue;
                string prev = text.Substring(st + 1, end - st);
                if (Array.Exists(preps, p => p.Equals(prev, StringComparison.OrdinalIgnoreCase))) risks.Add($"{prev} {m.Value}");
            }
            return risks;
        }

        private static string TagName(string inner) { int sep = inner.IndexOfAny(new[] { '=', ' ', '\t' }); return (sep >= 0 ? inner.Substring(0, sep) : inner).Trim(); }
    }
}
