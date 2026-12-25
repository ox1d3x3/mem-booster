using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MemBooster.Services;

/// <summary>
/// Finds the apps that are really working right now. It takes one process snapshot and one
/// set of GPU counters, waits, takes them again and compares: averages over the whole
/// period, with next to no cost in between. It only reads; nothing is closed or changed.
/// </summary>
public static class HogFinder
{
    public static async Task<IReadOnlyList<AppActivity>> MeasureAsync(TimeSpan period, CancellationToken token, Action<string>? trace = null)
    {
        using var gpu = GpuCounters.TryOpen(trace);
        var before = NativeProcessSnapshot.GetProcesses();
        var watch = Stopwatch.StartNew();
        await Task.Delay(period, token).ConfigureAwait(false);
        var after = NativeProcessSnapshot.GetProcesses();
        var seconds = watch.Elapsed.TotalSeconds;
        return Compare(before, after, gpu?.Read(trace) ?? [], seconds, Environment.ProcessorCount);
    }

    /// <summary>Pure comparison of two snapshots, busiest app first. Idle apps are left out.</summary>
    public static IReadOnlyList<AppActivity> Compare(
        IReadOnlyList<NativeProcessEntry> before,
        IReadOnlyList<NativeProcessEntry> after,
        IReadOnlyList<GpuEngineUse> gpu,
        double seconds,
        int processors)
    {
        if (seconds <= 0 || processors <= 0)
        {
            return [];
        }

        // PIDs are reused, so the start time has to match as well. A process that started
        // meanwhile isn't in here, and everything it did counts.
        var earlier = new Dictionary<(int, long), NativeProcessEntry>(before.Count);
        foreach (var p in before)
        {
            earlier.TryAdd((p.ProcessId, p.CreateTime), p);
        }

        var totals = new Dictionary<string, (long Cpu, long Bytes)>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<int, string>(after.Count);
        foreach (var p in after)
        {
            if (p.ProcessId == 0 || p.ExeName.Length == 0)
            {
                continue; // The idle process: its "work" is the processor doing nothing.
            }

            var name = SafetyRules.NormaliseProcessName(p.ExeName);
            names[p.ProcessId] = name;
            earlier.TryGetValue((p.ProcessId, p.CreateTime), out var was);
            var total = totals.GetValueOrDefault(name);
            totals[name] = (total.Cpu + Math.Max(0, p.CpuTime - was.CpuTime), total.Bytes + Math.Max(0, p.IoBytes - was.IoBytes));
        }

        // Like Task Manager: add up an app's processes per GPU engine, then show the busiest
        // engine. Averaging engines would hide an app that fills the 3D one.
        var engines = new Dictionary<(string App, string Engine), double>();
        foreach (var use in gpu)
        {
            if (names.TryGetValue(use.ProcessId, out var name))
            {
                engines[(name, use.Engine)] = engines.GetValueOrDefault((name, use.Engine)) + use.Percent;
            }
        }

        var gpuByApp = engines
            .GroupBy(e => e.Key.App, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Math.Min(100, g.Max(e => e.Value)), StringComparer.OrdinalIgnoreCase);

        const double ticksPerSecond = TimeSpan.TicksPerSecond;
        return totals
            .Select(t => new AppActivity(
                t.Key,
                Math.Min(100, t.Value.Cpu / ticksPerSecond / seconds / processors * 100),
                gpuByApp.GetValueOrDefault(t.Key),
                t.Value.Bytes / seconds / 1048576))
            .Where(a => a.IsBusy)
            .OrderByDescending(a => a.Score)
            .ThenBy(a => a.ExeName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Reads "pid_1234_luid_0x0_0x1_phys_0_eng_0_engtype_3D".</summary>
    public static bool TryParseGpuInstance(string? instance, out int processId, out string engine)
    {
        processId = 0;
        engine = string.Empty;
        const string prefix = "pid_";
        if (instance is null || !instance.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var end = instance.IndexOf('_', prefix.Length);
        if (end < 0 || !int.TryParse(instance.AsSpan(prefix.Length, end - prefix.Length), out processId))
        {
            return false;
        }

        engine = instance[(end + 1)..];
        return engine.Length > 0;
    }

    /// <summary>Windows' own per-process GPU counters. Missing on some virtual PCs and old drivers.</summary>
    private sealed class GpuCounters : IDisposable
    {
        private const uint FormatDouble = 0x00000200;
        private const uint MoreData = 0x800007D2;
        private IntPtr _query;
        private IntPtr _counter;

        public static GpuCounters? TryOpen(Action<string>? trace)
        {
            var counters = new GpuCounters();
            try
            {
                var status = PdhOpenQuery(null, IntPtr.Zero, out counters._query);
                if (status == 0)
                {
                    // The "English" call works whatever language Windows is in.
                    status = PdhAddEnglishCounter(counters._query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out counters._counter);
                }

                if (status == 0)
                {
                    status = PdhCollectQueryData(counters._query);
                }

                if (status == 0)
                {
                    return counters;
                }

                trace?.Invoke($"Hog finder: no GPU counters (0x{status:X8}).");
            }
            catch (Exception ex)
            {
                trace?.Invoke($"Hog finder: no GPU counters: {ex.Message}");
            }

            counters.Dispose();
            return null;
        }

        public IReadOnlyList<GpuEngineUse> Read(Action<string>? trace)
        {
            var result = new List<GpuEngineUse>();
            var status = PdhCollectQueryData(_query);
            uint size = 0;
            if (status == 0)
            {
                status = PdhGetFormattedCounterArray(_counter, FormatDouble, ref size, out _, IntPtr.Zero);
            }

            if (status != MoreData || size == 0)
            {
                trace?.Invoke($"Hog finder: GPU counters unreadable (0x{status:X8}).");
                return result;
            }

            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                status = PdhGetFormattedCounterArray(_counter, FormatDouble, ref size, out var count, buffer);
                if (status != 0)
                {
                    trace?.Invoke($"Hog finder: GPU counters unreadable (0x{status:X8}).");
                    return result;
                }

                var itemSize = Marshal.SizeOf<CounterItem>();
                for (var i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(buffer + (i * itemSize));
                    if (item.Status <= 1 // Valid data, or new data.
                        && item.Value > 0
                        && TryParseGpuInstance(Marshal.PtrToStringUni(item.Name), out var pid, out var engine))
                    {
                        result.Add(new GpuEngineUse(pid, engine, item.Value));
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return result;
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero)
            {
                _ = PdhCloseQuery(_query);
                _query = IntPtr.Zero;
            }
        }

        // PDH_FMT_COUNTERVALUE_ITEM_W on 64-bit Windows.
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct CounterItem
        {
            [FieldOffset(0)] public IntPtr Name;
            [FieldOffset(8)] public uint Status;
            [FieldOffset(16)] public double Value;
        }

        [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PdhOpenQuery(string? source, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhCloseQuery(IntPtr query);
    }
}

/// <summary>One process's share of one GPU engine.</summary>
public readonly record struct GpuEngineUse(int ProcessId, string Engine, double Percent);

/// <summary>What an app used on average, over all its processes.</summary>
/// <param name="CpuPercent">Share of the whole processor, as Task Manager shows it.</param>
/// <param name="GpuPercent">Share of its busiest graphics engine.</param>
/// <param name="MegabytesPerSecond">Data read and written: files, but also network and other apps.</param>
public sealed record AppActivity(string ExeName, double CpuPercent, double GpuPercent, double MegabytesPerSecond)
{
    /// <summary>Below this an app makes no difference to a game.</summary>
    public bool IsBusy => CpuPercent >= 0.5 || GpuPercent >= 1 || MegabytesPerSecond >= 2;

    // Processor time comes first: most stutter starts there. Data is capped, because a big
    // copy on a fast drive looks dramatic and matters less.
    public double Score => (CpuPercent * 2) + GpuPercent + Math.Min(MegabytesPerSecond / 10, 10);

    /// <summary>The one or two figures that matter for this app.</summary>
    public string Text
    {
        get
        {
            var parts = new List<string>(3);
            if (CpuPercent >= 0.5)
            {
                parts.Add($"{CpuPercent:0.#}% CPU");
            }

            if (GpuPercent >= 1)
            {
                parts.Add($"{GpuPercent:0}% GPU");
            }

            if (MegabytesPerSecond >= 2 && parts.Count < 2)
            {
                parts.Add($"{MegabytesPerSecond:0} MB/s");
            }

            return string.Join(", ", parts);
        }
    }
}
