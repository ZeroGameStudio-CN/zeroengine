using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZeroEngine.Playtest
{
    /// <summary>
    /// Project-provided declarative state witness provider (Protocol v1.1).
    /// Captures named state facets (e.g., player.location, player.weapons, player.resources)
    /// for cross-restart cold-resume comparison without coupling ZeroEngine to game internals.
    /// </summary>
    public interface IStateWitnessProvider
    {
        string ProviderId { get; }
        IReadOnlyList<string> SupportedFacetIds { get; }
        void CaptureFacets(IReadOnlyCollection<string> requestedFacetIds, List<StateWitnessFacet> sink);
    }

    /// <summary>
    /// Deterministic comparator for Protocol v1.1 <see cref="StateWitnessFacet"/> values and
    /// <see cref="PhaseHandoff"/> persistence/verification.
    /// </summary>
    public static class PlaytestWitnessEvaluator
    {
        public static List<StateWitnessComparisonResult> Compare(
            IReadOnlyList<StateWitnessFacet> baseline,
            IReadOnlyList<StateWitnessFacet> actual,
            IReadOnlyList<WitnessFacetExpectation> expectations)
        {
            var results = new List<StateWitnessComparisonResult>();
            if (expectations == null || expectations.Count == 0)
                return results;

            var baselineMap = IndexByFacetId(baseline);
            var actualMap = IndexByFacetId(actual);

            for (int i = 0; i < expectations.Count; i++)
            {
                var exp = expectations[i];
                if (exp == null || string.IsNullOrWhiteSpace(exp.FacetId))
                {
                    results.Add(new StateWitnessComparisonResult
                    {
                        FacetId = "unknown",
                        CompareMode = exp?.CompareMode ?? WitnessCompareModes.Exact,
                        Passed = false,
                        Detail = "Witness expectation is null or missing facetId."
                    });
                    continue;
                }

                string mode = string.IsNullOrWhiteSpace(exp.CompareMode)
                    ? WitnessCompareModes.Exact
                    : exp.CompareMode.Trim();

                if (!actualMap.TryGetValue(exp.FacetId, out var actualFacet) || actualFacet == null)
                {
                    results.Add(new StateWitnessComparisonResult
                    {
                        FacetId = exp.FacetId,
                        CompareMode = mode,
                        Passed = false,
                        Detail = "Actual facet missing."
                    });
                    continue;
                }

                if (exp.RequiredFields != null && exp.RequiredFields.Count > 0)
                {
                    string missingField = FindMissingRequiredField(actualFacet.Fields, exp.RequiredFields);
                    if (missingField != null)
                    {
                        results.Add(new StateWitnessComparisonResult
                        {
                            FacetId = exp.FacetId,
                            CompareMode = mode,
                            Passed = false,
                            Detail = $"Required field '{missingField}' missing in actual facet."
                        });
                        continue;
                    }
                }

                if (string.Equals(mode, WitnessCompareModes.Ignore, StringComparison.Ordinal))
                {
                    results.Add(new StateWitnessComparisonResult
                    {
                        FacetId = exp.FacetId,
                        CompareMode = mode,
                        Passed = true,
                        Detail = "Ignored by expectation policy."
                    });
                    continue;
                }

                if (!baselineMap.TryGetValue(exp.FacetId, out var baselineFacet) || baselineFacet == null)
                {
                    results.Add(new StateWitnessComparisonResult
                    {
                        FacetId = exp.FacetId,
                        CompareMode = mode,
                        Passed = false,
                        Detail = "Baseline facet missing in inbound PhaseHandoff."
                    });
                    continue;
                }

                if (exp.RequiredFields != null && exp.RequiredFields.Count > 0)
                {
                    string missingBase = FindMissingRequiredField(baselineFacet.Fields, exp.RequiredFields);
                    if (missingBase != null)
                    {
                        results.Add(new StateWitnessComparisonResult
                        {
                            FacetId = exp.FacetId,
                            CompareMode = mode,
                            Passed = false,
                            Detail = $"Required field '{missingBase}' missing in baseline facet."
                        });
                        continue;
                    }
                }

                JToken baseToken = NormalizeToken(ToJToken(baselineFacet.Fields ?? new Dictionary<string, object>()));
                JToken actToken = NormalizeToken(ToJToken(actualFacet.Fields ?? new Dictionary<string, object>()));

                if (string.Equals(mode, WitnessCompareModes.Exact, StringComparison.Ordinal))
                {
                    string diff = FindFirstDiff("$", baseToken, actToken, tolerance: null);
                    results.Add(new StateWitnessComparisonResult
                    {
                        FacetId = exp.FacetId,
                        CompareMode = mode,
                        Passed = diff == null,
                        Detail = diff
                    });
                }
                else if (string.Equals(mode, WitnessCompareModes.Tolerance, StringComparison.Ordinal))
                {
                    if (!exp.Tolerance.HasValue || exp.Tolerance.Value < 0d || double.IsNaN(exp.Tolerance.Value) || double.IsInfinity(exp.Tolerance.Value))
                    {
                        results.Add(new StateWitnessComparisonResult
                        {
                            FacetId = exp.FacetId,
                            CompareMode = mode,
                            Passed = false,
                            Detail = "Tolerance compareMode requires a finite non-negative tolerance value."
                        });
                        continue;
                    }

                    string diff = FindFirstDiff("$", baseToken, actToken, exp.Tolerance.Value);
                    results.Add(new StateWitnessComparisonResult
                    {
                        FacetId = exp.FacetId,
                        CompareMode = mode,
                        Passed = diff == null,
                        Detail = diff
                    });
                }
                else
                {
                    results.Add(new StateWitnessComparisonResult
                    {
                        FacetId = exp.FacetId,
                        CompareMode = mode,
                        Passed = false,
                        Detail = $"Unsupported compareMode '{mode}'."
                    });
                }
            }

            return results;
        }

        public static List<SaveFileDigest> CaptureSaveDirectoryDigests(string saveRoot)
        {
            var list = new List<SaveFileDigest>();
            if (string.IsNullOrWhiteSpace(saveRoot) || !Directory.Exists(saveRoot))
                return list;

            string fullRoot = Path.GetFullPath(saveRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var files = Directory.GetFiles(saveRoot, "*", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Length; i++)
            {
                string fullPath = Path.GetFullPath(files[i]);
                if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                    continue;
                string rel = fullPath.Substring(fullRoot.Length).Replace('\\', '/');
                if (rel.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                    rel.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
                    continue;
                var info = new FileInfo(fullPath);
                list.Add(new SaveFileDigest
                {
                    RelativePath = rel,
                    Bytes = info.Length,
                    Sha256 = PlaytestJson.ComputeFileSha256Hex(fullPath)
                });
            }

            list.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.Ordinal));
            return list;
        }

        public static string WritePhaseHandoffAtomic(string path, PhaseHandoff handoff)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Handoff path is required.", nameof(path));
            if (handoff == null)
                throw new ArgumentNullException(nameof(handoff));

            string json = PlaytestJson.Serialize(handoff);
            PlaytestJson.WriteAtomicUtf8(path, json);
            return PlaytestJson.ComputeSha256Hex(json);
        }

        public static bool ReadAndVerifyPhaseHandoff(
            string path,
            string expectedSha256,
            out PhaseHandoff handoff,
            out string error)
        {
            handoff = null;
            error = null;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                error = "handoff_file_missing";
                return false;
            }

            string raw;
            try
            {
                raw = File.ReadAllText(path);
            }
            catch (Exception ex)
            {
                error = "handoff_read_error:" + ex.GetType().Name;
                return false;
            }

            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                string actualSha = PlaytestJson.ComputeSha256Hex(raw);
                if (!string.Equals(actualSha, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    error = $"handoff_sha256_mismatch:expected={expectedSha256.Trim()},actual={actualSha}";
                    return false;
                }
            }

            try
            {
                handoff = PlaytestJson.Deserialize<PhaseHandoff>(raw);
            }
            catch (Exception ex)
            {
                error = "handoff_json_invalid:" + ex.GetType().Name;
                return false;
            }

            if (handoff == null ||
                !string.Equals(handoff.DocumentKind, PlaytestProtocolConstants.PhaseHandoffKind, StringComparison.Ordinal) ||
                handoff.SchemaVersion != PlaytestProtocolConstants.SchemaVersion ||
                string.IsNullOrWhiteSpace(handoff.RunId) ||
                string.IsNullOrWhiteSpace(handoff.PhaseId))
            {
                handoff = null;
                error = "handoff_schema_invalid";
                return false;
            }

            return true;
        }

        private static Dictionary<string, StateWitnessFacet> IndexByFacetId(IReadOnlyList<StateWitnessFacet> facets)
        {
            var map = new Dictionary<string, StateWitnessFacet>(StringComparer.Ordinal);
            if (facets == null) return map;
            for (int i = 0; i < facets.Count; i++)
            {
                var f = facets[i];
                if (f != null && !string.IsNullOrWhiteSpace(f.FacetId))
                    map[f.FacetId] = f;
            }
            return map;
        }

        private static string FindMissingRequiredField(Dictionary<string, object> fields, List<string> required)
        {
            if (fields == null) return required[0];
            for (int i = 0; i < required.Count; i++)
            {
                string key = required[i];
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (!fields.TryGetValue(key, out object val) || val == null)
                    return key;
            }
            return null;
        }

        private static JToken ToJToken(object value)
        {
            if (value == null) return JValue.CreateNull();
            if (value is JToken tok) return tok;
            string json = JsonConvert.SerializeObject(value, PlaytestJson.CompactSettings);
            return JToken.Parse(json);
        }

        private static JToken NormalizeToken(JToken token)
        {
            if (token == null) return JValue.CreateNull();
            if (token is JObject obj)
            {
                var sorted = new JObject();
                foreach (var prop in obj.Properties().OrderBy(p => p.Name, StringComparer.Ordinal))
                    sorted.Add(prop.Name, NormalizeToken(prop.Value));
                return sorted;
            }
            if (token is JArray arr)
            {
                var normalized = new JArray();
                for (int i = 0; i < arr.Count; i++)
                    normalized.Add(NormalizeToken(arr[i]));
                return normalized;
            }
            return token;
        }

        private static bool IsNumeric(JToken token) =>
            token != null && (token.Type == JTokenType.Integer || token.Type == JTokenType.Float);

        private static string FindFirstDiff(string path, JToken expected, JToken actual, double? tolerance)
        {
            if (expected == null && actual == null) return null;
            if (expected == null || actual == null)
                return $"{path}: expected={expected}, actual={actual}";

            if (IsNumeric(expected) && IsNumeric(actual))
            {
                double e = expected.Value<double>();
                double a = actual.Value<double>();
                double diff = Math.Abs(e - a);
                double limit = tolerance ?? 0d;
                if (diff <= limit) return null;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: expected={1}, actual={2}, diff={3}, tolerance={4}",
                    path, e, a, diff, limit);
            }

            if (expected.Type != actual.Type)
                return $"{path}: type mismatch expected={expected.Type}({expected}), actual={actual.Type}({actual})";

            if (expected is JObject expObj && actual is JObject actObj)
            {
                var allKeys = new SortedSet<string>(
                    expObj.Properties().Select(p => p.Name).Concat(actObj.Properties().Select(p => p.Name)),
                    StringComparer.Ordinal);
                foreach (string key in allKeys)
                {
                    bool hasExp = expObj.TryGetValue(key, out var eVal);
                    bool hasAct = actObj.TryGetValue(key, out var aVal);
                    if (!hasExp) return $"{path}.{key}: unexpected field in actual ({aVal})";
                    if (!hasAct) return $"{path}.{key}: missing field in actual (expected {eVal})";
                    string childDiff = FindFirstDiff($"{path}.{key}", eVal, aVal, tolerance);
                    if (childDiff != null) return childDiff;
                }
                return null;
            }

            if (expected is JArray expArr && actual is JArray actArr)
            {
                if (expArr.Count != actArr.Count)
                    return $"{path}: array length mismatch expected={expArr.Count}, actual={actArr.Count}";
                for (int i = 0; i < expArr.Count; i++)
                {
                    string childDiff = FindFirstDiff($"{path}[{i}]", expArr[i], actArr[i], tolerance);
                    if (childDiff != null) return childDiff;
                }
                return null;
            }

            if (!JToken.DeepEquals(expected, actual))
                return $"{path}: expected={expected}, actual={actual}";
            return null;
        }
    }
}
