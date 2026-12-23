// ReStage: materials for redesigned surfaces and placeholder furniture. Textures are generated procedurally
// so the project needs no texture assets. Material strings (apartment.json):
//   walls:  "paint:#RRGGBB", "wallpaper:linen[:#RRGGBB]", "brick:#RRGGBB"
//   floors: "oak_light", "walnut_dark", "ash_pale", "concrete_polished", or "paint:#RRGGBB"
using System.Collections.Generic;
using UnityEngine;

namespace ReStage
{
    public static class MaterialLibrary
    {
        public const string SurfaceShader = "ReStage/Surface";
        public const string OccluderShader = "ReStage/Occluder";
        public const string FurnitureShader = "ReStage/FurnitureLit";
        public const string UnlitShader = "ReStage/UnlitColor";

        static readonly Dictionary<string, Material> s_surface = new Dictionary<string, Material>();
        static readonly Dictionary<string, Texture2D> s_tex = new Dictionary<string, Texture2D>();
        static readonly Dictionary<Color, Material> s_furniture = new Dictionary<Color, Material>();
        static Material s_occluder;

        public static readonly string[] FloorOptions = { "oak_light", "walnut_dark", "ash_pale", "concrete_polished" };
        public static readonly string[] PaintPalette =
        {
            "#EEEAE3", "#F5F1E8", "#D9D6D0", "#E9E2D6", "#A7B8AE", "#9DB2A6", "#C9D6DF", "#7D8C9B",
            "#D8B8A0", "#C47C5A", "#E6C76E", "#5F6B5A", "#3E4A57", "#2F2F33",
        };
        public static readonly string[] WallFinishes = { "wallpaper:linen:#CDBFA8", "brick:#9A5B45", "brick:#C8C2B8" };

        public static Shader FindShader(string name)
        {
            var s = Shader.Find(name);
            if (s == null) Debug.LogError($"[ReStage] Shader '{name}' not found. Make sure Assets/ReStage/Resources/ReStage/Shaders is in the project.");
            return s;
        }

        public static Material Occluder
        {
            get
            {
                if (s_occluder == null) s_occluder = new Material(FindShader(OccluderShader)) { name = "ReStage Occluder" };
                return s_occluder;
            }
        }

        public static Material Unlit(Color c, bool overlay = false)
        {
            var m = new Material(FindShader(UnlitShader)) { name = "ReStage Unlit" };
            m.SetColor("_Color", c);
            m.SetFloat("_ZTest", overlay ? (float)UnityEngine.Rendering.CompareFunction.Always : (float)UnityEngine.Rendering.CompareFunction.LessEqual);
            m.renderQueue = overlay ? 4000 : 3100;
            return m;
        }

        public static Material Furniture(Color c)
        {
            if (s_furniture.TryGetValue(c, out var m) && m != null) return m;
            m = new Material(FindShader(FurnitureShader)) { name = "ReStage Furniture " + ColorUtil.ToHex(c) };
            m.SetColor("_BaseColor", c);
            s_furniture[c] = m;
            return m;
        }

