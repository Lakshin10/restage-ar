// ReStage: creates furniture GameObjects from catalog specs. Uses a model from Resources/ReStage/Models/<model> when one
// is set (e.g. a GLB imported with glTFast), scaled to the catalog's real dimensions; otherwise builds a simple
// procedural placeholder per category, so the whole pipeline works before any assets are chosen.
using ReStage.Core;
using UnityEngine;

namespace ReStage
{
    /// <summary>Attached to each furniture root. Front of the item = local +Z; pivot at the footprint center on the floor.</summary>
    public class FurnitureInstance : MonoBehaviour
    {
        public string roomId;
        public string styleId;
        public FurnitureSpec spec;
        public FurniturePlacement placement;
        Renderer[] m_Renderers;
        MaterialPropertyBlock m_Mpb;
        GameObject m_Footprint;
        Material m_FootprintMat;

        public void Init(string room, string style, FurnitureSpec s, FurniturePlacement p)
        {
            roomId = room; styleId = style; spec = s; placement = p;
            m_Renderers = GetComponentsInChildren<Renderer>(true);
        }

        public void ApplyPlacement()
        {
            transform.localPosition = Plan.ToLocal(placement.x, placement.y);
            transform.localRotation = Plan.RotationFromPlanDeg(placement.rotDeg);
            transform.localScale = Vector3.one * (float)(placement.scale > 0 ? placement.scale : 1.0);
        }

        /// <summary>Tints placeholder materials and shows a footprint rectangle (works for imported models too).</summary>
        public void SetHighlight(Color c, float amount, bool footprint)
        {
            if (m_Mpb == null) m_Mpb = new MaterialPropertyBlock();
            foreach (var r in m_Renderers)
            {
                if (r == null || r.gameObject == m_Footprint) continue;
                r.GetPropertyBlock(m_Mpb);
                m_Mpb.SetColor("_Tint", new Color(c.r, c.g, c.b, amount));
                r.SetPropertyBlock(m_Mpb);
            }
            if (footprint && m_Footprint == null)
            {
                float hx = (float)spec.width * 0.5f + 0.04f, hz = (float)spec.depth * 0.5f + 0.04f;
                m_Footprint = new GameObject("footprint");
                m_Footprint.transform.SetParent(transform, false);
                m_Footprint.AddComponent<MeshFilter>().sharedMesh = RoomMeshBuilder.FlatRect(-hx, -hz, hx, hz, 0.006f);
                m_FootprintMat = MaterialLibrary.Unlit(c);
                m_Footprint.AddComponent<MeshRenderer>().sharedMaterial = m_FootprintMat;
            }
            if (m_Footprint != null)
            {
                m_Footprint.SetActive(footprint);
                if (footprint) m_FootprintMat.SetColor("_Color", new Color(c.r, c.g, c.b, 0.45f));
            }
        }
    }

    public static class FurnitureFactory
    {
        static Mesh s_cube, s_cyl, s_sphere;

        static void EnsureMeshes()
        {
            s_cube = Prims.Cube; s_cyl = Prims.Cylinder; s_sphere = Prims.Sphere;
        }

        public static FurnitureInstance Create(FurnitureSpec spec, FurniturePlacement placement, string roomId, string styleId, Transform parent)
        {
            EnsureMeshes();
            var root = new GameObject($"{placement.role ?? spec.id} ({spec.id})");
            root.transform.SetParent(parent, false);

            bool built = false;
            if (!string.IsNullOrEmpty(spec.model))
                built = TryModel(spec, root.transform);
            if (!built) BuildPlaceholder(spec, root.transform);

            var col = root.AddComponent<BoxCollider>();
            col.size = new Vector3((float)spec.width, Mathf.Max(0.05f, (float)spec.height), (float)spec.depth);
            col.center = new Vector3(0, col.size.y * 0.5f, 0);

            var fi = root.AddComponent<FurnitureInstance>();
            fi.Init(roomId, styleId, spec, placement);
            fi.ApplyPlacement();
            return fi;
        }

