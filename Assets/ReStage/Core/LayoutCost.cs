// ReStage core: layout cost E(L) = sum_k w_k E_k(L), after Merrell et al. 2011 and Yu et al. 2011.
// Hard terms (overlap, outside room, door zones, unreachable pieces) carry large weights and are re-checked by LayoutValidator.
using System;
using System.Collections.Generic;

namespace ReStage.Core
{
    public class LayoutWeights
    {
        public double overlap = 200;      // per m^2 of footprint overlap (hard)
        public double outside = 200;      // per m^2 of footprint outside the room (hard)
        public double door = 200;         // per m^2 inside a door swing / door walkway zone (hard)
        public double clearance = 25;     // per m^2 of an item's clearance zone blocked by furniture or walls
        public double window = 15;        // per m^2 of a tall item in front of a window
        public double wall = 8;           // per m (+ angle) an against-wall item is away from / misaligned with a wall
        public double relation = 4;       // per unit of pairwise relation violation
        public double unreachable = 40;   // per piece not reachable from a door with a 0.6 m passage (hard)
        public double walkway = 6;        // per piece only reachable through passages narrower than 0.9 m
        public double agentRadiusHard = 0.30;
        public double agentRadiusSoft = 0.45;
    }

    public class CostBreakdown
    {
        public double overlap, outside, door, clearance, window, wall, relation, unreachable, walkway;
        public double Total(LayoutWeights w) =>
            w.overlap * overlap + w.outside * outside + w.door * door + w.clearance * clearance + w.window * window +
            w.wall * wall + w.relation * relation + w.unreachable * unreachable + w.walkway * walkway;
        public double HardViolation => overlap + outside + door + unreachable;
        public override string ToString() =>
            $"overlap {overlap:0.000} outside {outside:0.000} door {door:0.000} clear {clearance:0.000} window {window:0.000} " +
            $"wall {wall:0.000} rel {relation:0.000} unreach {unreachable:0} walkway {walkway:0}";
    }

    /// <summary>Evaluates a layout. One instance per thread (holds scratch buffers).</summary>
    public class LayoutCost
    {
        public readonly LayoutProblem pr;
        public readonly LayoutWeights w;

        readonly Vec2[] ca = new Vec2[4], cb = new Vec2[4];
        Vec2[] clipA = new Vec2[64], clipB = new Vec2[64];
        readonly bool[] blocked;
        readonly int[] queue;
        readonly bool[] visited;

        public LayoutCost(LayoutProblem problem, LayoutWeights weights = null)
        {
            pr = problem;
            w = weights ?? new LayoutWeights();
            int n = pr.nx * pr.ny;
            blocked = new bool[n]; visited = new bool[n]; queue = new int[n];
        }

        // ------------------------------------------------------------------ geometry helpers
        /// <summary>Area of rect ∩ room polygon (room may be concave; rect is the convex clip window).</summary>
        double AreaInsideRoom(in OrientedRect r)
        {
            r.Corners(cb);
            int n = pr.poly.Count;
            if (clipA.Length < n * 3 + 8) { clipA = new Vec2[n * 3 + 8]; clipB = new Vec2[n * 3 + 8]; }
            for (int i = 0; i < n; i++) clipA[i] = pr.poly[i];
            int count = n;
            Vec2[] src = clipA, dst = clipB;
            for (int e = 0; e < 4 && count > 0; e++)
            {
                Vec2 A = cb[e], B = cb[(e + 1) & 3], AB = B - A;
                int m = 0;
                for (int i = 0; i < count; i++)
                {
                    Vec2 P = src[i], Q = src[(i + 1) % count];
                    double sp = Vec2.Cross(AB, P - A), sq = Vec2.Cross(AB, Q - A);
                    bool pin = sp >= 0, qin = sq >= 0;
                    if (pin) dst[m++] = P;
                    if (pin != qin) dst[m++] = P + (Q - P) * (sp / (sp - sq));
                    if (m >= dst.Length - 2) break;
                }
                count = m;
                var t = src; src = dst; dst = t;
            }
            if (count < 3) return 0;
            double a = 0;
            for (int i = 0; i < count; i++) a += Vec2.Cross(src[i], src[(i + 1) % count]);
            return Math.Abs(a) * 0.5;
        }

        double OutsideArea(in OrientedRect r) => Math.Max(0, r.Area - AreaInsideRoom(r));

        double Overlap(in OrientedRect a, in OrientedRect b) => Geo.OverlapArea(a, b, ca, cb);

        // ------------------------------------------------------------------ evaluation
        /// <summary>Full cost. active[i] == false means item i is not placed (ignored).</summary>
        public double Evaluate(Pose[] poses, bool[] active, CostBreakdown bd = null, bool includePath = true)
        {
            var b = bd ?? new CostBreakdown();
            b.overlap = b.outside = b.door = b.clearance = b.window = b.wall = b.relation = b.unreachable = b.walkway = 0;
            EvaluateLocal(poses, active, b);
            if (includePath) EvaluatePath(poses, active, b);
            return b.Total(w);
        }

