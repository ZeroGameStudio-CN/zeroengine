using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Unity.Profiling;

namespace ZeroEngine.Render
{
    public readonly struct ActiveBloodSurfaceStain
    {
        public readonly Texture2D LookupTexture;
        public readonly Color BloodColor;
        public readonly float Opacity;
        public readonly float Load;

        public bool IsActive => LookupTexture && Opacity > 0.001f && Load > 0.001f;

        public ActiveBloodSurfaceStain(Texture2D lookupTexture, Color bloodColor, float opacity, float load)
        {
            LookupTexture = lookupTexture;
            BloodColor = bloodColor;
            Opacity = opacity;
            Load = load;
        }
    }

    public sealed class BloodSurface : System.IDisposable
    {
        private readonly struct ActiveSurfaceEntry
        {
            public readonly BloodSurface Owner;
            public readonly Renderer Source;
            public readonly ActiveBloodSurfaceStain Stain;

            public ActiveSurfaceEntry(BloodSurface owner, Renderer source, ActiveBloodSurfaceStain stain)
            {
                Owner = owner;
                Source = source;
                Stain = stain;
            }
        }

        private static readonly Dictionary<ulong, ActiveSurfaceEntry> ActiveByRendererId = new(32);
        private static Func<Renderer, bool> overlaySuppressionPredicate;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry()
        {
            ActiveByRendererId.Clear();
            overlaySuppressionPredicate = null;
        }

        public static void SetOverlaySuppressionPredicate(Func<Renderer, bool> predicate) =>
            overlaySuppressionPredicate = predicate;

        public static bool TryGetActiveStain(Renderer source, out ActiveBloodSurfaceStain stain)
        {
            stain = default;
            if (!source) return false;
            ulong id = EntityId.ToULong(source.GetEntityId());
            if (!ActiveByRendererId.TryGetValue(id, out var entry))
                return false;
            if (!entry.Source || entry.Source != source || entry.Owner == null ||
                entry.Owner.Intensity <= 0f || !entry.Owner.LookupTexture)
            {
                ActiveByRendererId.Remove(id);
                return false;
            }
            var live = new ActiveBloodSurfaceStain(
                entry.Owner.LookupTexture,
                entry.Stain.BloodColor,
                entry.Owner.DisplayFade,
                entry.Owner.Intensity);
            if (!live.IsActive)
            {
                ActiveByRendererId.Remove(id);
                return false;
            }
            stain = live;
            return true;
        }

        public static bool AccelerateActiveFadeForRenderer(Renderer source, float maxRemainingFadeSeconds)
        {
            if (!source) return false;
            ulong id = EntityId.ToULong(source.GetEntityId());
            if (!ActiveByRendererId.TryGetValue(id, out var entry) || entry.Owner == null || entry.Source != source)
                return false;
            entry.Owner.AccelerateFade(maxRemainingFadeSeconds);
            return true;
        }

