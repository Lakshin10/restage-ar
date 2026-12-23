// ReStage evaluation logging (CSV files in Application.persistentDataPath/metrics, visible in the iOS Files app):
//   E1 overlay accuracy: tap the real tape marker at a room corner -> pixel error, floor-position error (cm),
//      camera distance, and distance walked since alignment (drift).
//   E3 performance: frame rate once per second, style-switch latency, solver time per room x style.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ReStage.Core;
using UnityEngine;

namespace ReStage
{
    public class MetricsLogger : MonoBehaviour
    {
        public event Action<string> Status;
        public bool loggingFps = true;

        string m_Dir, m_SessionId;
        Camera m_Cam;
        ApartmentView m_View;
        ARHitHelper m_Hit;
        Vector3 m_LastCamPos;
        public float WalkedMeters { get; private set; }
        float m_AlignTime;
        float m_FpsAccum; int m_FpsFrames; float m_FpsTimer;
        public float Fps { get; private set; }
        public double LastStyleSwitchMs { get; private set; }
        public double LastStyleSwitchFrameMs { get; private set; }
        float m_SwitchStart = -1;

        // E1 marker mode
        bool m_MarkerMode;
        readonly List<GameObject> m_CornerMarks = new List<GameObject>();

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public void Init(Camera cam, ApartmentView view, ARHitHelper hit)
        {
            m_Cam = cam; m_View = view; m_Hit = hit;
            m_SessionId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            m_Dir = Path.Combine(Application.persistentDataPath, "metrics");
            Directory.CreateDirectory(m_Dir);
            m_LastCamPos = cam.transform.position;
        }

        public string Dir => m_Dir;

        void Append(string file, string header, string line)
        {
            string path = Path.Combine(m_Dir, file);
            bool exists = File.Exists(path);
            using (var w = new StreamWriter(path, true))
            {
                if (!exists) w.WriteLine(header);
                w.WriteLine(line);
            }
        }

        static string F(double v, string fmt = "0.###") => v.ToString(fmt, Inv);

        public void MarkAligned()
        {
            WalkedMeters = 0;
            m_AlignTime = Time.realtimeSinceStartup;
            if (m_Cam != null) m_LastCamPos = m_Cam.transform.position;
        }

        void Update()
        {
            if (m_Cam == null) return;
            var p = m_Cam.transform.position;
            float step = (p - m_LastCamPos).magnitude;
            if (step < 1.0f) WalkedMeters += step; // ignore tracking jumps
            m_LastCamPos = p;

            m_FpsAccum += Time.unscaledDeltaTime; m_FpsFrames++; m_FpsTimer += Time.unscaledDeltaTime;
            if (m_FpsTimer >= 1f)
            {
                Fps = m_FpsFrames / m_FpsAccum;
                if (loggingFps)
                {
                    var room = m_View != null ? m_View.RoomAtWorld(p) : null;
                    Append($"e3_fps_{m_SessionId}.csv", "t_s,fps,style,room,redesign_visible",
                        $"{F(Time.realtimeSinceStartup, "0.0")},{F(Fps, "0.0")},{m_View?.ActiveStyle},{room?.room.id},{m_View?.RedesignVisible}");
                }
                m_FpsAccum = 0; m_FpsFrames = 0; m_FpsTimer = 0;
            }
            if (m_SwitchStart >= 0)
            {
                // first frame rendered after the switch
                LastStyleSwitchFrameMs = (Time.realtimeSinceStartup - m_SwitchStart) * 1000.0;
                Append($"e3_style_switch_{m_SessionId}.csv", "t_s,style,cpu_ms,to_next_frame_ms", $"{F(Time.realtimeSinceStartup, "0.0")},{m_View.ActiveStyle},{F(LastStyleSwitchMs, "0.00")},{F(LastStyleSwitchFrameMs, "0.0")}");
                m_SwitchStart = -1;
            }
        }

        public void LogStyleSwitch(double cpuMs)
        {
            LastStyleSwitchMs = cpuMs;
            m_SwitchStart = Time.realtimeSinceStartup - (float)(cpuMs / 1000.0);
        }

