using System.Collections.Generic;
using HarmonyLib;
using MAI2.Util;
using Manager;
using Monitor;
using UnityEngine;

namespace SinmaiAlpha.Artwork;

[HarmonyPatch(typeof(MusicSelectMonitor), nameof(MusicSelectMonitor.Initialize))]
internal static class OptionTabTitles
{
    [HarmonyPostfix, HarmonyPriority(Priority.Last)]
    private static void Postfix(AssetManager ____assetManager, Dictionary<int, Sprite> ____genreSprite,
        Dictionary<int, Sprite> ____versionSprite)
    {
        // Initialize fills these tables from the game's built-in genre and version IDs.
        var data = Singleton<DataManager>.Instance;
        foreach (var genre in data.GetMusicGenres())
            AddTitle(____assetManager, ____genreSprite, genre.Key, genre.Value.FileName);
        foreach (var version in data.GetMusicVersions())
            AddTitle(____assetManager, ____versionSprite, version.Key, version.Value.FileName);
    }

    private static void AddTitle(AssetManager assets, Dictionary<int, Sprite> titles, int id, string fileName)
    {
        if (titles.TryGetValue(id, out var existing) && existing != null || string.IsNullOrEmpty(fileName)) return;
        var sprite = assets.GetTabTitleSprite(fileName);
        if (sprite != null) titles[id] = sprite;
    }
}