        private sealed class Layer
        {
            public Renderer Source,Overlay;
            public MeshFilter Filter;
            public Mesh Baked;
            public readonly List<Material> SourceMaterials=new();
            public readonly List<Material> OverlayMaterials=new();
        }
        private readonly BloodVisualResources resources;
        private static readonly int SourceFadeId = Shader.PropertyToID("_Fade");
        private static readonly int StainSourceFadeId = Shader.PropertyToID("_StainSourceFade");
        private static readonly int StainArtParamsId = Shader.PropertyToID("_StainArtParams");
        private static readonly int StainSpriteBoundsId = Shader.PropertyToID("_StainSpriteBounds");
        private readonly MaterialPropertyBlock sourceProperties = new();
        private readonly MaterialPropertyBlock slotProperties = new();
        private Shader dissolveSource, alternateDissolveSource;
        private readonly List<Layer> layers=new();
        private readonly List<ulong> registeredRendererIds=new(8);
        private MaterialPropertyBlock block;
        private Material material;
        private static readonly ProfilerMarker UpdateMarker=new("ZeroEngine.BloodSurface.Update");
        private readonly BloodStainMask mask;
        private Texture2D bloodMask;
        public float Intensity=>mask.Intensity;
        public float Coverage=>Intensity*.72f;
        public float DisplayFade=>mask.DisplayFade;
        public Texture2D LookupTexture=>bloodMask;
        public int Tier=>mask.Tier;
        public int Deposits=>mask.Deposits;
        public float HoldSeconds=>mask.HoldSeconds;
        public float FadeSeconds=>mask.FadeSeconds;
        public bool HasPending=>mask.HasPending;
        public int MaskUploads { get; private set; }
        public int LastUpdatedColours=>mask.LastUpdatedColours;
        public int OverlayCount=>layers.Count;
        public BloodSurface(BloodVisualResources resources,uint seed)
        {this.resources=resources??throw new System.ArgumentNullException(nameof(resources));mask=new BloodStainMask(seed);block=new MaterialPropertyBlock();}
        public void ConfigureRetention(float holdSeconds,float fadeSeconds)=>mask.ConfigureRetention(holdSeconds,fadeSeconds);
        public void AccelerateFade(float maxRemainingFadeSeconds)=>mask.AccelerateFade(maxRemainingFadeSeconds);
        public void Bind()
        {
            material = resources.SurfaceMaterial;
            bloodMask ??= resources.TakeLookup();
            dissolveSource = SourceShader("BloodDissolveSource");
            alternateDissolveSource = SourceShader("BloodDissolveSourceAlt");
        }
        private Shader SourceShader(string tag)
        {
            string name = material.GetTag(tag, false, string.Empty);
            return string.IsNullOrEmpty(name) ? null : Shader.Find(name);
        }
        private float SourceFade(Renderer renderer, Material source, int slot)
        {
            if (!source || (source.shader != dissolveSource && source.shader != alternateDissolveSource) ||
                !source.HasProperty(SourceFadeId)) return 1f;
            if (renderer.HasPropertyBlock())
            {
                // An indexed block overrides the whole renderer block for that material slot.
                renderer.GetPropertyBlock(slotProperties, slot);
                if (!slotProperties.isEmpty)
                    return slotProperties.HasFloat(SourceFadeId) ? slotProperties.GetFloat(SourceFadeId) : source.GetFloat(SourceFadeId);
                renderer.GetPropertyBlock(sourceProperties);
                if (sourceProperties.HasFloat(SourceFadeId)) return sourceProperties.GetFloat(SourceFadeId);
            }
            return source.GetFloat(SourceFadeId);
        }
        public void Add(float amount)
        {
            mask.Deposit(amount);
        }
        public void Advance(float delta)
        {
            mask.Advance(delta);
        }
        public uint Generation {get;private set;}
        public bool UploadQueued {get;set;}
        public bool CanUpload=>bloodMask && Intensity>0;
        public void FlushPending()
        {
            if(bloodMask && mask.Flush()){bloodMask.SetPixels32(mask.Pixels);bloodMask.Apply(false,false);MaskUploads++;}
        }
        private void UnregisterActiveRenderers()
        {
            for(int i=0;i<registeredRendererIds.Count;i++)
            {
                ulong id=registeredRendererIds[i];
                if(ActiveByRendererId.TryGetValue(id,out var entry) && ReferenceEquals(entry.Owner,this))
                    ActiveByRendererId.Remove(id);
            }
            registeredRendererIds.Clear();
        }
        public void ResetForPool()
        {
            UnregisterActiveRenderers();
            Generation++;UploadQueued=false;mask.ResetForPool();MaskUploads=0;
            foreach(var layer in layers)if(layer.Overlay)layer.Overlay.enabled=false;
            if(bloodMask)resources.ReturnLookup(bloodMask);bloodMask=null;material=null;
        }
        public void Render(IReadOnlyList<Renderer> sources,Color bloodColor,BloodArtDirection artDirection=BloodArtDirection.Baseline,float hitDirBias=0f)
        {
            using var sample=UpdateMarker.Auto();
            UnregisterActiveRenderers();
            for(int i=layers.Count-1;i>=0;i--)
                if(!layers[i].Source)
                {
                    if(layers[i].Overlay)BloodVisualResources.DestroyOwned(layers[i].Overlay.gameObject);
                    if(layers[i].Baked)BloodVisualResources.DestroyOwned(layers[i].Baked);
                    layers.RemoveAt(i);
                }
            foreach(var layer in layers)if(layer.Overlay)layer.Overlay.enabled=false;
            if(Intensity<=0 || sources==null || MaskUploads==0 || !bloodMask)return;
            var activeStain=new ActiveBloodSurfaceStain(bloodMask,bloodColor,mask.DisplayFade,mask.Intensity);
            bool isUpgraded=artDirection!=BloodArtDirection.Baseline;
            Vector4 artParams=Vector4.zero;
            if(isUpgraded)
            {
                var profile=BloodArtProfile.For(artDirection);
                artParams=new Vector4(profile.HeadProtect,profile.LowerWeight,hitDirBias,profile.StyleId);
            }
            for(int layerIndex=0;layerIndex<sources.Count;layerIndex++)
            {
                var renderer=sources[layerIndex];
                if(!renderer || !renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy)continue;
                Layer layer=null;bool isOverlay=false;
                foreach(var existing in layers){if(existing.Overlay==renderer)isOverlay=true;if(existing.Source==renderer)layer=existing;}
                if(isOverlay)continue;
                ulong sourceId=EntityId.ToULong(renderer.GetEntityId());
                if(activeStain.IsActive)
                {
                    ActiveByRendererId[sourceId]=new ActiveSurfaceEntry(this,renderer,activeStain);
                    registeredRendererIds.Add(sourceId);
                }
                if(overlaySuppressionPredicate!=null && overlaySuppressionPredicate(renderer))
                {
                    if(layer!=null && layer.Overlay)layer.Overlay.enabled=false;
                    continue;
                }
                if(layer==null)
                {
                    if(layers.Count>=16)continue;
                    var go=new GameObject("Player pixel blood stains"){hideFlags=HideFlags.DontSave,layer=renderer.gameObject.layer};
                    go.transform.SetParent(renderer.transform.parent,false);
                    layer=new Layer{Source=renderer};
                    if(renderer is SpriteRenderer)layer.Overlay=go.AddComponent<SpriteRenderer>();
                    else{layer.Filter=go.AddComponent<MeshFilter>();layer.Overlay=go.AddComponent<MeshRenderer>();}
                    layer.Overlay.shadowCastingMode=ShadowCastingMode.Off;layer.Overlay.receiveShadows=false;
                    layers.Add(layer);
                }
                var pose=layer.Overlay.transform;
                // Copy the exact local transform under the same parent, including signed scale.
                // Reconstructing world scale from lossyScale drifts under rotated/mirrored parents.
                if(pose.parent!=renderer.transform.parent)pose.SetParent(renderer.transform.parent,false);
                pose.SetLocalPositionAndRotation(renderer.transform.localPosition,renderer.transform.localRotation);
                pose.localScale=renderer.transform.localScale;
                Texture texture=null;
                if(renderer is SpriteRenderer sprite)
                {
                    var overlay=(SpriteRenderer)layer.Overlay;overlay.sprite=sprite.sprite;
                    if(!sprite.sprite)continue;
                    overlay.flipX=sprite.flipX;overlay.flipY=sprite.flipY;overlay.color=sprite.color;
                    overlay.drawMode=sprite.drawMode;overlay.size=sprite.size;
                    texture=sprite.sprite.texture;
                    overlay.maskInteraction=sprite.maskInteraction;overlay.spriteSortPoint=sprite.spriteSortPoint;
                }
                else
                {
                    Mesh mesh=null;
                    if(renderer is SkinnedMeshRenderer skinned)
                    {layer.Baked??=new Mesh();skinned.BakeMesh(layer.Baked);mesh=layer.Baked;}
                    else if(renderer.TryGetComponent<MeshFilter>(out var filter))mesh=filter.sharedMesh;
                    if(!mesh)continue;
                    layer.Filter.sharedMesh=mesh;
                }
                renderer.GetSharedMaterials(layer.SourceMaterials);
                var materials=layer.SourceMaterials;
                int slots=Mathf.Max(1,materials.Count);
                if(layer.OverlayMaterials.Count!=slots || layer.OverlayMaterials[0]!=material)
                {
                    layer.OverlayMaterials.Clear();
                    for(int i=0;i<slots;i++)layer.OverlayMaterials.Add(material);
                    layer.Overlay.SetSharedMaterials(layer.OverlayMaterials);
                }
                layer.Overlay.sortingLayerID=renderer.sortingLayerID;layer.Overlay.sortingOrder=renderer.sortingOrder+1;
                Vector4 boundsVec=isUpgraded?ReadLocalBounds(renderer):default;
                for(int i=0;i<slots;i++)
                {
                    block.Clear();
                    var original=i<materials.Count?materials[i]:null;
                    var tex=texture?texture:original?(original.HasProperty("_MainTex")?original.GetTexture("_MainTex"):original.HasProperty("_BaseMap")?original.GetTexture("_BaseMap"):null):null;
                    if(!tex)continue;
                    block.SetTexture("_MainTex",tex);
                    block.SetVector("_BloodSourceTexel",new Vector4(1f/tex.width,1f/tex.height,tex.width,tex.height));
                    block.SetTexture("_BloodMask",bloodMask);
                    block.SetFloat("_StainOpacity",mask.DisplayFade);
                    block.SetFloat("_StainLoad",mask.Intensity);
                    block.SetFloat(StainSourceFadeId, SourceFade(renderer, original, i));
                    block.SetVector("_StainFlip",renderer is SpriteRenderer sr?new Vector4(sr.flipX?-1:1,sr.flipY?-1:1,0,0):Vector4.one);
                    block.SetColor("_BloodColor",bloodColor);
                    if(isUpgraded)
                    {
                        block.SetVector(StainArtParamsId,artParams);
                        block.SetVector(StainSpriteBoundsId,boundsVec);
                    }
                    layer.Overlay.SetPropertyBlock(block,i);
                }
                layer.Overlay.enabled=true;
            }
        }
        private static Vector4 ReadLocalBounds(Renderer renderer)
        {
            if(renderer is SpriteRenderer sr && sr.sprite)
            {
                var b=sr.sprite.bounds;
                float bx0=b.min.x,bx1=b.max.x,by0=b.min.y,by1=b.max.y;
                if(sr.drawMode!=SpriteDrawMode.Simple && b.size.x>0.0001f && b.size.y>0.0001f)
                {
                    float px=-b.min.x/b.size.x,py=-b.min.y/b.size.y;
                    bx0=-px*sr.size.x;bx1=(1f-px)*sr.size.x;
                    by0=-py*sr.size.y;by1=(1f-py)*sr.size.y;
                }
                float minX=sr.flipX?-bx1:bx0,maxX=sr.flipX?-bx0:bx1;
                float minY=sr.flipY?-by1:by0,maxY=sr.flipY?-by0:by1;
                return new Vector4(minY,maxY,minX,maxX);
            }
            if(renderer is SkinnedMeshRenderer smr && smr.sharedMesh)
            {
                var b=smr.sharedMesh.bounds;
                return new Vector4(b.min.y,b.max.y,b.min.x,b.max.x);
            }
            if(renderer && renderer.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh)
            {
                var b=mf.sharedMesh.bounds;
                return new Vector4(b.min.y,b.max.y,b.min.x,b.max.x);
            }
            return new Vector4(-0.5f,0.5f,-0.5f,0.5f);
        }
        public void Dispose()
        {
            foreach(var layer in layers){if(layer.Overlay)BloodVisualResources.DestroyOwned(layer.Overlay.gameObject);if(layer.Baked)BloodVisualResources.DestroyOwned(layer.Baked);}
            layers.Clear();ResetForPool();
        }
    }
}
