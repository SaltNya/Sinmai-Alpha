using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using SinmaiAlpha.ChartVisuals;
using SinmaiAlpha.Notes.Libs;
using DB;
using HarmonyLib;
using MAI2.Util;
using Manager;
using MelonLoader;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    private sealed class NoiseChart
    {
        public readonly List<NoiseZoneEvent> Events = new();
        public readonly NoiseZoneTimeline Timeline = new();
    }
    private static readonly ConditionalWeakTable<NotesReader, NoiseChart> NoiseCharts = new();
    private static List<(int Bar, int Grid, string Text)> PendingNoiseZones => RuntimeCharts.Current.PendingNoiseZones;
    [HarmonyPatch(typeof(NotesRecord), "addRecord", new[] { typeof(string) })]
    public static class NoiseRecordPatch
    {
        [HarmonyPrefix]
        public static void Prefix(string str)
        {
        if (!(CustomNoteTypes.FeaturesEnabled())) {  return; }

            if (str == null) return;
            var p = str.Split('\t');
            if (p.Length == 4 && p[0] == "NZONE" &&
                int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var bar) &&
                int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out var grid))
                PendingNoiseZones.Add((bar, grid, p[3]));
        }
    }
    [HarmonyPatch]
    public static class NoiseReaderResetPatch
    {
        public static IEnumerable<MethodBase> TargetMethods() => typeof(NotesReader).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(m => m.Name == "loadMa2" || m.Name == "loadStr" || m.Name == "loadDLMusicScore");
        [HarmonyPrefix]
        public static void Prefix(NotesReader __instance)
        { NoisePlaybackStopped = false; ResetNoisePresentation(__instance); PendingNoiseZones.Clear(); NoiseCharts.Remove(__instance); }
    }
    [HarmonyPatch(typeof(NotesReader), "loadMa2Main")]
    public static class NoiseReaderBuildPatch
    {
        [HarmonyPostfix]
        public static void Postfix(NotesReader __instance, int ____playerID)
        {
            if (!FeaturesEnabled(__instance)) return;
            var records = PendingNoiseZones.Select(r => ((double)new NotesTime(r.Bar, r.Grid, __instance).msec, r.Text, ""));
            BuildNoiseChart(__instance, ____playerID, records, null);
        }
    }

    private static void BuildNoiseChart(NotesReader reader, int player, IEnumerable<(double Ms, string Text, string Stream)> records, VisualTimeline animation)
    {
        var chart = new NoiseChart();
        var option = Singleton<GamePlayManager>.Instance.GetGameScore(player).UserOption;
        var speed = GetNoisePlayerTapSpeed(option.GetNoteSpeed);
        foreach (var record in records)
        {
            if (!NoiseZoneSpec.TryDecode(record.Text, out var spec))
            { MelonLogger.Warning("[Noise Zone] Invalid composition record: " + record.Text); continue; }
            var zone = new NoiseZoneEvent(spec.Sensor, record.Ms / 1000, spec.Duration,
                spec.Controls == null ? NoiseWarningLead(speed, spec.Hs) : 240d / (option.GetTouchSpeed.IsValid() ? option.GetTouchSpeed.GetValue() : 850f) * 1.25, spec.Controls);
            if (animation != null && animation.Animation.TryGetValue(record.Stream, out var track))
                BindNoiseAnimation(zone, track, animation.ClockOffset);
            chart.Events.Add(zone);
        }
        chart.Timeline.Configure(chart.Events);
        NoiseCharts.Remove(reader); NoiseCharts.Add(reader, chart);
        if (chart.Events.Count > 0) MelonLogger.Msg("[Noise Zone] Loaded " + chart.Events.Count + " independent region events; no score notes added");
    }
    internal static bool IsNoiseAreaBlocked(int monitor, int nativeArea)
    {
        var sensor = NoiseZoneSpec.NativeSensor(nativeArea);
        if (sensor < 0 || monitor < 0 || monitor > 1) return false;
        var manager = NotesManager.Instance(monitor);
        var reader = manager?.getReader();
        return reader != null && NoiseCharts.TryGetValue(reader, out var chart) && chart.Events.Count != 0 &&
            FeaturesForMonitor(monitor) && manager.IsPlaying() && NoiseInputDisplayReady(monitor, reader) &&
            chart.Timeline.IsBlocked(sensor, NotesManager.GetCurrentMsec() / 1000d);
    }
    private static IEnumerable<MethodBase> NoiseInputs(System.Type argument)
        => typeof(InputManager).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(bool) &&
                (m.Name.StartsWith("InGameTouchPanelArea", StringComparison.Ordinal) || m.Name.StartsWith("GetTouchPanelArea", StringComparison.Ordinal) ||
                 m.Name == "InGameButtonDown" || m.Name == "InGameButtonPush" || m.Name == "GetButtonDown" || m.Name == "GetButtonPush" || m.Name == "GetButtonLongPush") &&
                m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType == typeof(int) &&
                (argument == null ? m.GetParameters().Length == 1 && m.Name.Contains("_C_") :
                 m.GetParameters().Length >= 2 && m.GetParameters()[1].ParameterType == argument));

    // Typed Harmony arguments avoid allocating an object array and boxing the
    // monitor and sensor for every input poll, including idle official charts.
    [HarmonyPatch]
    public static class NoiseAreaInput
    {
        static IEnumerable<MethodBase> TargetMethods() => NoiseInputs(typeof(InputManager.TouchPanelArea));
        static void Postfix(int __0, InputManager.TouchPanelArea __1, ref bool __result)
        { if (__result && IsNoiseAreaBlocked(__0, (int)__1)) __result = false; }
    }
    [HarmonyPatch]
    public static class NoiseCenterInput
    {
        static IEnumerable<MethodBase> TargetMethods() => NoiseInputs(null);
        static void Postfix(int __0, ref bool __result)
        { if (__result && IsNoiseAreaBlocked(__0, (int)InputManager.TouchPanelArea.C1)) __result = false; }
    }
    [HarmonyPatch]
    public static class NoiseButtonInput
    {
        static IEnumerable<MethodBase> TargetMethods() => NoiseInputs(typeof(InputManager.ButtonSetting));
        static void Postfix(MethodBase __originalMethod, int __0, InputManager.ButtonSetting __1, ref bool __result)
        {
            if (!__result || (uint)__1 >= 8 || !FeaturesForMonitor(__0)) return;
            var name = __originalMethod.Name;
            var first = name.Contains("_B_") ? InputManager.TouchPanelArea.B1 : name.Contains("_D_") ? InputManager.TouchPanelArea.D1 :
                name.Contains("_E_") ? InputManager.TouchPanelArea.E1 : InputManager.TouchPanelArea.A1;
            if (IsNoiseAreaBlocked(__0, (int)first + (int)__1)) __result = false;
        }
    }
    [HarmonyPatch]
    public static class NoiseGroupInput
    {
        static IEnumerable<MethodBase> TargetMethods() => NoiseInputs(typeof(InputManager.TouchPanelArea[]));
        static void Postfix(int __0, InputManager.TouchPanelArea[] __1, ref bool __result)
        {
            if (!__result || !FeaturesForMonitor(__0)) return;
            foreach (var area in __1)
                if (IsNoiseAreaBlocked(__0, (int)area))
                {
                    // Individual polls apply the same mask and retain native input history.
                    foreach (var other in __1) if (InputManager.GetTouchPanelAreaDown(__0, other)) return;
                    __result = false;
                    return;
                }
        }
    }
}
