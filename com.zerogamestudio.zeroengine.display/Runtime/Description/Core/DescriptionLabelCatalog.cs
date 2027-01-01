using System;
using System.Collections.Generic;
using System.Globalization;

namespace ZeroEngine.Description
{
    public static class DescriptionLabelKeys
    {
        public const string DefaultHostTableId = "UI_Content";
        public const string SectionGlossary = "DescSection_glossary";
        public const string SectionActionBreakdown = "DescSection_action-breakdown";
        public const string SectionBuildSources = "DescSection_build-sources";
        public const string SectionFormulaBreakdown = "DescSection_formula-breakdown";
        public const string SectionBuffState = "DescSection_buff-state";
        public const string SectionKeyDifference = "DescSection_key-diff";
        public const string LabelDuration = "DescLabel_Duration";
        public const string LabelMaxStacks = "DescLabel_MaxStacks";
        public const string LabelSecondsUnit = "DescLabel_SecondsUnit";
        public const string LabelFormulaPrefix = "DescLabel_FormulaPrefix";
        public const string LabelHitsCount = "DescLabel_HitsCount";
        public const string LabelPeak = "DescLabel_Peak";
        public const string DisclosureExpand = "DescDisclosure_Expand";
        public const string DisclosureCollapse = "DescDisclosure_Collapse";
        public const string AbilityCooldown = "ClassAbilityCooldown";
        public const string AbilityCooldownDuringAlternate = "ClassAbilityCooldownDuringUltimate";
        public const string AbilityActivationCost = "ClassAbilityActivationCost";
        public const string AbilityCostPerSecond = "ClassAbilityCostPerSecond";
        public const string AbilityConditionInstant = "DescAbilityCond_Instant";
        public const string AbilityConditionActionCancel = "DescAbilityCond_ActionCancel";
        public const string AbilityConditionUsableWhileStunned = "DescAbilityCond_UsableWhileStunned";

        /// <summary>Core 14 keys enforced by Gate 4 (<c>DescriptionRequiredKeysContract</c>); kept stable across minor releases.</summary>
        public static readonly string[] AllRequiredKeys =
        {
            SectionGlossary, SectionActionBreakdown, SectionBuildSources, SectionFormulaBreakdown, SectionBuffState, SectionKeyDifference,
            LabelDuration, LabelMaxStacks, LabelSecondsUnit, LabelFormulaPrefix, LabelHitsCount, LabelPeak, DisclosureExpand, DisclosureCollapse
        };

        /// <summary>All 21 keys indexed in the built-in 15-locale catalog (14 core Gate 4 keys + 7 optional-override ability metadata keys).</summary>
        public static readonly string[] AllBuiltInKeys =
        {
            SectionGlossary, SectionActionBreakdown, SectionBuildSources, SectionFormulaBreakdown, SectionBuffState, SectionKeyDifference,
            LabelDuration, LabelMaxStacks, LabelSecondsUnit, LabelFormulaPrefix, LabelHitsCount, LabelPeak, DisclosureExpand, DisclosureCollapse,
            AbilityCooldown, AbilityCooldownDuringAlternate, AbilityActivationCost, AbilityCostPerSecond,
            AbilityConditionInstant, AbilityConditionActionCancel, AbilityConditionUsableWhileStunned
        };
    }

