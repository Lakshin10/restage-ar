// ReStage furniture import tool.
//   1. Copy each model folder (e.g. sofa_scandi_3seat/sofa_scandi_3seat.dae + textures) and furniture.csv into Assets/ReStageInbox/
//   2. ReStage > Import Furniture
//      - creates Resources/ReStage/Models/<id>.prefab for every model (.dae / .fbx / .obj, or .glb/.gltf with glTFast installed)
//      - updates catalog.json: model path, real size from furniture.csv (else measured), front direction, default rules per category
//      - renders a thumbnail for the in-app furniture menu (Resources/ReStage/Thumbs/<id>.png)
//   3. ReStage > Furniture Gallery: check size / triangles / front direction; "Rotate 90°" fixes a model that faces the wrong way.
// At runtime the model is scaled to the catalog size and rendered double-sided (fixes SketchUp's reversed faces).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ReStage.Core;
using UnityEditor;
using UnityEngine;

namespace ReStage.EditorTools
{
    public static class FurnitureImporter
    {
        public const string Inbox = "Assets/ReStageInbox";
        public const string ModelsDir = "Assets/ReStage/Resources/ReStage/Models";
        public const string ThumbsDir = "Assets/ReStage/Resources/ReStage/Thumbs";
        public const string CatalogPath = "Assets/ReStage/Resources/ReStage/catalog.json";
        static readonly string[] ModelExt = { ".dae", ".fbx", ".obj", ".glb", ".gltf", ".blend" };

        [MenuItem("ReStage/Import Furniture (from Assets/ReStageInbox)")]
        public static void ImportAll()
        {
            if (!AssetDatabase.IsValidFolder(Inbox))
            {
                Directory.CreateDirectory(Inbox);
                AssetDatabase.Refresh();
                EditorUtility.DisplayDialog("ReStage", $"Created {Inbox}. Copy the model folders (<id>/<id>.dae) and furniture.csv into it, then run this again.", "OK");
                return;
            }
            Directory.CreateDirectory(ModelsDir); Directory.CreateDirectory(ThumbsDir);

            var rows = ReadCsv();
            var models = FindModels();
            if (models.Count == 0) { EditorUtility.DisplayDialog("ReStage", $"No model files (.dae/.fbx/.obj/.glb) found under {Inbox}.", "OK"); return; }

            var catalog = LoadCatalogJson(out var items);
            var log = new List<string>();
            try
            {
                int k = 0;
                foreach (var (id, path) in models)
                {
                    EditorUtility.DisplayProgressBar("ReStage furniture import", id, k++ / (float)models.Count);
                    try { log.Add(ImportOne(id, path, rows.TryGetValue(id, out var row) ? row : null, items)); }
                    catch (Exception e) { log.Add($"{id}: FAILED {e.Message}"); Debug.LogException(e); }
                }
            }
            finally { EditorUtility.ClearProgressBar(); }

            SaveCatalogJson(catalog);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            MakeThumbnails(models.Select(m => m.id).ToList());
            Debug.Log("[ReStage] Furniture import\n" + string.Join("\n", log));
            FurnitureGallery.Open();
        }

