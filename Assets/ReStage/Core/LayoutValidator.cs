// ReStage core: rule checks for a finished layout (evaluation E2 and the live clearance warnings).
using System;
using System.Collections.Generic;
using System.Linq;

namespace ReStage.Core
{
    public class Violation
    {
        public string kind;      // overlap, outside_room, blocks_door, blocks_window, clearance, not_against_wall, relation, unreachable, narrow_walkway
        public int item = -1;
        public int other = -1;
        public double amount;
        public string message;
        public bool hard;
        public override string ToString() => message;
    }

    public class ValidationReport
    {
        public List<Violation> violations = new List<Violation>();
        public int Count(string kind) => violations.Count(v => v.kind == kind);
        public int HardCount => violations.Count(v => v.hard);
        public bool ItemHasHard(int i) => violations.Any(v => v.hard && (v.item == i || v.other == i));
        public IEnumerable<Violation> ForItem(int i) => violations.Where(v => v.item == i || v.other == i);
    }

    public static class LayoutValidator
    {
        public const double AreaTol = 0.005;   // m^2; smaller overlaps are numerical noise
        public const double WallTol = 0.10;    // m

        public static ValidationReport Validate(LayoutProblem pr, Pose[] poses, bool[] active = null, LayoutWeights weights = null)
        {
            var w = weights ?? new LayoutWeights();
            var cost = new LayoutCost(pr, w);
            int n = pr.items.Count;
            active = active ?? Enumerable.Repeat(true, n).ToArray();
            var rep = new ValidationReport();
            var ca = new Vec2[4]; var cb = new Vec2[4];
            string Name(int i) => pr.items[i].spec.name ?? pr.items[i].role;

            for (int i = 0; i < n; i++)
            {
                if (!active[i]) continue;
                var it = pr.items[i];
                var ri = it.Rect(poses[i]);

                double inside = Geo.IntersectionArea(pr.poly, ri.Corners());
                double outside = ri.Area - inside;
                if (outside > AreaTol) rep.violations.Add(new Violation { kind = "outside_room", item = i, amount = outside, hard = true, message = $"{Name(i)} goes through a wall" });

                for (int j = i + 1; j < n; j++)
                {
                    if (!active[j] || it.IsFloor != pr.items[j].IsFloor) continue;
                    double ov = Geo.OverlapArea(ri, pr.items[j].Rect(poses[j]), ca, cb);
                    if (ov > AreaTol) rep.violations.Add(new Violation { kind = "overlap", item = i, other = j, amount = ov, hard = true, message = $"{Name(i)} overlaps {Name(j)}" });
                }
                if (it.IsFloor) continue;

                foreach (var dz in pr.doorZones)
                {
                    double ov = Geo.OverlapArea(ri, dz, ca, cb);
                    if (ov > AreaTol) { rep.violations.Add(new Violation { kind = "blocks_door", item = i, amount = ov, hard = true, message = $"{Name(i)} blocks a doorway" }); break; }
                }
                foreach (var (wz, sill) in pr.windowZones)
                {
                    if (it.spec.height <= sill + 0.05) continue;
                    double ov = Geo.OverlapArea(ri, wz, ca, cb);
                    if (ov > AreaTol) { rep.violations.Add(new Violation { kind = "blocks_window", item = i, amount = ov, message = $"{Name(i)} stands in front of a window" }); break; }
                }
                if (!it.spec.IsMovable)
                foreach (var (x0, y0, x1, y1) in it.spec.ClearanceRects())
                {
                    var cz = ri.SubRect(x0, y0, x1, y1);
                    double blockedArea = cz.Area - Geo.IntersectionArea(pr.poly, cz.Corners());
                    for (int j = 0; j < n; j++)
                    {
                        if (j == i || !active[j] || pr.items[j].IsFloor) continue;
                        if (it.relations.Any(r => r.target == j) || pr.items[j].relations.Any(r => r.target == i)) continue;
                        blockedArea += Geo.OverlapArea(cz, pr.items[j].Rect(poses[j]), ca, cb);
                    }
                    if (blockedArea > 0.05 * cz.Area + AreaTol)
                    {
                        rep.violations.Add(new Violation { kind = "clearance", item = i, amount = blockedArea, message = $"Not enough space around {Name(i)}" });
                        break;
                    }
                }
                if (it.spec.againstWall && cost.WallTerm(it, poses[i]) > WallTol)
                    rep.violations.Add(new Violation { kind = "not_against_wall", item = i, message = $"{Name(i)} should stand against a wall" });

                foreach (var (rel, t) in it.relations)
                {
                    if (!active[t]) continue;
                    double v = cost.RelationTerm(rel, it, poses[i], pr.items[t], poses[t]);
                    if (v > 0.15) rep.violations.Add(new Violation { kind = "relation", item = i, other = t, amount = v, message = $"{Name(i)} is not {rel.type.Replace('_', ' ')} {Name(t)}" });
                }
            }

            // walkway checks, item by item
            if (pr.doorPoints.Count > 0)
            {
                var hardU = new bool[n]; var softU = new bool[n];
                cost.CountUnreachable(poses, active, w.agentRadiusHard, hardU);
                cost.CountUnreachable(poses, active, w.agentRadiusSoft, softU);
                for (int i = 0; i < n; i++)
                {
                    if (!active[i] || !pr.items[i].NeedsAccess) continue;
                    if (hardU[i])
                        // advice, not an error: the solver still avoids it, but a hand-placed layout is the user's choice
                        rep.violations.Add(new Violation { kind = "unreachable", item = i, hard = false, message = $"No walking path from the door to {Name(i)}" });
                    else if (softU[i])
                        rep.violations.Add(new Violation { kind = "narrow_walkway", item = i, message = $"Walkway to {Name(i)} is narrower than 0.9 m" });
                }
            }
            return rep;
        }
    }
}
