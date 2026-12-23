// ReStage core: layout problem for one room (room geometry, door/window zones, items to place, walkway grid).
using System;
using System.Collections.Generic;
using System.Linq;

namespace ReStage.Core
{
    public struct Pose
    {
        public double x, y, ang;
        public Pose(double x, double y, double ang) { this.x = x; this.y = y; this.ang = ang; }
        public Vec2 P => new Vec2(x, y);
        public Vec2 Front => new Vec2(-Math.Sin(ang), Math.Cos(ang));
        public override string ToString() => $"({x:0.00},{y:0.00},{Geo.Deg(ang):0}°)";
    }

    public class ProblemItem
    {
        public int index;
        public string role;
        public FurnitureSpec spec;
        public bool optional;
        public int priority;
        public List<(Relation rel, int target)> relations = new List<(Relation, int)>();
        public double hx => spec.width * 0.5;
        public double hy => spec.depth * 0.5;
        public bool IsFloor => spec.IsFloorLayer;
        public bool NeedsAccess => !spec.IsFloorLayer && !spec.IsMovable && spec.clearances.Count > 0;

        public OrientedRect Rect(in Pose p) => new OrientedRect(p.P, p.ang, hx, hy);
    }

    public class WallSeg
    {
        public int index;
        public Vec2 a, b, dir, nIn;
        public double len;
        public double FacingAngle => Math.Atan2(-nIn.x, nIn.y); // item angle whose front equals nIn
    }

    public class LayoutProblem
    {
        public Room room;
        public List<Vec2> poly;
        public List<WallSeg> walls = new List<WallSeg>();
        public List<OrientedRect> doorZones = new List<OrientedRect>();
        public List<(OrientedRect zone, double sill)> windowZones = new List<(OrientedRect, double)>();
        public List<OrientedRect> windowRects = new List<OrientedRect>(); // thin, along the wall, for accent-wall logic
        public List<ProblemItem> items = new List<ProblemItem>();
        public List<double> dominantAngles = new List<double>();
        public Vec2 bmin, bmax;

        // walkway grid
        public double cell = 0.1;
        public int nx, ny;
        public Vec2 gridOrigin;
        public bool[] inside;
        public float[] boundaryDist;
        public List<Vec2> doorPoints = new List<Vec2>(); // door centers on the wall + inward normal
        public List<Vec2> doorNormals = new List<Vec2>();

        public const double DoorWalkDepth = 0.9;
        public const double WindowZoneDepth = 0.45;

        public static LayoutProblem Build(Room room, IList<TemplateItem> template, Catalog catalog, double gridCell = 0.1)
        {
            var pr = new LayoutProblem { room = room, cell = gridCell };
            pr.poly = Geo.EnsureCCW(room.floorPolygon);
            Geo.Bounds(pr.poly, out pr.bmin, out pr.bmax);

            for (int i = 0; i < pr.poly.Count; i++)
            {
                Vec2 a = pr.poly[i], b = pr.poly[(i + 1) % pr.poly.Count];
                var d = (b - a).Normalized;
                pr.walls.Add(new WallSeg { index = i, a = a, b = b, dir = d, nIn = d.Perp, len = Vec2.Distance(a, b) });
            }

            // dominant orientations: the facing angle of each wall (deduplicated, modulo 90 degrees)
            foreach (var w in pr.walls.OrderByDescending(w => w.len))
            {
                double a = w.FacingAngle;
                for (int k = 0; k < 4; k++)
                {
                    double ak = Geo.WrapAngle(a + k * Math.PI / 2);
                    if (!pr.dominantAngles.Any(x => Math.Abs(Geo.WrapAngle(x - ak)) < Geo.Rad(4))) pr.dominantAngles.Add(ak);
                }
            }

            foreach (var o in room.openings)
            {
                if (o.wallIndex < 0 || o.wallIndex >= pr.walls.Count) continue;
                var w = pr.walls[o.wallIndex];
                double u0 = Math.Max(0, o.offset), u1 = Math.Min(w.len, o.offset + o.width);
                if (u1 <= u0) continue;
                Vec2 mid = w.a + w.dir * ((u0 + u1) * 0.5);
                double ang = Math.Atan2(w.dir.y, w.dir.x);
                if (o.IsPassage)
                {
                    bool swingsIn = o.kind == OpeningKind.Door && (o.swing == "in_left" || o.swing == "in_right");
                    double depth = Math.Max(DoorWalkDepth, swingsIn ? o.width : 0);
                    double margin = 0.05;
                    pr.doorZones.Add(new OrientedRect(mid + w.nIn * (depth * 0.5), ang, (u1 - u0) * 0.5 + margin, depth * 0.5));
                    pr.doorPoints.Add(mid);
                    pr.doorNormals.Add(w.nIn);
                }
                else
                {
                    pr.windowZones.Add((new OrientedRect(mid + w.nIn * (WindowZoneDepth * 0.5), ang, (u1 - u0) * 0.5, WindowZoneDepth * 0.5), o.sill));
                    pr.windowRects.Add(new OrientedRect(mid + w.nIn * 0.05, ang, (u1 - u0) * 0.5, 0.05));
                }
            }

            // items
            if (template != null)
            {
                foreach (var t in template)
                {
                    var spec = catalog.Get(t.asset);
                    if (spec == null) continue;
                    pr.items.Add(new ProblemItem { index = pr.items.Count, role = t.role, spec = spec, optional = t.optional, priority = t.priority });
                }
                for (int i = 0; i < pr.items.Count; i++)
                {
                    var t = template.First(x => x.role == pr.items[i].role);
                    foreach (var rel in t.relations)
                    {
                        int ti = pr.items.FindIndex(x => x.role == rel.target);
                        if (ti >= 0 && ti != i) pr.items[i].relations.Add((rel, ti));
                    }
                }
            }

            pr.BuildGrid();
            return pr;
        }