        public void EvaluateLocal(Pose[] poses, bool[] active, CostBreakdown b)
        {
            var items = pr.items;
            int n = items.Count;
            for (int i = 0; i < n; i++)
            {
                if (!active[i]) continue;
                var it = items[i];
                var ri = it.Rect(poses[i]);

                b.outside += OutsideArea(ri);

                for (int j = i + 1; j < n; j++)
                {
                    if (!active[j]) continue;
                    // floor-layer items (rugs) only collide with each other
                    if (it.IsFloor != items[j].IsFloor) continue;
                    b.overlap += Overlap(ri, items[j].Rect(poses[j]));
                }

                if (!it.IsFloor)
                {
                    foreach (var dz in pr.doorZones) b.door += Overlap(ri, dz);
                    foreach (var (wz, sill) in pr.windowZones)
                        if (it.spec.height > sill + 0.05) b.window += Overlap(ri, wz);

                    // clearance zones: blocked by other furniture or by walls (not for movable chairs, lamps, plants)
                    if (!it.spec.IsMovable)
                    foreach (var (x0, y0, x1, y1) in it.spec.ClearanceRects())
                    {
                        var cz = ri.SubRect(x0, y0, x1, y1);
                        b.clearance += OutsideArea(cz);
                        for (int j = 0; j < n; j++)
                        {
                            if (j == i || !active[j] || items[j].IsFloor) continue;
                            if (IsRelationPartner(i, j)) continue; // e.g. chair inside the table's clearance is intended
                            b.clearance += Overlap(cz, items[j].Rect(poses[j]));
                        }
                    }
                }

                if (it.spec.againstWall) b.wall += WallTerm(it, poses[i]);

                foreach (var (rel, t) in it.relations)
                    if (active[t]) b.relation += rel.weight * RelationTerm(rel, it, poses[i], items[t], poses[t]);
            }
        }

        bool IsRelationPartner(int i, int j)
        {
            foreach (var (_, t) in pr.items[i].relations) if (t == j) return true;
            foreach (var (_, t) in pr.items[j].relations) if (t == i) return true;
            return false;
        }

        /// <summary>Distance of the item's back edge from the nearest wall plus orientation mismatch.</summary>
        public double WallTerm(ProblemItem it, in Pose p)
        {
            Vec2 front = p.Front;
            Vec2 backMid = p.P - front * it.hy;
            double best = double.MaxValue;
            foreach (var ws in pr.walls)
            {
                double d = Geo.DistancePointSegment(backMid, ws.a, ws.b, out double t);
                // the back must lie along the wall, not just touch its end point
                double along = t * ws.len;
                double overhang = Math.Max(0, it.hx - along) + Math.Max(0, along + it.hx - ws.len);
                double cos = Vec2.Dot(front, ws.nIn);
                double c = d + 0.6 * (1 - cos) + 0.5 * overhang;
                if (c < best) best = c;
            }
            return Math.Max(0, best - 0.02);
        }

        public static double RangeViolation(double v, double min, double max) => Math.Max(0, min - v) + Math.Max(0, v - max);

        public double RelationTerm(Relation rel, ProblemItem a, in Pose pa, ProblemItem t, in Pose pt)
        {
            var ra = a.Rect(pa); var rt = t.Rect(pt);
            switch (rel.type)
            {
                case "in_front_of":
                {
                    Vec2 l = rt.WorldToLocal(pa.P);
                    double gap = l.y - t.hy - ra.ExtentAlong(rt.AxisY);
                    return RangeViolation(gap, rel.min, rel.max) + 0.5 * Math.Max(0, Math.Abs(l.x) - 0.25);
                }
                case "facing":
                {
                    Vec2 d = pt.P - pa.P;
                    double dist = d.Length;
                    double cos = dist > 1e-6 ? Vec2.Dot(pa.Front, d / dist) : 1;
                    return RangeViolation(dist, rel.min, rel.max) + 1.0 * (1 - cos);
                }
                case "beside":
                {
                    Vec2 l = rt.WorldToLocal(pa.P);
                    double gap = Math.Abs(l.x) - t.hx - ra.ExtentAlong(rt.AxisX);
                    double backAlign = Math.Abs((l.y - ra.ExtentAlong(rt.AxisY)) - (-t.hy));
                    double sideViol = rel.side == "left" ? Math.Max(0, l.x) : rel.side == "right" ? Math.Max(0, -l.x) : 0;
                    double cos = Vec2.Dot(pa.Front, pt.Front);
                    return RangeViolation(gap, rel.min, rel.max) + backAlign + sideViol + 0.5 * (1 - cos);
                }
                case "around":
                {
                    double gap = rt.DistanceOutside(pa.P);
                    Vec2 d = pt.P - pa.P;
                    double dist = d.Length;
                    double cos = dist > 1e-6 ? Vec2.Dot(pa.Front, d / dist) : 1;
                    return RangeViolation(gap, rel.min, rel.max) + 0.7 * (1 - cos);
                }
                case "under":
                case "near":
                default:
                {
                    double dist = Vec2.Distance(pa.P, pt.P);
                    double extra = 0;
                    if (rel.type == "under") extra = 0.3 * (1 - Math.Abs(Math.Cos(Geo.WrapAngle(2 * (pa.ang - pt.ang)))));
                    return RangeViolation(dist, rel.min, rel.max) + extra;
                }
            }
        }

