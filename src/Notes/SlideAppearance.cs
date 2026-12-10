using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using SinmaiAlpha.Notes.Libs;
using DB;
using HarmonyLib;
using MAI2.Util;
using Manager;
using Monitor;
using UnityEngine;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    private sealed class SlideAppearanceLease
    {
        public float Head, Launch, Speed, Option, Duration;
        public double BodyHead;
        public NoteData Mine;
        public float[] TrailEntries;
        public int Hidden = -1;
        public bool Touch, SuppressGuideStarFade, ShowGuideAtLaunch;
        public BirthSpeedCurve HsCurve;
        public SpriteRenderer[] Body, Stars;
        public GameObject[] StarObjects;
        public readonly Dictionary<SpriteRenderer, (float Native, float Applied)> Alphas = new();
    }
    private static readonly ConditionalWeakTable<SlideRoot, SlideAppearanceLease> SlideAppearances = new();
    private static readonly ConditionalWeakTable<ChartRuntimeState, Dictionary<string, float[]>> TouchTrailEntries = new();
    private static readonly ConditionalWeakTable<ChartRuntimeState, Dictionary<string,
        (List<SlideDataBuilder.ArrowData> Arrows, float[] Entries)>> SlideCodeTrails = new();

    private static void BindVisualNote(NoteData note, VisualPayload payload)
    {
        VisualNotes.Add(note, payload);
        if (note is not CustomSlideNoteData slide || !(payload.Note.ReferenceMotion || payload.Note.SuppressGuideStarFade) ||
            !ChartVisuals.CanonicalSlideCodeParser.LooksLikeSlideCode(slide.SlideCode)) return;

        // Majdata plays key-to-key SlideCode through TouchSlideDrop too.
        payload.Note.SlideAppearance = 2;
        if (!payload.Note.Mine || IsFakeNote(note)) return;
        var cache = SlideCodeTrails.GetOrCreateValue(RuntimeCharts.Current);
        if (!cache.TryGetValue(slide.SlideCode, out var trail))
        {
            var path = SlideCodeParser.Parse(slide.SlideCode);
            trail = (NativeTouchSlideGeometry.BuildArrows(path), SlideDataBuilder.SlideCodeTrailEntries(path));
            cache.Add(slide.SlideCode, trail);
        }
        payload.SlideCodeTrail = trail.Entries;
        for (int i = 0; i < slide.SlidePathList.Count; i++)
            slide.SlidePathList[i] = SlideDataBuilder.ConvertAndRotateArrowData(trail.Arrows, i, slide.TouchMirror);
    }
    private static readonly AccessTools.FieldRef<SlideRoot, int> TrailHitIndex = AccessTools.FieldRefAccess<SlideRoot, int>("_hitIndex");
    private static readonly AccessTools.FieldRef<SlideRoot, bool> TrailHitIn = AccessTools.FieldRefAccess<SlideRoot, bool>("_hitIn");
    private static readonly Func<SlideRoot, double> NativeClearedTrail = AccessTools.MethodDelegate<Func<SlideRoot, double>>(
        AccessTools.Method(typeof(SlideRoot), "GetDeleteArrowDistance"));
    // DefaultMsec already comes from this player's native Sinmai note speed,
    // including legacy per-note multipliers. HS scales this velocity once;
    // SV scales elapsed scroll separately. Do not reinterpret the option label
    // using a preview player's speed formula or a different game's option table.
    private static float RingViewSpeed(float nativeMsec)
        => SpawnRadiusSpan * 1000 / Math.Max(nativeMsec, .001f);
    private static float SlideAppearanceOption(SlideRoot owner, bool suppressFade) => suppressFade ? 1f
        : ((int)Singleton<GamePlayManager>.Instance.GetGameScore(owner.MonitorId).UserOption.SlideSpeed - 10) * .1f;
    private static bool IsTouchSlideAppearance(NoteData note)
    {
        if (note is not CustomSlideNoteData custom) return false;
        // Numeric/D slides and wifi use SlideDrop/WifiDrop. Cross-area SC uses
        // TouchSlideDrop. Legacy numeric SC (e.g. 3Q5K7) keeps its native style.
        var code = custom.SlideCode;
        return code != null && (code.StartsWith("DG2:") || !code.StartsWith("DG1:") && !code.StartsWith("DF1:") &&
            (code.IndexOf('E') >= 0 || code.IndexOf('D') >= 0 || code.IndexOf('F') >= 0 || code.IndexOf('B') >= 0 || code.IndexOf('C') >= 0));
    }
    private static void RegisterSlideAppearance(SlideRoot owner, NoteData note)
    {
        RestoreSlideBodyAppearance(owner);
        SlideAppearances.Remove(owner);
        var hs = ResolvePlayableHs(note);
        VisualNotes.TryGetValue(note, out var payload);
        var referenceStyle = payload?.Note.SlideAppearance ?? 0;
        var suppressFade = payload?.Note.SuppressGuideStarFade == true;
        var touchStyle = referenceStyle != 0 ? referenceStyle == 2 : IsTouchSlideAppearance(note);
        var styleBody = referenceStyle != 0 || Math.Abs(hs - 1) >= .00001f || payload?.Hs != null || (suppressFade && touchStyle);
        if (!styleBody && !suppressFade) return;
        var fields = Traverse.Create(owner);
        var lease = new SlideAppearanceLease
        {
            Head = fields.Field("AppearMsec").GetValue<float>(),
            Launch = fields.Field("StarLaunchMsec").GetValue<float>(),
            Speed = RingViewSpeed(fields.Field("DefaultMsec").GetValue<float>()) * hs,
            Option = SlideAppearanceOption(owner, suppressFade),
            SuppressGuideStarFade = suppressFade,
            // Raw SC and cross-area paths use TouchSlideDrop. DG1 is a regular ring slide.
            ShowGuideAtLaunch = owner is SlideFan || note is CustomSlideNoteData custom && custom.SlideCode != null &&
                !custom.SlideCode.StartsWith("DG1:", StringComparison.Ordinal),
            Touch = touchStyle
        };
        lease.BodyHead = lease.Head;
        if (lease.Touch && payload?.Note.ExactHeadMsec is double exact)
            lease.BodyHead = exact + new NotesTime(0, 0, NotesManager.Instance(owner.MonitorId).getReader()).msec;
        if (styleBody) lease.HsCurve = PrepareBirthSpeed(note, fields.Field("DefaultMsec").GetValue<float>(), lease.Option);
        if (owner is SlideFan)
        {
            if (styleBody) lease.Body = fields.Field("_spriteLines").GetValue<SpriteRenderer[]>();
            lease.Stars = fields.Field("_baseSpriteStars").GetValue<SpriteRenderer[]>();
            lease.StarObjects = fields.Field("_baseStarObjs").GetValue<GameObject[]>();
        }
        else
        {
            if (styleBody)
            {
                var count = fields.Field("_dispLaneNum").GetValue<int>();
                lease.Body = fields.Field("BreakFlag").GetValue<bool>()
                    ? fields.Field("_breakSpriteRenders").GetValue<List<BreakSlide>>().Take(count).Select(s => s.SpriteRender).ToArray()
                    : fields.Field("_spriteRenders").GetValue<List<SpriteRenderer>>().Take(count).ToArray();
            }
            lease.Stars = new[] { fields.Field("BaseSpriteRender").GetValue<SpriteRenderer>() };
            lease.StarObjects = new[] { fields.Field("_baseStarNote").GetValue<GameObject>() };
        }
        if (lease.Touch && note is CustomSlideNoteData touch && (touch.TouchGeometry != null || payload?.SlideCodeTrail != null) &&
            payload?.Note.Mine == true && !IsFakeNote(note))
        {
            lease.TrailEntries = payload.SlideCodeTrail;
            if (lease.TrailEntries == null)
            {
                var cache = TouchTrailEntries.GetOrCreateValue(RuntimeCharts.Note(note));
                if (!cache.TryGetValue(touch.SlideCode, out lease.TrailEntries))
                    cache[touch.SlideCode] = lease.TrailEntries = NativeTouchSlideGeometry.TrailAreaEntries(touch.TouchGeometry);
            }
            lease.Mine = note;
            lease.Duration = fields.Field("StarArriveMsec").GetValue<float>() - lease.Launch;
        }
        if (suppressFade && note.type.isBreak())
        {
            // Initialize clears the star sprite but leaves the pooled break glow at its previous opacity.
            foreach (var star in lease.StarObjects) star.GetComponent<BreakStarNote>()?.ExecuteSlideBreakEffect();
        }
        SlideAppearances.Add(owner, lease);
        ApplySlideBodyAppearance(owner);
    }
    private static void RestoreSlideBodyAppearance(SlideRoot owner)
    {
        if (!SlideAppearances.TryGetValue(owner, out var lease)) return;
        foreach (var entry in lease.Alphas)
            if (entry.Key != null && Math.Abs(entry.Key.color.a - entry.Value.Applied) < .00001f)
            { var color = entry.Key.color; color.a = entry.Value.Native; entry.Key.color = color; }
        // Native NoteCheck may have hidden an arrow since our previous frame.
        // Preserve that change rather than resurrecting the judged trail.
        lease.Alphas.Clear();
    }
    private static void ApplySlideBodyAppearance(SlideRoot owner)
    {
        if (!SlideAppearances.TryGetValue(owner, out var lease) || lease.Body == null || owner.IsEnd()) return;
        var now = NotesManager.GetCurrentMsec();
        if (now >= lease.BodyHead || !lease.Touch && !lease.SuppressGuideStarFade && now + NoteJudge.JudgeAdjustMs >= lease.Head) return;
        lease.Hidden = -1;
        var alpha = lease.HsCurve?.Fade(now)
            ?? ScrollVisualTiming.SlideAppearance((float)(now - lease.BodyHead), 0, lease.Launch - lease.Head,
                lease.Speed, lease.Option, lease.Touch).BodyAlpha;
        foreach (var sprite in lease.Body)
        {
            if (sprite == null) continue;
            lease.Alphas[sprite] = (sprite.color.a, alpha);
            var color = sprite.color; color.a = alpha; sprite.color = color;
        }
    }
    private static void ApplyTouchMineTrail(SlideRoot owner)
    {
        if (!SlideAppearances.TryGetValue(owner, out var lease) || lease.TrailEntries == null || owner.IsEnd()) return;
        float now = NotesManager.GetCurrentMsec();
        if (now < lease.BodyHead || now < lease.Launch || lease.Duration <= 0) return;
        var areas = lease.TrailEntries;
        float progress = MajdataSlideProgress(lease.Mine, lease.Launch, lease.Duration, now);
        int area = Mathf.FloorToInt(progress * areas.Length);
        float cleared = area < areas.Length ? areas[area] : 1;
        var arrows = lease.Body;
        int hidden = Mathf.FloorToInt(cleared * (arrows.Length + 1) + .5f);
        // Actual touches can clear more of a mine than its animation. Autoplay's
        // native clock is linear and must not override a reversing visual track.
        bool auto = GameManager.IsAutoPlay();
        if (!auto && (TrailHitIndex(owner) > 0 || TrailHitIn(owner)))
            hidden = Math.Max(hidden, (int)((arrows.Length + 1) * NativeClearedTrail(owner)));
        hidden = Math.Min(arrows.Length, hidden);
        bool refresh = auto || lease.Hidden < 0;
        int first = refresh ? 0 : Math.Min(lease.Hidden, hidden);
        int end = refresh ? arrows.Length : Math.Max(lease.Hidden, hidden);
        lease.Hidden = hidden;
        for (int i = first; i < end; i++)
        {
            var color = arrows[i].color;
            float alpha = i < hidden ? 0 : 1;
            if (color.a == alpha) continue;
            color.a = alpha;
            arrows[i].color = color;
        }
    }
    private static void ApplySlideStarAppearance(SlideRoot owner)
    {
        if (!SlideAppearances.TryGetValue(owner, out var lease) || owner.IsEnd()) return;
        var now = NotesManager.GetCurrentMsec();
        if (now > lease.Launch) return; // native motion/SV postprocess controls the moving star
        var presentation = ScrollVisualTiming.SlideAppearance(now, lease.Head, lease.Launch, lease.Speed, lease.Option, lease.Touch,
            lease.SuppressGuideStarFade, lease.ShowGuideAtLaunch);
        var size = Singleton<GamePlayManager>.Instance.GetGameScore(owner.MonitorId).UserOption.SlideSize.GetValue();
        for (var i = 0; i < lease.Stars.Length; i++)
        {
            if (lease.Stars[i] != null) { var color = lease.Stars[i].color; color.a = presentation.StarAlpha; lease.Stars[i].color = color; }
            if (lease.StarObjects[i] != null) lease.StarObjects[i].transform.localScale = new Vector3(presentation.StarScale * size, presentation.StarScale * size, 1);
        }
    }
    [HarmonyPatch]
    public static class SlideBodyAppearancePatch
    {
        public static IEnumerable<MethodBase> TargetMethods() => new[]
        { AccessTools.DeclaredMethod(typeof(SlideRoot), "UpdateAlpha"), AccessTools.DeclaredMethod(typeof(SlideFan), "UpdateAlpha") };
        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        public static void Prefix(SlideRoot __instance) {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }
        RestoreSlideBodyAppearance(__instance);
    }
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        public static void Postfix(SlideRoot __instance) {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }
        ApplySlideBodyAppearance(__instance);
    }
    }
    [HarmonyPatch]
    public static class SlideAppearanceInitializePatch
    {
        public static IEnumerable<MethodBase> TargetMethods() => new[]
        { AccessTools.DeclaredMethod(typeof(SlideRoot), "Initialize"), AccessTools.DeclaredMethod(typeof(SlideFan), "Initialize") };
        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        public static void Prefix(SlideRoot __instance)
        {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

            RestoreSlideBodyAppearance(__instance);
            SlideAppearances.Remove(__instance);
        }
    }
}