        /// <summary>Shared material for a wall or floor finish. Per-wall shading statistics are set with MaterialPropertyBlocks.</summary>
        public static Material Surface(string spec, bool isFloor)
        {
            PaintCatalog.Load();
            string key = (isFloor ? "F|" : "W|") + spec;
            if (s_surface.TryGetValue(key, out var m) && m != null) return m;
            m = new Material(FindShader(SurfaceShader)) { name = "ReStage " + spec };
            Color tint = Color.white;
            Texture2D tex = null;
            Vector2 tile = Vector2.one;

            string[] parts = (spec ?? "").Split(':');
            string kind = parts[0];
            switch (kind)
            {
                case "paint":
                    tint = ColorUtil.Hex(parts.Length > 1 ? parts[1] : "#EEEAE3", Color.white);
                    break;
                case "wallpaper":
                    tex = Tex("linen", () => ProceduralTextures.Linen(256));
                    tile = new Vector2(0.5f, 0.5f);
                    tint = ColorUtil.Hex(parts.Length > 2 ? parts[2] : "#D8CDBB", Color.white);
                    break;
                case "brick":
                    tex = Tex("brick", () => ProceduralTextures.Brick(512));
                    tile = new Vector2(0.9f, 0.6f);
                    tint = ColorUtil.Hex(parts.Length > 1 ? parts[1] : "#9A5B45", Color.white);
                    m.SetFloat("_ShadingStrength", 0.85f);
                    break;
                case "oak_light":
                    tex = Tex(kind, () => ProceduralTextures.WoodPlanks(512, new Color(0.80f, 0.66f, 0.47f), 0.10f)); tile = new Vector2(1.2f, 1.2f); break;
                case "walnut_dark":
                    tex = Tex(kind, () => ProceduralTextures.WoodPlanks(512, new Color(0.40f, 0.27f, 0.18f), 0.12f)); tile = new Vector2(1.2f, 1.2f); break;
                case "ash_pale":
                    tex = Tex(kind, () => ProceduralTextures.WoodPlanks(512, new Color(0.86f, 0.80f, 0.68f), 0.07f)); tile = new Vector2(1.2f, 1.2f); break;
                case "tex":
                {
                    var st = PaintCatalog.Texture(parts.Length > 1 ? parts[1] : "");
                    if (st != null) { tex = st.texture; tile = new Vector2(st.realSizeM, st.realSizeM); }
                    if (parts.Length > 2) tint = ColorUtil.Hex(parts[2], Color.white);
                    break;
                }
                case "concrete_polished":
                    tex = Tex(kind, () => ProceduralTextures.Concrete(512, new Color(0.66f, 0.65f, 0.63f))); tile = new Vector2(2.0f, 2.0f); break;
                default:
                    tint = ColorUtil.Hex(kind, new Color(0.93f, 0.92f, 0.89f));
                    break;
            }
            // Real photo textures override the procedural ones: a row in textures.csv whose id is a built-in name
            // (oak_light, walnut_dark, ash_pale, concrete_polished, brick, linen) replaces that finish everywhere.
            string overrideId = kind == "wallpaper" ? (parts.Length > 1 ? parts[1] : "linen") : kind;
            var real = kind == "paint" || kind == "tex" ? null : PaintCatalog.Texture(overrideId);
            if (real != null && real.texture != null)
            {
                tex = real.texture;
                tile = new Vector2(real.realSizeM, real.realSizeM);
                tint = Color.white;                 // photo already has its real colors
                m.SetFloat("_ShadingStrength", 1f);
            }
            m.SetColor("_BaseColor", tint);
            if (tex != null) m.SetTexture("_BaseMap", tex);
            m.SetVector("_TileSize", new Vector4(tile.x, tile.y, 0, 0));
            m.SetFloat("_ShadowStrength", isFloor ? 0.75f : 0.35f);
            foreach (var kv in s_globalSurfaceParams) m.SetFloat(kv.Key, kv.Value);
            s_surface[key] = m;
            return m;
        }

        /// <summary>Sets a float on every surface material (e.g. _Mode 0/1 for the ratio shader vs. the blend fallback).</summary>
        public static void SetAllSurfaces(string property, float value)
        {
            foreach (var m in s_surface.Values) if (m != null) m.SetFloat(property, value);
            s_globalSurfaceParams[property] = value;
        }

        static readonly Dictionary<string, float> s_globalSurfaceParams = new Dictionary<string, float>();

        /// <summary>Floor choices for the paint menu: built-in procedural floors plus floor textures from textures.csv.</summary>
        public static List<string> FloorChoices()
        {
            PaintCatalog.Load();
            var l = new List<string>(FloorOptions);
            foreach (var t in PaintCatalog.Textures) if (t.kind == "floor") l.Add(t.Spec);
            return l;
        }

