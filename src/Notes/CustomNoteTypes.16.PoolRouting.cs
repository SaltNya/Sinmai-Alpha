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

// 对象池访问器、池选择和 RegistNote 接入。
public partial class CustomNoteTypes
{

    // 原版 CreateNotePool 会给池对象设置 ParentTransform（EndNote 回收时用它做父级）。
    private static void TrySetParentTransform(Component note, Transform parent)
    {
        var prop = note.GetType().GetProperty("ParentTransform");
        if (prop != null && prop.CanWrite)
        {
            prop.SetValue(note, parent);
            return;
        }

        var field = note.GetType().GetField("<ParentTransform>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        field?.SetValue(note, parent);
    }

    // 地雷 Note 取池：当前 RegistNote 需要该字段时返回地雷池/绝赞池，否则返回原版池。
    private static List<T> RoutedPool<T>(GameCtrl instance, List<T> native, string fieldName)
    {
        var route = PoolRoutes.For(instance);
        if (route != null && route.Fields.Contains(fieldName))
        {
            var owners = route.Kind switch
            {
                CustomNoteKind.Mine or CustomNoteKind.MineTouchBreak => MinePools,
                CustomNoteKind.TouchBreak => TouchBreakPools,
                CustomNoteKind.TouchStar or CustomNoteKind.TouchBreakStar => TouchStarPools,
                CustomNoteKind.MineTouchStar => MineTouchStarPools,
                _ => null
            };
            if (owners != null && owners.TryGetValue(instance, out var pools) && pools.TryGetValue(fieldName, out var pool)) return (List<T>)pool;
        }
        return native;
    }

    // note 类型（重定向后的基础类型）-> 该类型注册时读取的池字段。
    private static HashSet<string> GetMineFieldsForNoteType(NotesTypeID.Def type)
    {
        switch (type)
        {
            case NotesTypeID.Def.Tap:
            case NotesTypeID.Def.ExTap:
                return new HashSet<string> { "_tapObjectList" };
            case NotesTypeID.Def.Hold:
            case NotesTypeID.Def.ExHold:
                return new HashSet<string> { "_holdObjectList" };
            case NotesTypeID.Def.BreakHold:
            case NotesTypeID.Def.ExBreakHold:
                return new HashSet<string> { "_breakHoldObjectList" };
            case NotesTypeID.Def.Star:
            case NotesTypeID.Def.ExStar:
                return new HashSet<string> { "_starObjectList" };
            case NotesTypeID.Def.BreakStar:
            case NotesTypeID.Def.ExBreakStar:
                return new HashSet<string> { "_breakStarObjectList" };
            case NotesTypeID.Def.Break:
            case NotesTypeID.Def.ExBreakTap:
                return new HashSet<string> { "_breakObjectList" };
            case NotesTypeID.Def.Slide:
            case NotesTypeID.Def.BreakSlide:
            case NotesTypeID.Def.ExSlide:
            case NotesTypeID.Def.ExBreakSlide:
            case NotesTypeID.Def.ConnectSlide:
                return new HashSet<string> { "_slideObjectList", "_fanSlideObjectList", "_arrowObjectList", "_breakArrowObjectList" };
            case NotesTypeID.Def.TouchTap:
                return new HashSet<string> { "_touchBObjectList", "_touchCTapObjectList" };
            case NotesTypeID.Def.TouchHold:
                return new HashSet<string> { "_touchBHoldObjectList", "_touchCHoldObjectList" };
            default:
                return new HashSet<string>();
        }
    }

    [HarmonyTranspiler]
    [HarmonyPatch(typeof(GameCtrl), "RegistNote")]
    public static IEnumerable<CodeInstruction> RegistNoteTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var inst in instructions)
        {
            if (inst.opcode == OpCodes.Ldfld && inst.operand is FieldInfo field &&
                (field.Name == "_guideObjectList" || Array.IndexOf(MinePoolFieldNames, field.Name) >= 0))
            {
                // Keep the original field read. Stock pools do not need reflection.
                var owner = new CodeInstruction(OpCodes.Dup);
                owner.labels.AddRange(inst.labels); inst.labels.Clear();
                owner.blocks.AddRange(inst.blocks); inst.blocks.Clear();
                yield return owner;
                yield return inst;
                if (field.Name == "_guideObjectList")
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CustomNoteTypes), nameof(EnsureRingGuide)));
                else
                {
                    yield return new CodeInstruction(OpCodes.Ldstr, field.Name);
                    var getter = AccessTools.DeclaredMethod(typeof(CustomNoteTypes), nameof(RoutedPool))
                        .MakeGenericMethod(field.FieldType.GetGenericArguments());
                    yield return new CodeInstruction(OpCodes.Call, getter);
                }
                continue;
            }
            yield return inst;
        }
    }

    private sealed class PoolRoute
    {
        internal GameCtrl Controller;
        internal NoteData Note;
        internal bool ArrowsPrepared;
        internal CustomNoteKind Kind;
        internal HashSet<string> Fields;
    }
    private static readonly OwnerCallScope<PoolRoute> PoolRoutes = new();

    [HarmonyPrefix, HarmonyPriority(Priority.First + 50)]
    [HarmonyPatch(typeof(GameCtrl), "RegistNote")]
    public static void RegistNotePrefix(GameCtrl __instance, NoteData note, out object __state)
    {
        // Enter even for stock charts: a nested call must mask its caller's route.
        PoolRoute route = null;
        if (FeaturesEnabled(__instance) && note != null)
        {
            var kind = GetNoteKind(note);
            if (kind != CustomNoteKind.None)
                route = new PoolRoute { Controller = __instance, Note = note, Kind = kind, Fields = GetMineFieldsForNoteType(note.type.getEnum()) };
        }
        __state = PoolRoutes.Enter(__instance, route);
    }

    [HarmonyFinalizer, HarmonyPriority(Priority.Last - 50)]
    [HarmonyPatch(typeof(GameCtrl), "RegistNote")]
    public static void RegistNoteFinalizer(object __state) => PoolRoutes.Exit(__state);
}
