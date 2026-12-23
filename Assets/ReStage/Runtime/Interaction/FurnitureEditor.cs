// ReStage: tap to select furniture, drag to move (snaps to walls), rotate 90°, swap for another piece of the same category,
// delete. Every change is re-checked with the same rules the solver uses, and violations are shown live
// (red = hard rule: overlap, through a wall, blocking a door, unreachable; orange = soft rule).
using System.Collections.Generic;
using System.Linq;
using ReStage.Core;
using UnityEngine;

namespace ReStage
{
    public class FurnitureEditor : MonoBehaviour
    {
        public event System.Action<string> Status;
        public event System.Action<List<string>> Warnings;
        public event System.Action<FurnitureInstance> SelectionChanged;

        ApartmentView m_View;
        ARHitHelper m_Hit;
        FurnitureInstance m_Selected;
        RoomView m_Room;
        bool m_Dragging;
        Vector2 m_DragOffset; // plan offset from touch point to the item center
        Transform m_ZoneGfx;
        readonly List<GameObject> m_Zones = new List<GameObject>();
        Material m_DoorZoneMat, m_ClearanceMat, m_ClearanceBadMat;
        public float wallSnapDistance = 0.18f;
        /// <summary>Off = clean view: no colored tints, footprints or zones (warnings text still updates).</summary>
        public bool showOverlays = true;

        static readonly Color Ok = new Color(0.2f, 0.85f, 0.4f);
        static readonly Color Hard = new Color(0.95f, 0.15f, 0.15f);
        static readonly Color Soft = new Color(1f, 0.6f, 0.1f);

        public FurnitureInstance Selected => m_Selected;

        public void Init(ApartmentView view, ARHitHelper hit)
        {
            m_View = view; m_Hit = hit;
            m_ZoneGfx = new GameObject("EditorZones").transform;
            m_ZoneGfx.SetParent(transform, false);
            m_DoorZoneMat = MaterialLibrary.Unlit(new Color(1f, 0.1f, 0.1f, 0.35f));
            m_ClearanceMat = MaterialLibrary.Unlit(new Color(1f, 0.9f, 0.2f, 0.25f));
            m_ClearanceBadMat = MaterialLibrary.Unlit(new Color(1f, 0.3f, 0.1f, 0.4f));
        }

        public const float MinScale = 0.5f, MaxScale = 1.6f;

        /// <summary>Resizes the selected piece (relative factor). Rule checks use the new size.</summary>
        public void ScaleSelected(float factor, bool announce = true)
        {
            if (m_Selected == null) return;
            double s = m_Selected.placement.scale * factor;
            s = System.Math.Max(MinScale, System.Math.Min(MaxScale, s));
            m_Selected.placement.scale = System.Math.Round(s, 3);
            m_Selected.ApplyPlacement();
            Validate(announce: false);
            if (announce)
            {
                var sp = m_Selected.spec; double k = m_Selected.placement.scale;
                Status?.Invoke($"{sp.name}: size {k * 100:0}% ({sp.width * k * 100:0} × {sp.depth * k * 100:0} × {sp.height * k * 100:0} cm). Pinch or use Smaller/Bigger; 100% = real catalog size.");
            }
        }

        float m_PinchValidateTimer;

        public void Tick(bool overUI)
        {
            // two fingers (or the mouse wheel in the Editor) resize the selected piece; no dragging meanwhile
            if (m_Selected != null && PinchInput.Active)
            {
                if (Mathf.Abs(PinchInput.Factor - 1f) > 1e-4f)
                {
                    double s = System.Math.Max(MinScale, System.Math.Min(MaxScale, m_Selected.placement.scale * PinchInput.Factor));
                    m_Selected.placement.scale = s;
                    m_Selected.ApplyPlacement();
                    m_PinchValidateTimer -= Time.unscaledDeltaTime;
                    if (m_PinchValidateTimer <= 0) { m_PinchValidateTimer = 0.2f; ScaleSelected(1f); }
                }
                m_Dragging = false;
                return;
            }

            if (PointerInput.Down && !overUI)
            {
                if (m_Hit.RaycastVirtual(PointerInput.Position, out var hit))
                {
                    var fi = hit.collider.GetComponentInParent<FurnitureInstance>();
                    if (fi != null && fi.styleId == m_View.ActiveStyle)
                    {
                        Select(fi);
                        if (FloorPoint(PointerInput.Position, out var p))
                            m_DragOffset = new Vector2((float)(fi.placement.x - p.x), (float)(fi.placement.y - p.y));
                        m_Dragging = true;
                    }
                }
            }
            if (m_Dragging && m_Selected != null && PointerInput.Pressed && PointerInput.IsDragging)
            {
                if (FloorPoint(PointerInput.Position, out var p))
                {
                    m_Selected.placement.x = p.x + m_DragOffset.x;
                    m_Selected.placement.y = p.y + m_DragOffset.y;
                    SnapToWall(m_Selected);
                    m_Selected.ApplyPlacement();
                    Validate();
                }
            }
            if (PointerInput.Up)
            {
                if (m_Dragging && m_Selected != null) Validate(announce: true);
                m_Dragging = false;
            }
            if (PointerInput.Tap && !overUI && !m_Dragging)
            {
                if (!m_Hit.RaycastVirtual(PointerInput.Position, out var h) || h.collider.GetComponentInParent<FurnitureInstance>() == null)
                    Deselect();
            }
        }

