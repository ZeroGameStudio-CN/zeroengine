using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace ZeroEngine.CI
{
    /// <summary>
    /// Declarative rule describing a leaf diagnostic, QA, or offline-audit assembly that should be
    /// physically excluded from default Release Player builds via <see cref="IFilterBuildAssemblies"/>
    /// unless the build is Development (when <see cref="IncludeInDevelopment"/> is true) or an explicit
    /// build scope enables <see cref="ScopeKey"/>.
    /// </summary>
    public readonly struct CiAssemblyFilterRule : IEquatable<CiAssemblyFilterRule>
    {
        public string AssemblyFileName { get; }

        public bool IncludeInDevelopment { get; }

        public string ScopeKey { get; }

        public CiAssemblyFilterRule(
            string assemblyFileName,
            bool includeInDevelopment = true,
            string scopeKey = null)
        {
            if (string.IsNullOrWhiteSpace(assemblyFileName))
                throw new ArgumentException("Assembly file name is required.", nameof(assemblyFileName));

            string trimmed = assemblyFileName.Trim();
            if (!trimmed.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                trimmed += ".dll";

            AssemblyFileName = trimmed;
            IncludeInDevelopment = includeInDevelopment;
            ScopeKey = string.IsNullOrWhiteSpace(scopeKey) ? trimmed : scopeKey.Trim();
        }

        public bool Equals(CiAssemblyFilterRule other)
        {
            return string.Equals(AssemblyFileName, other.AssemblyFileName, StringComparison.OrdinalIgnoreCase)
                && IncludeInDevelopment == other.IncludeInDevelopment
                && string.Equals(ScopeKey, other.ScopeKey, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object obj) => obj is CiAssemblyFilterRule other && Equals(other);

        public override int GetHashCode()
        {
            return StringComparer.OrdinalIgnoreCase.GetHashCode(AssemblyFileName ?? string.Empty);
        }
    }

    /// <summary>
    /// Registry and pure filtering engine for declarative Release leaf-assembly stripping.
    /// Keeps Local Release and Store/Steam Release scripting defines and linked assembly graphs
    /// identical while physically stripping offline audit or QA runner assemblies from shipped binaries.
    /// </summary>
    public static class CiFilteredAssemblyBuildRegistry
    {
        private static readonly object SyncRoot = new object();
        private static readonly List<CiAssemblyFilterRule> RegisteredRules = new List<CiAssemblyFilterRule>();
        private static readonly Dictionary<string, bool> ScopedOverrides =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public static IReadOnlyList<CiAssemblyFilterRule> Rules
        {
            get
            {
                lock (SyncRoot)
                {
                    return RegisteredRules.ToArray();
                }
            }
        }

        public static void RegisterRule(CiAssemblyFilterRule rule)
        {
            lock (SyncRoot)
            {
                int idx = RegisteredRules.FindIndex(r =>
                    string.Equals(r.AssemblyFileName, rule.AssemblyFileName, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                    RegisteredRules[idx] = rule;
                else
                    RegisteredRules.Add(rule);
            }
        }

        public static bool UnregisterRule(string assemblyFileName)
        {
            if (string.IsNullOrWhiteSpace(assemblyFileName))
                return false;

            string normalized = assemblyFileName.Trim();
            if (!normalized.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                normalized += ".dll";

            lock (SyncRoot)
            {
                int removed = RegisteredRules.RemoveAll(r =>
                    string.Equals(r.AssemblyFileName, normalized, StringComparison.OrdinalIgnoreCase));
                return removed > 0;
            }
        }

        public static void ClearAllForTesting()
        {
            lock (SyncRoot)
            {
                RegisteredRules.Clear();
                ScopedOverrides.Clear();
            }
        }

        public static IDisposable BeginIncludeScope(string scopeKey, bool include)
        {
            if (string.IsNullOrWhiteSpace(scopeKey))
                throw new ArgumentException("Scope key is required.", nameof(scopeKey));

            string key = scopeKey.Trim();
            bool hadPrevious;
            bool previousValue;
            lock (SyncRoot)
            {
                hadPrevious = ScopedOverrides.TryGetValue(key, out previousValue);
                ScopedOverrides[key] = include;
            }

            return new OverrideScope(key, hadPrevious, previousValue);
        }

        public static bool ShouldIncludeAssembly(
            CiAssemblyFilterRule rule,
            BuildOptions buildOptions,
            IReadOnlyDictionary<string, bool> scopedOverrides)
        {
            if (scopedOverrides != null
                && !string.IsNullOrWhiteSpace(rule.ScopeKey)
                && scopedOverrides.TryGetValue(rule.ScopeKey, out bool explicitInclude))
            {
                return explicitInclude;
            }

            if (rule.IncludeInDevelopment && (buildOptions & BuildOptions.Development) != 0)
                return true;

            return false;
        }

        public static string[] FilterAssemblies(
            BuildOptions buildOptions,
            string[] assemblies,
            IReadOnlyList<CiAssemblyFilterRule> rules,
            IReadOnlyDictionary<string, bool> scopedOverrides,
            out string[] excludedAssemblyFileNames)
        {
            excludedAssemblyFileNames = Array.Empty<string>();
            if (assemblies == null || assemblies.Length == 0)
                return Array.Empty<string>();
            if (rules == null || rules.Count == 0)
                return assemblies;

            HashSet<string> excludedNames = null;
            for (int i = 0; i < rules.Count; i++)
            {
                CiAssemblyFilterRule rule = rules[i];
                if (!ShouldIncludeAssembly(rule, buildOptions, scopedOverrides))
                {
                    excludedNames ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    excludedNames.Add(rule.AssemblyFileName);
                }
            }

            if (excludedNames == null || excludedNames.Count == 0)
                return assemblies;

            var kept = new List<string>(assemblies.Length);
            List<string> removed = null;
            for (int i = 0; i < assemblies.Length; i++)
            {
                string path = assemblies[i];
                string fileName = Path.GetFileName(path);
                if (!string.IsNullOrEmpty(fileName) && excludedNames.Contains(fileName))
                {
                    removed ??= new List<string>();
                    removed.Add(fileName);
                    continue;
                }

                kept.Add(path);
            }

            if (removed == null || removed.Count == 0)
                return assemblies;

            excludedAssemblyFileNames = removed.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return kept.ToArray();
        }

        public static string[] FilterRegisteredAssemblies(
            BuildOptions buildOptions,
            string[] assemblies,
            out string[] excludedAssemblyFileNames)
        {
            CiAssemblyFilterRule[] rulesSnapshot;
            Dictionary<string, bool> overridesSnapshot;
            lock (SyncRoot)
            {
                if (RegisteredRules.Count == 0)
                {
                    excludedAssemblyFileNames = Array.Empty<string>();
                    return assemblies ?? Array.Empty<string>();
                }

                rulesSnapshot = RegisteredRules.ToArray();
                overridesSnapshot = ScopedOverrides.Count == 0
                    ? null
                    : new Dictionary<string, bool>(ScopedOverrides, StringComparer.OrdinalIgnoreCase);
            }

            return FilterAssemblies(
                buildOptions,
                assemblies,
                rulesSnapshot,
                overridesSnapshot,
                out excludedAssemblyFileNames);
        }

        private sealed class OverrideScope : IDisposable
        {
            private readonly string key;
            private readonly bool hadPrevious;
            private readonly bool previousValue;
            private bool disposed;

            public OverrideScope(string key, bool hadPrevious, bool previousValue)
            {
                this.key = key;
                this.hadPrevious = hadPrevious;
                this.previousValue = previousValue;
            }

            public void Dispose()
            {
                if (disposed)
                    return;
                disposed = true;

                lock (SyncRoot)
                {
                    if (hadPrevious)
                        ScopedOverrides[key] = previousValue;
                    else
                        ScopedOverrides.Remove(key);
                }
            }
        }
    }

    /// <summary>
    /// Unity <see cref="IFilterBuildAssemblies"/> callback delegating to
    /// <see cref="CiFilteredAssemblyBuildRegistry"/>. Performs zero work when no rules are registered.
    /// </summary>
    internal sealed class CiFilteredAssemblyBuildFilter : IFilterBuildAssemblies
    {
        public int callbackOrder => 0;

        public string[] OnFilterAssemblies(BuildOptions buildOptions, string[] assemblies)
        {
            string[] filtered = CiFilteredAssemblyBuildRegistry.FilterRegisteredAssemblies(
                buildOptions,
                assemblies,
                out string[] excluded);

            if (excluded.Length > 0)
            {
                Debug.Log($"[ZeroEngine.CI] Filtered assemblies excluded from Player build: {string.Join(", ", excluded)}");
            }

            return filtered;
        }
    }
}
