// ReStage: Live AR redesign of an empty room (one room, phone AR, no LiDAR needed).
// Main controller. Scene requirements: an AR Session and an XR Origin (Mobile AR) with the AR camera. Add this
// component to any GameObject (ReStage > Add ReStage To Open Scene); everything else is created at runtime.
//
// Flow:  Home -> Scan room (tap floor corners, ceiling height, doors/windows) -> Redesign
//        Home -> Load saved / demo -> Align (2 corner taps) -> Redesign
// Redesign menus:  Paint (walls, floor) | Furniture (pick + tap to place, drag, rotate, swap, delete, live rule warnings)
//                  Furnish (auto-layout per style, computed in the background) | Before/After | More (measure, E1, stats, save)
using System.Collections.Generic;
using System.Linq;
using ReStage.Core;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using Pose = UnityEngine.Pose;

namespace ReStage
{
    public class ReStageApp : MonoBehaviour
    {
        public const string CustomStyle = "custom";

        [Header("Found automatically if empty")]
        public XROrigin origin;

        [Header("Options")]
        [Tooltip("Attach an ARAnchor to the room (recommended on device).")]
        public bool useAnchors = true;
        [Tooltip("Editor only: skip the two-tap alignment for demo/saved rooms and place the plan at the world origin " +
                 "(matches the XR Simulation environment made by ReStage > Build Simulation Environment).")]
        public bool editorSkipAlignment = true;
        [Tooltip("Room used by 'Load demo'. Empty = all rooms of demo_apartment.json.")]
        public string demoRoom = "living";
        public int solverIterationsPerItem = 2500;
        public int solverRestarts = 2;

        enum Mode { Home, Capture, Align, Redesign }
        enum Tool { None, Paint, Furniture, Measure, E1, More }

        static readonly (string label, string[] categories)[] FurnitureTabs =
        {
            ("Seating", new[] { "sofa", "armchair", "dining_chair", "desk_chair" }),
            ("Tables", new[] { "coffee_table", "dining_table", "desk" }),
            ("Storage", new[] { "tv_unit", "bookshelf", "wardrobe", "nightstand" }),
            ("Beds", new[] { "bed" }),
            ("Decor", new[] { "lamp", "plant", "rug" }),
        };

        Mode m_Mode;
        Tool m_Tool;
        Camera m_Cam;
        ARCameraManager m_CamMgr;
        ARCameraBackground m_Bg;
        ARRaycastManager m_Raycast;
        ARPlaneManager m_Planes;
        ARHitHelper m_Hit;
        ApartmentView m_View;
        RoomCaptureController m_Capture;
        AlignmentController m_Align;
        FurnitureEditor m_Editor;
        MeasureTool m_Measure;
        MetricsLogger m_Metrics;
        SurfaceShadingEstimator m_Shading;
        ARLightingController m_Lighting;
        ReStageUI m_UI;
        DesignService m_Design;
        PlanMinimap m_Minimap;

        Apartment m_Apt;
        Pose m_Frame;
        bool m_PressOverUI;
        bool m_ShowStats;
        bool m_BlendMode;
        float m_MapTimer;
        List<DesignJobResult> m_LastSolve = new List<DesignJobResult>();
        // paint tool
        SurfaceTag m_PaintTarget;
        bool m_PaintWholeRoom = true;
        bool m_ShowOverlays = true;
        string m_LastTrackWarning;   // blue planes, selection tints, footprints, zones, minimap
        // furniture tool
        int m_FurnitureTab;
        FurnitureSpec m_Armed;
        MaterialPropertyBlock m_Mpb;
        Material m_PlaneMat;

