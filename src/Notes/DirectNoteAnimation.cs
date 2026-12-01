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
        private readonly Dictionary<(string Kind, string Target, bool Live), ChartAnimation[]> tracks;
        internal readonly bool HasBirthVisuals;
        internal readonly bool HasAnimatedHs;
        internal readonly bool HasAnimatedNoise;

        internal DirectNoteAnimation(IEnumerable<ChartAnimation> events)
        {
            tracks = events.GroupBy(e => (e.Kind, e.Target, e.Live))
                .ToDictionary(g => g.Key, g => g.OrderBy(e => e.Ms).ToArray());
            HasBirthVisuals = events.Any(e => !e.Live && e.Kind != "hs" && e.Value?.duration > 0);
            HasAnimatedHs = events.Any(e => e.Kind == "hs" && e.Value?.duration > 0);
            HasAnimatedNoise = events.Any(e => e.Value?.duration > 0 && (e.Target == "blockarea" || e.Kind == "hs" && e.Target == ""));
        }

        private ChartAnimation Find(string kind, string target, bool live, double time)
        {
            if (!tracks.TryGetValue((kind, target, live), out var keys)) return null;
            int lo = 0, hi = keys.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (keys[mid].Ms <= time) lo = mid + 1;
                else hi = mid;
            }
            return lo > 0 && keys[lo - 1].Value != null ? keys[lo - 1] : null;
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
            var key = Find("alpha", "tapline", true, now) ?? Find("alpha", "tapline", false, head);
            return key == null ? (float?)null : Mathf.Clamp01(key.Value.At(0, Progress(key, now, birth)));
        }

        internal void Apply(VisualNote note, string family, double now, double birth, VisualValue output)
        {
            double head = note.ExactHeadMsec ?? now;
            ChartAnimation Resolve(string kind, bool global) =>
                Typed(kind, family, note, true, now) ?? Typed(kind, family, note, false, head)
                ?? (global ? Find(kind, "", true, now) ?? Find(kind, "", false, head) : null);

            var size = Resolve("size", family != "slide" && family != "blockarea");
            if (size != null)
            {
                float progress = Progress(size, now, birth);
                output.X = size.Value.At(0, progress);
                output.Y = size.Value.At(1, progress);
            }
            var alpha = Resolve("alpha", family != "blockarea");
            if (alpha != null) output.Alpha = Mathf.Clamp01(alpha.Value.At(0, Progress(alpha, now, birth)));
            var angle = Resolve("angle", family != "slide" && family != "slidestar" && family != "blockarea");
            if (angle != null) output.Angle = angle.Value.At(0, Progress(angle, now, birth));
            var color = Resolve("color", !note.Mine && family != "blockarea");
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
