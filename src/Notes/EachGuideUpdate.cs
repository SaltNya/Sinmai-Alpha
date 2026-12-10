using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using Manager;
using Monitor;
using Monitor.Game;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    // Native UpdateNotes checks all notes once for each active Each guide.
    // In dense Alpha charts, collect judged groups after native judgments and
    // reuse the result for the remaining guides in this invocation.
    private static int UpdateEachGuide(NoteGuide guide, NoteDataList notes, ref HashSet<int> judged)
    {
        var index = guide.EachIndex;
        var state = RuntimeCharts.Current;
        if (index == -1 || !state.Enabled) return index;
        if (judged == null)
        {
            judged = state.JudgedEachGroups;
            judged.Clear();
            foreach (var note in notes) if (note.isJudged) judged.Add(note.indexEach);
        }
        if (judged.Contains(index)) guide.HideEachGuide();
        return -1;
    }

    [HarmonyTranspiler, HarmonyPatch(typeof(GameCtrl), "UpdateNotes")]
    public static IEnumerable<CodeInstruction> EachGuideUpdate(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var getIndex = AccessTools.PropertyGetter(typeof(NoteGuide), nameof(NoteGuide.EachIndex));
        var getNotes = AccessTools.Method(typeof(NotesReader), nameof(NotesReader.GetNoteList));
        var read = code.FindIndex(i => i.Calls(getNotes));
        var gate = code.FindIndex(i => i.Calls(getIndex));
        // Match "index == -1" and use the same note list as the native loop.
        if (read >= 0 && read + 1 < code.Count && code[read + 1].IsStloc() && gate >= 2 && gate + 2 < code.Count &&
            code[gate - 2].opcode == OpCodes.Ldc_I4_M1 && (code[gate + 1].opcode == OpCodes.Beq || code[gate + 1].opcode == OpCodes.Beq_S) &&
            code[gate + 2].IsLdloc())
        {
            var local = generator.DeclareLocal(typeof(HashSet<int>));
            var notes = new CodeInstruction(code[gate + 2].opcode, code[gate + 2].operand);
            notes.MoveLabelsFrom(code[gate]); notes.MoveBlocksFrom(code[gate]);
            code[gate] = notes;
            code.InsertRange(gate + 1, new[] { new CodeInstruction(OpCodes.Ldloca, local),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CustomNoteTypes), nameof(UpdateEachGuide))) });
        }
        return code;
    }
}