        void Start()
        {
            Application.targetFrameRate = 60;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            if (origin == null) origin = FindAnyObjectByType<XROrigin>();
            if (FindAnyObjectByType<ARSession>() == null) new GameObject("AR Session", typeof(ARSession), typeof(ARInputManager));
            if (origin == null) { Debug.LogError("[ReStage] No XR Origin in the scene. Add GameObject > XR > XR Origin (Mobile AR)."); enabled = false; return; }

            m_Cam = origin.Camera;
            m_CamMgr = m_Cam.GetComponent<ARCameraManager>();
            m_Bg = m_Cam.GetComponent<ARCameraBackground>();
            m_Raycast = origin.GetComponent<ARRaycastManager>();
            if (m_Raycast == null) m_Raycast = origin.gameObject.AddComponent<ARRaycastManager>();
            m_Planes = origin.GetComponent<ARPlaneManager>();
            if (m_Planes == null) m_Planes = origin.gameObject.AddComponent<ARPlaneManager>();
            m_Planes.requestedDetectionMode = PlaneDetectionMode.Horizontal | PlaneDetectionMode.Vertical;
            if (origin.GetComponent<ARAnchorManager>() == null) origin.gameObject.AddComponent<ARAnchorManager>();

            m_Hit = new ARHitHelper(m_Raycast, m_Planes, m_Cam);
            m_View = new GameObject("ReStage Room").AddComponent<ApartmentView>();
            m_Capture = Child<RoomCaptureController>("Capture");
            m_Align = Child<AlignmentController>("Align");
            m_Editor = Child<FurnitureEditor>("Editor");
            m_Measure = Child<MeasureTool>("Measure");
            m_Metrics = Child<MetricsLogger>("Metrics");
            m_Shading = Child<SurfaceShadingEstimator>("Shading");
            m_Lighting = Child<ARLightingController>("Lighting");
            m_UI = Child<ReStageUI>("UI");
            m_UI.Build();

            m_Design = new DesignService { catalog = DesignService.LoadCatalog() };
            m_Design.settings.iterationsPerItem = solverIterationsPerItem;
            m_Design.settings.restarts = solverRestarts;
            m_View.catalog = m_Design.catalog;
            PaintCatalog.Load();
            m_Minimap = new PlanMinimap();
            m_Mpb = new MaterialPropertyBlock();
            m_PlaneMat = MaterialLibrary.Unlit(new Color(0.3f, 0.85f, 1f, 0.10f));

            m_Editor.Init(m_View, m_Hit);
            m_Measure.Init(m_Hit);
            m_Metrics.Init(m_Cam, m_View, m_Hit);
            m_Shading.Init(m_Cam, m_Bg, m_View);
            m_Lighting.Init(m_CamMgr, origin.transform);

            m_Capture.Status += Status;
            m_Align.Status += Status;
            m_Editor.Status += Status;
            m_Editor.Warnings += w => m_UI.SetWarnings(w);
            m_Editor.SelectionChanged += _ => { if (m_Tool == Tool.Furniture) FurnitureMenu(); };
            m_Measure.Status += Status;
            m_Metrics.Status += Status;
            m_Capture.RoomFinished += OnRoomFinished;
            m_Capture.PhaseChanged += () => { if (m_Mode == Mode.Capture) CaptureButtons(); };
            m_Align.Aligned += OnAligned;

            GoHome();
        }

        T Child<T>(string name) where T : Component
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            return go.AddComponent<T>();
        }

        void Status(string s) => m_UI.SetStatus(s);

        // ================================================================== frame loop
        void Update()
        {
            PointerInput.Update();
            PinchInput.Update();
            if (PointerInput.Down) m_PressOverUI = m_UI.IsOverUI(PointerInput.Position);
            bool overUI = m_PressOverUI || ((PointerInput.Pressed || PointerInput.Up) && m_UI.IsOverUI(PointerInput.Position));

            switch (m_Mode)
            {
                case Mode.Capture: m_Capture.Tick(overUI); break;
                case Mode.Align: m_Align.Tick(overUI); break;
                case Mode.Redesign: TickRedesign(overUI); break;
            }
            m_UI.ShowCrosshair(m_Mode == Mode.Capture && m_Capture.phase == RoomCaptureController.Phase.Corners);
            if (m_Mode == Mode.Capture || m_Mode == Mode.Align || m_Mode == Mode.Home)
            {
                string tw = TrackingWarning();
                if (tw != m_LastTrackWarning) { m_LastTrackWarning = tw; m_UI.SetWarnings(tw == null ? null : new List<string> { tw }); }
            }
            // planes: shown while scanning/aligning; while redesigning only with Overlays on in the Furniture tool
            // planes: only while scanning/aligning. While redesigning they would flicker over the virtual floor.
            UpdatePlaneVisuals(m_Mode != Mode.Redesign);

            if (m_Mode == Mode.Redesign) UpdateFloorCorrection();

            m_MapTimer -= Time.unscaledDeltaTime;
            if (m_MapTimer <= 0) { m_MapTimer = 0.3f; RefreshMinimap(); if (m_ShowStats) RefreshStats(); }
            if (PointerInput.Up) m_PressOverUI = false;
        }

        float m_FloorTimer;

        /// <summary>Keeps each room's virtual floor on the detected real floor (within ±5 cm), so it doesn't float or sink.</summary>
        void UpdateFloorCorrection()
        {
            m_FloorTimer -= Time.unscaledDeltaTime;
            if (m_FloorTimer > 0) return;
            m_FloorTimer = 0.5f;
            var floor = m_Hit.LowestHorizontalPlaneY();
            foreach (var rv in m_View.rooms.Values)
            {
                if (rv == null || rv.anchorObject == null) continue;
                var f = rv.GetComponent<AnchorFollower>();
                if (f == null) continue;
                if (!floor.HasValue) continue;
                float d = floor.Value - rv.anchorObject.transform.position.y;
                if (Mathf.Abs(d) <= 0.05f) f.yOffset = d;
            }
        }

        static string TrackingWarning()
        {
            if (ARSession.state == ARSessionState.SessionTracking) return null;
            if (ARSession.state < ARSessionState.SessionInitializing) return null;
            switch (ARSession.notTrackingReason)
            {
                case NotTrackingReason.ExcessiveMotion: return "⚠ Tracking lost: moving too fast. Move slowly and keep the floor in view.";
                case NotTrackingReason.InsufficientLight: return "⚠ Tracking lost: too dark. Turn on the lights.";
                case NotTrackingReason.InsufficientFeatures: return "⚠ Tracking lost: not enough detail. Point at the floor, not at a plain wall up close.";
                case NotTrackingReason.Relocalizing: return "⚠ Tracking lost: point back at where you were until it recovers.";
                case NotTrackingReason.Initializing: return "Starting AR: move the phone slowly over the floor.";
                default: return "⚠ Tracking limited: move slowly over the floor.";
            }
        }

