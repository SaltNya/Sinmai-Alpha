using System;
using System.IO;
using System.Linq;
using DirectChart = MuConvert.mai.DirectChart;
using DB;
using HarmonyLib;
using MAI2.Util;
using Manager;
using MelonLoader;
using SinmaiAlpha.Notes.Libs;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    [HarmonyPatch(typeof(NotesReader), nameof(NotesReader.load))]
    public static class DirectSimaiReader
    {
        [HarmonyPrefix]
        public static bool Prefix(NotesReader __instance, string fileName, LoadType loadType, int ____playerID,
            ref LoadType ____loadType, ref bool __result)
        {
            if (!DirectSimaiSource.IsSlot(fileName) || ChartFeatureGate.IsA000(fileName)) return true;
            using var memory = DirectChartLoadMemory.Begin();
            var state = RuntimeCharts.Reader(__instance, true);
            state.Enabled = state.Classified = true;
            var previous = RuntimeCharts.Enter(state);
            try
            {
                __instance.init(____playerID);
                ____loadType = loadType;
                ResetVisualCommands(__instance);
                ResetPresentationCommands(__instance);
                NoiseReaderResetPatch.Prefix(__instance);
                var chart = DirectSimaiSource.Read(fileName, out var isParty);
                var header = __instance.GetHeader();
                header._notesName = fileName;
                header._isFes = isParty;
                header._resolutionTime = 384;
                header._clickFirst = chart.ClockGrid;
                header._maxNotes = chart.MaxNotes;
                header._touchNum = chart.Notes.Count(n => n.Area != null);
                header._bpmInfo.firstBPM = header._bpmInfo.defaultBPM = chart.Bpm;
                header._bpmInfo.minBPM = chart.Tempos.Min(t => t.Bpm);
                header._bpmInfo.maxBPM = chart.Tempos.Max(t => t.Bpm);
                if (loadType != LoadType.LOAD_HEADER)
                {
                    state.DirectSlideConnections = chart.SlideConnections;
                    var mirror = Singleton<GamePlayManager>.Instance.GetGameScore(____playerID).UserOption.MirrorMode;
                    LoadObjects(__instance, chart, mirror);
                    DirectEffects.Build(__instance, chart, fileName, ____playerID);
                }
                __result = true;
            }
            catch (Exception error)
            {
                __instance.init(____playerID);
                state.Enabled = false;
                MelonLogger.Error("[Direct Simai] " + fileName + ": " + error.GetBaseException().Message);
                __result = false;
            }
            finally
            {
                state.DirectSlideConnections = null;
                RuntimeCharts.Exit(previous);
            }
            return false;
        }

        private static void LoadObjects(NotesReader reader, DirectChart chart, OptionMirrorID mirror)
        {
            var composition = reader.GetCompositioin();
            foreach (var e in chart.Tempos)
                composition._bpmList.Add(new BPMChangeData { time = new NotesTime(e.Grid), bpm = e.Bpm });
            foreach (var e in chart.Meters)
                composition._meterList.Add(new MeterChangeData { time = new NotesTime(e.Grid), num = e.Numerator, denomi = e.Denominator });
            foreach (int grid in chart.Clicks)
                composition._clickList.Add(new ClickData { time = new NotesTime(grid) });
            var native = Traverse.Create(reader);
            native.Method("calcBPMList").GetValue();
            int slideIndex = 0;
            var notes = reader.GetNoteList();
            foreach (var e in chart.Notes)
            {
                var kind = (NotesTypeID.Def)Enum.Parse(typeof(NotesTypeID.Def), e.Kind);
                NoteData note = e.Code != null ? new CustomSlideNoteData() : new NoteData();
                int grid = e.Grid, key = e.Key;
                note.type = (NotesTypeID)kind;
                note.time = new NotesTime(0, grid, reader);
                note.end = new NotesTime(0, e.End, reader);
                note.indexNote = notes.Count;
                note.index = notes.Count + 1;
                note.beatType = grid % 96 == 0 ? NoteData.BeatType.BeatType04 : grid % 48 == 0 ? NoteData.BeatType.BeatType08 :
                    grid % 24 == 0 ? NoteData.BeatType.BeatType16 : grid % 16 == 0 ? NoteData.BeatType.BeatType24 : NoteData.BeatType.BeatTypeOther;
                note.startButtonPos = MaiGeometry.MirrorInfo[(int)mirror, key];
                if (e.Area != null)
                {
                    note.touchArea = (TouchSensorType)Enum.Parse(typeof(TouchSensorType), e.Area);
                    if (note.touchArea == TouchSensorType.C) note.startButtonPos = 0;
                    if (note.touchArea is TouchSensorType.D or TouchSensorType.E)
                        note.startButtonPos = native.Method("ConvertMirrorTouchEPosition", key).GetValue<int>();
                    note.effect = e.Firework ? TouchEffectType.Eff1 : TouchEffectType.None;
                    note.touchSize = (NoteSize)Enum.Parse(typeof(NoteSize), e.Size);
                }
                if (e.Shape != null)
                {
                    note.indexSlide = slideIndex++;
                    var slide = note.slideData;
                    slide.targetNote = MaiGeometry.MirrorInfo[(int)mirror, e.Target];
                    slide.shoot.time = new NotesTime(0, e.Shoot, reader);
                    slide.arrive.time = note.end;
                    slide.shoot.index = slide.arrive.index = note.indexNote + 1;
                    if (note is CustomSlideNoteData custom)
                    {
                        if (!custom.ParseSlideCode(e.Code, mirror)) throw new InvalidDataException("Invalid SlideCode.");
                    }
                    else
                    {
                        slide.type = native.Method("ConvertMirrorSlide", StockType(e.Shape)).GetValue<SlideType>();
                        if (!Singleton<SlideManager>.Instance.CheckSlideEnable(slide.type, note.startButtonPos, slide.targetNote))
                            throw new InvalidDataException($"Unavailable slide {slide.type}, {key + 1} to {e.Target + 1}.");
                    }
                }
                RuntimeCharts.BindNote(note, RuntimeCharts.Current);
                DirectEffects.Bind(reader, note, e, key, mirror);
                notes.Add(note);
            }
            // Use the same finalization order as the game after note construction.
            foreach (string method in new[] { "calcNoteTiming", "calcEach", "calcSlide", "calcEndTiming", "calcBPMInfo",
                "calcBarList", "calcSoflanList", "calcClickList", "calcTotal" })
                native.Method(method).GetValue();
        }

        private static SlideType StockType(string shape) => shape switch {
            "SI_" => SlideType.Slide_Straight, "SV_" => SlideType.Slide_Corner,
            "SCL" => SlideType.Slide_Circle_L, "SCR" => SlideType.Slide_Circle_R,
            "SUL" => SlideType.Slide_Curve_L, "SUR" => SlideType.Slide_Curve_R,
            "SSL" => SlideType.Slide_Thunder_L, "SSR" => SlideType.Slide_Thunder_R,
            "SXL" => SlideType.Slide_Bend_L, "SXR" => SlideType.Slide_Bend_R,
            "SLL" => SlideType.Slide_Skip_L, "SLR" => SlideType.Slide_Skip_R, "SF_" => SlideType.Slide_Fan,
            _ => throw new InvalidDataException("Unknown slide shape: " + shape)
        };
    }
}
