using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using System.IO;
using SinmaiAlpha.Hosting;
using Object = UnityEngine.Object;

namespace SinmaiAlpha.Difficulty;

// Glyph metrics and edge widths for the game's level counters.
internal static class LevelTextStyle
{
    [Serializable] private sealed class Recipe
    {
        public float chineseBold = .65f, chineseOffsetX = -2;
        public float fontSize = 53.33333f, tracking = 10, gradientAngle = -52, gradientSplit = .49756f;
        public float strokeSize = 1.25f, shadowSize = 2.5f;
        public float shadowSpread = .30f;
    }
    private static Recipe recipe;
    private static Recipe Settings
    {
        get
        {
            if (recipe != null) return recipe;
            recipe = new Recipe();
            var path = FileSystem.ResolvePath("Sinmai-Alpha/ExtraDifficulty/level-text-style.json");
            try { if (File.Exists(path)) JsonUtility.FromJsonOverwrite(File.ReadAllText(path), recipe); }
            catch (Exception e) { MelonLoader.MelonLogger.Warning("[CustomLevelText] Default template used: " + e.Message); recipe = new Recipe(); }
            recipe.fontSize = Mathf.Clamp(recipe.fontSize, 8, 100); recipe.strokeSize = Mathf.Clamp(recipe.strokeSize, 0, 8);
            recipe.shadowSize = Mathf.Clamp(recipe.shadowSize, recipe.strokeSize, 12); recipe.gradientSplit = Mathf.Clamp(recipe.gradientSplit, .01f, .99f);
            recipe.shadowSpread = Mathf.Clamp01(recipe.shadowSpread); return recipe;
        }
    }
    private static TMP_FontAsset font, chineseFont, mixedFont;
    private static bool chineseFontChecked;
    private static Font systemHeiSource;
    private static string systemHeiPath;
    internal static UnityEngine.TextCore.LowLevel.FontEngineError LoadFontFace(Font source, int pointSize)
        => source == systemHeiSource && source != null
            ? UnityEngine.TextCore.LowLevel.FontEngine.LoadFontFace(systemHeiPath, pointSize)
            : UnityEngine.TextCore.LowLevel.FontEngine.LoadFontFace(source, pointSize);
    internal static UnityEngine.TextCore.LowLevel.FontEngineError LoadFontFace(Font source)
        => source == systemHeiSource && source != null
            ? UnityEngine.TextCore.LowLevel.FontEngine.LoadFontFace(systemHeiPath)
            : UnityEngine.TextCore.LowLevel.FontEngine.LoadFontFace(source);
    private static TMP_FontAsset FontForText(TMP_FontAsset native, string text)
    {
        bool missing = false;
        for (int i = 0; i < text.Length; i++)
        {
            if (!native.characterLookupTable.ContainsKey((uint)char.ConvertToUtf32(text, i))) missing = true;
            if (char.IsHighSurrogate(text[i])) i++;
        }
        if (!missing) return native;
        if (!chineseFontChecked)
        {
            chineseFontChecked = true;
            var installed = Font.GetOSInstalledFontNames();
            var name = installed.FirstOrDefault(n => n.Equals("SimHei", StringComparison.OrdinalIgnoreCase) || n == "黑体");
            systemHeiPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "simhei.ttf");
            if (name != null && File.Exists(systemHeiPath))
            {
                systemHeiSource = Font.CreateDynamicFontFromOSFont(name, 90);
                chineseFont = TMP_FontAsset.CreateFontAsset(systemHeiSource);
                chineseFont.name = "Sinmai-Alpha SimHei";
                mixedFont = Object.Instantiate(native);
                mixedFont.name = "Sinmai-Alpha Rodin with SimHei";
                mixedFont.fallbackFontAssetTable = new List<TMP_FontAsset> { chineseFont };
                mixedFont.ReadFontAssetDefinition();
            }
            else MelonLoader.MelonLogger.Warning("[CustomLevelText] Windows SimHei is unavailable; keeping native font.");
        }
        return mixedFont != null ? mixedFont : native;
    }

    internal readonly struct Ink
    {
        internal readonly Color Top, Bottom, Outline, Rim;
        private readonly Color solid, shoulder, light, tail;

        internal Ink(Color top, Color bottom, Color outline, Color shoulder, Color rim, Color tail)
        {
            Top = top; Bottom = bottom; Outline = outline; Rim = rim;
            solid = Premultiply(outline); this.shoulder = Premultiply(shoulder); light = Premultiply(rim); this.tail = Premultiply(tail);
        }

        internal static Color Premultiply(Color c) => new(c.r * c.a, c.g * c.a, c.b * c.a, c.a);

        // Pixel centres on the native zero lie 0.5, 1.5, ... pixels outside its face.
        // Interpolate covered RGB along with opacity so that the rim works on any card background.
        internal Color Border(float d)
        {
            if (d <= 1.5f) return solid;
            if (d <= 2.5f) return Color.LerpUnclamped(solid, shoulder, d - 1.5f);
            if (d <= 3.5f) return Color.LerpUnclamped(shoulder, light, d - 2.5f);
            if (d <= 4.5f) return Color.LerpUnclamped(light, tail, d - 3.5f);
            return tail * Mathf.Clamp01(5.5f - d);
        }
    }
    private static readonly Dictionary<(int, string, Ink), (Texture2D texture, float advance)> Cache = new();
    internal static TMP_FontAsset NativeFont()
    {
        if (font != null) return font;
        var fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
        font = fonts.FirstOrDefault(f => f.name.IndexOf("Rodin", StringComparison.OrdinalIgnoreCase) >= 0 && f.name.IndexOf("EB", StringComparison.OrdinalIgnoreCase) >= 0);
        if (font == null)
            { Resources.LoadAll<TMP_FontAsset>(""); font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(f => f.name.IndexOf("Rodin", StringComparison.OrdinalIgnoreCase) >= 0 && f.name.IndexOf("EB", StringComparison.OrdinalIgnoreCase) >= 0); }
        if (font != null) font.ReadFontAssetDefinition();
        return font;
    }

    internal static Texture2D Get(string text, Ink ink, out float advance)
    {
        advance = 0;
        var native = NativeFont();
        if (native == null) return null;
        native = FontForText(native, text);
        var key = (native.GetInstanceID(), text, ink);
        if (Cache.TryGetValue(key, out var cached)) { advance = cached.advance; return cached.texture; }
        if (Cache.Count >= 128)
        {
            var inUse = ExtraDifficulty.LevelTexturesInUse();
            foreach (var stale in Cache.Where(p => !inUse.Contains(p.Value.texture)).ToArray())
            { Cache.Remove(stale.Key); Object.Destroy(stale.Value.texture); }
        }
        var result = Render(text, ink, native, out advance);
        if (result != null) Cache[key] = (result, advance);
        return result;
    }

    private static Texture2D Render(string content, Ink ink, TMP_FontAsset native, out float advance)
    {
        advance = 0;
        var go = new GameObject("Sinmai-Alpha level text baker", typeof(RectTransform));
        go.hideFlags = HideFlags.HideAndDontSave;
        var label = go.AddComponent<TextMeshPro>();

        try
        {
            label.font = native; label.fontStyle = FontStyles.Normal;
            label.fontSize = Settings.fontSize * 20; // TMP 3D uses 0.1 units/point; bake at 2x resolution.
            label.characterSpacing = Settings.tracking / 10; label.richText = false; label.enableWordWrapping = false;
            label.color = Color.white; label.alignment = TextAlignmentOptions.BottomLeft;
            label.rectTransform.sizeDelta = new Vector2(8192, 256);
            // A native zero supplies the cap height and baseline for every following glyph.
            var sample = "0" + content;
            label.text = sample; label.ForceMeshUpdate();
            // Baking is immediate; the scratch mesh must never enter the scene render.
            label.GetComponent<MeshRenderer>().enabled = false;
            var info = label.textInfo;
            if (info.characterCount < 2) return null;
            var zero = info.characterInfo[0];
            var metrics = zero.textElement.glyph.metrics;
            // Native 48x60 number cells have 44 px of fill and a baseline 7 px above the bottom.
            float scale = 88f / (metrics.height * zero.scale);
            float zeroBottom = zero.baseLine + (metrics.horizontalBearingY - metrics.height) * zero.scale;
            float origin = info.characterInfo[1].origin;
            float leftEdge = origin, rightEdge = info.characterInfo[info.characterCount - 1].xAdvance;
            for (int i = 1; i < info.characterCount; i++)
            {
                var c = info.characterInfo[i];
                if (!c.isVisible) continue;
                var gm = c.textElement.glyph.metrics;
                float left = c.origin + gm.horizontalBearingX * c.scale;
                leftEdge = Mathf.Min(leftEdge, left);
                rightEdge = Mathf.Max(rightEdge, left + gm.width * c.scale);
            }
            const int pad = 6;
            advance = Mathf.Max(2, Mathf.CeilToInt((rightEdge - leftEdge) * scale) + 2 * pad) * .5f;
            // The shipped style corresponds to the zero's 2 px solid stroke and 3.5 px outer fade.
            float stroke = Settings.strokeSize * (2f / 1.25f);
            float rimScale = (Settings.shadowSize - Settings.strokeSize) / 1.25f * (1 + Settings.shadowSpread - .30f);
            int margin = Mathf.CeilToInt(stroke + 3.5f * rimScale) + 1;
            int width = 2 * (Mathf.Max(1, Mathf.RoundToInt(advance)) + 2 * margin), height = 2 * (60 + 2 * margin);
            var distances = new float[width * height];
            for (int i = 0; i < distances.Length; i++) distances[i] = width + height;
            var shared = label.fontSharedMaterials;
            // Dynamic SimHei adds glyphs to its atlas between strings. Refresh just
            // those masks; native Rodin's static atlas remains cached.
            var dynamicTextures = new HashSet<Texture>();
            for (var i = 1; i < info.characterCount; i++)
                if (info.characterInfo[i].isVisible && info.characterInfo[i].fontAsset == chineseFont)
                    dynamicTextures.Add(shared[info.characterInfo[i].materialReferenceIndex].mainTexture);
            foreach (var texture in dynamicTextures) Atlases.Remove(texture);
            for (var i = 1; i < info.characterCount; i++)
            {
                var character = info.characterInfo[i]; if (!character.isVisible) continue;
                if (character.textElement == null) continue;
                var isHan = character.fontAsset == chineseFont;
                var mesh = info.meshInfo[character.materialReferenceIndex]; var vi = character.vertexIndex;
                var atlas = ReadAtlas(shared[character.materialReferenceIndex].mainTexture);
                var bl = (Vector2)mesh.vertices[vi]; var tr = (Vector2)mesh.vertices[vi + 2];
                var uv0 = mesh.uvs0[vi]; var uv1 = mesh.uvs0[vi + 2];
                var left = 2 * margin + pad + (bl.x - leftEdge) * scale; var bottom = 2 * margin + 14 + (bl.y - zeroBottom) * scale;
                var right = 2 * margin + pad + (tr.x - leftEdge) * scale; var top = 2 * margin + 14 + (tr.y - zeroBottom) * scale;
                // Keep the fallback font on the same baseline as native Rodin.
                if (isHan) { var shift = Mathf.Clamp(Settings.chineseOffsetX, -3, 3) * 2 * scale; left += shift; right += shift; }
                if (right <= left || top <= bottom) continue;
                var du = (uv1.x - uv0.x) / (right - left); var dv = (uv1.y - uv0.y) / (top - bottom);
                for (var y = Mathf.Max(0, Mathf.FloorToInt(bottom)); y < Mathf.Min(height, Mathf.CeilToInt(top)); y++)
                for (var x = Mathf.Max(0, Mathf.FloorToInt(left)); x < Mathf.Min(width, Mathf.CeilToInt(right)); x++)
                {
                    var u = uv0.x + (x + .5f - left) * du; var v = uv0.y + (y + .5f - bottom) * dv;
                    var distance = atlas.Sample(u, v);
                    var dx = Mathf.Abs(atlas.Sample(u + du * .5f, v) - atlas.Sample(u - du * .5f, v));
                    var dy = Mathf.Abs(atlas.Sample(u, v + dv * .5f) - atlas.Sample(u, v - dv * .5f));
                    // Convert the font atlas's signed distance to pixels at this size. Only trust it near the contour.
                    var d = (.5f - distance) / Mathf.Max(.0001f, Mathf.Sqrt(dx * dx + dy * dy));
                    if (isHan) d -= Mathf.Clamp(Settings.chineseBold, 0, 2) * 2 * scale;
                    if (d <= 1.5f)
                    {
                        var iPixel = y * width + x;
                        distances[iPixel] = Mathf.Min(distances[iPixel], Mathf.Max(-2, d));
                    }
                }
            }
            if (!distances.Any(d => d < 0)) return null;
            ExtendDistances(distances, width, height);
            var styled = Style(distances, width, height, margin, stroke, rimScale, ink);
            var output = new Texture2D(width / 2, height / 2, TextureFormat.RGBA32, false) { name = "Sinmai-Alpha level " + content, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            output.SetPixels32(styled); output.Apply(false, true); return output;
        }
        finally
        {
            go.SetActive(false); Object.Destroy(go);
        }
    }

    private sealed class Atlas
    {
        public int Width, Height; public byte[] Alpha;
        public float Sample(float u, float v)
        {
            var x = Mathf.Clamp(u * Width - .5f, 0, Width - 1); var y = Mathf.Clamp(v * Height - .5f, 0, Height - 1);
            var x0 = (int)x; var y0 = (int)y; var x1 = Mathf.Min(x0 + 1, Width - 1); var y1 = Mathf.Min(y0 + 1, Height - 1);
            return Mathf.Lerp(Mathf.Lerp(Alpha[y0 * Width + x0], Alpha[y0 * Width + x1], x - x0),
                Mathf.Lerp(Alpha[y1 * Width + x0], Alpha[y1 * Width + x1], x - x0), y - y0) / 255f;
        }
    }
    private static readonly Dictionary<Texture, Atlas> Atlases = new();
    private static Atlas ReadAtlas(Texture source)
    {
        if (Atlases.TryGetValue(source, out var atlas)) return atlas;
        var rt = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var previous = RenderTexture.active; Texture2D copy = null;
        try
        {
            Graphics.Blit(source, rt); RenderTexture.active = rt;
            copy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true);
            copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0); copy.Apply();
            var colors = copy.GetPixels32(); var alpha = new byte[colors.Length];
            for (var i = 0; i < colors.Length; i++) alpha[i] = colors[i].a;
            atlas = new Atlas { Width = source.width, Height = source.height, Alpha = alpha }; Atlases[source] = atlas; return atlas;
        }
        finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(rt); if (copy != null) Object.Destroy(copy); }
    }

    // Extend the measured contour through the atlas padding and holes, in supersample pixels.
    private static void ExtendDistances(float[] field, int width, int height)
    {
        for (int step = 1; step >= -1; step -= 2)
        {
            int xStart = step == 1 ? 1 : width - 2, yStart = step == 1 ? 1 : height - 2;
            for (int y = yStart; y > 0 && y < height - 1; y += step)
            for (int x = xStart; x > 0 && x < width - 1; x += step)
            {
                int i = y * width + x;
                if (field[i] <= 1.5f) continue;
                int row = i - step * width;
                float axial = 1 + Mathf.Min(field[i - step], field[row]);
                float diagonal = 1.414214f + Mathf.Min(field[row - 1], field[row + 1]);
                field[i] = Mathf.Min(field[i], Mathf.Min(axial, diagonal));
            }
        }
    }

    private static Color32[] Style(float[] field, int width, int height, int margin, float stroke, float rimScale, Ink ink)
    {
        int w = width / 2, h = height / 2;
        var result = new Color32[w * h];
        var gx = Mathf.Cos(Settings.gradientAngle * Mathf.Deg2Rad); var gy = Mathf.Sin(Settings.gradientAngle * Mathf.Deg2Rad);
        float spanX = gx * (w - 2 * margin - 1), spanY = gy * (h - 2 * margin - 1);
        float split = Mathf.Min(0, spanX) + Mathf.Min(0, spanY) + Settings.gradientSplit * (Mathf.Abs(spanX) + Mathf.Abs(spanY));
        var clear = ink.Rim; clear.a = 0;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            // Sample distance at the final texel centre. The number sprite already includes antialiasing.
            int i = 2 * (y * width + x);
            float d = (field[i] + field[i + 1] + field[i + width] + field[i + width + 1]) / 8;
            Color face = (x - margin) * gx + (y - margin) * gy < split ? ink.Top : ink.Bottom;
            Color pixel = face;
            if (d > -.5f)
            {
                Color border;
                if (rimScale <= 0)
                    border = ink.Border(0) * Mathf.Clamp01(stroke + .5f - Mathf.Max(.5f, d));
                else
                {
                    float reference = d < stroke && stroke > 0 ? 2 * d / stroke : 2 + (d - stroke) / rimScale;
                    border = ink.Border(reference);
                }
                pixel = Color.Lerp(border, Ink.Premultiply(face), Mathf.Clamp01(.5f - d));
                float alpha = pixel.a;
                pixel = alpha > 0 ? pixel / alpha : clear;
                pixel.a = alpha;
            }
            result[y * w + x] = pixel;
        }
        return result;
    }
}
