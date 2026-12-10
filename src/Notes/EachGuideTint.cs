using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    private static readonly Dictionary<(Sprite, float), Sprite> GuideSectors = new();
    private static readonly int GuideAmount = Shader.PropertyToID("_Amount");
    private static Shader aroundFillShader;

    private static bool IsAroundFill(Material material)
    {
        if (material == null) return false;
        if (aroundFillShader == null) aroundFillShader = Shader.Find("Custom/AroundFillShade");
        return material.shader == aroundFillShader && aroundFillShader != null;
    }

    // AroundFillShade reveals a clockwise sector from twelve o'clock. Clip
    // the shared sprite to that sector so the regular note shader can tint it.
    // FlipX is still applied by the renderer, exactly as on the native guide.
    private static bool TryTintEachGuide(SpriteRenderer render, Sprite source, SpriteRenderer native, int rgb, float? alpha)
    {
        var material = native.sharedMaterial;
        if (!IsAroundFill(material) || GetNoteTintMaterial() == null ||
            source.packed || source.rect.width != source.texture.width || source.rect.height != source.texture.height) return false;
        var amount = material.GetFloat(GuideAmount);
        // The native 45/90/135/180-degree guides only have four fill states.
        // A foreign material animating _Amount must not create a mesh per frame.
        if (amount != .125f && amount != .25f && amount != .375f && amount != 1f) return false;
        if (amount < 1)
        {
            var key = (source, amount);
            if (!GuideSectors.TryGetValue(key, out var sector))
                GuideSectors[key] = sector = CreateGuideSector(source, amount);
            source = sector;
        }
        return ApplyNoteTintMaterial(render, source, native.color, rgb, alpha);
    }

    private static Sprite CreateGuideSector(Sprite source, float amount)
    {
        var rect = source.rect;
        var half = rect.size * .5f;
        var end = 360f * amount;
        var vertices = new List<Vector2>(7) { half, new Vector2(half.x, rect.height) };
        for (var corner = 45; corner < end; corner += 90)
            vertices.Add(new Vector2(corner < 180 ? rect.width : 0, corner == 45 || corner == 315 ? rect.height : 0));
        var direction = new Vector2(Mathf.Sin(end * Mathf.Deg2Rad), Mathf.Cos(end * Mathf.Deg2Rad));
        direction /= Mathf.Max(Mathf.Abs(direction.x), Mathf.Abs(direction.y));
        vertices.Add(half + Vector2.Scale(half, direction));
        var triangles = new ushort[(vertices.Count - 2) * 3];
        for (var i = 0; i < vertices.Count - 2; i++)
        { triangles[i * 3 + 1] = (ushort)(i + 1); triangles[i * 3 + 2] = (ushort)(i + 2); }
        var pivot = new Vector2(source.pivot.x / rect.width, source.pivot.y / rect.height);
        var sprite = Sprite.Create(source.texture, rect, pivot, source.pixelsPerUnit, 0, SpriteMeshType.Tight);
        sprite.OverrideGeometry(vertices.ToArray(), triangles);
        return sprite;
    }

    private static void ClearGuideSectors()
    {
        foreach (var sprite in GuideSectors.Values) Object.Destroy(sprite);
        GuideSectors.Clear();
    }
}
