// ReStage room capture without LiDAR: tap the room's floor corners, set the ceiling height, tap walls to add doors and
// windows. Walls are never detected from the camera (plain white walls have no features); only the floor is.
// On LiDAR devices, detected vertical planes snap tapped corners onto the real walls.
using System;
using System.Collections.Generic;
using System.Linq;
using ReStage.Core;
using UnityEngine;
using Pose = UnityEngine.Pose;

namespace ReStage
{
    public class RoomCaptureController : MonoBehaviour
    {
        public enum Phase { Idle, Corners, Height, Openings }

        public Phase phase = Phase.Idle;
        public bool squareCorners = true;            // snap edges to 90 degrees within angleSnapDeg
        public float angleSnapDeg = 8f;
        public float wallSnapDistance = 0.20f;       // LiDAR / vertical plane snapping radius
        public float closeDistance = 0.20f;
        [Tooltip("Snap corners to detected wall planes. Off by default: on phones without depth sensors wall planes are noisy.")]
        public bool snapToWalls = false;
        [Tooltip("Corners farther than this (horizontally) from the phone are rejected: a tap just above the floor line lands behind the wall.")]
        public float maxCornerDistance = 4.5f;
        [Tooltip("A new corner closer than this to the previous one is ignored (double taps).")]
        public float minWallLength = 0.25f;
        [Tooltip("Reject aims flatter than this many degrees below the horizon (grazing rays give large errors).")]
        public float minAimDownDeg = 17f;

        public string roomType = "living_room";
        public float ceilingHeight = 2.6f;
        public OpeningPreset preset = OpeningPreset.Door;

        public static readonly string[] RoomTypes = { "living_room", "bedroom", "study", "dining_room", "kitchen", "bathroom", "hallway" };

        public enum OpeningPreset { Door, Window, WideWindow, Opening }

        public event Action<string> Status;
        public event Action<Room> RoomFinished;
        /// <summary>Raised whenever the capture phase changes (also when the outline closes by tapping the first corner).</summary>
        public event Action PhaseChanged;

        ARHitHelper m_Hit;
        ApartmentView m_View;
        Apartment m_Apartment;
        bool m_FrameSet;

        readonly List<Vector3> m_Corners = new List<Vector3>();   // world, on the floor
        Room m_Room;
        RoomView m_Preview;
        Transform m_Gfx;
        LineRenderer m_Line;
        readonly List<GameObject> m_Markers = new List<GameObject>();
        GameObject m_Hover;
        MeshFilter m_Ghost;
        Material m_MarkerMat, m_HoverMat;
        string m_Snapped = "";

        public int CornerCount => m_Corners.Count;
        public Room CurrentRoom => m_Room;

        public void Init(ARHitHelper hit, ApartmentView view, Apartment apartment, bool frameAlreadySet)
        {
            m_Hit = hit; m_View = view; m_Apartment = apartment; m_FrameSet = frameAlreadySet;
            if (m_Gfx != null) { ClearGfx(); return; }
            m_Gfx = new GameObject("CaptureGfx").transform;
            m_Gfx.SetParent(transform, false);
            m_MarkerMat = MaterialLibrary.Unlit(new Color(1f, 0.8f, 0.1f, 1f), overlay: true);
            m_HoverMat = MaterialLibrary.Unlit(new Color(0.2f, 0.9f, 1f, 0.9f), overlay: true);
            m_Line = Prims.Line(m_Gfx, new Color(1f, 0.85f, 0.2f, 1f), 0.012f);
            m_Hover = Prims.Make(Prims.Cylinder, m_HoverMat, m_Gfx, "hover");
            m_Hover.transform.localScale = new Vector3(0.07f, 0.002f, 0.07f);
            m_Hover.SetActive(false);
            var ghostGo = Prims.Make(null, MaterialLibrary.Unlit(new Color(1f, 1f, 1f, 0.25f)), m_Gfx, "ghost walls");
            m_Ghost = ghostGo.GetComponent<MeshFilter>();
        }

        public void BeginRoom()
        {
            if (m_Hit != null) { m_Hit.FloorLocked = false; m_Hit.FloorY = null; }
            ClearGfx();
            m_Room = null;
            if (m_Preview != null) { Destroy(m_Preview.gameObject); m_Preview = null; }
            phase = Phase.Corners;
            PhaseChanged?.Invoke();
            Say("Stand 1-3 m from a corner, put the cross exactly where the floor meets the two walls, press Add corner. Walk slowly to the next corner and repeat, going around the room. Then press Close outline.");
        }

