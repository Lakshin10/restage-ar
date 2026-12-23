// ReStage: the virtual apartment in the scene. One GameObject per room (each with its own ARAnchor on device),
// holding floor + wall surfaces (recolor shader), invisible wall occluders and the furniture of EVERY style,
// pre-instantiated, so switching styles only toggles cached objects and swaps shared materials.
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using ReStage.Core;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using Pose = UnityEngine.Pose;

namespace ReStage
{
    public enum SurfaceKind { Floor, Wall }

    /// <summary>Tag on wall/floor collider objects, used by raycasts (paint picker, measuring, openings, drag plane).</summary>
    public class SurfaceTag : MonoBehaviour
    {
        public RoomView room;
        public SurfaceKind kind;
        public int wallIndex = -1;
        public MeshRenderer surfaceRenderer;   // the visible recolor surface
    }

    public class RoomView : MonoBehaviour
    {
        public Room room;
        public readonly List<SurfaceTag> walls = new List<SurfaceTag>();
        public SurfaceTag floor;
        public readonly Dictionary<string, Transform> furnitureRoots = new Dictionary<string, Transform>();
        public readonly Dictionary<string, List<FurnitureInstance>> furniture = new Dictionary<string, List<FurnitureInstance>>();
        public Transform surfacesRoot;
        /// <summary>On device: the ARAnchor this room follows (smoothed by AnchorFollower).</summary>
        public GameObject anchorObject;

        public Vec2 WorldToPlan(Vector3 world) => Plan.WorldToPlan(transform, world);
        public Vector3 PlanToWorld(Vec2 p, float h = 0) => Plan.PlanToWorld(transform, p, h);
        public bool ContainsWorld(Vector3 world) => room.Contains(WorldToPlan(world));
    }

    public class ApartmentView : MonoBehaviour
    {
        public Apartment apartment;
        public Catalog catalog;
        public readonly Dictionary<string, RoomView> rooms = new Dictionary<string, RoomView>();
        public string ActiveStyle { get; private set; }
        public bool RedesignVisible { get; private set; } = true;
        /// <summary>World pose of the apartment plan frame (plan origin, plan +x along the frame's right).</summary>
        public Pose FramePose { get; private set; }
        public void SetFrame(Pose pose) => FramePose = pose;

        public event System.Action<string> StyleChanged;

        /// <summary>Builds (or rebuilds) all rooms. framePose maps plan coordinates to the world.</summary>
        public void Build(Apartment apt, Catalog cat, Pose framePose, bool useAnchors)
        {
            Clear();
            apartment = apt; catalog = cat; FramePose = framePose;
            foreach (var room in apt.rooms) BuildRoom(room, useAnchors);
            ShowStyle(apt.activeStyle ?? cat.styles.FirstOrDefault()?.id);
        }

        public void Clear()
        {
            foreach (var rv in rooms.Values)
            {
                if (rv == null) continue;
                if (rv.anchorObject != null) Destroy(rv.anchorObject);
                Destroy(rv.gameObject);
            }
            rooms.Clear();
        }

