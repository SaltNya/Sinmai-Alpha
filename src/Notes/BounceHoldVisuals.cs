using System;
using DB;
using HarmonyLib;
using MAI2.Util;
using Manager;
using Monitor;
using UnityEngine;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    // Native Execute may update scale independently of position; write both after it.
    private static bool TryBouncePresentation(NoteBase owner)
    {
        if (owner == null || owner.IsEnd()) return false;
        var index = owner.GetNoteIndex();
        if (!BounceDurationByNoteIndex.TryGetValue(index, out var bounce) || bounce <= 0) return false;
        var fields = Traverse.Create(owner);
        var noteObject = (GameObject)RingNoteObject.GetValue(owner);
        if (noteObject == null) return false;
        var appear = (float)FAppearMsec.GetValue(owner);
        bool isHold = owner is HoldNote || owner is BreakHoldNote;
        var tailTime = isHold ? (float)FTailMsec.GetValue(owner) : appear;
        var now = NotesManager.GetCurrentMsec();
        var type = SvTypeByNoteIndex.TryGetValue(index, out var noteType) ? noteType : isHold ? "hold" : "tap";
        var settings = RingSettings(index, appear, type);
        var hs = HsMultByNoteIndex.TryGetValue(index, out var multiplier) ? multiplier : 1f;
        var duration = (float)FDefaultMsec.GetValue(owner);
        var speed = (ReferenceMotionByNoteIndex.Contains(index) ? RingViewSpeed(duration) * .001f : SpawnRadiusSpan / Math.Max(duration, .001f)) * hs;
        var headScroll = SvScrollPosByNoteIndex.TryGetValue(index, out var exactHead) ? exactHead : GetNoteScroll(index, appear);
        var tailScroll = SvTailScrollPosByNoteIndex.TryGetValue(index, out var exactTail) ? exactTail : GetNoteScroll(index, tailTime);
        var currentScroll = GetNoteScroll(index, now);
        var pathDirection = Math.Abs(settings.Destroy - settings.Spawn) < .000001f ? 1f : Math.Sign(settings.Destroy - settings.Spawn);
        var beforeJudge = now < appear;
        float headRadius, tailRadius; bool tailVisible;
        if (beforeJudge)
        {
            var (takeoff, direction) = BounceWindow(index, appear, headScroll, bounce, hs);
            var progress = 1f + direction * hs * (currentScroll - headScroll) / (bounce * 1000f);
            var visible = now >= takeoff && (settings.Once || progress >= -.000001f);
            SetBounceAlpha(fields, visible ? 1f : 0f);
            SetBounceChildrenActive(fields, visible);
            SetBounceGuideActive(fields, visible);
            if (!visible)
            {
                var hiddenTail = isHold ? fields.Field("EndPointObj").GetValue<GameObject>() : null;
                if (hiddenTail != null) hiddenTail.SetActive(false);
                return true;
            }
            var fromApex = 2f * progress - 1f;
            var excursion = (settings.Destroy - settings.Spawn) * (1f - fromApex * fromApex);
            headRadius = direction < 0 ? settings.Destroy + excursion : settings.Destroy - excursion;
            if (!isHold)
            {
                var pos = noteObject.transform.localPosition;
                pos.y = RingNativeY(owner, headRadius);
                noteObject.transform.localPosition = pos;
                var size = Singleton<GamePlayManager>.Instance.GetGameScore(owner.MonitorId).UserOption.NoteSize.GetValue();
                noteObject.transform.localScale = new Vector3(size, size, 1);
                var tapGuide = (NoteGuide)RingGuide.GetValue(owner);
                if (tapGuide != null)
                {
                    var scale = Math.Abs(headRadius) / SpawnJudgeLine;
                    tapGuide.gameObject.SetActive(Math.Abs(headRadius) > .001f);
                    tapGuide.transform.localScale = new Vector3(scale, scale, 1);
                    tapGuide.transform.localRotation = headRadius < 0 ? Quaternion.Euler(0, 0, 180) : Quaternion.identity;
                    tapGuide.SetAlpha(1);
                }
                return true;
            }
            var fullLength = pathDirection * speed * (tailScroll - headScroll);
            var length = Math.Sign(fullLength) * Math.Min(Math.Abs(fullLength), Math.Abs(settings.Destroy - settings.Spawn));
            tailRadius = headRadius - length;
            tailVisible = Math.Abs(length) > .001f;
        }
        else
        {
            SetBounceAlpha(fields, 1f);
            SetBounceChildrenActive(fields, true);
            SetBounceGuideActive(fields, true);
            if (!isHold)
            {
                if (owner is ISelfJudgingMineNote)
                {
                    noteObject.transform.localScale = Vector3.zero;
                    SetBounceGuideActive(fields, false);
                    return true;
                }
                var tapGuide = (NoteGuide)RingGuide.GetValue(owner);
                if (tapGuide != null) tapGuide.transform.localRotation = Quaternion.identity;
                return false;
            }
            if (TryRingPresentation(owner, false, out _)) return false;
            // At the head's original judge time, resume normal tail descent.
            // The tail has its own SV scroll target and original release time.
            headRadius = settings.Destroy;
            var tail = ScrollVisualTiming.Ring(tailScroll, currentScroll, speed, settings.Spawn, settings.Destroy,
                settings.Once && RingEverCrossed(owner, true, tailScroll, speed, settings, now));
            tailRadius = tail.Radius;
            tailVisible = tail.Running;
        }
        var headY = RingNativeY(owner, headRadius);
        var tailY = RingNativeY(owner, tailRadius);
        var hasBody = now < tailTime;
        var position = noteObject.transform.localPosition;
        position.y = hasBody ? (headY + tailY) * .5f : headY;
        noteObject.transform.localPosition = position;
        var nativeSize = Singleton<GamePlayManager>.Instance.GetGameScore(owner.MonitorId).UserOption.NoteSize.GetValue();
        var orientation = hasBody && headY < tailY ? -1f : 1f;
        noteObject.transform.localScale = new Vector3(nativeSize, orientation, 0);
        var sprite = (SpriteRenderer)RingSprite.GetValue(owner);
        sprite.size = new Vector2(sprite.size.x, (hasBody ? Math.Abs(headY - tailY) : 0) + 140f);
        var ex = (SpriteRenderer)RingExSprite.GetValue(owner);
        if (ex != null) ex.size = sprite.size;
        var effect = fields.Field("EffectSprite").GetValue<SpriteRenderer>();
        if (effect != null) effect.size = sprite.size;
        SyncBreakHoldGlow(owner, sprite);
        var tailObject = fields.Field("EndPointObj").GetValue<GameObject>();
        if (tailObject != null)
        {
            tailObject.SetActive(hasBody && tailVisible);
            var tailPosition = tailObject.transform.localPosition;
            tailPosition.y = tailY; tailObject.transform.localPosition = tailPosition;
            tailObject.transform.localScale = Vector3.one;
        }
        var guide = (NoteGuide)RingGuide.GetValue(owner);
        if (guide != null)
        {
            var scale = Math.Abs(headRadius / SpawnJudgeLine);
            guide.transform.localScale = new Vector3(scale, scale, 1);
            guide.SetAlpha(1);
        }
        return true;
    }

    private static (float Start, float Direction) BounceWindow(int index, float appear, float headScroll, float bounce, float hs)
    {
        var windows = RuntimeCharts.Current.BounceWindows;
        if (windows.TryGetValue(index, out var cached)) return cached;
        SvTypeByNoteIndex.TryGetValue(index, out var type);
        var key = type != null && (SvCumCurves.ContainsKey(type) || IsStreamType(type)) ? type : "";
        SvCumCurves.TryGetValue(key, out var curve);
        if (IgnoreSvByNoteIndex.Contains(index)) curve = null;
        var direction = hs < 0 ? -1f : 1f;
        if (curve != null && hs != 0)
            for (int i = curve.Count - 1; i >= 0; i--)
            {
                if (curve[i].Msec > appear || Math.Abs(curve[i].Mult) <= .000001f) continue;
                direction = Math.Sign(hs * curve[i].Mult);
                break;
            }
        float start = appear;
        if (Math.Abs(hs) > .000001f)
        {
            var effectiveHs = hs * direction;
            var target = headScroll - bounce * 1000f / effectiveHs;
            if (curve == null || curve.Count == 0)
                start = Math.Max(0, target);
            else
                for (int i = 0; i < curve.Count && curve[i].Msec <= appear; i++)
                {
                    var point = curve[i];
                    if ((point.Cum - target) * effectiveHs >= 0) { start = point.Msec; break; }
                    var end = i + 1 == curve.Count ? appear : Math.Min(appear, curve[i + 1].Msec);
                    if (point.Mult == 0) continue;
                    var crossing = point.Msec + (target - point.Cum) / point.Mult;
                    if (crossing >= point.Msec && crossing <= end) { start = crossing; break; }
                }
        }
        return windows[index] = (start, direction);
    }

    private static float BounceActivationLead(float lead, NoteData note)
    {
        if (note == null || !BounceDurationByNoteIndex.TryGetValue(note.indexNote, out var bounce) || bounce <= 0) return lead;
        var index = note.indexNote;
        var hs = HsMultByNoteIndex.TryGetValue(index, out var multiplier) ? multiplier : 1f;
        var head = SvScrollPosByNoteIndex.TryGetValue(index, out var exact) ? exact : GetNoteScroll(index, note.time.msec);
        var window = BounceWindow(index, note.time.msec, head, bounce, hs);
        return Math.Max(lead, note.time.msec - window.Start + 16f);
    }
}