        void UpdatePlaneVisuals(bool show)
        {
            if (m_Planes == null) return;
            foreach (var plane in m_Planes.trackables)
            {
                if (plane.GetComponentInChildren<MeshRenderer>(true) == null)
                {
                    if (plane.GetComponent<MeshFilter>() == null) plane.gameObject.AddComponent<MeshFilter>();
                    var mr = plane.gameObject.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = m_PlaneMat;
                    mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    if (plane.GetComponent<ARPlaneMeshVisualizer>() == null) plane.gameObject.AddComponent<ARPlaneMeshVisualizer>();
                }
                bool vis = show && plane.alignment == PlaneAlignment.HorizontalUp;   // walls/ceiling never drawn (still used for snapping)
                // The plane prefab's visualizer scripts re-enable the renderers on every update, so they are switched off too.
                foreach (var b in plane.GetComponents<MonoBehaviour>())
                    if (!(b is ARPlane) && b.enabled != vis) b.enabled = vis;
                foreach (var r in plane.GetComponentsInChildren<Renderer>(true))
                {
                    if (r.enabled != vis) r.enabled = vis;
                    // use our light, see-through tint instead of the template's strong plane material
                    if (r is MeshRenderer && r.sharedMaterial != m_PlaneMat) r.sharedMaterial = m_PlaneMat;
                }
            }
        }

        // ================================================================== home
        void GoHome()
        {
            m_Mode = Mode.Home; m_Tool = Tool.None; m_Armed = null;
            m_Capture.Cancel(); m_Align.Cancel(); m_Measure.Clear(); m_Metrics.SetMarkerMode(false);
            m_UI.SetContext(); m_UI.SetPalette(null); m_UI.SetWarnings(null); m_UI.ShowProgress(null); m_UI.ShowStats(null, null); m_ShowStats = false;
            m_UI.SetMain(
                new ReStageUI.Btn("Scan room", StartScan, true),
                new ReStageUI.Btn("Load saved", () => LoadRoom(ApartmentStore.LoadLatest(), "saved")),
                new ReStageUI.Btn("Load demo", () => LoadRoom(DemoApartment(), "demo")));
            Status("ReStage. Point the phone at the floor and move slowly until it is detected (blue), then press Scan room.");
        }

        Apartment DemoApartment()
        {
            var apt = ApartmentStore.LoadDemo();
            if (apt != null && !string.IsNullOrEmpty(demoRoom) && apt.GetRoom(demoRoom) != null)
            {
                apt.rooms = apt.rooms.Where(r => r.id == demoRoom).ToList();
                if (apt.originRoom != demoRoom) { apt.originRoom = demoRoom; apt.originCorner = 0; apt.originNextCorner = 1; }
            }
            return apt;
        }

        // ================================================================== capture (one room)
        void StartScan()
        {
            m_View.Clear();
            m_Apt = new Apartment { name = "Captured room" };
            m_Capture.Init(m_Hit, m_View, m_Apt, frameAlreadySet: false);
            m_Mode = Mode.Capture;
            m_Capture.BeginRoom();
            CaptureButtons();
        }