        public RoomView BuildRoom(Room room, bool useAnchors)
        {
            if (rooms.TryGetValue(room.id, out var old) && old != null) Destroy(old.gameObject);
            var go = new GameObject($"Room {room.id}");
            go.transform.SetPositionAndRotation(FramePose.position, FramePose.rotation);
            var rv = go.AddComponent<RoomView>();
            rv.room = room;
            rooms[room.id] = rv;

            rv.surfacesRoot = new GameObject("surfaces").transform;
            rv.surfacesRoot.SetParent(go.transform, false);

            // floor
            var floorMesh = RoomMeshBuilder.Floor(room, 0.002f);
            rv.floor = MakeSurface(rv, floorMesh, SurfaceKind.Floor, -1, occlude: false);
            // walls
            for (int i = 0; i < room.WallCount; i++)
                rv.walls.Add(MakeSurface(rv, RoomMeshBuilder.Wall(room, i), SurfaceKind.Wall, i, occlude: true));

            // furniture for every precomputed style
            foreach (var kv in room.designs) BuildFurniture(rv, kv.Key);

            if (useAnchors)
            {
                // The anchor keeps the room locked to the real room when tracking corrects itself. Those corrections can
                // be sudden jumps, so the room is a separate object that glides after the anchor (AnchorFollower).
                var anchorGo = new GameObject($"Anchor {room.id}");
                anchorGo.transform.SetPositionAndRotation(go.transform.position, go.transform.rotation);
                var origin = FindAnyObjectByType<Unity.XR.CoreUtils.XROrigin>();
                if (origin != null && origin.TrackablesParent != null)
                {
                    anchorGo.transform.SetParent(origin.TrackablesParent, true);
                    go.transform.SetParent(origin.TrackablesParent, true);
                }
                anchorGo.AddComponent<ARAnchor>();
                rv.anchorObject = anchorGo;
                go.AddComponent<AnchorFollower>().target = anchorGo.transform;
            }
            return rv;
        }

        SurfaceTag MakeSurface(RoomView rv, Mesh mesh, SurfaceKind kind, int wallIndex, bool occlude)
        {
            string name = kind == SurfaceKind.Floor ? "floor" : $"wall {wallIndex}";
            // occluder / collider object
            var colGo = new GameObject(name);
            colGo.transform.SetParent(rv.surfacesRoot, false);
            colGo.AddComponent<MeshFilter>().sharedMesh = mesh;
            if (occlude)
            {
                var occ = colGo.AddComponent<MeshRenderer>();
                occ.sharedMaterial = MaterialLibrary.Occluder;
                occ.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                occ.receiveShadows = false;
            }
            if (mesh.vertexCount > 0) colGo.AddComponent<MeshCollider>().sharedMesh = mesh;
            var tag = colGo.AddComponent<SurfaceTag>();
            tag.room = rv; tag.kind = kind; tag.wallIndex = wallIndex;

            // visible recolor surface (same mesh so depths match the occluder exactly)
            var surf = new GameObject(name + " surface");
            surf.transform.SetParent(colGo.transform, false);
            surf.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = surf.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = true;
            mr.sharedMaterial = MaterialLibrary.Surface(kind == SurfaceKind.Floor ? "oak_light" : "paint:#EEEAE3", kind == SurfaceKind.Floor);
            tag.surfaceRenderer = mr;
            return tag;
        }

        public void BuildFurniture(RoomView rv, string style)
        {
            if (rv.furnitureRoots.TryGetValue(style, out var old) && old != null) Destroy(old.gameObject);
            var root = new GameObject($"furniture {style}").transform;
            root.SetParent(rv.transform, false);
            rv.furnitureRoots[style] = root;
            var list = new List<FurnitureInstance>();
            if (rv.room.designs.TryGetValue(style, out var design))
                foreach (var p in design.furniture)
                {
                    var spec = catalog.Get(p.asset);
                    if (spec == null) { UnityEngine.Debug.LogWarning($"[ReStage] unknown asset {p.asset}"); continue; }
                    list.Add(FurnitureFactory.Create(spec, p, rv.room.id, style, root));
                }
            rv.furniture[style] = list;
            root.gameObject.SetActive(style == ActiveStyle && RedesignVisible);
        }

        /// <summary>Switches every room to a style. Returns the time taken in ms (evaluation E3: target &lt; 500 ms).</summary>
        public double ShowStyle(string style)
        {
            var sw = Stopwatch.StartNew();
            if (string.IsNullOrEmpty(style)) return 0;
            ActiveStyle = style;
            apartment.activeStyle = style;
            foreach (var rv in rooms.Values)
            {
                foreach (var kv in rv.furnitureRoots) kv.Value.gameObject.SetActive(kv.Key == style && RedesignVisible);
                ApplySurfaceMaterials(rv);
            }
            StyleChanged?.Invoke(style);
            return sw.Elapsed.TotalMilliseconds;
        }