    /// <summary>Compact table-driven 15-locale built-in catalog for Description UI labels with strict zh-Hans/zh-Hant separation.</summary>
    public static class DescriptionLabelCatalog
    {
        // Column order matches DescriptionLabelKeys.AllBuiltInKeys (0..20)
        private static readonly Dictionary<string, string[]> Rows = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["zh-CN"] = new[] { "术语", "伤害拆解", "构筑来源", "数值明细", "状态", "关键变化", "持续时间", "最大层数", "秒", "公式", "{0}段", "峰值", "{input:expand|fallback=[Alt]} 展开详情", "{input:expand|fallback=[Alt]} 收起详情", "冷却 {0}秒", "必杀期间冷却 {0}秒", "消耗", "每秒消耗", "瞬发", "动作中可用", "受击可放" },
            ["zh-TW"] = new[] { "術語", "傷害拆解", "構築來源", "數值明細", "狀態", "關鍵變化", "持續時間", "最大層數", "秒", "公式", "{0}段", "峰值", "{input:expand|fallback=[Alt]} 展開詳情", "{input:expand|fallback=[Alt]} 收起詳情", "冷卻 {0}秒", "必殺期間冷卻 {0}秒", "消耗", "每秒消耗", "瞬發", "動作中可用", "受擊可放" },
            ["en-US"] = new[] { "Glossary", "Damage Breakdown", "Build Sources", "Formula Breakdown", "Status", "Key Changes", "Duration", "Max Stacks", "s", "Formula", "{0} hits", "Peak", "{input:expand|fallback=[Alt]} Show Details", "{input:expand|fallback=[Alt]} Hide Details", "Cooldown {0}s", "During Ultimate: {0}s", "Cost", "Cost/s", "Instant", "Action Cancel", "Usable in Stun" },
            ["ja-JP"] = new[] { "用語", "ダメージ内訳", "ビルド構成", "計算式内訳", "ステータス", "主な変化", "持続時間", "最大スタック", "秒", "数式", "{0}ヒット", "最大", "{input:expand|fallback=[Alt]} 詳細を表示", "{input:expand|fallback=[Alt]} 詳細を閉じる", "クールダウン {0}秒", "必殺技中クールダウン {0}秒", "消費", "毎秒消費", "即時発動", "行動中可", "被弾時可" },
            ["ko-KR"] = new[] { "용어", "피해 상세", "빌드 출처", "계산식 상세", "상태", "주요 변경", "지속 시간", "최대 중첩", "초", "공식", "{0}회 타격", "최대", "{input:expand|fallback=[Alt]} 상세 보기", "{input:expand|fallback=[Alt]} 상세 닫기", "쿨다운 {0}초", "궁극기 중 쿨다운 {0}초", "소모", "초당 소모", "즉시 발동", "행동 중 가능", "경직 중 가능" },
            ["fr-FR"] = new[] { "Glossaire", "Détails des dégâts", "Sources du build", "Détail de la formule", "Statut", "Changements clés", "Durée", "Cumuls max", "s", "Formule", "{0} coups", "Pic", "{input:expand|fallback=[Alt]} Afficher les détails", "{input:expand|fallback=[Alt]} Masquer les détails", "Recharge {0} s", "Sous ultime : {0} s", "Coût", "Coût/s", "Instantané", "Annulation", "Utilisable étourdi" },
            ["de-DE"] = new[] { "Glossar", "Schadensaufschlüsselung", "Build-Quellen", "Formeldetails", "Status", "Wichtige Änderungen", "Dauer", "Max. Stapel", "s", "Formel", "{0} Treffer", "Spitze", "{input:expand|fallback=[Alt]} Details anzeigen", "{input:expand|fallback=[Alt]} Details ausblenden", "Abklingzeit {0} s", "Während Ult.: {0} s", "Kosten", "Kosten/s", "Sofort", "Abbrechbar", "Betäubt nutzbar" },
            ["es-ES"] = new[] { "Glosario", "Desglose de daño", "Fuentes de la build", "Desglose de fórmula", "Estado", "Cambios clave", "Duración", "Acumulaciones máx.", "s", "Fórmula", "{0} golpes", "Pico", "{input:expand|fallback=[Alt]} Mostrar detalles", "{input:expand|fallback=[Alt]} Ocultar detalles", "Enfriamiento {0} s", "Durante definitiva: {0} s", "Coste", "Coste/s", "Instantáneo", "Cancela acción", "Usable aturdido" },
            ["ru-RU"] = new[] { "Термины", "Разбор урона", "Источники билда", "Разбор формулы", "Статус", "Ключевые изменения", "Длительность", "Макс. стаков", "с", "Формула", "{0} уд.", "Пик", "{input:expand|fallback=[Alt]} Подробнее", "{input:expand|fallback=[Alt]} Скрыть подробности", "Перезарядка {0} с", "Во время ульты: {0} с", "Расход", "Расход/с", "Мгновенно", "Отмена действия", "В оглушении" },
            ["pt-BR"] = new[] { "Glossário", "Detalhes de dano", "Fontes da build", "Detalhes da fórmula", "Status", "Mudanças principais", "Duração", "Acúmulos máx.", "s", "Fórmula", "{0} golpes", "Pico", "{input:expand|fallback=[Alt]} Mostrar detalhes", "{input:expand|fallback=[Alt]} Ocultar detalhes", "Recarga {0}s", "Na Suprema: {0}s", "Custo", "Custo/s", "Instantâneo", "Cancela ação", "Usável atordoado" },
            ["it-IT"] = new[] { "Glossario", "Dettaglio danni", "Fonti della build", "Dettaglio formula", "Stato", "Modifiche chiave", "Durata", "Accumuli max", "s", "Formula", "{0} colpi", "Picco", "{input:expand|fallback=[Alt]} Mostra dettagli", "{input:expand|fallback=[Alt]} Nascondi dettagli", "Ricarica {0}s", "In Suprema: {0}s", "Costo", "Costo/s", "Istantaneo", "Annulla azione", "Usabile stordito" },
            ["nl-NL"] = new[] { "Begrippen", "Schadeoverzicht", "Buildbronnen", "Formuleoverzicht", "Status", "Belangrijkste wijzigingen", "Duur", "Max. stapels", "s", "Formule", "{0} treffers", "Piek", "{input:expand|fallback=[Alt]} Details tonen", "{input:expand|fallback=[Alt]} Details verbergen", "Afkoeltijd {0}s", "Tijdens ult: {0}s", "Kosten", "Kosten/s", "Direct", "Actie annuleren", "Bij stun bruikbaar" },
            ["pl-PL"] = new[] { "Słownik", "Rozbicie obrażeń", "Źródła buildu", "Rozbicie wzoru", "Status", "Kluczowe zmiany", "Czas trwania", "Maks. kumulacji", "s", "Wzór", "{0} traf.", "Szczyt", "{input:expand|fallback=[Alt]} Pokaż szczegóły", "{input:expand|fallback=[Alt]} Ukryj szczegóły", "Odnowienie {0}s", "Podczas ult.: {0}s", "Koszt", "Koszt/s", "Natychmiast", "Przerywa akcję", "W ogłuszeniu" },
            ["tr-TR"] = new[] { "Terimler", "Hasar Dökümü", "Dizilim Kaynakları", "Formül Dökümü", "Durum", "Önemli Değişiklikler", "Süre", "En fazla yük", "sn", "Formül", "{0} vuruş", "Zirve", "{input:expand|fallback=[Alt]} Ayrıntıları Göster", "{input:expand|fallback=[Alt]} Ayrıntıları Gizle", "Bekleme {0} sn", "Ultide: {0} sn", "Bedel", "Bedel/sn", "Anında", "Eylem iptali", "Sersemken kullanılabilir" },
            ["th-TH"] = new[] { "คำศัพท์", "รายละเอียดดาเมจ", "แหล่งที่มาของบิลด์", "รายละเอียดสูตร", "สถานะ", "การเปลี่ยนแปลงหลัก", "ระยะเวลา", "สแต็กสูงสุด", "วิ", "สูตร", "{0} ครั้ง", "สูงสุด", "{input:expand|fallback=[Alt]} แสดงรายละเอียด", "{input:expand|fallback=[Alt]} ซ่อนรายละเอียด", "คูลดาวน์ {0} วิ", "ระหว่างท่าไม้ตาย {0} วิ", "ใช้", "ใช้/วิ", "ใช้ทันที", "ขัดจังหวะได้", "ใช้ขณะชะงักได้" },
        };

