using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

#nullable enable

namespace ZeroEngine.Dlc
{
    public interface IVoucherSignatureVerifier
    {
        bool Verify(string keyId, byte[] canonicalPayloadUtf8, string signature);
    }

    public enum VoucherLoadStatus
    {
        Accepted = 0,
        InvalidSchema = 1,
        InvalidField = 2,
        InvalidTimestamp = 3,
        NotYetValid = 4,
        Expired = 5,
        MissingVerifier = 6,
        InvalidSignature = 7,
        Revoked = 8
    }

    public readonly struct VoucherLoadResult
    {
        public VoucherLoadResult(VoucherLoadStatus status, string? voucherId)
        {
            Status = status;
            VoucherId = voucherId;
        }

        public VoucherLoadStatus Status { get; }
        public string? VoucherId { get; }
        public bool Accepted => Status == VoucherLoadStatus.Accepted;
    }

    [Serializable]
    public sealed class SignedEntitlementVoucher
    {
        public const string SchemaV1 = "zeroengine.entitlement.voucher.v1";
        public const int MaxFieldLength = 128;
        public const int MaxSignatureLength = 512;
        public const int MaxEntitlements = 64;
        public const int MaxVoucherBytes = 16 * 1024;

        public SignedEntitlementVoucher(
            string schema,
            string voucherId,
            string issuer,
            string subjectHash,
            string source,
            string keyId,
            long issuedAtUnix,
            long refreshAfterUnix,
            long expiresAtUnix,
            IEnumerable<string>? entitlements,
            string signature)
        {
            Schema = schema ?? string.Empty;
            VoucherId = voucherId ?? string.Empty;
            Issuer = issuer ?? string.Empty;
            SubjectHash = subjectHash ?? string.Empty;
            Source = source ?? string.Empty;
            KeyId = keyId ?? string.Empty;
            IssuedAtUnix = issuedAtUnix;
            RefreshAfterUnix = refreshAfterUnix;
            ExpiresAtUnix = expiresAtUnix;
            Signature = signature ?? string.Empty;
            Entitlements = NormalizeEntitlements(entitlements);
        }

        public string Schema { get; }
        public string VoucherId { get; }
        public string Issuer { get; }
        public string SubjectHash { get; }
        public string Source { get; }
        public string KeyId { get; }
        public long IssuedAtUnix { get; }
        public long RefreshAfterUnix { get; }
        public long ExpiresAtUnix { get; }
        public IReadOnlyList<string> Entitlements { get; }
        public string Signature { get; }

        public bool NeedsRefreshAt(long utcNowUnix) => RefreshAfterUnix > 0 && utcNowUnix >= RefreshAfterUnix;
        public bool IsExpiredAt(long utcNowUnix) => ExpiresAtUnix > 0 && utcNowUnix >= ExpiresAtUnix;

        public bool TryBuildCanonicalPayload(out string canonicalPayload, out VoucherLoadStatus errorStatus)
        {
            canonicalPayload = string.Empty;
            errorStatus = ValidateStructure();
            if (errorStatus != VoucherLoadStatus.Accepted) return false;

            canonicalPayload = string.Join("\n",
                Schema, VoucherId, Issuer, SubjectHash, Source, KeyId,
                IssuedAtUnix.ToString(CultureInfo.InvariantCulture),
                RefreshAfterUnix.ToString(CultureInfo.InvariantCulture),
                ExpiresAtUnix.ToString(CultureInfo.InvariantCulture),
                string.Join(",", Entitlements));
            return true;
        }

        public string ToJson()
        {
            var obj = new JObject
            {
                ["schema"] = Schema,
                ["voucher_id"] = VoucherId,
                ["issuer"] = Issuer,
                ["subject_hash"] = SubjectHash,
                ["source"] = Source,
                ["key_id"] = KeyId,
                ["issued_at"] = IssuedAtUnix,
                ["refresh_after"] = RefreshAfterUnix,
                ["expires_at"] = ExpiresAtUnix,
                ["entitlements"] = new JArray(Entitlements),
                ["signature"] = Signature
            };
            return obj.ToString(Formatting.None);
        }