        // ------------------------------------------------------------------ inbox
        static List<(string id, string path)> FindModels()
        {
            var list = new List<(string, string)>();
            foreach (var file in Directory.GetFiles(Inbox, "*.*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (!ModelExt.Contains(ext)) continue;
                string p = file.Replace('\\', '/');
                string dir = Path.GetFileName(Path.GetDirectoryName(p));
                string name = Path.GetFileNameWithoutExtension(p);
                // id = file name; if the file sits in a folder with another name (e.g. "model.dae" in sofa_x/), use the folder name
                string id = dir != null && dir != "ReStageInbox" && !string.Equals(dir, name, StringComparison.OrdinalIgnoreCase) && list.All(x => x.Item1 != dir) ? dir : name;
                id = id.Trim().Replace(' ', '_');
                if (list.Any(x => x.Item1 == id)) continue;
                list.Add((id, p));
            }
            return list;
        }

        static Dictionary<string, Csv.Row> ReadCsv()
        {
            var d = new Dictionary<string, Csv.Row>();
            foreach (var f in Directory.GetFiles(Inbox, "*.csv", SearchOption.AllDirectories))
                foreach (var r in Csv.Parse(File.ReadAllText(f)))
                {
                    string id = r.Get("id");
                    if (!string.IsNullOrEmpty(id)) d[id.Trim()] = r;
                }
            return d;
        }

        // ------------------------------------------------------------------ one model
        static string ImportOne(string id, string path, Csv.Row row, List<object> items)
        {
            if (AssetImporter.GetAtPath(path) is ModelImporter mi)
            {
                mi.useFileUnits = true;
                mi.globalScale = 1f;
                mi.importCameras = false;
                mi.importLights = false;
                mi.importAnimation = false;
                mi.animationType = ModelImporterAnimationType.None;
                mi.isReadable = false;
                mi.SaveAndReimport();
            }
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (asset == null) return $"{id}: could not load {path} (for .glb/.gltf install the glTFast package: com.unity.cloud.gltfast)";

            var inst = (GameObject)PrefabUtility.InstantiatePrefab(asset);
            inst.name = id;
            int tris = 0;
            foreach (var mf in inst.GetComponentsInChildren<MeshFilter>()) if (mf.sharedMesh != null) tris += (int)(mf.sharedMesh.triangles.Length / 3);
            foreach (var sk in inst.GetComponentsInChildren<SkinnedMeshRenderer>()) if (sk.sharedMesh != null) tris += sk.sharedMesh.triangles.Length / 3;
            var b = Measure(inst);
            string prefabPath = $"{ModelsDir}/{id}.prefab";
            PrefabUtility.SaveAsPrefabAsset(inst, prefabPath);
            UnityEngine.Object.DestroyImmediate(inst);

            // ---- catalog entry
            var item = items.Select(MiniJson.Obj).FirstOrDefault(x => MiniJson.Str(x, "id") == id);
            bool isNew = item == null;
            if (isNew) { item = new Dictionary<string, object> { ["id"] = id }; items.Add(item); }

            string category = row?.Get("category") ?? "";
            if (string.IsNullOrEmpty(category)) category = MiniJson.Str(item, "category") ?? GuessCategory(id);
            item["category"] = category;
            string name = row?.Get("name");
            if (!string.IsNullOrEmpty(name)) item["name"] = name; else if (!item.ContainsKey("name")) item["name"] = id.Replace('_', ' ');

            double rot = FrontToRotation(row?.Get("front"), out bool frontKnown);
            if (frontKnown || isNew || !item.ContainsKey("model_rot_deg")) item["model_rot_deg"] = rot;
            rot = MiniJson.Num(item, "model_rot_deg");

            // size: furniture.csv (real product size) > measured model bounds (after the front rotation)
            Vector3 measured = Rotated(b.size, (float)rot);
            double w = Cm(row, "width_cm"), d = Cm(row, "depth_cm"), h = Cm(row, "height_cm");
            string sizeNote = "from furniture.csv";
            if (w <= 0 || d <= 0 || h <= 0)
            {
                w = w > 0 ? w : measured.x; d = d > 0 ? d : measured.z; h = h > 0 ? h : measured.y;
                sizeNote = "measured from the model";
            }
            item["size"] = new List<object> { Math.Round(w, 3), Math.Round(d, 3), Math.Round(h, 3) };
            item["model"] = id;
            item["model_fit"] = "stretch";
            ApplyCategoryDefaults(item, category, isNew);
            if (row != null)
            {
                if (!string.IsNullOrEmpty(row.Get("source_url"))) item["source_url"] = row.Get("source_url");
                if (!string.IsNullOrEmpty(row.Get("author"))) item["author"] = row.Get("author");
                if (!string.IsNullOrEmpty(row.Get("style"))) item["style"] = row.Get("style");
            }

            // sanity: model proportions vs real size
            string warn = "";
            if (measured.x > 1e-3f && measured.z > 1e-3f)
            {
                double rw = w / measured.x, rd = d / measured.z, rh = h / Math.Max(1e-3, measured.y);
                double spread = Math.Max(rw, Math.Max(rd, rh)) / Math.Min(rw, Math.Min(rd, rh));
                if (spread > 1.35) warn += $" WARNING: model proportions differ from the real size by {spread:0.0}x (wrong front direction, or extra objects in the file?)";
                double scale = (rw + rd + rh) / 3;
                if (scale > 5 || scale < 0.2) warn += $" NOTE: model units look off (scale x{scale:0.00}); it is rescaled to the real size anyway.";
            }
            if (tris > 60000) warn += $" WARNING: {tris} triangles is heavy for the phone (aim < 30k).";
            return $"{id}: {(isNew ? "NEW" : "updated")} {category}, size {w:0.00}×{d:0.00}×{h:0.00} m ({sizeNote}), rot {rot:0}°, {tris} tris.{warn}";
        }

        static double Cm(Csv.Row row, string key)
        {
            if (row == null) return 0;
            return double.TryParse(row.Get(key).Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 ? v / 100.0 : 0;
        }

        static Bounds Measure(GameObject go)
        {
            var rends = go.GetComponentsInChildren<Renderer>();
            if (rends.Length == 0) return new Bounds(Vector3.zero, Vector3.one);
            var b = rends[0].bounds;
            foreach (var r in rends) b.Encapsulate(r.bounds);
            return b;
        }

        static Vector3 Rotated(Vector3 size, float deg)
        {
            bool swap = Mathf.Abs(Mathf.Repeat(deg, 180f) - 90f) < 1f;
            return swap ? new Vector3(size.z, size.y, size.x) : size;
        }

        /// <summary>"front" as seen in the 3D Warehouse default view -> rotation that makes the model's front face +Z.</summary>
        static double FrontToRotation(string front, out bool known)
        {
            known = true;
            switch ((front ?? "").Trim().ToLowerInvariant())
            {
                case "facing viewer": case "viewer": case "front": case "toward": case "towards viewer": return 180;
                case "away": case "back": case "away from viewer": return 0;
                case "left": return 90;
                case "right": return -90;
                default: known = false; return 180;
            }
        }

        static string GuessCategory(string id)
        {
            string[] cats = { "coffee_table", "dining_table", "dining_chair", "desk_chair", "tv_unit", "nightstand", "bookshelf", "wardrobe", "armchair", "sofa", "bed", "desk", "lamp", "plant", "rug" };
            foreach (var c in cats) if (id.Contains(c)) return c;
            return "misc";
        }

        /// <summary>Rules the solver/validator need per category (only filled for new items; existing entries keep theirs).</summary>
        static void ApplyCategoryDefaults(Dictionary<string, object> item, string category, bool isNew)
        {
            if (!isNew && item.ContainsKey("clearance")) return;
            List<object> Cl(params (string side, double depth)[] z) => z.Select(c => (object)new Dictionary<string, object> { ["side"] = c.side, ["depth"] = c.depth }).ToList();
            bool wall = false, anchor = false; List<object> cl = new List<object>(); string layer = "object";
            switch (category)
            {
                case "sofa": wall = anchor = true; cl = Cl(("front", 0.75)); break;
                case "armchair": cl = Cl(("front", 0.5)); break;
                case "tv_unit": wall = anchor = true; cl = Cl(("front", 0.5)); break;
                case "dining_chair": cl = Cl(("back", 0.35)); break;
                case "bed": wall = anchor = true; cl = Cl(("left", 0.55), ("right", 0.55), ("front", 0.6)); break;
                case "nightstand": wall = true; break;
                case "wardrobe": wall = anchor = true; cl = Cl(("front", 0.7)); break;
                case "desk": wall = anchor = true; cl = Cl(("front", 0.75)); break;
                case "bookshelf": wall = true; cl = Cl(("front", 0.6)); break;
                case "plant": wall = true; break;
                case "rug": layer = "floor"; break;
            }
            item["against_wall"] = wall;
            item["anchor"] = anchor;
            item["clearance"] = cl;
            item["layer"] = layer;
            if (!item.ContainsKey("color")) item["color"] = "#B0A99F";
        }

        // ------------------------------------------------------------------ catalog json
        public static Dictionary<string, object> LoadCatalogJson(out List<object> items)
        {
            var root = MiniJson.Obj(MiniJson.Parse(File.ReadAllText(CatalogPath)));
            items = MiniJson.Arr(MiniJson.Get(root, "items"));
            if (items == null) { items = new List<object>(); root["items"] = items; }
            return root;
        }

        public static void SaveCatalogJson(Dictionary<string, object> root)
        {
            File.WriteAllText(CatalogPath, MiniJson.Serialize(root, true));
            AssetDatabase.ImportAsset(CatalogPath);
        }

        // ------------------------------------------------------------------ thumbnails
        [MenuItem("ReStage/Make Furniture Thumbnails")]
        public static void MakeAllThumbnails()
        {
            var ids = Directory.Exists(ModelsDir) ? Directory.GetFiles(ModelsDir, "*.prefab").Select(Path.GetFileNameWithoutExtension).ToList() : new List<string>();
            MakeThumbnails(ids);
        }

        public static void MakeThumbnails(List<string> ids)
        {
            LoadCatalogJson(out var items);
            Directory.CreateDirectory(ThumbsDir);
            const int layer = 31;
            var origin = new Vector3(0, -500, 0);
            var rt = new RenderTexture(256, 256, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            var camGo = new GameObject("ReStage thumb camera") { hideFlags = HideFlags.HideAndDontSave };
            var cam = camGo.AddComponent<Camera>();
            cam.enabled = false; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.86f, 0.87f, 0.88f);
            cam.fieldOfView = 30f; cam.nearClipPlane = 0.05f; cam.farClipPlane = 100f; cam.cullingMask = 1 << layer; cam.targetTexture = rt;
            var lightGo = new GameObject("ReStage thumb light") { hideFlags = HideFlags.HideAndDontSave };
            var light = lightGo.AddComponent<Light>(); light.type = LightType.Directional; light.intensity = 1.3f; light.cullingMask = 1 << layer;
            lightGo.transform.rotation = Quaternion.Euler(40, 150, 0);
            var shader = Shader.Find(MaterialLibrary.FurnitureShader);
            var tex = new Texture2D(256, 256, TextureFormat.RGBA32, false);
            try
            {
                foreach (var id in ids)
                {
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{ModelsDir}/{id}.prefab");
                    if (prefab == null) continue;
                    var item = items.Select(MiniJson.Obj).FirstOrDefault(x => MiniJson.Str(x, "id") == id);
                    float rot = (float)MiniJson.Num(item, "model_rot_deg");
                    var go = UnityEngine.Object.Instantiate(prefab);
                    go.hideFlags = HideFlags.HideAndDontSave;
                    go.transform.position = origin;
                    go.transform.rotation = Quaternion.Euler(0, rot, 0) * prefab.transform.rotation;   // keep the Z-up -> Y-up root rotation
                    foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
                    // same material conversion as the app (imported Standard materials are pink in URP)
                    var temp = new List<Material>();
                    foreach (var r in go.GetComponentsInChildren<Renderer>())
                    {
                        var mats = r.sharedMaterials;
                        for (int i = 0; i < mats.Length; i++)
                        {
                            var src = mats[i]; if (src == null || shader == null) continue;
                            var dst = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                            Color c = src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : src.HasProperty("_Color") ? src.GetColor("_Color") : Color.white;
                            Texture tx = src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") : src.HasProperty("_MainTex") ? src.GetTexture("_MainTex") : null;
                            dst.SetColor("_BaseColor", new Color(c.r, c.g, c.b, 1)); if (tx != null) dst.SetTexture("_BaseMap", tx);
                            dst.SetFloat("_Cull", 0); mats[i] = dst; temp.Add(dst);
                        }
                        r.sharedMaterials = mats;
                    }
                    var b = Measure(go);
                    float rad = Mathf.Max(b.extents.magnitude, 0.05f);
                    // camera in front of the item (+Z side), slightly left and above
                    var dir = Quaternion.Euler(-22, -30, 0) * Vector3.forward;   // pointing up/back toward +Z
                    var camDir = new Vector3(dir.x, Mathf.Abs(dir.y), Mathf.Abs(dir.z)).normalized;
                    cam.transform.position = b.center + camDir * (rad / Mathf.Sin(15f * Mathf.Deg2Rad));
                    cam.transform.LookAt(b.center);
                    cam.Render();
                    var prev = RenderTexture.active; RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, 256, 256), 0, 0); tex.Apply();
                    RenderTexture.active = prev;
                    File.WriteAllBytes($"{ThumbsDir}/{id}.png", tex.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(go);
                    foreach (var m in temp) UnityEngine.Object.DestroyImmediate(m);
                }
            }
            catch (Exception e) { Debug.LogWarning("[ReStage] thumbnails: " + e.Message + " (the menu falls back to color tiles)"); }
            finally
            {
                UnityEngine.Object.DestroyImmediate(camGo); UnityEngine.Object.DestroyImmediate(lightGo);
                UnityEngine.Object.DestroyImmediate(tex); rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
            }
            AssetDatabase.Refresh();
        }
    }