        void CaptureButtons()
        {
            switch (m_Capture.phase)
            {
                case RoomCaptureController.Phase.Corners:
                    m_UI.SetContext(
                        new ReStageUI.Btn("Type: " + RoomCaptureController.Pretty(m_Capture.roomType), () => { m_Capture.CycleRoomType(); CaptureButtons(); }),
                        new ReStageUI.Btn("Square corners: " + (m_Capture.squareCorners ? "on" : "off"), () => { m_Capture.squareCorners = !m_Capture.squareCorners; CaptureButtons(); }, m_Capture.squareCorners),
                        new ReStageUI.Btn("Wall snap: " + (m_Capture.snapToWalls ? "on" : "off"), () => { m_Capture.snapToWalls = !m_Capture.snapToWalls; CaptureButtons(); }, m_Capture.snapToWalls));
                    m_UI.SetMain(
                        new ReStageUI.Btn("Undo", () => m_Capture.UndoCorner()),
                        new ReStageUI.Btn("+ Add corner", () => m_Capture.AddCornerAtReticle(), true),
                        new ReStageUI.Btn("Close outline", () => { m_Capture.CloseOutline(); CaptureButtons(); }),
                        new ReStageUI.Btn("Cancel", GoHome));
                    break;
                case RoomCaptureController.Phase.Height:
                    m_UI.SetContext(
                        new ReStageUI.Btn("−10 cm", () => m_Capture.NudgeHeight(-0.10f)),
                        new ReStageUI.Btn("−1 cm", () => m_Capture.NudgeHeight(-0.01f)),
                        new ReStageUI.Btn("+1 cm", () => m_Capture.NudgeHeight(0.01f)),
                        new ReStageUI.Btn("+10 cm", () => m_Capture.NudgeHeight(0.10f)));
                    m_UI.SetMain(
                        new ReStageUI.Btn("Back", () => { m_Capture.BeginRoom(); CaptureButtons(); }),
                        new ReStageUI.Btn("Next: doors & windows", () => { m_Capture.ConfirmHeight(); CaptureButtons(); }, true));
                    break;
                case RoomCaptureController.Phase.Openings:
                    var p = m_Capture.preset;
                    m_UI.SetContext(
                        new ReStageUI.Btn("Door", () => { m_Capture.preset = RoomCaptureController.OpeningPreset.Door; CaptureButtons(); Status("Door: tap one edge of the door on the wall, then the other edge."); }, p == RoomCaptureController.OpeningPreset.Door),
                        new ReStageUI.Btn("Window", () => { m_Capture.preset = RoomCaptureController.OpeningPreset.Window; CaptureButtons(); Status("Window: tap its left edge on the wall, then its right edge."); }, p == RoomCaptureController.OpeningPreset.Window || p == RoomCaptureController.OpeningPreset.WideWindow),
                        new ReStageUI.Btn("Opening", () => { m_Capture.preset = RoomCaptureController.OpeningPreset.Opening; CaptureButtons(); Status("Opening (no door): tap both edges on the wall."); }, p == RoomCaptureController.OpeningPreset.Opening),
                        new ReStageUI.Btn("Width −", () => m_Capture.AdjustLastOpening(-0.05, 0)),
                        new ReStageUI.Btn("Width +", () => m_Capture.AdjustLastOpening(0.05, 0)),
                        new ReStageUI.Btn("Height −", () => m_Capture.AdjustLastOpening(0, -0.05)),
                        new ReStageUI.Btn("Height +", () => m_Capture.AdjustLastOpening(0, 0.05)));
                    m_UI.SetMain(
                        new ReStageUI.Btn("Undo", () => m_Capture.UndoOpening()),
                        new ReStageUI.Btn("Done: redesign", () => m_Capture.FinishRoom(), true));
                    break;
            }
        }

        void OnRoomFinished(Room room)
        {
            m_Frame = m_View.FramePose;
            EnterRedesign();
            Status($"Room captured ({room.Area:0.0} m², {room.WallCount} walls, {room.openings.Count} openings). Paint the walls, add furniture, or press Furnish.");
        }

        // ================================================================== load + align
        void LoadRoom(Apartment apt, string what)
        {
            if (apt == null || apt.rooms.Count == 0) { Status($"No {what} room found."); return; }
            m_View.Clear();
            m_Apt = apt;
            if (Application.isEditor && editorSkipAlignment)
            {
                m_Hit.FloorY = 0f;
                m_Frame = new Pose(Vector3.zero, Quaternion.identity);
                EnterRedesign();
                return;
            }
            BeginAlign();
        }

        void BeginAlign()
        {
            m_Mode = Mode.Align; m_Tool = Tool.None;
            m_UI.SetContext(); m_UI.SetPalette(null);
            m_UI.SetMain(
                new ReStageUI.Btn("Restart", BeginAlign),
                new ReStageUI.Btn("Home", GoHome));
            m_Align.Begin(m_Hit, m_Apt);
        }

        void OnAligned(Pose frame, float lengthError)
        {
            m_Frame = frame;
            string q = Mathf.Abs(lengthError) < 0.05f ? "good" : Mathf.Abs(lengthError) < 0.15f ? "ok" : "check the taps";
            EnterRedesign();
            Status($"Aligned. The tapped wall differs from the saved plan by {lengthError * 100f:+0;-0} cm ({q}).");
        }

        // ================================================================== redesign
        void EnterRedesign()
        {
            // "custom" = the user's own design (starts empty, default paint); styles are auto-furnished in the background
            foreach (var r in m_Apt.rooms)
                if (!r.designs.ContainsKey(CustomStyle))
                {
                    var d = new RoomDesign { style = CustomStyle, floorMaterial = "oak_light" };
                    for (int i = 0; i < r.WallCount; i++) d.wallMaterials.Add("paint:#EEEAE3");
                    r.designs[CustomStyle] = d;
                }
            if (string.IsNullOrEmpty(m_Apt.activeStyle) || !m_Apt.rooms.Any(r => r.designs.ContainsKey(m_Apt.activeStyle))) m_Apt.activeStyle = CustomStyle;

            bool anchors = useAnchors && !Application.isEditor && ARSession.state >= ARSessionState.SessionTracking;
            m_View.Build(m_Apt, m_Design.catalog, m_Frame, anchors);
            m_Shading.Rebuild();
            m_Metrics.MarkAligned();
            m_Design.Start(m_Apt, force: false);   // auto-furnish layouts for every style, off the main thread
            try { ApartmentStore.Save(m_Apt); } catch (System.Exception e) { Debug.LogWarning("[ReStage] autosave failed: " + e.Message); }
            m_Mode = Mode.Redesign;
            m_LastTrackWarning = null; m_UI.SetWarnings(null);
            SetTool(Tool.None);
        }

