using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using MuConvert.mai;

namespace SinmaiAlpha.Notes;

internal static class DirectSimaiSource
{
    internal static bool IsSlot(string path) => path != null && path.EndsWith(".simai", StringComparison.OrdinalIgnoreCase);

    // Both sides and successive difficulties inspect the same song during catalogue creation.
    // Retain one song so the catalogue does not hold every chart in memory.
    private static readonly object Sync = new();
    private static (string Path, long Size, DateTime Time, XmlDocument Xml) metadataCache;
    private static (string Path, long Size, DateTime Time, Maidata File, IReadOnlyDictionary<int, MaidataLevel> Levels) sourceCache;
    private static (Maidata File, int Level, double? Offset, bool BigTouch, DirectChart Chart) last;

    private static (string Path, int Level, double? Offset, bool BigTouch, bool Party) Resolve(string slot)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(slot));
        var xmlFile = new FileInfo(Path.Combine(directory, "Music.xml"));
        if (metadataCache.Path != xmlFile.FullName || metadataCache.Size != xmlFile.Length || metadataCache.Time != xmlFile.LastWriteTimeUtc)
        {
            var document = new XmlDocument { XmlResolver = null };
            using var reader = XmlReader.Create(xmlFile.FullName, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document.Load(reader);
            metadataCache = (xmlFile.FullName, xmlFile.Length, xmlFile.LastWriteTimeUtc, document);
        }
        var metadata = metadataCache.Xml;
        bool party = metadata.SelectSingleNode("/MusicData/genreName/id")?.InnerText == "107" ||
            (int.TryParse(metadata.SelectSingleNode("/MusicData/name/id")?.InnerText, out var musicId) && musicId >= 100000);
        var fileName = Path.GetFileName(slot);
        XmlElement marker = null;
        int difficulty = -1;
        var entries = metadata.SelectNodes("/MusicData/notesData/Notes");
        for (int i = 0; i < entries.Count; i++)
        {
            if (!string.Equals(entries[i].SelectSingleNode("file/path")?.InnerText.Trim(), fileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (difficulty >= 0) throw new InvalidDataException("Each difficulty needs a unique .simai path.");
            difficulty = i;
            marker = entries[i].SelectSingleNode("X-SinmaiAlpha/Simai") as XmlElement;
        }
        if (marker == null || !int.TryParse(marker.GetAttribute("inote"), out int level) || level < 0)
            throw new InvalidDataException("Missing X-SinmaiAlpha/Simai inote for " + fileName);
        string source = marker.GetAttribute("file");
        if (source.Length == 0) source = "maidata.txt";
        if (source != Path.GetFileName(source) || source.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !source.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Invalid Simai filename.");
        var path = Path.Combine(directory, source);
        double? offset = null;
        if (marker.HasAttribute("offsetSeconds"))
        {
            if (!double.TryParse(marker.GetAttribute("offsetSeconds"), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
                double.IsInfinity(seconds) || double.IsNaN(seconds)) throw new InvalidDataException("Invalid offsetSeconds.");
            offset = seconds;
        }
        return (path, level, offset, difficulty <= 1, party);
    }

    private static Maidata Open(string path)
    {
        var info = new FileInfo(path);
        if (sourceCache.Path != path || sourceCache.Size != info.Length || sourceCache.Time != info.LastWriteTimeUtc)
        {
            var contents = new Maidata(File.ReadAllText(path));
            sourceCache = (path, info.Length, info.LastWriteTimeUtc, contents, contents.Levels);
        }
        return sourceCache.File;
    }

    internal static bool Exists(string slot)
    {
        try
        {
            lock (Sync)
            {
                var binding = Resolve(slot);
                // Check only the section header and its content. Gameplay syntax is parsed when selected.
                Open(binding.Path);
                return sourceCache.Levels.ContainsKey(binding.Level);
            }
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is XmlException ||
            error is FormatException || error is ArgumentException || error is InvalidDataException) { return false; }
    }

    internal static DirectChart Read(string slot, out bool isParty)
    {
        lock (Sync)
        {
            var binding = Resolve(slot);
            isParty = binding.Party;
            var file = Open(binding.Path);
            if (ReferenceEquals(last.File, file) && last.Level == binding.Level && last.Offset == binding.Offset && last.BigTouch == binding.BigTouch)
                return last.Chart;
            var chart = DirectSimaiChart.Read(file, binding.Level, binding.Offset, binding.BigTouch);
            last = (file, binding.Level, binding.Offset, binding.BigTouch, chart);
            return chart;
        }
    }
}