        public void Cancel()
        {
            ClearGfx();
            if (m_Preview != null) Destroy(m_Preview.gameObject);
            m_Preview = null; m_Room = null;
            phase = Phase.Idle;
        }

        void ClearGfx()
        {
            m_Corners.Clear();
            foreach (var m in m_Markers) Destroy(m);
            m_Markers.Clear();
            if (m_Line != null) m_Line.positionCount = 0;
            if (m_Ghost != null) m_Ghost.sharedMesh = null;
        }

        void Say(string s) => Status?.Invoke(s);

        // ------------------------------------------------------------------ per-frame input (called by ReStageApp)
        public void Tick(bool pointerOverUI)
        {
            if (phase == Phase.Corners) TickCorners(pointerOverUI);
            else if (phase == Phase.Height) TickHeight(pointerOverUI);
            else if (phase == Phase.Openings) TickOpenings(pointerOverUI);
        }

        /// <summary>Screen point of the aiming cross (matches ReStageUI.ShowCrosshair).</summary>
        public static Vector2 ReticleScreen => new Vector2(Screen.width * 0.5f, Screen.height * 0.55f);

        bool m_ReticleValid;
        Vector3 m_Reticle;
        string m_AimHint;

        void TickCorners(bool overUI)
        {
            // live aim point under the cross in the middle of the screen
            m_ReticleValid = TryFloorPoint(ReticleScreen, out m_Reticle, out m_AimHint);
            m_Hover.SetActive(m_ReticleValid);
            if (m_ReticleValid) { m_Hover.transform.position = m_Reticle + Vector3.up * 0.003f; UpdateLine(m_Reticle); }
            else UpdateLine(null);

            // tapping the floor also works (corner goes where you tap)
            if (PointerInput.Tap && !overUI)
            {
                if (TryFloorPoint(PointerInput.Position, out var p, out string why)) Place(p);
                else Say(why);
            }
        }

        /// <summary>"Add corner" button: places a corner under the aiming cross.</summary>
        public void AddCornerAtReticle()
        {
            if (phase != Phase.Corners) return;
            if (m_ReticleValid) Place(m_Reticle);
            else Say(m_AimHint ?? "Aim the cross at the floor, right where the two walls meet.");
        }

        void Place(Vector3 p)
        {
            if (m_Corners.Count >= 3 && (p - m_Corners[0]).magnitude < closeDistance) { CloseOutline(); return; }
            if (m_Corners.Count > 0)
            {
                Vector3 d = p - m_Corners[m_Corners.Count - 1]; d.y = 0;
                if (d.magnitude < minWallLength) { Say($"That is only {d.magnitude * 100:0} cm from the previous corner, so it was ignored. Walk to the NEXT corner of the room."); return; }
            }
            AddCorner(p);
        }

        bool TryFloorPoint(Vector2 screen, out Vector3 p, out string why)
        {
            p = default; why = null;
            var ray = m_Hit.ScreenRay(screen);
            if (-ray.direction.y < Mathf.Sin(minAimDownDeg * Mathf.Deg2Rad))
            { why = "Tilt the phone further down: the floor is seen too flat to place a corner accurately."; return false; }
            if (!m_Hit.RaycastFloor(screen, out var raw, out _)) { why = "Aim at the floor (it must be detected first: move slowly until it turns blue)."; return false; }
            Vector3 flat = raw - ray.origin; flat.y = 0;
            if (flat.magnitude > maxCornerDistance)
            { why = $"That point is {flat.magnitude:0.0} m away: you aimed above the floor line (behind the wall). Aim exactly where the floor meets the walls, from 1-3 m away."; return false; }
            p = SnapCorner(raw);
            return true;
        }