        private static readonly Dictionary<string, int> KeyIndex = BuildIndex();
        private static Dictionary<string, int> BuildIndex()
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < DescriptionLabelKeys.AllBuiltInKeys.Length; i++) d[DescriptionLabelKeys.AllBuiltInKeys[i]] = i;
            return d;
        }

        public static IReadOnlyCollection<string> SupportedBuiltInLocales => Rows.Keys;

        public static string Resolve(string labelKey, string localeCode, ITemplateSource overrideSource = null, string overrideTableId = DescriptionLabelKeys.DefaultHostTableId)
        {
            if (string.IsNullOrWhiteSpace(labelKey)) return "";
            if (overrideSource != null && overrideSource.TryGetTemplate(string.IsNullOrWhiteSpace(overrideTableId) ? DescriptionLabelKeys.DefaultHostTableId : overrideTableId, labelKey, localeCode, out string custom) && !string.IsNullOrWhiteSpace(custom))
                return custom;
            string loc = NormalizeBuiltInLocale(localeCode);
            if (!KeyIndex.TryGetValue(labelKey, out int idx)) return labelKey;
            return Rows.TryGetValue(loc, out var row) ? row[idx] : Rows["en-US"][idx];
        }

        public static string FormatDuration(double seconds, string localeCode, CultureInfo culture = null, ITemplateSource overrideSource = null, string overrideTableId = DescriptionLabelKeys.DefaultHostTableId, string numberFormat = "0.#")
        {
            string loc = NormalizeBuiltInLocale(localeCode);
            string num = seconds.ToString(string.IsNullOrEmpty(numberFormat) ? "0.#" : numberFormat, culture ?? ResolveCulture(loc));
            string unit = Resolve(DescriptionLabelKeys.LabelSecondsUnit, loc, overrideSource, overrideTableId);
            return (loc.StartsWith("zh", StringComparison.OrdinalIgnoreCase) || loc.StartsWith("ja", StringComparison.OrdinalIgnoreCase) || loc.StartsWith("ko", StringComparison.OrdinalIgnoreCase)) ? num + unit : num + " " + unit;
        }

        public static string FormatFormulaTag(string formulaExpression, string localeCode, ITemplateSource overrideSource = null, string overrideTableId = DescriptionLabelKeys.DefaultHostTableId)
        {
            string loc = NormalizeBuiltInLocale(localeCode);
            string prefix = Resolve(DescriptionLabelKeys.LabelFormulaPrefix, loc, overrideSource, overrideTableId);
            return string.Equals(loc, "fr-FR", StringComparison.OrdinalIgnoreCase) ? $"[{prefix} : {formulaExpression}]" : $"[{prefix}: {formulaExpression}]";
        }

        public static string FormatHitsCount(int count, string localeCode, ITemplateSource overrideSource = null, string overrideTableId = DescriptionLabelKeys.DefaultHostTableId)
        {
            string loc = NormalizeBuiltInLocale(localeCode);
            if (overrideSource != null && overrideSource.TryGetTemplate(string.IsNullOrWhiteSpace(overrideTableId) ? DescriptionLabelKeys.DefaultHostTableId : overrideTableId, DescriptionLabelKeys.LabelHitsCount, loc, out string custom) && !string.IsNullOrWhiteSpace(custom))
                return string.Format(ResolveCulture(loc), custom, count);

            string cat = DescriptionGrammarEvaluator.GetCldrPluralCategoryName(loc, count);
            string fmt = loc switch
            {
                "en-US" => cat == "one" ? "{0} hit" : "{0} hits",
                "fr-FR" => cat == "one" ? "{0} coup" : "{0} coups",
                "ru-RU" => cat switch { "one" => "{0} удар", "few" => "{0} удара", _ => "{0} ударов" },
                "pl-PL" => cat switch { "one" => "{0} trafienie", "few" => "{0} trafienia", _ => "{0} trafień" },
                "es-ES" or "pt-BR" => cat == "one" ? "{0} golpe" : "{0} golpes",
                "it-IT" => cat == "one" ? "{0} colpo" : "{0} colpi",
                "nl-NL" => cat == "one" ? "{0} treffer" : "{0} treffers",
                _ => Resolve(DescriptionLabelKeys.LabelHitsCount, loc)
            };
            return string.Format(ResolveCulture(loc), fmt, count);
        }

        public static CultureInfo ResolveCulture(string localeCode)
        {
            try { return CultureInfo.GetCultureInfo(NormalizeBuiltInLocale(localeCode)); }
            catch { return CultureInfo.InvariantCulture; }
        }

        public static string NormalizeBuiltInLocale(string localeCode)
        {
            if (string.IsNullOrWhiteSpace(localeCode)) return "en-US";
            string norm = localeCode.Trim().Replace('_', '-');
            if (Rows.ContainsKey(norm)) return norm;
            string low = norm.ToLowerInvariant();
            if (low.StartsWith("zh", StringComparison.Ordinal))
                return (low.Contains("hant") || low.EndsWith("-tw") || low.EndsWith("-hk") || low.EndsWith("-mo")) ? "zh-TW" : "zh-CN";
            string lang = low.Split('-')[0];
            foreach (var k in Rows.Keys) if (k.StartsWith(lang + "-", StringComparison.OrdinalIgnoreCase)) return k;
            return "en-US";
        }
    }
}
