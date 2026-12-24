using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ZeroEngine.Formula.Editor
{
    public sealed class FormulaReferenceTextDocument
    {
        public FormulaReferenceTextDocument(string assetPath, string text)
        {
            AssetPath = assetPath ?? string.Empty;
            Text = text ?? string.Empty;
        }

        public string AssetPath { get; }
        public string Text { get; }
    }

    public sealed class FormulaReferenceSearchOptions
    {
        public FormulaReferenceSearchOptions(
            IReadOnlyList<string> referenceRoots,
            IReadOnlyList<string> excludedReferenceRoots)
        {
            ReferenceRoots = referenceRoots == null
                ? Array.Empty<string>()
                : new List<string>(referenceRoots).AsReadOnly();
            ExcludedReferenceRoots = excludedReferenceRoots == null
                ? Array.Empty<string>()
                : new List<string>(excludedReferenceRoots).AsReadOnly();
        }

        public IReadOnlyList<string> ReferenceRoots { get; }
        public IReadOnlyList<string> ExcludedReferenceRoots { get; }
    }

    public sealed class FormulaAssetReference
    {
        public FormulaAssetReference(string assetPath, string formulaGuid, string referenceKind)
        {
            AssetPath = assetPath ?? string.Empty;
            FormulaGuid = formulaGuid ?? string.Empty;
            ReferenceKind = referenceKind ?? string.Empty;
        }

        public string AssetPath { get; }
        public string FormulaGuid { get; }
        public string ReferenceKind { get; }
    }

    internal sealed class FormulaGuidLookup
    {
        private readonly HashSet<ulong> hi64Set;
        private readonly Dictionary<ulong, List<(ulong Lo64, string Canonical)>> byHi64;
        private readonly KeyValuePair<string, string>[] nonUnityGuids;

        private FormulaGuidLookup(
            HashSet<ulong> hi64Set,
            Dictionary<ulong, List<(ulong Lo64, string Canonical)>> byHi64,
            KeyValuePair<string, string>[] nonUnityGuids,
            IReadOnlyDictionary<string, string> canonicalGuids)
        {
            this.hi64Set = hi64Set;
            this.byHi64 = byHi64;
            this.nonUnityGuids = nonUnityGuids;
            CanonicalGuids = canonicalGuids;
        }

        internal IReadOnlyDictionary<string, string> CanonicalGuids { get; }
        internal bool HasUnityGuids => byHi64.Count > 0;
        internal bool HasNonUnityGuids => nonUnityGuids.Length > 0;
        internal bool IsEmpty => byHi64.Count == 0 && nonUnityGuids.Length == 0;
        internal KeyValuePair<string, string>[] NonUnityGuids => nonUnityGuids;

        internal static FormulaGuidLookup Create(IEnumerable<string> formulaGuids)
        {
            var canonical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (formulaGuids != null)
            {
                foreach (var guid in formulaGuids)
                {
                    if (!string.IsNullOrWhiteSpace(guid) && !canonical.ContainsKey(guid))
                        canonical[guid] = guid;
                }
            }
            return Create(canonical);
        }

        internal static FormulaGuidLookup Create(IReadOnlyDictionary<string, string> canonicalGuids)
        {
            var hiSet = new HashSet<ulong>();
            var map = new Dictionary<ulong, List<(ulong Lo64, string Canonical)>>();
            var nonUnity = new List<KeyValuePair<string, string>>();
            if (canonicalGuids != null)
            {
                foreach (var pair in canonicalGuids)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key))
                        continue;
                    if (pair.Key.Length == 32 && TryParseHex128(pair.Key, 0, out ulong hi, out ulong lo))
                    {
                        hiSet.Add(hi);
                        if (!map.TryGetValue(hi, out var bucket))
                        {
                            bucket = new List<(ulong Lo64, string Canonical)>(1);
                            map[hi] = bucket;
                        }
                        bucket.Add((lo, pair.Value));
                    }
                    else
                    {
                        nonUnity.Add(pair);
                    }
                }
            }

            return new FormulaGuidLookup(
                hiSet,
                map,
                nonUnity.ToArray(),
                canonicalGuids ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }

        internal bool TryMatchUnityGuid(ulong hi, ulong lo, out string canonical)
        {
            if (hi64Set.Contains(hi) && byHi64.TryGetValue(hi, out var bucket))
            {
                for (int i = 0; i < bucket.Count; i++)
                {
                    if (bucket[i].Lo64 == lo)
                    {
                        canonical = bucket[i].Canonical;
                        return true;
                    }
                }
            }

            canonical = null;
            return false;
        }

        internal static bool TryParseHex128(string text, int startIndex, out ulong hi, out ulong lo)
        {
            hi = 0UL;
            lo = 0UL;
            if (string.IsNullOrEmpty(text) || startIndex < 0 || startIndex + 32 > text.Length)
                return false;
            if (text.Length != 32 && startIndex == 0 && text.Length < 32)
                return false;

            ulong h = 0UL;
            for (int i = 0; i < 16; i++)
            {
                int nibble = HexNibble(text[startIndex + i]);
                if (nibble < 0)
                    return false;
                h = (h << 4) | (uint)nibble;
            }

            ulong l = 0UL;
            for (int i = 16; i < 32; i++)
            {
                int nibble = HexNibble(text[startIndex + i]);
                if (nibble < 0)
                    return false;
                l = (l << 4) | (uint)nibble;
            }

            hi = h;
            lo = l;
            return true;
        }

        internal static bool TryParseHex128(byte[] buffer, int startIndex, out ulong hi, out ulong lo)
        {
            hi = 0UL;
            lo = 0UL;
            if (buffer == null || startIndex < 0 || startIndex + 32 > buffer.Length)
                return false;

            ulong h = 0UL;
            for (int i = 0; i < 16; i++)
            {
                int nibble = HexNibble(buffer[startIndex + i]);
                if (nibble < 0)
                    return false;
                h = (h << 4) | (uint)nibble;
            }

            ulong l = 0UL;
            for (int i = 16; i < 32; i++)
            {
                int nibble = HexNibble(buffer[startIndex + i]);
                if (nibble < 0)
                    return false;
                l = (l << 4) | (uint)nibble;
            }

            hi = h;
            lo = l;
            return true;
        }

        internal static int HexNibble(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        internal static int HexNibble(byte b)
        {
            if (b >= (byte)'0' && b <= (byte)'9') return b - (byte)'0';
            if (b >= (byte)'a' && b <= (byte)'f') return b - (byte)'a' + 10;
            if (b >= (byte)'A' && b <= (byte)'F') return b - (byte)'A' + 10;
            return -1;
        }
    }

    public static class FormulaReferenceIndexer
    {
        private const int StreamChunkBytes = 64 * 1024;
        private const int BinaryProbeBytes = 512;

        public static IEnumerable<FormulaAssetReference> FindGuidReferences(
            string formulaGuid,
            IEnumerable<FormulaReferenceTextDocument> documents,
            FormulaReferenceSearchOptions options)
        {
            if (string.IsNullOrWhiteSpace(formulaGuid) || documents == null)
                yield break;

            foreach (var reference in FindGuidReferences(new[] { formulaGuid }, documents, options))
                yield return reference;
        }

        public static IEnumerable<FormulaAssetReference> FindGuidReferences(
            IEnumerable<string> formulaGuids,
            IEnumerable<FormulaReferenceTextDocument> documents,
            FormulaReferenceSearchOptions options)
        {
            if (formulaGuids == null || documents == null)
                yield break;

            var lookup = FormulaGuidLookup.Create(formulaGuids);
            if (lookup.IsEmpty)
                yield break;

            foreach (var document in documents)
            {
                if (document == null)
                    continue;

                var assetPath = NormalizePath(document.AssetPath);
                if (!IsPathIncluded(assetPath, options))
                    continue;

                foreach (var guid in FindKnownFormulaGuids(document.Text, lookup))
                    yield return new FormulaAssetReference(assetPath, guid, "guid");
            }
        }

        internal static IReadOnlyList<string> FindKnownFormulaGuids(
            string text,
            IReadOnlyDictionary<string, string> canonicalGuids)
        {
            if (string.IsNullOrEmpty(text) || canonicalGuids == null || canonicalGuids.Count == 0)
                return Array.Empty<string>();

            return FindKnownFormulaGuids(text, FormulaGuidLookup.Create(canonicalGuids));
        }

        internal static IReadOnlyList<string> FindKnownFormulaGuids(
            string text,
            FormulaGuidLookup lookup)
        {
            if (string.IsNullOrEmpty(text) || lookup == null || lookup.IsEmpty)
                return Array.Empty<string>();

            HashSet<string> matches = null;
            if (lookup.HasUnityGuids && text.Length >= 32)
            {
                int i = 0;
                int len = text.Length;
                while (i < len)
                {
                    if (FormulaGuidLookup.HexNibble(text[i]) < 0)
                    {
                        i++;
                        continue;
                    }

                    int runStart = i;
                    i++;
                    while (i < len && FormulaGuidLookup.HexNibble(text[i]) >= 0)
                        i++;

                    if (i - runStart == 32
                        && FormulaGuidLookup.TryParseHex128(text, runStart, out ulong hi, out ulong lo)
                        && lookup.TryMatchUnityGuid(hi, lo, out string canonical))
                    {
                        matches ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        matches.Add(canonical);
                    }
                }
            }

            if (lookup.HasNonUnityGuids)
            {
                var nonUnity = lookup.NonUnityGuids;
                for (int i = 0; i < nonUnity.Length; i++)
                {
                    if (text.IndexOf(nonUnity[i].Key, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        matches ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        matches.Add(nonUnity[i].Value);
                    }
                }
            }

            if (matches == null || matches.Count == 0)
                return Array.Empty<string>();

            return matches.OrderBy(guid => guid, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        /// <summary>
        /// Streams a file in bounded 64 KiB chunks with zero per-GUID string allocations,
        /// skipping binary Unity assets (containing NUL bytes without UTF-16 BOM) after
        /// probing only the first 512 bytes.
        /// </summary>
        internal static IReadOnlyList<string> FindKnownFormulaGuidsInFile(
            string fullPath,
            FormulaGuidLookup lookup)
        {
            if (string.IsNullOrEmpty(fullPath) || lookup == null || lookup.IsEmpty)
                return Array.Empty<string>();

            if (lookup.HasNonUnityGuids)
                return FindKnownFormulaGuids(File.ReadAllText(fullPath), lookup);

            using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                StreamChunkBytes,
                FileOptions.SequentialScan);

            long fileLength = stream.Length;
            if (fileLength < 32)
                return Array.Empty<string>();

            byte[] buffer = new byte[(int)Math.Min(StreamChunkBytes, fileLength)];
            int firstRead = stream.Read(buffer, 0, buffer.Length);
            if (firstRead < 32)
                return Array.Empty<string>();

            // Preserve UTF-16 text files via full decode fallback.
            if (firstRead >= 2 && ((buffer[0] == 0xFF && buffer[1] == 0xFE) || (buffer[0] == 0xFE && buffer[1] == 0xFF)))
            {
                stream.Dispose();
                return FindKnownFormulaGuids(File.ReadAllText(fullPath), lookup);
            }

            // Skip binary Unity assets (e.g. LightingData, baked meshes, NavMesh) containing NUL bytes in header.
            int probeLen = Math.Min(firstRead, BinaryProbeBytes);
            for (int p = 0; p < probeLen; p++)
            {
                if (buffer[p] == 0)
                    return Array.Empty<string>();
            }

            HashSet<string> matches = null;
            int runLen = 0;
            ulong hi = 0UL;
            ulong lo = 0UL;
            int bytesRead = firstRead;

            while (bytesRead > 0)
            {
                for (int i = 0; i < bytesRead; i++)
                {
                    int nibble = FormulaGuidLookup.HexNibble(buffer[i]);
                    if (nibble >= 0)
                    {
                        if (runLen < 16)
                            hi = (hi << 4) | (uint)nibble;
                        else if (runLen < 32)
                            lo = (lo << 4) | (uint)nibble;
                        runLen++;
                    }
                    else
                    {
                        if (runLen == 32 && lookup.TryMatchUnityGuid(hi, lo, out string canonical))
                        {
                            matches ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            matches.Add(canonical);
                        }
                        runLen = 0;
                        hi = 0UL;
                        lo = 0UL;
                    }
                }

                bytesRead = stream.Read(buffer, 0, buffer.Length);
            }

            if (runLen == 32 && lookup.TryMatchUnityGuid(hi, lo, out string trailingCanonical))
            {
                matches ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                matches.Add(trailingCanonical);
            }

            if (matches == null || matches.Count == 0)
                return Array.Empty<string>();

            return matches.OrderBy(guid => guid, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static bool IsPathIncluded(string assetPath, FormulaReferenceSearchOptions options)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return false;

            var excludedRoots = options?.ExcludedReferenceRoots ?? Array.Empty<string>();
            foreach (var excludedRoot in excludedRoots)
            {
                if (IsUnderRoot(assetPath, excludedRoot))
                    return false;
            }

            var referenceRoots = options?.ReferenceRoots ?? Array.Empty<string>();
            if (referenceRoots.Count == 0)
                return true;

            foreach (var referenceRoot in referenceRoots)
            {
                if (IsUnderRoot(assetPath, referenceRoot))
                    return true;
            }

            return false;
        }

        private static bool IsUnderRoot(string assetPath, string root)
        {
            var normalizedRoot = NormalizePath(root);
            if (string.IsNullOrEmpty(normalizedRoot))
                return false;

            return string.Equals(assetPath, normalizedRoot, StringComparison.OrdinalIgnoreCase)
                || assetPath.StartsWith(normalizedRoot + "/", StringComparison.OrdinalIgnoreCase);
        }

        internal static string NormalizePath(string path)
        {
            return (path ?? string.Empty)
                .Replace('\\', '/')
                .Trim()
                .TrimEnd('/');
        }
    }
}
