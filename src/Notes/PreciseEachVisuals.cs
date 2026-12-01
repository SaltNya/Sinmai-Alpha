using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Manager;
using Monitor;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    // calcEach groups by integral chart ticks. For renderers only, split a
    // colliding tick back into its distinct authored onsets. Keep native links
    // for gameplay, and keep ordinary charts on their original display path.
    [HarmonyPostfix, HarmonyPatch(typeof(NotesReader), "calcEach")]
    public static void FindRoundedEachGroups(NotesReader __instance)
    {
        if (!FeaturesEnabled(__instance)) return;
        var heads = __instance.GetNoteList().Where(n => n.isEach && !n.type.isAllSlide());
        foreach (var tick in heads.GroupBy(n => n.time.grid))
        {
            var groups = tick.ToLookup(n => VisualNotes.TryGetValue(n, out var p) ? p.Note.ExactHeadMsec : null);
            if (groups.Count < 2 || groups.Contains(null)) continue;
            foreach (var onset in groups)
            {
                var first = onset.First();
                bool single = onset.Count() == 1;
                var angle = 0;
                foreach (var n in onset)
                {
                    VisualNotes.TryGetValue(n, out var p);
                    p.RoundedSingle = single && !p.Note.Each;
                    p.RoundedGuideAngle = 0;
                    if (n.type.isTouch() || first.type.isTouch()) continue;
                    int steps = (n.startButtonPos - first.startButtonPos + 8) % 8;
                    int candidate = 45 * (steps > 4 ? steps - 8 : steps);
                    if (System.Math.Abs(candidate) > System.Math.Abs(angle)) angle = candidate;
                }
                if (VisualNotes.TryGetValue(first, out var firstPayload)) firstPayload.RoundedGuideAngle = angle;
            }
        }
    }

    private static bool DisplayEach(NoteData note) =>
        note.isEach && !(VisualNotes.TryGetValue(note, out var payload) && payload.RoundedSingle);

    [HarmonyPrefix, HarmonyPatch(typeof(NoteBase), "GetEachAngle")]
    public static bool PreciseGuideAngle(NoteData note, ref int __result)
    {
        if (!VisualNotes.TryGetValue(note, out var p) || !p.RoundedGuideAngle.HasValue) return true;
        __result = p.RoundedGuideAngle.Value;
        return false;
    }

    [HarmonyPatch]
    public static class PreciseEachSkinPatch
    {
        public static IEnumerable<MethodBase> TargetMethods() =>
            new[] { typeof(NoteBase), typeof(StarNote), typeof(TouchNoteB) }.Select(t => AccessTools.DeclaredMethod(t, "Initialize", new[] { typeof(NoteData) }));

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var field = AccessTools.Field(typeof(NoteData), nameof(NoteData.isEach));
            var getter = AccessTools.Method(typeof(CustomNoteTypes), nameof(DisplayEach));
            foreach (var instruction in instructions)
            {
                if (instruction.LoadsField(field))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = getter;
                }
                yield return instruction;
            }
        }
    }
}
