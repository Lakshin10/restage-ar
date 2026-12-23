// ReStage: tap two points (virtual walls/floor/furniture first, then AR planes) to measure a distance.
using UnityEngine;

namespace ReStage
{
    public class MeasureTool : MonoBehaviour
    {
        public event System.Action<string> Status;
        ARHitHelper m_Hit;
        LineRenderer m_Line;
        GameObject m_A, m_B;
        Vector3? m_First;
        public float LastDistance { get; private set; }

        public void Init(ARHitHelper hit)
        {
            m_Hit = hit;
            m_Line = Prims.Line(transform, new Color(0.3f, 1f, 0.6f), 0.01f);
            var mat = MaterialLibrary.Unlit(new Color(0.3f, 1f, 0.6f), true);
            m_A = Prims.Make(Prims.Sphere, mat, transform, "measure A"); m_A.transform.localScale = Vector3.one * 0.03f;
            m_B = Prims.Make(Prims.Sphere, mat, transform, "measure B"); m_B.transform.localScale = Vector3.one * 0.03f;
            Clear();
        }

        public void Clear()
        {
            m_First = null;
            if (m_Line != null) m_Line.positionCount = 0;
            if (m_A != null) m_A.SetActive(false);
            if (m_B != null) m_B.SetActive(false);
        }

        public void Tick(bool overUI)
        {
            if (!PointerInput.Tap || overUI) return;
            if (!m_Hit.RaycastAny(PointerInput.Position, out var p)) return;
            if (!m_First.HasValue || m_B.activeSelf)
            {
                Clear();
                m_First = p;
                m_A.SetActive(true); m_A.transform.position = p;
                Status?.Invoke("Measure: tap the second point.");
                return;
            }
            m_B.SetActive(true); m_B.transform.position = p;
            m_Line.positionCount = 2; m_Line.SetPosition(0, m_First.Value); m_Line.SetPosition(1, p);
            Vector3 d = p - m_First.Value;
            LastDistance = d.magnitude;
            Vector3 flat = d; flat.y = 0;
            Status?.Invoke($"Distance {d.magnitude:0.00} m (horizontal {flat.magnitude:0.00} m, vertical {Mathf.Abs(d.y):0.00} m). Tap to measure again.");
        }
    }
}
