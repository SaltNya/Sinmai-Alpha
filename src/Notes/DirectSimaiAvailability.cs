using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Manager;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    [HarmonyPatch]
    public static class DirectSimaiAvailability
    {
        public static IEnumerable<MethodBase> TargetMethods() => typeof(DLMusicScoreManager).GetMethods()
            .Where(method => method.Name == nameof(DLMusicScoreManager.ExistsMusicScore));

        // Preserve the game's download fallback, party handling and unlock checks. Only the local score lookup changes.
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            instructions.MethodReplacer(AccessTools.Method(typeof(File), nameof(File.Exists)),
                AccessTools.Method(typeof(DirectSimaiAvailability), nameof(LocalScoreExists)));

        private static bool LocalScoreExists(string path) => DirectSimaiSource.IsSlot(path) && !ChartFeatureGate.IsA000(path)
            ? DirectSimaiSource.Exists(path) : File.Exists(path);
    }
}
