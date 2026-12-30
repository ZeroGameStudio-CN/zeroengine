using System;
using System.IO;
using System.Text;
using UnityEditor;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Editor
{
    /// <summary>
    /// Aseprite .aseprite.json 自动直出同步器：
    /// 美术保存 .aseprite.json 后，自动把新帧时长同步到引用它的同级 .animlib（完整保留策划手打的 contact 标记、窗口与挂点）。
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

                string nextJson = AnimLibraryJsonCodec.Serialize(blob);
                if (string.Equals(raw, nextJson, StringComparison.Ordinal)) continue;
                File.WriteAllText(fullLib, nextJson, new UTF8Encoding(false));
                string assetPath = Path.Combine(Path.GetDirectoryName(normGeom) ?? string.Empty, Path.GetFileName(fullLib)).Replace('\\', '/');
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                synced++;
            }
            return synced;
        }

        /// <summary>无损同步 Aseprite 帧时长（保留原有 markers / windows / sockets / transitions）。</summary>
        public static bool ApplyGeometryDurations(AnimLibraryBlob blob, in AsepriteGeometrySummary summary)
        {
            if (blob == null || summary.FrameDurationsMs == null || summary.FrameDurationsMs.Length == 0) return false;
            bool changed = false;
            int totalFrames = summary.FrameDurationsMs.Length;
            for (int t = 0; t < blob.Tracks.Length; t++)
            {
                ref AnimTrackBlob tr = ref blob.Tracks[t];
                int sumMs = 0;
                for (int f = 0; f < tr.FrameCount; f++)
                {
                    ref AnimFrameBlob fr = ref blob.Frames[tr.FrameStart + f];
                    int srcIdx = fr.FrameIndex >= 0 && fr.FrameIndex < totalFrames ? fr.FrameIndex : -1;
                    if (srcIdx >= 0 && fr.DurationMs != summary.FrameDurationsMs[srcIdx])
                    {
                        fr.DurationMs = summary.FrameDurationsMs[srcIdx];
                        changed = true;
                    }
                    sumMs += Math.Max(1, fr.DurationMs);
                    fr.EndTimeMs = sumMs;
                }
                if (tr.TotalDurationMs != sumMs) { tr.TotalDurationMs = sumMs; changed = true; }
            }
            return changed;
        }
    }
}