        public void LogSolver(IEnumerable<DesignJobResult> results)
        {
            foreach (var r in results)
            {
                var rep = r.report;
                Append($"e2e3_solver_{m_SessionId}.csv", "room,style,items,ms,cost,hard_ok,hard_violations,soft_violations,dropped",
                    $"{r.roomId},{r.styleId},{r.design.furniture.Count},{F(r.millis, "0.0")},{F(r.layout?.cost ?? 0, "0.00")},{r.layout?.hardSatisfied ?? true}," +
                    $"{rep?.HardCount ?? 0},{(rep == null ? 0 : rep.violations.Count - rep.HardCount)},{string.Join(" ", r.design.dropped)}");
            }
        }

        // ------------------------------------------------------------------ E1 marker mode
        public bool MarkerMode => m_MarkerMode;

        public void SetMarkerMode(bool on)
        {
            m_MarkerMode = on;
            foreach (var g in m_CornerMarks) if (g != null) Destroy(g);
            m_CornerMarks.Clear();
            if (!on || m_View == null) return;
            var mat = MaterialLibrary.Unlit(new Color(0.1f, 0.9f, 1f, 0.9f), true);
            foreach (var rv in m_View.rooms.Values)
                foreach (var c in rv.room.floorPolygon)
                {
                    var g = Prims.Make(Prims.Cylinder, mat, rv.transform, "E1 corner");
                    g.transform.localPosition = Plan.ToLocal(c, 0.003f);
                    g.transform.localScale = new Vector3(0.03f, 0.002f, 0.03f);
                    var pole = Prims.Make(Prims.Cube, mat, g.transform.parent, "E1 pole");
                    pole.transform.localPosition = Plan.ToLocal(c, 0.15f);
                    pole.transform.localScale = new Vector3(0.006f, 0.3f, 0.006f);
                    m_CornerMarks.Add(g); m_CornerMarks.Add(pole);
                }
            Status?.Invoke("E1: tap exactly on the real tape marker at a corner (the cyan marks are where ReStage thinks the corners are).");
        }

        public void Tick(bool overUI)
        {
            if (!m_MarkerMode || !PointerInput.Tap || overUI || m_View == null) return;
            Vector2 tap = PointerInput.Position;
            // nearest projected model corner
            RoomView bestRoom = null; int bestIdx = -1; float bestPx = float.MaxValue; Vector3 bestWorld = default;
            foreach (var rv in m_View.rooms.Values)
                for (int i = 0; i < rv.room.floorPolygon.Count; i++)
                {
                    var w = rv.PlanToWorld(rv.room.floorPolygon[i]);
                    var sp = m_Cam.WorldToScreenPoint(w);
                    if (sp.z <= 0.05f) continue;
                    float d = ((Vector2)sp - tap).magnitude;
                    if (d < bestPx) { bestPx = d; bestIdx = i; bestRoom = rv; bestWorld = w; }
                }
            if (bestRoom == null || bestPx > Screen.height * 0.15f) { Status?.Invoke("E1: no model corner near that tap."); return; }

            float worldErrCm = float.NaN;
            if (ARHitHelper.RayPlane(m_Hit.ScreenRay(tap), bestWorld.y, out var tapWorld))
            {
                var d = tapWorld - bestWorld; d.y = 0;
                worldErrCm = d.magnitude * 100f;
            }
            float camDist = (m_Cam.transform.position - bestWorld).magnitude;
            Append($"e1_overlay_{m_SessionId}.csv", "t_s,room,corner,cam_dist_m,pixel_error_px,floor_error_cm,walked_m,since_align_s,screen_w,screen_h",
                $"{F(Time.realtimeSinceStartup, "0.0")},{bestRoom.room.id},{bestIdx},{F(camDist, "0.00")},{F(bestPx, "0.0")},{F(worldErrCm, "0.0")},{F(WalkedMeters, "0.0")},{F(Time.realtimeSinceStartup - m_AlignTime, "0")},{Screen.width},{Screen.height}");
            Status?.Invoke($"E1 logged: {bestRoom.room.id} corner {bestIdx}: {bestPx:0} px, {worldErrCm:0.0} cm at {camDist:0.0} m (walked {WalkedMeters:0.0} m).");
        }
    }
}
