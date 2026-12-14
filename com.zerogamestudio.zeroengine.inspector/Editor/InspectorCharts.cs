using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    public static class InspectorCharts
    {
        private static readonly Dictionary<Type, FieldInfo> ClipFields = new();
        internal static FieldInfo PrimaryClip(Type type)
        {
            if (type == null || !type.IsValueType || type.IsPrimitive || type.IsEnum || type.Namespace == "UnityEngine") return null;
            if (ClipFields.TryGetValue(type, out var cached)) return cached;
            FieldInfo only = null, primary = null;
            int count = 0;
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (field.FieldType != typeof(AudioClip) || field.IsNotSerialized ||
                    (!field.IsPublic && !field.IsDefined(typeof(SerializeField), false))) continue;
                only = field; count++;
                var name = ConfigFormLayout.MemberName(field.Name);
                if (string.Equals(name, "AudioClip", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "Clip", StringComparison.OrdinalIgnoreCase)) primary = field;
            }
            return ClipFields[type] = primary ?? (count == 1 ? only : null);
        }

        private static readonly Dictionary<AudioClip, float[]> Waves = new();
        private static readonly Func<AudioImporter,float[]> ReadPeaks = FindPeakReader();
        private const int Bins = 112;

        static InspectorCharts() => EditorApplication.projectChanged += Waves.Clear;

        private static Func<AudioImporter,float[]> FindPeakReader()
        {
            var util = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil")
                ?? typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.AudioUtil");
            var method = util?.GetMethod("GetMinMaxData", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null, new[]{typeof(AudioImporter)}, null);
            return method?.ReturnType == typeof(float[])
                ? (Func<AudioImporter,float[]>)Delegate.CreateDelegate(typeof(Func<AudioImporter,float[]>), method) : null;
        }

        internal static float[] BinPeaks(float[] data, int channels)
        {
            if (data == null || channels <= 0 || channels > data.Length / 2) return null;
            int samples = data.Length / (2 * channels);
            var bins = new float[Bins * 2];
            for (int i = 0; i < samples; i++)
            {
                int bin = (int)((long)i * Math.Min(Bins, samples) / samples) * 2;
                for (int c = 0; c < channels; c++)
                {
                    int index = (i * channels + c) * 2;
                    float a = Mathf.Clamp(data[index], -1, 1), b = Mathf.Clamp(data[index + 1], -1, 1);
                    bins[bin] = Mathf.Max(bins[bin], Mathf.Max(a, b));
                    bins[bin + 1] = Mathf.Min(bins[bin + 1], Mathf.Min(a, b));
                }
            }
            if (samples < Bins) Array.Resize(ref bins, samples * 2);
            return bins;
        }

        internal static float[] Wave(AudioClip clip)
        {
            if (Waves.TryGetValue(clip, out var wave)) return wave;
            if (Waves.Count >= 96) Waves.Clear();
            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(clip)) as AudioImporter;
            if (ReadPeaks != null && importer)
            {
                try { wave = BinPeaks(ReadPeaks(importer), clip.channels); }
                catch (UnityException) { wave = null; }
            }
            Waves[clip] = wave;
            return wave;
        }

        private static string Number(float n) => n.ToString("0.###", CultureInfo.InvariantCulture);
        private static bool Finite(float n) => !float.IsNaN(n) && !float.IsInfinity(n);

        private static Rect Plate(float height)
        {
            var rect = EditorGUILayout.GetControlRect(false, height);
            if (Event.current.type == EventType.Repaint)
            {
                InspectorSection.Fill(rect,ConfigFormPalette.Divider,4);
                InspectorSection.Fill(new Rect(rect.x+1,rect.y+1,rect.width-2,rect.height-2),ConfigFormPalette.ChartBody,3);
            }
            return rect;
        }

        private static Rect AudioButton(Rect plate) => new(plate.x + 10, plate.y + 8, 30, 30);
        private static Rect AudioPlot(Rect plate) => new(plate.x + 10, plate.y + 42, Mathf.Max(1, plate.width - 20), 28);

        internal static void DrawAudio(AudioClip clip)
        {
            if (!clip) return;
            var plate = Plate(78);
            var button = AudioButton(plate);
            var plot = AudioPlot(plate);
            bool playing = InspectorAudioPreview.IsPlaying(clip);
            bool busy = InspectorAudioPreview.Busy;
            bool available = InspectorAudioPreview.Available && !busy && clip.length > 0;
            // Transport controls don't change the property or its containing Odin change scope.
            bool changed = GUI.changed;
            using (new EditorGUI.DisabledScope(!available))
            {
                if (GUI.Button(button, new GUIContent("", available ? playing ? "停止" : "试听" : busy ? "其他音频正在试听" : "当前无法试听"), GUIStyle.none))
                {
                    if (playing) InspectorAudioPreview.Stop();
                    else InspectorAudioPreview.Play(clip, 0);
                }
                if (GUI.Button(plot, new GUIContent("", "点击定位试听"), GUIStyle.none))
                    InspectorAudioPreview.Play(clip, Mathf.InverseLerp(plot.x, plot.xMax, Event.current.mousePosition.x));
            }
            GUI.changed = changed;
            if (Event.current.type != EventType.Repaint) return;

            if (available && GUI.enabled)
            {
                EditorGUIUtility.AddCursorRect(button, MouseCursor.Link);
                EditorGUIUtility.AddCursorRect(plot, MouseCursor.SlideArrow);
            }
            Color accent = ConfigFormPalette.Accent;
            var face = available && GUI.enabled ? accent : ConfigFormPalette.PreviewEdge;
            if (button.Contains(Event.current.mousePosition) && available)
                face = Color.Lerp(face, InspectorSection.Ink, .18f);
            InspectorSection.Fill(button, face, 15);
            var center = button.center;
            if (playing)
                InspectorSection.Fill(new Rect(center.x - 5, center.y - 5, 10, 10), ConfigFormPalette.ChartBody, 1);
            else
            {
                using var scope = new Handles.DrawingScope(ConfigFormPalette.ChartBody);
                Handles.DrawAAConvexPolygon(new Vector3(center.x - 4, center.y - 6), new Vector3(center.x + 6, center.y),
                    new Vector3(center.x - 4, center.y + 6));
            }

            float elapsed = playing ? InspectorAudioPreview.Position : 0;
            float x = button.xMax + 9, width = Mathf.Max(1, plot.xMax - x);
            float timeWidth = Mathf.Min(width, clip.length >= 100 ? 82 : 62);
            if (width > timeWidth + 10)
            {
                var title = new GUIContent(clip.name, AssetDatabase.GetAssetPath(clip));
                InspectorSection.Text(new Rect(x, plate.y + 5, width - timeWidth - 4, 18), title, 11, true, InspectorSection.Ink);
                string format = Number(clip.frequency / 1000f) + " kHz  ·  " + clip.channels + " 声道";
                InspectorSection.Text(new Rect(x, plate.y + 22, width - timeWidth - 4, 16),
                    new GUIContent(format), 10, false, InspectorSection.Muted);
            }
            var timestamp = new Rect(plot.xMax - timeWidth, plate.y + 5, timeWidth, 18);
            InspectorSection.Text(timestamp, new GUIContent(Number(clip.length) + " s"), 12, true,
                ConfigFormPalette.AudioInk, TextAnchor.MiddleRight);
            timestamp.y += 16;
            string state = playing ? elapsed.ToString("0.00", CultureInfo.InvariantCulture) + " s" :
                busy ? "占用中" : !available ? "不可用" : "试听";
            InspectorSection.Text(timestamp, new GUIContent(state), 10, false,
                playing ? accent : InspectorSection.Muted, TextAnchor.MiddleRight);

            DrawWave(clip, plot, playing, playing ? Mathf.Clamp01(elapsed / clip.length) : 0);
        }

        private static void DrawWave(AudioClip clip, Rect plot, bool playing, float progress)
        {
            float cursor = plot.x + progress * plot.width;
            float mid = plot.center.y;
            var accent = ConfigFormPalette.Accent;
            if (playing)
                InspectorSection.Fill(new Rect(plot.x, plot.y, cursor - plot.x, plot.height),
                    Color.Lerp(ConfigFormPalette.ChartBody, accent, .18f));
            for (int i = 0; i <= 4; i++)
                InspectorSection.Fill(new Rect(plot.x + plot.width * i / 4, plot.y, 1, plot.height), ConfigFormPalette.Grid);
            InspectorSection.Fill(new Rect(plot.x, mid, plot.width, 1), ConfigFormPalette.Divider);

            var wave = Wave(clip);
            if (wave != null)
            {
                float step = plot.width / (wave.Length / 2);
                var ink = ConfigFormPalette.AudioInk;
                for (int i = 0; i < wave.Length; i += 2)
                {
                    float x = plot.x + step * (i / 2);
                    float top = mid - wave[i] * plot.height * .5f, bottom = mid - wave[i + 1] * plot.height * .5f;
                    InspectorSection.Fill(new Rect(x, top, Mathf.Max(1, step - .5f), Mathf.Max(1, bottom - top)),
                        x < cursor ? accent : ink);
                }
            }
            else
                InspectorSection.Text(plot, new GUIContent("暂无波形"), 10, false, InspectorSection.Muted, TextAnchor.MiddleCenter);
            if (playing)
                InspectorSection.Fill(new Rect(cursor - 1, plot.y, 2, plot.height), InspectorSection.Ink);
        }

        private static void Ruler(Rect rect, float seconds)
        {
            string[] captions = { "0 s", Number(seconds*.5f)+" s", Number(seconds)+" s" };
            for (int i=0;i<3;i++)
            {
                float width = rect.width*.32f, x = rect.x+(rect.width-width)*i*.5f;
                var align = i==0 ? TextAnchor.MiddleLeft : i==1 ? TextAnchor.MiddleCenter : TextAnchor.MiddleRight;
                InspectorSection.Text(new Rect(x,rect.y,width,rect.height),new GUIContent(captions[i]),10,false,InspectorSection.Muted,align);
            }
        }

        // A Unity Rect uses a corner. Games can explicitly register fields whose position is a center offset.
        private static readonly HashSet<(Type, string)> Centered = new();
        public static void RegisterCenteredRect(Type owner, string member)
        {
            if (owner != null && !string.IsNullOrEmpty(member)) Centered.Add((owner,member));
        }
        internal static bool IsCentered(FieldInfo field) =>
            field != null && Centered.Contains((field.DeclaringType,ConfigFormLayout.MemberName(field.Name)));

        internal static void DrawRect(Vector2 position, Vector2 size, bool centered = false)
        {
            if (!Finite(position.x) || !Finite(position.y) || !Finite(size.x) || !Finite(size.y)) return;
            var plate = Plate(87);
            if (Event.current.type != EventType.Repaint) return;
            float textWidth = Mathf.Min(115,plate.width*.35f);
            var plot = new Rect(plate.x+11,plate.y+9,Mathf.Max(1,plate.width-textWidth-30),plate.height-18);
            var corner = centered ? position-size*.5f : position;
            var opposite = corner+size;
            var low = Vector2.Min(Vector2.Min(corner,opposite),Vector2.zero);
            var high = Vector2.Max(Vector2.Max(corner,opposite),Vector2.zero);
            var extent = high-low;
            if (!Finite(extent.x) || !Finite(extent.y)) return;
            float scale = Mathf.Min(plot.width/Mathf.Max(extent.x,.001f),plot.height/Mathf.Max(extent.y,.001f))*.77f;
            var middle = low+extent*.5f;
            Vector2 Point(Vector2 v) => plot.center+new Vector2((v.x-middle.x)*scale,(middle.y-v.y)*scale);
            for (int i=0;i<=8;i++) InspectorSection.Fill(new Rect(plot.x+i*plot.width/8,plot.y,1,plot.height),ConfigFormPalette.Grid);
            for (int i=0;i<=4;i++) InspectorSection.Fill(new Rect(plot.x,plot.y+i*plot.height/4,plot.width,1),ConfigFormPalette.Grid);
            var origin = Point(Vector2.zero);
            InspectorSection.Fill(new Rect(origin.x,plot.y,1,plot.height),ConfigFormPalette.PreviewEdge);
            InspectorSection.Fill(new Rect(plot.x,origin.y,plot.width,1),ConfigFormPalette.PreviewEdge);
            var min = Vector2.Min(Point(corner),Point(opposite));
            var max = Vector2.Max(Point(corner),Point(opposite));
            var shape = new Rect(min,Vector2.Max(max-min,Vector2.one));
            InspectorSection.Fill(shape,ConfigFormPalette.Accent);
            InspectorSection.Fill(new Rect(shape.x+1,shape.y+1,shape.width-2,shape.height-2),ConfigFormPalette.ShapeFill);
            var anchor = Point(position);
            InspectorSection.Fill(new Rect(anchor.x-2,anchor.y-2,4,4),InspectorSection.Ink,2);
            InspectorSection.Fill(new Rect(origin.x-3,origin.y,7,1),InspectorSection.Ink);
            InspectorSection.Fill(new Rect(origin.x,origin.y-3,1,7),InspectorSection.Ink);

            float x = plate.xMax-textWidth-9;
            InspectorSection.Text(new Rect(x,plate.y+6,textWidth,15),new GUIContent("宽 × 高"),10,false,InspectorSection.Muted);
            InspectorSection.Text(new Rect(x,plate.y+20,textWidth,26),new GUIContent(Number(size.x)+" × "+Number(size.y)),18,true,InspectorSection.Ink);
            InspectorSection.Text(new Rect(x,plate.y+47,textWidth,15),new GUIContent(centered?"中心偏移":"位置"),10,false,InspectorSection.Muted);
            InspectorSection.Text(new Rect(x,plate.y+61,textWidth,18),new GUIContent("X "+Number(position.x)+"    Y "+Number(position.y)),12,false,InspectorSection.Ink);
        }

        // Both lanes use base configuration seconds from the start of charge.
        public static void DrawTiming(float interval, int levels, float hold, bool accurate, float start, float duration)
        {
            if (!Finite(interval) || !Finite(hold) || interval<0 || levels<1 || hold<0) return;
            float full = interval*levels, release = full+hold;
            bool window = accurate && Finite(start) && Finite(duration) && start>=0 && duration>0 && Finite(start+duration);
            float extent = Mathf.Max(release,window ? start+duration : 0);
            if (!Finite(extent) || extent<=0) return;
            var plate = Plate(window ? 125 : 97);
            if (Event.current.type != EventType.Repaint) return;
            float x = plate.x+10, width = Mathf.Max(1,plate.width-20);
            var heading = new GUIContent("基础蓄力时序","按配置秒数绘制，实战攻速及修正会改变时机。");
            InspectorSection.Text(new Rect(x,plate.y+4,width*.6f,20),heading,13,true,InspectorSection.Ink);
            InspectorSection.Text(new Rect(x+width*.6f,plate.y+4,width*.4f,20),new GUIContent("松开输入  "+Number(release)+" s"),
                12,true,InspectorSection.Ink,TextAnchor.MiddleRight);

            float labelWidth = Mathf.Min(44,width*.24f);
            var lane = new Rect(x+labelWidth,plate.y+35,Mathf.Max(1,width-labelWidth),13);
            float ToX(float time) => lane.x+lane.width*(time/extent);
            InspectorSection.Text(new Rect(x,lane.y-3,labelWidth,19),new GUIContent("蓄力"),11,false,InspectorSection.Ink);
            InspectorSection.Fill(lane,ConfigFormPalette.Grid,3);
            InspectorSection.Fill(new Rect(lane.x,lane.y,ToX(full)-lane.x,lane.height),ConfigFormPalette.Accent,3);
            if (levels<=24)
                for (int i=1;i<=levels;i++)
                    InspectorSection.Fill(new Rect(Mathf.Clamp(ToX(interval*i)-1,lane.x,lane.xMax-1),lane.y-3,1,lane.height+6),InspectorSection.Ink);
            if (window)
            {
                lane.y += 26;
                InspectorSection.Text(new Rect(x,lane.y-3,labelWidth,19),new GUIContent("精准"),11,true,ConfigFormPalette.WindowInk);
                InspectorSection.Fill(lane,ConfigFormPalette.Grid,3);
                InspectorSection.Fill(new Rect(ToX(start),lane.y,Mathf.Max(1,ToX(start+duration)-ToX(start)),lane.height),ConfigFormPalette.WindowInk,3);
            }
            Ruler(new Rect(lane.x,lane.yMax+1,lane.width,15),extent);
            string detail = levels+" 段  ·  满蓄 "+Number(full)+" s";
            InspectorSection.Text(new Rect(x,plate.yMax-27,window?width*.46f:width,21),new GUIContent(detail),11,true,ConfigFormPalette.Accent);
            if (window)
                InspectorSection.Text(new Rect(x+width*.45f,plate.yMax-27,width*.55f,21),
                    new GUIContent("精准  "+Number(start)+" – "+Number(start+duration)+" s"),11,true,ConfigFormPalette.WindowInk,TextAnchor.MiddleRight);
        }
    }
}
