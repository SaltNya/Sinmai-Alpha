using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using MuConvert.mai;
using SinmaiAlpha.ChartVisuals;
using UnityEngine;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    private sealed class NoiseAnimation
    {
        internal DirectNoteAnimation Track;
        internal VisualNote Note;
        internal BirthSpeedCurve Speed;
        internal double Birth, Offset;
    }

    private static readonly ConditionalWeakTable<NoiseControls, NoiseAnimation> NoiseAnimations = new();

    private static void BindNoiseAnimation(NoiseZoneEvent zone, DirectNoteAnimation track, double offset)
    {
        if (!track.HasAnimatedNoise || zone.Controls == null) return;
        double head = zone.Start * 1000 - offset;
        var note = new VisualNote { Family = "blockarea", ExactHeadMsec = head };
        var state = new NoiseAnimation { Track = track, Note = note, Offset = offset };
        var source = new List<(float Msec, float Mult, float Cum)>();
        double last = head, position = head;
        float speed = 1;
        foreach (var time in zone.Controls.Entries.Where(e => e.Kind == "sv").Select(e => e.Time).Distinct())
        {
            double at = head + time * 1000;
            position += (at - last) * speed;
            last = at;
            speed = zone.Controls.Speed("sv", time);
            source.Add(((float)at, speed, (float)position));
        }
        var hs = track.BirthHs(note, head);
        if (hs != null)
        {
            state.Speed = new BirthSpeedCurve(hs, source, head, head + 150, zone.NativeLead * 1000);
            state.Birth = state.Speed.Birth;
        }
        else
        {
            float fixedHs = Math.Abs(zone.Controls.Speed("hs", 0));
            state.Birth = fixedHs == 0 ? head : BirthSpeedCurve.FindAppearance(source, head, zone.NativeLead * 1000 / fixedHs, true);
        }
        NoiseAnimations.Add(zone.Controls, state);
    }

    internal static VisualValue NoiseStyle(NoiseZoneEvent zone, double time)
    {
        var style = zone.Controls?.Style(time - zone.Start);
        if (style != null && NoiseAnimations.TryGetValue(zone.Controls, out var state))
            state.Track.Apply(state.Note, "blockarea", time * 1000 - state.Offset, state.Birth, style);
        return style;
    }

    internal static float NoiseWarningProgress(NoiseZoneEvent zone, double time)
    {
        if (time >= zone.Start) return -1;
        if (!NoiseAnimations.TryGetValue(zone.Controls, out var state) || state.Speed == null)
            return zone.Controls.WarningProgress(time - zone.Start, zone.NativeLead);
        var distance = Math.Abs(state.Speed.Scroll(state.Speed.Head) - state.Speed.Scroll(time * 1000 - state.Offset));
        var required = state.Speed.RequiredDistance;
        return distance >= required ? -1 : (float)(1 - distance / required);
    }

    private sealed class DirectNoteAnimation
    {
        private sealed class Series
        {
            internal readonly ChartAnimation[] Keys;
            internal readonly bool Live;
            private int cursor = -1;

            internal Series(ChartAnimation[] keys)
            {
                Keys = keys;
                Live = keys[0].Live;
            }

            internal ChartAnimation At(double time)
            {
                // Playback normally stays in this interval or advances one key.
                // Practice seeks and interleaved note-head queries may jump in either direction.
                if (cursor >= 0 && time < Keys[cursor].Ms ||
                    cursor + 2 < Keys.Length && time >= Keys[cursor + 2].Ms)
                {
                    int lo = 0, hi = Keys.Length;
                    while (lo < hi)
                    {
                        int mid = lo + (hi - lo) / 2;
                        if (Keys[mid].Ms <= time) lo = mid + 1; else hi = mid;
                    }
                    cursor = lo - 1;
                }
                else if (cursor + 1 < Keys.Length && Keys[cursor + 1].Ms <= time) cursor++;
                return cursor >= 0 && Keys[cursor].Value != null ? Keys[cursor] : null;
            }
        }

        private sealed class StyleTracks
        {
            internal string Family;
            internal int Flags;
            internal Series[] Size, Alpha, Angle, Color;
            internal VisualValue Step;
            internal double Head, From, Until;
        }

        private readonly Dictionary<(string Kind, string Target, bool Live), Series> tracks;
        private readonly List<StyleTracks> styles = new();
        private StyleTracks lastStyle;
        private readonly Series liveLine, birthLine;
        private readonly double[] stepTimes;
        internal readonly bool HasBirthVisuals;
        internal readonly bool HasAnimatedHs;
        internal readonly bool HasAnimatedNoise;

        internal DirectNoteAnimation(IEnumerable<ChartAnimation> events)
        {
            tracks = events.GroupBy(e => (e.Kind, e.Target, e.Live))
                .ToDictionary(g => g.Key, g => new Series(g.OrderBy(e => e.Ms).ToArray()));
            tracks.TryGetValue(("alpha", "tapline", true), out liveLine);
            tracks.TryGetValue(("alpha", "tapline", false), out birthLine);
            HasBirthVisuals = events.Any(e => !e.Live && e.Kind != "hs" && e.Value?.duration > 0);
            // When every visual key is instantaneous, its value is constant until
            // the next live command. Birth commands depend only on the note head.
            if (events.All(e => e.Kind == "hs" || e.Value == null || e.Value.duration <= 0))
                stepTimes = events.Where(e => e.Kind != "hs" && e.Live)
                    .Select(e => e.Ms).Distinct().OrderBy(ms => ms).ToArray();
            HasAnimatedHs = events.Any(e => e.Kind == "hs" && e.Value?.duration > 0);
            HasAnimatedNoise = events.Any(e => e.Value?.duration > 0 && (e.Target == "blockarea" || e.Kind == "hs" && e.Target == ""));
        }

        private ChartAnimation Find(string kind, string target, bool live, double time)
        {
            return tracks.TryGetValue((kind, target, live), out var series) ? series.At(time) : null;
        }

        private Series[] Candidates(string kind, string family, VisualNote note, bool global)
        {
            List<Series> found = null;
            void Add(string target, bool live)
            {
                if (tracks.TryGetValue((kind, target, live), out var series))
                    (found ??= new List<Series>()).Add(series);
            }
            void TypedTargets(bool live)
            {
                if (note.Mine) Add("mine", live);
                if (note.Mine && kind == "color") return;
                if (note.Break) Add("break", live);
                if (note.Each) Add("each", live);
                Add(family, live);
                if (kind == "color" && family == "star") Add("tap", live);
            }
            TypedTargets(true);
            TypedTargets(false);
            if (global) { Add("", true); Add("", false); }
            return found?.ToArray() ?? Array.Empty<Series>();
        }

        private StyleTracks GetStyle(VisualNote note, string family)
        {
            int flags = (note.Mine ? 1 : 0) | (note.Break ? 2 : 0) | (note.Each ? 4 : 0);
            if (lastStyle != null && lastStyle.Flags == flags && lastStyle.Family == family) return lastStyle;
            foreach (var style in styles)
                if (style.Flags == flags && style.Family == family) return lastStyle = style;
            var result = new StyleTracks
            {
                Family = family, Flags = flags,
                Size = Candidates("size", family, note, family != "slide" && family != "blockarea"),
                Alpha = Candidates("alpha", family, note, family != "blockarea"),
                Angle = Candidates("angle", family, note, family != "slide" && family != "slidestar" && family != "blockarea"),
                Color = Candidates("color", family, note, !note.Mine && family != "blockarea")
            };
            styles.Add(result);
            return lastStyle = result;
        }

        internal void PrepareStyle(VisualNote note)
        {
            GetStyle(note, note.Family);
            if (note.Family == "slide") GetStyle(note, "slidestar");
        }

        private static ChartAnimation Resolve(Series[] candidates, double now, double head)
        {
            foreach (var series in candidates)
            {
                var key = series.At(series.Live ? now : head);
                if (key != null) return key;
            }
            return null;
        }

        private ChartAnimation Typed(string kind, string family, VisualNote note, bool live, double at)
        {
            var mine = note.Mine ? Find(kind, "mine", live, at) : null;
            if (note.Mine && kind == "color") return mine;
            return mine ?? (note.Break ? Find(kind, "break", live, at) : null)
                ?? (note.Each ? Find(kind, "each", live, at) : null)
                ?? Find(kind, family, live, at)
                ?? (kind == "color" && family == "star" ? Find(kind, "tap", live, at) : null);
        }

        internal NoteRamp BirthHs(VisualNote note, double head)
        {
            var key = Typed("hs", note.Family, note, false, head)
                ?? (note.Family == "slide" ? null : Find("hs", "", false, head));
            return key?.Value.duration > 0 ? key.Value : null;
        }

        private static float Progress(ChartAnimation key, double now, double birth)
            => key.Value.Progress((now - (key.Live ? key.Ms : birth)) / 1000);

        internal float? TapLineAlpha(double head, double now, double birth)
        {
            var key = liveLine?.At(now) ?? birthLine?.At(head);
            return key == null ? (float?)null : Mathf.Clamp01(key.Value.At(0, Progress(key, now, birth)));
        }

        internal void Apply(VisualNote note, string family, double now, double birth, VisualValue output)
        {
            double head = note.ExactHeadMsec ?? now;
            var style = GetStyle(note, family);
            if (stepTimes == null || !note.ExactHeadMsec.HasValue)
            {
                ApplyCurves(style, head, now, birth, output);
                return;
            }
            if (style.Step == null || head != style.Head || !(style.From <= now && now < style.Until))
            {
                int lo = 0, hi = stepTimes.Length;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (stepTimes[mid] <= now) lo = mid + 1; else hi = mid;
                }
                style.From = lo == 0 ? double.NegativeInfinity : stepTimes[lo - 1];
                style.Until = lo == stepTimes.Length ? double.PositiveInfinity : stepTimes[lo];
                style.Head = head;
                ApplyCurves(style, head, now, birth, ResetVisualValue(style.Step ??= new VisualValue()));
            }
            var cached = style.Step;
            if (cached.X.HasValue) { output.X = cached.X; output.Y = cached.Y; }
            if (cached.Alpha.HasValue) output.Alpha = cached.Alpha;
            if (cached.Angle.HasValue) output.Angle = cached.Angle;
            if (cached.Color.HasValue) { output.Color = cached.Color; output.TintWeight = cached.TintWeight; }
        }

        private static void ApplyCurves(StyleTracks style, double head, double now, double birth, VisualValue output)
        {
            var size = Resolve(style.Size, now, head);
            if (size != null)
            {
                float progress = Progress(size, now, birth);
                output.X = size.Value.At(0, progress);
                output.Y = size.Value.At(1, progress);
            }
            var alpha = Resolve(style.Alpha, now, head);
            if (alpha != null) output.Alpha = Mathf.Clamp01(alpha.Value.At(0, Progress(alpha, now, birth)));
            var angle = Resolve(style.Angle, now, head);
            if (angle != null) output.Angle = angle.Value.At(0, Progress(angle, now, birth));
            var color = Resolve(style.Color, now, head);
            if (color != null)
            {
                float progress = Progress(color, now, birth);
                int Channel(int axis) => Mathf.Clamp(Mathf.RoundToInt(color.Value.At(axis, progress)), 0, 255);
                output.Color = (Channel(0) << 16) | (Channel(1) << 8) | Channel(2);
                output.TintWeight = color.Value.Untinted ? Mathf.Clamp01(progress) : 1;
            }
        }
    }
}
