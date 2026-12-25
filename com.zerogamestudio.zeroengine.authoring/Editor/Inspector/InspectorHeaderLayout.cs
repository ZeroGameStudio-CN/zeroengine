using UnityEngine;

namespace ZeroEngine.Inspector
{
    // One geometry decision for both painting and hit testing. Widths are editor points.
    internal readonly struct InspectorHeaderLayout
    {
        internal readonly Rect Artwork, Identity, Editor, First, Second;

        internal static bool ShouldStack(float width, bool hasArt, int count) =>
            count > 0 && width < (hasArt ? 240 : 170) + count * 84;

        internal static float Height(bool stacked, int count) => stacked && count > 0 ? 101 : 82;

        internal InspectorHeaderLayout(Rect bounds, bool hasArt, int count, bool stacked)
        {
            float size = stacked ? 54 : 66;
            Artwork = hasArt ? new Rect(bounds.x+9, bounds.y+8, size, size) : default;
            float left = hasArt ? Artwork.xMax+11 : bounds.x+13;
            float right = bounds.xMax-6;
            float each = stacked ? Mathf.Max(1, (bounds.width-14)/Mathf.Max(1,count)) :
                Mathf.Clamp(bounds.width*.21f, 84, 108);
            float start = stacked ? bounds.x+7 : right-each*count;
            float end = stacked ? right : start;
            Identity = new Rect(left, bounds.y+1, Mathf.Max(1, end-left-3), stacked ? 58 : 79);
            Editor = new Rect(left, bounds.y+(stacked ? 46 : 51), Mathf.Min(88, Identity.width), 18);
            float y = stacked ? bounds.y+65 : bounds.y+13;
            First = count > 0 ? new Rect(start, y, each, stacked ? 31 : 56) : default;
            Second = count == 2 ? new Rect(start + each, y, each, First.height) : default;
        }
    }
}