        /// <summary>Extra wall finishes: built-in wallpaper/brick plus wall textures from textures.csv.</summary>
        public static List<string> WallFinishChoices()
        {
            PaintCatalog.Load();
            var l = new List<string>(WallFinishes);
            foreach (var t in PaintCatalog.Textures) if (t.kind == "wall") l.Add(t.Spec);
            return l;
        }

        /// <summary>Short label for a material spec.</summary>
        public static string Label(string spec)
        {
            string[] parts = (spec ?? "").Split(':');
            if (parts[0] == "tex") { var st = PaintCatalog.Texture(parts.Length > 1 ? parts[1] : ""); return st?.name ?? "texture"; }
            if (parts[0] == "paint") { var p = PaintCatalog.Paints.Find(x => x.hex == (parts.Length > 1 ? parts[1].ToUpperInvariant() : "")); return p?.name ?? ""; }
            return parts[0].Replace('_', ' ');
        }

        /// <summary>Representative display color for UI swatches.</summary>
        public static Color SwatchColor(string spec)
        {
            string[] parts = (spec ?? "").Split(':');
            switch (parts[0])
            {
                case "paint": return ColorUtil.Hex(parts.Length > 1 ? parts[1] : "#FFFFFF", Color.white);
                case "wallpaper": return ColorUtil.Hex(parts.Length > 2 ? parts[2] : "#D8CDBB", Color.white);
                case "brick": return ColorUtil.Hex(parts.Length > 1 ? parts[1] : "#9A5B45", Color.white);
                case "oak_light": return new Color(0.80f, 0.66f, 0.47f);
                case "walnut_dark": return new Color(0.40f, 0.27f, 0.18f);
                case "ash_pale": return new Color(0.86f, 0.80f, 0.68f);
                case "concrete_polished": return new Color(0.66f, 0.65f, 0.63f);
                case "tex":
                {
                    var st = PaintCatalog.Texture(parts.Length > 1 ? parts[1] : "");
                    if (st == null || st.texture == null || !st.texture.isReadable) return new Color(0.7f, 0.65f, 0.55f);
                    return st.texture.GetPixelBilinear(0.5f, 0.5f, st.texture.mipmapCount - 1);
                }
                default: return Color.gray;
            }
        }

        static Texture2D Tex(string key, System.Func<Texture2D> make)
        {
            if (s_tex.TryGetValue(key, out var t) && t != null) return t;
            t = make();
            t.name = "ReStage " + key;
            s_tex[key] = t;
            return t;
        }
    }

