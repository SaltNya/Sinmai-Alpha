using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Manager;
using MAI2.Util;
using Monitor;
using HarmonyLib;
using UnityEngine;
using MuConvert.mai;

namespace SinmaiAlpha.Notes;

// All curve coordinates are in game milliseconds. HS starts at this note's appearance.
// Integrating SV * HS changes the rendered distance without moving the judgement time.
internal sealed class BirthSpeedCurve
{
    private readonly double[] times, speeds, slopes, distances;
    internal readonly double Birth, Head, RequiredDistance;

    private static int Segment<T>(IList<T> points, double time, Func<T, double> key)
    {
        int lo = 0, hi = points.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (key(points[mid]) <= time) lo = mid + 1;
            else hi = mid;
        }
        return lo - 1;
    }

    internal BirthSpeedCurve(NoteRamp hs, List<(float Msec, float Mult, float Cum)> sv, double head, double end, double required)
    {
        Head = head;
        RequiredDistance = required;
        int SourceIndex(double t) => sv == null ? -1 : Segment(sv, t, p => p.Msec);
        double VelocityAt(double t)
        {
            int i = SourceIndex(t);
            return i < 0 ? 1 : sv[i].Mult;
        }
        double HsAt(double dt) => hs.At(0, hs.Progress(dt / 1000));
        int last = SourceIndex(head);
        while (last >= 0 && sv[last].Mult == 0) last--;
        double direction = Math.Sign(hs.From[0] == 0 ? hs.To[0] : hs.From[0]) * (last < 0 ? 1 : Math.Sign(sv[last].Mult));
        bool Reached(double start)
        {
            double step = (head - start) / 64, sum = 0;
            for (int i = 0; i < 64; i++)
            {
                double elapsed = (i + .5) * step;
                sum += VelocityAt(start + elapsed) * HsAt(elapsed);
            }
            return direction * sum * step >= required;
        }

        double lo = head - Math.Max(10, required), hi = head;
        Birth = head;
        if (direction != 0 && required > 0)
        {
            for (int i = 0; i < 24 && !Reached(lo); i++) lo -= head - lo;
            if (Reached(lo))
            {
                for (int i = 0; i < 28; i++)
                {
                    double mid = (lo + hi) / 2;
                    if (Reached(mid)) lo = mid;
                    else hi = mid;
                }
                Birth = (lo + hi) / 2;
            }
        }
        var points = new SortedSet<double> { Birth, head, Math.Max(end, head) };
        for (int i = 1; i <= 128; i++)
        {
            double t = Birth + hs.duration * 1000d * i / 128;
            if (t >= end) break;
            points.Add(t);
        }
        if (sv != null)
            for (int i = SourceIndex(Birth) + 1; i < sv.Count && sv[i].Msec < end; i++) points.Add(sv[i].Msec);
        times = points.ToArray();
        speeds = new double[times.Length];
        slopes = new double[times.Length];
        distances = new double[times.Length];
        for (int i = 0; i < times.Length; i++)
        {
            double t = times[i], v = VelocityAt(t);
            speeds[i] = v * HsAt(t - Birth);
            if (i + 1 == times.Length) break;
            double dt = times[i + 1] - t;
            slopes[i] = (v * HsAt(times[i + 1] - Birth) - speeds[i]) / dt;
            distances[i + 1] = distances[i] + dt * (speeds[i] + .5 * slopes[i] * dt);
        }
    }

    // Last crossing before the judgement, including freezes and reversals.
    internal static double FindAppearance(List<(float Msec, float Mult, float Cum)> source, double head, double delta, bool touch)
    {
        if (delta == 0) return head;
        if (source == null || source.Count == 0) return head - (touch ? Math.Abs(delta) : Math.Max(0, delta));
        int index = Segment(source, head, p => p.Msec);
        double end = head;
        double scroll = index < 0 ? head : source[index].Cum + (head - source[index].Msec) * source[index].Mult;
        double target = scroll - delta, opposite = scroll + delta;
        for (int i = index; i >= -1; i--)
        {
            double start = i < 0 ? double.NegativeInfinity : source[i].Msec;
            double speed = i < 0 ? 1 : source[i].Mult;
            double Hit(double value) => speed == 0 ? value == scroll ? end : double.NaN : end + (value - scroll) / speed;
            double crossing = Hit(target), reverse = touch ? Hit(opposite) : double.NaN;
            if (reverse >= start && reverse <= end && (!(crossing >= start && crossing <= end) || reverse > crossing)) return reverse;
            if (crossing >= start && crossing <= end) return crossing;
            if (i >= 0) scroll = source[i].Cum;
            end = start;
        }
        return head;
    }

    internal float Scroll(double at)
    {
        if (at <= Birth) return (float)((at - Birth) * speeds[0]);
        int i = Segment(times, at, t => t);
        double dt = at - times[i];
        return (float)(distances[i] + dt * (speeds[i] + .5 * slopes[i] * dt));
    }

    internal float FirstCrossing(float target, float speed, float span)
    {
        if (speed == 0) return (float)Birth;
        double threshold = target - span / speed;
        bool Reached(double time) => (Scroll(time) - threshold) * speed >= 0;
        if (Reached(Birth)) return (float)Birth;
        for (int i = 0; i + 1 < times.Length; i++)
        {
            double lo = times[i], hi = times[i + 1];
            // A reversal can cross the threshold twice within one segment.
            double turn = slopes[i] == 0 ? hi : lo - speeds[i] / slopes[i];
            if (turn > lo && turn < hi && Reached(turn)) hi = turn;
            else if (!Reached(hi)) continue;
            for (int step = 0; step < 24; step++)
            {
                double mid = (lo + hi) / 2;
                if (Reached(mid)) hi = mid;
                else lo = mid;
            }
            return (float)hi;
        }
        return float.NaN;
    }

    internal float Fade(float now)
    {
        if (now >= Head) return 1;
        float distance = Scroll(Head);
        return now <= Birth || Math.Abs(distance) < .000001f ? 0 : Math.Max(0, Math.Min(1, Scroll(now) / distance));
    }
}

