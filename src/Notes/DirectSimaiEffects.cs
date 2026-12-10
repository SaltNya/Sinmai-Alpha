using System;
using System.IO;
using System.Linq;
using DirectNote = MuConvert.mai.DirectNote;
using DirectChart = MuConvert.mai.DirectChart;
using DB;
using Manager;
using SinmaiAlpha.ChartVisuals;
using SinmaiAlpha.Notes.Libs;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    private static class DirectEffects
    {
        internal static void Bind(NotesReader reader, NoteData note, DirectNote e, int key, OptionMirrorID mirror)
        {
            if (e.DZone)
            {
                DZonePositions.Add(note, new DZonePosition { SourceKey = key });
                note.startButtonPos = MirrorDZoneKey(key, mirror);
            }
            if (e.Fake)
            {
                FakeNotes.Add(note, new FakeMarker());
                note.playAnsSoundHead = note.playAnsSoundTail = true;
            }
            if (e.Trajectory != null)
            {
                if (!BorrowedTrajectory.Decode(e.Trajectory, out var route)) throw new InvalidDataException("Invalid borrowed trajectory.");
                BorrowedNotes.Add(note, new BorrowedBinding { Reader = reader, Route = route });
            }
            bool mine = e.Mine && !note.type.isConnectSlide();
            bool br = e.TouchBreak, star = e.TouchStar;
            var kind = mine ? (br ? CustomNoteKind.MineTouchBreak : star ? CustomNoteKind.MineTouchStar : CustomNoteKind.Mine)
                : star ? (br ? CustomNoteKind.TouchBreakStar : CustomNoteKind.TouchStar) : br ? CustomNoteKind.TouchBreak : CustomNoteKind.None;
            if (kind != CustomNoteKind.None) NoteKinds[note.indexNote] = kind;
            if (e.TouchEx) TouchExState.Notes.Add(note, TouchExState.Value);
            if (e.Radius > 0 && note.touchArea != TouchSensorType.C && note.type.getEnum() == NotesTypeID.Def.TouchTap)
                TouchRadii.Add(note, new TouchRadiusValue { Radius = e.Radius });
            if (e.Rotate.HasValue) StarHeads.Add(note, new StarHeadValue { Reader = reader, Rotate = e.Rotate.Value });
            if (e.Firework)
                FireworkNotes.Add(note, new FireworkValue { Reader = reader, NativeTrigger = e.Area != null });
            if (e.Skin != null)
            {
                NoteSkins.Add(note, new SkinNote { Path = e.Skin, Family = e.Shape != null ? "slide" : ResolveSpeedType(note), Assets = SkinStore(reader) });
            }
            var stream = e.Stream;
            if (stream.Length != 0) StreamTypeByNoteIndex[note.indexNote] = stream;
            if (e.Visual == null) return;
            var visual = VisualNote.Decode(e.Visual);
            visual.ExactHeadMsec = e.HeadMs;
            visual.ExactTailMsec = e.TailMs;
            var payload = new VisualPayload { Note = visual, Stream = stream };
            if (visual.ReferenceMotion && visual.Family == "slide" && !string.IsNullOrEmpty(visual.ReferenceSlide))
                payload.SlideGeometry = new MajdataRegularPath(visual.ReferenceSlide, alpha053: true, geometryOnly: true);
            if (e.Skin != null && e.Shape != null) NoteSkins.TryGetValue(note, out payload.SlideSkin);
            BindVisualNote(note, payload);
        }

        internal static void Build(NotesReader reader, DirectChart chart, string file, int player)
        {
            SkinStore(reader).Root = MediaTimelines.GetOrCreateValue(reader).Root = Path.GetDirectoryName(Path.GetFullPath(file));
            foreach (var e in chart.Events)
            {
                var kind = e.Kind;
                int tick = e.Grid, bar = tick / 384, grid = tick % 384;
                var value = e.Value;
                if (kind is "sv" or "hs" or "colorv" or "sizev" or "alphav" or "bounce" || RingState.IsKind(kind) || PresentationCommands.IsKind(kind))
                    value = PreciseTiming.Encode(e.Ms, value);
                switch (kind)
                {
                    case "sv": PendingSvSegments.Add((bar, grid, value)); break;
                    case "hs": PendingHsSegments.Add((bar, grid, value)); break;
                    case "bounce": PendingBounceSegments.Add((bar, grid, value)); break;
                    case "text": PendingSubtitles.Add((bar, grid, value)); break;
                    case "colorv": case "sizev": case "alphav": PendingVisualCommands.Add((bar, grid, kind, value)); break;
                    default:
                        if (RingState.IsKind(kind)) PendingRingSegments.Add((bar, grid, kind, value));
                        else if (MediaCommands.IsKind(kind)) PendingMedia.Add((bar, grid, kind, value));
                        else if (PresentationCommands.IsKind(kind)) PendingPresentation.Add((bar, grid, kind, value));
                        else throw new InvalidDataException("Unsupported Simai event: " + kind);
                        break;
                }
            }
            LoadMa2MainSpawnInjectPostfix(reader);
            LoadMa2MainSvInjectPostfix(reader);
            LoadMa2MainBounceInjectPostfix(reader);
            BuildVisualCommands(reader);
            var timeline = VisualTimelines.GetOrCreateValue(reader);
            foreach (var group in chart.Animations.GroupBy(e => e.Stream))
                timeline.Animation[group.Key] = new DirectNoteAnimation(group);
            timeline.ClockOffset = new NotesTime(0, 0, reader).msec;
            if (timeline.Animation.Count != 0)
            {
                foreach (var note in reader.GetNoteList())
                    if (VisualNotes.TryGetValue(note, out var payload) && timeline.Animation.TryGetValue(payload.Stream, out var animation))
                    {
                        payload.ClockOffset = timeline.ClockOffset;
                        animation.PrepareStyle(payload.Note);
                        if (animation.HasAnimatedHs) payload.Hs = animation.BirthHs(payload.Note, payload.Note.ExactHeadMsec.Value);
                    }
            }
            BuildPresentationCommands(reader);
            BuildNoiseChart(reader, player, chart.Zones.Select(z => (z.Ms + timeline.ClockOffset, z.Value, z.Stream)), timeline);
        }
    }
}
