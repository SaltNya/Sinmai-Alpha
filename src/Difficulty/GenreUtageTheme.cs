using System.Collections.Generic;
using System.Reflection;
using DB;
using HarmonyLib;
using Manager;
using Monitor;
using Monitor.MusicSelect.ChainList;
using UnityEngine;
using Process;
using Process.SubSequence;

namespace SinmaiAlpha.Difficulty;

public static partial class ExtraDifficulty
{
    private static bool? FolderTheme(IMusicSelectProcess process, int offset)
    {
        if (!SongDifficultyFilter.HasGenreThemes || process == null || process.CategorySortSetting != SortTabID.Genre) return null;
        var list = (process as MusicSelectProcess)?.CombineMusicDataList;
        int category = process.CurrentCategorySelect;
        if (list == null || (uint)category >= (uint)list.Count || list[category] == null || list[category].Count == 0 ||
            process.GenreSelectDataList == null || process.GenreSelectDataList.Length == 0 || process.GenreSelectDataList[0]?.Count != list.Count) return null;
        var genre = process.GetGenreSelectDataForMusicIndex(0, offset);
        return genre == null || genre.isExtra ? null : SongDifficultyFilter.GenreTheme(genre.categoryID);
    }

    private static int BanquetSlot(IMusicSelectProcess process, int offset, MusicSelectProcess.MusicSelectData row)
    {
        int slot = SongDifficultyFilter.UtageSlot(row?.MusicData);
        return slot >= 0 && FolderTheme(process, offset) == true ? slot : -1;
    }

    private static int SelectionMask(object process, int offset, MusicSelectProcess.MusicSelectData row)
    {
        int slot = BanquetSlot(process as IMusicSelectProcess, offset, row);
        return slot >= 0 ? 1 << slot : SongMask(row);
    }

    [HarmonyPatch(typeof(MusicSelectChainList), "SetChainData")]
    public static class ThemedSongCardPatch
    {
        public static void Postfix(MusicSelectChainList __instance, MusicChainCardObejct __0, int __1, int __3)
        {
            if (!SongDifficultyFilter.HasGenreThemes) return;
            var process = Field<IMusicSelectProcess>(__instance, "SelectProcess");
            var row = process.GetMusic(__1);
            int slot = BanquetSlot(process, __1, row);
            if (slot < 0 || slot != __3) return;
            var chart = row.ScoreData[slot];
            // The native Utage card uses sprite index 10 (Basic + 10), including for its mini card.
            __0.SetLevel(chart.level, (MusicLevelID)chart.musicLevelID, 0, true);
            __0.SetDifficulty(Field<Sprite>(__instance, "_utageBackSprite"), Field<Sprite>(__instance, "_utageTagSprite"),
                Field<Sprite[]>(__instance, "_difficultyTagStandardSprite")[slot], Field<Sprite>(__instance, "_utageMiniBackSprite"));
            __0.SetTagAddRank(null, null, true);
            __0.SetScoreKind(true, true, false, false);
            __0.SetScoreKindUtage(true, false, string.IsNullOrWhiteSpace(row.MusicData.utageKanjiName) ? "宴" : row.MusicData.utageKanjiName);
        }
    }

    // Native IsUtageMusicFolder also selects party scoring and the dedicated Basic-only sequence.
    // Marked custom categories use normal gameplay. Only the visual callers below consult the theme.
    [HarmonyPatch(typeof(MusicSelectProcess), nameof(MusicSelectProcess.IsUtageMusicFolder))]
    public static class ThemedFolderPlayPatch
    {
        public static void Postfix(MusicSelectProcess __instance, int __0, ref bool __result)
        {
            if (!FolderTheme(__instance, __0).HasValue) return;
            var song = __instance.GetMusic(__0)?.MusicData;
            if (song != null) __result = song.GetID() >= 100000;
        }
    }

    private static bool ShowUtageBackground(IMusicSelectProcess process, int offset) =>
        FolderTheme(process, offset) ?? process.IsUtageMusicFolder(offset);

    [HarmonyPatch]
    public static class ThemedFolderBackgroundPatch
    {
        public static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var name in new[] { "SetUtageBG", "SetUtageSelecterBGIn", "SetUtageSelecterBGLoop", "SetUtageSelecterBGInSelect",
                "SetUtageSelecterBGDiffSeq", "SetUtageSelecterBGGameStart", "SetUtageEqualizer", "SetUtageTab", "ScrollMusicRight", "ScrollMusicLeft",
                "SetDeployList", "ScrollGenreCategoryRight", "ScrollGenreCategoryLeft", "ScrollCategoryRight", "ScrollCategoryLeft",
                "OnStartMusicSelect", "OnStartGenreSelect", "CheckDifficultyBaseView" })
                yield return AccessTools.Method(typeof(MusicSelectMonitor), name);
            foreach (var name in new[] { "PlayCoroutine", "OnStartMenuSelectCoroutine" })
                yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(MusicSelectMonitor), name));
        }
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod) => instructions.MethodReplacer(
            AccessTools.Method(typeof(IMusicSelectProcess), nameof(IMusicSelectProcess.IsUtageMusicFolder)),
            AccessTools.Method(typeof(ExtraDifficulty), nameof(ShowUtageBackground)));
    }

    // These two genre-sequence calls decide only background transitions. Keep the native
    // CanUnlockUtage check in IsNextEnable independent of a category's appearance.
    [HarmonyPatch]
    public static class ThemedGenreTransitionPatch
    {
        public static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GenreSelectSequence), "Update");
            yield return AccessTools.Method(typeof(GenreSelectSequence), "ScrollUpdate");
        }

        private static bool Background(IMusicSelectProcessProcessing process, int offset) =>
            FolderTheme(process as IMusicSelectProcess, offset) ?? process.IsUtageMusicFolder(offset);

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod) => instructions.MethodReplacer(
            AccessTools.Method(typeof(IMusicSelectProcessProcessing), nameof(IMusicSelectProcessProcessing.IsUtageMusicFolder)),
            AccessTools.Method(typeof(ThemedGenreTransitionPatch), nameof(Background)));
    }

    [HarmonyPatch(typeof(MusicSelectMonitor), nameof(MusicSelectMonitor.OnStartDifficultySelect))]
    public static class ThemedDifficultyEntryPatch
    {
        public static bool Prefix(MusicSelectMonitor __instance, IMusicSelectProcess ____musicSelect, MusicDifficultyID __0, System.Action<MusicSelectMonitor> __1)
        {
            if (FolderTheme(____musicSelect, 0) != true) return true;
            int slot = SongDifficultyFilter.UtageSlot(____musicSelect.GetMusic(0)?.MusicData);
            if (slot < 0) { __instance.SetUtageSelecterBGDiffSeq(); return true; }
            // Use the stock single-card view with the real slot and the ordinary sequence's confirm callback.
            __instance.OnStartUtageDifficultySelect((MusicDifficultyID)slot, __1);
            __instance.SetUtageSelecterBGDiffSeq();
            return false;
        }
    }

    [HarmonyPatch(typeof(MusicSelectMonitor), nameof(MusicSelectMonitor.OnBackDifficultySelect))]
    public static class ThemedDifficultyExitPatch
    {
        public static bool Prefix(MusicSelectMonitor __instance, IMusicSelectProcess ____musicSelect)
        {
            if (FolderTheme(____musicSelect, 0) != true) return true;
            __instance.OnBackUtageDifficultySelect();
            return false;
        }
    }
}
