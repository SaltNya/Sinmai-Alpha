using System.Collections.Generic;
using HarmonyLib;
using Manager;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    [HarmonyPatch(typeof(NotesReader), "calcSlide")]
    public static class ConnectedSlideSafetyPatch
    {
        [HarmonyPostfix]
        public static void Postfix(NotesReader __instance)
        {
            var state = RuntimeCharts.Reader(__instance);
            if (!state.Enabled) return;
            var notes = __instance.GetNoteList();
            var authored = state.DirectSlideConnections;
            if (authored == null && !HasInvalidConnection(notes)) return;

            // calcSlide can pre-judge a scoring root and copy a different star into its parent.
            // Only slide-to-slide edges belong to this pass. Keep the original star fan-out
            // and the separate each/touch groups that calcEach already built.
            foreach (var note in notes)
            {
                if (!note.type.isAllSlide()) continue;
                note.child.Clear();
                note.parent = null;
                note.isUsed = note.isJudged = note.type.isConnectSlide();
            }
            foreach (var star in notes)
                if (star.type.isStar())
                    foreach (var child in star.child)
                        if (child.type.isSlide()) child.parent = star;

            if (authored != null)
            {
                foreach (var (from, to) in authored) Connect(notes[from], notes[to]);
                return;
            }

            // MA2 has no chain ID. Only explicit CN records can continue an earlier
            // slide. Consume each once, retaining native file order for coincident entries.
            var continuations = new Dictionary<(int Grid, int Lane, bool Fake), Queue<int>>();
            for (int i = 0; i < notes.Count; i++)
            {
                var note = notes[i];
                if (!note.type.isConnectSlide()) continue;
                var key = (note.time.grid, note.startButtonPos, IsFakeNote(note));
                if (!continuations.TryGetValue(key, out var queue)) continuations.Add(key, queue = new Queue<int>());
                queue.Enqueue(i);
            }
            for (int i = 0; i < notes.Count; i++)
            {
                var note = notes[i];
                if (!note.type.isAllSlide()) continue;
                var key = (note.end.grid, note.slideData.targetNote, IsFakeNote(note));
                if (!continuations.TryGetValue(key, out var queue)) continue;
                while (queue.Count != 0 && queue.Peek() <= i) queue.Dequeue();
                if (queue.Count != 0) Connect(note, notes[queue.Dequeue()]);
            }
        }

        private static bool HasInvalidConnection(List<NoteData> notes)
        {
            var claimed = new HashSet<NoteData>();
            foreach (var note in notes)
            {
                if (!note.type.isAllSlide()) continue;
                foreach (var child in note.child)
                    if (!child.type.isConnectSlide() || ReferenceEquals(note, child) ||
                        !claimed.Add(child) || IsFakeNote(note) != IsFakeNote(child)) return true;
            }
            return false;
        }

        private static void Connect(NoteData previous, NoteData continuation)
        {
            previous.child.Add(continuation);
            continuation.parent = previous.parent;
        }
    }
}
