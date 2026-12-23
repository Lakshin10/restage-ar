// ReStage: raycast helpers on top of AR Foundation (floor taps, ceiling taps, wall-corner snapping, virtual surfaces).
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace ReStage
{
    public class ARHitHelper
    {
        readonly ARRaycastManager m_Raycast;
        readonly ARPlaneManager m_Planes;
        readonly Camera m_Cam;
        static readonly List<ARRaycastHit> s_Hits = new List<ARRaycastHit>();

        /// <summary>World height of the floor once known (first floor tap or the lowest large horizontal plane).</summary>
        public float? FloorY;

        public ARHitHelper(ARRaycastManager rm, ARPlaneManager pm, Camera cam) { m_Raycast = rm; m_Planes = pm; m_Cam = cam; }

        public Camera Cam => m_Cam;

        public Ray ScreenRay(Vector2 screen) => m_Cam.ScreenPointToRay(screen);

        /// <summary>Point on the floor under a screen position. Uses detected floor planes first, then the known floor height
        /// (so corners outside the detected plane polygon still work), then a best guess below the camera.</summary>
        /// <summary>Once true (after the first corner is placed) the floor height no longer changes.</summary>
        public bool FloorLocked;

        /// <summary>A horizontal plane counts as floor only if it is well below the phone (desks/beds are excluded).</summary>
        public const float MinFloorDropBelowCamera = 0.9f;

        /// <summary>Until locked, the floor is the LOWEST large horizontal plane that is well below the phone.
        /// (ARKit often finds a desk or bed first; picking the first plane put the "floor" at table height.)</summary>
        public void RefreshFloor()
        {
            if (FloorLocked) return;
            var low = LowestHorizontalPlaneY();
            if (low.HasValue) FloorY = low.Value;
        }

        public bool RaycastFloor(Vector2 screen, out Vector3 point, out bool fromPlane)
        {
            fromPlane = false;
            RefreshFloor();
            float camY = m_Cam.transform.position.y;
            if (m_Raycast != null && m_Raycast.Raycast(screen, s_Hits, TrackableType.PlaneWithinPolygon | TrackableType.PlaneWithinInfinity))
            {
                foreach (var h in s_Hits)
                {
                    var plane = m_Planes != null ? m_Planes.GetPlane(h.trackableId) : null;
                    if (plane != null && plane.alignment != PlaneAlignment.HorizontalUp) continue;
                    float hy = h.pose.position.y;
                    // only the floor: skip tables/beds/sofas
                    if (FloorY.HasValue ? Mathf.Abs(hy - FloorY.Value) > 0.15f : hy > camY - MinFloorDropBelowCamera) continue;
                    point = h.pose.position;
                    if (!FloorY.HasValue) FloorY = hy;
                    point.y = FloorY.Value;
                    fromPlane = true;
                    return true;
                }
            }
            float y = FloorY ?? camY - 1.4f;
            return RayPlane(ScreenRay(screen), y, out point);
        }

        public static bool RayPlane(Ray r, float y, out Vector3 p)
        {
            p = default;
            if (Mathf.Abs(r.direction.y) < 1e-4f) return false;
            float t = (y - r.origin.y) / r.direction.y;
            if (t <= 0 || t > 50f) return false;
            p = r.origin + r.direction * t;
            return true;
        }

        public float? LowestHorizontalPlaneY()
        {
            if (m_Planes == null) return null;
            float? best = null;
            foreach (var p in m_Planes.trackables)
            {
                if (p.alignment != PlaneAlignment.HorizontalUp) continue;
                if (p.size.x * p.size.y < 0.5f) continue;
                float y = p.center.y;
                if (m_Cam != null && y > m_Cam.transform.position.y - MinFloorDropBelowCamera) continue;   // desk, bed, sofa
                if (!best.HasValue || y < best.Value) best = y;
            }
            return best;
        }

        /// <summary>Ceiling height above the floor from a tap on a detected downward-facing plane (LiDAR devices usually find one).</summary>
        public bool RaycastCeilingHeight(Vector2 screen, out float height)
        {
            height = 0;
            if (!FloorY.HasValue || m_Raycast == null) return false;
            if (m_Raycast.Raycast(screen, s_Hits, TrackableType.PlaneWithinPolygon | TrackableType.PlaneWithinInfinity))
                foreach (var h in s_Hits)
                {
                    var plane = m_Planes != null ? m_Planes.GetPlane(h.trackableId) : null;
                    if (plane == null || plane.alignment != PlaneAlignment.HorizontalDown) continue;
                    height = h.pose.position.y - FloorY.Value;
                    if (height > 1.8f && height < 5f) return true;
                }
            return false;
        }

        /// <summary>Snaps a floor point to detected vertical planes (wall corners). Two walls: their intersection line;
        /// one wall: projection onto it. Without vertical planes (white walls, no LiDAR) the point is returned unchanged.</summary>
        public Vector3 SnapToWalls(Vector3 p, float maxDist, out int snappedWalls)
        {
            snappedWalls = 0;
            if (m_Planes == null) return p;
            var near = new List<Plane>();
            foreach (var pl in m_Planes.trackables)
            {
                if (pl.alignment != PlaneAlignment.Vertical) continue;
                var inf = new Plane(pl.normal, pl.center);
                if (Mathf.Abs(inf.GetDistanceToPoint(p)) > maxDist) continue;
                // must be roughly within the plane's horizontal extent (with margin)
                var local = pl.transform.InverseTransformPoint(p);
                if (Mathf.Abs(local.x) > pl.size.x * 0.5f + maxDist + 0.3f) continue;
                bool dup = false;
                foreach (var q in near) if (Vector3.Dot(q.normal, inf.normal) > 0.98f && Mathf.Abs(q.GetDistanceToPoint(pl.center)) < 0.05f) dup = true;
                if (!dup) near.Add(inf);
            }
            if (near.Count == 0) return p;
            // try the best pair of non-parallel planes
            for (int i = 0; i < near.Count; i++)
                for (int j = i + 1; j < near.Count; j++)
                {
                    Vector3 n1 = Flat(near[i].normal), n2 = Flat(near[j].normal);
                    if (Mathf.Abs(Vector3.Dot(n1, n2)) > 0.5f) continue;
                    // solve n1.x*x + n1.z*z = -d1 ; n2.x*x + n2.z*z = -d2  (planes are vertical)
                    float d1 = -Vector3.Dot(n1, near[i].ClosestPointOnPlane(p)), d2 = -Vector3.Dot(n2, near[j].ClosestPointOnPlane(p));
                    float det = n1.x * n2.z - n1.z * n2.x;
                    if (Mathf.Abs(det) < 1e-4f) continue;
                    float x = (-d1 * n2.z + d2 * n1.z) / det;
                    float z = (-d2 * n1.x + d1 * n2.x) / det;
                    var c = new Vector3(x, p.y, z);
                    if ((c - p).magnitude <= maxDist * 1.5f) { snappedWalls = 2; return c; }
                }
            var only = near[0];
            var proj = only.ClosestPointOnPlane(p);
            proj.y = p.y;
            snappedWalls = 1;
            return proj;
        }

        static Vector3 Flat(Vector3 n) { n.y = 0; return n.normalized; }

        /// <summary>Raycast against ReStage's virtual walls/floors (MeshColliders with SurfaceTag) and furniture.</summary>
        public bool RaycastVirtual(Vector2 screen, out RaycastHit hit, float maxDist = 30f)
        {
            return Physics.Raycast(ScreenRay(screen), out hit, maxDist, ~0, QueryTriggerInteraction.Ignore);
        }

        /// <summary>Any surface: virtual geometry first, then AR planes, then the floor height.</summary>
        public bool RaycastAny(Vector2 screen, out Vector3 point)
        {
            if (RaycastVirtual(screen, out var hit)) { point = hit.point; return true; }
            if (m_Raycast != null && m_Raycast.Raycast(screen, s_Hits, TrackableType.PlaneWithinPolygon | TrackableType.FeaturePoint))
            { point = s_Hits[0].pose.position; return true; }
            return RaycastFloor(screen, out point, out _);
        }
    }
}