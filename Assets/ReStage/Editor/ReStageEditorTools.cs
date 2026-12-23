// ReStage editor tools:
//   ReStage > Setup Project                       (URP opaque texture + shadows, linear color, iOS camera text, checks)
//   ReStage > Build Simulation Environment (demo) (XR Simulation environment of the demo apartment, empty rooms + tape markers)
//   ReStage > Build Simulation Environment from JSON...
//   ReStage > Run Layout Solver Benchmark         (E2/E3 inside the Editor, CSV to the project root)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ReStage.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Pose = UnityEngine.Pose;

namespace ReStage.EditorTools
{
    public static class ReStageEditorTools
    {
        // ================================================================== project setup
        [MenuItem("ReStage/Setup Project")]
        public static void SetupProject()
        {
            var log = new List<string>();
            if (PlayerSettings.colorSpace != ColorSpace.Linear) { PlayerSettings.colorSpace = ColorSpace.Linear; log.Add("Color space -> Linear"); }
            if (string.IsNullOrEmpty(PlayerSettings.iOS.cameraUsageDescription))
            { PlayerSettings.iOS.cameraUsageDescription = "ReStage uses the camera to show the redesigned apartment in AR."; log.Add("iOS camera usage description set"); }
            if (Version.TryParse(PlayerSettings.iOS.targetOSVersionString, out var v) && v < new Version(15, 0))
            { PlayerSettings.iOS.targetOSVersionString = "15.0"; log.Add("iOS target -> 15.0"); }

            // ---- Android (ARCore) player settings
            try
            {
                var android = UnityEditor.Build.NamedBuildTarget.Android;
                if (string.IsNullOrEmpty(PlayerSettings.GetApplicationIdentifier(android)) || PlayerSettings.GetApplicationIdentifier(android).StartsWith("com.DefaultCompany"))
                { PlayerSettings.SetApplicationIdentifier(android, "com.nyu.restage"); log.Add("Android package name -> com.nyu.restage"); }
                PlayerSettings.productName = "ReStage";
                PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
                PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
                if ((int)PlayerSettings.Android.minSdkVersion < 24 && Enum.TryParse("AndroidApiLevel24", out AndroidSdkVersions min24))
                    PlayerSettings.Android.minSdkVersion = min24;
                PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
                log.Add("Android: IL2CPP, ARM64, OpenGLES3 only, min API >= 24, portrait");
            }
            catch (Exception e) { log.Add("Android settings: set by hand (" + e.Message + ")"); }

            var assets = new HashSet<UniversalRenderPipelineAsset>();
            if (GraphicsSettings.defaultRenderPipeline is UniversalRenderPipelineAsset d) assets.Add(d);
            for (int i = 0; i < QualitySettings.names.Length; i++)
                if (QualitySettings.GetRenderPipelineAssetAt(i) is UniversalRenderPipelineAsset q) assets.Add(q);
            if (assets.Count == 0) log.Add("ERROR: no URP asset assigned (Project Settings > Graphics). ReStage needs URP.");

            foreach (var a in assets)
            {
                a.supportsCameraOpaqueTexture = true;
                a.shadowDistance = Mathf.Max(a.shadowDistance, 12f);
                var so = new SerializedObject(a);
                SetInt(so, "m_OpaqueDownsampling", 0);       // None: full resolution camera image for the recolor shader
                SetBool(so, "m_MainLightShadowsSupported", true);
                SetBool(so, "m_SoftShadowsSupported", true);
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(a);
                log.Add($"URP asset '{a.name}': Opaque Texture ON, downsampling None, main light shadows ON");

                // AR background renderer feature present?
                var rdl = so.FindProperty("m_RendererDataList");
                bool hasAr = false;
                for (int i = 0; rdl != null && i < rdl.arraySize; i++)
                {
                    var rd = rdl.GetArrayElementAtIndex(i).objectReferenceValue as ScriptableRendererData;
                    if (rd != null && rd.rendererFeatures.Any(f => f != null && f.GetType().Name == "ARBackgroundRendererFeature")) hasAr = true;
                }
                if (!hasAr) log.Add($"WARNING: '{a.name}' renderer has no 'AR Background Renderer Feature'. Select the renderer asset > Add Renderer Feature > AR Background Renderer Feature.");
            }
            AssetDatabase.SaveAssets();

            log.Add("Manual checks: XR Plug-in Management > Android: Google ARCore ON; Windows/Editor: XR Simulation ON. " +
                    "AR Camera > AR Camera Manager > Render Mode: Before Opaques. Scene contains AR Session + XR Origin (Mobile AR) + ReStageApp.");
            Debug.Log("[ReStage] Setup Project\n - " + string.Join("\n - ", log));
            EditorUtility.DisplayDialog("ReStage setup", string.Join("\n\n", log), "OK");
        }

