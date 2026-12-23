// ReStage: estimates L~_W, the median camera luminance of each visible wall / floor, for the recolor shader.
// Every few frames the AR camera background is blitted into a small linear render texture, read back asynchronously,
// and sampled at points on each surface that are visible from the camera. The per-surface median is smoothed with an
// exponential moving average and pushed to the surface renderer through a MaterialPropertyBlock (_MedianLum).
using System.Collections.Generic;
using ReStage.Core;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;

namespace ReStage
{
    public class SurfaceShadingEstimator : MonoBehaviour
    {
        public int width = 192;
        public int everyNFrames = 5;
        [Range(0.01f, 1f)] public float emaAlpha = 0.25f;
        public float sampleSpacing = 0.3f;
        public int maxSamplesPerUpdate = 500;
        public int minSamplesPerSurface = 6;
        [Tooltip("Flip if the debug preview shows the camera image upside down relative to the screen.")]
        public bool flipY = false;

        Camera m_Cam;
        ARCameraBackground m_Bg;
        ApartmentView m_View;
        RenderTexture m_Rt;
        bool m_Pending;
        int m_Frame;
        MaterialPropertyBlock m_Mpb;

        class SurfaceSamples { public Vector3[] local; public Vector3 localNormal; public float ema = -1; }
        readonly Dictionary<SurfaceTag, SurfaceSamples> m_Samples = new Dictionary<SurfaceTag, SurfaceSamples>();
        struct Pending { public SurfaceTag tag; public Vector2 vp; }
        readonly List<Pending> m_Req = new List<Pending>();
        float m_GlobalEma = -1;

        public RenderTexture DebugTexture => m_Rt;
        public string DebugInfo { get; private set; } = "";
        public bool Supported { get; private set; } = true;

        public void Init(Camera cam, ARCameraBackground bg, ApartmentView view)
        {
            m_Cam = cam; m_Bg = bg; m_View = view;
            m_Mpb = new MaterialPropertyBlock();
            Supported = SystemInfo.supportsAsyncGPUReadback && bg != null;
            if (!Supported) DebugInfo = "Shading estimation unavailable (no AsyncGPUReadback or AR background); using defaults.";
        }

        public void Rebuild()
        {
            m_Samples.Clear();
            if (m_View == null) return;
            foreach (var rv in m_View.rooms.Values)
            {
                if (rv == null) continue;
                for (int i = 0; i < rv.walls.Count; i++) m_Samples[rv.walls[i]] = WallSamples(rv.room, i);
                m_Samples[rv.floor] = FloorSamples(rv.room);
            }
        }

        SurfaceSamples WallSamples(Room room, int w)
        {
            var pts = new List<Vector3>();
            Vec2 a = room.WallStart(w), dir = room.WallDir(w), n = room.WallInwardNormal(w);
            foreach (var pc in WallGeometry.Pieces(room, w))
                for (double u = pc.u0 + sampleSpacing * 0.5; u < pc.u1; u += sampleSpacing)
                    for (double v = System.Math.Max(pc.v0, 0.25) + sampleSpacing * 0.5; v < System.Math.Min(pc.v1, room.ceilingHeight - 0.2); v += sampleSpacing)
                        pts.Add(Plan.ToLocal(a + dir * u + n * 0.01, (float)v));
            return new SurfaceSamples { local = pts.ToArray(), localNormal = Plan.ToLocal(n).normalized };
        }

        SurfaceSamples FloorSamples(Room room)
        {
            var pts = new List<Vector3>();
            Geo.Bounds(room.floorPolygon, out var mn, out var mx);
            for (double x = mn.x + sampleSpacing * 0.5; x < mx.x; x += sampleSpacing)
                for (double y = mn.y + sampleSpacing * 0.5; y < mx.y; y += sampleSpacing)
                {
                    var p = new Vec2(x, y);
                    if (room.Contains(p) && Geo.DistanceToBoundary(room.floorPolygon, p) > 0.15) pts.Add(Plan.ToLocal(p, 0.01f));
                }
            return new SurfaceSamples { local = pts.ToArray(), localNormal = Vector3.up };
        }

        void EnsureRt()
        {
            int h = Mathf.Max(16, Mathf.RoundToInt(width * (float)Screen.height / Mathf.Max(1, Screen.width)));
            if (m_Rt != null && m_Rt.width == width && m_Rt.height == h) return;
            if (m_Rt != null) m_Rt.Release();
            m_Rt = new RenderTexture(width, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "ReStage shading probe" };
            m_Rt.Create();
        }

