using System;
using System.Collections.Generic;
using HarmonyLib;
using Manager;
using MelonLoader;
using Monitor;
using Monitor.Game;
using SinmaiAlpha.Notes.Libs;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    // Use the final note speed to reserve simultaneous ring notes and slides.
    [HarmonyPostfix]
    [HarmonyPatch(typeof(GameCtrl), "SetNoteManager")]
    public static void PrewarmFakeRingCarriers(GameCtrl __instance)
    {
        if (!FeaturesEnabled(__instance)) return;
        var fields = Traverse.Create(__instance);
        var reader = fields.Field("NoteMng").GetValue<NotesManager>()?.getReader();
        if (reader == null) return;
        var scope = RuntimeCharts.Enter(RuntimeCharts.Reader(reader));
        try
        {
            var windows = new Dictionary<(string Pool, bool Mine), List<(float Time, int Change)>>();
            var guides = new List<(float Time, int Change)>();
            var lead = fields.Field("apperMsecTap").GetValue<float>();
            var touchLead = fields.Field("apperMsecTouch").GetValue<float>();
            var notes = reader.GetNoteList();
            var activation = new (NoteData Note, float Lead, float Divisor, float Scaled)[notes.Count];
            foreach (var note in notes)
            {
                if (note == null) continue;
                bool touch = note.type.isTouch();
                var native = touch ? touchLead : lead;
                var divisor = touch ? 1.25f : 2f;
                var scaled = native > 0 ? SvScaleActivationLead(native, divisor, note) : native;
                if (native > 0 && (uint)note.indexNote < (uint)activation.Length)
                    activation[note.indexNote] = (note, native, divisor, scaled);
                if (IsBorrowed(note)) continue;
                var pool = VisualPoolName(note);
                if (pool == null) continue;
                var key = (pool, GetNoteKind(note) == CustomNoteKind.Mine);
                if (!windows.TryGetValue(key, out var events)) windows[key] = events = new();
                var start = note.time.msec - (lead > 0 ? scaled : 10000f);
                // Slides can still wait for a late judgment after their tail.
                var slide = IsSlidePool(pool);
                var end = Math.Max(note.time.msec, note.end.msec) + (slide ? 750f : 300f);
                events.Add((start, 1)); events.Add((end, -1));
                if (!slide) { guides.Add((start, 1)); guides.Add((end, -1)); }
            }
            RuntimeCharts.Current.ActivationLeads = activation;
            var growth = new ChartPoolGrowth();
            growth.Plan(__instance, "guide", false, guides);
            foreach (var pair in windows) growth.Plan(__instance, pair.Key.Pool, pair.Key.Mine, pair.Value);
            ChartPoolPlans.Remove(__instance);
            growth.Start(__instance);
            ChartPoolPlans.Add(__instance, growth);
        }
        finally { RuntimeCharts.Exit(scope); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(GameCtrl), "ResetOptionSpeed")]
    public static void RefreshRingPoolCapacity(GameCtrl __instance) => PrewarmFakeRingCarriers(__instance);

    private static bool IsSlidePool(string name) => name is "slide" or "fanSlide";

    private static string VisualPoolName(NoteData note) => note.type.getEnum() switch
    {
        NotesTypeID.Def.Tap or NotesTypeID.Def.ExTap => "tap",
        NotesTypeID.Def.Star or NotesTypeID.Def.ExStar => "star",
        NotesTypeID.Def.Hold or NotesTypeID.Def.ExHold => "hold",
        NotesTypeID.Def.Break or NotesTypeID.Def.ExBreakTap => "break",
        NotesTypeID.Def.BreakStar or NotesTypeID.Def.ExBreakStar => "breakStar",
        NotesTypeID.Def.BreakHold or NotesTypeID.Def.ExBreakHold => "breakHold",
        NotesTypeID.Def.Slide or NotesTypeID.Def.BreakSlide or NotesTypeID.Def.ExSlide or NotesTypeID.Def.ExBreakSlide =>
            note.slideData.type == SlideType.Slide_Fan ? "fanSlide" : "slide",
        _ => null
    };

    private static void GrowRingGuides(GameCtrl controller, int required)
        => GrowVisualComponents(controller, "guide", false, required, GameNotePrefabContainer.Guide, null);

    private static List<NoteGuide> EnsureRingGuide(GameCtrl controller, List<NoteGuide> guides)
    {
        // Native registration still initializes the tap when its guide search
        // fails. A long frame can keep the previous batch leased past its estimate.
        if (!RuntimeCharts.Current.Enabled || (guides.Count != 0 && !guides[guides.Count - 1].gameObject.activeSelf)) return guides;
        foreach (var guide in guides) if (!guide.gameObject.activeSelf) return guides;
        GrowRingGuides(controller, guides.Count + 16);
        return guides;
    }

    private static bool GrowVisualPool(GameCtrl controller, string name, bool mine, int required, bool logGrowth = true)
        => name switch
        {
            "guide" => GrowVisualComponents(controller, name, false, required, GameNotePrefabContainer.Guide, null, logGrowth),
            "tap" => GrowVisualComponents<TapNote>(controller, name, mine, required, GameNotePrefabContainer.Tap,
                p => MineTapNote.CreateFrom(GameNotePrefabContainer.Tap, p), logGrowth),
            "star" => GrowVisualComponents<StarNote>(controller, name, mine, required, GameNotePrefabContainer.Star,
                p => MineStarNote.CreateFrom(GameNotePrefabContainer.Star, p), logGrowth),
            "hold" => GrowVisualComponents<HoldNote>(controller, name, mine, required, GameNotePrefabContainer.Hold,
                p => MineHoldNote.CreateFrom(GameNotePrefabContainer.Hold, p), logGrowth),
            "break" => GrowVisualComponents<BreakNote>(controller, name, mine, required, GameNotePrefabContainer.Break,
                p => MineBreakNote.CreateFrom(GameNotePrefabContainer.Break, p), logGrowth),
            "breakStar" => GrowVisualComponents<BreakStarNote>(controller, name, mine, required, GameNotePrefabContainer.BreakStar,
                p => MineBreakStarNote.CreateFrom(GameNotePrefabContainer.BreakStar, p), logGrowth),
            "breakHold" => GrowVisualComponents<BreakHoldNote>(controller, name, mine, required, GameNotePrefabContainer.BreakHold,
                p => MineBreakHoldNote.CreateFrom(GameNotePrefabContainer.BreakHold, p), logGrowth),
            "slide" => GrowVisualComponents<SlideRoot>(controller, name, mine, required, GameNotePrefabContainer.Slide,
                p => MineSlideRoot.CreateFrom(GameNotePrefabContainer.Slide, p), logGrowth),
            "fanSlide" => GrowVisualComponents<SlideFan>(controller, name, mine, required, GameNotePrefabContainer.SlideFan,
                p => MineSlideFan.CreateFrom(GameNotePrefabContainer.SlideFan, p), logGrowth),
            _ => false
        };

    private static System.Collections.IList VisualPoolList(GameCtrl controller, string name, bool mine)
    {
        var field = "_" + name + "ObjectList";
        if (!mine) return Traverse.Create(controller).Field(field).GetValue<System.Collections.IList>();
        return MinePools.TryGetValue(controller, out var pools) && pools.TryGetValue(field, out var list)
            ? (System.Collections.IList)list : null;
    }

    private static bool GrowVisualComponents<T>(GameCtrl controller, string name, bool mine, int required,
        T prefab, Func<Transform, T> mineFactory, bool logGrowth = true) where T : Component
    {
        var list = VisualPoolList(controller, name, mine);
        if (list == null || list.Count >= required) return false;
        var parent = Traverse.Create(controller).Field("_" + name + "ListParent").GetValue<GameObject>();
        if (parent == null || prefab == null) return false;
        var before = list.Count;
        while (list.Count < required)
        {
            var note = mine ? mineFactory(parent.transform) : Object.Instantiate(prefab, parent.transform);
            note.gameObject.SetActive(false);
            TrySetParentTransform(note, parent.transform);
            if (mine && !IsSlidePool(name)) ApplyMineTexturesToObject(note.gameObject);
            list.Add(note);
        }
        if (logGrowth) MelonLogger.Msg($"[Visual Pool] {(mine ? "mine " : "")}{name}: {before}->{list.Count}, monitor={controller.MonitorIndex}");
        return true;
    }

    // A failure here normally stops native registration for every later note.
    // Rare fallback for a changed speed/other mod keeping carriers alive longer;
    // normal frames do no extra scanning or allocation.
    [HarmonyPostfix, HarmonyPriority(Priority.First)]
    [HarmonyPatch(typeof(GameCtrl), "RegistNote")]
    public static void RetryFullRingPool(GameCtrl __instance, NoteData note, ref bool __result)
    {
        if (__result || note == null || !FeaturesEnabled(__instance) || IsBorrowed(note)) return;
        var name = VisualPoolName(note);
        if (name == null || !RingPoolRetries.Add(__instance)) return;
        try
        {
            var mine = GetNoteKind(note) == CustomNoteKind.Mine;
            var list = VisualPoolList(__instance, name, mine);
            if (list == null) return;
            var before = list.Count;
            var slide = IsSlidePool(name);
            var target = slide ? before + Math.Max(4, before / 8) : VisualPoolCapacity.Reserve(before + 1);
            if (!GrowVisualPool(__instance, name, mine, target)) return;
            if (!slide && VisualPoolList(__instance, "guide", false) is { } guides)
                GrowRingGuides(__instance, guides.Count + target - before);
            MelonLogger.Warning($"[Visual Pool] Registration retry: {(mine ? "mine " : "")}{name}, note={note.indexNote}, time={NotesManager.GetCurrentMsec():F1} ms");
            __result = __instance.RegistNote(note);
        }
        finally { RingPoolRetries.Remove(__instance); }
    }
    private static readonly HashSet<GameCtrl> RingPoolRetries = new();
}
