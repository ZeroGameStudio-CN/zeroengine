using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>Pure presentation. The caller retains the displayed snapshot until Hide or the next Apply.</summary>
    public sealed class RenderPoseRenderer : IDisposable
    {
        private static readonly int MainTex = Shader.PropertyToID("_MainTex");
        private static readonly int BaseMap = Shader.PropertyToID("_BaseMap");
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorProperty = Shader.PropertyToID("_Color");
        private static readonly int RendererColor = Shader.PropertyToID("_RendererColor");
        private static readonly int Flip = Shader.PropertyToID("_Flip");
        private readonly Transform parent;
        private readonly SpriteRenderer style;
        private readonly bool originalStyleEnabled;
        private readonly Vector3 offset;
        private readonly List<LayerView> views = new();
        private readonly MaterialPropertyBlock properties = new();
        private int activeViewCount;
        private bool hasMeshViews;
        private bool disposed;

        internal sealed class LayerView
        {
            public Renderer Renderer;
            public SpriteRenderer SpriteRenderer;
            public MeshFilter Filter;
            public Material[] Materials;
            public Sprite LastMappedSprite;
            public bool Active;
        }

        internal int ActiveViewCount => activeViewCount;
        internal LayerView GetView(int index) => views[index];

        public RenderPoseRenderer(Transform parent, SpriteRenderer style, Vector3 localOffset = default)
        {
            this.parent = parent ? parent : throw new ArgumentNullException(nameof(parent));
            this.style = style ? style : throw new ArgumentNullException(nameof(style));
            originalStyleEnabled = style.enabled;
            offset = localOffset;
        }

        /// <summary>Unbinds only borrowed MeshFilter references before a reusable snapshot destroys owned meshes.</summary>
        internal void UnbindBorrowedMeshes()
        {
            if (!hasMeshViews) return;
            for (int i = 0; i < views.Count; i++)
            {
                var view = views[i];
                if (view != null && view.Filter) view.Filter.sharedMesh = null;
            }
        }

        public void Apply(RenderPoseSnapshot snapshot)
        {
            if (disposed) throw new ObjectDisposedException(nameof(RenderPoseRenderer));
            if (!parent || !style || snapshot == null)
            {
                Hide();
                return;
            }

            if (style.enabled) style.enabled = false;
            int layerCount = snapshot.Layers.Count;
            if (layerCount == 0)
            {
                for (int i = 0; i < views.Count; i++)
                    DeactivateView(views[i]);
                activeViewCount = 0;
                hasMeshViews = false;
                return;
            }

            int styleLayer = style.gameObject.layer;
            int styleSortingLayer = style.sortingLayerID;
            int styleSortingOrder = style.sortingOrder;
            Material styleMaterial = style.sharedMaterial;
            Color styleColor = style.color;
            SpriteMaskInteraction styleMask = style.maskInteraction;

            int writtenCount = 0;
            bool anyMeshView = false;
            for (int i = 0; i < layerCount; i++)
            {
                var frame = snapshot.Layers[i];
                bool sprite = frame.Sprite;
                if (!sprite && !frame.Mesh) continue;

                int slot = writtenCount++;
                while (views.Count <= slot) views.Add(null);
                var view = views[slot];
                if (view == null || !view.Renderer || (view.SpriteRenderer != null) != sprite)
                {
                    DestroyView(view);
                    var layer = new GameObject("RenderPoseLayer");
                    layer.transform.SetParent(parent, false);
                    view = new LayerView();
                    if (sprite)
                    {
                        var sr = layer.AddComponent<SpriteRenderer>();
                        view.Renderer = sr;
                        view.SpriteRenderer = sr;
                    }
                    else
                    {
                        view.Filter = layer.AddComponent<MeshFilter>();
                        view.Renderer = layer.AddComponent<MeshRenderer>();
                    }
                    view.Renderer.shadowCastingMode = ShadowCastingMode.Off;
                    view.Renderer.receiveShadows = false;
                    views[slot] = view;
                }

                var target = view.Renderer;
                if (target.gameObject.layer != styleLayer) target.gameObject.layer = styleLayer;
                var tr = target.transform;
                var targetPos = frame.Position + offset;
                if (tr.localPosition != targetPos) tr.localPosition = targetPos;
                var curRot = tr.localRotation;
                var dstRot = frame.Rotation;
                if (curRot.x != dstRot.x || curRot.y != dstRot.y || curRot.z != dstRot.z || curRot.w != dstRot.w)
                    tr.localRotation = dstRot;
                if (tr.localScale != frame.Scale) tr.localScale = frame.Scale;
                if (target.sortingLayerID != styleSortingLayer) target.sortingLayerID = styleSortingLayer;
                int desiredOrder = styleSortingOrder + frame.SortingOffset;
                if (target.sortingOrder != desiredOrder) target.sortingOrder = desiredOrder;

                if (view.SpriteRenderer != null)
                {
                    var spriteTarget = view.SpriteRenderer;
                    if (!ReferenceEquals(spriteTarget.sharedMaterial, styleMaterial))
                        spriteTarget.sharedMaterial = styleMaterial;
                    if (spriteTarget.color != styleColor)
                        spriteTarget.color = styleColor;
                    if (spriteTarget.maskInteraction != styleMask)
                        spriteTarget.maskInteraction = styleMask;
                    if (!ReferenceEquals(spriteTarget.sprite, frame.Sprite))
                    {
                        spriteTarget.sprite = frame.Sprite;
                        view.LastMappedSprite = null;
                    }
                    if (spriteTarget.flipX != frame.FlipX)
                        spriteTarget.flipX = frame.FlipX;
                    if (spriteTarget.flipY != frame.FlipY)
                        spriteTarget.flipY = frame.FlipY;
                    if (spriteTarget.drawMode != frame.DrawMode)
                        spriteTarget.drawMode = frame.DrawMode;
                    if (frame.DrawMode != SpriteDrawMode.Simple && spriteTarget.size != frame.Size)
                        spriteTarget.size = frame.Size;
                }
                else
                {
                    anyMeshView = true;
                    ApplyMesh(view, frame);
                }

                if (!target.enabled) target.enabled = true;
                view.Active = true;
            }

            for (int i = writtenCount; i < views.Count; i++)
                DeactivateView(views[i]);

            activeViewCount = writtenCount;
            hasMeshViews = anyMeshView;
        }

        private void ApplyMesh(LayerView view, RenderPoseLayer frame)
        {
            view.Filter.sharedMesh = frame.Mesh;
            int count = frame.Textures.Count;
            if (view.Materials == null || view.Materials.Length != count) view.Materials = new Material[count];
            var material = style.sharedMaterial;
            for (int i = 0; i < count; i++) view.Materials[i] = material;
            view.Renderer.sharedMaterials = view.Materials;
            for (int i = 0; i < count; i++)
            {
                properties.Clear();
                var texture = frame.Textures[i] ? frame.Textures[i] : Texture2D.whiteTexture;
                properties.SetTexture(MainTex, texture);
                properties.SetTexture(BaseMap, texture);
                properties.SetVector(Flip, Vector4.one);
                properties.SetColor(RendererColor, Color.white);
                if (material && material.HasProperty(BaseColor))
                    properties.SetColor(BaseColor, material.GetColor(BaseColor) * style.color);
                else if (material && material.HasProperty(ColorProperty))
                    properties.SetColor(ColorProperty, material.GetColor(ColorProperty) * style.color);
                else properties.SetColor(RendererColor, style.color);
                view.Renderer.SetPropertyBlock(properties, i);
            }
        }

        private static void DeactivateView(LayerView view)
        {
            if (view == null || !view.Renderer) return;
            if (view.Active || view.Renderer.enabled)
                view.Renderer.enabled = false;
            if (view.Filter && view.Filter.sharedMesh)
                view.Filter.sharedMesh = null;
            if (view.SpriteRenderer && view.SpriteRenderer.sprite)
                view.SpriteRenderer.sprite = null;
            view.LastMappedSprite = null;
            view.Active = false;
        }

        /// <summary>Unbinds borrowed geometry before a history entry is recycled and restores the template.</summary>
        public void Hide()
        {
            for (int i = 0; i < views.Count; i++)
                DeactivateView(views[i]);
            activeViewCount = 0;
            if (style && style.enabled != originalStyleEnabled) style.enabled = originalStyleEnabled;
        }

        public void Dispose()
        {
            if (disposed) return;
            Hide();
            for (int i = 0; i < views.Count; i++) DestroyView(views[i]);
            views.Clear();
            hasMeshViews = false;
            disposed = true;
        }

        private static void DestroyView(LayerView view)
        {
            if (view == null || !view.Renderer) return;
            view.Renderer.enabled = false;
            if (view.Filter) view.Filter.sharedMesh = null;
            if (Application.isPlaying) UnityEngine.Object.Destroy(view.Renderer.gameObject);
            else UnityEngine.Object.DestroyImmediate(view.Renderer.gameObject);
        }
    }
}