        // ------------------------------------------------------------------ walkway reachability
        public void EvaluatePath(Pose[] poses, bool[] active, CostBreakdown b)
        {
            if (pr.doorPoints.Count == 0) return;
            bool anyAccess = false;
            for (int i = 0; i < pr.items.Count; i++) if (active[i] && pr.items[i].NeedsAccess) { anyAccess = true; break; }
            if (!anyAccess) return;

            b.unreachable = CountUnreachable(poses, active, w.agentRadiusHard);
            b.walkway = Math.Max(0, CountUnreachable(poses, active, w.agentRadiusSoft) - b.unreachable);
        }

        /// <summary>Number of pieces whose access zone cannot be reached from any door by a disc of radius r.</summary>
        public int CountUnreachable(Pose[] poses, bool[] active, double r, bool[] unreachableOut = null)
        {
            if (unreachableOut != null) Array.Clear(unreachableOut, 0, unreachableOut.Length);
            int nx = pr.nx, ny = pr.ny;
            double cell = pr.cell;
            for (int k = 0; k < blocked.Length; k++) { blocked[k] = !pr.inside[k] || pr.boundaryDist[k] < r; visited[k] = false; }

            var items = pr.items;
            for (int i = 0; i < items.Count; i++)
            {
                if (!active[i] || items[i].IsFloor) continue;
                var rect = items[i].Rect(poses[i]);
                double ext = Math.Sqrt(rect.hx * rect.hx + rect.hy * rect.hy) + r;
                pr.CellOf(rect.c - new Vec2(ext, ext), out int i0, out int j0);
                pr.CellOf(rect.c + new Vec2(ext, ext), out int i1, out int j1);
                i0 = Math.Max(0, i0); j0 = Math.Max(0, j0); i1 = Math.Min(nx - 1, i1); j1 = Math.Min(ny - 1, j1);
                for (int j = j0; j <= j1; j++)
                    for (int ii = i0; ii <= i1; ii++)
                    {
                        int k = j * nx + ii;
                        if (blocked[k]) continue;
                        if (rect.Contains(pr.CellCenter(ii, j), r)) blocked[k] = true;
                    }
            }

            int head = 0, tail = 0;
            for (int d = 0; d < pr.doorPoints.Count; d++)
            {
                Vec2 seed = pr.doorPoints[d] + pr.doorNormals[d] * (r + cell);
                if (pr.CellOf(seed, out int si, out int sj))
                {
                    int k = sj * nx + si;
                    if (!blocked[k] && !visited[k]) { visited[k] = true; queue[tail++] = k; }
                }
            }
            while (head < tail)
            {
                int k = queue[head++];
                int ci = k % nx, cj = k / nx;
                if (ci > 0) Visit(k - 1, ref tail);
                if (ci < nx - 1) Visit(k + 1, ref tail);
                if (cj > 0) Visit(k - nx, ref tail);
                if (cj < ny - 1) Visit(k + nx, ref tail);
            }

            int unreachable = 0;
            int win = (int)Math.Ceiling((r + 0.1) / cell) + 1;
            for (int i = 0; i < items.Count; i++)
            {
                if (!active[i] || !items[i].NeedsAccess) continue;
                var rect = items[i].Rect(poses[i]);
                bool ok = false;
                foreach (var (x0, y0, x1, y1) in items[i].spec.ClearanceRects())
                {
                    // the far half of the clearance zone is where a person stands to use the piece
                    var cz = rect.SubRect(x0, y0, x1, y1);
                    Vec2 target = cz.c;
                    if (!pr.CellOf(target, out int ti, out int tj)) continue;
                    double reach2 = (r + 0.1 + Math.Max(cz.hx, cz.hy) * 0.5);
                    reach2 *= reach2;
                    for (int j = Math.Max(0, tj - win); j <= Math.Min(ny - 1, tj + win) && !ok; j++)
                        for (int ii = Math.Max(0, ti - win); ii <= Math.Min(nx - 1, ti + win); ii++)
                        {
                            int k = j * nx + ii;
                            if (visited[k] && (pr.CellCenter(ii, j) - target).SqrLength <= reach2) { ok = true; break; }
                        }
                    if (ok) break;
                }
                if (!ok) { unreachable++; if (unreachableOut != null) unreachableOut[i] = true; }
            }
            return unreachable;
        }

        void Visit(int k, ref int tail)
        {
            if (blocked[k] || visited[k]) return;
            visited[k] = true;
            queue[tail++] = k;
        }

        /// <summary>Visited mask from the last CountUnreachable call (for debug drawing).</summary>
        public bool[] LastVisited => visited;
    }
}
