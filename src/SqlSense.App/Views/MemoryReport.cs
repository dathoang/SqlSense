using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SqlSense.App.Views
{
    /// <summary>
    /// Where the process's memory is, for the self-check (SQLSENSE_SELFCHECK_MEMORY=1 writes it next to the picture):
    /// the garbage-collected heap as the runtime sees it, and on Linux /proc/self/smaps added up per kind of mapping.
    /// Rss counts every page in memory; Pss divides shared pages among the processes using them; private dirty is what
    /// only this process has and no file backs, which is the part that really costs.
    /// </summary>
    internal static class MemoryReport
    {
        private static readonly bool Steps = Environment.GetEnvironmentVariable("SQLSENSE_SELFCHECK_MEMORY") == "steps";
        private static readonly StringBuilder Marks = new StringBuilder();

        /// <summary>
        /// SQLSENSE_SELFCHECK_MEMORY=steps: notes what is in use at this point of start-up, after a full collection
        /// (so the figures of such a run are not those of a normal one). Does nothing otherwise.
        /// </summary>
        public static void Mark(string step)
        {
            if (!Steps) return;
            var live = GC.GetTotalMemory(true);
            Marks.AppendLine(string.Create(CultureInfo.InvariantCulture, $"step: {step,-12} workingSet={Mb(Environment.WorkingSet)} managedLive={Mb(live)}"));
        }

        public static string Build()
        {
            var text = new StringBuilder(Marks.ToString());
            var gc = GC.GetGCMemoryInfo();
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"gc: heap={Mb(gc.HeapSizeBytes)} committed={Mb(gc.TotalCommittedBytes)} live={Mb(GC.GetTotalMemory(false))} fragmented={Mb(gc.FragmentedBytes)} allocated={Mb(GC.GetTotalAllocatedBytes())} collections={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} server={System.Runtime.GCSettings.IsServerGC} latency={System.Runtime.GCSettings.LatencyMode} cpus={Environment.ProcessorCount}"));
            for (var g = 0; g < gc.GenerationInfo.Length; g++)
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"gc: {(g < 3 ? "gen" + g : g == 3 ? "loh" : "poh")} size={Mb(gc.GenerationInfo[g].SizeAfterBytes)} fragmented={Mb(gc.GenerationInfo[g].FragmentationAfterBytes)}"));
            if (!OperatingSystem.IsLinux() || !File.Exists("/proc/self/smaps")) return text.ToString();

            // name → rss, pss, private dirty, private clean, swap (kB)
            var groups = new Dictionary<string, long[]>(StringComparer.Ordinal);
            long[] current = null;
            foreach (var line in File.ReadLines("/proc/self/smaps"))
            {
                var colon = line.IndexOf(':');
                var header = line.Length > 0 && (char.IsDigit(line[0]) || (line[0] >= 'a' && line[0] <= 'f')) && line.Contains('-') && (colon < 0 || colon > line.IndexOf(' '));
                if (header)
                {
                    var parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
                    var name = parts.Length > 5 ? parts[5].Trim() : "";
                    var key = name.Length == 0 ? "[anonymous]"
                        : name.StartsWith("/", StringComparison.Ordinal) ? Path.GetFileName(name.Replace(" (deleted)", "")) + (parts[1].Contains('w') ? " (data)" : "")
                        : name.StartsWith("[anon:", StringComparison.Ordinal) ? name
                        : name;
                    if (!groups.TryGetValue(key, out current)) groups[key] = current = new long[5];
                    continue;
                }
                if (current == null || colon < 0) continue;
                var index = line.StartsWith("Rss:", StringComparison.Ordinal) ? 0
                    : line.StartsWith("Pss:", StringComparison.Ordinal) ? 1
                    : line.StartsWith("Private_Dirty:", StringComparison.Ordinal) ? 2
                    : line.StartsWith("Private_Clean:", StringComparison.Ordinal) ? 3
                    : line.StartsWith("Swap:", StringComparison.Ordinal) ? 4 : -1;
                if (index < 0) continue;
                var value = line.Substring(colon + 1).Replace("kB", "").Trim();
                if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb)) current[index] += kb;
            }
            var total = new long[5];
            foreach (var g in groups.Values)
                for (var i = 0; i < 5; i++) total[i] += g[i];
            text.AppendLine(Row("TOTAL", total));
            foreach (var g in groups.OrderByDescending(g => g.Value[0]).Where(g => g.Value[0] >= 512))
                text.AppendLine(Row(g.Key, g.Value));
            return text.ToString();
        }

        private static string Row(string name, long[] kb) => string.Create(CultureInfo.InvariantCulture,
            $"{kb[0] / 1024.0,7:0.0} rss {kb[1] / 1024.0,7:0.0} pss {kb[2] / 1024.0,7:0.0} dirty {kb[3] / 1024.0,7:0.0} clean {kb[4] / 1024.0,6:0.0} swap  {name}");

        private static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);
    }
}
