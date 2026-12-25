using UnityEditor;
using UnityEngine;
using ZeroEngine.GameFeel;

namespace ZeroEngine.FloatingText.Editor
{
    /// <summary>Inspector for <see cref="FloatingTextProfile"/> with one-click density and layout presets.</summary>
    [CustomEditor(typeof(FloatingTextProfile))]
    public sealed class FloatingTextProfileEditor : UnityEditor.Editor
    {
        public enum Preset
        {
            ArcadeHighDensity,
            BulletHellMax,
            CleanRestrained,
            ClassicFountain,
            MinimalVerticalStack,
        }

        private static readonly string[] PresetNames =
        {
            "爽快弹幕（推荐 · 高密度抛物线）",
            "极致满屏（割草狂欢）",
            "清晰克制（低干扰）",
            "经典喷泉（零重叠）",
            "极简竖排（清单式）",
        };

        public override void OnInspectorGUI()
        {
            DrawPresetBar();
            serializedObject.Update();
            DrawPropertiesExcluding(serializedObject, "m_Script");
            if (serializedObject.ApplyModifiedProperties())
                ((FloatingTextProfile)target).MarkChanged();
        }

        private void DrawPresetBar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("密度预设", EditorStyles.boldLabel, GUILayout.Width(64));
                if (GUILayout.Button("套用内置预设 ▾", EditorStyles.popup))
                {
                    var menu = new GenericMenu();
                    var profile = (FloatingTextProfile)target;
                    for (int i = 0; i < PresetNames.Length; i++)
                    {
                        var preset = (Preset)i;
                        menu.AddItem(new GUIContent(PresetNames[i]), false, () =>
                        {
                            Undo.RecordObject(profile, "Apply Floating Text Profile Preset");
                            ApplyPreset(profile, preset);
                            EditorUtility.SetDirty(profile);
                            Repaint();
                        });
                    }
                    menu.ShowAsContext();
                }
            }
        }

        public static void ApplyPreset(FloatingTextProfile profile, Preset preset)
        {
            if (!profile) return;
            profile.Layout ??= new FloatingTextLayoutSettings();
            profile.Crowd ??= new FloatingTextCrowdSettings();
            profile.Layout.ClampToScreen = true;
            profile.Layout.CapProtectedOverflow = true;
            profile.Layout.ScatterAssist = true;
            profile.Layout.ScatterGapPixels = 6f;
            profile.Layout.ScatterMaxHorizontalNudgePixels = 48f;
            profile.Layout.ScatterGridPixels = 8f;
            profile.Layout.ScatterCandidateCount = 12;
            profile.Layout.TargetHeadPaddingPixels = 12f;
            profile.Layout.CrowdStart = 30;
            profile.Layout.CrowdFull = 60;
            profile.Layout.FocusHoldSeconds = .22f;
            profile.Layout.FocusHoldCrowdSeconds = .52f;
            profile.SafeMarginPixels = 24f;
            switch (preset)
            {
                case Preset.ArcadeHighDensity:
                    profile.Layout.Mode = FloatingTextLayoutMode.Scatter;
                    profile.Layout.MaxPerGroup = 9;
                    profile.Layout.MinReadableSeconds = .22f;
                    profile.DefaultMergeWindowSeconds = .10f;
                    profile.HighDensityThreshold = 56;
                    profile.HighDensityMinWindowSeconds = .35f;
                    profile.HighDensityMinRefreshSeconds = .08f;
                    profile.InitialCapacity = 256;
                    profile.MaxCapacity = 1024;
                    break;

                case Preset.BulletHellMax:
                    profile.Layout.Mode = FloatingTextLayoutMode.Scatter;
                    profile.Layout.MaxPerGroup = 32;
                    profile.Layout.MinReadableSeconds = .18f;
                    profile.DefaultMergeWindowSeconds = .04f;
                    profile.HighDensityThreshold = 180;
                    profile.HighDensityMinWindowSeconds = .24f;
                    profile.HighDensityMinRefreshSeconds = .06f;
                    profile.InitialCapacity = 384;
                    profile.MaxCapacity = 1536;
                    break;

                case Preset.CleanRestrained:
                    profile.Layout.Mode = FloatingTextLayoutMode.Scatter;
                    profile.Layout.MaxPerGroup = 10;
                    profile.Layout.MinReadableSeconds = .22f;
                    profile.DefaultMergeWindowSeconds = .15f;
                    profile.HighDensityThreshold = 48;
                    profile.HighDensityMinWindowSeconds = .40f;
                    profile.HighDensityMinRefreshSeconds = .10f;
                    profile.InitialCapacity = 128;
                    profile.MaxCapacity = 1024;
                    break;

                case Preset.ClassicFountain:
                    profile.Layout.Mode = FloatingTextLayoutMode.Fountain;
                    profile.Layout.MaxPerGroup = 8;
                    profile.Layout.MinReadableSeconds = .20f;
                    profile.Layout.ResolveAcrossGroups = true;
                    profile.DefaultMergeWindowSeconds = .15f;
                    profile.HighDensityThreshold = 48;
                    profile.HighDensityMinWindowSeconds = .40f;
                    profile.HighDensityMinRefreshSeconds = .10f;
                    profile.InitialCapacity = 128;
                    profile.MaxCapacity = 1024;
                    break;

                case Preset.MinimalVerticalStack:
                    profile.Layout.Mode = FloatingTextLayoutMode.VerticalStack;
                    profile.Layout.MaxPerGroup = 6;
                    profile.Layout.MinReadableSeconds = .20f;
                    profile.Layout.ResolveAcrossGroups = true;
                    profile.DefaultMergeWindowSeconds = .15f;
                    profile.HighDensityThreshold = 36;
                    profile.HighDensityMinWindowSeconds = .45f;
                    profile.HighDensityMinRefreshSeconds = .10f;
                    profile.InitialCapacity = 128;
                    profile.MaxCapacity = 1024;
                    break;
            }
            profile.MarkChanged();
        }
    }
}
