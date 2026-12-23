// ReStage core: split each wall into solid rectangles around doors and windows.
// Wall-local coordinates: u = meters along the wall from its start vertex, v = meters above the floor.
using System;
using System.Collections.Generic;
using System.Linq;

namespace ReStage.Core
{
    public struct WallPiece
    {
        public double u0, u1, v0, v1;
        public WallPiece(double u0, double u1, double v0, double v1) { this.u0 = u0; this.u1 = u1; this.v0 = v0; this.v1 = v1; }
        public double Area => (u1 - u0) * (v1 - v0);
        public override string ToString() => $"[u {u0:0.##}-{u1:0.##}, v {v0:0.##}-{v1:0.##}]";
    }

    public static class WallGeometry
    {
        /// <summary>Solid wall rectangles for wall <paramref name="wallIndex"/> of <paramref name="room"/>.</summary>
        public static List<WallPiece> Pieces(Room room, int wallIndex)
        {
            double L = room.WallLength(wallIndex), H = room.ceilingHeight;
            var ops = room.openings
                .Where(o => o.wallIndex == wallIndex)
                .Select(o => (u0: Clamp(o.offset, 0, L), u1: Clamp(o.offset + o.width, 0, L), v0: Clamp(o.Bottom, 0, H), v1: Clamp(o.Top, 0, H)))
                .Where(o => o.u1 - o.u0 > 1e-4 && o.v1 - o.v0 > 1e-4)
                .ToList();

            var cuts = new SortedSet<double> { 0, L };
            foreach (var o in ops) { cuts.Add(o.u0); cuts.Add(o.u1); }
            var xs = cuts.ToList();

            var pieces = new List<WallPiece>();
            for (int k = 0; k + 1 < xs.Count; k++)
            {
                double a = xs[k], b = xs[k + 1];
                if (b - a < 1e-4) continue;
                double mid = (a + b) * 0.5;
                // vertical intervals covered by openings in this strip
                var covered = ops.Where(o => o.u0 <= mid && mid <= o.u1).Select(o => (o.v0, o.v1)).OrderBy(t => t.v0).ToList();
                double v = 0;
                foreach (var (c0, c1) in covered)
                {
                    if (c0 > v + 1e-4) pieces.Add(new WallPiece(a, b, v, c0));
                    v = Math.Max(v, c1);
                }
                if (H > v + 1e-4) pieces.Add(new WallPiece(a, b, v, H));
            }
            return MergeHorizontal(pieces);
        }

        // Merge neighbouring strips with identical vertical extent (fewer quads, cleaner UVs).
        static List<WallPiece> MergeHorizontal(List<WallPiece> pieces)
        {
            var sorted = pieces.OrderBy(p => p.v0).ThenBy(p => p.v1).ThenBy(p => p.u0).ToList();
            var outp = new List<WallPiece>();
            foreach (var p in sorted)
            {
                if (outp.Count > 0)
                {
                    var last = outp[outp.Count - 1];
                    if (Math.Abs(last.v0 - p.v0) < 1e-6 && Math.Abs(last.v1 - p.v1) < 1e-6 && Math.Abs(last.u1 - p.u0) < 1e-6)
                    {
                        last.u1 = p.u1; outp[outp.Count - 1] = last; continue;
                    }
                }
                outp.Add(p);
            }
            return outp;
        }

        /// <summary>Point on a wall in plan coordinates.</summary>
        public static Vec2 PointOnWall(Room room, int wallIndex, double u) => room.WallStart(wallIndex) + room.WallDir(wallIndex) * u;

        /// <summary>Finds the wall nearest to a plan point. Returns wall index, u along wall and distance.</summary>
        public static int NearestWall(Room room, Vec2 p, out double u, out double dist)
        {
            int best = -1; u = 0; dist = double.MaxValue;
            for (int i = 0; i < room.WallCount; i++)
            {
                double d = Geo.DistancePointSegment(p, room.WallStart(i), room.WallEnd(i), out double t);
                if (d < dist) { dist = d; best = i; u = t * room.WallLength(i); }
            }
            return best;
        }

        static double Clamp(double x, double a, double b) => x < a ? a : x > b ? b : x;
    }
}
