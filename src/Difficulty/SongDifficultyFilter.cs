using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Xml;
using HarmonyLib;
using Music = Manager.MaiStudio.MusicData;
using SerializedMusic = Manager.MaiStudio.Serialize.MusicData;

namespace SinmaiAlpha.Difficulty;

// The game's XML serializer discards extension nodes. Carry the song's setting across
// the native Load -> AddPath -> Init sequence, including when option folders override the same ID.
internal static class SongDifficultyFilter
{
    private sealed class SongOptions
    {
        internal bool Filter;
        internal int UtageSlot = -1;
    }

    private static readonly ConcurrentDictionary<string, SongOptions> Folders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConditionalWeakTable<object, SongOptions> Songs = new();
    private static readonly ConcurrentDictionary<string, bool> GenreFolders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<int, bool> GenreThemes = new();

    internal static void Read(XmlDocument document, string filename)
    {
        var root = document.DocumentElement;
        var folder = Path.GetDirectoryName(Path.GetFullPath(filename));
        var options = root?.SelectSingleNode("X-SinmaiAlpha");
        if (root?.LocalName == "MusicGenreData")
        {
            if (bool.TryParse(options?.SelectSingleNode("UtageTheme")?.InnerText.Trim(), out var theme)) GenreFolders[folder] = theme;
            else GenreFolders.TryRemove(folder, out _);
        }
        else if (root?.LocalName == "MusicData")
        {
            bool filter = bool.TryParse(options?.SelectSingleNode("OnlyEnabledDifficulties")?.InnerText.Trim(), out var enabled) && enabled;
            int slot = int.TryParse(options?.SelectSingleNode("UtageDifficulty")?.InnerText, out var n) && (uint)n < 5 ? n : -1;
            if (filter || slot >= 0) Folders[folder] = new SongOptions { Filter = filter, UtageSlot = slot };
            else Folders.TryRemove(folder, out _);
        }
    }

    private static string DirectoryKey(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    internal static void Bind(SerializedMusic music, string folder)
    {
        Songs.Remove(music);
        if (!Folders.IsEmpty && Folders.TryGetValue(DirectoryKey(folder), out var value)) Songs.Add(music, value);
    }

    internal static void BindGenre(int id, string folder)
    {
        if (id != 107 && GenreFolders.TryGetValue(DirectoryKey(folder), out var enabled)) GenreThemes[id] = enabled;
        else GenreThemes.TryRemove(id, out _);
    }

    internal static bool HasGenreThemes => !GenreThemes.IsEmpty;
    internal static bool? GenreTheme(int id) => GenreThemes.TryGetValue(id, out var value) ? value : (bool?)null;

    internal static bool IsEnabled(Music music) => Songs.TryGetValue(music, out var value) && value.Filter;
    internal static int UtageSlot(Music music)
    {
        if (music == null || !Songs.TryGetValue(music, out var value) || music.GetID() <= 0 || music.GetID() >= 100000 || music.GetID() / 10000 == 2) return -1;
        int slot = value.UtageSlot;
        return slot >= 0 && music.notesData != null && slot < music.notesData.Count && music.notesData[slot]?.isEnable == true ? slot : -1;
    }
    internal static void CopyTo(Music music, SerializedMusic source)
    {
        Songs.Remove(music);
        if (Songs.TryGetValue(source, out var value)) Songs.Add(music, value);
    }
}

public static partial class ExtraDifficulty
{
    [HarmonyPatch(typeof(Manager.MaiStudio.Serialize.MusicGenreData), "AddPath")]
    public static class GenreThemePathPatch
    {
        public static void Postfix(Manager.MaiStudio.Serialize.MusicGenreData __instance, string __0) =>
            SongDifficultyFilter.BindGenre(__instance.GetID(), __0);
    }

    [HarmonyPatch(typeof(SerializedMusic), nameof(SerializedMusic.AddPath))]
    public static class SongFilterPathPatch
    {
        public static void Postfix(SerializedMusic __instance, string __0) => SongDifficultyFilter.Bind(__instance, __0);
    }
}
