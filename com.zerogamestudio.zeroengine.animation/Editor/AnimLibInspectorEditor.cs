using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Animation;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Editor
{
    /// <summary>
    /// 交互式 .animlib 可视化预览与打点检视器：
    /// 支持实时播放/暂停、逐帧拖拽、方向与动作切换、可视化时间轴与一键标注 contact / footstep / window.cancel 并写回 .animlib JSON。
    /// </summary>
    [CustomEditor(typeof(AnimLibraryAsset))]
    public sealed class AnimLibInspectorEditor : UnityEditor.Editor
    {
        private int _clipIdx, _trackOffset, _frameOffset;
        private bool _playing = true;
        private float _speed = 1f;
        private double _playClock, _lastEditorTime;

        private void OnEnable()
        {
            _lastEditorTime = EditorApplication.timeSinceStartup;
            EditorApplication.update += OnEditorUpdate;
        }

        private void OnDisable() => EditorApplication.update -= OnEditorUpdate;

        private void OnEditorUpdate()
        {
            if (!_playing || target == null) return;
            double now = EditorApplication.timeSinceStartup;
            double dt = Math.Max(0d, Math.Min(0.1d, now - _lastEditorTime));
            _lastEditorTime = now;
            _playClock += dt * _speed;
            Repaint();
        }

        public override void OnInspectorGUI()
        {
            var asset = (AnimLibraryAsset)target;
            AnimLibraryBlob blob = asset.GetCompiled();
            if (blob == null || blob.ClipCount == 0)
            {
                EditorGUILayout.HelpBox("动作库为空或解析失败：" + asset.LastCompileError, MessageType.Error);
                return;
            }

            EditorGUILayout.LabelField("动作库 ID", blob.LibraryId.Raw, EditorStyles.boldLabel);
            EditorGUILayout.LabelField("概览", $"{blob.ClipCount} 动作 | {blob.Tracks.Length} 轨道 | {blob.Frames.Length} 帧 | {blob.AtlasCount} 图集");

            _clipIdx = Mathf.Clamp(_clipIdx, 0, blob.ClipCount - 1);
            string[] clipNames = new string[blob.ClipCount];
            for (int i = 0; i < blob.ClipCount; i++) clipNames[i] = $"{blob.Clips[i].ClipId.Raw} ({blob.Clips[i].LoopMode})";
            int nextClip = EditorGUILayout.Popup("动作 (Clip)", _clipIdx, clipNames);
            if (nextClip != _clipIdx) { _clipIdx = nextClip; _trackOffset = 0; _frameOffset = 0; _playClock = 0d; }

            ref AnimClipBlob clip = ref blob.Clips[_clipIdx];
            if (clip.TrackCount <= 0) return;

            _trackOffset = Mathf.Clamp(_trackOffset, 0, clip.TrackCount - 1);
            string[] dirNames = new string[clip.TrackCount];
            for (int t = 0; t < clip.TrackCount; t++)
            {
                ref AnimTrackBlob tr = ref blob.Tracks[clip.TrackStart + t];
                dirNames[t] = $"{tr.Direction} (atlas#{tr.AtlasIndex}, {tr.FrameCount}f{(tr.MirrorX ? ", FlipX" : "")})";
            }
            _trackOffset = EditorGUILayout.Popup("方向轨 (Track)", _trackOffset, dirNames);

            ref AnimTrackBlob track = ref blob.Tracks[clip.TrackStart + _trackOffset];
            if (track.FrameCount <= 0) return;

            double dur = Math.Max(0.001d, track.TotalDurationSeconds);
            if (_playing) _frameOffset = blob.FindFrameOffset(in track, AnimMath.WrapTime(_playClock, dur));
            _frameOffset = Mathf.Clamp(_frameOffset, 0, track.FrameCount - 1);

            DrawPreviewCanvas(asset, blob, in track, _frameOffset);
            DrawPlaybackControls(in track);
            DrawTimelineBar(blob, in clip, in track, _frameOffset);
            DrawMarkerQuickActions(asset, blob, _clipIdx, in track, _frameOffset);
        }

        private static void DrawPreviewCanvas(AnimLibraryAsset asset, AnimLibraryBlob blob, in AnimTrackBlob track, int frameOff)
        {
            Rect box = GUILayoutUtility.GetRect(220f, 220f, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(box, new Color(0.13f, 0.14f, 0.17f, 1f));
            Texture2D tex = asset.GetDiffuseTexture(track.AtlasIndex);
            if (tex == null || !blob.TryGetAtlas(track.AtlasIndex, out AnimAtlasBlob atlas)) return;

            ref AnimFrameBlob fr = ref blob.Frames[track.FrameStart + frameOff];
            Rect uv;
            float aspect;
            string cellInfo;
            if (fr.HasCustomRect)
            {
                float imgW = Mathf.Max(1f, tex.width), imgH = Mathf.Max(1f, tex.height);
                float u0 = fr.PixelX / imgW;
                float du = fr.PixelW / imgW;
                float dv = fr.PixelH / imgH;
                float v0 = Mathf.Clamp01(1f - (fr.PixelY + fr.PixelH) / imgH);
                uv = new Rect(u0, v0, du, dv);
                aspect = fr.PixelH > 0 ? (float)fr.PixelW / fr.PixelH : 1f;
                cellInfo = $"Rect ({fr.PixelX},{fr.PixelY},{fr.PixelW}x{fr.PixelH})";
            }
            else
            {
                float invC = 1f / Mathf.Max(1, atlas.Columns), invR = 1f / Mathf.Max(1, atlas.Rows);
                uv = new Rect(fr.CellCol * invC, (atlas.Rows - 1 - fr.CellRow) * invR, invC, invR);
                aspect = atlas.CanvasHeight > 0 ? (float)atlas.CanvasWidth / atlas.CanvasHeight : 1f;
                cellInfo = $"Cell ({fr.CellCol},{fr.CellRow})";
            }
            if (track.MirrorX) uv = new Rect(uv.xMax, uv.y, -uv.width, uv.height);

            float drawH = box.height - 20f;
            float drawW = Mathf.Min(box.width - 20f, drawH * aspect);
            drawH = drawW / Mathf.Max(0.01f, aspect);
            Rect drawRect = new Rect(box.center.x - drawW * 0.5f, box.center.y - drawH * 0.5f, drawW, drawH);
            FilterMode prevFilter = tex.filterMode;
            GUI.DrawTextureWithTexCoords(drawRect, tex, uv, true);
            EditorGUI.DropShadowLabel(new Rect(box.x + 6f, box.y + 4f, box.width - 12f, 20f),
                $"Frame {frameOff}/{track.FrameCount - 1} | {cellInfo} | {fr.DurationMs} ms");
            _ = prevFilter;
        }

        private void DrawPlaybackControls(in AnimTrackBlob track)
        {
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(_playing ? "暂停" : "播放", GUILayout.Width(54)))
            { _playing = !_playing; _lastEditorTime = EditorApplication.timeSinceStartup; }
            if (GUILayout.Button("<", GUILayout.Width(28))) { _playing = false; _frameOffset = (_frameOffset - 1 + track.FrameCount) % track.FrameCount; }
            if (GUILayout.Button(">", GUILayout.Width(28))) { _playing = false; _frameOffset = (_frameOffset + 1) % track.FrameCount; }
            int scrubbed = EditorGUILayout.IntSlider(_frameOffset, 0, Math.Max(0, track.FrameCount - 1));
            if (scrubbed != _frameOffset) { _playing = false; _frameOffset = scrubbed; }
            _speed = EditorGUILayout.Slider(_speed, 0.1f, 2.5f, GUILayout.Width(110));
            EditorGUILayout.EndHorizontal();
        }

        private static void DrawTimelineBar(AnimLibraryBlob blob, in AnimClipBlob clip, in AnimTrackBlob track, int curFrame)
        {
            Rect bar = GUILayoutUtility.GetRect(180f, 26f, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(bar, new Color(0.18f, 0.19f, 0.22f, 1f));
            double dur = Math.Max(0.001d, track.TotalDurationSeconds);

            // 判定窗口（绿色半透）
            for (int w = 0; w < clip.WindowCount; w++)
            {
                ref AnimWindowBlob win = ref blob.Windows[clip.WindowStart + w];
                float x0 = bar.x + (float)(win.StartSeconds / dur) * bar.width;
                float x1 = bar.x + (float)(win.EndSeconds / dur) * bar.width;
                EditorGUI.DrawRect(new Rect(x0, bar.y + 2f, Mathf.Max(2f, x1 - x0), bar.height - 4f), new Color(0.2f, 0.8f, 0.4f, 0.35f));
            }
            // 当前帧高亮
            ref AnimFrameBlob fr = ref blob.Frames[track.FrameStart + curFrame];
            double fStart = (fr.EndTimeMs - fr.DurationMs) / 1000d;
            float fx0 = bar.x + (float)(fStart / dur) * bar.width;
            float fw = Mathf.Max(3f, (float)(fr.DurationMs / 1000d / dur) * bar.width);
            EditorGUI.DrawRect(new Rect(fx0, bar.y, fw, bar.height), new Color(0.25f, 0.65f, 1f, 0.45f));

            // 事件标记（contact 红色、其他黄色）
            for (int m = 0; m < clip.MarkerCount; m++)
            {
                ref AnimMarkerBlob mk = ref blob.Markers[clip.MarkerStart + m];
                float mx = bar.x + (float)(mk.TimeSeconds / dur) * bar.width;
                Color col = mk.MarkerId == AnimKnownIds.MarkerContact ? new Color(1f, 0.25f, 0.25f, 1f) : new Color(1f, 0.85f, 0.2f, 1f);
                EditorGUI.DrawRect(new Rect(mx - 1.5f, bar.y, 3f, bar.height), col);
            }
        }

        private void DrawMarkerQuickActions(AnimLibraryAsset asset, AnimLibraryBlob blob, int clipIdx, in AnimTrackBlob track, int frameOff)
        {
            string assetPath = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(assetPath) || !assetPath.EndsWith(".animlib", StringComparison.OrdinalIgnoreCase)) return;

            ref AnimFrameBlob fr = ref blob.Frames[track.FrameStart + frameOff];
            ref AnimClipBlob clip = ref blob.Clips[clipIdx];
            double maxSec = clip.MinTrackDurationSeconds > 0d ? Math.Min(track.TotalDurationSeconds, clip.MinTrackDurationSeconds) : track.TotalDurationSeconds;
            double frameStartSec = Math.Min(maxSec, Math.Round((fr.EndTimeMs - fr.DurationMs) / 1000d, 4));
            double totalSec = Math.Round(maxSec, 4);

            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button($"标此帧为 contact ({frameStartSec:0.###}s)"))
                MutateAnimLibAndReimport(assetPath, b => UpsertMarker(b, clipIdx, AnimKnownIds.MarkerContact, frameStartSec, frameOff));
            if (GUILayout.Button($"添加 footstep ({frameStartSec:0.###}s)"))
                MutateAnimLibAndReimport(assetPath, b => UpsertMarker(b, clipIdx, AnimKnownIds.MarkerFootstep, frameStartSec, frameOff));
            if (GUILayout.Button("设取消窗(此帧→末)"))
                MutateAnimLibAndReimport(assetPath, b => UpsertWindow(b, clipIdx, AnimKnownIds.WindowCancel, frameStartSec, totalSec));
            EditorGUILayout.EndHorizontal();
        }

        public static bool MutateAnimLibAndReimport(string assetPath, Action<AnimLibraryBlob> mutator)
        {
            string full = AnimLibScriptedImporter.ResolvePhysicalPath(assetPath);
            if (string.IsNullOrEmpty(full) || !File.Exists(full)) return false;
            if (!AnimLibraryJsonCodec.TryParse(File.ReadAllText(full), out AnimLibraryBlob blob, out _)) return false;
            mutator(blob);
            AnimValidationResult check = AnimLibraryValidator.Validate(blob);
            if (!check.IsValid)
            {
                Debug.LogError($"[AnimLibInspector] 拒绝写回非法 .animlib（已保护原文件）：{check.Issues[0]}");
                return false;
            }
            string updated = AnimLibraryJsonCodec.Serialize(blob);
            File.WriteAllText(full, updated, new UTF8Encoding(false));
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            return true;
        }

        public static void UpsertMarker(AnimLibraryBlob blob, int clipIdx, AnimStableId markerId, double timeSec, int frameIdx)
        {
            var list = new List<AnimMarkerBlob>(blob.Markers);
            ref AnimClipBlob c = ref blob.Clips[clipIdx];
            int insertAt = c.MarkerStart + c.MarkerCount;
            for (int i = c.MarkerStart; i < insertAt; i++)
            {
                if (list[i].MarkerId == markerId && markerId == AnimKnownIds.MarkerContact)
                { list[i] = new AnimMarkerBlob { MarkerId = markerId, TimeSeconds = timeSec, FrameIndex = frameIdx, Payload = list[i].Payload }; blob.Markers = list.ToArray(); return; }
            }
            list.Insert(insertAt, new AnimMarkerBlob { MarkerId = markerId, TimeSeconds = timeSec, FrameIndex = frameIdx, Payload = string.Empty });
            c.MarkerCount++;
            for (int i = clipIdx + 1; i < blob.ClipCount; i++) blob.Clips[i].MarkerStart++;
            blob.Markers = list.ToArray();
        }

        public static void UpsertWindow(AnimLibraryBlob blob, int clipIdx, AnimStableId windowId, double startSec, double endSec)
        {
            var list = new List<AnimWindowBlob>(blob.Windows);
            ref AnimClipBlob c = ref blob.Clips[clipIdx];
            int end = c.WindowStart + c.WindowCount;
            for (int i = c.WindowStart; i < end; i++)
            {
                if (list[i].WindowId == windowId)
                { list[i] = new AnimWindowBlob { WindowId = windowId, StartSeconds = startSec, EndSeconds = Math.Max(startSec, endSec) }; blob.Windows = list.ToArray(); return; }
            }
            list.Insert(end, new AnimWindowBlob { WindowId = windowId, StartSeconds = startSec, EndSeconds = Math.Max(startSec, endSec) });
            c.WindowCount++;
            for (int i = clipIdx + 1; i < blob.ClipCount; i++) blob.Clips[i].WindowStart++;
            blob.Windows = list.ToArray();
        }
    }
}
