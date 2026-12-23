// ReStage core: furniture catalog and style presets (loaded from catalog.json and styles.json).
using System;
using System.Collections.Generic;
using System.Linq;

namespace ReStage.Core
{
    /// <summary>A clearance zone attached to one side of an item, e.g. the walking space in front of a sofa.</summary>
    public class Clearance
    {
        public string side = "front";   // front, back, left, right
        public double depth = 0.6;
    }

    public class FurnitureSpec
    {
        public string id;
        public string name;
        public string category;
        /// <summary>Width (local x), depth (local y, front = +y), height, in meters.</summary>
        public double width, depth, height;
        public bool againstWall;
        public bool anchor;
        /// <summary>"floor" items (rugs) do not collide with furniture and do not block walking paths.</summary>
        public string layer = "object";
        public List<Clearance> clearances = new List<Clearance>();
        /// <summary>Path to a GLB/prefab, relative to the furniture library. Empty: a placeholder box is used.</summary>
        public string model;
        /// <summary>Placeholder color, "#RRGGBB".</summary>
        public string color = "#B0A99F";
        /// <summary>Rotation (degrees about up) that turns the model so its front faces +Z.</summary>
        public double modelRotDeg;
        /// <summary>"stretch" scales the model per axis to exactly match size; "uniform" keeps proportions (fits inside size).</summary>
        public string modelFit = "stretch";

        public bool IsFloorLayer => layer == "floor";

        static readonly HashSet<string> s_Movable = new HashSet<string> { "dining_chair", "desk_chair", "lamp", "plant", "rug" };

        /// <summary>Light pieces people move by hand (chairs, lamps, plants, poufs, rugs): no walk-access or
        /// clearance warnings for them, because in real life you just pull them out.</summary>
        public bool IsMovable => s_Movable.Contains(category) || (id != null && id.Contains("pouf"));

        /// <summary>Copy with all dimensions and clearances scaled (used for user-resized pieces).</summary>
        public FurnitureSpec Scaled(double s)
        {
            var c = (FurnitureSpec)MemberwiseClone();
            c.width *= s; c.depth *= s; c.height *= s;
            c.clearances = clearances.Select(x => new Clearance { side = x.side, depth = x.depth }).ToList();
            return c;
        }

        /// <summary>Clearance rectangles in the item's local frame (x0, y0, x1, y1).</summary>
        public IEnumerable<(double x0, double y0, double x1, double y1)> ClearanceRects()
        {
            double hx = width * 0.5, hy = depth * 0.5;
            foreach (var c in clearances)
            {
                switch (c.side)
                {
                    case "front": yield return (-hx, hy, hx, hy + c.depth); break;
                    case "back": yield return (-hx, -hy - c.depth, hx, -hy); break;
                    case "left": yield return (-hx - c.depth, -hy, -hx, hy); break;
                    case "right": yield return (hx, -hy, hx + c.depth, hy); break;
                }
            }
        }
    }

    /// <summary>Pairwise design relation between two items of a room template, by role.</summary>
    public class Relation
    {
        /// <summary>in_front_of, facing, beside, around, near, under</summary>
        public string type;
        public string target;
        public double min, max;
        /// <summary>beside: any, left, right</summary>
        public string side = "any";
        public double weight = 1.0;
    }

    public class TemplateItem
    {
        public string role;
        public string asset;
        /// <summary>Optional items may be dropped when the room is too small.</summary>
        public bool optional;
        /// <summary>Higher priority items are kept first when items must be dropped.</summary>
        public int priority = 5;
        public List<Relation> relations = new List<Relation>();
    }

    public class StylePreset
    {
        public string id;
        public string name;
        public string wallPaint = "#EDE8DF";
        /// <summary>Material for the accent wall (the wall behind the sofa or bed), e.g. "paint:#9DB2A6" or "brick:#9A5B45".</summary>
        public string accentWall;
        public Dictionary<string, string> floorByRoomType = new Dictionary<string, string>();
        public string defaultFloor = "oak_light";
        public Dictionary<string, List<TemplateItem>> roomTemplates = new Dictionary<string, List<TemplateItem>>();

        public string FloorFor(string roomType) => floorByRoomType.TryGetValue(roomType, out var f) ? f : defaultFloor;
        public List<TemplateItem> TemplateFor(string roomType) =>
            roomTemplates.TryGetValue(roomType, out var t) ? t : new List<TemplateItem>();
    }

    public class Catalog
    {
        public Dictionary<string, FurnitureSpec> items = new Dictionary<string, FurnitureSpec>();
        public List<StylePreset> styles = new List<StylePreset>();

