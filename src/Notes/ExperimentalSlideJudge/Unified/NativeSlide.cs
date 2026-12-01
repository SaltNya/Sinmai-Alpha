using System;
using System.Collections.Generic;
using System.Numerics;
using DB;
using MAI2.Util;
using Manager;
using SinmaiAlpha.Notes.Libs;
using static Manager.SlideType;
using static SinmaiAlpha.Notes.Libs.ParametricSlidePath;

namespace SinmaiAlpha.Notes.ExperimentalSlideJudge.Unified;

// Identify the route, then let the running game supply all judgment data.
// The catalogue describes geometry only. There are no copied sensor/timing tables.
internal static class NativeSlide
{
    private const double Epsilon = 1e-7; // units of the playfield radius
    private static readonly List<(SlideType Type, List<Leg> Legs)>[] Shapes = BuildCatalog();

    private sealed class Leg(Complex start, Complex end, Complex? center, double sweep)
    {
        internal readonly Complex Start = start;
        internal Complex End = end;
        internal readonly Complex? Center = center;
        internal double Sweep = sweep;

        internal bool Continues(Leg next)
        {
            if ((End - next.Start).Magnitude > Epsilon || Center.HasValue != next.Center.HasValue) return false;
            if (Center.HasValue)
                return (Center.Value - next.Center.Value).Magnitude < Epsilon && Math.Sign(Sweep) == Math.Sign(next.Sweep);
            var a = End - Start;
            var b = next.End - next.Start;
            return (a / a.Magnitude - b / b.Magnitude).Magnitude < Epsilon;
        }

        internal bool EqualsGeometry(Leg other) =>
            (Start - other.Start).Magnitude < Epsilon && (End - other.End).Magnitude < Epsilon &&
            Center.HasValue == other.Center.HasValue && (!Center.HasValue || (Center.Value - other.Center.Value).Magnitude < Epsilon) &&
            Math.Abs(Sweep - other.Sweep) < Epsilon;
    }

    // Express every route relative to its start. Joining collinear lines and
    // consecutive arcs accepts redundant nodes but preserves reversals and full turns.
    private static List<Leg> Describe(ParametricSlidePath path, Complex originKey, bool reflect)
    {
        Complex Position(Complex point) => reflect ? Complex.Conjugate(point / originKey) : point / originKey;
        var legs = new List<Leg>();
        foreach (var segment in path.Segments)
        {
            Complex? center = null;
            double sweep = 0;
            switch (segment)
            {
                case LineSegment _: break;
                case ArcSegment arc: center = arc.Circle.Center; sweep = arc.EndAngle - arc.StartAngle; break;
                case CircleSegment circle: center = circle.Circle.Center; sweep = (circle.IsCcw ? 2 : -2) * Math.PI; break;
                case PolarArcSegment polar when Math.Abs(polar.StartRadius - polar.EndRadius) < Epsilon:
                    center = Complex.Zero; sweep = polar.DeltaAngle; break;
                default: return null;
            }
            var leg = new Leg(Position(segment.GetPointAt(0)), Position(segment.GetPointAt(1)),
                center.HasValue ? Position(center.Value) : null, reflect ? -sweep : sweep);
            if ((leg.End - leg.Start).Magnitude < Epsilon && Math.Abs(sweep) < Epsilon) continue;
            if (legs.Count > 0 && legs[legs.Count - 1].Continues(leg))
            {
                var previous = legs[legs.Count - 1];
                previous.End = leg.End;
                previous.Sweep += leg.Sweep;
            }
            else legs.Add(leg);
        }
        return legs;
    }

    private static List<(SlideType, List<Leg>)>[] BuildCatalog()
    {
        var shapes = new List<(SlideType, List<Leg>)>[8];
        for (int end = 1; end <= 8; end++)
        {
            var list = shapes[end - 1] = new();
            void Add(SlideType type, string middle)
            {
                var path = SlideCodeParser.Parse($"1{middle}K{end}");
                list.Add((type, Describe(path, MaiGeometry.PointGroupA(1), false)));
            }
            if (end is >= 3 and <= 7) Add(Slide_Straight, "");
            Add(Slide_Circle_L, "P9"); Add(Slide_Circle_R, "Q9");
            Add(Slide_Curve_L, "P0"); Add(Slide_Curve_R, "Q0");
            Add(Slide_Bend_L, end is 4 or 5 ? "P33" : "P3");
            Add(Slide_Bend_R, end is 5 or 6 ? "Q88" : "Q8");
            if (end != 5) Add(Slide_Corner, "C");
            if (end is >= 2 and <= 5) Add(Slide_Skip_L, "A7");
            if (end >= 5) Add(Slide_Skip_R, "A3");
            if (end == 5) { Add(Slide_Thunder_L, "B73"); Add(Slide_Thunder_R, "B37"); }
        }
        return shapes;
    }

    private static int KeyAt(Complex point)
    {
        for (int key = 0; key < 8; key++)
            if ((point - MaiGeometry.PointGroupA(key + 1)).Magnitude < Epsilon * MaiGeometry.MainRadius) return key;
        return -1;
    }

    internal static SlideType? TryGetTables(SlideDefinition definition, OptionMirrorID mirror,
        List<SlideDataBuilder.HitAreaData>[] hits)
    {
        if (definition.JudgeProfile != SlideJudgeProfile.StandardAbc) return null;
        var path = definition.Paths[definition.MainLane];
        int start = KeyAt(path.GetPointAt(0)), end = KeyAt(path.GetPointAt(1));
        if (start < 0 || end < 0) return null;
        bool reflect = mirror is OptionMirrorID.LR or OptionMirrorID.UD;
        var key = MaiGeometry.PointGroupA(start + 1);
        start = MaiGeometry.MirrorInfo[(int)mirror, start];
        end = MaiGeometry.MirrorInfo[(int)mirror, end];
        SlideType type = Slide_Fan;
        if (!definition.IsFan)
        {
            var legs = Describe(path, key, reflect);
            if (legs == null) return null;
            type = Slide_None;
            foreach (var candidate in Shapes[(end - start) & 7])
            {
                if (legs.Count != candidate.Legs.Count) continue;
                int i = 0;
                while (i < legs.Count && legs[i].EqualsGeometry(candidate.Legs[i])) i++;
                if (i == legs.Count) { type = candidate.Type; break; }
            }
            if (type == Slide_None) return null;
        }

        for (int lane = 0; lane < hits.Length; lane++)
        {
            int goal = (end + lane - definition.MainLane) & 7;
            var native = Singleton<SlideManager>.Instance.GetSlideHitArea(type, start, goal, 0);
            if (native == null || native.Count == 0) return null; // e.g. optional Finale return-v
            hits[lane] = native.ConvertAll(area => new SlideDataBuilder.HitAreaData(area.PushDistance,
                area.ReleaseDistance, area.HitPoints.ConvertAll(panel => (int)panel).ToArray()));
        }
        return type;
    }
}