        public static bool TryFromJson(string? json, out SignedEntitlementVoucher? voucher)
        {
            voucher = null;
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxVoucherBytes) return false;
            try
            {
                var obj = JObject.Parse(json);
                var ents = new List<string>();
                if (obj["entitlements"] is JArray arr)
                {
                    foreach (var t in arr)
                        if (t.Type == JTokenType.String) ents.Add(t.Value<string>() ?? string.Empty);
                }

                voucher = new SignedEntitlementVoucher(
                    obj.Value<string>("schema") ?? string.Empty,
                    obj.Value<string>("voucher_id") ?? string.Empty,
                    obj.Value<string>("issuer") ?? string.Empty,
                    obj.Value<string>("subject_hash") ?? string.Empty,
                    obj.Value<string>("source") ?? string.Empty,
                    obj.Value<string>("key_id") ?? string.Empty,
                    obj.Value<long?>("issued_at") ?? 0L,
                    obj.Value<long?>("refresh_after") ?? 0L,
                    obj.Value<long?>("expires_at") ?? 0L,
                    ents,
                    obj.Value<string>("signature") ?? string.Empty);
                return true;
            }
            catch { return false; }
        }

        private VoucherLoadStatus ValidateStructure()
        {
            if (!string.Equals(Schema, SchemaV1, StringComparison.Ordinal)) return VoucherLoadStatus.InvalidSchema;
            if (!ValidField(VoucherId) || !ValidField(Issuer) || !ValidField(SubjectHash) ||
                !ValidField(Source) || !ValidField(KeyId) ||
                string.IsNullOrWhiteSpace(Signature) || Signature.Length > MaxSignatureLength ||
                Entitlements.Count == 0 || Entitlements.Count > MaxEntitlements)
                return VoucherLoadStatus.InvalidField;
            for (var i = 0; i < Entitlements.Count; i++)
                if (!ValidField(Entitlements[i]) || Entitlements[i].IndexOf(',') >= 0) return VoucherLoadStatus.InvalidField;
            if (IssuedAtUnix <= 0 || ExpiresAtUnix <= IssuedAtUnix) return VoucherLoadStatus.InvalidTimestamp;
            if (RefreshAfterUnix > 0 && (RefreshAfterUnix < IssuedAtUnix || RefreshAfterUnix > ExpiresAtUnix))
                return VoucherLoadStatus.InvalidTimestamp;
            return VoucherLoadStatus.Accepted;
        }