    /// <summary>Small procedural textures (sRGB). Generated once at startup, ~10 ms each.</summary>
    public static class ProceduralTextures
    {
        static float Hash(int x, int y, int seed = 0)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 2147483647);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / 16777215f;
            }
        }

        static float ValueNoise(float x, float y, int seed)
        {
            int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
            float fx = x - xi, fy = y - yi;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
            float a = Hash(xi, yi, seed), b = Hash(xi + 1, yi, seed), c = Hash(xi, yi + 1, seed), d = Hash(xi + 1, yi + 1, seed);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }

        // tileable fractal noise over a period of 'period' cells
        static float Fbm(float u, float v, int period, int octaves, int seed)
        {
            float sum = 0, amp = 0.5f, norm = 0;
            for (int o = 0; o < octaves; o++)
            {
                int p = period << o;
                float x = u * p, y = v * p;
                int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
                float fx = x - xi, fy = y - yi;
                fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
                float a = Hash(xi % p, yi % p, seed + o), b = Hash((xi + 1) % p, yi % p, seed + o);
                float c = Hash(xi % p, (yi + 1) % p, seed + o), d = Hash((xi + 1) % p, (yi + 1) % p, seed + o);
                sum += amp * Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
                norm += amp; amp *= 0.5f;
            }
            return sum / norm;
        }

        static Texture2D New(int size)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, true, false)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
            };
            return t;
        }

        /// <summary>Planks along x, 6 rows per tile, staggered joints; tile = 1.2 m.</summary>
        public static Texture2D WoodPlanks(int size, Color baseCol, float variation)
        {
            var t = New(size);
            var px = new Color32[size * size];
            const int rows = 6;
            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                int row = Mathf.FloorToInt(v * rows);
                float inRow = v * rows - row;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    // two planks per row, with a per-row joint offset
                    float shift = Hash(row, 7) ;
                    float uu = Mathf.Repeat(u + shift, 1f);
                    int plank = uu < 0.5f ? 0 : 1;
                    float inPlank = uu < 0.5f ? uu * 2 : (uu - 0.5f) * 2;
                    float pv = (Hash(row, plank, 3) - 0.5f) * 2 * variation;
                    float grain = Fbm(u, v * 0.15f + row * 0.37f, 4, 3, 11) * 0.5f + 0.5f * Mathf.Sin((v * rows * 9f + Fbm(u, v, 4, 2, 5) * 6f) * Mathf.PI);
                    float g = 1f + pv + (grain - 0.5f) * 0.10f;
                    float seam = (inRow < 0.012f || inRow > 0.988f || inPlank < 0.004f || inPlank > 0.996f) ? 0.72f : 1f;
                    Color c = baseCol * g * seam;
                    c.a = 1;
                    px[y * size + x] = c;
                }
            }
            t.SetPixels32(px); t.Apply(true);
            return t;
        }

        public static Texture2D Concrete(int size, Color baseCol)
        {
            var t = New(size);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size, v = y / (float)size;
                    float n = Fbm(u, v, 6, 5, 21);
                    float spots = Hash(x, y, 9) > 0.996f ? 0.85f : 1f;
                    Color c = baseCol * (0.9f + 0.2f * n) * spots;
                    c.a = 1;
                    px[y * size + x] = c;
                }
            t.SetPixels32(px); t.Apply(true);
            return t;
        }

        /// <summary>Near-white woven pattern, multiplied by the wallpaper tint.</summary>
        public static Texture2D Linen(int size)
        {
            var t = New(size);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size, v = y / (float)size;
                    float warp = 0.5f + 0.5f * Mathf.Sin(x * Mathf.PI * 0.5f) * (Fbm(u, v * 0.2f, 16, 2, 31) - 0.3f);
                    float weft = 0.5f + 0.5f * Mathf.Sin(y * Mathf.PI * 0.5f) * (Fbm(u * 0.2f, v, 16, 2, 41) - 0.3f);
                    float g = 0.92f + 0.08f * (warp * 0.5f + weft * 0.5f) + (Fbm(u, v, 8, 3, 51) - 0.5f) * 0.06f;
                    var c = new Color(g, g, g, 1);
                    px[y * size + x] = c;
                }
            t.SetPixels32(px); t.Apply(true);
            return t;
        }

        /// <summary>Running-bond brick, tile 0.9 m x 0.6 m (4 x 8 bricks), near-white mortar; multiplied by the brick tint.</summary>
        public static Texture2D Brick(int size)
        {
            var t = New(size);
            var px = new Color32[size * size];
            const int cols = 4, rows = 8;
            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size * rows;
                int row = Mathf.FloorToInt(v);
                float fv = v - row;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size * cols + (row % 2 == 0 ? 0f : 0.5f);
                    int col = Mathf.FloorToInt(u);
                    float fu = u - col;
                    bool mortar = fv < 0.12f || fu < 0.04f;
                    float n = Fbm(x / (float)size, y / (float)size, 16, 3, 61);
                    // alpha = how much the material tint applies (the shader uses lerp(1, tint, alpha)): mortar stays grey
                    Color c;
                    if (mortar) { float m = 0.74f + 0.08f * n; c = new Color(m, m * 0.98f, m * 0.95f, 0f); }
                    else
                    {
                        float b = Mathf.Clamp01(0.78f + 0.22f * Hash(col % cols, row, 71) + (n - 0.5f) * 0.2f);
                        c = new Color(b, b * 0.97f, b * 0.95f, 1f);
                    }
                    px[y * size + x] = c;
                }
            }
            t.SetPixels32(px); t.Apply(true);
            return t;
        }
    }
}