        void TickRedesign(bool overUI)
        {
            // background auto-furnish finished?
            var results = m_Design.Poll();
            if (results != null)
            {
                foreach (var res in results)
                    if (m_View.rooms.TryGetValue(res.roomId, out var rv)) m_View.BuildFurniture(rv, res.styleId);
                if (results.Count > 0)
                {
                    m_LastSolve = results; m_Metrics.LogSolver(results);
                    try { ApartmentStore.Save(m_Apt); } catch { }
                    if (m_Tool == Tool.None || m_Tool == Tool.More) Status($"Auto-furnish ready: {results.Count} layouts in {results.Max(r => r.millis):0} ms. Press Furnish to try a style.");
                }
                MainButtons();
            }

            switch (m_Tool)
            {
                case Tool.Furniture: TickFurniture(overUI); break;
                case Tool.Measure: m_Measure.Tick(overUI); break;
                case Tool.E1: m_Metrics.Tick(overUI); break;
                case Tool.Paint: TickPaint(overUI); break;
                default:
                    // tapping a piece of furniture jumps straight into the furniture tool
                    if (PointerInput.Down && !overUI && m_View.RedesignVisible && m_Hit.RaycastVirtual(PointerInput.Position, out var hit))
                    {
                        var fi = hit.collider.GetComponentInParent<FurnitureInstance>();
                        if (fi != null && fi.styleId == m_View.ActiveStyle) { SetTool(Tool.Furniture); m_Editor.Tick(overUI); }
                    }
                    break;
            }
        }

        string StyleName(string id) => id == CustomStyle ? "My design" : m_Design.catalog.Style(id)?.name ?? id;

        void MainButtons()
        {
            string furnish = m_Design.Running ? "Furnishing…" : "Furnish: " + StyleName(m_View.ActiveStyle) + " ▸";
            m_UI.SetMain(
                new ReStageUI.Btn("Paint", () => SetTool(m_Tool == Tool.Paint ? Tool.None : Tool.Paint), m_Tool == Tool.Paint),
                new ReStageUI.Btn("Furniture", () => SetTool(m_Tool == Tool.Furniture ? Tool.None : Tool.Furniture), m_Tool == Tool.Furniture),
                new ReStageUI.Btn(furnish, NextStyle),
                new ReStageUI.Btn(m_View.RedesignVisible ? "Before" : "After", ToggleBeforeAfter, !m_View.RedesignVisible),
                new ReStageUI.Btn(m_ShowOverlays ? "Overlays: on" : "Overlays: off", ToggleOverlays, !m_ShowOverlays),
                new ReStageUI.Btn("More", () => SetTool(m_Tool == Tool.More || m_Tool == Tool.Measure || m_Tool == Tool.E1 ? Tool.None : Tool.More),
                    m_Tool == Tool.More || m_Tool == Tool.Measure || m_Tool == Tool.E1));
        }

        void SetTool(Tool t)
        {
            if (m_Tool == Tool.Furniture && t != Tool.Furniture) { m_Armed = null; m_Editor.Deselect(); m_UI.SetWarnings(null); }
            if (m_Tool == Tool.Paint && t != Tool.Paint) SetPaintTarget(null);
            if (t != Tool.Measure) m_Measure.Clear();
            if (t != Tool.E1 && m_Metrics.MarkerMode) m_Metrics.SetMarkerMode(false);
            m_Tool = t;
            m_UI.SetPalette(null);
            m_UI.SetContext();
            switch (t)
            {
                case Tool.None:
                    Status($"{StyleName(m_View.ActiveStyle)}. Use Paint and Furniture to redesign, Furnish for automatic layouts, Before to see the empty room.");
                    break;
                case Tool.Furniture:
                    var rv = CurrentRoom();
                    if (rv != null) { m_Editor.SetRoom(rv); m_Editor.Validate(); }
                    FurnitureMenu();
                    Status("Furniture: pick an item, then tap the floor to place it. Tap a placed piece to select it; drag to move. Red = breaks a hard rule.");
                    break;
                case Tool.Paint:
                    if (m_PaintTarget == null) { var r = CurrentRoom(); if (r != null && r.walls.Count > 0) SetPaintTarget(r.walls[0]); }
                    PaintMenu();
                    Status("Paint: tap a wall or the floor to select it, then pick a finish. 'All walls' paints the whole room.");
                    break;
                case Tool.More:
                case Tool.Measure:
                case Tool.E1:
                    m_UI.SetContext(
                        new ReStageUI.Btn("Measure", () => { SetTool(Tool.Measure); Status("Measure: tap two points."); }, t == Tool.Measure),
                        new ReStageUI.Btn("E1 markers", () => { SetTool(Tool.E1); m_Metrics.SetMarkerMode(true); }, t == Tool.E1),
                        new ReStageUI.Btn("Stats", () => { m_ShowStats = !m_ShowStats; if (!m_ShowStats) m_UI.ShowStats(null, null); SetTool(m_Tool); }, m_ShowStats),
                        new ReStageUI.Btn(m_BlendMode ? "Shade: blend" : "Shade: ratio", ToggleShadingMode, m_BlendMode),
                        new ReStageUI.Btn("Save", SaveRoom),
                        new ReStageUI.Btn("Re-align", ReAlign),
                        new ReStageUI.Btn("Home", GoHome));
                    break;
            }
            MainButtons();
        }

