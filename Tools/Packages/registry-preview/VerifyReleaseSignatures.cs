using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

public static class VerifyReleaseSignatures
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const string AttestationFile = ".attestation.p7m";

    [Serializable]
    private sealed class ZgsPilotProbe
    {
        public string sourceCommit;
        public string sourceTree;
        public string deliveryProfile;
    }

    [Serializable]
    private sealed class PackageJsonProbe
    {
        public string name;
        public string version;
        public ZgsPilotProbe zgsPilot;
    }

    [Serializable]
    private sealed class PackageResult
    {
        public string name;
        public string version;
        public string sha256;
        public string expectedArchiveSha256;
        public string installedTreeSha256;
        public string signatureStatus;
        public string source;
    }

    [Serializable]
    private sealed class Evidence
    {
        public int schemaVersion = 2;
        public string requestNonce;
        public string releaseId;
        public string verificationMode;
        public string editorVersion;
        public string resolvedGraphSha256;
        public PackageResult[] packages;
    }

    private static object Field(object value, string name)
    {
        return value.GetType().GetField(name, Fields).GetValue(value);
    }

    private static string HexLower(byte[] bytes)
    {
        return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }

    private static string ComputeInstalledTreeSha256(string rootPath)
    {
        if (string.IsNullOrEmpty(rootPath) || !Directory.Exists(rootPath))
            throw new InvalidOperationException("Resolved package directory is missing: " + rootPath);
        var rootFull = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var entries = new List<KeyValuePair<string, string>>();
        foreach (var file in Directory.EnumerateFiles(rootFull, "*", SearchOption.AllDirectories))
        {
            var rel = file.Substring(rootFull.Length + 1).Replace('\\', '/');
            if (string.Equals(rel, AttestationFile, StringComparison.Ordinal))
                continue;
            entries.Add(new KeyValuePair<string, string>(rel, file));
        }
        entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        using (var treeSha = SHA256.Create())
        {
            var sep = new byte[] { 0 };
            foreach (var entry in entries)
            {
                var nameBytes = Encoding.UTF8.GetBytes(entry.Key);
                treeSha.TransformBlock(nameBytes, 0, nameBytes.Length, null, 0);
                treeSha.TransformBlock(sep, 0, 1, null, 0);
                byte[] fileHash;
                using (var fileSha = SHA256.Create())
                using (var stream = File.OpenRead(entry.Value))
                {
                    fileHash = fileSha.ComputeHash(stream);
                }
                treeSha.TransformBlock(fileHash, 0, fileHash.Length, null, 0);
            }
            treeSha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return HexLower(treeSha.Hash);
        }
    }

    private static string ComputeResolvedGraphSha256(IEnumerable<PackageInfo> packages)
    {
        var sorted = packages.OrderBy(p => p.name, StringComparer.Ordinal).ToArray();
        var sb = new StringBuilder();
        foreach (var p in sorted)
        {
            sb.Append(p.name).Append('\t').Append(p.version).Append('\t').Append(p.source.ToString()).Append('\n');
        }
        using (var sha = SHA256.Create())
        {
            return HexLower(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
        }
    }

    public static void Verify()
    {
        var plan = Environment.GetEnvironmentVariable("ZE_RELEASE_VERIFICATION_PLAN");
        var proof = Environment.GetEnvironmentVariable("ZE_RELEASE_VERIFICATION_PROOF");
        var requestNonce = Environment.GetEnvironmentVariable("ZE_RELEASE_REQUEST_NONCE") ?? "";
        var releaseId = Environment.GetEnvironmentVariable("ZE_RELEASE_RELEASE_ID") ?? "";
        var verificationMode = Environment.GetEnvironmentVariable("ZE_RELEASE_VERIFICATION_MODE") ?? "cold";
        var allPackages = PackageInfo.GetAllRegisteredPackages();
        var installed = allPackages.ToDictionary(p => p.name);
        var rows = new List<PackageResult>();
        foreach (var line in File.ReadLines(plan))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var parts = line.Split('\t');
            if (parts.Length < 6)
                throw new InvalidOperationException("Malformed verification plan line: " + line);
            var package = installed[parts[0]];
            var source = package.source.ToString();
            if (package.version != parts[1] || source != parts[2])
                throw new InvalidOperationException("Unexpected release package version or source: " + package.name);
            if (source == "Registry" && package.registry?.url.TrimEnd('/') != "https://packages-preview.zerogamestudio.com")
                throw new InvalidOperationException("A registry package resolved outside ZE Registry: " + package.name);
            var signature = typeof(PackageInfo).GetProperty("signature", Fields).GetValue(package);
            var status = Field(signature, "m_Status").ToString();
            var organization = Field(Field(signature, "m_Attestation"), "m_OwnerOrgId").ToString();
            if (status != "Valid" || organization != parts[3])
                throw new InvalidOperationException("Invalid package or signer: " + package.name);
            var pkgJsonPath = Path.Combine(package.resolvedPath, "package.json");
            var parsed = JsonUtility.FromJson<PackageJsonProbe>(File.ReadAllText(pkgJsonPath, Encoding.UTF8));
            if (parsed == null || parsed.name != package.name || parsed.version != package.version
                || parsed.zgsPilot == null || !string.Equals(parsed.zgsPilot.sourceCommit, parts[4], StringComparison.Ordinal))
                throw new InvalidOperationException("Package provenance changed: " + package.name);
            var installedTreeSha256 = ComputeInstalledTreeSha256(package.resolvedPath);
            if (parts.Length >= 7 && !string.IsNullOrEmpty(parts[6])
                && !string.Equals(installedTreeSha256, parts[6], StringComparison.Ordinal))
                throw new InvalidOperationException("Installed package tree digest differs from signed archive: " + package.name);
            rows.Add(new PackageResult
            {
                name = package.name,
                version = package.version,
                source = source,
                signatureStatus = status,
                sha256 = parts[5],
                expectedArchiveSha256 = parts[5],
                installedTreeSha256 = installedTreeSha256,
            });
        }
        var skillSnapshot = Environment.GetEnvironmentVariable("ZE_RELEASE_SKILL_SNAPSHOT");
        if (!string.IsNullOrEmpty(skillSnapshot))
        {
            var type = Type.GetType("ZeroEngine.AiSupport.Editor.SkillPackageSnapshot, ZeroEngine.AiSupport.Editor", true);
            var value = type.GetMethod("CreateJson").Invoke(null, null);
            File.WriteAllText(skillSnapshot, (string)value);
        }
        var evidence = new Evidence
        {
            schemaVersion = 2,
            requestNonce = requestNonce,
            releaseId = releaseId,
            verificationMode = verificationMode,
            editorVersion = Application.unityVersion,
            resolvedGraphSha256 = ComputeResolvedGraphSha256(allPackages),
            packages = rows.ToArray(),
        };
        File.WriteAllText(proof, JsonUtility.ToJson(evidence, true));
    }
}
