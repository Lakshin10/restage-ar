// ReStage core test harness (runs outside Unity).
//   dotnet run -c Release -- --data ../../Assets/ReStage/Resources/ReStage --out ./out
// Writes: out/solved_apartment.json (all room x style designs), out/e2_layout_validity.csv, out/e3_solver_time.csv
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using ReStage.Core;

static class Program
{
    static int failures = 0;

    static void Check(bool cond, string what)
    {
        Console.WriteLine((cond ? "  PASS  " : "  FAIL  ") + what);
        if (!cond) failures++;
    }

    static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        string data = Arg(args, "--data", "../../Assets/ReStage/Resources/ReStage");
        string outDir = Arg(args, "--out", "./out");
        int seeds = int.Parse(Arg(args, "--seeds", "5"));
        int randomN = int.Parse(Arg(args, "--random", "200"));
        Directory.CreateDirectory(outDir);

        var apt = Apartment.FromJson(File.ReadAllText(Path.Combine(data, "demo_apartment.json")));
        var cat = Catalog.FromJson(File.ReadAllText(Path.Combine(data, "catalog.json")), File.ReadAllText(Path.Combine(data, "styles.json")));

        Console.WriteLine("== Unit checks");
        UnitChecks(apt, cat);

        Console.WriteLine("\n== Design generation (all rooms x styles, parallel)");
        var sw = Stopwatch.StartNew();
        var results = DesignGenerator.GenerateAll(apt, cat, new SolverSettings { seed = 1 });
        double wall = sw.Elapsed.TotalMilliseconds;
        foreach (var r in results)
        {
            var L = r.layout;
            Console.WriteLine($"  {r.roomId,-8} {r.styleId,-13} {r.millis,7:0} ms  items {L?.active.Count(a => a) ?? 0,2}  cost {L?.cost ?? 0,7:0.00}  hardOK {L?.hardSatisfied}  " +
                              $"violations: hard {r.report.HardCount} soft {r.report.violations.Count - r.report.HardCount}  dropped [{string.Join(",", r.design.dropped)}]");
            foreach (var v in r.report.violations) Console.WriteLine("        - " + v.kind + ": " + v.message);
        }
        Console.WriteLine($"  wall-clock for all {results.Count} jobs: {wall:0} ms");
        Check(results.All(r => r.layout == null || r.layout.hardSatisfied), "every room x style satisfies the hard constraints");
        File.WriteAllText(Path.Combine(outDir, "solved_apartment.json"), apt.ToJson());

        // round trip of the solved apartment
        var apt2 = Apartment.FromJson(apt.ToJson());
        Check(apt2.rooms.Sum(r => r.designs.Values.Sum(d => d.furniture.Count)) == apt.rooms.Sum(r => r.designs.Values.Sum(d => d.furniture.Count)),
              "solved apartment.json round-trips (furniture count)");

        Console.WriteLine($"\n== E2: layout validity, solver ({seeds} seeds) vs random placement ({randomN} samples)");
        var csv = new List<string> { "room,style,method,run,overlaps,outside_room,blocks_door,blocks_window,clearance,not_against_wall,relation,unreachable,narrow_walkway,hard_total,ms" };
        var timeCsv = new List<string> { "room,style,seed,items,iterations,ms" };
        foreach (var room in apt.rooms)
            foreach (var style in cat.styles)
            {
                var template = style.TemplateFor(room.type);
                for (int sd = 0; sd < seeds; sd++)
                {
                    var pr = LayoutProblem.Build(room, template, cat);
                    var t = Stopwatch.StartNew();
                    var res = new LayoutSolver(pr, new SolverSettings { seed = 1000 + sd }).Solve();
                    double ms = t.Elapsed.TotalMilliseconds;
                    var rep = LayoutValidator.Validate(pr, res.poses, res.active);
                    csv.Add(Row(room.id, style.id, "solver", sd, rep, ms));
                    timeCsv.Add($"{room.id},{style.id},{sd},{res.active.Count(a => a)},{res.iterations},{ms:0.0}");
                }
                for (int k = 0; k < randomN; k++)
                {
                    var pr = LayoutProblem.Build(room, template, cat);
                    var res = LayoutSolver.RandomBaseline(pr, 5000 + k);
                    var rep = LayoutValidator.Validate(pr, res.poses, res.active);
                    csv.Add(Row(room.id, style.id, "random", k, rep, 0));
                }
            }
        File.WriteAllLines(Path.Combine(outDir, "e2_layout_validity.csv"), csv);
        File.WriteAllLines(Path.Combine(outDir, "e3_solver_time.csv"), timeCsv);
        Summarize(csv);