        static void SetInt(SerializedObject so, string prop, int v) { var p = so.FindProperty(prop); if (p != null) p.intValue = v; }
        static void SetBool(SerializedObject so, string prop, bool v) { var p = so.FindProperty(prop); if (p != null) p.boolValue = v; }

        [MenuItem("ReStage/Add ReStage To Open Scene")]
        public static void AddToScene()
        {
            if (UnityEngine.Object.FindAnyObjectByType<ReStageApp>() != null) { Debug.Log("[ReStage] ReStageApp already in the scene."); return; }
            var go = new GameObject("ReStage", typeof(ReStageApp));
            Undo.RegisterCreatedObjectUndo(go, "Add ReStage");
            Selection.activeGameObject = go;
            if (UnityEngine.Object.FindAnyObjectByType<Unity.XR.CoreUtils.XROrigin>() == null)
                EditorUtility.DisplayDialog("ReStage", "Added ReStageApp. The scene also needs an XR Origin: GameObject > XR > XR Origin (Mobile AR), and GameObject > XR > AR Session.", "OK");
        }

        // ================================================================== XR Simulation environment
        const string SimFolder = "Assets/ReStageSimulation";

        [MenuItem("ReStage/Build Simulation Environment (demo apartment)")]
        public static void BuildDemoSim()
        {
            var t = Resources.Load<TextAsset>("ReStage/demo_apartment");
            BuildSim(Apartment.FromJson(t.text), "ReStageDemoApartment");
        }

        [MenuItem("ReStage/Build Simulation Environment from JSON...")]
        public static void BuildSimFromJson()
        {
            string path = EditorUtility.OpenFilePanel("apartment.json", Application.dataPath, "json");
            if (string.IsNullOrEmpty(path)) return;
            BuildSim(Apartment.FromJson(File.ReadAllText(path)), "ReStage_" + Path.GetFileNameWithoutExtension(path));
        }

