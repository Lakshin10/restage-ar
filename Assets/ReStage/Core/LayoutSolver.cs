// ReStage core: layout solver. Anchor pieces first (greedy, wall-snapped), then simulated annealing with
// translate / rotate-90 / swap / snap-to-wall / relation-resample moves. Pure C#, safe to run on worker threads.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace ReStage.Core
{
    public class SolverSettings
    {
        public int seed = 1;
        public int iterationsPerItem = 2500;
        public int greedyCandidates = 80;
        public int restarts = 2;
        public double gridCell = 0.1;
        public LayoutWeights weights = new LayoutWeights();
    }

    public class LayoutResult
    {
        public Pose[] poses;
        public bool[] active;
        public double cost;
        public CostBreakdown breakdown = new CostBreakdown();
        public double millis;
        public int iterations;
        public List<string> droppedRoles = new List<string>();
        public bool hardSatisfied;

        public List<FurniturePlacement> ToPlacements(LayoutProblem pr)
        {
            var list = new List<FurniturePlacement>();
            for (int i = 0; i < pr.items.Count; i++)
            {
                if (!active[i]) continue;
                list.Add(new FurniturePlacement
                {
                    asset = pr.items[i].spec.id,
                    role = pr.items[i].role,
                    x = Math.Round(poses[i].x, 4),
                    y = Math.Round(poses[i].y, 4),
                    rotDeg = Math.Round(Geo.Deg(Geo.WrapAngle(poses[i].ang)), 2),
                });
            }
            return list;
        }
    }

    public class LayoutSolver
    {
        readonly LayoutProblem pr;
        readonly SolverSettings s;
        readonly LayoutCost cost;
        Random rng;

        public LayoutSolver(LayoutProblem problem, SolverSettings settings = null)
        {
            pr = problem;
            s = settings ?? new SolverSettings();
            cost = new LayoutCost(pr, s.weights);
        }

        public LayoutCost Cost => cost;

        public LayoutResult Solve()
        {
            var sw = Stopwatch.StartNew();
            int n = pr.items.Count;
            var active = Enumerable.Repeat(true, n).ToArray();
            LayoutResult best = null;
            int totalIters = 0;
            var dropped = new List<string>();

            while (true)
            {
                LayoutResult bestThisSet = null;
                for (int r = 0; r <= s.restarts; r++)
                {
                    rng = new Random(s.seed * 7919 + r * 104729 + dropped.Count * 31);
                    var res = RunOnce(active, out int iters);
                    totalIters += iters;
                    if (bestThisSet == null || res.cost < bestThisSet.cost) bestThisSet = res;
                    if (bestThisSet.hardSatisfied && bestThisSet.breakdown.walkway == 0 && bestThisSet.cost < 1.0) break;
                }
                best = bestThisSet;
                if (best.hardSatisfied) break;

                // drop the lowest-priority optional piece and try again
                int drop = -1;
                for (int i = 0; i < n; i++)
                    if (active[i] && pr.items[i].optional && (drop < 0 || pr.items[i].priority < pr.items[drop].priority)) drop = i;
                if (drop < 0) break;
                active[drop] = false;
                dropped.Add(pr.items[drop].role);
            }

            best.droppedRoles = dropped;
            best.millis = sw.Elapsed.TotalMilliseconds;
            best.iterations = totalIters;
            return best;
        }

        LayoutResult RunOnce(bool[] activeMask, out int iters)
        {
            int n = pr.items.Count;
            var poses = new Pose[n];
            var placed = new bool[n];
            var bd = new CostBreakdown();

            // ---------- greedy initialisation in dependency order
            foreach (int i in PlacementOrder(activeMask))
            {
                placed[i] = true;
                Pose bestPose = default; double bestGreedy = double.MaxValue;
                for (int c = 0; c < s.greedyCandidates; c++)
                {
                    poses[i] = SampleCandidate(i, poses, placed);
                    double v = cost.Evaluate(poses, placed, bd, includePath: false);
                    if (v < bestGreedy) { bestGreedy = v; bestPose = poses[i]; }
                }
                poses[i] = bestPose;
            }

            // ---------- simulated annealing
            var act = (bool[])activeMask.Clone();
            var actIdx = Enumerable.Range(0, n).Where(i => act[i]).ToArray();
            iters = 0;
            if (actIdx.Length == 0) return Finish(poses, act, 0);
            var groups = BuildGroups(act);

            var cur = new CostBreakdown();
            double curLocal = LocalTotal(poses, act, cur);
            double curPath = PathTotal(poses, act, cur);
            double curC = curLocal + curPath;
            var bestPoses = (Pose[])poses.Clone(); double bestC = curC;

            int N = s.iterationsPerItem * actIdx.Length;
            double T0 = EstimateT0(poses, act, actIdx), T1 = Math.Max(1e-4, T0 * 1e-4);
            var tmp = new CostBreakdown();
            var saved = new Pose[n];
            for (int it = 0; it < N; it++)
            {
                double T = T0 * Math.Pow(T1 / T0, it / (double)N);
                double progress = it / (double)N;
                int i = actIdx[rng.Next(actIdx.Length)];
                Array.Copy(poses, saved, n);
                // pieces that other pieces relate to (sofa, bed, table...) usually move together with their dependants
                bool group = groups[i].Length > 0 && rng.NextDouble() < 0.7;
                Pose oldI = poses[i];

                double m = rng.NextDouble();
                if (m < 0.38)
                {
                    double sigma = 0.02 + 0.5 * (1 - progress);
                    poses[i].x += Gauss() * sigma; poses[i].y += Gauss() * sigma;
                }
                else if (m < 0.50)
                {
                    poses[i].ang = rng.NextDouble() < 0.5 ? Geo.WrapAngle(poses[i].ang + (rng.Next(2) == 0 ? 1 : -1) * Math.PI / 2)
                                                          : pr.dominantAngles[rng.Next(pr.dominantAngles.Count)];
                }
                else if (m < 0.60 && actIdx.Length > 1)
                {
                    int j = actIdx[rng.Next(actIdx.Length)];
                    group = false;
                    if (j == i || pr.items[j].IsFloor != pr.items[i].IsFloor) poses[i] = SampleCandidate(i, poses, act);
                    else
                    {
                        var pi = poses[i]; poses[i] = poses[j]; poses[j] = pi;
                        // keep wall-facing orientation for against-wall items
                        if (pr.items[i].spec.againstWall) poses[i] = SnapToNearestWall(i, poses[i]);
                        if (pr.items[j].spec.againstWall) poses[j] = SnapToNearestWall(j, poses[j]);
                    }
                }
                else if (m < 0.93)
                {
                    poses[i] = SampleCandidate(i, poses, act); // wall snap or relation-guided resample
                }
                else
                {
                    poses[i] = RandomInRoom(i);
                }
                if (group) MoveGroupRigidly(groups[i], oldI, poses[i], poses);

                double newLocal = LocalTotal(poses, act, tmp);
                double thr = -T * Math.Log(Math.Max(1e-12, rng.NextDouble()));
                double dLocal = newLocal - curLocal;
                bool accept;
                double newPath = curPath;
                // path term >= 0, so the move cannot be accepted if dLocal - curPath > thr: skip the BFS in that case
                if (dLocal - curPath > thr) accept = false;
                else
                {
                    newPath = PathTotal(poses, act, tmp);
                    accept = dLocal + (newPath - curPath) <= thr;
                }

                if (accept)
                {
                    curLocal = newLocal; curPath = newPath; curC = curLocal + curPath;
                    if (curC < bestC - 1e-9) { bestC = curC; Array.Copy(poses, bestPoses, n); }
                }
                else Array.Copy(saved, poses, n);
                iters++;
            }

            // ---------- greedy repair: re-sample dependants of relations and wall pieces, keep strict improvements
            var final = (Pose[])bestPoses.Clone();
            double fc = cost.Evaluate(final, act);
            for (int pass = 0; pass < 2; pass++)
                foreach (int i in actIdx)
                {
                    if (pr.items[i].relations.Count == 0 && !pr.items[i].spec.againstWall) continue;
                    for (int k = 0; k < 25; k++)
                    {
                        var keep = final[i];
                        final[i] = k == 0 && pr.items[i].spec.againstWall ? SnapToNearestWall(i, keep) : SampleCandidate(i, final, act);
                        if (k > 0 && rng.NextDouble() < 0.5) // small local jitter around the current pose
                            final[i] = new Pose(keep.x + Gauss() * 0.05, keep.y + Gauss() * 0.05, keep.ang);
                        double c = cost.Evaluate(final, act);
                        if (c < fc - 1e-9) fc = c; else final[i] = keep;
                    }
                }
            return Finish(final, act, iters);
        }

        /// <summary>For each item, the items that (directly or transitively) relate to it, e.g. sofa -> coffee table -> rug.</summary>
        int[][] BuildGroups(bool[] act)
        {
            int n = pr.items.Count;
            var children = new List<int>[n];
            for (int i = 0; i < n; i++) children[i] = new List<int>();
            for (int i = 0; i < n; i++)
                if (act[i]) foreach (var (_, t) in pr.items[i].relations) if (act[t] && !children[t].Contains(i)) children[t].Add(i);
            var groups = new int[n][];
            for (int i = 0; i < n; i++)
            {
                var seen = new HashSet<int>();
                var stack = new Stack<int>(children[i]);
                while (stack.Count > 0)
                {
                    int c = stack.Pop();
                    if (c == i || !seen.Add(c)) continue;
                    foreach (var cc in children[c]) stack.Push(cc);
                }
                groups[i] = seen.ToArray();
            }
            return groups;
        }

        static void MoveGroupRigidly(int[] members, Pose from, Pose to, Pose[] poses)
        {
            double dAng = to.ang - from.ang;
            foreach (int c in members)
            {
                Vec2 rel = (poses[c].P - from.P).Rotate(dAng);
                Vec2 p = to.P + rel;
                poses[c] = new Pose(p.x, p.y, Geo.WrapAngle(poses[c].ang + dAng));
            }
        }

        LayoutResult Finish(Pose[] poses, bool[] act, int iters)
        {
            var res = new LayoutResult { poses = poses, active = act, iterations = iters };
            res.cost = cost.Evaluate(poses, act, res.breakdown);
            var b = res.breakdown;
            res.hardSatisfied = b.overlap < 1e-3 && b.outside < 1e-3 && b.door < 1e-3 && b.unreachable == 0;
            return res;
        }

        double LocalTotal(Pose[] poses, bool[] act, CostBreakdown b)
        {
            b.overlap = b.outside = b.door = b.clearance = b.window = b.wall = b.relation = 0;
            cost.EvaluateLocal(poses, act, b);
            var w = cost.w;
            return w.overlap * b.overlap + w.outside * b.outside + w.door * b.door + w.clearance * b.clearance +
                   w.window * b.window + w.wall * b.wall + w.relation * b.relation;
        }

        double PathTotal(Pose[] poses, bool[] act, CostBreakdown b)
        {
            b.unreachable = b.walkway = 0;
            cost.EvaluatePath(poses, act, b);
            return cost.w.unreachable * b.unreachable + cost.w.walkway * b.walkway;
        }

        double EstimateT0(Pose[] poses, bool[] act, int[] actIdx)
        {
            // median |delta| of small random moves sets the starting temperature
            var tmp = new CostBreakdown();
            double baseLocal = LocalTotal(poses, act, tmp);
            var deltas = new List<double>();
            for (int k = 0; k < 40; k++)
            {
                int i = actIdx[rng.Next(actIdx.Length)];
                var old = poses[i];
                poses[i].x += Gauss() * 0.3; poses[i].y += Gauss() * 0.3;
                deltas.Add(Math.Abs(LocalTotal(poses, act, tmp) - baseLocal));
                poses[i] = old;
            }
            deltas.Sort();
            double t = deltas[deltas.Count / 2];
            return Math.Max(0.5, Math.Min(t, 50.0));
        }

        // ------------------------------------------------------------------ ordering & sampling
        IEnumerable<int> PlacementOrder(bool[] activeMask)
        {
            var items = pr.items;
            var remaining = Enumerable.Range(0, items.Count).Where(i => activeMask[i]).ToList();
            var done = new HashSet<int>();
            Func<int, double> key = i => (items[i].spec.anchor ? 1000 : 0) + (items[i].IsFloor ? -500 : 0) + items[i].spec.width * items[i].spec.depth;
            while (remaining.Count > 0)
            {
                // items whose relation targets are already placed (or inactive) are ready
                var ready = remaining.Where(i => items[i].relations.All(rt => done.Contains(rt.target) || !activeMask[rt.target])).ToList();
                if (ready.Count == 0) ready = remaining; // cycle: just continue
                int next = ready.OrderByDescending(key).First();
                remaining.Remove(next);
                done.Add(next);
                yield return next;
            }
        }

        Pose SampleCandidate(int i, Pose[] poses, bool[] placed)
        {
            var it = pr.items[i];
            var rels = it.relations.Where(r => placed[r.target]).ToList();
            bool useRel = rels.Count > 0 && (!it.spec.againstWall || rng.NextDouble() < 0.25);
            if (useRel)
            {
                var (rel, t) = rels[rng.Next(rels.Count)];
                return SampleRelation(it, rel, pr.items[t], poses[t]);
            }
            if (it.spec.againstWall)
            {
                if (rels.Count == 0) return SampleWall(i);
                // wall piece that relates to others (TV facing the sofa): best of a few wall spots by relation fit
                Pose best = SampleWall(i); double bv = RelationOnly(it, best, poses);
                for (int k = 0; k < 5; k++)
                {
                    var c = SampleWall(i);
                    double v = RelationOnly(it, c, poses);
                    if (v < bv) { bv = v; best = c; }
                }
                return best;
            }
            return RandomInRoom(i);
        }

        double RelationOnly(ProblemItem it, Pose p, Pose[] poses)
        {
            double v = 0;
            foreach (var (rel, t) in it.relations) v += rel.weight * cost.RelationTerm(rel, it, p, pr.items[t], poses[t]);
            return v;
        }

        Pose RandomInRoom(int i)
        {
            for (int k = 0; k < 50; k++)
            {
                var p = new Vec2(pr.bmin.x + rng.NextDouble() * (pr.bmax.x - pr.bmin.x), pr.bmin.y + rng.NextDouble() * (pr.bmax.y - pr.bmin.y));
                if (pr.InsideRoom(p)) return new Pose(p.x, p.y, pr.dominantAngles[rng.Next(pr.dominantAngles.Count)]);
            }
            var c = Geo.Centroid(pr.poly);
            return new Pose(c.x, c.y, pr.dominantAngles[0]);
        }

        Pose SampleWall(int i)
        {
            var it = pr.items[i];
            double total = pr.walls.Sum(w => w.len);
            for (int k = 0; k < 20; k++)
            {
                double pick = rng.NextDouble() * total;
                WallSeg w = pr.walls[0];
                foreach (var ws in pr.walls) { if (pick <= ws.len) { w = ws; break; } pick -= ws.len; }
                if (w.len < it.spec.width + 0.02) continue;
                double u = it.hx + rng.NextDouble() * (w.len - 2 * it.hx);
                return OnWall(it, w, u);
            }
            return RandomInRoom(i);
        }

        static Pose OnWall(ProblemItem it, WallSeg w, double u)
        {
            const double gap = 0.01;
            Vec2 c = w.a + w.dir * u + w.nIn * (it.hy + gap);
            return new Pose(c.x, c.y, w.FacingAngle);
        }

        Pose SnapToNearestWall(int i, Pose p)
        {
            var it = pr.items[i];
            Vec2 backMid = p.P - p.Front * it.hy;
            WallSeg best = null; double bd = double.MaxValue, bu = 0;
            foreach (var w in pr.walls)
            {
                if (w.len < it.spec.width) continue;
                double d = Geo.DistancePointSegment(backMid, w.a, w.b, out double t);
                if (d < bd) { bd = d; best = w; bu = t * w.len; }
            }
            if (best == null) return p;
            bu = Math.Max(it.hx, Math.Min(best.len - it.hx, bu));
            return OnWall(it, best, bu);
        }

        Pose SampleRelation(ProblemItem a, Relation rel, ProblemItem t, Pose pt)
        {
            var rt = t.Rect(pt);
            double gap = rel.min + rng.NextDouble() * Math.Max(0, rel.max - rel.min);
            switch (rel.type)
            {
                case "in_front_of":
                {
                    double lat = (rng.NextDouble() - 0.5) * 0.2;
                    Vec2 c = pt.P + rt.AxisY * (t.hy + gap + a.hy) + rt.AxisX * lat;
                    return new Pose(c.x, c.y, pt.ang);
                }
                case "beside":
                {
                    double sgn = rel.side == "left" ? -1 : rel.side == "right" ? 1 : (rng.Next(2) == 0 ? -1 : 1);
                    Vec2 c = pt.P + rt.AxisX * (sgn * (t.hx + gap + a.hx)) + rt.AxisY * (-t.hy + a.hy);
                    return new Pose(c.x, c.y, pt.ang);
                }
                case "facing":
                {
                    double phi = rng.NextDouble() * 2 * Math.PI;
                    // bias toward the target's front half-plane
                    if (rng.NextDouble() < 0.7) phi = pt.ang + Math.PI / 2 + (rng.NextDouble() - 0.5) * 0.8;
                    Vec2 c = pt.P + new Vec2(Math.Cos(phi), Math.Sin(phi)) * gap;
                    Vec2 d = pt.P - c;
                    double ang = Math.Atan2(-d.x, d.y);
                    return new Pose(c.x, c.y, SnapAngle(ang));
                }
                case "around":
                {
                    int side = rng.Next(4);
                    double sgn = side < 2 ? 1 : -1;
                    bool alongY = side % 2 == 0; // front/back sides
                    double off = (rng.NextDouble() - 0.5) * (alongY ? 2 * t.hx : 2 * t.hy) * 0.8;
                    Vec2 outward = alongY ? rt.AxisY * sgn : rt.AxisX * sgn;
                    Vec2 tangent = alongY ? rt.AxisX : rt.AxisY;
                    double half = alongY ? t.hy : t.hx;
                    Vec2 c = pt.P + outward * (half + gap) + tangent * off;
                    Vec2 front = -outward;
                    return new Pose(c.x, c.y, Math.Atan2(-front.x, front.y));
                }
                default: // near, under
                {
                    double phi = rng.NextDouble() * 2 * Math.PI;
                    Vec2 c = pt.P + new Vec2(Math.Cos(phi), Math.Sin(phi)) * gap;
                    return new Pose(c.x, c.y, rel.type == "under" ? pt.ang : pr.dominantAngles[rng.Next(pr.dominantAngles.Count)]);
                }
            }
        }

        double SnapAngle(double ang)
        {
            double best = ang, bd = double.MaxValue;
            foreach (var a in pr.dominantAngles)
            {
                double d = Math.Abs(Geo.WrapAngle(a - ang));
                if (d < bd) { bd = d; best = a; }
            }
            return best;
        }

        double Gauss()
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }

        // ------------------------------------------------------------------ baseline for E2
        /// <summary>Random placement baseline: each item at a uniformly random position and wall-aligned rotation.</summary>
        public static LayoutResult RandomBaseline(LayoutProblem pr, int seed, LayoutWeights weights = null)
        {
            var solver = new LayoutSolver(pr, new SolverSettings { seed = seed, weights = weights ?? new LayoutWeights() });
            solver.rng = new Random(seed);
            int n = pr.items.Count;
            var poses = new Pose[n];
            var act = Enumerable.Repeat(true, n).ToArray();
            for (int i = 0; i < n; i++) poses[i] = solver.RandomInRoom(i);
            return solver.Finish(poses, act, 0);
        }
    }
}
