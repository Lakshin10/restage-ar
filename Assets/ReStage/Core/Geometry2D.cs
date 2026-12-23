// ReStage core: 2D plan geometry. No UnityEngine dependency (compiled and tested outside Unity too).
// Plan frame: x = right, y = forward (maps to Unity world X and Z). Angles are counter-clockwise in radians.
using System;
using System.Collections.Generic;

namespace ReStage.Core
{
    public struct Vec2
    {
        public double x, y;
        public Vec2(double x, double y) { this.x = x; this.y = y; }

        public static Vec2 operator +(Vec2 a, Vec2 b) => new Vec2(a.x + b.x, a.y + b.y);
        public static Vec2 operator -(Vec2 a, Vec2 b) => new Vec2(a.x - b.x, a.y - b.y);
        public static Vec2 operator -(Vec2 a) => new Vec2(-a.x, -a.y);
        public static Vec2 operator *(Vec2 a, double s) => new Vec2(a.x * s, a.y * s);
        public static Vec2 operator *(double s, Vec2 a) => new Vec2(a.x * s, a.y * s);
        public static Vec2 operator /(Vec2 a, double s) => new Vec2(a.x / s, a.y / s);

        public double Length => Math.Sqrt(x * x + y * y);
        public double SqrLength => x * x + y * y;
        public Vec2 Normalized { get { double l = Length; return l > 1e-12 ? new Vec2(x / l, y / l) : new Vec2(0, 0); } }
        /// <summary>Left-hand perpendicular (rotated +90 degrees).</summary>
        public Vec2 Perp => new Vec2(-y, x);

        public static double Dot(Vec2 a, Vec2 b) => a.x * b.x + a.y * b.y;
        public static double Cross(Vec2 a, Vec2 b) => a.x * b.y - a.y * b.x;
        public static double Distance(Vec2 a, Vec2 b) => (a - b).Length;
        public static Vec2 Lerp(Vec2 a, Vec2 b, double t) => new Vec2(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);

        public Vec2 Rotate(double ang)
        {
            double c = Math.Cos(ang), s = Math.Sin(ang);
            return new Vec2(c * x - s * y, s * x + c * y);
        }

        public override string ToString() => $"({x:0.###}, {y:0.###})";
    }

    /// <summary>Oriented rectangle: center, CCW angle, half extents along local x (width) and local y (depth).
    /// Local +y is the "front" of a furniture item.</summary>
    public struct OrientedRect
    {
        public Vec2 c;
        public double angle;
        public double hx, hy;

        public OrientedRect(Vec2 c, double angle, double hx, double hy) { this.c = c; this.angle = angle; this.hx = hx; this.hy = hy; }

        public Vec2 AxisX => new Vec2(Math.Cos(angle), Math.Sin(angle));
        public Vec2 AxisY => new Vec2(-Math.Sin(angle), Math.Cos(angle));
        public double Area => 4 * hx * hy;

        public Vec2 LocalToWorld(Vec2 p) => c + p.Rotate(angle);
        public Vec2 WorldToLocal(Vec2 p) => (p - c).Rotate(-angle);

        public void Corners(Vec2[] dst)
        {
            Vec2 ax = AxisX * hx, ay = AxisY * hy;
            dst[0] = c - ax - ay; dst[1] = c + ax - ay; dst[2] = c + ax + ay; dst[3] = c - ax + ay; // CCW
        }

        public Vec2[] Corners() { var a = new Vec2[4]; Corners(a); return a; }

        public bool Contains(Vec2 p, double inflate = 0)
        {
            Vec2 l = WorldToLocal(p);
            return Math.Abs(l.x) <= hx + inflate && Math.Abs(l.y) <= hy + inflate;
        }

        /// <summary>Rectangle given in this rect's local frame (x0,y0)-(x1,y1), returned as a world oriented rect.</summary>
        public OrientedRect SubRect(double x0, double y0, double x1, double y1)
        {
            var lc = new Vec2((x0 + x1) * 0.5, (y0 + y1) * 0.5);
            return new OrientedRect(LocalToWorld(lc), angle, Math.Abs(x1 - x0) * 0.5, Math.Abs(y1 - y0) * 0.5);
        }

