using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Editor
{
    /// <summary>Aseprite .aseprite.json 自动直出同步器：仅按 Atlas 0 (CellCol, CellRow) 精确更新帧时长并强校验。</summary>
    public sealed class AnimLibAsepriteAutoSync : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            if (importedAssets == null) return;
            for (int i = 0; i < importedAssets.Length; i++)
                if (importedAssets[i].EndsWith(".aseprite.json", StringComparison.OrdinalIgnoreCase))
                    SyncDependentAnimLibsInFolder(importedAssets[i].Replace('\\', '/'));
        }

        public static int SyncDependentAnimLibsInFolder(string asepriteJsonAssetPath)
        {
            string normGeom = asepriteJsonAssetPath.Replace('\\', '/');
            string fullGeom = AnimLibScriptedImporter.ResolvePhysicalPath(normGeom);
            if (string.IsNullOrEmpty(fullGeom) || !File.Exists(fullGeom) || !AnimLibraryJsonCodec.TryParseAsepriteGeometry(File.ReadAllText(fullGeom), out AsepriteGeometrySummary summary, out _)) return 0;
            string dir = Path.GetDirectoryName(fullGeom);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;

            int synced = 0;
            foreach (string fullLib in Directory.GetFiles(dir, "*.animlib", SearchOption.TopDirectoryOnly))
            {
                string raw = File.ReadAllText(fullLib);
                if (!AnimLibraryJsonCodec.TryParse(raw, out AnimLibraryBlob blob, out _)) continue;
                if (!string.Equals(blob.SourceGeometryPath.Replace('\\', '/'), normGeom, StringComparison.OrdinalIgnoreCase)) continue;
                if (!ApplyGeometryDurations(blob, in summary)) continue;
                AnimValidationResult check = AnimLibraryValidator.Validate(blob);
                if (!check.IsValid) { Debug.LogWarning($"[AnimLibAsepriteAutoSync] 跳过写入 {Path.GetFileName(fullLib)}：{check.Issues[0]}"); continue; }
                string nextJson = AnimLibraryJsonCodec.Serialize(blob);
                if (string.Equals(raw, nextJson, StringComparison.Ordinal)) continue;
                File.WriteAllText(fullLib, nextJson, new UTF8Encoding(false));
                AssetDatabase.ImportAsset(Path.Combine(Path.GetDirectoryName(normGeom) ?? string.Empty, Path.GetFileName(fullLib)).Replace('\\', '/'), ImportAssetOptions.ForceSynchronousImport);
                synced++;
            }
            return synced;
        }

        public static bool ApplyGeometryDurations(AnimLibraryBlob blob, in AsepriteGeometrySummary summary)
        {
            if (blob == null || blob.AtlasCount == 0 || blob.Atlases[0].CanvasWidth <= 0 || blob.Atlases[0].CanvasHeight <= 0) return false;
            ref AnimAtlasBlob mainAtlas = ref blob.Atlases[0];
            var byCell = new Dictionary<long, int>();
            if (summary.FrameRects != null)
                for (int i = 0; i < summary.FrameRects.Length; i++)
                {
                    AsepriteFrameRect r = summary.FrameRects[i];
                    if (r.W > 0 && r.H > 0) byCell[((long)(r.X / mainAtlas.CanvasWidth) << 32) | (uint)(r.Y / mainAtlas.CanvasHeight)] = Math.Max(16, r.DurationMs);
                }
            bool fallbackSingle = byCell.Count == 0 && blob.Tracks.Length == 1 && summary.FrameDurationsMs?.Length > 0;
            if (byCell.Count == 0 && !fallbackSingle) return false;

            bool changed = false;
            for (int c = 0; c < blob.ClipCount; c++)
            {
                ref AnimClipBlob clip = ref blob.Clips[c];
                bool clipChanged = false; int primaryMs = 0, minMs = int.MaxValue;
                int tEnd = Math.Min(blob.Tracks.Length, clip.TrackStart + clip.TrackCount);
                for (int t = Math.Max(0, clip.TrackStart); t < tEnd; t++)
                {
                    ref AnimTrackBlob tr = ref blob.Tracks[t];
                    if (tr.AtlasIndex != 0) { if (t == clip.TrackStart) primaryMs = tr.TotalDurationMs; minMs = Math.Min(minMs, tr.TotalDurationMs); continue; }
                    int sumMs = 0;
                    for (int f = 0; f < tr.FrameCount; f++)
                    {
                        ref AnimFrameBlob fr = ref blob.Frames[tr.FrameStart + f];
                        int newDur = fr.DurationMs;
                        if (!fr.HasCustomRect)
                        {
                            if (byCell.Count > 0 && byCell.TryGetValue(((long)fr.CellCol << 32) | (uint)fr.CellRow, out int m)) newDur = m;
                            else if (fallbackSingle && (uint)fr.FrameIndex < (uint)summary.FrameDurationsMs.Length) newDur = Math.Max(16, summary.FrameDurationsMs[fr.FrameIndex]);
                        }
                        if (fr.DurationMs != newDur) { fr.DurationMs = newDur; changed = clipChanged = true; }
                        sumMs += Math.Max(1, fr.DurationMs); fr.EndTimeMs = sumMs;
                    }
                    if (tr.TotalDurationMs != sumMs) { tr.TotalDurationMs = sumMs; changed = clipChanged = true; }
                    if (t == clip.TrackStart) primaryMs = sumMs;
                    minMs = Math.Min(minMs, sumMs);
                }
                if (!clipChanged) continue;
                clip.PrimaryDurationMs = primaryMs; clip.MinTrackDurationMs = minMs == int.MaxValue ? 0 : minMs;
                double maxSec = clip.MinTrackDurationSeconds;
                if (clip.TrackCount > 0)
                {
                    ref AnimTrackBlob pTrack = ref blob.Tracks[clip.TrackStart];
                    for (int m = Math.Max(0, clip.MarkerStart), mEnd = Math.Min(blob.Markers.Length, clip.MarkerStart + clip.MarkerCount); m < mEnd; m++)
                    {
                        ref AnimMarkerBlob mk = ref blob.Markers[m];
                        if ((uint)mk.FrameIndex < (uint)pTrack.FrameCount) { ref AnimFrameBlob f = ref blob.Frames[pTrack.FrameStart + mk.FrameIndex]; mk.TimeSeconds = Math.Min(maxSec, Math.Round((f.EndTimeMs - f.DurationMs) / 1000d, 4)); }
                        else if (mk.TimeSeconds > maxSec) mk.TimeSeconds = maxSec;
                    }
                }
                for (int w = Math.Max(0, clip.WindowStart), wEnd = Math.Min(blob.Windows.Length, clip.WindowStart + clip.WindowCount); w < wEnd; w++)
                {
                    ref AnimWindowBlob win = ref blob.Windows[w];
                    win.StartSeconds = Math.Min(win.StartSeconds, maxSec);
                    win.EndSeconds = Math.Clamp(win.EndSeconds, win.StartSeconds, maxSec);
                }
            }
            return changed;
        }
    }
}