        static bool TryModel(FurnitureSpec spec, Transform root)
        {
            string path = "ReStage/Models/" + System.IO.Path.ChangeExtension(spec.model, null);
            var prefab = Resources.Load<GameObject>(path);
            if (prefab == null) { Debug.LogWarning($"[ReStage] Model '{path}' for {spec.id} not found in Resources; using placeholder."); return false; }

            var pivot = new GameObject("model").transform;
            pivot.SetParent(root, false);
            var inst = Object.Instantiate(prefab, pivot);
            // keep the importer's own root rotation (Z-up SketchUp/Collada files come in with -90 deg about X) and add the yaw
            inst.transform.localRotation = Quaternion.Euler(0, (float)spec.modelRotDeg, 0) * prefab.transform.localRotation;
            foreach (var c in inst.GetComponentsInChildren<Collider>()) Object.Destroy(c);
            // Imported (.dae/.fbx) materials use Unity's built-in "Standard" shader, which URP can't draw (pink).
            // Convert every material to ReStage/FurnitureLit (always included in builds), keeping color + texture,
            // and render both sides: SketchUp/3D Warehouse models often have reversed faces.
            var converted = new System.Collections.Generic.Dictionary<Material, Material>();
            foreach (var r in inst.GetComponentsInChildren<Renderer>())
            {
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    var src = mats[i];
                    if (src == null) continue;
                    if (!converted.TryGetValue(src, out var dst))
                    {
                        dst = new Material(MaterialLibrary.FindShader(MaterialLibrary.FurnitureShader)) { name = src.name + " (ReStage)" };
                        Color c = src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : src.HasProperty("_Color") ? src.GetColor("_Color") : Color.white;
                        Texture t = src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") : src.HasProperty("_MainTex") ? src.GetTexture("_MainTex") : null;
                        dst.SetColor("_BaseColor", new Color(c.r, c.g, c.b, 1f));
                        if (t != null)
                        {
                            dst.SetTexture("_BaseMap", t);
                            var st = src.HasProperty("_MainTex") ? src.GetTextureScale("_MainTex") : Vector2.one;
                            var so = src.HasProperty("_MainTex") ? src.GetTextureOffset("_MainTex") : Vector2.zero;
                            dst.SetTextureScale("_BaseMap", st); dst.SetTextureOffset("_BaseMap", so);
                        }
                        dst.SetFloat("_Cull", 0f);
                        converted[src] = dst;
                    }
                    mats[i] = dst;
                }
                r.sharedMaterials = mats;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.TwoSided;
            }

            // bounds in pivot space
            var rends = inst.GetComponentsInChildren<Renderer>();
            if (rends.Length == 0) return true;
            Bounds b = default; bool first = true;
            foreach (var r in rends)
            {
                var mf = r.GetComponent<MeshFilter>();
                Bounds lb = mf != null && mf.sharedMesh != null ? mf.sharedMesh.bounds : r.localBounds;
                // transform the 8 corners into pivot space
                for (int i = 0; i < 8; i++)
                {
                    var corner = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var p = pivot.InverseTransformPoint(r.transform.TransformPoint(corner));
                    if (first) { b = new Bounds(p, Vector3.zero); first = false; } else b.Encapsulate(p);
                }
            }
            var target = new Vector3((float)spec.width, (float)spec.height, (float)spec.depth);
            var sz = new Vector3(Mathf.Max(b.size.x, 1e-4f), Mathf.Max(b.size.y, 1e-4f), Mathf.Max(b.size.z, 1e-4f));
            Vector3 scale = new Vector3(target.x / sz.x, target.y / sz.y, target.z / sz.z);
            if (spec.modelFit == "uniform") { float s = Mathf.Min(scale.x, scale.y, scale.z); scale = new Vector3(s, s, s); }
            pivot.localScale = scale;
            // center footprint on the origin and put the bottom on the floor
            pivot.localPosition = new Vector3(-b.center.x * scale.x, -b.min.y * scale.y, -b.center.z * scale.z);
            return true;
        }

