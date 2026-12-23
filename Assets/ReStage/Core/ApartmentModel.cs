// ReStage core: the apartment.json data model.
// Plan coordinates are in meters in a single apartment frame shared by all rooms.
// Floor polygons are stored CCW; wall i runs from floor_polygon[i] to floor_polygon[i+1] and the room interior is on its left.
using System;
using System.Collections.Generic;
using System.Linq;

namespace ReStage.Core
{
    public enum OpeningKind { Door, Window, Opening }

    public class Opening
    {
        public OpeningKind kind = OpeningKind.Door;
        public int wallIndex;
        /// <summary>Distance in meters from the wall's start vertex to the near edge of the opening.</summary>
        public double offset;
        public double width = 0.9;
        public double height = 2.1;
        /// <summary>Windows only: height of the bottom edge above the floor.</summary>
        public double sill = 0.0;
        /// <summary>Doors: in_left, in_right, out, none.</summary>
        public string swing = "in_left";
        public string connectsTo;

        public bool IsPassage => kind != OpeningKind.Window;
        public double Bottom => kind == OpeningKind.Window ? sill : 0.0;
        public double Top => Bottom + height;
    }

    public class FurniturePlacement
    {
        public string asset;
        public string role;
        public double x, y;
        /// <summary>Counter-clockwise rotation in the plan, degrees. 0 means the item's front faces +y.</summary>
        public double rotDeg;
        /// <summary>User size adjustment (pinch / Bigger / Smaller), 1 = catalog size.</summary>
        public double scale = 1.0;

        public FurniturePlacement Clone() => (FurniturePlacement)MemberwiseClone();
    }

    public class RoomDesign
    {
        public string style;
        /// <summary>One entry per wall, e.g. "paint:#E8E2D6", "wallpaper:linen", "brick:#9A5B45".</summary>
        public List<string> wallMaterials = new List<string>();
        public string floorMaterial = "oak_light";
        public List<FurniturePlacement> furniture = new List<FurniturePlacement>();
        /// <summary>Items the solver had to leave out to keep hard constraints satisfied.</summary>
        public List<string> dropped = new List<string>();

        public RoomDesign Clone()
        {
            return new RoomDesign
            {
                style = style,
                wallMaterials = new List<string>(wallMaterials),
                floorMaterial = floorMaterial,
                furniture = furniture.Select(f => f.Clone()).ToList(),
                dropped = new List<string>(dropped)
            };
        }
    }

    public class Room
    {
        public string id = "room";
        public string type = "living_room";
        public string name;
        public List<Vec2> floorPolygon = new List<Vec2>();
        public double ceilingHeight = 2.6;
        public List<Opening> openings = new List<Opening>();
        /// <summary>Designs per style id (precomputed). activeStyle picks one.</summary>
        public Dictionary<string, RoomDesign> designs = new Dictionary<string, RoomDesign>();

        public int WallCount => floorPolygon.Count;
        public Vec2 WallStart(int i) => floorPolygon[i];
        public Vec2 WallEnd(int i) => floorPolygon[(i + 1) % floorPolygon.Count];
        public double WallLength(int i) => Vec2.Distance(WallStart(i), WallEnd(i));
        public Vec2 WallDir(int i) => (WallEnd(i) - WallStart(i)).Normalized;
        /// <summary>Unit normal pointing into the room (left of the wall direction for a CCW polygon).</summary>
        public Vec2 WallInwardNormal(int i) => WallDir(i).Perp;
        public double Area => Geo.Area(floorPolygon);
        public bool Contains(Vec2 p) => Geo.PointInPolygon(floorPolygon, p);

        public void Normalize()
        {
            if (Geo.SignedArea(floorPolygon) < 0)
            {
                // Reversing the vertex order changes wall indices and offsets; remap openings.
                int n = floorPolygon.Count;
                var lengths = Enumerable.Range(0, n).Select(WallLength).ToArray();
                floorPolygon.Reverse();
                // old wall i (v_i -> v_i+1) becomes new wall (n-2-i) mod n, traversed in the opposite direction
                foreach (var o in openings)
                {
                    int newIdx = ((n - 2 - o.wallIndex) % n + n) % n;
                    double len = lengths[o.wallIndex];
                    o.offset = len - o.offset - o.width;
                    o.wallIndex = newIdx;
                    if (o.swing == "in_left") o.swing = "in_right"; else if (o.swing == "in_right") o.swing = "in_left";
                }
            }
        }
    }