        RoomView CurrentRoom()
        {
            var rv = m_View.RoomAtWorld(m_Cam.transform.position);
            if (rv == null && m_Editor.CurrentRoom != null) rv = m_Editor.CurrentRoom;
            return rv ?? m_View.rooms.Values.FirstOrDefault();
        }

        // ------------------------------------------------------------------ furnish / styles
        void NextStyle()
        {
            if (m_Design.Running) { Status("Still computing the automatic layouts… " + m_Design.ProgressText); return; }
            var order = new List<string> { CustomStyle };
            order.AddRange(m_Design.catalog.styles.Select(s => s.id).Where(id => m_Apt.rooms.Any(r => r.designs.ContainsKey(id))));
            int i = order.IndexOf(m_View.ActiveStyle);
            string next = order[(i + 1) % order.Count];
            m_Editor.Deselect(); m_Armed = null;
            double ms = m_View.ShowStyle(next);
            m_Metrics.LogStyleSwitch(ms);
            if (m_Tool == Tool.Furniture) { var rv = CurrentRoom(); if (rv != null) { m_Editor.SetRoom(rv); m_Editor.Validate(); } FurnitureMenu(); }
            if (m_Tool == Tool.Paint) PaintMenu();
            MainButtons();
            int dropped = m_View.rooms.Values.Sum(r => r.room.designs.TryGetValue(next, out var d) ? d.dropped.Count : 0);
            Status(next == CustomStyle ? "My design (your own paint and furniture)."
                : $"Auto-furnished: {StyleName(next)} (switched in {ms:0.0} ms)." + (dropped > 0 ? $" {dropped} optional piece(s) left out: room too small." : "") +
                  " You can still edit it with Paint and Furniture.");
        }

        void ToggleOverlays()
        {
            m_ShowOverlays = !m_ShowOverlays;
            m_Editor.showOverlays = m_ShowOverlays;
            if (m_View.rooms.Count > 0) m_Editor.Validate();
            if (m_PaintTarget != null) SetSurfaceHighlight(m_PaintTarget, 0.18f);
            RefreshMinimap();
            MainButtons();
            Status(m_ShowOverlays ? "Overlays on: selection highlights, rule colors and the map are shown." : "Clean view: overlays hidden. Editing still works.");
        }

        void ToggleBeforeAfter()
        {
            m_View.SetRedesignVisible(!m_View.RedesignVisible);
            if (!m_View.RedesignVisible && (m_Tool == Tool.Furniture || m_Tool == Tool.Paint)) SetTool(Tool.None);
            MainButtons();
            Status(m_View.RedesignVisible ? "After: the redesigned room." : "Before: the empty room as it is.");
        }

        // ------------------------------------------------------------------ furniture tool
        void FurnitureMenu()
        {
            if (m_Tool != Tool.Furniture) return;
            if (m_Editor.Selected != null)
            {
                m_UI.SetPalette(null);
                m_UI.SetContext(
                    new ReStageUI.Btn("Rotate 90°", () => m_Editor.RotateSelected(90)),
                    new ReStageUI.Btn("Smaller", () => m_Editor.ScaleSelected(0.9f)),
                    new ReStageUI.Btn("Bigger", () => m_Editor.ScaleSelected(1f / 0.9f)),
                    new ReStageUI.Btn("Swap", () => m_Editor.SwapSelected()),
                    new ReStageUI.Btn("Delete", () => m_Editor.DeleteSelected()),
                    new ReStageUI.Btn("Done", () => m_Editor.Deselect(), true));
                return;
            }
            var tabs = FurnitureTabs.Select((tab, i) => new ReStageUI.Btn(tab.label, () => { m_FurnitureTab = i; m_Armed = null; FurnitureMenu(); }, i == m_FurnitureTab)).ToList();
            if (CurrentRoom() != null) tabs.Add(new ReStageUI.Btn("Re-arrange", RearrangeRoom));
            m_UI.SetContext(tabs.ToArray());

            var cats = FurnitureTabs[m_FurnitureTab].categories;
            var items = m_Design.catalog.items.Values
                .Where(s => cats.Contains(s.category))
                .OrderBy(s => string.IsNullOrEmpty(s.model) ? 1 : 0)           // imported 3D Warehouse models first
                .ThenBy(s => System.Array.IndexOf(cats, s.category)).ThenBy(s => s.id)
                .Select(s =>
                {
                    var spec = s;
                    var thumb = Resources.Load<Texture2D>("ReStage/Thumbs/" + s.id);
                    string label = string.IsNullOrEmpty(s.model) ? ShortName(s) : "★ " + ShortName(s);
                    return new ReStageUI.PaletteItem(ColorUtil.Hex(s.color, Color.gray), label, () => ArmItem(spec), thumb, m_Armed == s);
                }).ToList();
            m_UI.SetPalette(items, new Vector2(200, 130));
        }

        static string ShortName(FurnitureSpec s)
        {
            string n = s.name ?? s.id;
            return n.Length > 22 ? n.Substring(0, 21) + "…" : n;
        }