    /// <summary>ReStage > Furniture Gallery: imported models with thumbnail, size, triangles; rotate to fix the front direction.</summary>
    public class FurnitureGallery : EditorWindow
    {
        Vector2 m_Scroll;
        List<Dictionary<string, object>> m_Items = new List<Dictionary<string, object>>();

        [MenuItem("ReStage/Furniture Gallery")]
        public static void Open() { var w = GetWindow<FurnitureGallery>("ReStage Furniture"); w.Reload(); }

        void Reload()
        {
            FurnitureImporter.LoadCatalogJson(out var items);
            m_Items = items.Select(MiniJson.Obj).Where(x => !string.IsNullOrEmpty(MiniJson.Str(x, "model"))).ToList();
        }

        void OnGUI()
        {
            EditorGUILayout.HelpBox("Each thumbnail should show the FRONT of the item (seat of a sofa, doors of a wardrobe, screen of a TV). " +
                                    "If not, press Rotate 90° until it does. Sizes come from furniture.csv; the model is stretched to them.", MessageType.Info);
            if (GUILayout.Button("Reload")) Reload();
            m_Scroll = EditorGUILayout.BeginScrollView(m_Scroll);
            foreach (var it in m_Items)
            {
                string id = MiniJson.Str(it, "id");
                EditorGUILayout.BeginHorizontal("box");
                var thumb = AssetDatabase.LoadAssetAtPath<Texture2D>($"{FurnitureImporter.ThumbsDir}/{id}.png");
                GUILayout.Label(thumb != null ? (Texture)thumb : Texture2D.grayTexture, GUILayout.Width(96), GUILayout.Height(96));
                EditorGUILayout.BeginVertical();
                var size = MiniJson.NumArray(MiniJson.Get(it, "size")) ?? new double[] { 0, 0, 0 };
                EditorGUILayout.LabelField(id, EditorStyles.boldLabel);
                EditorGUILayout.LabelField($"{MiniJson.Str(it, "category")}  ·  {size[0] * 100:0} × {size[1] * 100:0} × {size[2] * 100:0} cm  ·  front rotation {MiniJson.Num(it, "model_rot_deg"):0}°");
                EditorGUILayout.LabelField($"against wall: {MiniJson.Bool(it, "against_wall")}   author: {MiniJson.Str(it, "author", "-")}");
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Rotate 90°", GUILayout.Width(100))) Rotate(id, 90);
                if (GUILayout.Button("Select prefab", GUILayout.Width(110)))
                    Selection.activeObject = AssetDatabase.LoadAssetAtPath<GameObject>($"{FurnitureImporter.ModelsDir}/{id}.prefab");
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
        }

        void Rotate(string id, double deg)
        {
            var root = FurnitureImporter.LoadCatalogJson(out var items);
            var item = items.Select(MiniJson.Obj).FirstOrDefault(x => MiniJson.Str(x, "id") == id);
            if (item == null) return;
            double rot = MiniJson.Num(item, "model_rot_deg") + deg;
            rot = ((rot % 360) + 360) % 360;
            item["model_rot_deg"] = rot;
            // The catalog size is the item's real width x depth x height and does not change when the model turns.
            // (If the size was measured from the model because furniture.csv had no sizes, run Import again after rotating.)
            FurnitureImporter.SaveCatalogJson(root);
            FurnitureImporter.MakeThumbnails(new List<string> { id });
            Reload();
            Repaint();
        }
    }
}