        /// <summary>Distance from point to rect boundary if outside, 0 if inside.</summary>
        public double DistanceOutside(Vec2 p)
        {
            Vec2 l = WorldToLocal(p);
            double dx = Math.Max(0, Math.Abs(l.x) - hx), dy = Math.Max(0, Math.Abs(l.y) - hy);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>Half-extent of this rect projected on a unit direction.</summary>
        public double ExtentAlong(Vec2 dir)
        {
            return hx * Math.Abs(Vec2.Dot(AxisX, dir)) + hy * Math.Abs(Vec2.Dot(AxisY, dir));
        }
    }

    public static class Geo
    {
        public const double Eps = 1e-9;

        public static double SignedArea(IReadOnlyList<Vec2> poly)
        {
            double a = 0;
            int n = poly.Count;
            for (int i = 0; i < n; i++) a += Vec2.Cross(poly[i], poly[(i + 1) % n]);
            return a * 0.5;
        }

        public static double Area(IReadOnlyList<Vec2> poly) => Math.Abs(SignedArea(poly));

        /// <summary>Returns a CCW copy of the polygon (reverses if clockwise).</summary>
        public static List<Vec2> EnsureCCW(IReadOnlyList<Vec2> poly)
        {
            var l = new List<Vec2>(poly);
            if (SignedArea(l) < 0) l.Reverse();
            return l;
        }

        public static bool PointInPolygon(IReadOnlyList<Vec2> poly, Vec2 p)
        {
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                Vec2 a = poly[i], b = poly[j];
                if ((a.y > p.y) != (b.y > p.y))
                {
                    double xi = (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x;
                    if (p.x < xi) inside = !inside;
                }
            }
            return inside;
        }

        public static double DistancePointSegment(Vec2 p, Vec2 a, Vec2 b, out double t)
        {
            Vec2 ab = b - a;
            double l2 = ab.SqrLength;
            t = l2 < Eps ? 0 : Math.Max(0, Math.Min(1, Vec2.Dot(p - a, ab) / l2));
            return Vec2.Distance(p, a + ab * t);
        }

        public static double DistanceToBoundary(IReadOnlyList<Vec2> poly, Vec2 p)
        {
            double best = double.MaxValue;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
                best = Math.Min(best, DistancePointSegment(p, poly[i], poly[(i + 1) % n], out _));
            return best;
        }

        /// <summary>Area of (subject ∩ clip) where clip is CONVEX and CCW. Subject may be concave
        /// (Sutherland–Hodgman produces degenerate edges for concave subjects but the area stays correct).</summary>
        public static double IntersectionArea(IReadOnlyList<Vec2> subject, IReadOnlyList<Vec2> convexClipCCW)
        {
            var output = new List<Vec2>(subject);
            var input = new List<Vec2>(subject.Count + 4);
            int m = convexClipCCW.Count;
            for (int e = 0; e < m && output.Count > 0; e++)
            {
                Vec2 A = convexClipCCW[e], B = convexClipCCW[(e + 1) % m];
                input.Clear(); input.AddRange(output);
                output.Clear();
                int k = input.Count;
                for (int i = 0; i < k; i++)
                {
                    Vec2 P = input[i], Q = input[(i + 1) % k];
                    double sp = Vec2.Cross(B - A, P - A), sq = Vec2.Cross(B - A, Q - A);
                    bool pin = sp >= 0, qin = sq >= 0;
                    if (pin) output.Add(P);
                    if (pin != qin)
                    {
                        double t = sp / (sp - sq);
                        output.Add(P + (Q - P) * t);
                    }
                }
            }
            return output.Count < 3 ? 0 : Math.Abs(SignedArea(output));
        }