        void ArmItem(FurnitureSpec spec)
        {
            m_Armed = m_Armed == spec ? null : spec;
            FurnitureMenu();
            if (m_Armed != null)
                Status($"{spec.name} ({spec.width * 100:0}×{spec.depth * 100:0} cm): tap the floor where it should go." + (spec.againstWall ? " It snaps to the nearest wall." : ""));
        }

        void TickFurniture(bool overUI)
        {
            if (m_Armed != null)
            {
                if (!PointerInput.Tap || overUI) return;
                var rv = CurrentRoom();
                if (rv == null) { Status("Scan the room first."); return; }
                float y = rv.transform.position.y;
                if (!ARHitHelper.RayPlane(m_Hit.ScreenRay(PointerInput.Position), y, out var w)) { Status("Tap on the floor."); return; }
                var p = rv.WorldToPlan(w);
                if (!rv.room.Contains(p)) { Status("That point is outside the room outline. Tap inside the room."); return; }
                // face the camera, snapped to the room's wall directions
                var camPlan = rv.WorldToPlan(m_Cam.transform.position);
                var toCam = camPlan - p;
                double ang = System.Math.Atan2(-toCam.x, toCam.y);
                double best = ang, bd = double.MaxValue;
                for (int i = 0; i < rv.room.WallCount; i++)
                {
                    var n = rv.room.WallInwardNormal(i);
                    double a = System.Math.Atan2(-n.x, n.y);
                    double dd = System.Math.Abs(Geo.WrapAngle(a - ang));
                    if (dd < bd) { bd = dd; best = a; }
                }
                var spec = m_Armed;
                m_Armed = null;
                m_Editor.AddItem(rv, spec, p, Geo.Deg(best));
                return;
            }
            m_Editor.Tick(overUI);
        }

        void RearrangeRoom()
        {
            var rv = m_Editor.CurrentRoom ?? CurrentRoom();
            if (rv == null) return;
            string style = m_View.ActiveStyle;
            if (style == CustomStyle) { Status("Re-arrange works on an auto-furnished style. Press Furnish first."); return; }
            m_Editor.Deselect();
            var res = m_Design.RegenerateRoom(rv.room, style, Random.Range(1, 100000));
            if (res == null) return;
            m_View.BuildFurniture(rv, style);
            m_View.ApplySurfaceMaterials(rv);
            m_Editor.SetRoom(rv); m_Editor.Validate();
            m_Metrics.LogSolver(new[] { res });
            Status($"New {StyleName(style)} layout in {res.millis:0} ms ({((res.layout?.hardSatisfied ?? true) ? "all hard rules OK" : "some rules broken")}).");
        }

        // ------------------------------------------------------------------ paint tool
        void TickPaint(bool overUI)
        {
            if (!PointerInput.Tap || overUI) return;
            if (!m_Hit.RaycastVirtual(PointerInput.Position, out var hit)) return;
            var tag = hit.collider.GetComponent<SurfaceTag>();
            if (tag == null) return;
            SetPaintTarget(tag);
            PaintMenu();
            Status(tag.kind == SurfaceKind.Floor ? "Floor selected: pick a floor." :
                   $"Wall {tag.wallIndex + 1} selected" + (m_PaintWholeRoom ? " (All walls is on)" : "") + ": pick a color or finish.");
        }

        void SetPaintTarget(SurfaceTag tag)
        {
            if (m_PaintTarget != null && m_PaintTarget.surfaceRenderer != null) SetSurfaceHighlight(m_PaintTarget, 0f);
            m_PaintTarget = tag;
            if (tag != null) SetSurfaceHighlight(tag, 0.18f);
        }

        void SetSurfaceHighlight(SurfaceTag tag, float a)
        {
            tag.surfaceRenderer.GetPropertyBlock(m_Mpb);
            m_Mpb.SetColor("_Highlight", new Color(0.2f, 0.9f, 1f, m_ShowOverlays ? a : 0f));
            tag.surfaceRenderer.SetPropertyBlock(m_Mpb);
        }

