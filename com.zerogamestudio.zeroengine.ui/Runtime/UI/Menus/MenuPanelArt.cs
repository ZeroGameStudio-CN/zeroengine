using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.Menus
{
    // One mesh, fixed geometry budget. No masking texture, temporary material or per-frame allocations.
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class MenuPanelArt : MaskableGraphic
    {
        private Color _top, _bottom, _line;

        internal void Set(MenuStyle theme)
        {
            _bottom = theme.Parse(theme.shadow);
            _top = Color.Lerp(_bottom, theme.Parse(theme.ink), .8f);
            _top = Color.Lerp(_top, theme.Parse(theme.accent), .054f);
            _bottom.a = .985f;
            _top.a = .965f;
            _line = theme.Parse(theme.accent);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var r = rectTransform.rect;
            if (r.width <= 0 || r.height <= 0) return;
            Quad(mesh, r.xMin,r.yMin,r.xMax,r.yMax,_bottom,_top);
            float unit = Mathf.Clamp(Mathf.Min(r.width,r.height) / 700f,.55f,1.6f);
            var subtle = _line;
            subtle.a = .35f;
            for (var axis = 0; axis < 2; axis++)
            {
                var stroke = axis == 0 ? .9f * unit : .6f * unit;
                float inset = (axis == 0 ? 7 : 11) * unit;
                var x = r.xMin + inset;
                var y = r.yMin + inset;
                var right = r.xMax - inset;
                var top = r.yMax - inset;
                Quad(mesh, x,y,right,y+stroke,subtle,subtle);
                Quad(mesh, x,top-stroke,right,top,subtle,subtle);
                Quad(mesh, x,y,x+stroke,top,subtle,subtle);
                Quad(mesh, right-stroke,y,right,top,subtle,subtle);
            }
            // Offset brackets and a lozenge at each corner.
            for (int i = 0; i < 4; ++i)
            {
                float dx = (i & 1) == 0 ? unit : -unit;
                float dy = (i & 2) == 0 ? unit : -unit;
                float x = dx > 0 ? r.xMin : r.xMax;
                float y = dy > 0 ? r.yMin : r.yMax;
                Quad(mesh,x+4*dx,y+4*dy,x+36*dx,y+5.6f*dy,_line,_line);
                Quad(mesh,x+4*dx,y+4*dy,x+5.6f*dx,y+36*dy,_line,_line);
                Quad(mesh,x+14*dx,y+14*dy,x+27*dx,y+15*dy,subtle,subtle);
                Quad(mesh,x+14*dx,y+14*dy,x+15*dx,y+27*dy,subtle,subtle);
                int idx=mesh.currentVertCount;
                var center=new Vector3(x+10*dx,y+10*dy);
                mesh.AddVert(center+Vector3.left*(4*unit),_line,Vector2.zero);
                mesh.AddVert(center+Vector3.up*(4*unit),_line,Vector2.zero);
                mesh.AddVert(center+Vector3.right*(4*unit),_line,Vector2.zero);
                mesh.AddVert(center+Vector3.down*(4*unit),_line,Vector2.zero);
                mesh.AddTriangle(idx,idx+1,idx+2);
                mesh.AddTriangle(idx,idx+2,idx+3);
            }
        }

        private static void Quad(VertexHelper mesh,float x,float y,float right,float top,Color a,Color b)
        {
            if (x>right) (x,right)=(right,x);
            if (y>top) (y,top)=(top,y);
            int i=mesh.currentVertCount;
            mesh.AddVert(new Vector3(x,y),a,Vector2.zero);
            mesh.AddVert(new Vector3(x,top),b,Vector2.zero);
            mesh.AddVert(new Vector3(right,top),b,Vector2.zero);
            mesh.AddVert(new Vector3(right,y),a,Vector2.zero);
            mesh.AddTriangle(i,i+1,i+2);
            mesh.AddTriangle(i,i+2,i+3);
        }
    }
}