        static void BuildSim(Apartment apt, string name)
        {
            Directory.CreateDirectory(SimFolder);
            var meshAssetPath = $"{SimFolder}/{name}_meshes.asset";
            AssetDatabase.DeleteAsset(meshAssetPath);
            var meshHolder = new Mesh { name = name + " meshes" };
            AssetDatabase.CreateAsset(meshHolder, meshAssetPath);

            var lit = Shader.Find("Universal Render Pipeline/Lit");
            Material Mat(string n, Color c, float smooth = 0.2f)
            {
                var p = $"{SimFolder}/{name}_{n}.mat";
                var m = AssetDatabase.LoadAssetAtPath<Material>(p);
                if (m == null) { m = new Material(lit); AssetDatabase.CreateAsset(m, p); }
                m.SetColor("_BaseColor", c); m.SetFloat("_Smoothness", smooth);
                EditorUtility.SetDirty(m);
                return m;
            }
            var wallMat = Mat("wall", new Color(0.93f, 0.93f, 0.91f));      // plain white walls, like the real empty apartment
            var floorMat = Mat("floor", new Color(0.62f, 0.52f, 0.40f), 0.35f);
            var ceilMat = Mat("ceiling", new Color(0.96f, 0.96f, 0.96f));
            var tapeMat = Mat("tape", new Color(0.95f, 0.35f, 0.1f));
            var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

            var root = new GameObject(name);
            const float T = 0.12f; // wall thickness
            foreach (var room in apt.rooms)
            {
                var rgo = new GameObject(room.id); rgo.transform.SetParent(root.transform, false);
                // floor and ceiling from the polygon
                var floor = RoomMeshBuilder.Floor(room, 0f, true); floor.name = room.id + " floor";
                var ceil = RoomMeshBuilder.Floor(room, (float)room.ceilingHeight, false); ceil.name = room.id + " ceiling";
                AssetDatabase.AddObjectToAsset(floor, meshAssetPath);
                AssetDatabase.AddObjectToAsset(ceil, meshAssetPath);
                MeshGo(rgo.transform, "floor", floor, floorMat);
                MeshGo(rgo.transform, "ceiling", ceil, ceilMat);
                // walls as boxes behind the wall line, cut around openings
                for (int w = 0; w < room.WallCount; w++)
                {
                    Vec2 a = room.WallStart(w), dir = room.WallDir(w), n = room.WallInwardNormal(w);
                    float yaw = -(float)Geo.Deg(Math.Atan2(dir.y, dir.x));
                    foreach (var pc in WallGeometry.Pieces(room, w))
                    {
                        // extend horizontally by the thickness at both wall ends so corners close
                        double u0 = pc.u0 <= 1e-6 ? -T : pc.u0, u1 = pc.u1 >= room.WallLength(w) - 1e-6 ? room.WallLength(w) + T : pc.u1;
                        Vec2 c = a + dir * ((u0 + u1) * 0.5) - n * (T * 0.5);
                        var g = MeshGo(rgo.transform, $"wall {w}", cube, wallMat);
                        g.transform.localPosition = Plan.ToLocal(c, (float)((pc.v0 + pc.v1) * 0.5));
                        g.transform.localRotation = Quaternion.Euler(0, yaw, 0);
                        g.transform.localScale = new Vector3((float)(u1 - u0), (float)(pc.v1 - pc.v0), T);
                    }
                }
                // tape markers on the floor at each corner (for E1 practice in simulation)
                foreach (var p in room.floorPolygon)
                {
                    var tp = MeshGo(rgo.transform, "tape", cube, tapeMat);
                    tp.transform.localPosition = Plan.ToLocal(p, 0.001f);
                    tp.transform.localScale = new Vector3(0.05f, 0.002f, 0.05f);
                }
                var lightGo = new GameObject("room light");
                lightGo.transform.SetParent(rgo.transform, false);
                lightGo.transform.localPosition = Plan.ToLocal(Geo.Centroid(room.floorPolygon), (float)room.ceilingHeight - 0.2f);
                var l = lightGo.AddComponent<Light>(); l.type = LightType.Point; l.range = 6f; l.intensity = 1.2f;
            }
            var sun = new GameObject("sun"); sun.transform.SetParent(root.transform, false);
            sun.transform.rotation = Quaternion.Euler(50, -30, 0);
            var sl = sun.AddComponent<Light>(); sl.type = LightType.Directional; sl.intensity = 0.6f; sl.shadows = LightShadows.Soft;

            // XR Simulation environment component (found by reflection so this compiles without AR Foundation's simulation code)
            var envType = AppDomain.CurrentDomain.GetAssemblies().Select(asm => asm.GetType("UnityEngine.XR.Simulation.SimulationEnvironment", false)).FirstOrDefault(tp => tp != null);
            if (envType != null) root.AddComponent(envType);
            else Debug.LogWarning("[ReStage] SimulationEnvironment type not found; is AR Foundation 6 installed?");
            TrySetStartPose(root, envType, apt);

            string prefabPath = $"{SimFolder}/{name}.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            UnityEngine.Object.DestroyImmediate(root);
            AssetDatabase.SaveAssets();
            bool set = TrySetSimulationPreference(prefab);
            Selection.activeObject = prefab;
            string msg = $"Created {prefabPath}.\n\n" + (set ? "It is now the XR Simulation environment." :
                "Select it as the XR Simulation environment: Project Settings > XR Plug-in Management > XR Simulation > Environment Prefab (or the XR Environment overlay in the Scene view).") +
                "\n\nThe apartment plan origin is the world origin, so 'Load demo' places the redesign on it directly in the Editor (ReStageApp > Editor Skip Alignment).";
            Debug.Log("[ReStage] " + msg);
            EditorUtility.DisplayDialog("ReStage simulation environment", msg, "OK");
        }

        static GameObject MeshGo(Transform parent, string name, Mesh mesh, Material mat)
        {
            var g = new GameObject(name);
            g.transform.SetParent(parent, false);
            g.AddComponent<MeshFilter>().sharedMesh = mesh;
            g.AddComponent<MeshRenderer>().sharedMaterial = mat;
            g.AddComponent<MeshCollider>().sharedMesh = mesh;
            return g;
        }