        bool FloorPoint(Vector2 screen, out Vec2 plan)
        {
            plan = default;
            if (m_Room == null) return false;
            float y = m_Room.transform.position.y;
            if (!ARHitHelper.RayPlane(m_Hit.ScreenRay(screen), y, out var w)) return false;
            plan = m_Room.WorldToPlan(w);
            return true;
        }

        /// <summary>Snaps a wall piece (sofa, bed, wardrobe...) to the nearest wall if it is close. Returns true if snapped.</summary>
        public bool SnapToWall(FurnitureInstance fi, float maxGap = -1)
        {
            if (!fi.spec.againstWall || m_Room == null) return false;
            if (maxGap < 0) maxGap = wallSnapDistance;
            var room = m_Room.room;
            double hy = fi.spec.depth * 0.5, hx = fi.spec.width * 0.5;
            var c = new Vec2(fi.placement.x, fi.placement.y);
            int w = WallGeometry.NearestWall(room, c, out double u, out double dist);
            if (w < 0 || dist - hy > maxGap) return false;
            var nIn = room.WallInwardNormal(w);
            double len = room.WallLength(w);
            u = System.Math.Max(hx, System.Math.Min(len - hx, u));
            var p = room.WallStart(w) + room.WallDir(w) * u + nIn * (hy + 0.01);
            fi.placement.x = p.x; fi.placement.y = p.y;
            fi.placement.rotDeg = Geo.Deg(System.Math.Atan2(-nIn.x, nIn.y));
            return true;
        }

        /// <summary>Adds a catalog item to the active design of a room at a plan position and selects it.</summary>
        public FurnitureInstance AddItem(RoomView rv, FurnitureSpec spec, Vec2 p, double rotDeg)
        {
            string style = m_View.ActiveStyle;
            var d = m_View.ActiveDesign(rv);
            var pl = new FurniturePlacement { asset = spec.id, role = spec.category + "_" + (d.furniture.Count + 1), x = p.x, y = p.y, rotDeg = rotDeg };
            d.furniture.Add(pl);
            if (!rv.furnitureRoots.TryGetValue(style, out var root) || root == null)
            {
                d.furniture.Remove(pl);
                m_View.BuildFurniture(rv, style);
                d.furniture.Add(pl);
                root = rv.furnitureRoots[style];
            }
            if (!rv.furniture.TryGetValue(style, out var list)) rv.furniture[style] = list = new List<FurnitureInstance>();
            var fi = FurnitureFactory.Create(spec, pl, rv.room.id, style, root);
            list.Add(fi);
            m_Room = rv;
            if (SnapToWall(fi, 0.5f)) fi.ApplyPlacement();
            Select(fi);
            return fi;
        }

        public void Select(FurnitureInstance fi)
        {
            m_Selected = fi;
            m_View.rooms.TryGetValue(fi.roomId, out m_Room);
            Validate(announce: true);
            SelectionChanged?.Invoke(fi);
        }

        public void Deselect()
        {
            bool had = m_Selected != null;
            m_Selected = null;
            if (m_Room != null) Validate();
            ClearZones();
            if (had) SelectionChanged?.Invoke(null);
        }

        public void RotateSelected(float deg = 90f)
        {
            if (m_Selected == null) return;
            m_Selected.placement.rotDeg = Geo.Deg(Geo.WrapAngle(Geo.Rad(m_Selected.placement.rotDeg + deg)));
            m_Selected.ApplyPlacement();
            Validate(announce: true);
        }

        /// <summary>Replaces the selected piece with the next catalog item of the same category.</summary>
        public void SwapSelected()
        {
            if (m_Selected == null) return;
            var cat = m_View.catalog;
            var same = cat.items.Values.Where(s => s.category == m_Selected.spec.category)
                .OrderBy(s => string.IsNullOrEmpty(s.model) ? 1 : 0).ThenBy(s => s.id).ToList();   // imported 3D Warehouse models first
            if (same.Count < 2) { Status?.Invoke($"No other {m_Selected.spec.category.Replace('_', ' ')} in the catalog."); return; }
            var next = same[(same.IndexOf(m_Selected.spec) + 1) % same.Count];
            var placement = m_Selected.placement;
            placement.asset = next.id;
            var list = m_Room.furniture[m_Selected.styleId];
            int idx = list.IndexOf(m_Selected);
            var parent = m_Selected.transform.parent;
            Destroy(m_Selected.gameObject);
            var fi = FurnitureFactory.Create(next, placement, m_Room.room.id, m_View.ActiveStyle, parent);
            list[idx] = fi;
            m_Selected = fi;
            Validate(announce: true);
            Status?.Invoke($"Swapped to {next.name}.");
        }

