using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ZeroEngine.Localization
{
    public sealed class GlossaryTermEntry
    {
        private readonly Dictionary<string, string> _canonical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string[]> _allowed = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string[]> _bodyAllowed = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string[]> _forbidden = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        public GlossaryTermEntry(string conceptId, string domain = "general", IReadOnlyDictionary<string, string> canonicalByLocale = null, LocKey sourceAnchor = default, IReadOnlyDictionary<string, IReadOnlyList<string>> allowedVariantsByLocale = null, IReadOnlyDictionary<string, IReadOnlyList<string>> forbiddenTermsByLocale = null, int? maxUiLength = null, string notes = null, IReadOnlyList<LocKey> extraAnchors = null, bool enforceInBodyText = false, IReadOnlyDictionary<string, IReadOnlyList<string>> bodyAllowedVariantsByLocale = null)
        {
            ConceptId = (conceptId ?? "").Trim(); Domain = string.IsNullOrWhiteSpace(domain) ? "general" : domain.Trim();
            MaxUiLength = maxUiLength; Notes = notes ?? ""; EnforceInBodyText = enforceInBodyText;
            var anchors = new List<LocKey>();
            if (sourceAnchor.IsValid) anchors.Add(sourceAnchor);
            if (extraAnchors != null) foreach (var a in extraAnchors) if (a.IsValid && !anchors.Contains(a)) anchors.Add(a);
            SourceAnchors = anchors;
            if (canonicalByLocale != null) foreach (var p in canonicalByLocale) { string l = LocaleId.Normalize(p.Key); if (l.Length > 0 && !string.IsNullOrWhiteSpace(p.Value)) _canonical[l] = p.Value.Trim(); }
            Copy(allowedVariantsByLocale, _allowed); Copy(bodyAllowedVariantsByLocale, _bodyAllowed); Copy(forbiddenTermsByLocale, _forbidden);
        }

        public string ConceptId { get; }
        public string Domain { get; }
        public LocKey SourceAnchor => SourceAnchors.Count > 0 ? SourceAnchors[0] : default;
        public IReadOnlyList<LocKey> SourceAnchors { get; }
        public bool EnforceInBodyText { get; }
        public IReadOnlyDictionary<string, string> CanonicalByLocale => _canonical;
        public IReadOnlyDictionary<string, string[]> AllowedVariantsByLocale => _allowed;
        public IReadOnlyDictionary<string, string[]> BodyAllowedVariantsByLocale => _bodyAllowed;
        public IReadOnlyDictionary<string, string[]> ForbiddenTermsByLocale => _forbidden;
        public int? MaxUiLength { get; }
        public string Notes { get; }
        public bool IsDialogueOnlyDomain => Domain.StartsWith("dialogue", StringComparison.OrdinalIgnoreCase) || Domain.StartsWith("outrun", StringComparison.OrdinalIgnoreCase);
        public bool AppliesToDialogues => IsDialogueOnlyDomain || Domain.StartsWith("bridge", StringComparison.OrdinalIgnoreCase) || Domain.StartsWith("shared", StringComparison.OrdinalIgnoreCase);
        public bool TryGetCanonical(string loc, out string term) { term = null; string l = LocaleId.Normalize(loc); return l.Length > 0 && _canonical.TryGetValue(l, out term); }
        public IReadOnlyList<string> GetAllowedVariants(string loc) => _allowed.TryGetValue(LocaleId.Normalize(loc), out var a) ? a : Array.Empty<string>();
        public IReadOnlyList<string> GetBodyAllowedVariants(string loc) => _bodyAllowed.TryGetValue(LocaleId.Normalize(loc), out var a) ? a : Array.Empty<string>();
        public IReadOnlyList<string> GetForbiddenTerms(string loc) => _forbidden.TryGetValue(LocaleId.Normalize(loc), out var f) ? f : Array.Empty<string>();
        private static void Copy(IReadOnlyDictionary<string, IReadOnlyList<string>> src, Dictionary<string, string[]> dst) { if (src == null) return; foreach (var p in src) { string l = LocaleId.Normalize(p.Key); if (l.Length == 0 || p.Value == null) continue; var c = p.Value.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToArray(); if (c.Length > 0) dst[l] = c; } }
    }

    public sealed class LocalizationGlossary
    {
        public static LocalizationGlossary Empty { get; } = new LocalizationGlossary(Array.Empty<GlossaryTermEntry>());
        private readonly Dictionary<string, GlossaryTermEntry> _byId = new Dictionary<string, GlossaryTermEntry>(StringComparer.OrdinalIgnoreCase);

        public LocalizationGlossary(IEnumerable<GlossaryTermEntry> terms)
        {
            var list = new List<GlossaryTermEntry>();
            if (terms != null) foreach (var t in terms) { if (t == null || string.IsNullOrEmpty(t.ConceptId)) continue; if (!_byId.ContainsKey(t.ConceptId)) list.Add(t); _byId[t.ConceptId] = t; }
            Terms = list;
        }

        public IReadOnlyList<GlossaryTermEntry> Terms { get; }
        public int Count => Terms.Count;
        public bool TryGet(string conceptId, out GlossaryTermEntry entry) => _byId.TryGetValue(conceptId ?? "", out entry);

        public void Validate(LocalizationAuditContext ctx)
        {
            if (ctx == null || Terms.Count == 0) return;
            var locales = ctx.ReleaseLocales; var reg = ctx.Registry;
            string refLoc = LocaleId.Normalize(ctx.Manifest.ReferenceLocale);
            int anchorsChecked = 0;

            if (ctx.ActiveCatalog != null)
            {
                var cat = ctx.ActiveCatalog;
                var tableBodyTerms = Terms.Where(t => !t.IsDialogueOnlyDomain && t.EnforceInBodyText && t.TryGetCanonical(refLoc, out _)).ToList();
                var tableForbidTerms = Terms.Where(t => !t.IsDialogueOnlyDomain && t.ForbiddenTermsByLocale.Count > 0).ToList();

                foreach (var term in Terms)
                    foreach (var anc in term.SourceAnchors)
                    {
                        anchorsChecked++;
                        if (!cat.TryGetTable(anc.TableId, out var ancTbl))
                        {
                            ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.GlossaryConsistency, "glossary-anchor-missing", anc.TableId, anc.EntryKey, "*", $"Term '{term.ConceptId}' anchor '{anc}' references missing table '{anc.TableId}'.");
                            continue;
                        }
                        bool anyLocalePresent = false;
                        foreach (var loc in locales)
                        {
                            if (!term.TryGetCanonical(loc, out string canon)) continue;
                            if (!ancTbl.TryGetExact(anc.EntryKey, loc, out string act) || string.IsNullOrWhiteSpace(act))
                            {
                                ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.GlossaryConsistency, "glossary-anchor-missing", anc.TableId, anc.EntryKey, loc, $"Term '{term.ConceptId}' anchor '{anc}' is missing or empty in [{loc}].");
                                continue;
                            }
                            anyLocalePresent = true;
                            string tr = act.Trim();
                            // Anchors accept ONLY Canonical or Allowed (never BodyAllowed) so body inflections/compounds cannot mask distinct UI labels.
                            if (!tr.Equals(canon, StringComparison.Ordinal) && !term.GetAllowedVariants(loc).Any(v => tr.Equals(v, StringComparison.Ordinal)))
                                ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.GlossaryConsistency, "glossary-anchor-mismatch", anc.TableId, anc.EntryKey, loc, $"Term '{term.ConceptId}' expects '{canon}' in [{loc}] but anchor '{anc}' has '{tr}'.");
                            if (term.MaxUiLength.HasValue && tr.Length > term.MaxUiLength.Value)
                                ctx.Emit(LocalizationAuditSeverity.Warning, LocalizationAuditGateId.GlossaryConsistency, "glossary-max-length", anc.TableId, anc.EntryKey, loc, $"Term '{term.ConceptId}' ({tr.Length}) exceeds MaxUiLength={term.MaxUiLength.Value}.");
                        }
                        if (!anyLocalePresent && locales.Count > 0 && !ancTbl.Keys.Contains(anc.EntryKey, StringComparer.Ordinal))
                            ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.GlossaryConsistency, "glossary-anchor-missing", anc.TableId, anc.EntryKey, "*", $"Term '{term.ConceptId}' anchor '{anc}' key does not exist in table '{anc.TableId}'.");
                    }

                if (tableForbidTerms.Count > 0 || tableBodyTerms.Count > 0)
                {
                    foreach (var tid in cat.TableIds)
                    {
                        if (!cat.TryGetTable(tid, out var tbl)) continue;
                        foreach (var key in tbl.Keys)
                        {
                            tbl.TryGetExact(key, refLoc, out string refText);
                            foreach (var loc in locales)
                            {
                                if (!tbl.TryGetExact(key, loc, out string cell) || string.IsNullOrWhiteSpace(cell)) continue;
                                bool wb = !reg.GetProfileOrDefault(loc).IsCjk;
                                foreach (var term in tableForbidTerms) foreach (var fb in term.GetForbiddenTerms(loc))
                                    if (ContainsTerm(cell, fb, wb)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.GlossaryConsistency, "glossary-forbidden-term", tid, key, loc, $"Contains forbidden '{fb}' for '{term.ConceptId}'.");
                                if (string.IsNullOrWhiteSpace(refText) || tableBodyTerms.Count == 0 || loc.Equals(refLoc, StringComparison.OrdinalIgnoreCase)) continue;
                                bool rwb = !reg.GetProfileOrDefault(refLoc).IsCjk;
                                foreach (var term in tableBodyTerms)
                                {
                                    if (!term.TryGetCanonical(refLoc, out string rc) || !term.TryGetCanonical(loc, out string lc) || !ContainsTerm(refText, rc, rwb)) continue;
                                    if (!ContainsTerm(cell, lc, wb) && !term.GetAllowedVariants(loc).Any(v => ContainsTerm(cell, v, wb)) && !term.GetBodyAllowedVariants(loc).Any(v => ContainsTerm(cell, v, wb)))
                                        ctx.Emit(LocalizationAuditSeverity.Warning, LocalizationAuditGateId.GlossaryConsistency, "glossary-body-term-drift", tid, key, loc, $"Ref mentions '{rc}' ({term.ConceptId}) but [{loc}] omits '{lc}'.");
                                }
                            }
                        }
                    }
                }
            }

            // Domain-scoped dialogue glossary validation (dialogue.* / outrun.* / bridge.* / shared.*)
            if (ctx.Input?.DialogueSources != null)
            {
                var dlgForbid = Terms.Where(t => t.AppliesToDialogues && t.ForbiddenTermsByLocale.Count > 0).ToList();
                var dlgBody = Terms.Where(t => t.AppliesToDialogues && t.EnforceInBodyText && t.TryGetCanonical(refLoc, out _)).ToList();
                if (dlgForbid.Count > 0 || dlgBody.Count > 0)
                {
                    bool rwb = !reg.GetProfileOrDefault(refLoc).IsCjk;
                    foreach (var src in ctx.Input.DialogueSources.Where(s => s != null))
                    {
                        string srcName = string.IsNullOrEmpty(src.SourceName) ? "Dialogue" : src.SourceName;
                        foreach (var n in src.EnumerateNodes().Where(n => n != null))
                        {
                            string nodeKey = $"{n.ConversationId}:{n.EntryId}";
                            foreach (var loc in locales)
                            {
                                bool wb = !reg.GetProfileOrDefault(loc).IsCjk;
                                string dText = loc.Equals(refLoc, StringComparison.OrdinalIgnoreCase)
                                    ? n.DefaultDialogueText
                                    : (n.LocalizedDialogueText.TryGetValue(loc, out var dv) ? dv : null);
                                if (!string.IsNullOrWhiteSpace(dText))
                                    ScanDialogueCell(ctx, srcName, nodeKey, loc, wb, rwb, refLoc, n.DefaultDialogueText, dText, dlgForbid, dlgBody);
                                if (n.IsPlayerNode)
                                {
                                    string mText = loc.Equals(refLoc, StringComparison.OrdinalIgnoreCase)
                                        ? n.DefaultMenuText
                                        : (n.LocalizedMenuText.TryGetValue(loc, out var mv) ? mv : null);
                                    if (!string.IsNullOrWhiteSpace(mText))
                                        ScanDialogueCell(ctx, srcName, nodeKey + "#menu", loc, wb, rwb, refLoc, n.DefaultMenuText, mText, dlgForbid, dlgBody);
                                }
                            }
                        }
                    }
                }
            }

            ctx.RecordGlossaryCoverage(Terms.Count, anchorsChecked);
        }

        private static void ScanDialogueCell(LocalizationAuditContext ctx, string srcName, string nodeKey, string loc, bool wb, bool rwb, string refLoc, string refText, string cell, List<GlossaryTermEntry> forbidTerms, List<GlossaryTermEntry> bodyTerms)
        {
            foreach (var term in forbidTerms) foreach (var fb in term.GetForbiddenTerms(loc))
                if (ContainsTerm(cell, fb, wb)) ctx.Emit(LocalizationAuditSeverity.Error, LocalizationAuditGateId.GlossaryConsistency, "glossary-dialogue-forbidden-term", srcName, nodeKey, loc, $"Dialogue contains forbidden '{fb}' for '{term.ConceptId}'.");
            if (string.IsNullOrWhiteSpace(refText) || bodyTerms.Count == 0 || loc.Equals(refLoc, StringComparison.OrdinalIgnoreCase)) return;
            foreach (var term in bodyTerms)
            {
                if (!term.TryGetCanonical(refLoc, out string rc) || !term.TryGetCanonical(loc, out string lc) || !ContainsTerm(refText, rc, rwb)) continue;
                if (!ContainsTerm(cell, lc, wb) && !term.GetAllowedVariants(loc).Any(v => ContainsTerm(cell, v, wb)) && !term.GetBodyAllowedVariants(loc).Any(v => ContainsTerm(cell, v, wb)))
                    ctx.Emit(LocalizationAuditSeverity.Warning, LocalizationAuditGateId.GlossaryConsistency, "glossary-dialogue-body-drift", srcName, nodeKey, loc, $"Dialogue ref mentions '{rc}' ({term.ConceptId}) but [{loc}] omits '{lc}'.");
            }
        }

        public List<LocalizationAuditFinding> ValidateCatalog(ILocalizationCatalog catalog, IReadOnlyList<string> releaseLocales, string referenceLocale = "zh-CN", LocalizationAuditManifest manifest = null, LocaleRegistry registry = null)
        {
            var findings = new List<LocalizationAuditFinding>();
            var m = manifest ?? new LocalizationAuditManifest { ReferenceLocale = referenceLocale, ReleaseLocales = releaseLocales?.ToList() ?? new List<string>() };
            Validate(new LocalizationAuditContext(m, new LocalizationAuditInput { RuntimeCatalog = catalog, Glossary = this, Registry = registry }, catalog, releaseLocales ?? Array.Empty<string>(), registry ?? LocaleRegistry.Default, findings));
            return findings;
        }

        private static bool ContainsTerm(string text, string term, bool wb)
        {
            int idx = 0;
            while ((idx = text.IndexOf(term, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                if (!wb || ((idx == 0 || !char.IsLetterOrDigit(text[idx - 1])) && (idx + term.Length >= text.Length || !char.IsLetterOrDigit(text[idx + term.Length])))) return true;
                idx += term.Length;
            }
            return false;
        }
    }

    public static class LocalizationGlossaryCodec
    {
        public static LocalizationGlossary FromJson(string json)
        {
            if (!(LocalizationJsonCodec.Parse(json) is Dictionary<string, object> root) || !(root.TryGetValue("terms", out var raw) && raw is List<object> list)) return LocalizationGlossary.Empty;
            var terms = new List<GlossaryTermEntry>(list.Count);
            foreach (var item in list)
            {
                if (!(item is Dictionary<string, object> o)) continue;
                var ancs = new List<LocKey>();
                if (o.TryGetValue("sourceAnchor", out var sa) && LocKey.TryParse(sa?.ToString(), out var k1)) ancs.Add(k1);
                if (o.TryGetValue("sourceAnchors", out var sas) && sas is List<object> al) foreach (var a in al) if (LocKey.TryParse(a?.ToString(), out var k)) ancs.Add(k);
                terms.Add(new GlossaryTermEntry(Str(o, "conceptId"), Str(o, "domain", "general"), StrMap(o, "canonical"), default, ListMap(o, "allowedVariants"), ListMap(o, "forbidden"), o.TryGetValue("maxUiLength", out var ml) && ml != null ? (int?)Convert.ToInt32(ml, CultureInfo.InvariantCulture) : null, Str(o, "notes"), ancs, o.TryGetValue("enforceInBodyText", out var eb) && eb is bool b && b, ListMap(o, "bodyAllowedVariants")));
            }
            return new LocalizationGlossary(terms);
        }

        public static string ToJson(LocalizationGlossary g, bool indented = true)
        {
            var list = new List<object>();
            if (g != null) foreach (var t in g.Terms)
            {
                var o = new Dictionary<string, object> { ["conceptId"] = t.ConceptId, ["domain"] = t.Domain, ["canonical"] = t.CanonicalByLocale.ToDictionary(p => p.Key, p => (object)p.Value) };
                if (t.SourceAnchor.IsValid) o["sourceAnchor"] = t.SourceAnchor.CanonicalId;
                if (t.SourceAnchors.Count > 1) o["sourceAnchors"] = t.SourceAnchors.Select(a => (object)a.CanonicalId).ToList();
                if (t.EnforceInBodyText) o["enforceInBodyText"] = true;
                if (t.MaxUiLength.HasValue) o["maxUiLength"] = t.MaxUiLength.Value;
                if (t.Notes.Length > 0) o["notes"] = t.Notes;
                if (t.AllowedVariantsByLocale.Count > 0) o["allowedVariants"] = t.AllowedVariantsByLocale.ToDictionary(p => p.Key, p => (object)p.Value.Cast<object>().ToList());
                if (t.BodyAllowedVariantsByLocale.Count > 0) o["bodyAllowedVariants"] = t.BodyAllowedVariantsByLocale.ToDictionary(p => p.Key, p => (object)p.Value.Cast<object>().ToList());
                if (t.ForbiddenTermsByLocale.Count > 0) o["forbidden"] = t.ForbiddenTermsByLocale.ToDictionary(p => p.Key, p => (object)p.Value.Cast<object>().ToList());
                list.Add(o);
            }
            return LocalizationJsonCodec.Serialize(new Dictionary<string, object> { ["schemaVersion"] = 1, ["terms"] = list }, indented);
        }

        public static string ToCsv(LocalizationGlossary g, IReadOnlyList<string> explicitLocales = null)
        {
            bool emitBodyAllowed = g != null && g.Terms.Any(t => t.BodyAllowedVariantsByLocale.Count > 0);
            var locs = (explicitLocales ?? Array.Empty<string>()).Select(LocaleId.Normalize).Concat(g?.Terms.SelectMany(t => t.CanonicalByLocale.Keys.Concat(t.AllowedVariantsByLocale.Keys).Concat(t.BodyAllowedVariantsByLocale.Keys).Concat(t.ForbiddenTermsByLocale.Keys)) ?? Array.Empty<string>()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var hdr = new List<string> { "ConceptId", "Domain", "SourceAnchors", "EnforceInBody", "MaxUiLength", "Notes" };
            foreach (var l in locs) { hdr.Add(l); hdr.Add(l + ":Allowed"); if (emitBodyAllowed) hdr.Add(l + ":BodyAllowed"); hdr.Add(l + ":Forbidden"); }
            var rows = new List<IReadOnlyList<string>> { hdr };
            if (g != null) foreach (var t in g.Terms)
            {
                var r = new List<string>(hdr.Count) { t.ConceptId, t.Domain, string.Join("|", t.SourceAnchors.Select(a => a.CanonicalId)), t.EnforceInBodyText ? "true" : "", t.MaxUiLength?.ToString(CultureInfo.InvariantCulture) ?? "", t.Notes };
                foreach (var l in locs) { r.Add(t.TryGetCanonical(l, out string c) ? c : ""); r.Add(string.Join("|", t.GetAllowedVariants(l))); if (emitBodyAllowed) r.Add(string.Join("|", t.GetBodyAllowedVariants(l))); r.Add(string.Join("|", t.GetForbiddenTerms(l))); }
                rows.Add(r);
            }
            return LocalizationCsvCodec.SerializeRows(rows);
        }

        public static LocalizationGlossary FromCsv(string csv, IReadOnlyDictionary<string, string> headerMap = null)
        {
            var rows = LocalizationCsvCodec.ParseRows(csv); if (rows.Count < 2) return LocalizationGlossary.Empty;
            var hdr = rows[0]; int cId = -1, cDom = -1, cAnc = -1, cBody = -1, cMax = -1, cNotes = -1;
            var cols = new List<(int Col, string Loc, int Kind)>();
            for (int c = 0; c < hdr.Length; c++)
            {
                string h = (hdr[c] ?? "").Trim();
                if (h.Equals("ConceptId", StringComparison.OrdinalIgnoreCase)) cId = c;
                else if (h.Equals("Domain", StringComparison.OrdinalIgnoreCase)) cDom = c;
                else if (h.Equals("SourceAnchor", StringComparison.OrdinalIgnoreCase) || h.Equals("SourceAnchors", StringComparison.OrdinalIgnoreCase)) cAnc = c;
                else if (h.Equals("EnforceInBody", StringComparison.OrdinalIgnoreCase) || h.Equals("EnforceInBodyText", StringComparison.OrdinalIgnoreCase)) cBody = c;
                else if (h.Equals("MaxUiLength", StringComparison.OrdinalIgnoreCase) || h.Equals("MaxLength", StringComparison.OrdinalIgnoreCase)) cMax = c;
                else if (h.Equals("Notes", StringComparison.OrdinalIgnoreCase) || h.Equals("Description", StringComparison.OrdinalIgnoreCase)) cNotes = c;
                else if (h.Length > 0)
                {
                    int k = h.EndsWith(":BodyAllowed", StringComparison.OrdinalIgnoreCase) ? 3 : h.EndsWith(":Allowed", StringComparison.OrdinalIgnoreCase) ? 1 : h.EndsWith(":Forbidden", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
                    string raw = k == 3 ? h.Substring(0, h.Length - 12) : k == 1 ? h.Substring(0, h.Length - 8) : k == 2 ? h.Substring(0, h.Length - 10) : h;
                    string loc = (headerMap != null && headerMap.TryGetValue(raw, out string m)) ? m : (LocaleRegistry.Default.TryGetProfile(raw, out var p) ? p.CanonicalCode : LocaleId.Normalize(raw));
                    if (loc.Length > 0) cols.Add((c, loc, k));
                }
            }
            if (cId < 0) cId = 0;
            var terms = new List<GlossaryTermEntry>();
            foreach (var row in rows.Skip(1))
            {
                string id = Cell(row, cId); if (id.Length == 0) continue;
                var ancs = Cell(row, cAnc).Split(new[] { '|', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => LocKey.TryParse(s, out var k) ? k : default).Where(k => k.IsValid).ToList();
                var canon = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var allowed = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
                var bodyAllowed = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
                var forbid = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var (col, loc, kind) in cols)
                {
                    string v = Cell(row, col); if (v.Length == 0) continue;
                    if (kind == 0) canon[loc] = v; else (kind == 1 ? allowed : kind == 3 ? bodyAllowed : forbid)[loc] = v.Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
                }
                int? ml = int.TryParse(Cell(row, cMax), out int vMax) ? vMax : (int?)null;
                bool body = Cell(row, cBody).Equals("true", StringComparison.OrdinalIgnoreCase) || Cell(row, cBody) == "1";
                terms.Add(new GlossaryTermEntry(id, Cell(row, cDom, "general"), canon, default, allowed, forbid, ml, Cell(row, cNotes), ancs, body, bodyAllowed));
            }
            return new LocalizationGlossary(terms);
        }

        private static string Cell(string[] r, int idx, string def = "") => idx >= 0 && idx < r.Length && !string.IsNullOrWhiteSpace(r[idx]) ? r[idx].Trim() : def;
        private static string Str(Dictionary<string, object> o, string k, string def = "") => o.TryGetValue(k, out var v) && v != null ? v.ToString() : def;
        private static Dictionary<string, string> StrMap(Dictionary<string, object> o, string k) => o.TryGetValue(k, out var r) && r is Dictionary<string, object> m ? m.Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.OrdinalIgnoreCase) : new Dictionary<string, string>();
        private static Dictionary<string, IReadOnlyList<string>> ListMap(Dictionary<string, object> o, string k) => o.TryGetValue(k, out var r) && r is Dictionary<string, object> m ? m.Where(p => p.Value is List<object>).ToDictionary(p => p.Key, p => (IReadOnlyList<string>)((List<object>)p.Value).Where(x => x != null).Select(x => x.ToString()).ToArray(), StringComparer.OrdinalIgnoreCase) : new Dictionary<string, IReadOnlyList<string>>();
    }
}