    public class Apartment
    {
        public int version = 1;
        public string name = "Apartment";
        public string units = "meters";
        public List<Room> rooms = new List<Room>();
        public string activeStyle;
        public string originRoom;
        public string alignment = "corner_taps";
        /// <summary>Index of the origin room's corner used as the first alignment tap (the second tap is the next corner).</summary>
        public int originCorner = 0;
        /// <summary>Second alignment corner (by default the next corner of the origin room).</summary>
        public int originNextCorner = -1;

        public int AlignCornerB(Room origin) => originNextCorner >= 0 ? originNextCorner : (originCorner + 1) % Math.Max(1, origin.WallCount);

        public Room GetRoom(string id) => rooms.FirstOrDefault(r => r.id == id);

        public Room RoomAt(Vec2 p) => rooms.FirstOrDefault(r => r.Contains(p));

        public IEnumerable<string> AllStyles() => rooms.SelectMany(r => r.designs.Keys).Distinct();

        // ------------------------------------------------------------------ JSON
        public static Apartment FromJson(string json)
        {
            var root = MiniJson.Obj(MiniJson.Parse(json)) ?? throw new FormatException("apartment.json: root must be an object");
            var a = new Apartment
            {
                version = MiniJson.Int(root, "version", 1),
                name = MiniJson.Str(root, "name", "Apartment"),
                units = MiniJson.Str(root, "units", "meters"),
                activeStyle = MiniJson.Str(root, "active_style"),
            };
            double unitScale = a.units == "centimeters" ? 0.01 : a.units == "millimeters" ? 0.001 : a.units == "feet" ? 0.3048 : 1.0;

            foreach (var ro in MiniJson.Arr(MiniJson.Get(root, "rooms")) ?? new List<object>())
            {
                var rd = MiniJson.Obj(ro);
                if (rd == null) continue;
                var room = new Room
                {
                    id = MiniJson.Str(rd, "id", "room" + a.rooms.Count),
                    type = MiniJson.Str(rd, "type", "living_room"),
                    name = MiniJson.Str(rd, "name"),
                    ceilingHeight = MiniJson.Num(rd, "ceiling_height", 2.6) * unitScale,
                };
                foreach (var p in MiniJson.Arr(MiniJson.Get(rd, "floor_polygon")) ?? new List<object>())
                {
                    var xy = MiniJson.NumArray(p);
                    if (xy != null && xy.Length >= 2) room.floorPolygon.Add(new Vec2(xy[0] * unitScale, xy[1] * unitScale));
                }
                foreach (var oo in MiniJson.Arr(MiniJson.Get(rd, "openings")) ?? new List<object>())
                {
                    var od = MiniJson.Obj(oo);
                    if (od == null) continue;
                    var kind = ParseKind(MiniJson.Str(od, "kind", "door"));
                    room.openings.Add(new Opening
                    {
                        kind = kind,
                        wallIndex = MiniJson.Int(od, "wall_index"),
                        offset = MiniJson.Num(od, "offset") * unitScale,
                        width = MiniJson.Num(od, "width", 0.9) * unitScale,
                        height = MiniJson.Num(od, "height", kind == OpeningKind.Window ? 1.2 : 2.1) * unitScale,
                        sill = MiniJson.Num(od, "sill", kind == OpeningKind.Window ? 0.9 : 0) * unitScale,
                        swing = MiniJson.Str(od, "swing", kind == OpeningKind.Door ? "in_left" : "none"),
                        connectsTo = MiniJson.Str(od, "connects_to"),
                    });
                }
                // draft schema: single "design"; full schema: "designs" keyed by style
                var single = MiniJson.Obj(MiniJson.Get(rd, "design"));
                if (single != null) { var d = ParseDesign(single, unitScale); room.designs[d.style ?? "custom"] = d; }
                var many = MiniJson.Obj(MiniJson.Get(rd, "designs"));
                if (many != null)
                    foreach (var kv in many)
                    {
                        var d = ParseDesign(MiniJson.Obj(kv.Value), unitScale);
                        d.style = kv.Key;
                        room.designs[kv.Key] = d;
                    }
                room.Normalize();
                a.rooms.Add(room);
            }

            var anchors = MiniJson.Obj(MiniJson.Get(root, "anchors"));
            a.originRoom = MiniJson.Str(anchors, "origin_room", a.rooms.Count > 0 ? a.rooms[0].id : null);
            a.alignment = MiniJson.Str(anchors, "alignment", "corner_taps");
            a.originCorner = MiniJson.Int(anchors, "origin_corner", 0);
            a.originNextCorner = MiniJson.Int(anchors, "origin_next_corner", -1);
            if (a.activeStyle == null) a.activeStyle = a.AllStyles().FirstOrDefault();
            return a;
        }