        // ---------------------------------------------------------------- placeholders
        static void Part(Transform root, Mesh mesh, Vector3 center, Vector3 size, Color c)
        {
            var go = new GameObject("part");
            go.transform.SetParent(root, false);
            go.transform.localPosition = center;
            go.transform.localScale = size;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = MaterialLibrary.Furniture(c);
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            r.receiveShadows = true;
        }

        static void Box(Transform r, float cx, float cy, float cz, float sx, float sy, float sz, Color c) =>
            Part(r, s_cube, new Vector3(cx, cy, cz), new Vector3(sx, sy, sz), c);

        // cylinder primitive is 2 units tall
        static void Cyl(Transform r, float cx, float y0, float cz, float diameter, float height, Color c) =>
            Part(r, s_cyl, new Vector3(cx, y0 + height * 0.5f, cz), new Vector3(diameter, height * 0.5f, diameter), c);

        static void Legs(Transform r, float w, float d, float h, float inset, float t, Color c)
        {
            foreach (var sx in new[] { -1f, 1f })
                foreach (var sz in new[] { -1f, 1f })
                    Box(r, sx * (w * 0.5f - inset), h * 0.5f, sz * (d * 0.5f - inset), t, h, t, c);
        }

        static void BuildPlaceholder(FurnitureSpec spec, Transform root)
        {
            float w = (float)spec.width, d = (float)spec.depth, h = Mathf.Max(0.01f, (float)spec.height);
            Color c = ColorUtil.Hex(spec.color, new Color(0.7f, 0.68f, 0.64f));
            Color dark = c * 0.7f; dark.a = 1;
            Color light = Color.Lerp(c, Color.white, 0.25f);
            bool round = (spec.name ?? "").ToLowerInvariant().Contains("round");

            switch (spec.category)
            {
                case "sofa":
                case "armchair":
                {
                    if (spec.id.Contains("pouf")) { Cyl(root, 0, 0, 0, Mathf.Min(w, d), h, c); break; }
                    float seatH = h * 0.5f, arm = Mathf.Min(0.18f, w * 0.12f);
                    Box(root, 0, seatH * 0.5f, 0.02f * d, w, seatH, d * 0.96f, c);                         // base
                    Box(root, 0, seatH + 0.05f, 0.08f * d, w - 2 * arm, 0.1f, d * 0.7f, light);             // cushions
                    Box(root, 0, h * 0.5f + 0.05f, -d * 0.5f + d * 0.11f, w, h - 0.1f, d * 0.22f, c);      // back
                    Box(root, -w * 0.5f + arm * 0.5f, h * 0.36f, 0, arm, h * 0.72f, d, dark);               // arms
                    Box(root, w * 0.5f - arm * 0.5f, h * 0.36f, 0, arm, h * 0.72f, d, dark);
                    break;
                }
                case "bed":
                {
                    float frameH = Mathf.Min(0.3f, h * 0.5f);
                    Box(root, 0, frameH * 0.5f, 0, w, frameH, d, c);
                    Box(root, 0, frameH + 0.1f, 0.03f, w - 0.06f, 0.2f, d - 0.1f, new Color(0.95f, 0.94f, 0.92f));
                    Box(root, 0, frameH + 0.21f, 0.25f, w - 0.04f, 0.05f, d * 0.6f, light);                 // duvet
                    if (h > frameH + 0.3f) Box(root, 0, h * 0.5f, -d * 0.5f + 0.04f, w, h, 0.08f, dark);   // headboard
                    foreach (var sx in new[] { -1f, 1f })
                        Box(root, sx * w * 0.23f, frameH + 0.26f, -d * 0.5f + 0.3f, w * 0.38f, 0.1f, 0.32f, Color.white);
                    break;
                }
                case "coffee_table":
                case "dining_table":
                case "desk":
                {
                    if (round) Cyl(root, 0, h - 0.04f, 0, Mathf.Min(w, d), 0.04f, c);
                    else Box(root, 0, h - 0.02f, 0, w, 0.04f, d, c);
                    if (round) Cyl(root, 0, 0, 0, 0.08f, h - 0.04f, dark);
                    else Legs(root, w, d, h - 0.04f, 0.06f, 0.05f, dark);
                    if (spec.category == "desk") Box(root, w * 0.3f, h - 0.12f, 0, w * 0.35f, 0.14f, d * 0.9f, light); // drawer
                    break;
                }
                case "dining_chair":
                case "desk_chair":
                {
                    float seat = 0.46f;
                    Box(root, 0, seat, 0.02f, w, 0.05f, d * 0.9f, c);
                    Box(root, 0, (seat + h) * 0.5f, -d * 0.5f + 0.03f, w, h - seat, 0.04f, c);
                    if (spec.category == "desk_chair") { Cyl(root, 0, 0.05f, 0, 0.06f, seat - 0.05f, dark); Cyl(root, 0, 0, 0, w * 0.9f, 0.05f, dark); }
                    else Legs(root, w, d * 0.9f, seat - 0.025f, 0.04f, 0.035f, dark);
                    break;
                }
                case "tv_unit":
                {
                    float cab = Mathf.Min(0.55f, h * 0.45f);
                    Box(root, 0, cab * 0.5f, 0, w, cab, d, c);
                    float tvH = Mathf.Min(h - cab - 0.05f, w * 0.75f * 9f / 16f);
                    if (tvH > 0.1f)
                    {
                        Box(root, 0, cab + 0.04f, -0.02f, 0.25f, 0.06f, 0.18f, new Color(0.1f, 0.1f, 0.1f));
                        Box(root, 0, cab + 0.07f + tvH * 0.5f, -0.02f, tvH * 16f / 9f, tvH, 0.04f, new Color(0.06f, 0.06f, 0.07f));
                    }
                    break;
                }
                case "bookshelf":
                {
                    Box(root, -w * 0.5f + 0.015f, h * 0.5f, 0, 0.03f, h, d, c);
                    Box(root, w * 0.5f - 0.015f, h * 0.5f, 0, 0.03f, h, d, c);
                    Box(root, 0, h * 0.5f, -d * 0.5f + 0.01f, w, h, 0.02f, dark);
                    int shelves = Mathf.Max(3, Mathf.RoundToInt(h / 0.38f));
                    for (int k = 0; k <= shelves; k++) Box(root, 0, k * (h - 0.02f) / shelves + 0.01f, 0, w, 0.02f, d, c);
                    for (int k = 0; k < shelves; k++)   // books
                        Box(root, -w * 0.15f, k * (h - 0.02f) / shelves + 0.13f, 0, w * 0.55f, 0.22f, d * 0.7f, k % 2 == 0 ? new Color(0.55f, 0.35f, 0.3f) : new Color(0.3f, 0.4f, 0.5f));
                    break;
                }
                case "wardrobe":
                case "nightstand":
                {
                    Box(root, 0, h * 0.5f, 0, w, h, d, c);
                    Box(root, 0, h * 0.5f, d * 0.5f + 0.003f, 0.006f, h * 0.92f, 0.006f, dark);   // door split
                    if (spec.category == "nightstand") Cyl(root, 0.12f, h, 0.02f, 0.12f, 0.25f, light); // little lamp
                    break;
                }
                case "lamp":
                {
                    Cyl(root, 0, 0, 0, w * 0.7f, 0.03f, dark);
                    Cyl(root, 0, 0.03f, 0, 0.025f, h - 0.33f, dark);
                    Cyl(root, 0, h - 0.32f, 0, w, 0.32f, new Color(0.97f, 0.95f, 0.88f));
                    break;
                }
                case "plant":
                {
                    float pot = Mathf.Min(0.35f, h * 0.3f);
                    Cyl(root, 0, 0, 0, Mathf.Min(w, d) * 0.7f, pot, new Color(0.82f, 0.8f, 0.76f));
                    Part(root, s_sphere, new Vector3(0, pot + (h - pot) * 0.55f, 0), new Vector3(w, (h - pot) * 0.9f, d), c);
                    break;
                }
                case "rug":
                    Box(root, 0, 0.004f, 0, w, 0.008f, d, c);
                    break;
                default:
                    Box(root, 0, h * 0.5f, 0, w, h, d, c);
                    break;
            }
        }
    }
}