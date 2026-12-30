using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Editor
{
    /// <summary>
    /// Aseprite .aseprite.json 自动直出同步器（v2.1）：
    /// 仅按 (CellCol, CellRow) 精确匹配 Atlas 0 帧时长，同步重算受影响动作的 Marker 时刻与合法 Window 边界，
    /// 并在写盘前强制通过 AnimLibraryValidator 校验，绝不破坏多动作库或写出非法 JSON。
    /// </summary>
    public sealed class AnimLibAsepriteAutoSync : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            if (importedAssets == null || importedAssets.Length == 0) return;
            for (int i = 0; i < importedAssets.Length; i++)
            {
                string path = importedAssets[i].Replace('\\', '/');
                if (!path.EndsWith(".aseprite.json", StringComparison.OrdinalIgnoreCase)) continue;
                SyncDependentAnimLibsInFolder(path);
            }
        }

        public static int SyncDependentAnimLibsInFolder(string asepriteJsonAssetPath)
        {
            string normGeom = asepriteJsonAssetPath.Replace('\\', '/');
            string fullGeom = AnimLibScriptedImporter.ResolvePhysicalPath(normGeom);
            if (string.IsNullOrEmpty(fullGeom) || !File.Exists(fullGeom)) return 0;
            if (!AnimLibraryJsonCodec.TryParseAsepriteGeometry(File.ReadAllText(fullGeom), out AsepriteGeometrySummary summary, out _))
                return 0;

            string dir = Path.GetDirectoryName(fullGeom);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;

            int synced = 0;
            string[] candidates = Directory.GetFiles(dir, "*.animlib", SearchOption.TopDirectoryOnly);
            for (int i = 0; i < candidates.Length; i++)
            {
                string fullLib = candidates[i];
                string raw = File.ReadAllText(fullLib);
                if (!AnimLibraryJsonCodec.TryParse(raw, out AnimLibraryBlob blob, out _)) continue;
                if (!string.Equals(blob.SourceGeometryPath.Replace('\\', '/'), normGeom, StringComparison.OrdinalIgnoreCase)) continue;
                if (!ApplyGeometryDurations(blob, in summary)) continue;

                AnimValidationResult check = AnimLibraryValidator.Validate(blob);
                if (!check.IsValid)
                {
                    Debug.LogWarning($"[AnimLibAsepriteAutoSync] 跳过写入 {Path.GetFileName(fullLib)}（同步后校验未通过）：{check.Issues[0]}");
                    continue;
                }

                string nextJson = AnimLibraryJsonCodec.Serialize(blob);
                if (string.Equals(raw, nextJson, StringComparison.Ordinal)) continue;
                File.WriteAllText(fullLib, nextJson, new UTF8Encoding(false));
                string assetPath = Path.Combine(Path.GetDirectoryName(normGeom) ?? string.Empty, Path.GetFileName(fullLib)).Replace('\\', '/');
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                synced++;
            }
            return synced;
        }

        /// <summary>
        /// 按 Atlas 0 的像素网格坐标 (CellCol, CellRow) 精确匹配更新帧时长，
        /// 同步重算 Marker 时刻并钳制 Window 边界（保留策划标注，不跨动作、不跨附加图集污染）。
        /// </summary>
        public static bool ApplyGeometryDurations(AnimLibraryBlob blob, in AsepriteGeometrySummary summary)
        {
            if (blob == null || blob.AtlasCount == 0) return false;
            ref AnimAtlasBlob mainAtlas = ref blob.Atlases[0];
            if (mainAtlas.CanvasWidth <= 0 || mainAtlas.CanvasHeight <= 0) return false;

            // 构建 (col, row) -> durationMs 映射（优先使用 Aseprite 真实帧矩形，退化为顺序帧号仅限单动作无矩形测试）
            var byCell = new Dictionary<long, int>();
            if (summary.FrameRects != null && summary.FrameRects.Length > 0)
            {
                for (int i = 0; i < summary.FrameRects.Length; i++)
                {
                    AsepriteFrameRect r = summary.FrameRects[i];
                    if (r.W <= 0 || r.H <= 0) continue;
                    int col = r.X / mainAtlas.CanvasWidth;
                    int row = r.Y / mainAtlas.CanvasHeight;
                    long key = ((long)col << 32) | (uint)row;
                    byCell[key] = Math.Max(16, r.DurationMs);
                }
            }
            bool fallbackSingleTrack = byCell.Count == 0 && blob.Tracks.Length == 1 && summary.FrameDurationsMs != null && summary.FrameDurationsMs.Length > 0;
            if (byCell.Count == 0 && !fallbackSingleTrack) return false;

            bool changed = false;
            for (int c = 0; c < blob.ClipCount; c++)
            {
                ref AnimClipBlob clip = ref blob.Clips[c];
                bool clipChanged = false;
                int primaryMs = 0, minMs = int.MaxValue;
                int tEnd = Math.Min(blob.Tracks.Length, clip.TrackStart + clip.TrackCount);
                for (int t = Math.Max(0, clip.TrackStart); t < tEnd; t++)
                {
                    ref AnimTrackBlob tr = ref blob.Tracks[t];
                    if (tr.AtlasIndex != 0)
                    {
                        if (t == clip.TrackStart) primaryMs = tr.TotalDurationMs;
                        if (tr.TotalDurationMs < minMs) minMs = tr.TotalDurationMs;
                        continue;
                    }
                    int sumMs = 0;
                    for (int f = 0; f < tr.FrameCount; f++)
                    {
                        ref AnimFrameBlob fr = ref blob.Frames[tr.FrameStart + f];
                        int newDur = fr.DurationMs;
                        if (byCell.Count > 0)
                        {
                            long key = ((long)fr.CellCol << 32) | (uint)fr.CellRow;
                            if (byCell.TryGetValue(key, out int matched)) newDur = matched;
                        }
                        else if (fallbackSingleTrack && fr.FrameIndex >= 0 && fr.FrameIndex < summary.FrameDurationsMs.Length)
                        {
                            newDur = Math.Max(16, summary.FrameDurationsMs[fr.FrameIndex]);
                        }
                        if (fr.DurationMs != newDur) { fr.DurationMs = newDur; changed = true; clipChanged = true; }
                        sumMs += Math.Max(1, fr.DurationMs);
                        fr.EndTimeMs = sumMs;
                    }
                    if (tr.TotalDurationMs != sumMs) { tr.TotalDurationMs = sumMs; changed = true; clipChanged = true; }
                    if (t == clip.TrackStart) primaryMs = sumMs;
                    if (sumMs < minMs) minMs = sumMs;
                }

                if (clipChanged)
                {
                    clip.PrimaryDurationMs = primaryMs;
                    clip.MinTrackDurationMs = minMs == int.MaxValue ? 0 : minMs;
                    double maxSec = clip.MinTrackDurationSeconds;

                    // 依据主轨帧起始时间重算 Marker 时刻并钳制到合法范围
                    if (clip.TrackCount > 0)
                    {
                        ref AnimTrackBlob pTrack = ref blob.Tracks[clip.TrackStart];
                        int mEnd = Math.Min(blob.Markers.Length, clip.MarkerStart + clip.MarkerCount);
                        for (int m = Math.Max(0, clip.MarkerStart); m < mEnd; m++)
                        {
                            ref AnimMarkerBlob mk = ref blob.Markers[m];
                            if (mk.FrameIndex >= 0 && mk.FrameIndex < pTrack.FrameCount)
                            {
                                ref AnimFrameBlob f = ref blob.Frames[pTrack.FrameStart + mk.FrameIndex];
                                mk.TimeSeconds = Math.Min(maxSec, Math.Round((f.EndTimeMs - f.DurationMs) / 1000d, 4));
                            }
                            else if (mk.TimeSeconds > maxSec) mk.TimeSeconds = maxSec;
                        }
                    }

                    int wEnd = Math.Min(blob.Windows.Length, clip.WindowStart + clip.WindowCount);
                    for (int w = Math.Max(0, clip.WindowStart); w < wEnd; w++)
                    {
                        ref AnimWindowBlob win = ref blob.Windows[w];
                        if (win.StartSeconds > maxSec) win.StartSeconds = maxSec;
                        if (win.EndSeconds > maxSec) win.EndSeconds = maxSec;
                        if (win.EndSeconds < win.StartSeconds) win.EndSeconds = win.StartSeconds;
                    }
                }
            }
            return changed;
        }
    }
}