        static OpeningKind ParseKind(string s)
        {
            switch (s) { case "window": return OpeningKind.Window; case "opening": return OpeningKind.Opening; default: return OpeningKind.Door; }
        }

        static RoomDesign ParseDesign(Dictionary<string, object> d, double unitScale)
        {
            var rd = new RoomDesign
            {
                style = MiniJson.Str(d, "style"),
                wallMaterials = MiniJson.StrList(MiniJson.Get(d, "wall_materials")),
                floorMaterial = MiniJson.Str(d, "floor_material", "oak_light"),
                dropped = MiniJson.StrList(MiniJson.Get(d, "dropped")),
            };
            foreach (var fo in MiniJson.Arr(MiniJson.Get(d, "furniture")) ?? new List<object>())
            {
                var fd = MiniJson.Obj(fo);
                if (fd == null) continue;
                var pos = MiniJson.NumArray(MiniJson.Get(fd, "pos")) ?? new double[] { 0, 0 };
                rd.furniture.Add(new FurniturePlacement
                {
                    asset = MiniJson.Str(fd, "asset"),
                    role = MiniJson.Str(fd, "role"),
                    x = pos[0] * unitScale,
                    y = (pos.Length > 1 ? pos[1] : 0) * unitScale,
                    rotDeg = MiniJson.Num(fd, "rot_deg"),
                    scale = MiniJson.Num(fd, "scale", 1.0),
                });
            }
            return rd;
        }

        public string ToJson(bool pretty = true)
        {
            var root = new Dictionary<string, object>
            {
                ["version"] = version,
                ["name"] = name,
                ["units"] = "meters",
                ["active_style"] = activeStyle,
            };
            var rooms_ = new List<object>();
            foreach (var r in rooms)
            {
                var rd = new Dictionary<string, object>
                {
                    ["id"] = r.id,
                    ["type"] = r.type,
                };
                if (!string.IsNullOrEmpty(r.name)) rd["name"] = r.name;
                rd["floor_polygon"] = r.floorPolygon.Select(p => (object)new List<object> { p.x, p.y }).ToList();
                rd["ceiling_height"] = r.ceilingHeight;
                rd["openings"] = r.openings.Select(o =>
                {
                    var od = new Dictionary<string, object>
                    {
                        ["kind"] = o.kind.ToString().ToLowerInvariant(),
                        ["wall_index"] = o.wallIndex,
                        ["offset"] = o.offset,
                        ["width"] = o.width,
                        ["height"] = o.height,
                    };
                    if (o.kind == OpeningKind.Window) od["sill"] = o.sill;
                    if (o.kind == OpeningKind.Door) od["swing"] = o.swing;
                    if (!string.IsNullOrEmpty(o.connectsTo)) od["connects_to"] = o.connectsTo;
                    return (object)od;
                }).ToList();
                if (r.designs.Count > 0)
                {
                    var ds = new Dictionary<string, object>();
                    foreach (var kv in r.designs)
                    {
                        var d = kv.Value;
                        var dd = new Dictionary<string, object>
                        {
                            ["wall_materials"] = d.wallMaterials.Cast<object>().ToList(),
                            ["floor_material"] = d.floorMaterial,
                            ["furniture"] = d.furniture.Select(f =>
                            {
                                var fd = new Dictionary<string, object> { ["asset"] = f.asset };
                                if (!string.IsNullOrEmpty(f.role)) fd["role"] = f.role;
                                fd["pos"] = new List<object> { f.x, f.y };
                                fd["rot_deg"] = f.rotDeg;
                                if (Math.Abs(f.scale - 1.0) > 1e-4) fd["scale"] = f.scale;
                                return (object)fd;
                            }).ToList(),
                        };
                        if (d.dropped.Count > 0) dd["dropped"] = d.dropped.Cast<object>().ToList();
                        ds[kv.Key] = dd;
                    }
                    rd["designs"] = ds;
                }
                rooms_.Add(rd);
            }
            root["rooms"] = rooms_;
            root["anchors"] = new Dictionary<string, object>
            {
                ["origin_room"] = originRoom ?? (rooms.Count > 0 ? rooms[0].id : null),
                ["origin_corner"] = originCorner,
                ["origin_next_corner"] = originNextCorner,
                ["alignment"] = alignment,
            };
            return MiniJson.Serialize(root, pretty);
        }
    }
}