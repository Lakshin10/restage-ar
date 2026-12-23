// ReStage: paint colors and surface textures, loaded from Resources/ReStage/paints.csv and textures.csv.
//   paints.csv:   id,style,name,hex,role,brand_ref           (role: base | accent)
//   textures.csv: id,file,kind,real_size_m,name,source_url    (kind: floor | wall; file in Resources/ReStage/Textures)
// Textures are used through the material spec "tex:<id>" (see MaterialLibrary).
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace ReStage
{
    public class PaintColor
    {
        public string id, style, name, hex, role, brandRef;
        public string Spec => "paint:" + hex;
    }

    public class SurfaceTexture
    {
        public string id, file, kind, name, sourceUrl;
        public float realSizeM = 1f;
        public Texture2D texture;
        public string Spec => "tex:" + id;
    }

    public static class PaintCatalog
    {
        public static readonly List<PaintColor> Paints = new List<PaintColor>();
        public static readonly List<SurfaceTexture> Textures = new List<SurfaceTexture>();
        static bool s_Loaded;

        public static void Load()
        {
            if (s_Loaded) return;
            s_Loaded = true;
            var p = Resources.Load<TextAsset>("ReStage/paints");
            if (p != null)
                foreach (var row in Csv.Parse(p.text))
                {
                    string hex = row.Get("hex");
                    if (string.IsNullOrEmpty(hex)) continue;
                    if (!hex.StartsWith("#")) hex = "#" + hex;
                    Paints.Add(new PaintColor
                    {
                        id = row.Get("id"), style = row.Get("style", "any").ToLowerInvariant(), name = row.Get("name"),
                        hex = hex.ToUpperInvariant(), role = row.Get("role", "base").ToLowerInvariant(), brandRef = row.Get("brand_ref"),
                    });
                }
            var t = Resources.Load<TextAsset>("ReStage/textures");
            if (t != null)
                foreach (var row in Csv.Parse(t.text))
                {
                    string file = row.Get("file");
                    if (string.IsNullOrEmpty(file)) continue;
                    var tex = Resources.Load<Texture2D>("ReStage/Textures/" + System.IO.Path.GetFileNameWithoutExtension(file));
                    if (tex == null) { Debug.LogWarning($"[ReStage] texture '{file}' listed in textures.csv not found in Resources/ReStage/Textures"); continue; }
                    tex.wrapMode = TextureWrapMode.Repeat;
                    float.TryParse(row.Get("real_size_m", "1"), NumberStyles.Float, CultureInfo.InvariantCulture, out float size);
                    var st = new SurfaceTexture
                    {
                        id = row.Get("id", System.IO.Path.GetFileNameWithoutExtension(file)), file = file,
                        kind = row.Get("kind", "floor").ToLowerInvariant(), name = row.Get("name"), sourceUrl = row.Get("source_url"),
                        realSizeM = size > 0.05f ? size : 1f, texture = tex,
                    };
                    st.name = string.IsNullOrEmpty(st.name) ? st.id : st.name;
                    Textures.Add(st);
                }
            Debug.Log($"[ReStage] paint catalog: {Paints.Count} paints, {Textures.Count} textures");
        }

        public static SurfaceTexture Texture(string id) => Textures.FirstOrDefault(x => x.id == id);

        /// <summary>Paints for a style (plus style "any"), bases first. Falls back to the built-in palette when no CSV is present.</summary>
        public static List<PaintColor> ForStyle(string style)
        {
            Load();
            var list = Paints.Where(x => style == null || x.style == "any" || x.style == style).OrderBy(x => x.role == "base" ? 0 : 1).ToList();
            if (list.Count == 0) list = Paints.ToList();
            if (list.Count == 0)
                list = MaterialLibrary.PaintPalette.Select((h, i) => new PaintColor { id = "p" + i, hex = h, name = h, role = "base", style = "any" }).ToList();
            return list;
        }
    }

    /// <summary>Minimal CSV reader (header row, commas, double-quoted fields).</summary>
    public static class Csv
    {
        public class Row
        {
            public Dictionary<string, string> values = new Dictionary<string, string>();
            public string Get(string key, string def = "") => values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : def;
        }

        public static List<Row> Parse(string text)
        {
            var rows = new List<Row>();
            var lines = SplitRecords(text);
            if (lines.Count == 0) return rows;
            var header = lines[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
            for (int i = 1; i < lines.Count; i++)
            {
                var f = lines[i];
                if (f.Count == 0 || f.All(string.IsNullOrWhiteSpace)) continue;
                var r = new Row();
                for (int c = 0; c < header.Count && c < f.Count; c++) r.values[header[c]] = f[c];
                rows.Add(r);
            }
            return rows;
        }

        static List<List<string>> SplitRecords(string text)
        {
            var records = new List<List<string>>();
            var cur = new List<string>();
            var sb = new System.Text.StringBuilder();
            bool quoted = false;
            text = (text ?? "").TrimStart('﻿');
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (quoted)
                {
                    if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                    else if (ch == '"') quoted = false;
                    else sb.Append(ch);
                    continue;
                }
                if (ch == '"') quoted = true;
                else if (ch == ',') { cur.Add(sb.ToString()); sb.Clear(); }
                else if (ch == '\n' || ch == '\r')
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    cur.Add(sb.ToString()); sb.Clear();
                    records.Add(cur); cur = new List<string>();
                }
                else sb.Append(ch);
            }
            if (sb.Length > 0 || cur.Count > 0) { cur.Add(sb.ToString()); records.Add(cur); }
            return records;
        }
    }
}
