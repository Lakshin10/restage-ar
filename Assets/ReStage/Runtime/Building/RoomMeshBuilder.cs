// ReStage: builds floor, wall and ceiling meshes for a room in its local plan frame (plan x -> X, plan y -> Z, up = Y).
// UVs are in meters so textures tile at real-world scale.
using System.Collections.Generic;
using ReStage.Core;
using UnityEngine;

namespace ReStage
{
    public static class RoomMeshBuilder
    {
        public static Mesh Floor(Room room, float y = 0f, bool faceUp = true)
        {
            var poly = room.floorPolygon;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            foreach (var p in poly) { verts.Add(Plan.ToLocal(p, y)); uvs.Add(new Vector2((float)p.x, (float)p.y)); }
            var idx = Geo.Triangulate(poly);
            var tris = new List<int>();
            Vector3 want = faceUp ? Vector3.up : Vector3.down;
            for (int i = 0; i < idx.Count; i += 3) AddTri(verts, tris, idx[i], idx[i + 1], idx[i + 2], want);
            var m = new Mesh { name = $"{room.id}_floor" };
            m.SetVertices(verts); m.SetUVs(0, uvs); m.SetTriangles(tris, 0);
            var normals = new Vector3[verts.Count];
            for (int i = 0; i < normals.Length; i++) normals[i] = want;
            m.normals = normals;
            m.RecalculateBounds();
            return m;
        }

        /// <summary>Wall mesh for one wall: solid pieces around openings, facing into the room.</summary>
        public static Mesh Wall(Room room, int wallIndex)
        {
            var pieces = WallGeometry.Pieces(room, wallIndex);
            Vec2 a = room.WallStart(wallIndex), dir = room.WallDir(wallIndex), nIn = room.WallInwardNormal(wallIndex);
            Vector3 normal = Plan.ToLocal(nIn).normalized;
            var verts = new List<Vector3>(); var uvs = new List<Vector2>(); var norms = new List<Vector3>(); var tris = new List<int>();
            foreach (var pc in pieces)
            {
                int b = verts.Count;
                Vec2 p0 = a + dir * pc.u0, p1 = a + dir * pc.u1;
                verts.Add(Plan.ToLocal(p0, (float)pc.v0)); uvs.Add(new Vector2((float)pc.u0, (float)pc.v0));
                verts.Add(Plan.ToLocal(p1, (float)pc.v0)); uvs.Add(new Vector2((float)pc.u1, (float)pc.v0));
                verts.Add(Plan.ToLocal(p1, (float)pc.v1)); uvs.Add(new Vector2((float)pc.u1, (float)pc.v1));
                verts.Add(Plan.ToLocal(p0, (float)pc.v1)); uvs.Add(new Vector2((float)pc.u0, (float)pc.v1));
                for (int k = 0; k < 4; k++) norms.Add(normal);
                AddTri(verts, tris, b, b + 1, b + 2, normal);
                AddTri(verts, tris, b, b + 2, b + 3, normal);
            }
            var m = new Mesh { name = $"{room.id}_wall{wallIndex}" };
            m.SetVertices(verts); m.SetUVs(0, uvs); m.SetNormals(norms); m.SetTriangles(tris, 0);
            m.RecalculateBounds();
            return m;
        }

        /// <summary>Thin outline quads on the floor along each wall (capture preview).</summary>
        public static Mesh GhostWalls(IList<Vector3> cornersLocal, float height, bool closed)
        {
            var verts = new List<Vector3>(); var tris = new List<int>(); var cols = new List<Color>();
            int n = cornersLocal.Count;
            int edges = closed ? n : n - 1;
            for (int i = 0; i < edges; i++)
            {
                Vector3 a = cornersLocal[i], b = cornersLocal[(i + 1) % n];
                int k = verts.Count;
                verts.Add(a); verts.Add(b); verts.Add(b + Vector3.up * height); verts.Add(a + Vector3.up * height);
                for (int c = 0; c < 4; c++) cols.Add(new Color(1, 1, 1, c < 2 ? 1f : 0.35f));
                tris.AddRange(new[] { k, k + 1, k + 2, k, k + 2, k + 3 });
            }
            var m = new Mesh { name = "ghost_walls" };
            m.SetVertices(verts); m.SetColors(cols); m.SetTriangles(tris, 0);
            m.RecalculateBounds();
            return m;
        }

        /// <summary>Adds triangle (i0,i1,i2), flipping the winding if needed so that its front face points along 'want'.</summary>
        static void AddTri(List<Vector3> v, List<int> tris, int i0, int i1, int i2, Vector3 want)
        {
            // Unity treats clockwise winding (seen from the viewer) as front-facing; for such a triangle
            // Vector3.Cross(b - a, c - a) points toward the viewer.
            Vector3 n = Vector3.Cross(v[i1] - v[i0], v[i2] - v[i0]);
            if (Vector3.Dot(n, want) >= 0) { tris.Add(i0); tris.Add(i1); tris.Add(i2); }
            else { tris.Add(i0); tris.Add(i2); tris.Add(i1); }
        }

        /// <summary>Flat rectangle (local XZ) with vertex color, e.g. footprints and clearance zones.</summary>
        public static Mesh FlatRect(float x0, float z0, float x1, float z1, float y = 0.004f)
        {
            var m = new Mesh { name = "flat_rect" };
            m.vertices = new[] { new Vector3(x0, y, z0), new Vector3(x1, y, z0), new Vector3(x1, y, z1), new Vector3(x0, y, z1) };
            m.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            m.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            m.RecalculateBounds();
            return m;
        }
    }
}
