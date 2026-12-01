using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using SinmaiAlpha.Hosting;
using DB;
using HarmonyLib;
using MAI2.Util;
using Manager;
using MelonLoader;
using Monitor;
using Monitor.Game;
using Process;
using UnityEngine;
using SinmaiAlpha.Notes.Libs;

namespace SinmaiAlpha.Notes;

// 弹跳轨迹、可见性和附属特效同步。
public partial class CustomNoteTypes
{
    /// <summary>光效/绝赞挂到 NoteObj 下（保持世界位置），随音符弹跳移动（音符的一部分，
    /// 圆形/星形光效旋转无碍）。音符回池复用 Initialize 时层级由原版重新设置。
    /// 外框（NoteGuide 弧形）不挂载——见 bounce 分支的 delta 位移方案。</summary>
    private static void ReparentBounceEffects(Traverse tr)
    {
        try
        {
            var noteObj = tr.Field("NoteObj").GetValue<GameObject>();
            if (noteObj == null) return;
            var noteTrans = noteObj.transform;
            var eff = tr.Field("EffectSprite").GetValue<SpriteRenderer>();
            if (eff != null && eff.transform.parent != noteTrans)
            {
                eff.transform.SetParent(noteTrans, true);
            }
        }
        catch
        {
        }

        try
        {
            var noteObj = tr.Field("NoteObj").GetValue<GameObject>();
            if (noteObj == null) return;
            var noteTrans = noteObj.transform;
            var exObj = tr.Field("ExObj").GetValue<GameObject>();
            if (exObj != null && exObj.transform.parent != noteTrans)
            {
                exObj.transform.SetParent(noteTrans, true);
            }
        }
        catch
        {
        }
    }

    private static void SetBounceAlpha(Traverse tr, float alpha)
    {
        var sr = tr.Field("SpriteRender").GetValue<SpriteRenderer>();
        if (sr != null)
        {
            var c = sr.color;
            c.a = alpha;
            sr.color = c;
        }

        var srEx = tr.Field("SpriteRenderEx").GetValue<SpriteRenderer>();
        if (srEx != null)
        {
            var c = srEx.color;
            c.a = alpha;
            srEx.color = c;
        }
    }

    /// <summary>外框（NoteGuide 判定提示线）的显示开关。弹跳窗口前隐藏（note 弹出前外框不可见），
    /// 弹跳窗口内显示并跟随缩放。SetActive 不会被原版每帧覆盖（原版 SetAlpha 仍执行，恢复后正常）。</summary>
    private static void SetBounceGuideActive(Traverse tr, bool active)
    {
        try
        {
            var guide = tr.Field("GuideObj").GetValue<NoteGuide>();
            if (guide != null)
            {
                guide.gameObject.SetActive(active);
            }
        }
        catch
        {
        }
    }

    /// <summary>光效（Break 脉冲）的显示开关（SetActive）。它的颜色每帧被原版
    /// GetNoteYPosition 重设，用颜色隐藏无效（且会破坏脉冲观感），只能开关 active。
    /// 外框（NoteGuide）不隐藏——原版淡入，无闪现问题。</summary>
    private static void SetBounceChildrenActive(Traverse tr, bool active)
    {
        try
        {
            var eff = tr.Field("EffectSprite").GetValue<SpriteRenderer>();
            if (eff != null)
            {
                eff.gameObject.SetActive(active);
            }
        }
        catch
        {
        }
    }

    /// <summary>弹跳音符激活瞬间（base Initialize）隐藏光效并把光效挂到 NoteObj 下
    /// ——否则激活帧光效会在生成点闪现一瞬。音符贴图的最终隐藏由各子类 Initialize 后置
    /// 完成（子类会重设颜色覆盖 alpha），外框不隐藏（原版淡入）。</summary>
    [HarmonyPostfix]
    [HarmonyPatch(typeof(NoteBase), "Initialize")]
    public static void BounceHideOnInit(NoteBase __instance)
    {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

        if (BounceDurationByNoteIndex.Count == 0 || __instance == null) return;
        if (__instance is TouchHoldC || __instance is TouchNoteB) return;
        try
        {
            var tr = Traverse.Create(__instance);
            var index = tr.Field("NoteIndex").GetValue<int>();
            float bounce;
            if (!BounceDurationByNoteIndex.TryGetValue(index, out bounce) || bounce <= 0f) return;
            SetBounceChildrenActive(tr, false);
            SetBounceAlpha(tr, 0f);
            ReparentBounceEffects(tr);
        }
        catch
        {
        }
    }

    /// <summary>注册流程内、渲染前把音符贴图 alpha 最终归零（子类 Initialize 会把颜色重置回 1，
    /// 而 UpdateCtrl 注册在 UpdateNotes 之后——不在注册流程内隐藏就会闪一帧）。</summary>
    private static void BounceHideVisualFinal(NoteBase note)
    {
        if (BounceDurationByNoteIndex.Count == 0 || note == null) return;
        try
        {
            var tr = Traverse.Create(note);
            var index = tr.Field("NoteIndex").GetValue<int>();
            float bounce;
            if (!BounceDurationByNoteIndex.TryGetValue(index, out bounce) || bounce <= 0f) return;
            SetBounceAlpha(tr, 0f);
        }
        catch
        {
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(TapNote), "Initialize")]
    public static void BounceHideTapInit(TapNote __instance)
    {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

        BounceHideVisualFinal(__instance);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(BreakNote), "Initialize")]
    public static void BounceHideBreakInit(BreakNote __instance)
    {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

        BounceHideVisualFinal(__instance);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(HoldNote), "Initialize")]
    public static void BounceHideHoldInit(HoldNote __instance)
    {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

        BounceHideVisualFinal(__instance);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(BreakHoldNote), "Initialize")]
    public static void BounceHideBreakHoldInit(BreakHoldNote __instance)
    {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

        BounceHideVisualFinal(__instance);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(StarNote), "Initialize")]
    public static void BounceHideStarInit(StarNote __instance)
    {
        if (!(CustomNoteTypes.FeaturesEnabled(__instance))) {  return; }

        BounceHideVisualFinal(__instance);
    }
}
