using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using SinmaiAlpha.ChartVisuals;
using SinmaiAlpha.Notes.Libs;
using HarmonyLib;
using Manager;
using Monitor;
using Monitor.Game;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    private sealed class VisualPayload
    {
        public VisualNote Note;
        public bool RoundedSingle;
        public int? RoundedGuideAngle;
        public string Stream;
        public MajdataRegularPath SlideGeometry;
        public float[] SlideCodeTrail;
        public SkinNote SlideSkin;
        public MuConvert.mai.NoteRamp Hs;
        public float ClockOffset;
    }
    private sealed class VisualTimeline
    {
        public readonly Dictionary<string, List<VisualChange>> Streams = new();
        public readonly Dictionary<string, DirectNoteAnimation> Animation = new();
        public float ClockOffset;
    }
    private struct VisualPart { public SpriteRenderer Native, HoldBody; public SkinNote Skin; public bool Guide, Mine, Hint, AlphaOnly; }
    private sealed class VisualLease
    {
        public int Monitor;
        public VisualPayload Payload;
        public DirectNoteAnimation Animation;
        public double Birth;
        public bool HasHint;
        public readonly VisualValue Live = new(), Guide = new();
        public readonly List<VisualPart> Parts = new();
    }
    private static readonly ConditionalWeakTable<NoteData, VisualPayload> VisualNotes = new();
    private static readonly ConditionalWeakTable<NotesReader, VisualTimeline> VisualTimelines = new();
    private static readonly Dictionary<Component, VisualLease> VisualOwners = new();
    private static readonly List<KeyValuePair<Component, VisualLease>> VisualFrameOwners = new();
    private static readonly AccessTools.FieldRef<NoteBase, bool> VisualNoteEnded = AccessTools.FieldRefAccess<NoteBase, bool>("EndFlag");
    private static readonly AccessTools.FieldRef<SlideRoot, bool> VisualSlideEnded = AccessTools.FieldRefAccess<SlideRoot, bool>("EndFlag");
    private static readonly Dictionary<SpriteRenderer, VisualOverlay> VisualOverlays = new();
    private static readonly HashSet<SpriteRenderer> VisualOverlayRenderers = new();
    private static readonly AccessTools.FieldRef<NoteGuide, SpriteRenderer> VisualHintLine = AccessTools.FieldRefAccess<NoteGuide, SpriteRenderer>("_spriteRender");
    private static readonly AccessTools.FieldRef<NoteGuide, SpriteRenderer> VisualEachLine = AccessTools.FieldRefAccess<NoteGuide, SpriteRenderer>("_spriteEachRender");
    private static readonly AccessTools.FieldRef<BreakSlide, SpriteRenderer> BreakArrowGlow = AccessTools.FieldRefAccess<BreakSlide, SpriteRenderer>("EffectSprite");
    private static List<(int Bar, int Grid, string Kind, string Text)> PendingVisualCommands => RuntimeCharts.Current.PendingVisualCommands;
    private static string pendingVisualMarker { get => RuntimeCharts.Current.pendingVisualMarker; set => RuntimeCharts.Current.pendingVisualMarker = value; }

    private static void ReadVisualMarker(MA2Record rec)
    {
        pendingVisualMarker = null;
        if (rec?._str == null || rec._str.Count < 5) return;
        var tail = rec._str[rec._str.Count - 1];
        if (!tail.StartsWith("VS|", StringComparison.Ordinal)) return;
        pendingVisualMarker = tail;
        rec._str.RemoveAt(rec._str.Count - 1);
    }
    private static void RestoreVisualMarker(MA2Record rec)
    {
        if (pendingVisualMarker != null) rec._str.Add(pendingVisualMarker);
    }
    private static void ApplyVisualMarker(NoteData note, string stream)
    {
        VisualNotes.Remove(note);
        if (pendingVisualMarker != null)
        {
            try
            {
                var payload = new VisualPayload { Note = VisualNote.Decode(pendingVisualMarker), Stream = stream ?? "" };
                BindVisualNote(note, payload);
                if (payload.Note.ReferenceMotion && payload.Note.Family == "slide" && !string.IsNullOrEmpty(payload.Note.ReferenceSlide))
                {
                    try { payload.SlideGeometry = new MajdataRegularPath(payload.Note.ReferenceSlide, alpha053: true, geometryOnly: true); }
                    catch (Exception e) { MelonLogger.Warning("[Note Visual] Keeping native slide motion: " + e.Message); }
                }
            }
            catch (Exception e) { MelonLogger.Warning("[Note Visual] Invalid note metadata: " + e.Message); }
        }
        pendingVisualMarker = null;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NotesReader), "loadMa2")]
    public static void ResetVisualCommands(NotesReader __instance)
    {
        PendingVisualCommands.Clear();
        ReserveVisualNotes.Remove(__instance);
        VisualTimelines.Remove(__instance);
        VisualState.ReleaseIndexes();
        ResetHintTintWarmup();
    }
    [HarmonyPrefix, HarmonyPatch(typeof(NotesRecord), "addRecord", new[] { typeof(string) })]
    public static void ReadVisualCommand(string str)
    {
        if (!(CustomNoteTypes.FeaturesEnabled())) {  return; }

        if (str == null) return;
        var p = str.Split('\t');
        if (p.Length != 4 || !(p[0] == "COLORV" || p[0] == "SIZEV" || p[0] == "ALPHAV")) return;
        if (int.TryParse(p[1], out var bar) && int.TryParse(p[2], out var grid))
            PendingVisualCommands.Add((bar, grid, p[0].ToLowerInvariant(), p[3]));
    }
    [HarmonyPostfix, HarmonyPatch(typeof(NotesReader), "loadMa2Main")]
    public static void BuildVisualCommands(NotesReader __instance)
    {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

        var timeline = new VisualTimeline();
        var zero = new NotesTime(); zero.init(0, 0, __instance);
        foreach (var cmd in PendingVisualCommands)
        {
            var time = new NotesTime(); time.init(cmd.Bar, cmd.Grid, __instance);
            var text = cmd.Text;
            var exactTime = PreciseTiming.Decode(ref text, time.msec, zero.msec);
            var scope = ""; var separator = text.IndexOf('~');
            if (separator >= 0)
            {
                scope = text.Substring(0, separator);
                if (!IsStreamType(scope)) continue;
                text = text.Substring(separator + 1);
            }
            if (!VisualState.TryParse(cmd.Kind, text, exactTime, out var changes))
            { MelonLogger.Warning("[Note Visual] Invalid " + cmd.Kind + ": " + text); continue; }
            if (!timeline.Streams.TryGetValue(scope, out var list)) timeline.Streams[scope] = list = new List<VisualChange>();
            list.AddRange(changes);
        }
        foreach (var key in timeline.Streams.Keys.ToArray())
            timeline.Streams[key] = timeline.Streams[key].OrderBy(c => c.Time).ToList(); // stable authored order
        VisualTimelines.Remove(__instance); VisualTimelines.Add(__instance, timeline);
    }

    private static void RestoreVisualLease(Component owner)
    {
        if (!VisualOwners.TryGetValue(owner, out var lease)) return;
        foreach (var part in lease.Parts)
            if (part.Native != null && (!part.Hint || owner != null && part.Native.transform.IsChildOf(owner.transform)) &&
                VisualOverlays.TryGetValue(part.Native, out var overlay)) overlay.Restore();
    }

    // Guides have their own pool and can be reassigned before the previous
    // note's visual lease is collected. Restore them at the pool boundary.
    [HarmonyPatch]
    public static class RestorePooledGuideVisualPatch
    {
        public static IEnumerable<MethodBase> TargetMethods() => new[]
        {
            AccessTools.Method(typeof(NoteGuide), "Initialize"), AccessTools.Method(typeof(NoteGuide), "ReturnToBase")
        };
        [HarmonyPrefix]
        public static void Prefix(NoteGuide __instance)
        {
            void Restore(SpriteRenderer sprite)
            {
                if (sprite != null && VisualOverlays.TryGetValue(sprite, out var overlay)) overlay.Restore();
            }
            Restore(VisualHintLine(__instance));
            Restore(VisualEachLine(__instance));
        }
    }

    [HarmonyPatch]
    public static class VisualInitializePatch
    {
        public static IEnumerable<MethodBase> TargetMethods() => FakeOwnerMethods().Where(m => m.Name == "Initialize"
            && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(NoteData));
        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        public static void Prefix(Component __instance)
        {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

            RestoreVisualLease(__instance);
            VisualOwners.Remove(__instance);
        }
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        public static void Postfix(Component __instance, object[] __args)
        {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

            if (IsBorrowed((NoteData)__args[0])) return;
            if (!VisualNotes.TryGetValue((NoteData)__args[0], out var payload)) return;
            bool Empty(VisualValue value) => !value.Color.HasValue && !value.X.HasValue && !value.Alpha.HasValue;
            var reader = NotesManager.Instance(__instance is NoteBase n ? n.MonitorId : ((SlideRoot)__instance).MonitorId).getReader();
            VisualTimelines.TryGetValue(reader,out var timeline);
            DirectNoteAnimation animation = null;
            timeline?.Animation.TryGetValue(payload.Stream,out animation);
            if (payload.SlideSkin == null && animation == null && Empty(payload.Note.Base) && Empty(payload.Note.Guide) &&
                (timeline == null || !timeline.Streams.ContainsKey(payload.Stream))) return;
            var lease = new VisualLease { Payload = payload, Animation = animation,
                Birth = animation == null ? 0 : AnimationBirth(__instance, (NoteData)__args[0], payload, animation) - payload.ClockOffset,
                Monitor = __instance is NoteBase note ? note.MonitorId : ((SlideRoot)__instance).MonitorId };
            var seen = new HashSet<SpriteRenderer>();
            var holdBody = __instance is HoldNote || __instance is BreakHoldNote
                ? Traverse.Create(__instance).Field("SpriteRender").GetValue<SpriteRenderer>() : null;
            void Add(SpriteRenderer sprite, bool guide = false, bool skin = true, bool alphaOnly = false)
            {
                if (sprite != null && !VisualOverlayRenderers.Contains(sprite) && seen.Add(sprite))
                    lease.Parts.Add(new VisualPart { Native = sprite, HoldBody = holdBody, Guide = guide, AlphaOnly = alphaOnly,
                        Skin = skin && !guide ? payload.SlideSkin : null, Mine = lease.Payload.Note.Mine });
            }
            void AddObject(GameObject obj, bool guide = false)
            {
                if (obj != null) foreach (var sprite in obj.GetComponentsInChildren<SpriteRenderer>(true)) Add(sprite, guide);
            }
            var fields = Traverse.Create(__instance);
            if (__instance is SlideFan)
            {
                foreach (var sprite in fields.Field("_spriteLines").GetValue<SpriteRenderer[]>()) Add(sprite);
                foreach (var sprite in fields.Field("_effectSprites").GetValue<SpriteRenderer[]>()) Add(sprite, skin: false);
                foreach (var star in fields.Field("_baseStarObjs").GetValue<GameObject[]>()) AddObject(star, true);
            }
            else if (__instance is SlideRoot)
            {
                foreach (var sprite in fields.Field("_spriteRenders").GetValue<List<SpriteRenderer>>()) Add(sprite);
                foreach (var arrow in fields.Field("_breakSpriteRenders").GetValue<List<BreakSlide>>())
                {
                    if (arrow == null) continue;
                    Add(arrow.SpriteRender);
                    Add(BreakArrowGlow(arrow), skin: false, alphaOnly: true);
                }
                AddObject(fields.Field("_baseStarNote").GetValue<GameObject>(), true);
            }
            else
            {
                var debug = fields.Field("SpriteRenderDebug").GetValue<SpriteRenderer>();
                foreach (var sprite in __instance.GetComponentsInChildren<SpriteRenderer>(true))
                    if (sprite != debug && sprite.GetComponentInParent<NoteGuide>() == null) Add(sprite);
                foreach (var hint in __instance.GetComponentsInChildren<NoteGuide>(true))
                {
                    var radial = VisualHintLine(hint);
                    if (radial != null && seen.Add(radial))
                    {
                        lease.HasHint = true;
                        lease.Parts.Add(new VisualPart { Native = radial, Hint = true, AlphaOnly = true });
                    }
                    var line = VisualEachLine(hint);
                    if (line != null && seen.Add(line))
                    {
                        lease.HasHint = true;
                        lease.Parts.Add(new VisualPart { Native = line, Hint = true });
                    }
                }
            }
            VisualOwners[__instance] = lease;
        }
    }

    private static MaterialPropertyBlock VisualPropertyScratch;
    private static void ApplyVisualPart(VisualPart part, VisualValue live, VisualValue baseline, float? lineAlpha = null)
    {
        var native = part.Native;
        if (native == null || !native.enabled || !native.gameObject.activeInHierarchy) return;
        var nativeSprite = native.sprite;
        if (nativeSprite == null) return;
        var progress = IsTouchProgressMaterial(native);
        var color = part.AlphaOnly ? null : progress ? live.Color : live.Color ?? baseline.Color;
        var alpha = lineAlpha ?? (progress ? live.Alpha : live.Alpha ?? baseline.Alpha);
        var x = part.Hint ? null : live.X ?? baseline.X; var y = part.Hint ? null : live.Y ?? baseline.Y;
        float angle = part.Hint ? 0 : live.Angle ?? 0;
        if (!color.HasValue && !alpha.HasValue && !x.HasValue && angle == 0 && part.Skin == null) return;
        if (!VisualOverlays.TryGetValue(native, out var overlay) || overlay.Render == null)
        {
            // Unity 2018 breaks equal sort keys by renderer registration order.
            // Reserve the slot even on the first transparent frame so overlapping
            // slide arrows keep their original ordering when they reappear.
            var obj = new GameObject("AquaMai Note Visual");
            obj.layer = native.gameObject.layer;
            obj.transform.SetParent(native.transform, false);
            overlay = new VisualOverlay { Native = native, Render = obj.AddComponent<SpriteRenderer>() };
            VisualOverlays[native] = overlay;
            VisualOverlayRenderers.Add(overlay.Render);
        }
        if (overlay.Applied) return;
        var render = overlay.Render;
        var nativeMaterial = native.sharedMaterial;
        // Keep the renderer registered in the same order on this Unity version.
        // Our tint shader outputs transparent black at zero opacity with ZWrite
        // Off. A repeated transparent frame can reuse its material and sprite.
        bool zero = alpha == 0 && !progress && !part.Hint && !part.AlphaOnly &&
            part.Skin == null && !part.Mine && !native.HasPropertyBlock();
        if (zero && overlay.TransparentSprite == nativeSprite && overlay.TransparentMaterial == nativeMaterial)
        {
            overlay.SyncGeometry(native, part.HoldBody, x ?? 1, y ?? 1, angle);
            overlay.ShowOverlay();
            return;
        }
        overlay.TransparentSprite = null;
        overlay.TransparentMaterial = null;
        var source = part.Mine && color.HasValue ? GetMineColorSprite(nativeSprite) : nativeSprite;
        if (part.Skin != null) source = part.Skin.Assets.Create(part.Skin.Path,source) ?? source;
        render.sprite = source;
        render.sharedMaterial = nativeMaterial;
        if (native.HasPropertyBlock())
        {
            var props = VisualPropertyScratch ??= new MaterialPropertyBlock();
            native.GetPropertyBlock(props);
            render.SetPropertyBlock(props);
        }
        else if (render.HasPropertyBlock()) render.SetPropertyBlock(null);
        if (progress) ApplyTouchProgressLiveVisual(render, live);
        var gpuTint = part.Hint
            ? color.HasValue && TryTintEachGuide(render, source, native, color.Value, alpha)
            : !part.AlphaOnly && !progress && (color.HasValue || alpha.HasValue) &&
                ApplyNoteTintMaterial(render, source, native.color, color, alpha, nativeMaterial, tintWeight: live.TintWeight);
        if (zero && gpuTint && render.sharedMaterial == NoteTintMaterial)
        {
            overlay.TransparentSprite = nativeSprite;
            overlay.TransparentMaterial = nativeMaterial;
        }
        if (!progress && !gpuTint && color.HasValue)
            render.sprite = part.Hint ? GetLimitedGuideTint(source, color.Value, native.color) : GetVisualTintSprite(source, color.Value, native.color);
        var tinted = color.HasValue && render.sprite != nativeSprite;
        overlay.SyncGeometry(native, part.HoldBody, x ?? 1, y ?? 1, angle);
        var c = native.color;
        render.color = progress || gpuTint ? c : tinted ? new Color(1, 1, 1, c.a * (alpha ?? 1)) : new Color(c.r, c.g, c.b, c.a * (alpha ?? 1));
        overlay.ShowOverlay();
        // Only the additional renderer's geometry scales. Native parents, arrow
        // positions, sibling input queues and the physical slide sensors stay native.
    }

    [HarmonyPrefix, HarmonyPriority(Priority.First), HarmonyPatch(typeof(GameCtrl), "UpdateNotes")]
    public static void BeforeVisualFrame(GameCtrl __instance)
    {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

        PlayerVisualFrames[__instance.MonitorIndex].Begin();
    }
    [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyPatch(typeof(GameCtrl), "UpdateNotes")]
    public static void AfterVisualFrame(GameCtrl __instance)
    {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

        var frame = PlayerVisualFrames[__instance.MonitorIndex];
        var outer = paintingFrame;
        paintingFrame = frame;
        try
        {
            var reader = NotesManager.Instance(__instance.MonitorIndex).getReader();
            VisualTimelines.TryGetValue(reader, out var timeline);
            float songTime = NotesManager.GetCurrentMsec();
            ApplyReserveVisuals(__instance.MonitorIndex, reader, timeline);
            // Preserve snapshot semantics while reusing storage across frames. In
            // particular, removing ended notes must not invalidate the enumeration.
            foreach (var pair in VisualOwners) VisualFrameOwners.Add(pair);
            foreach (var pair in VisualFrameOwners)
            {
                var lease = pair.Value;
                if (lease.Monitor != __instance.MonitorIndex) continue;
                if (pair.Key == null || !pair.Key.gameObject.activeInHierarchy ||
                    (pair.Key is NoteBase note ? VisualNoteEnded(note) : VisualSlideEnded((SlideRoot)pair.Key)))
                { RestoreVisualLease(pair.Key); VisualOwners.Remove(pair.Key); continue; }
                var payload = lease.Payload;
                var live = ResetVisualValue(lease.Live); var guide = ResetVisualValue(lease.Guide);
                if (timeline != null && timeline.Streams.TryGetValue(payload.Stream, out var changes))
                {
                    VisualState.Resolve(changes, songTime, payload.Note, null, live);
                    if (payload.Note.Family == "slide") VisualState.Resolve(changes, songTime, payload.Note, "slidestar", guide);
                }
                float? lineAlpha = null;
                if (lease.Animation != null)
                {
                    double now = songTime - payload.ClockOffset;
                    if (lease.HasHint) lineAlpha = lease.Animation.TapLineAlpha(payload.Note.ExactHeadMsec ?? now, now, lease.Birth);
                    lease.Animation.Apply(payload.Note,payload.Note.Family,now,lease.Birth,live);
                    if (payload.Note.Family == "slide") lease.Animation.Apply(payload.Note,"slidestar",now,lease.Birth,guide);
                }
                foreach (var part in lease.Parts)
                {
                    if (part.Hint && (part.Native == null || !part.Native.transform.IsChildOf(pair.Key.transform))) continue;
                    ApplyVisualPart(part, part.Guide ? guide : live, part.Guide ? payload.Note.Guide : payload.Note.Base, part.Hint ? lineAlpha : null);
                }
            }
        }
        finally
        {
            VisualFrameOwners.Clear();
            frame.End();
            paintingFrame = outer;
        }
    }

    private static VisualValue ResetVisualValue(VisualValue value)
    {
        value.Color = null; value.X = null; value.Y = null; value.Alpha = null; value.Angle = null; value.TintWeight = 1;
        return value;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(GameCtrl), "ForceNoteCollect")]
    public static void CollectVisualNotes(GameCtrl __instance)
    {
        PlayerVisualFrames[__instance.MonitorIndex].Clear();
        RestoreReserveVisuals(__instance.MonitorIndex);
        foreach (var owner in ReserveVisuals.Where(p => p.Value.Monitor == __instance.MonitorIndex).Select(p => p.Key).ToArray()) ReserveVisuals.Remove(owner);
        foreach (var pair in VisualOwners.Where(p => p.Value.Monitor == __instance.MonitorIndex).ToArray())
        { RestoreVisualLease(pair.Key); VisualOwners.Remove(pair.Key); }
        if (VisualOwners.Count == 0) ClearVisualTintCache();
    }
}