        void Update()
        {
            if (!Supported || m_View == null || m_Pending || !m_View.RedesignVisible) return;
            if (++m_Frame % everyNFrames != 0) return;
            if (m_Bg == null || m_Bg.material == null) return;
            if (m_Samples.Count == 0) Rebuild();

            EnsureRt();
            Graphics.Blit(null, m_Rt, m_Bg.material);

            // choose visible sample points now (the readback arrives a few frames later)
            m_Req.Clear();
            Vector3 camPos = m_Cam.transform.position;
            foreach (var kv in m_Samples)
            {
                var tag = kv.Key;
                if (tag == null || tag.surfaceRenderer == null || !tag.surfaceRenderer.isVisible) continue;
                var tr = tag.transform;
                Vector3 nW = tr.TransformDirection(kv.Value.localNormal);
                var pts = kv.Value.local;
                int stride = Mathf.Max(1, pts.Length / 80);
                for (int i = 0; i < pts.Length && m_Req.Count < maxSamplesPerUpdate; i += stride)
                {
                    Vector3 pw = tr.TransformPoint(pts[i]);
                    Vector3 toCam = camPos - pw;
                    if (Vector3.Dot(toCam, nW) <= 0.05f * toCam.magnitude) continue;
                    Vector3 vp = m_Cam.WorldToViewportPoint(pw);
                    if (vp.z < 0.2f || vp.x < 0.02f || vp.x > 0.98f || vp.y < 0.02f || vp.y > 0.98f) continue;
                    // line of sight: no other (real) wall between camera and point. Virtual furniture does not matter:
                    // the blitted camera image never contains it.
                    float dist = toCam.magnitude;
                    if (Physics.Raycast(camPos, -toCam / dist, out var hit, dist - 0.05f, ~0, QueryTriggerInteraction.Ignore)
                        && hit.collider.gameObject != tag.gameObject && hit.collider.GetComponent<SurfaceTag>() != null) continue;
                    m_Req.Add(new Pending { tag = tag, vp = vp });
                }
            }
            if (m_Req.Count == 0) return;
            var snapshot = new List<Pending>(m_Req);
            m_Pending = true;
            AsyncGPUReadback.Request(m_Rt, 0, TextureFormat.RGBA32, req => OnReadback(req, snapshot));
        }

        void OnReadback(AsyncGPUReadbackRequest req, List<Pending> samples)
        {
            m_Pending = false;
            if (req.hasError || this == null) return;
            NativeArray<Color32> data = req.GetData<Color32>();
            int w = req.width, h = req.height;
            var per = new Dictionary<SurfaceTag, List<float>>();
            var all = new List<float>(samples.Count);
            foreach (var s in samples)
            {
                int x = Mathf.Clamp((int)(s.vp.x * w), 0, w - 1);
                float vy = flipY ? 1f - s.vp.y : s.vp.y;
                int y = Mathf.Clamp((int)(vy * h), 0, h - 1);
                var c = data[y * w + x];
                float lum = (0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b) / 255f;
                if (!per.TryGetValue(s.tag, out var l)) per[s.tag] = l = new List<float>();
                l.Add(lum); all.Add(lum);
            }
            float global = Median(all);
            m_GlobalEma = m_GlobalEma < 0 ? global : Mathf.Lerp(m_GlobalEma, global, emaAlpha);

            foreach (var kv in m_Samples)
            {
                var tag = kv.Key; var st = kv.Value;
                if (tag == null || tag.surfaceRenderer == null) continue;
                if (per.TryGetValue(tag, out var l) && l.Count >= minSamplesPerSurface)
                {
                    float m = Median(l);
                    st.ema = st.ema < 0 ? m : Mathf.Lerp(st.ema, m, emaAlpha);
                }
                float value = st.ema >= 0 ? st.ema : m_GlobalEma;
                if (value < 0) continue;
                tag.surfaceRenderer.GetPropertyBlock(m_Mpb);
                m_Mpb.SetFloat("_MedianLum", Mathf.Max(0.01f, value));
                tag.surfaceRenderer.SetPropertyBlock(m_Mpb);
            }
            DebugInfo = $"shading: {samples.Count} samples, {per.Count} surfaces, global median {m_GlobalEma:0.000}";
        }

        static float Median(List<float> l)
        {
            if (l.Count == 0) return -1;
            l.Sort();
            return l.Count % 2 == 1 ? l[l.Count / 2] : 0.5f * (l[l.Count / 2 - 1] + l[l.Count / 2]);
        }

        void OnDestroy()
        {
            if (m_Rt != null) m_Rt.Release();
        }
    }
}
