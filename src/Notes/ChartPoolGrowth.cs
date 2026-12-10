using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Manager;
using Monitor.Game;
using SinmaiAlpha.Notes.Libs;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    // The original retry still supplies carriers synchronously after a seek or
    // an unexpectedly long frame. In normal play prepare them ahead of demand.
    private sealed class ChartPoolGrowth
    {
        private struct Request
        {
            internal float At;
            internal string Pool;
            internal bool Mine;
            internal IList Objects;
            internal int Count, Order;
        }
        private readonly List<Request> requests = new();
        private int next;

        internal void Plan(GameCtrl controller, string pool, bool mine, List<(float Time, int Change)> windows)
        {
            var objects = VisualPoolList(controller, pool, mine);
            if (objects == null) return;
            int reserved = objects.Count, active = 0;
            windows.Sort((a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : b.Change.CompareTo(a.Change));
            foreach (var point in windows)
            {
                active += point.Change;
                if (active <= reserved) continue;
                reserved = IsSlidePool(pool) ? active : VisualPoolCapacity.Reserve(active);
                requests.Add(new Request { At = point.Time, Pool = pool, Mine = mine,
                    Objects = objects, Count = reserved, Order = requests.Count });
            }
        }

        internal void Start(GameCtrl controller)
        {
            requests.Sort((a, b) => a.At != b.At ? a.At.CompareTo(b.At) : a.Order.CompareTo(b.Order));
            Grow(controller, 4000f, true);
        }

        internal bool Grow(GameCtrl controller, float until, bool initial)
        {
            if (next == requests.Count || requests[next].At > until) return next == requests.Count;
            long start = Stopwatch.GetTimestamp();
            int allowance = initial ? int.MaxValue : 6;
            while (next < requests.Count && requests[next].At <= until)
            {
                var request = requests[next];
                int count = request.Objects.Count;
                if (count < request.Count)
                {
                    int batch = initial ? request.Count - count : Math.Min(2, Math.Min(allowance, request.Count - count));
                    bool added = GrowVisualPool(controller, request.Pool, request.Mine, count + batch, false);
                    if (!added || request.Objects.Count <= count) { next++; continue; }
                    allowance -= batch;
                }
                if (request.Objects.Count >= request.Count) next++;
                if (!initial && (allowance == 0 || Stopwatch.GetTimestamp() - start >= Stopwatch.Frequency / 1000)) break;
            }
            return next == requests.Count;
        }
    }

    private static readonly ConditionalWeakTable<GameCtrl, ChartPoolGrowth> ChartPoolPlans = new();
    private static void AdvanceChartPools(GameCtrl controller)
    {
        if (ChartPoolPlans.TryGetValue(controller, out var plan) &&
            plan.Grow(controller, NotesManager.GetCurrentMsec() + 16000f, false))
            ChartPoolPlans.Remove(controller);
    }
}