        /// <summary>Overlap area between two oriented rectangles (exact, convex clipping). Buffers are scratch arrays of length 4.</summary>
        public static double OverlapArea(in OrientedRect a, in OrientedRect b, Vec2[] bufA, Vec2[] bufB)
        {
            // quick reject with bounding circles
            double ra = Math.Sqrt(a.hx * a.hx + a.hy * a.hy), rb = Math.Sqrt(b.hx * b.hx + b.hy * b.hy);
            if ((a.c - b.c).SqrLength >= (ra + rb) * (ra + rb)) return 0;
            a.Corners(bufA); b.Corners(bufB);
            return IntersectionArea(bufA, bufB);
        }

        /// <summary>Ear-clipping triangulation of a simple polygon. Returns index triples, CCW in the plan.</summary>
        public static List<int> Triangulate(IReadOnlyList<Vec2> polyIn)
        {
            var tris = new List<int>();
            int n = polyIn.Count;
            if (n < 3) return tris;
            bool ccw = SignedArea(polyIn) > 0;
            var idx = new List<int>(n);
            for (int i = 0; i < n; i++) idx.Add(ccw ? i : n - 1 - i);

            int guard = 0;
            while (idx.Count > 3 && guard++ < 10000)
            {
                bool clipped = false;
                for (int i = 0; i < idx.Count; i++)
                {
                    int i0 = idx[(i + idx.Count - 1) % idx.Count], i1 = idx[i], i2 = idx[(i + 1) % idx.Count];
                    Vec2 a = polyIn[i0], b = polyIn[i1], c = polyIn[i2];
                    if (Vec2.Cross(b - a, c - b) <= Eps) continue; // reflex or degenerate
                    bool anyInside = false;
                    for (int j = 0; j < idx.Count; j++)
                    {
                        int v = idx[j];
                        if (v == i0 || v == i1 || v == i2) continue;
                        if (PointInTriangle(polyIn[v], a, b, c)) { anyInside = true; break; }
                    }
                    if (anyInside) continue;
                    tris.Add(i0); tris.Add(i1); tris.Add(i2);
                    idx.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped) break; // degenerate input: fall back to fan for the rest
            }
            if (idx.Count == 3) { tris.Add(idx[0]); tris.Add(idx[1]); tris.Add(idx[2]); }
            else if (idx.Count > 3)
                for (int i = 1; i + 1 < idx.Count; i++) { tris.Add(idx[0]); tris.Add(idx[i]); tris.Add(idx[i + 1]); }
            return tris;
        }

        static bool PointInTriangle(Vec2 p, Vec2 a, Vec2 b, Vec2 c)
        {
            double d1 = Vec2.Cross(b - a, p - a), d2 = Vec2.Cross(c - b, p - b), d3 = Vec2.Cross(a - c, p - c);
            return d1 >= -Eps && d2 >= -Eps && d3 >= -Eps;
        }

        public static void Bounds(IReadOnlyList<Vec2> poly, out Vec2 min, out Vec2 max)
        {
            min = new Vec2(double.MaxValue, double.MaxValue); max = new Vec2(double.MinValue, double.MinValue);
            foreach (var p in poly)
            {
                min.x = Math.Min(min.x, p.x); min.y = Math.Min(min.y, p.y);
                max.x = Math.Max(max.x, p.x); max.y = Math.Max(max.y, p.y);
            }
        }

        public static Vec2 Centroid(IReadOnlyList<Vec2> poly)
        {
            double a = 0, cx = 0, cy = 0;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Vec2 p = poly[i], q = poly[(i + 1) % n];
                double cr = Vec2.Cross(p, q);
                a += cr; cx += (p.x + q.x) * cr; cy += (p.y + q.y) * cr;
            }
            if (Math.Abs(a) < Eps) { double sx = 0, sy = 0; foreach (var p in poly) { sx += p.x; sy += p.y; } return new Vec2(sx / n, sy / n); }
            return new Vec2(cx / (3 * a), cy / (3 * a));
        }

        public static double WrapAngle(double a)
        {
            while (a > Math.PI) a -= 2 * Math.PI;
            while (a < -Math.PI) a += 2 * Math.PI;
            return a;
        }

        public static double Deg(double rad) => rad * 180.0 / Math.PI;
        public static double Rad(double deg) => deg * Math.PI / 180.0;
    }
}