        static void TrySetStartPose(GameObject root, Type envType, Apartment apt)
        {
            if (envType == null) return;
            var comp = root.GetComponent(envType);
            var origin = apt.GetRoom(apt.originRoom) ?? apt.rooms[0];
            var c = Geo.Centroid(origin.floorPolygon);
            var pose = new Pose(Plan.ToLocal(c, 1.5f), Quaternion.identity);
            foreach (var name in new[] { "m_CameraStartingPose", "cameraStartingPose" })
            {
                var f = envType.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (f != null && f.FieldType == typeof(Pose)) { f.SetValue(comp, pose); return; }
            }
        }

        static bool TrySetSimulationPreference(GameObject prefab)
        {
            try
            {
                var prefsType = AppDomain.CurrentDomain.GetAssemblies().Select(asm => asm.GetType("UnityEditor.XR.Simulation.XRSimulationPreferences", false)).FirstOrDefault(t => t != null);
                if (prefsType == null) return false;
                var inst = prefsType.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
                if (inst == null) return false;
                var f = prefsType.GetField("m_EnvironmentPrefab", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (f == null) return false;
                f.SetValue(inst, prefab);
                if (inst is UnityEngine.Object o) EditorUtility.SetDirty(o);
                AssetDatabase.SaveAssets();
                return true;
            }
            catch { return false; }
        }

        // ================================================================== solver benchmark in the Editor
        [MenuItem("ReStage/Run Layout Solver Benchmark (E2, E3)")]
        public static void Benchmark()
        {
            var apt = Apartment.FromJson(Resources.Load<TextAsset>("ReStage/demo_apartment").text);
            var cat = Catalog.FromJson(Resources.Load<TextAsset>("ReStage/catalog").text, Resources.Load<TextAsset>("ReStage/styles").text);
            var lines = new List<string> { "room,style,method,run,hard_violations,soft_violations,ms" };
            int seeds = 5, randomN = 100;
            try
            {
                int total = apt.rooms.Count * cat.styles.Count, k = 0;
                foreach (var room in apt.rooms)
                    foreach (var style in cat.styles)
                    {
                        EditorUtility.DisplayProgressBar("ReStage solver benchmark", $"{room.id} / {style.id}", k++ / (float)total);
                        for (int s = 0; s < seeds; s++)
                        {
                            var pr = LayoutProblem.Build(room, style.TemplateFor(room.type), cat);
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            var res = new LayoutSolver(pr, new SolverSettings { seed = 1000 + s }).Solve();
                            double ms = sw.Elapsed.TotalMilliseconds;
                            var rep = LayoutValidator.Validate(pr, res.poses, res.active);
                            lines.Add($"{room.id},{style.id},solver,{s},{rep.HardCount},{rep.violations.Count - rep.HardCount},{ms:0.0}");
                        }
                        for (int r = 0; r < randomN; r++)
                        {
                            var pr = LayoutProblem.Build(room, style.TemplateFor(room.type), cat);
                            var res = LayoutSolver.RandomBaseline(pr, 5000 + r);
                            var rep = LayoutValidator.Validate(pr, res.poses, res.active);
                            lines.Add($"{room.id},{style.id},random,{r},{rep.HardCount},{rep.violations.Count - rep.HardCount},0");
                        }
                    }
            }
            finally { EditorUtility.ClearProgressBar(); }
            string outPath = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "restage_solver_benchmark.csv");
            File.WriteAllLines(outPath, lines);
            var solver = lines.Skip(1).Where(l => l.Contains(",solver,")).Select(l => l.Split(',')).ToList();
            var random = lines.Skip(1).Where(l => l.Contains(",random,")).Select(l => l.Split(',')).ToList();
            string summary = $"Solver: {solver.Count(r => r[4] == "0") * 100.0 / solver.Count:0.0}% layouts with 0 hard violations, " +
                             $"mean {solver.Average(r => double.Parse(r[6], System.Globalization.CultureInfo.InvariantCulture)):0} ms.\n" +
                             $"Random: {random.Count(r => r[4] == "0") * 100.0 / random.Count:0.0}% with 0 hard violations, mean {random.Average(r => double.Parse(r[4])):0.0} hard violations.\n\n{outPath}";
            Debug.Log("[ReStage] " + summary);
            EditorUtility.DisplayDialog("ReStage solver benchmark", summary, "OK");
        }
    }
}