        Vector3 SnapCorner(Vector3 p)
        {
            m_Snapped = "";
            int walls = 0;
            if (snapToWalls) p = m_Hit.SnapToWalls(p, wallSnapDistance, out walls);
            if (walls > 0) m_Snapped = walls == 2 ? "corner (2 walls)" : "wall";
            if (m_Corners.Count >= 3 && (p - m_Corners[0]).magnitude < closeDistance) { m_Snapped = "close"; return m_Corners[0]; }
            if (squareCorners && m_Corners.Count >= 1 && walls < 2)
            {
                Vector3 prev = m_Corners[m_Corners.Count - 1];
                Vector3 e = p - prev; e.y = 0;
                float len = e.magnitude;
                Vector3? reference = null;
                if (m_FrameSet) reference = m_View.FramePose.rotation * Vector3.right;
                else if (m_Corners.Count >= 2) { var r = m_Corners[1] - m_Corners[0]; r.y = 0; reference = r.normalized; }
                if (reference.HasValue && len > 0.05f)
                {
                    float ang = Vector3.SignedAngle(reference.Value, e, Vector3.up);
                    float snapped = Mathf.Round(ang / 90f) * 90f;
                    if (Mathf.Abs(Mathf.DeltaAngle(ang, snapped)) < angleSnapDeg)
                    {
                        p = prev + Quaternion.AngleAxis(snapped, Vector3.up) * reference.Value * len;
                        if (m_Snapped == "") m_Snapped = "90°";
                    }
                }
            }
            return p;
        }

        void AddCorner(Vector3 p)
        {
            m_Hit.FloorLocked = true;   // the floor height is fixed from the first corner on
            m_Corners.Add(p);
            var mk = Prims.Make(Prims.Cylinder, m_MarkerMat, m_Gfx, "corner " + m_Corners.Count);
            mk.transform.position = p + Vector3.up * 0.002f;
            mk.transform.localScale = new Vector3(0.05f, 0.002f, 0.05f);
            m_Markers.Add(mk);
            UpdateLine(null);
            string len = m_Corners.Count > 1 ? $" Last wall: {(m_Corners[m_Corners.Count - 1] - m_Corners[m_Corners.Count - 2]).magnitude:0.00} m." : "";
            string snap = m_Snapped != "" && m_Snapped != "close" ? $" (snapped: {m_Snapped})" : "";
            Say($"{m_Corners.Count} corner(s).{len}{snap} " + (m_Corners.Count >= 3 ? "Tap the first corner or press Close when done." : ""));
        }

        void UpdateLine(Vector3? rubber)
        {
            var pts = new List<Vector3>(m_Corners);
            if (rubber.HasValue && m_Corners.Count > 0) pts.Add(rubber.Value);
            m_Line.positionCount = pts.Count;
            for (int i = 0; i < pts.Count; i++) m_Line.SetPosition(i, pts[i] + Vector3.up * 0.004f);
        }

        public void UndoCorner()
        {
            if (phase == Phase.Openings) { UndoOpening(); return; }
            if (phase != Phase.Corners || m_Corners.Count == 0) return;
            m_Corners.RemoveAt(m_Corners.Count - 1);
            Destroy(m_Markers[m_Markers.Count - 1]);
            m_Markers.RemoveAt(m_Markers.Count - 1);
            UpdateLine(null);
            Say($"{m_Corners.Count} corner(s).");
        }

        public void CloseOutline()
        {
            if (phase != Phase.Corners) return;
            if (m_Corners.Count < 3) { Say("Need at least 3 corners."); return; }
            m_Line.positionCount = m_Corners.Count + 1;
            for (int i = 0; i <= m_Corners.Count; i++) m_Line.SetPosition(i, m_Corners[i % m_Corners.Count] + Vector3.up * 0.004f);
            m_Hover.SetActive(false);

            if (!m_FrameSet)
            {
                // apartment frame: origin at the first corner, plan +x along the first wall
                Vector3 e = m_Corners[1] - m_Corners[0]; e.y = 0; e.Normalize();
                var rot = Quaternion.LookRotation(Vector3.Cross(e, Vector3.up), Vector3.up);
                m_View.SetFrame(new Pose(new Vector3(m_Corners[0].x, m_Hit.FloorY ?? m_Corners[0].y, m_Corners[0].z), rot));
                m_FrameSet = true;
            }
            var frame = m_View.FramePose;
            var inv = Quaternion.Inverse(frame.rotation);
            var poly = m_Corners.Select(c => { var l = inv * (c - frame.position); return new Vec2(Math.Round(l.x, 4), Math.Round(l.z, 4)); }).ToList();

            double area = Math.Abs(Geo.SignedArea(poly));
            if (area < 1.5)
            {
                Say($"The outline is only {area:0.0} m², so some corners were placed wrongly. Press Undo to remove the bad corners, or Cancel and scan again.");
                UpdateLine(null);
                return;
            }
            m_Room = new Room
            {
                id = UniqueId(roomType),
                type = roomType,
                floorPolygon = poly,
                ceilingHeight = ceilingHeight,
            };
            bool reversed = Geo.SignedArea(poly) < 0;
            m_Room.Normalize();
            if (m_Apartment.rooms.Count == 0)
            {
                // remember which stored corners are the first two the user tapped (used to re-align later)
                int n = poly.Count;
                m_Apartment.originRoom = m_Room.id;
                m_Apartment.originCorner = reversed ? n - 1 : 0;
                m_Apartment.originNextCorner = reversed ? n - 2 : 1;
            }

            phase = Phase.Height;
            UpdateGhost();
            PhaseChanged?.Invoke();
            Say($"Outline closed: {m_Room.Area:0.0} m². Set the ceiling height ({ceilingHeight:0.00} m) with +/−, or tap the ceiling if a ceiling plane is detected, then press Next.");
        }

