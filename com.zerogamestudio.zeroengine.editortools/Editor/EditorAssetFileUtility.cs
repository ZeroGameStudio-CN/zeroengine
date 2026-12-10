using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.EditorTools
{
    /// <summary>
    /// Shared Unity Editor asset path, folder creation, and deterministic SHA-256 helpers.
    /// </summary>
    public static class EditorAssetFileUtility
    {
        public static string NormalizeAssetPath(string path)
        {
            return string.IsNullOrWhiteSpace(path)
                ? string.Empty
                : path.Replace('\\', '/');
        }

        public static string ResolveProjectRoot()
        {
            string projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
            if (string.IsNullOrEmpty(projectRoot))
            {
                throw new InvalidOperationException(
                    "Could not resolve the Unity project root from Application.dataPath.");
            }

            return projectRoot;
        }

        public static string ToFullProjectPath(string assetPath)
        {
            return ToFullProjectPath(assetPath, ResolveProjectRoot());
        }

        public static string ToFullProjectPath(string assetPath, string projectRoot)
        {
            if (string.IsNullOrWhiteSpace(projectRoot))
            {
                throw new ArgumentException("Project root is required.", nameof(projectRoot));
            }

            string normalized = NormalizeAssetPath(assetPath);
            if (string.IsNullOrEmpty(normalized))
            {
                return Path.GetFullPath(projectRoot);
            }

            return Path.GetFullPath(
                Path.Combine(projectRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
        }

        public static void EnsureFolder(string assetFolderPath)
        {
            string normalized = NormalizeAssetPath(assetFolderPath).Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(normalized) || AssetDatabase.IsValidFolder(normalized))
            {
                return;
            }

            string[] parts = normalized.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return;
            }

            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }

                current = next;
            }
        }

        public static void EnsureFolder(string parentAssetFolderPath, string childFolderName)
        {
            string parent = NormalizeAssetPath(parentAssetFolderPath).Trim().TrimEnd('/');
            string child = NormalizeAssetPath(childFolderName).Trim().Trim('/');
            if (string.IsNullOrEmpty(parent))
            {
                EnsureFolder(child);
                return;
            }

            if (string.IsNullOrEmpty(child))
            {
                EnsureFolder(parent);
                return;
            }

            EnsureFolder(parent + "/" + child);
        }

        public static string ComputeFileSha256(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("File path is required.", nameof(filePath));
            }

            using var stream = File.OpenRead(filePath);
            using var sha256 = SHA256.Create();
            return ToLowerHex(sha256.ComputeHash(stream));
        }

        public static string ComputeBytesSha256(byte[] bytes)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            using var sha256 = SHA256.Create();
            return ToLowerHex(sha256.ComputeHash(bytes));
        }

        public static string ComputeUtf8Sha256(string text)
        {
            return ComputeBytesSha256(Encoding.UTF8.GetBytes(text ?? string.Empty));
        }

        private static string ToLowerHex(byte[] hash)
        {
            var chars = new char[hash.Length * 2];
            const string hex = "0123456789abcdef";
            for (int i = 0; i < hash.Length; i++)
            {
                byte value = hash[i];
                chars[i * 2] = hex[value >> 4];
                chars[i * 2 + 1] = hex[value & 0x0F];
            }

            return new string(chars);
        }
    }
}
