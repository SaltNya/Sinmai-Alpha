using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Sprites;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SinmaiAlpha.Difficulty;

internal sealed class LevelGlyphs
{
    internal Texture2D Texture { get; private set; }
    internal bool HasCornerQuestion { get; private set; }
    private bool ownsTexture;
    private int nativeDigits;
    private Glyph[] glyphs;
    private float[] advances;
    private static Sprite question;
    private static readonly Dictionary<(string, int, Color32), LevelGlyphs> Cache = new();
    private static readonly Dictionary<Sprite, LevelTextStyle.Ink> Palettes = new();

    private sealed class Glyph
    {
        internal Texture2D Source;
        internal Rect UV;
        internal float Width;
        internal int Slot, Padding, ShiftY;
        internal bool Question => Slot == 15;
        internal bool Corner;
        internal Rect Ink;
        internal Vector2[] Rows;

        internal void Measure(Color32[] pixels, int stride, RectInt box)
        {
            Rows = new Vector2[box.height];
            int left = box.width, right = 0, bottom = box.height, top = 0;
            float unit = (Width + 2 * Padding) / box.width;
            for (int y = 0; y < box.height; y++)
            {
                int start = (box.y + y) * stride + box.x, l = box.width, r = 0;
                for (int x = 0; x < box.width; x++)
                    if (pixels[start + x].a >= 128) { l = Mathf.Min(l, x); r = x + 1; }
                if (r <= l) continue;
                Rows[y] = new Vector2(l * unit - Padding, r * unit - Padding);
                left = Mathf.Min(left, l); right = Mathf.Max(right, r);
                bottom = Mathf.Min(bottom, y); top = y + 1;
            }
            Ink = right > left ? Rect.MinMaxRect(left * unit - Padding, bottom - Padding, right * unit - Padding, top - Padding)
                               : new Rect(0, 0, Width, 60); // An explicit space keeps its advance.
        }
    }

    private static int Slot(char c)
    {
        if (c >= '０' && c <= '９') return c - '０';
        if (c >= '0' && c <= '9') return c - '0';
        return c switch {
            '+' or '＋' => 10, '-' or '－' or '−' => 11, ',' or '，' => 12,
            '.' or '．' => 13, '?' or '？' => 15, _ => -1
        };
    }

    private static Sprite Symbol(Sprite[] sheet, int slot)
    {
        if (slot < 0) return null;
        if (sheet != null && slot < sheet.Length && sheet[slot] != null) return sheet[slot];
        if (slot != 15) return null;
        if (question == null) question = Resources.Load<Sprite>("Common/Sprites/Number/UI_NUM_MLevel_10_Question");
        return question;
    }

    private static Rect UV(Sprite sprite)
    {
        var u = DataUtility.GetOuterUV(sprite);
        return Rect.MinMaxRect(u.x, u.y, u.z, u.w);
    }

    internal static LevelGlyphs Get(string text, Color color, Sprite[] sheet)
    {
        if (text.Length > 512) throw new ArgumentException("LevelText is longer than 512 characters");
        var first = sheet?.Length > 0 ? sheet[0] : null;
        var key = (text, first == null ? 0 : first.GetInstanceID(), (Color32)color);
        if (Cache.TryGetValue(key, out var saved) && saved.Texture != null) return saved;
        if (Cache.Count >= 128)
        {
            var used = ExtraDifficulty.LevelTexturesInUse();
            foreach (var entry in Cache.Where(p => !p.Value.ownsTexture || !used.Contains(p.Value.Texture)).ToArray())
            {
                Cache.Remove(entry.Key);
                if (entry.Value.ownsTexture) Object.Destroy(entry.Value.Texture);
            }
        }
        var label = new LevelGlyphs();
        if (!label.Build(text, color, sheet, first)) return null;
        Cache[key] = label;
        return label;
    }