        string UniqueId(string type)
        {
            string baseId = type.Replace("_room", "");
            string id = baseId; int k = 2;
            while (m_Apartment.rooms.Any(r => r.id == id)) id = baseId + k++;
            return id;
        }

        void UpdateGhost()
        {
            var frame = m_View.FramePose;
            var inv = Quaternion.Inverse(frame.rotation);
            var local = m_Corners.Select(c => inv * (c - frame.position)).ToList();
            m_Ghost.transform.SetPositionAndRotation(frame.position, frame.rotation);
            m_Ghost.sharedMesh = RoomMeshBuilder.GhostWalls(local.Select(v => new Vector3(v.x, 0, v.z)).ToList(), ceilingHeight, true);
        }

        void TickHeight(bool overUI)
        {
            if (PointerInput.Tap && !overUI && m_Hit.RaycastCeilingHeight(PointerInput.Position, out float h))
            {
                SetHeight(h);
                Say($"Ceiling detected at {h:0.00} m. Press Next to continue.");
            }
        }

        public void NudgeHeight(float delta) => SetHeight(ceilingHeight + delta);

        public void SetHeight(float h)
        {
            ceilingHeight = Mathf.Clamp(h, 2.0f, 4.5f);
            if (m_Room != null) m_Room.ceilingHeight = ceilingHeight;
            if (phase == Phase.Height) { UpdateGhost(); Say($"Ceiling height {ceilingHeight:0.00} m. Press Next when the top edge matches the ceiling."); }
        }

        public void ConfirmHeight()
        {
            if (phase != Phase.Height) return;
            m_Ghost.sharedMesh = null;
            m_Line.positionCount = 0;
            foreach (var m in m_Markers) m.SetActive(false);
            phase = Phase.Openings;
            RebuildPreview();
            PhaseChanged?.Invoke();
            Say("Choose Door / Window / Opening, then tap the wall where its center is. Press Done room when finished.");
        }

        void RebuildPreview()
        {
            if (m_Preview != null) Destroy(m_Preview.gameObject);
            m_Preview = m_View.BuildRoom(m_Room, useAnchors: false);
            m_Preview.name = "Room (capturing) " + m_Room.id;
            m_View.ApplySurfaceMaterials(m_Preview);
        }

        // two taps per opening: first edge, then the other edge on the same wall -> real width
        bool m_HasEdge;
        int m_EdgeWall;
        double m_EdgeU;
        GameObject m_EdgeMarker;

