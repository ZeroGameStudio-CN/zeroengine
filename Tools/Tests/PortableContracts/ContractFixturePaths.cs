using System;
using System.IO;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;

#nullable enable

namespace ZeroEngine.Contracts.PortableTests
{
    internal static class ContractFixturePaths
    {
        public static string RepoRoot { get; } = ResolveRepoRoot();
        public static string ContractsRoot => Path.Combine(RepoRoot, "Tools", "Contracts");

        public static string Resolve(string relativePath)
        {
            string normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
            string full = Path.Combine(ContractsRoot, normalized);
            if (!File.Exists(full))
                throw new FileNotFoundException($"Missing vendored contract file: {relativePath}", full);
            return full;
        }

        public static string ReadText(string relativePath) => File.ReadAllText(Resolve(relativePath));

        public static byte[] ReadBytes(string relativePath) => File.ReadAllBytes(Resolve(relativePath));

        public static JObject ReadJsonObject(string relativePath) => JObject.Parse(ReadText(relativePath));

        private static string ResolveRepoRoot([CallerFilePath] string callerPath = "")
        {
            string dir = Path.GetDirectoryName(callerPath)
                ?? throw new InvalidOperationException("Unable to locate PortableContracts directory.");
            string candidate = Path.GetFullPath(Path.Combine(dir, "..", "..", ".."));
            if (!Directory.Exists(Path.Combine(candidate, "Tools", "Contracts")))
                throw new DirectoryNotFoundException($"Expected Tools/Contracts under {candidate}");
            return candidate;
        }
    }
}
