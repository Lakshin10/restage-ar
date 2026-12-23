// ReStage: aligns a saved / demo apartment to the real one with two floor-corner taps ("corner_taps" alignment).
// Corner A and B are the first two corners tapped when the apartment was captured (shown on the minimap).
using System;
using ReStage.Core;
using UnityEngine;
using Pose = UnityEngine.Pose;

namespace ReStage
{
    public class AlignmentController : MonoBehaviour
    {
        public event Action<string> Status;
        public event Action<Pose, float> Aligned;   // frame pose, length error (m)

        ARHitHelper m_Hit;
        Apartment m_Apt;
        Vec2 m_A, m_B;
        Vector3? m_TapA;
        bool m_Active;
        GameObject m_MarkerA;
        LineRenderer m_Line;

        public bool Active => m_Active;
        public Vec2 PlanA => m_A;
        public Vec2 PlanB => m_B;
        public bool WaitingForB => m_TapA.HasValue;

        public void Begin(ARHitHelper hit, Apartment apt)
        {
            m_Hit = hit; m_Apt = apt;
            var room = apt.GetRoom(apt.originRoom) ?? apt.rooms[0];
            m_A = room.floorPolygon[Mathf.Clamp(apt.originCorner, 0, room.WallCount - 1)];
            m_B = room.floorPolygon[apt.AlignCornerB(room)];
            m_TapA = null;
            m_Active = true;
            if (m_Line == null) m_Line = Prims.Line(transform, new Color(0.2f, 0.9f, 1f), 0.012f);
            m_Line.positionCount = 0;
            if (m_MarkerA == null)
            {
                m_MarkerA = Prims.Make(Prims.Cylinder, MaterialLibrary.Unlit(new Color(0.2f, 0.9f, 1f), true), transform, "align A");
                m_MarkerA.transform.localScale = new Vector3(0.06f, 0.002f, 0.06f);
            }
            m_MarkerA.SetActive(false);
            Status?.Invoke($"Align: tap floor corner A of the {RoomCaptureController.Pretty(room.type)} (see the map). The wall A→B is {Vec2.Distance(m_A, m_B):0.00} m long.");
        }

        public void Cancel()
        {
            m_Active = false;
            if (m_MarkerA != null) m_MarkerA.SetActive(false);
            if (m_Line != null) m_Line.positionCount = 0;
        }

        public void Tick(bool overUI)
        {
            if (!m_Active || !PointerInput.Tap || overUI) return;
            if (!m_Hit.RaycastFloor(PointerInput.Position, out var p, out _)) { Status?.Invoke("Point at the floor until it is detected, then tap the corner."); return; }
            p = m_Hit.SnapToWalls(p, 0.2f, out _);
            if (!m_TapA.HasValue)
            {
                m_TapA = p;
                m_MarkerA.SetActive(true);
                m_MarkerA.transform.position = p + Vector3.up * 0.003f;
                Status?.Invoke("Now tap floor corner B (the next corner along the wall).");
                return;
            }
            Vector3 a = m_TapA.Value, b = p;
            m_Line.positionCount = 2;
            m_Line.SetPosition(0, a + Vector3.up * 0.004f); m_Line.SetPosition(1, b + Vector3.up * 0.004f);

            Vector3 dW = b - a; dW.y = 0;
            Vector3 dP = Plan.ToLocal(m_B - m_A);
            float yaw = Vector3.SignedAngle(dP, dW, Vector3.up);
            var rot = Quaternion.AngleAxis(yaw, Vector3.up);
            // put the midpoint of the plan segment on the midpoint of the tapped segment (splits length error evenly)
            Vector3 midW = (a + b) * 0.5f;
            Vector3 midP = Plan.ToLocal((m_A + m_B) * 0.5);
            var pos = midW - rot * midP;
            pos.y = m_Hit.FloorY ?? midW.y;
            float lenErr = dW.magnitude - (float)Vec2.Distance(m_A, m_B);
            m_Active = false;
            m_MarkerA.SetActive(false);
            Aligned?.Invoke(new Pose(pos, rot), lenErr);
        }
    }
}