        Console.WriteLine(failures == 0 ? "\nALL CHECKS PASSED" : $"\n{failures} CHECK(S) FAILED");
        return failures == 0 ? 0 : 1;
    }

    static string Row(string room, string style, string method, int run, ValidationReport rep, double ms)
    {
        string[] kinds = { "overlap", "outside_room", "blocks_door", "blocks_window", "clearance", "not_against_wall", "relation", "unreachable", "narrow_walkway" };
        return $"{room},{style},{method},{run}," + string.Join(",", kinds.Select(k => rep.Count(k))) + $",{rep.HardCount},{ms:0.0}";
    }

    static void Summarize(List<string> csv)
    {
        var header = csv[0].Split(',');
        var rows = csv.Skip(1).Select(l => l.Split(',')).ToList();
        foreach (var method in new[] { "solver", "random" })
        {
            var m = rows.Where(r => r[2] == method).ToList();
            Console.Write($"  {method,-7} n={m.Count,4}  mean per layout:");
            for (int c = 4; c < header.Length - 1; c++)
                Console.Write($"  {header[c]} {m.Average(r => double.Parse(r[c])):0.00}");
            Console.WriteLine($"  | layouts with 0 hard violations: {100.0 * m.Count(r => r[13] == "0") / m.Count:0.0}%");
        }
        var times = rows.Where(r => r[2] == "solver").Select(r => double.Parse(r[14])).OrderBy(x => x).ToList();
        Console.WriteLine($"  solver time per room: median {times[times.Count / 2]:0} ms, max {times.Last():0} ms");
    }

    static void UnitChecks(Apartment apt, Catalog cat)
    {
        var living = apt.GetRoom("living");
        double triArea = 0;
        var tris = Geo.Triangulate(living.floorPolygon);
        for (int i = 0; i < tris.Count; i += 3)
            triArea += Math.Abs(Vec2.Cross(living.floorPolygon[tris[i + 1]] - living.floorPolygon[tris[i]], living.floorPolygon[tris[i + 2]] - living.floorPolygon[tris[i]])) * 0.5;
        Check(Math.Abs(triArea - living.Area) < 1e-6 && tris.Count == 3 * (living.floorPolygon.Count - 2), $"L-shaped floor triangulates ({tris.Count / 3} tris, area {triArea:0.00} = {living.Area:0.00} m^2)");

        var pieces = WallGeometry.Pieces(living, 0);
        double solid = pieces.Sum(p => p.Area);
        double expected = living.WallLength(0) * living.ceilingHeight - 1.6 * 1.3;
        Check(Math.Abs(solid - expected) < 1e-6, $"wall with window splits into {pieces.Count} pieces, solid area {solid:0.00} m^2");
        var doorPieces = WallGeometry.Pieces(living, 1);
        Check(Math.Abs(doorPieces.Sum(p => p.Area) - (living.WallLength(1) * 2.7 - 0.9 * 2.1)) < 1e-6, $"wall with door splits into {doorPieces.Count} pieces");

        // clockwise input gets normalised and openings remapped to the same physical spot
        var cw = Apartment.FromJson("{\"rooms\":[{\"id\":\"r\",\"floor_polygon\":[[0,0],[0,3],[4,3],[4,0]],\"openings\":[{\"kind\":\"door\",\"wall_index\":1,\"offset\":1.0,\"width\":0.9}]}]}").rooms[0];
        Vec2 doorStart = WallGeometry.PointOnWall(cw, cw.openings[0].wallIndex, cw.openings[0].offset);
        Vec2 doorEnd = WallGeometry.PointOnWall(cw, cw.openings[0].wallIndex, cw.openings[0].offset + 0.9);
        bool samePlace = Math.Abs(doorStart.y - 3) < 1e-9 && Math.Abs(doorEnd.y - 3) < 1e-9 &&
                         Math.Abs(Math.Min(doorStart.x, doorEnd.x) - 1.0) < 1e-9 && Math.Abs(Math.Max(doorStart.x, doorEnd.x) - 1.9) < 1e-9;
        Check(Geo.SignedArea(cw.floorPolygon) > 0 && samePlace, $"CW polygon normalised to CCW, door still at x 1.0-1.9 on y=3 ({doorStart} -> {doorEnd})");

        // overlap area
        var a = new OrientedRect(new Vec2(0, 0), 0, 1, 1);
        var b = new OrientedRect(new Vec2(1, 1), 0, 1, 1);
        var c45 = new OrientedRect(new Vec2(0, 0), Math.PI / 4, 1, 1);
        Check(Math.Abs(Geo.OverlapArea(a, b, new Vec2[4], new Vec2[4]) - 1.0) < 1e-9, "axis-aligned overlap area = 1");
        Check(Math.Abs(Geo.OverlapArea(a, c45, new Vec2[4], new Vec2[4]) - 8 * (Math.Sqrt(2) - 1)) < 1e-6, "45-degree overlap area = 8(sqrt2-1)");

        // JSON parse of draft schema
        string draft = "{\"units\":\"meters\",\"rooms\":[{\"id\":\"living\",\"type\":\"living_room\",\"floor_polygon\":[[0,0],[4.2,0],[4.2,3.6],[0,3.6]],\"ceiling_height\":2.7," +
                       "\"openings\":[{\"kind\":\"door\",\"wall_index\":0,\"offset\":0.4,\"width\":0.9,\"height\":2.1,\"swing\":\"in_left\"}]," +
                       "\"design\":{\"style\":\"scandinavian\",\"wall_materials\":[\"paint:#E8E2D6\"],\"floor_material\":\"oak_light\",\"furniture\":[{\"asset\":\"sofa_3seat_01\",\"pos\":[2.1,0.5],\"rot_deg\":0}]}}]," +
                       "\"anchors\":{\"origin_room\":\"living\",\"alignment\":\"corner_taps\"}}";
        var d = Apartment.FromJson(draft);
        Check(d.rooms[0].designs.ContainsKey("scandinavian") && d.rooms[0].designs["scandinavian"].furniture[0].x == 2.1, "draft apartment.json schema from the proposal parses");
        Check(cat.items.Count >= 30 && cat.styles.Count == 3, $"catalog: {cat.items.Count} items, {cat.styles.Count} styles");
        foreach (var st in cat.styles)
            foreach (var kv in st.roomTemplates)
                foreach (var ti in kv.Value)
                    if (cat.Get(ti.asset) == null) Check(false, $"style {st.id}/{kv.Key}: unknown asset {ti.asset}");
    }

    static string Arg(string[] args, string name, string def)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : def;
    }
}
