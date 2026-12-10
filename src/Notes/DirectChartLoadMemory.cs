using System;
using MelonLoader;
using UnityEngine.Scripting;

namespace SinmaiAlpha.Notes;

internal readonly struct DirectChartLoadMemory : IDisposable
{
    private const long MiB = 1024L * 1024;
    private readonly bool resumeGameplayMode;
    private readonly long before;
    private readonly int collectionCount;

    private DirectChartLoadMemory(long before, int collectionCount)
    {
        this.before = before;
        this.collectionCount = collectionCount;
        resumeGameplayMode = true;
    }

    internal static DirectChartLoadMemory Begin()
    {
        // GameProcess disables collection before it asks NotesReader to build both players' scores.
        // A large direct chart needs collection while its transient parser tree is being built.
        if (GarbageCollector.GCMode != GarbageCollector.Mode.Disabled) return default;
        var scope = new DirectChartLoadMemory(GC.GetTotalMemory(false), GC.CollectionCount(0));
        GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
        return scope;
    }

    public void Dispose()
    {
        if (!resumeGameplayMode) return;
        try
        {
            long afterRead = GC.GetTotalMemory(false);
            if (afterRead - before >= 8 * MiB || GC.CollectionCount(0) != collectionCount)
                GC.Collect();
            MelonLogger.Msg($"[Chart Load] Managed MiB before={before / MiB}, afterRead={afterRead / MiB}, ready={GC.GetTotalMemory(false) / MiB}");
        }
        finally
        {
            GarbageCollector.GCMode = GarbageCollector.Mode.Disabled;
        }
    }
}
