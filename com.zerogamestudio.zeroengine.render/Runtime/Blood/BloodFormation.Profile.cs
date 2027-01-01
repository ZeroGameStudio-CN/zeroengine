using System;
using UnityEngine;

namespace ZeroEngine.Render
{
    public sealed partial class BloodFormation
    {
        [Serializable]
        public sealed class Profile
        {
            private static readonly char[] InvalidId = { ',', '\r', '\n' };
            public string id = "default";
            public float gatherSeconds = .5f;
            public bool reshapeSurface = true;
            public float shapeFrom = .1f, shapeTo = .87f;
            public Color bloodColour = new(.8f, .027f, .069f, 1f);
            public float bloodOpacity = .92f, colourReturnFrom = .65f, colourReturnTo = .982f, cellFeather = .27f;
            public float toneVariation, wetAccent;
            public float contactReveal, streamCohesion, directionalFlow, incomingEmphasis;
            public int maxSurfaceCells = 4096;
            public float filmRevealFrom = .38f, filmRevealTo = .60f;
            public float filmStartOpacity = .80f, filmEndOpacity = .42f;
            public float peelFrom = .545f, peelTo = .975f;

            public float FilmReveal(float phase) =>
                Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(filmRevealFrom, filmRevealTo, phase));

            public float FilmWeight(float phase) =>
                BloodWeight(phase) * Mathf.Lerp(filmStartOpacity, filmEndOpacity, FilmReveal(phase));

            public float BodyCoverage(float phase, float acceptedCoverage)
                => reshapeSurface ? Mathf.SmoothStep(0, 1, Mathf.InverseLerp(shapeFrom, shapeTo, phase)) : acceptedCoverage;
            public float BloodWeight(float phase)
                => bloodOpacity * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(colourReturnFrom, colourReturnTo, phase)));
            public void Validate()
            {
                bool Range(float value, float low, float high) => value >= low && value <= high;
                if (string.IsNullOrEmpty(id) || id.Length > 48 || id.IndexOfAny(InvalidId) >= 0 ||
                    !Range(gatherSeconds, .05f, 2) || !Range(shapeFrom, 0, .96f) || !(shapeTo > shapeFrom && shapeTo <= 1) ||
                    !Range(filmRevealFrom, 0, 1) || !Range(filmRevealTo, 0, 1) || filmRevealFrom >= filmRevealTo ||
                    !Range(filmStartOpacity, 0, 1) || !Range(filmEndOpacity, 0, 1) ||
                    !Range(peelFrom, 0, 1) || !Range(peelTo, 0, 1) || peelFrom >= peelTo ||
                    !Range(bloodOpacity, 0, 1) || !Range(toneVariation, 0, .3f) || !Range(wetAccent, 0, .1f) ||
                    !Range(contactReveal, 0, 1) || !Range(streamCohesion, 0, 1) ||
                    !Range(directionalFlow, 0, 1) || !Range(incomingEmphasis, 0, 1) ||
                    !Range(colourReturnFrom, 0, .99f) || !(colourReturnTo > colourReturnFrom && colourReturnTo <= 1) ||
                    !Range(cellFeather, .02f, .5f) || maxSurfaceCells < 64 || maxSurfaceCells > 8192 ||
                    !Range(bloodColour.r, 0, 1) || !Range(bloodColour.g, 0, 1) || !Range(bloodColour.b, 0, 1) || !Range(bloodColour.a, 0, 1))
                    throw new ArgumentException("Invalid formation profile: " + id);
            }
        }

        public readonly struct Outline
        {
            public readonly Vector2 Centre, Axis;
            public readonly float Near, Far, Aspect;

            private Outline(Vector2 centre, Vector2 axis, float near, float far, float aspect)
            {
                Centre = centre;
                Axis = axis;
                Near = near;
                Far = far;
                Aspect = aspect;
            }

            public float WorldLength(Vector3 scale) => (Far - Near) * Vector2.Scale(Axis, scale).magnitude;

            public static Outline Measure(BodyVisualSample[] samples)
            {
                if (samples == null || samples.Length == 0) return default;
                Vector2 mean = Vector2.zero;
                foreach (var sample in samples) mean += (Vector2)sample.point;
                mean /= samples.Length;
                float xx = 0, yy = 0, xy = 0;
                foreach (var sample in samples)
                {
                    var delta = (Vector2)sample.point - mean;
                    xx += delta.x * delta.x;
                    yy += delta.y * delta.y;
                    xy += delta.x * delta.y;
                }

                // The two principal directions of the opaque pixels account for diagonal sprites.
                float angle = .5f * Mathf.Atan2(2 * xy, xx - yy);
                var axis = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                float near = float.PositiveInfinity, far = float.NegativeInfinity;
                foreach (var sample in samples)
                {
                    float along = Vector2.Dot(sample.point, axis);
                    near = Mathf.Min(near, along);
                    far = Mathf.Max(far, along);
                }
                float halfGap = .5f * Mathf.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy);
                float average = .5f * (xx + yy);
                float aspect = Mathf.Sqrt((average + halfGap) / Mathf.Max(.000001f, average - halfGap));
                return new Outline(mean, axis, near, far, aspect);
            }
        }

        public sealed class Pose
        {
            public Sprite sprite;
            public Material material;
            public Color color;
            public Vector3 position, scale;
            public Quaternion rotation;
            public bool flipX, flipY;
            public int layer, order, objectLayer;
            public uint renderMask;
            public SpriteDrawMode mode;
            public Vector2 size;
            public SpriteMaskInteraction mask;
            public readonly MaterialPropertyBlock block = new();
            public void Read(SpriteRenderer value) => Read(value, includePropertyBlock: true);
            public void Read(SpriteRenderer value, bool includePropertyBlock)
            {
                var tr = value.transform;
                sprite = value.sprite; material = value.sharedMaterial; color = value.color;
                position = tr.position; rotation = tr.rotation; scale = tr.lossyScale;
                flipX = value.flipX; flipY = value.flipY; layer = value.sortingLayerID; order = value.sortingOrder;
                objectLayer = value.gameObject.layer; renderMask = value.renderingLayerMask;
                mode = value.drawMode; size = value.size; mask = value.maskInteraction;
                if (includePropertyBlock) { value.GetPropertyBlock(block); block.SetFloat(Fade, 1); }
            }
            public void CopyFrom(Pose source)
            {
                sprite = source.sprite; material = source.material; color = source.color;
                position = source.position; rotation = source.rotation; scale = source.scale;
                flipX = source.flipX; flipY = source.flipY; layer = source.layer; order = source.order;
                objectLayer = source.objectLayer; renderMask = source.renderMask;
                mode = source.mode; size = source.size; mask = source.mask;
            }
            internal void Apply(SpriteRenderer value)
            {
                value.sprite = sprite; value.sharedMaterial = material; value.color = color;
                value.transform.SetPositionAndRotation(position, rotation); value.transform.localScale = scale;
                value.flipX = flipX; value.flipY = flipY; value.sortingLayerID = layer; value.sortingOrder = order;
                value.gameObject.layer = objectLayer; value.renderingLayerMask = renderMask;
                value.drawMode = mode; value.size = size; value.maskInteraction = mask; value.SetPropertyBlock(block);
            }
        }
    }
}
