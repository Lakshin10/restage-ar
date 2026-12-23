// ReStage core: design generation for every room x style (precomputed so live style switching only swaps cached layouts).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace ReStage.Core
{
    public class DesignJobResult
    {
        public string roomId, styleId;
        public RoomDesign design;
        public LayoutResult layout;
        public LayoutProblem problem;
        public ValidationReport report;
        public double millis;
    }

    public static class DesignGenerator
    {
        /// <summary>Builds the design for one room in one style (wall materials, floor, furniture layout).</summary>
        public static DesignJobResult Generate(Room room, StylePreset style, Catalog catalog, SolverSettings settings = null)
        {
            var sw = Stopwatch.StartNew();
            settings = settings ?? new SolverSettings();
            var template = style.TemplateFor(room.type);
            var problem = LayoutProblem.Build(room, template, catalog, settings.gridCell);

            LayoutResult layout = null;
            if (problem.items.Count > 0)
            {
                // seed depends on room and style so results are reproducible but differ between rooms
                var s = new SolverSettings
                {
                    seed = settings.seed ^ StableHash(room.id + "/" + style.id),
                    iterationsPerItem = settings.iterationsPerItem,
                    greedyCandidates = settings.greedyCandidates,
                    restarts = settings.restarts,
                    gridCell = settings.gridCell,
                    weights = settings.weights,
                };
                layout = new LayoutSolver(problem, s).Solve();
            }

            var design = new RoomDesign
            {
                style = style.id,
                floorMaterial = style.FloorFor(room.type),
                furniture = layout != null ? layout.ToPlacements(problem) : new List<FurniturePlacement>(),
                dropped = layout?.droppedRoles ?? new List<string>(),
            };

            string basePaint = "paint:" + style.wallPaint;
            for (int i = 0; i < room.WallCount; i++) design.wallMaterials.Add(basePaint);
            int accent = AccentWall(room, problem, layout);
            if (accent >= 0 && !string.IsNullOrEmpty(style.accentWall)) design.wallMaterials[accent] = style.accentWall;

            var report = layout != null ? LayoutValidator.Validate(problem, layout.poses, layout.active, settings.weights) : new ValidationReport();
            return new DesignJobResult { roomId = room.id, styleId = style.id, design = design, layout = layout, problem = problem, report = report, millis = sw.Elapsed.TotalMilliseconds };
        }

        /// <summary>The wall behind the room's main anchor piece (sofa, bed, desk...); falls back to the longest wall without windows.</summary>
        static int AccentWall(Room room, LayoutProblem pr, LayoutResult layout)
        {
            if (layout != null)
            {
                int anchor = -1;
                for (int i = 0; i < pr.items.Count; i++)
                {
                    if (!layout.active[i] || !pr.items[i].spec.anchor || !pr.items[i].spec.againstWall) continue;
                    if (anchor < 0 || pr.items[i].spec.width * pr.items[i].spec.depth > pr.items[anchor].spec.width * pr.items[anchor].spec.depth) anchor = i;
                }
                if (anchor >= 0)
                {
                    var p = layout.poses[anchor];
                    var back = p.P - p.Front * pr.items[anchor].hy;
                    return WallGeometry.NearestWall(room, back, out _, out _);
                }
            }
            int best = -1; double bl = 0;
            for (int i = 0; i < room.WallCount; i++)
            {
                if (room.openings.Any(o => o.wallIndex == i)) continue;
                if (room.WallLength(i) > bl) { bl = room.WallLength(i); best = i; }
            }
            return best;
        }

        /// <summary>Generates all room x style designs in parallel and stores them in room.designs.</summary>
        public static List<DesignJobResult> GenerateAll(Apartment apt, Catalog catalog, SolverSettings settings = null, bool parallel = true)
        {
            var jobs = new List<(Room room, StylePreset style)>();
            foreach (var r in apt.rooms) foreach (var s in catalog.styles) jobs.Add((r, s));
            var results = new DesignJobResult[jobs.Count];
            if (parallel)
                Parallel.For(0, jobs.Count, k => results[k] = Generate(jobs[k].room, jobs[k].style, catalog, settings));
            else
                for (int k = 0; k < jobs.Count; k++) results[k] = Generate(jobs[k].room, jobs[k].style, catalog, settings);

            foreach (var res in results) apt.GetRoom(res.roomId).designs[res.styleId] = res.design;
            if (apt.activeStyle == null || catalog.Style(apt.activeStyle) == null) apt.activeStyle = catalog.styles.FirstOrDefault()?.id;
            return results.ToList();
        }

        public static int StableHash(string s)
        {
            unchecked
            {
                int h = (int)2166136261;
                foreach (char c in s) { h ^= c; h *= 16777619; }
                return h & 0x7fffffff;
            }
        }
    }
}
