// ReStage: runtime-built uGUI (no prefabs/scene setup needed): status bar, warnings, two button rows, palette,
// minimap, stats overlay and a progress bar. Works with the Input System UI module or the legacy one.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ReStage
{
    public class ReStageUI : MonoBehaviour
    {
        Canvas m_Canvas;
        RectTransform m_Safe;
        Text m_Status, m_Warnings, m_Stats;
        GameObject m_WarningsPanel, m_StatsPanel;
        RectTransform m_Main, m_Context, m_Palette, m_PaletteContent;
        ScrollRect m_PaletteScroll;
        RawImage m_Minimap, m_Debug;
        GameObject m_MinimapPanel;
        Image m_ProgressFill;
        Text m_Cross;
        GameObject m_Progress;
        Font m_Font, m_FontBold;

        void Bold(Text t)
        {
            if (m_FontBold != null) { t.font = m_FontBold; t.fontStyle = FontStyle.Normal; }
            else t.fontStyle = FontStyle.Bold;
        }
        readonly List<RaycastResult> m_Hits = new List<RaycastResult>();
        PointerEventData m_Ped;
        EventSystem m_PedEs;

        public static readonly Color Bg = new Color(0.07f, 0.08f, 0.10f, 0.84f);
        public static readonly Color BtnCol = new Color(0.17f, 0.19f, 0.23f, 0.96f);
        public static readonly Color BtnOn = new Color(0.12f, 0.64f, 0.58f, 1f);
        public static readonly Color Accent = new Color(0.98f, 0.78f, 0.25f, 1f);
        static Sprite s_Round;

        /// <summary>9-sliced rounded-rectangle sprite generated in code (no assets needed).</summary>
        public static Sprite Round
        {
            get
            {
                if (s_Round != null) return s_Round;
                const int size = 64; const float r = 22f;
                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                var px = new Color32[size * size];
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        float cx = Mathf.Clamp(x + 0.5f, r, size - r), cy = Mathf.Clamp(y + 0.5f, r, size - r);
                        float d = Mathf.Sqrt((x + 0.5f - cx) * (x + 0.5f - cx) + (y + 0.5f - cy) * (y + 0.5f - cy));
                        byte a = (byte)(Mathf.Clamp01(r - d + 0.5f) * 255);
                        px[y * size + x] = new Color32(255, 255, 255, a);
                    }
                tex.SetPixels32(px); tex.Apply();
                s_Round = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(24, 24, 24, 24));
                return s_Round;
            }
        }

        static void Style(Image img, Color c, bool shadow = true)
        {
            img.sprite = Round; img.type = Image.Type.Sliced; img.color = c;
            img.pixelsPerUnitMultiplier = 1.6f;
            if (shadow && img.GetComponent<Shadow>() == null)
            {
                var sh = img.gameObject.AddComponent<Shadow>();
                sh.effectColor = new Color(0, 0, 0, 0.45f); sh.effectDistance = new Vector2(0, -4);
            }
        }

        public void Build()
        {
            // Lato (SIL OFL) from Resources/ReStage/Fonts; falls back to Unity's built-in font
            m_Font = Resources.Load<Font>("ReStage/Fonts/Lato-Regular");
            m_FontBold = Resources.Load<Font>("ReStage/Fonts/Lato-Bold");
            if (m_Font == null) m_Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            EnsureEventSystem();

            var cgo = new GameObject("ReStage UI", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            cgo.transform.SetParent(transform, false);
            m_Canvas = cgo.GetComponent<Canvas>();
            m_Canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            m_Canvas.sortingOrder = 100;
            var scaler = cgo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080, 1920);
            scaler.matchWidthOrHeight = 0.5f;

            m_Safe = NewRect("safe", cgo.transform);
            Stretch(m_Safe);
            ApplySafeArea();

            // top: status
            var top = Panel("status", m_Safe, Bg);
            Anchor(top, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1));
            top.sizeDelta = new Vector2(-24, 170); top.anchoredPosition = new Vector2(0, -12);
            var title = Label(top, "RESTAGE", 24, TextAnchor.UpperLeft);
            Stretch(title.rectTransform, 26, 14);
            title.color = Accent; Bold(title);
            m_Status = Label(top, "", 32, TextAnchor.MiddleLeft);
            Stretch(m_Status.rectTransform, 26, 10);
            m_Status.rectTransform.offsetMax = new Vector2(-26, -40);

            m_WarningsPanel = Panel("warnings", m_Safe, new Color(0.35f, 0.05f, 0.05f, 0.75f)).gameObject;
            var wr = (RectTransform)m_WarningsPanel.transform;
            Anchor(wr, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1));
            wr.sizeDelta = new Vector2(-24, 150); wr.anchoredPosition = new Vector2(0, -190);
            m_Warnings = Label(wr, "", 28, TextAnchor.UpperLeft);
            Stretch(m_Warnings.rectTransform, 20, 8);
            m_WarningsPanel.SetActive(false);

            // bottom: main toolbar, context row, palette
            m_Main = Row("main", 140, 16);
            m_Context = Row("context", 120, 170);
            m_Palette = NewRect("palette", m_Safe);
            Anchor(m_Palette, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0));
            m_Palette.sizeDelta = new Vector2(-24, 220); m_Palette.anchoredPosition = new Vector2(0, 300);
            m_Palette.pivot = new Vector2(0.5f, 0f);
            // horizontally scrolling palette (swipe left/right when there are more tiles than fit)
            Style(m_Palette.gameObject.AddComponent<Image>(), new Color(0.05f, 0.06f, 0.08f, 0.72f));
            m_Palette.gameObject.AddComponent<RectMask2D>();
            m_PaletteScroll = m_Palette.gameObject.AddComponent<ScrollRect>();
            m_PaletteScroll.horizontal = true; m_PaletteScroll.vertical = false;
            m_PaletteScroll.movementType = ScrollRect.MovementType.Clamped;
            m_PaletteScroll.scrollSensitivity = 30f;
            m_PaletteContent = NewRect("content", m_Palette);
            m_PaletteContent.anchorMin = new Vector2(0, 0); m_PaletteContent.anchorMax = new Vector2(0, 1); m_PaletteContent.pivot = new Vector2(0, 0.5f);
            m_PaletteContent.offsetMin = Vector2.zero; m_PaletteContent.offsetMax = Vector2.zero;
            var grid = m_PaletteContent.gameObject.AddComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(100, 100); grid.spacing = new Vector2(10, 10);
            grid.padding = new RectOffset(6, 6, 6, 6);
            grid.startAxis = GridLayoutGroup.Axis.Horizontal;   // fill the top row first: first items = top-left
            grid.constraint = GridLayoutGroup.Constraint.FixedRowCount; grid.constraintCount = 2;
            grid.childAlignment = TextAnchor.MiddleLeft;
            m_PaletteContent.gameObject.AddComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            m_PaletteScroll.viewport = m_Palette;
            m_PaletteScroll.content = m_PaletteContent;
            m_Palette.gameObject.SetActive(false);

            // minimap (top-right under status)
            m_MinimapPanel = Panel("minimap", m_Safe, Bg).gameObject;
            var mr = (RectTransform)m_MinimapPanel.transform;
            Anchor(mr, new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1));
            mr.sizeDelta = new Vector2(340, 340); mr.anchoredPosition = new Vector2(-12, -360);
            m_Minimap = new GameObject("map", typeof(RawImage)).GetComponent<RawImage>();
            m_Minimap.transform.SetParent(mr, false);
            Stretch(m_Minimap.rectTransform, 8, 8);
            m_Minimap.raycastTarget = false;
            m_MinimapPanel.SetActive(false);

            // stats (top-left under status)
            m_StatsPanel = Panel("stats", m_Safe, Bg).gameObject;
            var sr = (RectTransform)m_StatsPanel.transform;
            Anchor(sr, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1));
            sr.sizeDelta = new Vector2(560, 300); sr.anchoredPosition = new Vector2(12, -360);
            m_Stats = Label(sr, "", 24, TextAnchor.UpperLeft);
            Stretch(m_Stats.rectTransform, 14, 10);
            m_Debug = new GameObject("shading probe", typeof(RawImage)).GetComponent<RawImage>();
            m_Debug.transform.SetParent(sr, false);
            Anchor(m_Debug.rectTransform, new Vector2(1, 0), new Vector2(1, 0), new Vector2(1, 0));
            m_Debug.rectTransform.sizeDelta = new Vector2(120, 200); m_Debug.rectTransform.anchoredPosition = new Vector2(-8, 8);
            m_Debug.raycastTarget = false;
            m_StatsPanel.SetActive(false);
            foreach (var g in m_StatsPanel.GetComponentsInChildren<Graphic>()) g.raycastTarget = false;

            // aiming cross for corner capture (screen point = RoomCaptureController.ReticleScreen)
            m_Cross = Label(cgo.transform, "+", 120, TextAnchor.MiddleCenter);
            var cr = m_Cross.rectTransform;
            cr.anchorMin = cr.anchorMax = new Vector2(0.5f, 0.55f); cr.pivot = new Vector2(0.5f, 0.5f);
            cr.sizeDelta = new Vector2(160, 160); cr.anchoredPosition = Vector2.zero;
            m_Cross.color = new Color(1f, 0.85f, 0.1f);
            var ol = m_Cross.gameObject.AddComponent<Outline>(); ol.effectColor = Color.black; ol.effectDistance = new Vector2(3, 3);
            m_Cross.gameObject.SetActive(false);

            // progress bar
            m_Progress = Panel("progress", m_Safe, Bg).gameObject;
            var pr = (RectTransform)m_Progress.transform;
            Anchor(pr, new Vector2(0.1f, 0.5f), new Vector2(0.9f, 0.5f), new Vector2(0.5f, 0.5f));
            pr.sizeDelta = new Vector2(0, 40);
            m_ProgressFill = new GameObject("fill", typeof(Image)).GetComponent<Image>();
            m_ProgressFill.transform.SetParent(pr, false);
            Style(m_ProgressFill, BtnOn, shadow: false);
            var fr = m_ProgressFill.rectTransform;
            fr.anchorMin = new Vector2(0, 0); fr.anchorMax = new Vector2(0, 1); fr.pivot = new Vector2(0, 0.5f);
            fr.offsetMin = new Vector2(4, 4); fr.offsetMax = new Vector2(4, -4);
            m_Progress.SetActive(false);
        }

        void EnsureEventSystem()
        {
            if (EventSystem.current != null || FindAnyObjectByType<EventSystem>() != null) return;
            var es = new GameObject("EventSystem", typeof(EventSystem));
#if ENABLE_INPUT_SYSTEM && RESTAGE_INPUT_SYSTEM
            es.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
#else
            es.AddComponent<StandaloneInputModule>();
#endif
        }

        Rect m_LastSafe;
        void Update()
        {
            if (Screen.safeArea != m_LastSafe) ApplySafeArea();
        }

        void ApplySafeArea()
        {
            if (m_Safe == null) return;
            var sa = Screen.safeArea; m_LastSafe = sa;
            if (Screen.width <= 0 || Screen.height <= 0) return;
            m_Safe.anchorMin = new Vector2(sa.xMin / Screen.width, sa.yMin / Screen.height);
            m_Safe.anchorMax = new Vector2(sa.xMax / Screen.width, sa.yMax / Screen.height);
            m_Safe.offsetMin = m_Safe.offsetMax = Vector2.zero;
        }

        // ------------------------------------------------------------------ public API
        public void SetStatus(string s) { if (m_Status != null) m_Status.text = s; }

        public void ShowCrosshair(bool on) { if (m_Cross != null && m_Cross.gameObject.activeSelf != on) m_Cross.gameObject.SetActive(on); }

        public void SetWarnings(IList<string> lines)
        {
            if (m_WarningsPanel == null) return;
            bool any = lines != null && lines.Count > 0;
            m_WarningsPanel.SetActive(any);
            if (!any) return;
            var shown = new List<string>();
            for (int i = 0; i < lines.Count && i < 4; i++) shown.Add(lines[i]);
            if (lines.Count > 4) shown.Add($"… and {lines.Count - 4} more");
            m_Warnings.text = string.Join("\n", shown);
        }

        public struct Btn
        {
            public string label; public Action onClick; public bool on; public Color? color;
            public Btn(string l, Action a, bool on = false, Color? color = null) { label = l; onClick = a; this.on = on; this.color = color; }
        }

        public void SetMain(params Btn[] buttons) => Fill(m_Main, buttons);
        public void SetContext(params Btn[] buttons) => Fill(m_Context, buttons);

        public struct PaletteItem
        {
            public Color color; public string label; public Texture texture; public Action onClick; public bool selected;
            public PaletteItem(Color c, string l, Action a, Texture t = null, bool sel = false) { color = c; label = l; onClick = a; texture = t; selected = sel; }
        }

        /// <summary>Grid of swatches / furniture tiles above the button rows. cell = tile size in reference pixels.</summary>
        public void SetPalette(IList<PaletteItem> items, Vector2? cell = null)
        {
            Clear(m_PaletteContent);
            bool any = items != null && items.Count > 0;
            m_Palette.gameObject.SetActive(any);
            if (!any) return;
            var grid = m_PaletteContent.GetComponent<GridLayoutGroup>();
            grid.cellSize = cell ?? new Vector2(100, 100);
            int rowsWanted = grid.cellSize.y >= 120 ? 2 : 3;
            grid.constraintCount = rowsWanted;
            int rows = Mathf.CeilToInt(items.Count / Mathf.Max(1f, Mathf.Floor((1056f + grid.spacing.x) / (grid.cellSize.x + grid.spacing.x))));
            int useRows = Mathf.Max(1, Mathf.Min(rowsWanted, rows));
            grid.constraintCount = useRows;
            m_Palette.sizeDelta = new Vector2(-24, useRows * (grid.cellSize.y + grid.spacing.y) + 12);
            m_PaletteContent.anchoredPosition = Vector2.zero;   // back to the start of the list
            foreach (var it in items)
            {
                var b = MakeButton(m_PaletteContent, it.label ?? "", it.onClick, it.color);
                var t = b.GetComponentInChildren<Text>();
                if (it.texture != null)
                {
                    var raw = new GameObject("thumb", typeof(RectTransform), typeof(RawImage)).GetComponent<RawImage>();
                    raw.transform.SetParent(b.transform, false);
                    raw.texture = it.texture; raw.raycastTarget = false;
                    raw.rectTransform.anchorMin = new Vector2(0, string.IsNullOrEmpty(it.label) ? 0 : 0.3f);
                    raw.rectTransform.anchorMax = Vector2.one;
                    raw.rectTransform.offsetMin = new Vector2(4, 4); raw.rectTransform.offsetMax = new Vector2(-4, -4);
                    raw.transform.SetAsFirstSibling();
                    if (t != null)
                    {
                        // dark strip under the label so it stays readable on bright thumbnails
                        var strip = new GameObject("label bg", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                        strip.transform.SetParent(b.transform, false);
                        strip.color = new Color(0f, 0f, 0f, 0.6f); strip.raycastTarget = false;
                        strip.rectTransform.anchorMin = new Vector2(0, 0); strip.rectTransform.anchorMax = new Vector2(1, 0.32f);
                        strip.rectTransform.offsetMin = new Vector2(4, 4); strip.rectTransform.offsetMax = new Vector2(-4, 0);
                        strip.transform.SetSiblingIndex(1);
                        t.alignment = TextAnchor.LowerCenter;
                        t.rectTransform.anchorMin = new Vector2(0, 0); t.rectTransform.anchorMax = new Vector2(1, 0.32f);
                        t.rectTransform.offsetMin = new Vector2(6, 4); t.rectTransform.offsetMax = new Vector2(-6, 0);
                        t.alignment = TextAnchor.MiddleCenter;
                        t.transform.SetAsLastSibling();
                    }
                }
                if (t != null)
                {
                    t.resizeTextMaxSize = 24; t.fontSize = 22;
                    t.color = it.texture == null && it.color.grayscale > 0.55f ? Color.black : Color.white;
                }
                if (it.selected)
                {
                    var outline = b.AddComponent<Outline>();
                    outline.effectColor = new Color(0.2f, 0.95f, 1f); outline.effectDistance = new Vector2(5, 5);
                }
            }
        }

        public void ShowMinimap(Texture tex) { m_MinimapPanel.SetActive(tex != null); m_Minimap.texture = tex; }

        public void ShowStats(string text, Texture debug)
        {
            m_StatsPanel.SetActive(text != null);
            if (text != null) m_Stats.text = text;
            m_Debug.texture = debug;
            m_Debug.gameObject.SetActive(debug != null);
        }

        public void ShowProgress(float? t)
        {
            m_Progress.SetActive(t.HasValue);
            if (!t.HasValue) return;
            var pr = (RectTransform)m_Progress.transform;
            float w = pr.rect.width - 8;
            m_ProgressFill.rectTransform.sizeDelta = new Vector2(Mathf.Clamp01(t.Value) * w, m_ProgressFill.rectTransform.sizeDelta.y);
        }

        /// <summary>True if the screen point is over any ReStage UI element (taps there are not passed to AR tools).</summary>
        public bool IsOverUI(Vector2 screen)
        {
            var es = EventSystem.current;
            if (es == null) return false;
            if (m_Ped == null || m_PedEs != es) { m_Ped = new PointerEventData(es); m_PedEs = es; }
            m_Ped.position = screen;
            m_Hits.Clear();
            es.RaycastAll(m_Ped, m_Hits);
            return m_Hits.Count > 0;
        }

        // ------------------------------------------------------------------ helpers
        RectTransform Row(string name, float height, float y)
        {
            var r = NewRect(name, m_Safe);
            Anchor(r, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0));
            r.sizeDelta = new Vector2(-24, height); r.anchoredPosition = new Vector2(0, y);
            Style(r.gameObject.AddComponent<Image>(), new Color(0.05f, 0.06f, 0.08f, 0.72f));
            var h = r.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.padding = new RectOffset(10, 10, 10, 10);
            h.spacing = 10; h.childForceExpandWidth = true; h.childForceExpandHeight = true;
            h.childControlWidth = true; h.childControlHeight = true;
            return r;
        }

        void Fill(RectTransform row, Btn[] buttons)
        {
            Clear(row);
            row.gameObject.SetActive(buttons != null && buttons.Length > 0);
            if (buttons == null) return;
            foreach (var b in buttons) MakeButton(row, b.label, b.onClick, b.color ?? (b.on ? BtnOn : BtnCol));
        }

        static void Clear(RectTransform r)
        {
            for (int i = r.childCount - 1; i >= 0; i--) Destroy(r.GetChild(i).gameObject);
        }

        GameObject MakeButton(Transform parent, string label, Action onClick, Color color)
        {
            var go = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            Style(img, color, shadow: false);
            var btn = go.GetComponent<Button>();
            var cb = btn.colors; cb.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f); cb.highlightedColor = Color.white; cb.selectedColor = Color.white; cb.fadeDuration = 0.05f; btn.colors = cb;
            if (onClick != null) btn.onClick.AddListener(() => onClick());
            var t = Label(go.transform, label, 30, TextAnchor.MiddleCenter);
            Stretch(t.rectTransform, 6, 4);
            t.resizeTextForBestFit = true; t.resizeTextMinSize = 16; t.resizeTextMaxSize = 32;
            if (color == BtnOn) Bold(t);
            t.raycastTarget = false;
            return go;
        }

        Text Label(Transform parent, string text, int size, TextAnchor anchor)
        {
            var go = new GameObject("text", typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = m_Font; t.fontSize = size; t.alignment = anchor; t.color = Color.white; t.text = text;
            t.horizontalOverflow = HorizontalWrapMode.Wrap; t.verticalOverflow = VerticalWrapMode.Truncate;
            t.raycastTarget = false;
            return t;
        }

        static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        static RectTransform Panel(string name, Transform parent, Color c)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            Style(go.GetComponent<Image>(), c);
            return (RectTransform)go.transform;
        }

        static void Anchor(RectTransform r, Vector2 min, Vector2 max, Vector2 pivot) { r.anchorMin = min; r.anchorMax = max; r.pivot = pivot; }

        static void Stretch(RectTransform r, float padX = 0, float padY = 0)
        {
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
            r.offsetMin = new Vector2(padX, padY); r.offsetMax = new Vector2(-padX, -padY);
        }
    }
}