        private static bool ValidField(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > MaxFieldLength) return false;
            for (var i = 0; i < value.Length; i++)
                if (value[i] == '\n' || value[i] == '\r' || value[i] == '\0') return false;
            return true;
        }

        private static string[] NormalizeEntitlements(IEnumerable<string>? items)
        {
            if (items == null) return Array.Empty<string>();
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in items)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var trimmed = raw.Trim();
                if (seen.Add(trimmed)) list.Add(trimmed);
            }
            list.Sort(StringComparer.Ordinal);
            return list.ToArray();
        }
    }

    public sealed class SignedVoucherEntitlementService : IDlcEntitlementService
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false, true);
        private readonly IVoucherSignatureVerifier? _verifier;
        private readonly Func<long> _utcNowUnixSeconds;
        private readonly long _clockSkewSeconds;
        private readonly Dictionary<string, SignedEntitlementVoucher> _vouchersById = new(StringComparer.Ordinal);
        private readonly HashSet<string> _revokedIds = new(StringComparer.Ordinal);

        public SignedVoucherEntitlementService(
            IVoucherSignatureVerifier? verifier,
            Func<long>? utcNowUnixSeconds = null,
            long clockSkewSeconds = 300L)
        {
            _verifier = verifier;
            _utcNowUnixSeconds = utcNowUnixSeconds ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            _clockSkewSeconds = clockSkewSeconds < 0 ? 0 : clockSkewSeconds;
        }

        public void SetRevokedVoucherIds(IEnumerable<string>? revokedVoucherIds)
        {
            _revokedIds.Clear();
            if (revokedVoucherIds == null) return;
            foreach (var id in revokedVoucherIds)
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                var trimmed = id.Trim();
                _revokedIds.Add(trimmed);
                _vouchersById.Remove(trimmed);
            }
        }

        public VoucherLoadResult TryAddVoucher(SignedEntitlementVoucher? voucher)
        {
            if (voucher == null) return new VoucherLoadResult(VoucherLoadStatus.InvalidField, null);
            if (!voucher.TryBuildCanonicalPayload(out var canonical, out var structErr))
                return new VoucherLoadResult(structErr, voucher.VoucherId);
            if (_revokedIds.Contains(voucher.VoucherId))
                return new VoucherLoadResult(VoucherLoadStatus.Revoked, voucher.VoucherId);

            var now = _utcNowUnixSeconds();
            if (voucher.IssuedAtUnix > now + _clockSkewSeconds)
                return new VoucherLoadResult(VoucherLoadStatus.NotYetValid, voucher.VoucherId);
            if (voucher.IsExpiredAt(now))
                return new VoucherLoadResult(VoucherLoadStatus.Expired, voucher.VoucherId);
            if (_verifier == null)
                return new VoucherLoadResult(VoucherLoadStatus.MissingVerifier, voucher.VoucherId);

            var verified = false;
            try { verified = _verifier.Verify(voucher.KeyId, Utf8NoBom.GetBytes(canonical), voucher.Signature); }
            catch { verified = false; }
            if (!verified) return new VoucherLoadResult(VoucherLoadStatus.InvalidSignature, voucher.VoucherId);

            _vouchersById[voucher.VoucherId] = voucher;
            return new VoucherLoadResult(VoucherLoadStatus.Accepted, voucher.VoucherId);
        }

        public VoucherLoadResult TryAddVoucherJson(string? json) =>
            SignedEntitlementVoucher.TryFromJson(json, out var voucher)
                ? TryAddVoucher(voucher)
                : new VoucherLoadResult(VoucherLoadStatus.InvalidField, null);

        public int LoadVouchersFromDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return 0;
            var loaded = 0;
            var files = Directory.GetFiles(directory, "*.voucher.json", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.Ordinal);
            for (var i = 0; i < files.Length; i++)
            {
                try
                {
                    var fi = new FileInfo(files[i]);
                    if (fi.Length <= 0 || fi.Length > SignedEntitlementVoucher.MaxVoucherBytes) continue;
                    if (TryAddVoucherJson(File.ReadAllText(files[i], Utf8NoBom)).Accepted) loaded++;
                }
                catch { /* fail closed on malformed files */ }
            }
            return loaded;
        }

        public static bool TrySaveVoucherAtomic(string directory, SignedEntitlementVoucher voucher, out string? error)
        {
            error = null;
            if (voucher == null || string.IsNullOrWhiteSpace(directory) || !voucher.TryBuildCanonicalPayload(out _, out _))
            {
                error = "invalid_voucher";
                return false;
            }
            foreach (var c in voucher.VoucherId)
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')) { error = "unsafe_voucher_id"; return false; }

            try
            {
                Directory.CreateDirectory(directory);
                var target = Path.Combine(directory, $"{voucher.VoucherId}.voucher.json");
                var tmp = target + $".tmp.{Guid.NewGuid():N}";
                File.WriteAllText(tmp, voucher.ToJson(), Utf8NoBom);
                if (File.Exists(target)) File.Replace(tmp, target, null, true);
                else File.Move(tmp, target);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public IReadOnlyList<SignedEntitlementVoucher> GetVouchersNeedingRefresh()
        {
            var now = _utcNowUnixSeconds();
            var list = new List<SignedEntitlementVoucher>();
            foreach (var v in _vouchersById.Values)
                if (!_revokedIds.Contains(v.VoucherId) && !v.IsExpiredAt(now) && v.NeedsRefreshAt(now))
                    list.Add(v);
            return list;
        }

        public bool RemoveVoucher(string? voucherId) =>
            !string.IsNullOrWhiteSpace(voucherId) && _vouchersById.Remove(voucherId);

        public void Clear() => _vouchersById.Clear();

        public DlcEntitlement GetEntitlement(string? dlcId)
        {
            if (string.IsNullOrWhiteSpace(dlcId)) return DlcEntitlement.Unavailable;
            var now = _utcNowUnixSeconds();
            var target = dlcId.Trim();
            SignedEntitlementVoucher? best = null;
            foreach (var v in _vouchersById.Values)
            {
                if (_revokedIds.Contains(v.VoucherId) || v.IsExpiredAt(now)) continue;
                for (var i = 0; i < v.Entitlements.Count; i++)
                {
                    if (!string.Equals(v.Entitlements[i], target, StringComparison.Ordinal)) continue;
                    if (best == null || v.ExpiresAtUnix > best.ExpiresAtUnix) best = v;
                    break;
                }
            }
            return best != null
                ? DlcEntitlement.Grant(best.Source, best.ExpiresAtUnix, true)
                : DlcEntitlement.Unavailable;
        }
    }
}