        void PaintMenu()
        {
            var items = new List<ReStageUI.PaletteItem>();
            var rv = m_PaintTarget != null ? m_PaintTarget.room : CurrentRoom();
            var design = rv != null ? m_View.ActiveDesign(rv) : null;
            bool floor = m_PaintTarget != null && m_PaintTarget.kind == SurfaceKind.Floor;
            if (floor)
            {
                foreach (var f in MaterialLibrary.FloorChoices())
                {
                    string spec = f;
                    Texture tex = spec.StartsWith("tex:") ? PaintCatalog.Texture(spec.Substring(4))?.texture : null;
                    items.Add(new ReStageUI.PaletteItem(MaterialLibrary.SwatchColor(spec), MaterialLibrary.Label(spec),
                        () => { m_View.SetFloorMaterial(m_PaintTarget.room, spec); SetSurfaceHighlight(m_PaintTarget, 0.18f); PaintMenu(); },
                        tex, design != null && design.floorMaterial == spec));
                }
                m_UI.SetPalette(items, new Vector2(200, 110));
            }
            else
            {
                string current = design != null && m_PaintTarget != null && m_PaintTarget.wallIndex < design.wallMaterials.Count ? design.wallMaterials[m_PaintTarget.wallIndex] : null;
                string style = m_View.ActiveStyle == CustomStyle ? null : m_View.ActiveStyle;
                foreach (var pc in PaintCatalog.ForStyle(style))
                {
                    string spec = pc.Spec;
                    items.Add(new ReStageUI.PaletteItem(ColorUtil.Hex(pc.hex, Color.white), pc.name ?? "", () => ApplyWall(spec), null, current == spec));
                }
                foreach (var fin in MaterialLibrary.WallFinishChoices())
                {
                    string spec = fin;
                    Texture tex = spec.StartsWith("tex:") ? PaintCatalog.Texture(spec.Substring(4))?.texture : null;
                    items.Add(new ReStageUI.PaletteItem(MaterialLibrary.SwatchColor(spec), MaterialLibrary.Label(spec), () => ApplyWall(spec), tex, current == spec));
                }
                m_UI.SetPalette(items, new Vector2(150, 100));
            }
            m_UI.SetContext(
                new ReStageUI.Btn("Walls", () => { var r = rv; if (r != null && r.walls.Count > 0) { SetPaintTarget(m_PaintTarget != null && m_PaintTarget.kind == SurfaceKind.Wall ? m_PaintTarget : r.walls[0]); PaintMenu(); } }, !floor),
                new ReStageUI.Btn("Floor", () => { var r = rv; if (r != null) { SetPaintTarget(r.floor); PaintMenu(); } }, floor),
                new ReStageUI.Btn(m_PaintWholeRoom ? "All walls: on" : "All walls: off", () => { m_PaintWholeRoom = !m_PaintWholeRoom; PaintMenu(); }, m_PaintWholeRoom),
                new ReStageUI.Btn("Done", () => SetTool(Tool.None)));
        }

        void ApplyWall(string spec)
        {
            if (m_PaintTarget == null || m_PaintTarget.kind != SurfaceKind.Wall) { Status("Tap a wall first."); return; }
            m_View.SetWallMaterial(m_PaintTarget.room, m_PaintWholeRoom ? -1 : m_PaintTarget.wallIndex, spec);
            SetSurfaceHighlight(m_PaintTarget, 0.18f);
            PaintMenu();
        }

        // ------------------------------------------------------------------ more
        void ToggleShadingMode()
        {
            m_BlendMode = !m_BlendMode;
            MaterialLibrary.SetAllSurfaces("_Mode", m_BlendMode ? 1f : 0f);
            MaterialLibrary.SetAllSurfaces("_BlurPx", m_BlendMode ? 6f : 0f);
            SetTool(m_Tool);
            Status(m_BlendMode ? "Shading: blend fallback (for patterned walls / harsh sun)." : "Shading: luminance ratio (keeps the real lighting).");
        }

        void SaveRoom()
        {
            try { Status("Saved: " + ApartmentStore.Save(m_Apt)); }
            catch (System.Exception e) { Status("Save failed: " + e.Message); }
        }

        void ReAlign()
        {
            m_Editor.Deselect();
            m_View.Clear();
            BeginAlign();
        }

        // ------------------------------------------------------------------ overlays
        void RefreshMinimap()
        {
            bool show = m_Apt != null && m_Apt.rooms.Count > 0 && (m_Mode == Mode.Align || m_Mode == Mode.Redesign && m_ShowOverlays);
            if (!show) { m_UI.ShowMinimap(null); return; }
            Vec2? user = null; double ang = 0;
            if (m_Mode == Mode.Redesign)
            {
                var f = m_View.FramePose;
                var local = Quaternion.Inverse(f.rotation) * (m_Cam.transform.position - f.position);
                user = new Vec2(local.x, local.z);
                var fwd = Quaternion.Inverse(f.rotation) * m_Cam.transform.forward;
                ang = System.Math.Atan2(-fwd.x, fwd.z);
            }
            Vec2? a = null, b = null;
            if (m_Mode == Mode.Align) { a = m_Align.PlanA; b = m_Align.PlanB; }
            m_Minimap.Render(m_Apt, m_Design.catalog, m_Mode == Mode.Redesign ? m_View.ActiveStyle : null, user, ang, a, b, null);
            m_UI.ShowMinimap(m_Minimap.Texture);
        }

        void RefreshStats()
        {
            double maxSolve = m_LastSolve.Count > 0 ? m_LastSolve.Max(r => r.millis) : 0;
            string text =
                $"FPS {m_Metrics.Fps:0.0}   tracking {ARSession.state}\n" +
                $"style {StyleName(m_View.ActiveStyle)}: switch {m_Metrics.LastStyleSwitchMs:0.0} ms cpu / {m_Metrics.LastStyleSwitchFrameMs:0} ms to frame\n" +
                $"solver: {m_LastSolve.Count} layouts, max {maxSolve:0} ms\n" +
                $"walked {m_Metrics.WalkedMeters:0.0} m\n" +
                $"light {m_Lighting.Brightness?.ToString("0.00") ?? "-"}  {m_Lighting.ColorTemperature?.ToString("0") ?? "-"} K\n" +
                $"{m_Shading.DebugInfo}\nlogs: {m_Metrics.Dir}";
            m_UI.ShowStats(text, m_Shading.DebugTexture);
        }
    }
}