        public FurnitureSpec Get(string id) => id != null && items.TryGetValue(id, out var s) ? s : null;
        public StylePreset Style(string id) => styles.FirstOrDefault(s => s.id == id);

        public static Catalog FromJson(string catalogJson, string stylesJson)
        {
            var cat = new Catalog();
            var root = MiniJson.Obj(MiniJson.Parse(catalogJson));
            foreach (var io in MiniJson.Arr(MiniJson.Get(root, "items")) ?? new List<object>())
            {
                var d = MiniJson.Obj(io);
                if (d == null) continue;
                var size = MiniJson.NumArray(MiniJson.Get(d, "size")) ?? new double[] { 0.5, 0.5, 0.5 };
                var spec = new FurnitureSpec
                {
                    id = MiniJson.Str(d, "id"),
                    name = MiniJson.Str(d, "name"),
                    category = MiniJson.Str(d, "category", "misc"),
                    width = size[0], depth = size.Length > 1 ? size[1] : size[0], height = size.Length > 2 ? size[2] : 0.8,
                    againstWall = MiniJson.Bool(d, "against_wall"),
                    anchor = MiniJson.Bool(d, "anchor"),
                    layer = MiniJson.Str(d, "layer", "object"),
                    model = MiniJson.Str(d, "model"),
                    color = MiniJson.Str(d, "color", "#B0A99F"),
                    modelRotDeg = MiniJson.Num(d, "model_rot_deg"),
                    modelFit = MiniJson.Str(d, "model_fit", "stretch"),
                };
                spec.name = spec.name ?? spec.id;
                foreach (var co in MiniJson.Arr(MiniJson.Get(d, "clearance")) ?? new List<object>())
                {
                    var cd = MiniJson.Obj(co);
                    if (cd != null) spec.clearances.Add(new Clearance { side = MiniJson.Str(cd, "side", "front"), depth = MiniJson.Num(cd, "depth", 0.6) });
                }
                if (spec.id != null) cat.items[spec.id] = spec;
            }

            var sroot = MiniJson.Obj(MiniJson.Parse(stylesJson));
            foreach (var so in MiniJson.Arr(MiniJson.Get(sroot, "styles")) ?? new List<object>())
            {
                var d = MiniJson.Obj(so);
                if (d == null) continue;
                var st = new StylePreset
                {
                    id = MiniJson.Str(d, "id"),
                    name = MiniJson.Str(d, "name"),
                    wallPaint = MiniJson.Str(d, "wall_paint", "#EDE8DF"),
                    accentWall = MiniJson.Str(d, "accent_wall"),
                    defaultFloor = MiniJson.Str(d, "default_floor", "oak_light"),
                };
                st.name = st.name ?? st.id;
                var floors = MiniJson.Obj(MiniJson.Get(d, "floors"));
                if (floors != null) foreach (var kv in floors) if (kv.Value is string s) st.floorByRoomType[kv.Key] = s;
                var rooms = MiniJson.Obj(MiniJson.Get(d, "rooms"));
                if (rooms != null)
                    foreach (var kv in rooms)
                    {
                        var list = new List<TemplateItem>();
                        foreach (var to in MiniJson.Arr(kv.Value) ?? new List<object>())
                        {
                            var td = MiniJson.Obj(to);
                            if (td == null) continue;
                            var ti = new TemplateItem
                            {
                                role = MiniJson.Str(td, "role"),
                                asset = MiniJson.Str(td, "asset"),
                                optional = MiniJson.Bool(td, "optional"),
                                priority = MiniJson.Int(td, "priority", 5),
                            };
                            ti.role = ti.role ?? ti.asset;
                            foreach (var ro in MiniJson.Arr(MiniJson.Get(td, "relations")) ?? new List<object>())
                            {
                                var rd = MiniJson.Obj(ro);
                                if (rd == null) continue;
                                ti.relations.Add(new Relation
                                {
                                    type = MiniJson.Str(rd, "type", "near"),
                                    target = MiniJson.Str(rd, "target"),
                                    min = MiniJson.Num(rd, "min", 0),
                                    max = MiniJson.Num(rd, "max", 1),
                                    side = MiniJson.Str(rd, "side", "any"),
                                    weight = MiniJson.Num(rd, "weight", 1),
                                });
                            }
                            list.Add(ti);
                        }
                        st.roomTemplates[kv.Key] = list;
                    }
                if (st.id != null) cat.styles.Add(st);
            }
            return cat;
        }
    }
}
