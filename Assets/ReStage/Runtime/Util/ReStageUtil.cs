// ReStage runtime utilities: plan <-> Unity conversions, colors, pointer input.
using System.Globalization;
using ReStage.Core;
using UnityEngine;

namespace ReStage
{
    /// <summary>Plan coordinates (x, y) map to Unity local (x, 0, y) under a room/apartment frame transform.
    /// Plan angles are counter-clockwise; Unity yaw is clockwise, so yaw = -angle.</summary>
    public static class Plan
    {
        public static Vector3 ToLocal(Vec2 p, float height = 0f) => new Vector3((float)p.x, height, (float)p.y);
        public static Vector3 ToLocal(double x, double y, float height = 0f) => new Vector3((float)x, height, (float)y);
        public static Vec2 FromLocal(Vector3 v) => new Vec2(v.x, v.z);
        public static Quaternion RotationFromPlanDeg(double planDeg) => Quaternion.Euler(0f, -(float)planDeg, 0f);
        public static double PlanDegFromRotation(Quaternion localRot) => -localRot.eulerAngles.y;

        public static Vec2 WorldToPlan(Transform frame, Vector3 world) => FromLocal(frame.InverseTransformPoint(world));
        public static Vector3 PlanToWorld(Transform frame, Vec2 p, float height = 0f) => frame.TransformPoint(ToLocal(p, height));
    }

    /// <summary>Two-finger pinch (touch) or mouse scroll wheel (Editor): Factor = size change this frame.</summary>
    public static class PinchInput
    {
        public static bool Active { get; private set; }
        public static float Factor { get; private set; } = 1f;
        static float s_LastDist;
        static bool s_Was;
        static int s_LastFrame = -1;

        public static void Update()
        {
            if (s_LastFrame == Time.frameCount) return;
            s_LastFrame = Time.frameCount;
            Factor = 1f; Active = false;
            int n = 0; Vector2 a = default, b = default; float scroll = 0f;
#if ENABLE_INPUT_SYSTEM && RESTAGE_INPUT_SYSTEM
            var ts = UnityEngine.InputSystem.Touchscreen.current;
            if (ts != null)
                foreach (var t in ts.touches)
                {
                    if (!t.press.isPressed) continue;
                    if (n == 0) a = t.position.ReadValue(); else if (n == 1) b = t.position.ReadValue();
                    n++;
                }
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse != null) scroll = mouse.scroll.ReadValue().y;
#else
            n = Input.touchCount;
            if (n >= 2) { a = Input.GetTouch(0).position; b = Input.GetTouch(1).position; }
            scroll = Input.mouseScrollDelta.y;
#endif
            if (n >= 2)
            {
                float d = (a - b).magnitude;
                if (s_Was && s_LastDist > 1f) Factor = d / s_LastDist;
                s_LastDist = d; s_Was = true; Active = true;
            }
            else
            {
                s_Was = false;
                if (Mathf.Abs(scroll) > 0.01f) { Factor = 1f + Mathf.Sign(scroll) * 0.05f; Active = true; }
            }
        }
    }

    /// <summary>Cached built-in primitive meshes (no colliders).</summary>
    public static class Prims
    {
        static Mesh s_cube, s_cyl, s_sphere, s_quad;
        static Mesh Get(ref Mesh cache, PrimitiveType t)
        {
            if (cache != null) return cache;
            var go = GameObject.CreatePrimitive(t);
            cache = go.GetComponent<MeshFilter>().sharedMesh;
            Object.Destroy(go);
            return cache;
        }
        public static Mesh Cube => Get(ref s_cube, PrimitiveType.Cube);
        /// <summary>Unity's cylinder is 2 units tall, 1 unit in diameter.</summary>
        public static Mesh Cylinder => Get(ref s_cyl, PrimitiveType.Cylinder);
        public static Mesh Sphere => Get(ref s_sphere, PrimitiveType.Sphere);
        public static Mesh Quad => Get(ref s_quad, PrimitiveType.Quad);

        public static GameObject Make(Mesh mesh, Material mat, Transform parent, string name = "marker")
        {
            var go = new GameObject(name);
            if (parent != null) go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return go;
        }

        public static LineRenderer Line(Transform parent, Color c, float width = 0.012f, bool overlay = true)
        {
            var go = new GameObject("line");
            if (parent != null) go.transform.SetParent(parent, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = MaterialLibrary.Unlit(c, overlay);
            lr.widthMultiplier = width;
            lr.positionCount = 0;
            lr.useWorldSpace = true;
            lr.numCapVertices = 2;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            return lr;
        }
    }

    public static class ColorUtil
    {
        public static Color Hex(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex)) return fallback;
            if (!hex.StartsWith("#")) hex = "#" + hex;
            return ColorUtility.TryParseHtmlString(hex, out var c) ? c : fallback;
        }

        public static string ToHex(Color c) => "#" + ColorUtility.ToHtmlStringRGB(c);

        public static string F(double v, string fmt = "0.00") => v.ToString(fmt, CultureInfo.InvariantCulture);
    }

    /// <summary>Single-pointer input that works with touch on device and the mouse in the Editor / XR Simulation.
    /// Uses the Input System package when it is installed and active, otherwise the legacy Input Manager.</summary>
    public static class PointerInput
    {
        public static bool Down { get; private set; }
        public static bool Pressed { get; private set; }
        public static bool Up { get; private set; }
        public static bool Tap { get; private set; }
        public static Vector2 Position { get; private set; }
        public static Vector2 PressPosition { get; private set; }
        public static bool IsDragging { get; private set; }

        static int s_lastFrame = -1;
        static float s_pressTime;
        const float TapMaxTime = 0.4f;
        static float TapMaxPixels => Mathf.Max(18f, Screen.dpi > 0 ? Screen.dpi * 0.12f : 24f);

        /// <summary>Call once per frame (ReStageApp does this). Safe to call several times.</summary>
        public static void Update()
        {
            if (s_lastFrame == Time.frameCount) return;
            s_lastFrame = Time.frameCount;

            bool pressedNow; Vector2 pos;
            ReadRaw(out pressedNow, out pos);
            bool was = Pressed;
            Down = pressedNow && !was;
            Up = !pressedNow && was;
            Pressed = pressedNow;
            if (pressedNow || Up) Position = pos;
            Tap = false;
            if (Down) { PressPosition = pos; s_pressTime = Time.unscaledTime; IsDragging = false; }
            if (Pressed && !IsDragging && (pos - PressPosition).magnitude > TapMaxPixels) IsDragging = true;
            if (Up)
            {
                Tap = !IsDragging && Time.unscaledTime - s_pressTime < TapMaxTime;
                IsDragging = false;
            }
        }

        static void ReadRaw(out bool pressed, out Vector2 pos)
        {
#if ENABLE_INPUT_SYSTEM && RESTAGE_INPUT_SYSTEM
            var p = UnityEngine.InputSystem.Pointer.current;
            if (p != null)
            {
                pressed = p.press.isPressed;
                pos = p.position.ReadValue();
                return;
            }
            pressed = false; pos = Position;
#else
            if (Input.touchCount > 0)
            {
                var t = Input.GetTouch(0);
                pressed = t.phase != TouchPhase.Ended && t.phase != TouchPhase.Canceled;
                pos = t.position;
                return;
            }
            pressed = Input.GetMouseButton(0);
            pos = Input.mousePosition;
#endif
        }
    }
}