        /// <summary>Problem for validating/editing an existing placement list (e.g. after a user drag).</summary>
        public static LayoutProblem ForPlacements(Room room, IList<FurniturePlacement> placements, Catalog catalog, StylePreset style, out Pose[] poses)
        {
            var template = new List<TemplateItem>();
            var styleTemplate = style?.TemplateFor(room.type) ?? new List<TemplateItem>();
            var usedRoles = new HashSet<string>();
            foreach (var p in placements)
            {
                string role = p.role ?? p.asset;
                while (usedRoles.Contains(role)) role += "_";
                usedRoles.Add(role);
                var src = styleTemplate.FirstOrDefault(t => t.role == p.role);
                template.Add(new TemplateItem { role = role, asset = p.asset, relations = src?.relations ?? new List<Relation>() });
            }
            var pr = Build(room, template, catalog);
            // user-resized pieces: use scaled footprints for the rule checks
            int idx = 0;
            for (int i = 0; i < placements.Count && idx < pr.items.Count; i++)
            {
                if (catalog.Get(placements[i].asset) == null) continue;
                if (Math.Abs(placements[i].scale - 1.0) > 1e-4) pr.items[idx].spec = pr.items[idx].spec.Scaled(placements[i].scale);
                idx++;
            }
            poses = new Pose[pr.items.Count];
            int k = 0;
            for (int i = 0; i < placements.Count && k < poses.Length; i++)
            {
                if (catalog.Get(placements[i].asset) == null) continue;
                poses[k++] = new Pose(placements[i].x, placements[i].y, Geo.Rad(placements[i].rotDeg));
            }
            return pr;
        }

        void BuildGrid()
        {
            gridOrigin = bmin;
            nx = Math.Max(1, (int)Math.Ceiling((bmax.x - bmin.x) / cell));
            ny = Math.Max(1, (int)Math.Ceiling((bmax.y - bmin.y) / cell));
            inside = new bool[nx * ny];
            boundaryDist = new float[nx * ny];
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                {
                    var p = CellCenter(i, j);
                    int k = j * nx + i;
                    inside[k] = Geo.PointInPolygon(poly, p);
                    boundaryDist[k] = inside[k] ? (float)Geo.DistanceToBoundary(poly, p) : 0f;
                }
        }

        public Vec2 CellCenter(int i, int j) => new Vec2(gridOrigin.x + (i + 0.5) * cell, gridOrigin.y + (j + 0.5) * cell);

        public bool CellOf(Vec2 p, out int i, out int j)
        {
            i = (int)Math.Floor((p.x - gridOrigin.x) / cell);
            j = (int)Math.Floor((p.y - gridOrigin.y) / cell);
            return i >= 0 && j >= 0 && i < nx && j < ny;
        }

        public bool InsideRoom(Vec2 p) => Geo.PointInPolygon(poly, p);
    }
}