        public void ApplySurfaceMaterials(RoomView rv)
        {
            rv.room.designs.TryGetValue(ActiveStyle ?? "", out var d);
            rv.floor.surfaceRenderer.sharedMaterial = MaterialLibrary.Surface(d?.floorMaterial ?? "oak_light", true);
            for (int i = 0; i < rv.walls.Count; i++)
            {
                string spec = d != null && i < d.wallMaterials.Count ? d.wallMaterials[i] : "paint:#EEEAE3";
                rv.walls[i].surfaceRenderer.sharedMaterial = MaterialLibrary.Surface(spec, false);
            }
            foreach (var s in rv.walls.Append(rv.floor)) s.surfaceRenderer.enabled = RedesignVisible;
        }

        /// <summary>Before/after toggle: false shows the real empty apartment (occluders stay, they are invisible).</summary>
        public void SetRedesignVisible(bool visible)
        {
            RedesignVisible = visible;
            foreach (var rv in rooms.Values)
            {
                foreach (var kv in rv.furnitureRoots) kv.Value.gameObject.SetActive(visible && kv.Key == ActiveStyle);
                foreach (var s in rv.walls.Append(rv.floor)) s.surfaceRenderer.enabled = visible;
            }
        }

        public RoomDesign ActiveDesign(RoomView rv)
        {
            if (!rv.room.designs.TryGetValue(ActiveStyle ?? "", out var d))
            {
                d = new RoomDesign { style = ActiveStyle };
                for (int i = 0; i < rv.room.WallCount; i++) d.wallMaterials.Add("paint:#EEEAE3");
                rv.room.designs[ActiveStyle ?? "custom"] = d;
            }
            while (d.wallMaterials.Count < rv.room.WallCount) d.wallMaterials.Add("paint:#EEEAE3");
            return d;
        }

        public void SetWallMaterial(RoomView rv, int wall, string spec)
        {
            var d = ActiveDesign(rv);
            if (wall < 0) for (int i = 0; i < d.wallMaterials.Count; i++) d.wallMaterials[i] = spec;
            else d.wallMaterials[wall] = spec;
            ApplySurfaceMaterials(rv);
        }

        public void SetFloorMaterial(RoomView rv, string spec)
        {
            ActiveDesign(rv).floorMaterial = spec;
            ApplySurfaceMaterials(rv);
        }

        public RoomView RoomAtWorld(Vector3 world)
        {
            foreach (var rv in rooms.Values) if (rv != null && rv.ContainsWorld(world)) return rv;
            return null;
        }

        public IEnumerable<FurnitureInstance> ActiveFurniture(RoomView rv) =>
            rv.furniture.TryGetValue(ActiveStyle ?? "", out var l) ? l : Enumerable.Empty<FurnitureInstance>();
    }

    /// <summary>Makes the room glide after its ARAnchor instead of jumping, and applies a small, smoothed floor-height
    /// correction (yOffset) so the virtual floor stays on the real floor as tracking refines the floor plane.</summary>
    public class AnchorFollower : MonoBehaviour
    {
        public Transform target;
        public float sharpness = 6f;          // higher = follows faster
        public float yOffset;                 // set by ReStageApp from the detected floor plane
        float m_y;

        void LateUpdate()
        {
            if (target == null) return;
            float t = 1f - Mathf.Exp(-sharpness * Time.deltaTime);
            m_y = Mathf.Lerp(m_y, yOffset, t);
            var goalPos = target.position + Vector3.up * m_y;
            // big jumps (re-localisation after tracking was lost) are applied at once; small corrections glide
            if ((transform.position - goalPos).sqrMagnitude > 0.5f * 0.5f) { transform.SetPositionAndRotation(goalPos, target.rotation); return; }
            transform.SetPositionAndRotation(Vector3.Lerp(transform.position, goalPos, t), Quaternion.Slerp(transform.rotation, target.rotation, t));
        }
    }
}