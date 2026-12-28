using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.Playtest.Unity
{
    public sealed class CatalogProbeItem
    {
        public string Id { get; set; }
        public string Category { get; set; }
        public bool InstantiateIfPrefab { get; set; } = true;
        public Func<CancellationToken, Task<UnityEngine.Object>> LoadAsync { get; set; }
        public Action<UnityEngine.Object> Release { get; set; }
    }

    [Serializable]
    public sealed class CatalogProbeFailure
    {
        public string Id;
        public string Category;
        public string Reason;
    }

    [Serializable]
    public sealed class CatalogProbeReport
    {
        public int TotalItems;
        public int PassedItems;
        public int FailedItems;
        public double ElapsedSeconds;
        public List<CatalogProbeFailure> Failures = new();
        public bool AllPassed => FailedItems == 0 && TotalItems > 0;
    }

    /// <summary>
    /// Generic packaged asset/prefab catalog probe runner:
    /// loads each declared asset, instantiates prefabs safely in an inactive/temporary container,
    /// verifies zero MissingScript components across the entire hierarchy, destroys the instance,
    /// and invokes the caller's release callback with ETA/progress reporting.
    /// </summary>
    public static class PlaytestCatalogProbeRunner
    {
        public static async Task<CatalogProbeReport> RunAsync(
            IReadOnlyList<CatalogProbeItem> items,
            Action<int, int, double> onProgress = null,
            CancellationToken cancellationToken = default)
        {
            var report = new CatalogProbeReport { TotalItems = items?.Count ?? 0 };
            if (items == null || items.Count == 0)
                return report;

            var sw = Stopwatch.StartNew();
            GameObject holder = null;
            try
            {
                holder = new GameObject("ZE_PlaytestCatalogProbeHolder");
                holder.SetActive(false);

                for (int i = 0; i < items.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CatalogProbeItem item = items[i];
                    if (item == null || item.LoadAsync == null)
                    {
                        report.FailedItems++;
                        report.Failures.Add(new CatalogProbeFailure
                        {
                            Id = item?.Id ?? $"index:{i}",
                            Category = item?.Category ?? "unknown",
                            Reason = "probe_item_or_loader_null"
                        });
                        continue;
                    }

                    UnityEngine.Object loaded = null;
                    GameObject instance = null;
                    try
                    {
                        loaded = await item.LoadAsync(cancellationToken);
                        if (loaded == null)
                        {
                            report.FailedItems++;
                            report.Failures.Add(new CatalogProbeFailure
                            {
                                Id = item.Id,
                                Category = item.Category,
                                Reason = "asset_load_returned_null"
                            });
                        }
                        else if (item.InstantiateIfPrefab && loaded is GameObject prefab)
                        {
                            instance = UnityEngine.Object.Instantiate(prefab, holder.transform, false);
                            int missingCount = CountMissingScripts(instance);
                            if (missingCount > 0)
                            {
                                report.FailedItems++;
                                report.Failures.Add(new CatalogProbeFailure
                                {
                                    Id = item.Id,
                                    Category = item.Category,
                                    Reason = $"missing_scripts:{missingCount}"
                                });
                            }
                            else
                            {
                                report.PassedItems++;
                            }
                        }
                        else
                        {
                            report.PassedItems++;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        report.FailedItems++;
                        report.Failures.Add(new CatalogProbeFailure
                        {
                            Id = item.Id,
                            Category = item.Category,
                            Reason = $"{ex.GetType().Name}: {ex.Message}"
                        });
                    }
                    finally
                    {
                        if (instance != null)
                        {
                            if (Application.isPlaying) UnityEngine.Object.Destroy(instance);
                            else UnityEngine.Object.DestroyImmediate(instance);
                        }
                        if (item.Release != null)
                        {
                            try { item.Release(loaded); }
                            catch { }
                        }
                    }

                    double elapsed = sw.Elapsed.TotalSeconds;
                    double etaSeconds = i + 1 < items.Count
                        ? (elapsed / (i + 1)) * (items.Count - (i + 1))
                        : 0d;
                    onProgress?.Invoke(i + 1, items.Count, etaSeconds);
                }
            }
            finally
            {
                if (holder != null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(holder);
                    else UnityEngine.Object.DestroyImmediate(holder);
                }
                report.ElapsedSeconds = sw.Elapsed.TotalSeconds;
            }

            return report;
        }

        public static int CountMissingScripts(GameObject root)
        {
            if (root == null) return 0;
            int missing = 0;
            var components = root.GetComponentsInChildren<Component>(includeInactive: true);
            for (int i = 0; i < components.Length; i++)
            {
                if (components[i] == null)
                    missing++;
            }
            return missing;
        }
    }
}
