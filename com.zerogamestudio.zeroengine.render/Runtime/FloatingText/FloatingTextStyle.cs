using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ZeroEngine.FloatingText
{
    /// <summary>
    /// Authorable look and motion of one kind of floating text. Duplicate an asset to make a preset; every
    /// display created from it shares geometry settings and evaluates the same module list.
    /// </summary>
    [CreateAssetMenu(fileName = "FloatingTextStyle", menuName = "ZeroEngine/Floating Text/Style", order = 410)]
    public sealed class FloatingTextStyle : ScriptableObject
    {
        [Header("字体")]
        public TMP_FontAsset Font;
        [Tooltip("可选；为空时使用字体自带材质。")]
        public Material MaterialOverride;
        public TMP_SpriteAsset SpriteAsset;
        [Min(.01f)] public float FontSize = 4f;
        public FontStyles FontStyle = FontStyles.Normal;
        public float CharacterSpacing;

        [Header("颜色")]
        public Color Color = Color.white;
        public bool UseGradient;
        public VertexGradient Gradient = new(Color.white, Color.white, Color.white, Color.white);

        [Header("尺寸与寿命")]
        [Min(0f)] public float Scale = 1f;
        [Min(0f), Tooltip("可读时长；之后进入退场模块。")]
        public float Lifetime = 1f;
        [Min(0f), Tooltip("合并涨数刷新后至少保留的可读时长（秒），防止最终总额来不及看清就消失。")]
        public float MinPostMergeReadableSeconds = .15f;
        public bool UnscaledTime;

        [Header("数字格式")]
        [Range(0, 6)] public int Decimals;
        [Tooltip("千位分隔符；留空表示不分隔。")]
        public string ThousandsSeparator = string.Empty;
        [Tooltip("启用后把大数字缩写为 K / M / B / T（0 GC 字符缓冲格式化）。")]
        public bool ShortenNumbers;
        [Min(1000f)] public double ShortenThreshold = 10000d;
        [Range(0, 2)] public int ShortenDecimals = 1;
        public string[] ShortenSuffixes = { "K", "M", "B", "T" };

        [Header("相机缩放（可选）")]
        public bool OrthographicScaling;
        [Min(.1f)] public float ReferenceOrthoSize = 5.4f;
        public bool DistanceScaling;
        [Min(.1f)] public float BaseDistance = 15f;
        [Min(.1f)] public float MinCameraScale = .5f;
        [Min(.1f)] public float MaxCameraScale = 1.5f;

        [Header("渲染排序")]
        public int SortingLayerId;
        public int SortingOrder;
        [Tooltip("合批网格所在的 GameObject 层。")]
        public int Layer;

        [Header("布局")]
        [Min(0f), Tooltip("布局硬约束默认 0（立刻到位，保证零叠字）；仅在特殊柔性场景下可设正值。")]
        public float PlacementSmoothing;

        [SerializeReference]
        public List<FloatingTextModule> Modules = new()
        {
            new FloatingTextFadeIn(), new FloatingTextFadeOut(), new FloatingTextRise(), new FloatingTextShake(),
            new FloatingTextScaleOverTime(), new FloatingTextPulse(), new FloatingTextRetire(),
        };

        [NonSerialized] private int version = 1;
        /// <summary>Bumps whenever the asset changes in the Editor; renderers rebuild cached geometry.</summary>
        public int Version => version;

        public Material ResolveMaterial(TMP_FontAsset font = null)
        {
            var f = font ? font : Font;
            if (MaterialOverride && (!font || ReferenceEquals(font, Font))) return MaterialOverride;
            return f ? f.material : null;
        }

        public float ComputeCameraScale(Camera camera, Vector3 worldPosition)
        {
            if (!camera) return 1f;
            float factor = 1f;
            if (OrthographicScaling && camera.orthographic && ReferenceOrthoSize > 1e-4f)
                factor = camera.orthographicSize / ReferenceOrthoSize;
            else if (DistanceScaling && !camera.orthographic && BaseDistance > 1e-4f)
            {
                float depth = Vector3.Dot(worldPosition - camera.transform.position, camera.transform.forward);
                factor = Mathf.Max(.01f, depth) / BaseDistance;
            }
            else return 1f;
            return Mathf.Clamp(factor, Mathf.Max(.05f, MinCameraScale), Mathf.Max(MinCameraScale, MaxCameraScale));
        }

        public float LeaveDuration
        {
            get
            {
                float d = 0f;
                if (Modules != null) foreach (var m in Modules) if (m != null && m.Enabled) d = Mathf.Max(d, m.LeaveDuration);
                return d;
            }
        }

        public float RetireDuration
        {
            get
            {
                float d = 0f;
                if (Modules != null) foreach (var m in Modules) if (m != null && m.Enabled) d = Mathf.Max(d, m.RetireDuration);
                return d;
            }
        }

        /// <summary>Multiplicative peak horizontal scale reserve across all enabled modules (capped to keep layout bounded).</summary>
        public float LayoutScaleReserveX
        {
            get
            {
                float product = 1f;
                if (Modules != null)
                    foreach (var m in Modules)
                        if (m != null && m.Enabled) product *= Mathf.Max(1f, m.LayoutScaleReserveX);
                return Mathf.Min(product, 2.5f);
            }
        }

        /// <summary>Multiplicative peak vertical scale reserve across all enabled modules (capped to keep layout bounded).</summary>
        public float LayoutScaleReserveY
        {
            get
            {
                float product = 1f;
                if (Modules != null)
                    foreach (var m in Modules)
                        if (m != null && m.Enabled) product *= Mathf.Max(1f, m.LayoutScaleReserveY);
                return Mathf.Min(product, 2.5f);
            }
        }

        /// <summary>Maximum peak scale reserve across X and Y.</summary>
        public float LayoutScaleReserve => Mathf.Max(LayoutScaleReserveX, LayoutScaleReserveY);

        public void GetAffixes(out string prefix, out string suffix)
        {
            prefix = suffix = null;
            if (Modules == null) return;
            foreach (var m in Modules)
                if (m is FloatingTextAffix affix && affix.Enabled)
                { prefix = affix.Prefix; suffix = affix.Suffix; return; }
        }

        public T GetModule<T>() where T : FloatingTextModule
        {
            if (Modules != null) foreach (var m in Modules) if (m is T t && m.Enabled) return t;
            return null;
        }

        /// <summary>Evaluates all enabled modules for one display.</summary>
        public FloatingTextPose Evaluate(in FloatingTextModuleContext context)
        {
            var pose = FloatingTextPose.Identity;
            if (Modules == null) return pose;
            for (int i = 0; i < Modules.Count; i++)
            {
                var module = Modules[i];
                if (module != null && module.Enabled) module.Evaluate(context, ref pose);
            }
            return pose;
        }

        public void MarkChanged() => version = version == int.MaxValue ? 1 : version + 1;

        private void OnValidate() => MarkChanged();
    }
}
