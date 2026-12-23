// ReStage: top-down minimap texture (rooms, openings, active furniture, user position, alignment corners A/B).
using System.Collections.Generic;
using ReStage.Core;
using UnityEngine;

namespace ReStage
{
    public class PlanMinimap
    {
        readonly int m_Size;
        readonly Texture2D m_Tex;
        readonly Color32[] m_Px;
        Vec2 m_Min; double m_Scale;

        public Texture2D Texture => m_Tex;

        public PlanMinimap(int size = 320)
        {
            m_Size = size;
            m_Tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            m_Px = new Color32[size * size];
        }

        public void Render(Apartment apt, Catalog cat, string style, Vec2? user, double userAngle, Vec2? cornerA, Vec2? cornerB, string highlightRoom = null)
        {
            var clear = new Color32(0, 0, 0, 0);
            for (int i = 0; i < m_Px.Length; i++) m_Px[i] = clear;
            if (apt == null || apt.rooms.Count == 0) { Apply(); return; }

            var all = new List<Vec2>();
            foreach (var r in apt.rooms) all.AddRange(r.floorPolygon);
            Geo.Bounds(all, out var mn, out var mx);
            double span = System.Math.Max(mx.x - mn.x, mx.y - mn.y) + 0.8;
            m_Scale = (m_Size - 8) / span;
            m_Min = new Vec2((mn.x + mx.x) * 0.5 - span * 0.5, (mn.y + mx.y) * 0.5 - span * 0.5);

            foreach (var r in apt.rooms)
            {
                var fill = r.id == highlightRoom ? new Color32(70, 110, 95, 200) : new Color32(55, 60, 66, 190);
                FillPolygon(r.floorPolygon, fill);
                if (style != null && r.designs.TryGetValue(style, out var d))
                    foreach (var f in d.furniture)
                    {
                        var spec = cat?.Get(f.asset);
                        if (spec == null) continue;
                        var rect = new OrientedRect(new Vec2(f.x, f.y), Geo.Rad(f.rotDeg), spec.width * 0.5, spec.depth * 0.5);
                        var c = ColorUtil.Hex(spec.color, Color.gray);
                        FillPolygon(rect.Corners(), new Color32((byte)(c.r * 255), (byte)(c.g * 255), (byte)(c.b * 255), spec.IsFloorLayer ? (byte)110 : (byte)235));
                    }
                for (int i = 0; i < r.WallCount; i++) Line(r.WallStart(i), r.WallEnd(i), new Color32(235, 235, 235, 255), 2);
                foreach (var o in r.openings)
                {
                    var a = WallGeometry.PointOnWall(r, o.wallIndex, o.offset);
                    var b = WallGeometry.PointOnWall(r, o.wallIndex, o.offset + o.width);
                    Line(a, b, o.kind == OpeningKind.Window ? new Color32(80, 160, 255, 255) : new Color32(60, 60, 60, 255), 3);
                }
            }
            if (cornerA.HasValue) Dot(cornerA.Value, 7, new Color32(40, 230, 255, 255));
            if (cornerB.HasValue) Dot(cornerB.Value, 7, new Color32(255, 200, 40, 255));
            if (user.HasValue)
            {
                Dot(user.Value, 6, new Color32(255, 80, 80, 255));
                var dir = new Vec2(-System.Math.Sin(userAngle), System.Math.Cos(userAngle));
                Line(user.Value, user.Value + dir * 0.6, new Color32(255, 80, 80, 255), 2);
            }
            Apply();
        }

        void Apply() { m_Tex.SetPixels32(m_Px); m_Tex.Apply(false); }

        Vector2 ToPx(Vec2 p) => new Vector2((float)((p.x - m_Min.x) * m_Scale) + 4, (float)((p.y - m_Min.y) * m_Scale) + 4);

        void Put(int x, int y, Color32 c)
        {
            if (x < 0 || y < 0 || x >= m_Size || y >= m_Size) return;
            int k = y * m_Size + x;
            if (c.a >= 250) { m_Px[k] = c; return; }
            var d = m_Px[k];
            float a = c.a / 255f;
            m_Px[k] = new Color32((byte)(c.r * a + d.r * (1 - a)), (byte)(c.g * a + d.g * (1 - a)), (byte)(c.b * a + d.b * (1 - a)), (byte)Mathf.Max(d.a, c.a));
        }

        void Line(Vec2 a, Vec2 b, Color32 c, int thick)
        {
            Vector2 pa = ToPx(a), pb = ToPx(b);
            int steps = Mathf.CeilToInt((pb - pa).magnitude) + 1;
            for (int s = 0; s <= steps; s++)
            {
                var p = Vector2.Lerp(pa, pb, s / (float)steps);
                for (int dx = -thick / 2; dx <= thick / 2; dx++)
                    for (int dy = -thick / 2; dy <= thick / 2; dy++) Put(Mathf.RoundToInt(p.x) + dx, Mathf.RoundToInt(p.y) + dy, c);
            }
        }

        void Dot(Vec2 p, int r, Color32 c)
        {
            var q = ToPx(p);
            for (int dx = -r; dx <= r; dx++)
                for (int dy = -r; dy <= r; dy++)
                    if (dx * dx + dy * dy <= r * r) Put(Mathf.RoundToInt(q.x) + dx, Mathf.RoundToInt(q.y) + dy, c);
        }

        void FillPolygon(IReadOnlyList<Vec2> poly, Color32 c)
        {
            var pts = new Vector2[poly.Count];
            float ymin = float.MaxValue, ymax = float.MinValue;
            for (int i = 0; i < poly.Count; i++) { pts[i] = ToPx(poly[i]); ymin = Mathf.Min(ymin, pts[i].y); ymax = Mathf.Max(ymax, pts[i].y); }
            var xs = new List<float>();
            for (int y = Mathf.Max(0, Mathf.FloorToInt(ymin)); y <= Mathf.Min(m_Size - 1, Mathf.CeilToInt(ymax)); y++)
            {
                xs.Clear();
                float yc = y + 0.5f;
                for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
                {
                    Vector2 a = pts[i], b = pts[j];
                    if ((a.y > yc) != (b.y > yc)) xs.Add(a.x + (yc - a.y) / (b.y - a.y) * (b.x - a.x));
                }
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                    for (int x = Mathf.Max(0, Mathf.CeilToInt(xs[k])); x <= Mathf.Min(m_Size - 1, Mathf.FloorToInt(xs[k + 1])); x++) Put(x, y, c);
            }
        }
    }
}
