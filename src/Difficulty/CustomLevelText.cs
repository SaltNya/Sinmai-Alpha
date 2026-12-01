using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MAI2.Util;
using Manager;
using MelonLoader;
using Monitor;
using Monitor.MusicSelect.ChainList;
using SinmaiAlpha.Assets;
using SinmaiAlpha.Hosting;
using UnityEngine;
using UnityEngine.UI;

namespace SinmaiAlpha.Difficulty;

public static partial class ExtraDifficulty
{
    private sealed class LevelLabel { public LevelGlyphs Art; public Image Question; }
    private static readonly ConditionalWeakTable<SpriteCounter, LevelLabel> LevelLabels = new();
    private static readonly Dictionary<string, ChartFlags> LevelFlags = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> LevelTextWarnings = new();

    private static ChartFlags CustomLevelFlags(MusicIdentity identity, int difficulty)
    {
        if (identity == null || identity.Utage || identity.Id <= 0 || identity.Id >= 100000 || difficulty < 0 || difficulty > 4) return null;
        var music = Singleton<DataManager>.Instance.GetMusic(identity.Id);
        if (music?.notesData == null || difficulty >= music.notesData.Count) return null;
        var path = music.notesData[difficulty]?.file?.path;
        if (string.IsNullOrEmpty(path) || SinmaiAlpha.Notes.ChartFeatureGate.IsA000(path)) return null;
        var chart = FileSystem.ResolvePath(path);
        return ReadLevelFlags(chart, difficulty);
    }
    private static ChartFlags ReadLevelFlags(string chart, int difficulty)
    {
        var key = chart + "|" + difficulty;
        if (LevelFlags.TryGetValue(key, out var flags)) return flags;
        try { flags = ChartMetadata.Read(chart, difficulty, message => MelonLogger.Warning("[CustomLevelText] " + message)); }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        { MelonLogger.Warning("[CustomLevelText] " + e.Message); }
        LevelFlags[key] = flags; return flags;
    }
    private static LevelGlyphs GetLevelArt(object owner, int difficulty, bool utage, DifficultyTheme theme, Sprite[] sheet)
    {
        var flags = utage ? null : CustomLevelFlags(Identity(owner as Component), difficulty);
        if (flags?.CustomLevelText != true || string.IsNullOrWhiteSpace(flags.LevelText)) return null;
        try
        {
            var color = NativeLevelColor(difficulty);
            if (theme != null) ColorUtility.TryParseHtmlString(theme.Color, out color);
            var art = LevelGlyphs.Get(flags.LevelText, color, sheet);
            if (art == null && LevelTextWarnings.Add(flags.LevelText))
                MelonLogger.Warning("[CustomLevelText] Level glyphs unavailable: " + flags.LevelText);
            return art;
        }
        catch (Exception e)
        {
            if (LevelTextWarnings.Add(flags.LevelText)) MelonLogger.Warning("[CustomLevelText] Keeping native level: " + e.Message);
            return null;
        }
    }
    private static Color NativeLevelColor(int difficulty)
    {
        var colors = new[] { "#70D43B", "#F7B708", "#FF828C", "#9F51DC", "#DFCCF1" };
        ColorUtility.TryParseHtmlString(colors[Mathf.Clamp(difficulty, 0, 4)], out var color); return color;
    }
    internal static HashSet<Texture2D> LevelTexturesInUse()
    {
        var textures = new HashSet<Texture2D>();
        foreach (var counter in Resources.FindObjectsOfTypeAll<SpriteCounter>())
            if (LevelLabels.TryGetValue(counter, out var label) && label.Art?.Texture != null) textures.Add(label.Art.Texture);
        return textures;
    }
    private static Image QuestionMarker(object owner, string counterField)
    {
        string name = owner switch {
            MusicChainCardObejct _ => "_difficultyUtageQuesionMark",
            TrackStartMonitor _ => "_utageQuestion",
            MusicInfomationController _ or SingleResultCardController _ or TotalResultPlayer _ => "_utageQuestionMark",
            _ => null
        };
        if (name == null) return null;
        var single = counterField == "_digitLevel" || counterField == "_difficultySingle" || counterField == "_singleLevel";
        return Field<GameObject>(owner, name + (single ? "SingleDigit" : "DoubleDigit"))?.GetComponentInChildren<Image>(true);
    }
    private static void SetLevelLabel(SpriteCounter counter, LevelGlyphs art, Image question)
    {
        if (art == null)
        {
            if (LevelLabels.Remove(counter)) counter.SetAllDirty();
            return;
        }
        var label = LevelLabels.GetValue(counter, _ => new LevelLabel());
        if (label.Art == art && label.Question == question) return;
        label.Art = art; label.Question = question; counter.SetAllDirty();
    }

    [HarmonyPatch(typeof(SpriteCounter), "mainTexture", MethodType.Getter)]
    public static class CustomLevelTexturePatch
    {
        public static void Postfix(SpriteCounter __instance, ref Texture __result)
        { if (LevelLabels.TryGetValue(__instance, out var label) && label.Art?.Texture != null) __result = label.Art.Texture; }
    }
    [HarmonyPatch(typeof(SpriteCounter), "OnPopulateMesh", typeof(VertexHelper))]
    public static class CustomLevelMeshPatch
    {
        public static void Postfix(SpriteCounter __instance, VertexHelper vh)
        {
            if (LevelLabels.TryGetValue(__instance, out var label)) label.Art.Draw(vh, __instance, label.Question);
        }
    }
    // Unity's legacy OS Font exposes no embedded font bytes to TextCore.
    // Redirect only our SimHei source to its installed file, keeping TMP's
    // normal atlas packing and every other font's loader unchanged.
    [HarmonyPatch]
    public static class CustomLevelHeiFontPatch
    {
        public static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var method in typeof(TMPro.TMP_FontAsset).GetMethods(System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance))
                if (method.DeclaringType == typeof(TMPro.TMP_FontAsset) && method.GetMethodBody() != null &&
                    (method.Name == "CreateFontAsset" || method.Name.StartsWith("TryAddCharacter", StringComparison.Ordinal))) yield return method;
        }
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var instruction in instructions)
            {
                if (instruction.operand is System.Reflection.MethodInfo method &&
                    method.DeclaringType == typeof(UnityEngine.TextCore.LowLevel.FontEngine) && method.Name == "LoadFontFace")
                {
                    var parameters = method.GetParameters();
                    if (parameters.Length >= 1 && parameters[0].ParameterType == typeof(Font))
                        instruction.operand = AccessTools.Method(typeof(LevelTextStyle), "LoadFontFace",
                            parameters.Length == 1 ? new[] { typeof(Font) } : new[] { typeof(Font), typeof(int) });
                }
                yield return instruction;
            }
        }
    }

}