        public void DeleteSelected()
        {
            if (m_Selected == null) return;
            var d = m_View.ActiveDesign(m_Room);
            d.furniture.Remove(m_Selected.placement);
            m_Room.furniture[m_Selected.styleId].Remove(m_Selected);
            Destroy(m_Selected.gameObject);
            m_Selected = null;
            Validate(announce: true);
            SelectionChanged?.Invoke(null);
        }

        public RoomView CurrentRoom => m_Room;
        public void SetRoom(RoomView rv) { m_Room = rv; }

        /// <summary>Checks the active layout of the current room and colors furniture by rule status.</summary>
        public ValidationReport Validate(bool announce = false)
        {
            if (m_Room == null) return null;
            var style = m_View.catalog.Style(m_View.ActiveStyle);
            var design = m_View.ActiveDesign(m_Room);
            var items = m_View.ActiveFurniture(m_Room).ToList();
            var placements = items.Select(i => i.placement).ToList();
            var pr = LayoutProblem.ForPlacements(m_Room.room, placements, m_View.catalog, style, out var poses);
            var rep = LayoutValidator.Validate(pr, poses);

            for (int i = 0; i < items.Count; i++)
            {
                if (!showOverlays) { items[i].SetHighlight(Color.black, 0f, false); continue; }
                bool hard = rep.ItemHasHard(i);
                bool soft = !hard && rep.ForItem(i).Any();
                bool sel = items[i] == m_Selected;
                if (hard) items[i].SetHighlight(Hard, 0.45f, true);
                else if (sel) items[i].SetHighlight(soft ? Soft : Ok, 0.2f, true);
                else if (soft) items[i].SetHighlight(Soft, 0.2f, false);
                else items[i].SetHighlight(Color.black, 0f, false);
            }

            // zones: door zones blocked by anything; clearance zones of the selected piece
            ClearZones();
            var ca = new Vec2[4]; var cb = new Vec2[4];
            foreach (var dz in pr.doorZones)
            {
                bool blocked = false;
                for (int i = 0; i < pr.items.Count && !blocked; i++)
                    if (!pr.items[i].IsFloor && Geo.OverlapArea(pr.items[i].Rect(poses[i]), dz, ca, cb) > LayoutValidator.AreaTol) blocked = true;
                if (blocked) AddZone(dz, m_DoorZoneMat);
            }
            int selIdx = m_Selected != null ? items.IndexOf(m_Selected) : -1;
            if (selIdx >= 0 && selIdx < pr.items.Count)
            {
                var r = pr.items[selIdx].Rect(poses[selIdx]);
                bool bad = rep.ForItem(selIdx).Any(v => v.kind == "clearance");
                foreach (var (x0, y0, x1, y1) in pr.items[selIdx].spec.ClearanceRects())
                    AddZone(r.SubRect(x0, y0, x1, y1), bad ? m_ClearanceBadMat : m_ClearanceMat);
            }

            var msgs = rep.violations.OrderByDescending(v => v.hard).Select(v => (v.hard ? "⚠ " : "• ") + v.message).Distinct().ToList();
            Warnings?.Invoke(msgs);
            if (announce && m_Selected != null)
            {
                var mine = rep.ForItem(selIdx).ToList();
                Status?.Invoke(mine.Count == 0 ? $"{m_Selected.spec.name}: all rules OK." : $"{m_Selected.spec.name}: " + string.Join("; ", mine.Select(v => v.message)));
            }
            return rep;
        }

        void AddZone(OrientedRect r, Material mat)
        {
            if (!showOverlays) return;
            var go = Prims.Make(RoomMeshBuilder.FlatRect((float)-r.hx, (float)-r.hy, (float)r.hx, (float)r.hy, 0.008f), mat, m_ZoneGfx, "zone");
            go.transform.SetParent(m_Room.transform, false);
            go.transform.localPosition = Plan.ToLocal(r.c);
            go.transform.localRotation = Plan.RotationFromPlanDeg(Geo.Deg(r.angle));
            m_Zones.Add(go);
        }

        void ClearZones()
        {
            foreach (var z in m_Zones) if (z != null) Destroy(z);
            m_Zones.Clear();
        }
    }
}