public partial class CustomNoteTypes
{
    private static readonly ConditionalWeakTable<ChartRuntimeState, Dictionary<int, BirthSpeedCurve>> DirectSpeedCurves = new();

    private static BirthSpeedCurve SpeedCurve(int index) =>
        DirectSpeedCurves.TryGetValue(RuntimeCharts.Current, out var curves) && curves.TryGetValue(index, out var value) ? value : null;

    private static List<(float Msec, float Mult, float Cum)> NoteCurve(int index, string type)
    {
        if (IgnoreSvByNoteIndex.Contains(index)) return null;
        if (SvCumCurves.TryGetValue(type, out var source)) return source;
        return !IsStreamType(type) && SvCumCurves.TryGetValue("", out source) ? source : null;
    }

    private static double AnimationBirth(Component owner, NoteData note, VisualPayload payload, DirectNoteAnimation animation)
    {
        if (!animation.HasBirthVisuals && payload.Hs == null) return note.time.msec;
        var duration = Traverse.Create(owner).Field("DefaultMsec").GetValue<float>();
        var option = owner is SlideRoot slide
            ? ((int)Singleton<GamePlayManager>.Instance.GetGameScore(slide.MonitorId).UserOption.SlideSpeed - 10) * .1f : -1f;
        return AnimationBirth(note, payload, duration, option);
    }

    private static double AnimationBirth(NoteData note, VisualPayload payload, float duration, float slideOption = -1)
    {
        var speedCurve = PrepareBirthSpeed(note, duration, slideOption);
        if (speedCurve != null) return speedCurve.Birth;
        int index = note.indexNote;
        double head = payload.Note.ExactHeadMsec.Value + payload.ClockOffset;
        string type = SvTypeByNoteIndex.TryGetValue(index, out var selected) ? selected : payload.Stream;
        float hs = HsMultByNoteIndex.TryGetValue(index, out var value) ? value : 1;
        if (note.type.isAllSlide()) return head + ScrollVisualTiming.SlideAppearanceOffset(RingViewSpeed(duration) * hs, slideOption);
        if (hs == 0) return head;
        bool touch = note.type.isTouch();
        var ring = RingSettings(index, note.time.msec, type);
        double delta = touch ? duration * 1.25 / Math.Abs(hs)
            : (Math.Abs(ring.Destroy - ring.Spawn) + 2.5) * 1000 / (RingViewSpeed(duration) * hs);
        return BirthSpeedCurve.FindAppearance(NoteCurve(index, type), head, delta, touch);
    }

    private static BirthSpeedCurve PrepareBirthSpeed(NoteData note, float nativeMsec, float slideOption = -1)
    {
        if (note == null || nativeMsec <= 0 || !VisualNotes.TryGetValue(note, out var payload) || payload.Hs == null) return null;
        int index = note.indexNote;
        if (!SvTypeByNoteIndex.TryGetValue(index, out var type)) return null;
        bool slide = note.type.isAllSlide();
        var ring = RingSettings(index, note.time.msec, type);
        float distance = slide ? -ScrollVisualTiming.SlideAppearanceOffset(RingViewSpeed(nativeMsec), slideOption)
            : note.type.isTouch() ? nativeMsec * 1.25f : (Math.Abs(ring.Destroy - ring.Spawn) + 2.5f) * 1000 / RingViewSpeed(nativeMsec);
        var curves = DirectSpeedCurves.GetOrCreateValue(RuntimeCharts.Current);
        if (curves.TryGetValue(index, out var old) && old.RequiredDistance == distance) return old;
        var head = payload.Note.ExactHeadMsec.Value + payload.ClockOffset;
        var tail = (payload.Note.ExactTailMsec ?? payload.Note.ExactHeadMsec.Value) + payload.ClockOffset;
        var source = slide ? null : NoteCurve(index, type);
        var curve = curves[index] = new BirthSpeedCurve(payload.Hs, source, head, tail + 150, distance);
        if (!slide)
        {
            HsMultByNoteIndex[index] = SpeedMultByNoteIndex[index] = 1;
            SvScrollPosByNoteIndex[index] = curve.Scroll(head);
            SvTailScrollPosByNoteIndex[index] = curve.Scroll(tail);
        }
        return curve;
    }
}
