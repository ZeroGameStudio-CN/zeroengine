using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>Indexed display identity with a reuse generation. A stale handle never addresses a newer display.</summary>
    public readonly struct FloatingTextHandle : IEquatable<FloatingTextHandle>
    {
        public readonly int Index;
        public readonly uint Generation;
        public FloatingTextHandle(int index, uint generation) { Index = index; Generation = generation; }
        public bool IsValid => Generation != 0 && Index >= 0;
        public bool Equals(FloatingTextHandle other) => Index == other.Index && Generation == other.Generation;
        public override bool Equals(object obj) => obj is FloatingTextHandle other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Index, Generation);
        public override string ToString() => $"#{Index}:{Generation}";
    }

    public enum FloatingTextSampleState : byte { Pending, Ready, Expired }
    public enum FloatingTextApplyResult : byte { Applied, Pending, Expired }
    public enum FloatingTextLayoutMode : byte { Fountain, VerticalStack, Scatter }

    /// <summary>Axis-aligned rectangle in screen pixels (y up).</summary>
    public struct FloatingTextRect
    {
        public float XMin, YMin, XMax, YMax;
        public FloatingTextRect(float xMin, float yMin, float xMax, float yMax)
        { XMin = xMin; YMin = yMin; XMax = xMax; YMax = yMax; }
        public float Width => XMax - XMin;
        public float Height => YMax - YMin;
        public float CenterX => (XMin + XMax) * .5f;
        public float CenterY => (YMin + YMax) * .5f;
        public bool IsEmpty => !(XMax > XMin) || !(YMax > YMin);
        public FloatingTextRect Offset(float x, float y) => new(XMin + x, YMin + y, XMax + x, YMax + y);
        public bool Overlaps(in FloatingTextRect other, float padding = 0f) =>
            XMin < other.XMax + padding && other.XMin < XMax + padding &&
            YMin < other.YMax + padding && other.YMin < YMax + padding;
        public static FloatingTextRect Union(in FloatingTextRect a, in FloatingTextRect b) =>
            a.IsEmpty ? b : b.IsEmpty ? a :
            new(Math.Min(a.XMin, b.XMin), Math.Min(a.YMin, b.YMin), Math.Max(a.XMax, b.XMax), Math.Max(a.YMax, b.YMax));
    }

    /// <summary>Deterministic per-group birth identity assigned once at creation so trajectories never flip sides.</summary>
    public readonly struct FloatingTextSpawnHint
    {
        /// <summary>Monotonic per-group sequence number (ordinary and priority lanes advance independently).</summary>
        public readonly int GroupOrdinal;
        /// <summary>Fixed horizontal spray side (-1 left, +1 right), derived from hit direction or per-group alternation.</summary>
        public readonly int SideSign;
        /// <summary>Display priority (higher draws in front and claims focal placement first).</summary>
        public readonly int Priority;
        /// <summary>True when this display is the hero/primary focus of its group (full scale, icon, full digits).</summary>
        public readonly bool IsFocus;
        /// <summary>Locked continuous crowd density in [0, 1] captured at spawn so displays never breathe mid-flight.</summary>
        public readonly float Crowd01;
        /// <summary>Visible non-leaving damage display count captured at spawn (used for compact background formatting).</summary>
        public readonly int VisibleDamageCount;
        /// <summary>Original knockback/hit horizontal direction (-1 left, 0 none, +1 right).</summary>
        public readonly int HitDirection;
        /// <summary>Deterministic per-group seed for low-discrepancy 2D origin scatter.</summary>
        public readonly ulong GroupSeed;

        public FloatingTextSpawnHint(int groupOrdinal, int sideSign, int priority = 0,
            bool isFocus = true, float crowd01 = 0f, int visibleDamageCount = 0,
            int hitDirection = 0, ulong groupSeed = 0UL)
        {
            GroupOrdinal = groupOrdinal;
            SideSign = sideSign < 0 ? -1 : 1;
            Priority = priority;
            IsFocus = isFocus;
            Crowd01 = crowd01 < 0f ? 0f : crowd01 > 1f ? 1f : crowd01;
            VisibleDamageCount = visibleDamageCount > 0 ? visibleDamageCount : 0;
            HitDirection = hitDirection < 0 ? -1 : hitDirection > 0 ? 1 : 0;
            GroupSeed = groupSeed;
        }
    }

    /// <summary>
    /// The renderer's current, unconstrained presentation of one display. Bounds are absolute screen pixels of
    /// the natural (unplaced) glyph rectangle, including affixes, rotation, outline and the style's animation reserve.
    /// </summary>
    public struct FloatingTextSample
    {
        public FloatingTextRect Bounds;
        /// <summary>Optional minimum screen Y for the display's bottom edge (for example target head protection).</summary>
        public float FloorY;
        public bool HasFloor;
        /// <summary>Content revision; layout may treat a size change as a refresh, never as a reorder.</summary>
        public uint ContentVersion;
        /// <summary>True while the display is leaving (normal fade-out or early retirement).</summary>
        public bool Leaving;
    }

    /// <summary>Final screen-pixel offset added to the natural position, applied immediately by the renderer.</summary>
    public struct FloatingTextPlacement
    {
        public float OffsetX, OffsetY;
        public bool Visible;
        public uint LayoutVersion;
    }

    /// <summary>
    /// Rendering backend contract. The pipeline owns merge, density, layout and lifetime decisions; a sink owns
    /// formatting, glyph geometry, animation, clocks and drawing. All calls are synchronous and allocation-free
    /// after warm-up. Release is idempotent; stale handles must be ignored.
    /// </summary>
    public interface IFloatingTextSink<TSpec>
    {
        bool TryCreate(in TSpec spec, double value, in FloatingTextSpawnHint hint, out FloatingTextHandle handle);
        /// <summary>Applies a merged total. <paramref name="pulse"/> requests the style's accumulation pulse.</summary>
        FloatingTextApplyResult TryUpdateNumber(FloatingTextHandle handle, double total, bool pulse);
        FloatingTextSampleState TrySample(FloatingTextHandle handle, out FloatingTextSample sample);
        void ApplyPlacement(FloatingTextHandle handle, in FloatingTextPlacement placement);
        /// <summary>Starts the style's early-exit animation; the display reports Expired when it finishes.</summary>
        void Retire(FloatingTextHandle handle);
        void Release(FloatingTextHandle handle);
    }

    /// <summary>Layout identity of a request: stacking group, priority, protection and optional spray direction.</summary>
    public readonly struct FloatingTextLayoutKey
    {
        /// <summary>Nonzero stacking group (usually one target). Zero places the display alone.</summary>
        public readonly ulong Group;
        /// <summary>Higher values claim central placement first; protected displays are never retired early.</summary>
        public readonly int Priority;
        public readonly bool Protected;
        /// <summary>Optional attack/knockback horizontal direction (-1 left, 0 auto alternate, +1 right).</summary>
        public readonly int Direction;
        public FloatingTextLayoutKey(ulong group, int priority = 0, bool isProtected = false, int direction = 0)
        {
            Group = group;
            Priority = priority;
            Protected = isProtected;
            Direction = direction < 0 ? -1 : direction > 0 ? 1 : 0;
        }
    }

    /// <summary>Viewport-space constraints for one layout pass (pixels, y up).</summary>
    public readonly struct FloatingTextScreen
    {
        public readonly FloatingTextRect Safe;
        public readonly float PixelScale;
        public FloatingTextScreen(FloatingTextRect safe, float pixelScale = 1f)
        { Safe = safe; PixelScale = pixelScale > 0f && float.IsFinite(pixelScale) ? pixelScale : 1f; }
        public static FloatingTextScreen FromViewport(float width, float height, float margin, float referenceHeight = 1080f)
        {
            float scale = referenceHeight > 0f && height > 0f ? height / referenceHeight : 1f;
            float m = Math.Max(0f, margin * scale);
            return new FloatingTextScreen(new FloatingTextRect(m, m, Math.Max(m, width - m), Math.Max(m, height - m)), scale);
        }
    }
}