    private bool Build(string text, Color color, Sprite[] sheet, Sprite first)
    {
        var unique = new Dictionary<string, Glyph>();
        var run = new List<Glyph>();
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var token = elements.GetTextElement();
            if (!unique.TryGetValue(token, out var g))
            {
                g = new Glyph { Slot = token.Length == 1 ? Slot(token[0]) : -1 };
                var sprite = Symbol(sheet, g.Slot);
                if (sprite != null)
                {
                    g.Source = sprite.texture;
                    g.UV = UV(sprite);
                    g.Width = 60 * sprite.rect.width / sprite.rect.height;
                    g.Corner = token == "?";
                    HasCornerQuestion |= g.Corner;
                }
                else
                {
                    g.Slot = -1;
                    if (string.IsNullOrWhiteSpace(token)) g.Width = 24;
                    else
                    {
                        var letter = LevelTextStyle.Get(token, Palette(first, color), out g.Width);
                        if (letter == null) return false;
                        g.Source = letter;
                        g.UV = new Rect(0, 0, 1, 1);
                        g.Padding = (letter.height - 60) / 2;
                    }
                }
                unique.Add(token, g);
            }
            run.Add(g);
        }
        glyphs = run.ToArray();
        if (glyphs.Length == 0) return false;
        var last = glyphs[glyphs.Length - 1];
        nativeDigits = glyphs.TakeWhile(g => g.Slot is >= 0 and <= 9).Count();
        int suffixLength = last.Slot == 10 || last.Question ? 1 : 0;
        if (nativeDigits > 2 || glyphs.Length != nativeDigits + suffixLength)
            nativeDigits = 0;
        bool proportional = nativeDigits == 0 || (last.Question && !last.Corner);
        bool sharedSheet = first != null && unique.Values.All(g => g.Source == first.texture && !g.Question);
        if (sharedSheet && !proportional)
            Texture = first.texture;
        else Pack(unique.Values, first, color, sharedSheet, proportional);
        return true;
    }

    private static void ReadInto(Texture2D target, RectInt box, Texture2D source, Rect uv)
    {
        var rt = RenderTexture.GetTemporary(box.width, box.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var previous = RenderTexture.active;
        try
        {
            if (source == null) { RenderTexture.active = rt; GL.Clear(false, true, Color.clear); }
            else Graphics.Blit(source, rt, uv.size, uv.min);
            RenderTexture.active = rt;
            target.ReadPixels(new Rect(0, 0, box.width, box.height), box.x, box.y, false);
        }
        finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(rt); }
    }

    private static LevelTextStyle.Ink Palette(Sprite zero, Color theme)
    {
        if (zero == null)
        {
            var outline = Color.Lerp(Color.black, theme, .65f);
            var rim = new Color(.85f, .85f, .85f, .42f);
            var shoulder = Color.Lerp(rim, outline, .25f); shoulder.a = .53f;
            var tail = outline; tail.a = .06f;
            return new LevelTextStyle.Ink(Color.white, Color.Lerp(Color.white, theme, .2f), outline, shoulder, rim, tail);
        }
        if (Palettes.TryGetValue(zero, out var ink)) return ink;
        var sample = new Texture2D(48, 60, TextureFormat.RGBA32, false);
        try
        {
            ReadInto(sample, new RectInt(0, 0, 48, 60), zero.texture, UV(zero));
            // Across the zero's straight left edge, columns 6 and 5 are solid outline.
            // Columns 4, 3 and 2 contain the shoulder, translucent light rim and fading tail.
            ink = new LevelTextStyle.Ink(sample.GetPixel(12, 37), sample.GetPixel(12, 14),
                sample.GetPixel(5, 29), sample.GetPixel(4, 29), sample.GetPixel(3, 30), sample.GetPixel(2, 29));
            return Palettes[zero] = ink;
        }
        finally { Object.Destroy(sample); }
    }

    private static Color MapQuestion(Color pixel, LevelTextStyle.Ink ink)
    {
        // The stock Utage sprite uses these three printed colors, including antialiased blends.
        Color pink = new Color32(220, 13, 188, 255), pale = new Color32(255, 233, 249, 255);
        float Edge(Color face) => Mathf.Clamp01((face.g - pixel.g) / (face.g - pink.g));
        float top = Edge(Color.white), bottom = Edge(pale);
        float topError = Mathf.Abs(Color.Lerp(Color.white, pink, top).b - pixel.b);
        float bottomError = Mathf.Abs(Color.Lerp(pale, pink, bottom).b - pixel.b);
        var mapped = topError < bottomError ? Color.Lerp(ink.Top, ink.Outline, top) : Color.Lerp(ink.Bottom, ink.Outline, bottom);
        if (pixel.a < .6f) mapped = Color.Lerp(ink.Rim, mapped, pixel.a / .6f);
        mapped.a = pixel.a;
        return mapped;
    }

    private void Pack(ICollection<Glyph> unique, Sprite first, Color color, bool sharedSheet, bool proportional)
    {
        // Store each distinct glyph once. Wrap the atlas into rows without shrinking long labels.
        int limit = Mathf.Min(2048, SystemInfo.maxTextureSize), x = 0, y = 0, width = 0, rowHeight = 0;
        var boxes = new List<(Glyph glyph, RectInt rect)>();
        foreach (var g in unique)
        {
            int w = Mathf.Max(1, Mathf.RoundToInt(g.Width)) + 2 * g.Padding;
            int h = 60 + 2 * g.Padding;
            if (x > 0 && x + w > limit) { x = 0; y += rowHeight; rowHeight = 0; }
            boxes.Add((g, new RectInt(x, y, w, h)));
            x += w;
            width = Mathf.Max(width, x);
            rowHeight = Mathf.Max(rowHeight, h);
        }
        int height = y + rowHeight;
        var tex = new Texture2D(width, height, TextureFormat.RGBA32, false) {
            name = "Sinmai-Alpha level glyphs", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
        };
        try
        {
            // In a mixed row the space above a 60 px stock cell is still sampled by bilinear filtering.
            tex.SetPixels32(new Color32[width * height]);
            foreach (var (g, box) in boxes)
            {
                ReadInto(tex, box, g.Source, g.UV);
                if (g.Question && g.Source == question?.texture)
                {
                    var ink = Palette(first, color);
                    var pixels = tex.GetPixels(box.x, box.y, box.width, box.height);
                    for (int i = 0; i < pixels.Length; i++) pixels[i] = MapQuestion(pixels[i], ink);
                    tex.SetPixels(box.x, box.y, box.width, box.height, pixels);
                }
                if (!sharedSheet)
                    g.UV = new Rect((float)box.x / width, (float)box.y / height, (float)box.width / width, (float)box.height / height);
                g.Source = null;
            }
            if (proportional)
            {
                var pixels = tex.GetPixels32();
                foreach (var (g, box) in boxes) g.Measure(pixels, width, box);
                SetSpacing(unique);
            }
            if (sharedSheet) { Texture = first.texture; Object.Destroy(tex); return; }
            tex.Apply(false, true);
            Texture = tex;
            ownsTexture = true;
        }
        catch { Object.Destroy(tex); throw; }
    }

    private const float LetterGap = 3; // in 60 px number-sheet units, between the solid edges

    private void SetSpacing(ICollection<Glyph> unique)
    {
        var digit = glyphs.FirstOrDefault(g => g.Slot is >= 0 and <= 9);
        float middle = digit?.Ink.center.y ?? 29, baseline = digit?.Ink.yMin ?? 5;
        foreach (var g in unique)
        {
            if (g.Slot == 11) g.ShiftY = Mathf.RoundToInt(middle - g.Ink.center.y);
            if (g.Slot == 13) g.ShiftY = Mathf.RoundToInt(baseline - g.Ink.yMin);
            if (g.Slot == 12) g.ShiftY = Mathf.RoundToInt(baseline + 12 - g.Ink.yMax);
        }
        advances = new float[glyphs.Length];
        for (int i = 1; i < glyphs.Length; i++)
        {
            var a = glyphs[i - 1]; var b = glyphs[i];
            float bounds = a.Ink.xMax - b.Ink.xMin;
            float atRow = float.NegativeInfinity;
            int dy = a.ShiftY - a.Padding - b.ShiftY + b.Padding;
            for (int y = Mathf.Max(0, -dy); y < Mathf.Min(a.Rows.Length, b.Rows.Length - dy); y++)
            {
                var ar = a.Rows[y]; var br = b.Rows[y + dy];
                if (ar.y > ar.x && br.y > br.x) atRow = Mathf.Max(atRow, ar.y - br.x);
            }
            // The head of the native 1 overhangs its stem by 10 px. A decimal fits beneath it.
            float tuck = Mathf.Min(10, Mathf.Min(a.Ink.width, b.Ink.width));
            advances[i - 1] = LetterGap + (float.IsNegativeInfinity(atRow) ? bounds : Mathf.Max(bounds - tuck, atRow));
        }
        foreach (var g in unique) g.Rows = null;
    }

    // Use the same trimmed Image rectangle as Unity uses to draw the original Utage marker.
    private static readonly Func<Image, bool, Vector4> ImageDimensions =
        (Func<Image, bool, Vector4>)AccessTools.DeclaredMethod(typeof(Image), "GetDrawingDimensions", new[] { typeof(bool) })
            .CreateDelegate(typeof(Func<Image, bool, Vector4>));

    private static Rect CornerPlacement(SpriteCounter counter, Image marker, Rect reference)
    {
        if (marker != null && marker.overrideSprite != null)
        {
            var r = ImageDimensions(marker, marker.preserveAspect);
            var t = counter.rectTransform;
            var a = t.InverseTransformPoint(marker.rectTransform.TransformPoint(new Vector2(r.x, r.y)));
            var b = t.InverseTransformPoint(marker.rectTransform.TransformPoint(new Vector2(r.z, r.w)));
            if (b.x > a.x && b.y > a.y)
                return new Rect((a.x-reference.xMax)/reference.width, (a.y-reference.yMin)/reference.height,
                    (b.x-a.x)/reference.width, (b.y-a.y)/reference.height);
        }
        // Screens without an Utage marker use the measured two-digit music selection card.
        return new Rect(-.19025f, .02216f, .68488f, .62975f);
    }

    private static Rect Cell(VertexHelper mesh, int i)
    {
        var v = new UIVertex();
        mesh.PopulateUIVertex(ref v, i * 4);
        var a = v.position;
        mesh.PopulateUIVertex(ref v, i * 4 + 2);
        return Rect.MinMaxRect(a.x, a.y, v.position.x, v.position.y);
    }

    internal void Draw(VertexHelper mesh, SpriteCounter counter, Image marker)
    {
        int cells = mesh.currentVertCount / 4;
        if (cells == 0) return;
        var first = Cell(mesh, 0);
        if (first.height <= 0 || first.width <= 0) return;
        int lastDigit = Mathf.Max(0, cells - 2);
        var reference = Cell(mesh, lastDigit);
        var corner = HasCornerQuestion ? CornerPlacement(counter, marker, reference) : default;
        float digitAdvance = cells >= 3 ? Cell(mesh, 1).xMin - first.xMin : first.width * .62f;
        if (digitAdvance <= 0) digitAdvance = first.width;
        var vertex = new UIVertex();
        mesh.PopulateUIVertex(ref vertex, 0);
        var tint = vertex.color;
        var previous = first;
        float unit = first.height / 60f;
        // Match the visible left edge of a native zero, including for a narrow leading minus.
        float x = first.xMin + (nativeDigits == 0 && !glyphs[0].Corner ? (4 - glyphs[0].Ink.xMin) * unit : 0);
        for (int i = 0; i < glyphs.Length; i++)
        {
            var g = glyphs[i];
            var box = new Rect(x, first.y + g.ShiftY * unit, g.Width * unit, first.height);
            if (g.Corner)
            {
                box = new Rect(i == 0 ? x : previous.xMax + corner.x * previous.width, previous.yMin + corner.y * previous.height,
                    corner.width * first.width, corner.height * first.height);
            }
            else if (i < nativeDigits && i <= lastDigit)
                box = Cell(mesh, i);
            else if (nativeDigits > 0 && g.Slot == 10 && cells > 1)
            {
                // Only a native level suffix belongs in the smaller, raised plus cell.
                box = Cell(mesh, cells - 1);
                box.position += previous.position - reference.position;
            }
            // The soft edge can extend outside the cell without moving the next character or its Utage mark.
            float pad = g.Padding * first.height / 60f;
            var drawing = Rect.MinMaxRect(box.xMin - pad, box.yMin - pad, box.xMax + pad, box.yMax + pad);
            WriteQuad(mesh, i, cells, drawing, g.UV, tint);
            previous = box;
            if (i + 1 < glyphs.Length)
            {
                if (g.Corner) x = box.xMax + (LetterGap - glyphs[i + 1].Ink.xMin) * unit;
                else if (i + 1 < nativeDigits || advances == null) x = box.xMin + digitAdvance;
                else x = box.xMin + advances[i] * unit;
            }
        }
        for (int i = glyphs.Length * 4; i < cells * 4; i++)
        {
            mesh.PopulateUIVertex(ref vertex, i);
            vertex.color.a = 0;
            mesh.SetUIVertex(vertex, i);
        }
    }

    private static void WriteQuad(VertexHelper mesh, int i, int cells, Rect box, Rect uv, Color32 tint)
    {
        var v = new UIVertex();
        for (int j = 0; j < 4; j++)
        {
            int index = i * 4 + j;
            if (i < cells)
            {
                mesh.PopulateUIVertex(ref v, index);
                v.position = Corner(box, j);
                v.uv0 = Corner(uv, j);
                mesh.SetUIVertex(v, index);
            }
            else mesh.AddVert(Corner(box, j), tint, Corner(uv, j));
        }
        if (i >= cells)
        {
            int k = i * 4;
            mesh.AddTriangle(k, k + 1, k + 2);
            mesh.AddTriangle(k + 2, k + 3, k);
        }
    }

    private static Vector2 Corner(Rect r, int j) => new(j < 2 ? r.xMin : r.xMax, j == 0 || j == 3 ? r.yMin : r.yMax);
}