        void TickOpenings(bool overUI)
        {
            if (!PointerInput.Tap || overUI) return;
            if (!m_Hit.RaycastVirtual(PointerInput.Position, out var hit)) { Say("Tap on one of the walls of this room."); return; }
            var tag = hit.collider.GetComponent<SurfaceTag>();
            if (tag == null || tag.room != m_Preview || tag.kind != SurfaceKind.Wall) { Say("Tap on one of the walls of this room."); return; }

            int w = tag.wallIndex;
            Vec2 p = m_Preview.WorldToPlan(hit.point);
            Geo.DistancePointSegment(p, m_Room.WallStart(w), m_Room.WallEnd(w), out double t);
            double L = m_Room.WallLength(w), u = t * L;
            string what = preset == OpeningPreset.Door ? "door" : preset == OpeningPreset.Opening ? "opening" : "window";

            if (!m_HasEdge || w != m_EdgeWall)
            {
                m_HasEdge = true; m_EdgeWall = w; m_EdgeU = u;
                if (m_EdgeMarker == null)
                {
                    m_EdgeMarker = Prims.Make(Prims.Cube, m_MarkerMat, m_Gfx, "opening edge");
                    m_EdgeMarker.transform.localScale = new Vector3(0.03f, 0.6f, 0.03f);
                }
                m_EdgeMarker.SetActive(true);
                m_EdgeMarker.transform.position = new Vector3(hit.point.x, m_Preview.transform.position.y + 0.3f, hit.point.z);
                Say($"Now tap the OTHER edge of the {what} on the same wall.");
                return;
            }

            double u0 = Math.Max(0.0, Math.Min(m_EdgeU, u)), u1 = Math.Min(L, Math.Max(m_EdgeU, u));
            m_HasEdge = false;
            if (m_EdgeMarker != null) m_EdgeMarker.SetActive(false);
            if (u1 - u0 < 0.3) { Say($"That {what} would be only {(u1 - u0) * 100:0} cm wide. Tap its left edge, then its right edge."); return; }
            var o = MakeOpening(preset);
            o.wallIndex = w;
            o.offset = u0;
            o.width = u1 - u0;
            m_Room.openings.Add(o);
            RebuildPreview();
            Say($"Added {what}: {o.width * 100:0} cm wide, {o.height * 100:0} cm tall" + (o.kind == OpeningKind.Window ? $", sill {o.sill * 100:0} cm" : "") +
                ". Use Width/Height ± to adjust it, or tap two edges for the next one.");
        }

        /// <summary>Adjusts the last added opening (width keeps its center; height moves the top edge).</summary>
        public void AdjustLastOpening(double dWidth, double dHeight)
        {
            if (phase != Phase.Openings || m_Room == null || m_Room.openings.Count == 0) { Say("Add a door or window first."); return; }
            var o = m_Room.openings[m_Room.openings.Count - 1];
            double L = m_Room.WallLength(o.wallIndex);
            double center = o.offset + o.width * 0.5;
            o.width = Math.Max(0.3, Math.Min(L, o.width + dWidth));
            o.offset = Math.Max(0, Math.Min(L - o.width, center - o.width * 0.5));
            double maxH = m_Room.ceilingHeight - o.Bottom - 0.02;
            o.height = Math.Max(0.3, Math.Min(maxH, o.height + dHeight));
            RebuildPreview();
            Say($"{o.kind}: {o.width * 100:0} cm wide × {o.height * 100:0} cm tall" + (o.kind == OpeningKind.Window ? $", sill {o.sill * 100:0} cm" : "") + ".");
        }

        static Opening MakeOpening(OpeningPreset p)
        {
            switch (p)
            {
                case OpeningPreset.Window: return new Opening { kind = OpeningKind.Window, width = 1.2, height = 1.3, sill = 0.9, swing = "none" };
                case OpeningPreset.WideWindow: return new Opening { kind = OpeningKind.Window, width = 1.8, height = 1.5, sill = 0.7, swing = "none" };
                case OpeningPreset.Opening: return new Opening { kind = OpeningKind.Opening, width = 1.0, height = 2.1, swing = "none" };
                default: return new Opening { kind = OpeningKind.Door, width = 0.9, height = 2.1, swing = "in_left" };
            }
        }

        public void UndoOpening()
        {
            if (phase != Phase.Openings || m_Room.openings.Count == 0) return;
            m_Room.openings.RemoveAt(m_Room.openings.Count - 1);
            RebuildPreview();
            Say($"{m_Room.openings.Count} opening(s).");
        }

        public void FinishRoom()
        {
            if (phase != Phase.Openings || m_Room == null) return;
            if (!m_Room.openings.Any(o => o.IsPassage))
                Say("Note: no door added. Walkway checks need at least one door; you can still continue.");
            m_Apartment.rooms.Add(m_Room);
            var done = m_Room;
            if (m_Preview != null) { Destroy(m_Preview.gameObject); m_Preview = null; }
            ClearGfx();
            m_Room = null;
            phase = Phase.Idle;
            RoomFinished?.Invoke(done);
        }

        public void CycleRoomType()
        {
            int i = Array.IndexOf(RoomTypes, roomType);
            roomType = RoomTypes[(i + 1) % RoomTypes.Length];
            if (m_Room != null) m_Room.type = roomType;
        }

        public static string Pretty(string roomType) => roomType.Replace("_room", "").Replace('_', ' ');
    }
}