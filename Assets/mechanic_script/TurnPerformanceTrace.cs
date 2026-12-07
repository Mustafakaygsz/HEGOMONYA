using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEngine;

// Tur başına tek rapor; iç içe ölçümlerin süreleri iki kez toplanmaz.
internal sealed partial class TurnPerformanceTrace
{
    sealed class Entry
    {
        internal string label, source, slowestCountry;
        internal long total, self, minimum = long.MaxValue, maximum;
        internal int calls;
    }

    internal readonly struct Scope : IDisposable
    {
        readonly TurnPerformanceTrace trace;
        readonly Entry entry;
        readonly long started;
        readonly string country;

        internal Scope(TurnPerformanceTrace trace, string label, string country, string file, string member, int line)
        {
            this.trace = trace;
            this.country = country;
            if (!trace.entries.TryGetValue(label, out entry))
            {
                entry = new Entry { label = label, source = Path.GetFileName(file) + ":" + line + " (" + member + ")" };
                trace.entries.Add(label, entry);
            }
            trace.children.Add(0);
            started = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (trace == null) return;
            long elapsed = Stopwatch.GetTimestamp() - started;
            int depth = trace.children.Count - 1;
            entry.total += elapsed;
            entry.self += Math.Max(0, elapsed - trace.children[depth]);
            entry.calls++;
            entry.minimum = Math.Min(entry.minimum, elapsed);
            if (elapsed > entry.maximum) { entry.maximum = elapsed; entry.slowestCountry = country; }
            trace.children.RemoveAt(depth);
            if (depth > 0) trace.children[depth - 1] += elapsed;
            else trace.synchronousTicks += elapsed;
        }
    }

    readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
    readonly List<long> children = new List<long>();
    bool active;
    int turn, startFrame, gc0, gc1, gc2;
    long started, synchronousTicks, playbackStarted, playbackTicks;
    internal bool IsActive => active;

    internal void Begin(int currentTurn, bool enabled)
    {
#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
        enabled = false;
#endif
        active = enabled;
        if (!active) return;
        entries.Clear(); children.Clear();
        ResetDefenseDiagnostics();
        turn = currentTurn; startFrame = Time.frameCount;
        gc0 = GC.CollectionCount(0); gc1 = GC.CollectionCount(1); gc2 = GC.CollectionCount(2);
        synchronousTicks = playbackStarted = playbackTicks = 0;
        started = Stopwatch.GetTimestamp();
    }

    internal Scope Measure(string label, string country = null,
        [CallerFilePath] string file = "", [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
    {
        if (!active) return default;
        return new Scope(this, label, country, file, member, line);
    }

    internal void BeginPlayback()
    {
        if (active && playbackStarted == 0) playbackStarted = Stopwatch.GetTimestamp();
    }

    internal void EndPlayback()
    {
        if (!active || playbackStarted == 0) return;
        playbackTicks += Stopwatch.GetTimestamp() - playbackStarted;
        playbackStarted = 0;
    }

    internal void Finish(string status, UnityEngine.Object context)
    {
        if (!active) return;
        EndPlayback();
        long wall = Stopwatch.GetTimestamp() - started;
        active = false;
        var ranked = new List<Entry>(entries.Values);
        ranked.Sort((a, b) =>
        {
            int order = b.self.CompareTo(a.self);
            return order != 0 ? order : string.CompareOrdinal(a.label, b.label);
        });
        var report = new StringBuilder(12000);
        report.Append("[TUR-PERF] Tur ").Append(turn).Append(" | ").Append(status)
            .Append(" | toplam ").Append(Ms(wall)).Append(" ms")
            .Append(" | ölçülen senkron iş ").Append(Ms(synchronousTicks)).Append(" ms")
            .Append(" | savaş sunumu/bekleme ").Append(Ms(playbackTicks)).Append(" ms")
            .Append(" | kare ").Append(Time.frameCount - startFrame)
            .Append(" | GC(0/1/2) ").Append(GC.CollectionCount(0) - gc0).Append('/')
            .Append(GC.CollectionCount(1) - gc1).Append('/').Append(GC.CollectionCount(2) - gc2)
            .AppendLine();
        report.Append("UTC ").AppendLine(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        AppendSystemSummary(report, ranked);
        report.Append("Tüm ölçüm noktaları (").Append(ranked.Count).AppendLine("), öz süreye göre azalan");
        report.AppendLine("Sıra | öz ms | alt çağrılar dahil ms | çağrı | min ms | ortalama ms | tepe ms [ülke] | pay | işlem | ölçüm kaynağı");
        for (int i = 0; i < ranked.Count; i++)
        {
            var entry = ranked[i];
            report.Append(i + 1).Append(". ").Append(Ms(entry.self)).Append(" | ")
                .Append(Ms(entry.total)).Append(" | ").Append(entry.calls).Append(" | ")
                .Append(Ms(entry.minimum)).Append(" | ").Append(Ms((double)entry.total / entry.calls))
                .Append(" | ").Append(Ms(entry.maximum));
            if (!string.IsNullOrEmpty(entry.slowestCountry)) report.Append(" [").Append(entry.slowestCountry).Append(']');
            report.Append(" | ").Append(Percent(entry.self, synchronousTicks))
                .Append(" | ").Append(entry.label).Append(" | ").AppendLine(entry.source);
        }
        report.Append("Öz süre, ayrı ölçülen alt çağrıları çıkarır. İşaretlenmemiş metotlar çağıran ölçümün öz süresinde kalır. ")
            .Append("Pay, ölçülen senkron süreye göre hesaplanır. Toplam sütunu iç içe çağrıları da içerir. ")
            .Append("Süreler ana iş parçacığında geçen duvar saati süreleridir. ")
            .Append("Bu rapor tur işini kapsar. Sonraki karelerin UI, render ve GPU süreleri ayrıca ölçülür.");
        AppendDefenseReport(report);
        try
        {
            string directory = Path.Combine(Application.persistentDataPath, "TurnPerformance");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "latest.log");
            File.WriteAllText(path, report.ToString(), new UTF8Encoding(false));
            report.AppendLine().Append("Dosya: ").Append(path);
        }
        catch (IOException ex) { report.AppendLine().Append("Rapor dosyası yazılamadı: ").Append(ex.Message); }
        catch (UnauthorizedAccessException ex) { report.AppendLine().Append("Rapor dosyası yazılamadı: ").Append(ex.Message); }
        UnityEngine.Debug.Log(report.ToString(), context);
    }

    void AppendSystemSummary(StringBuilder report, List<Entry> entries)
    {
        report.AppendLine("Sistem | ölçüm noktası | çağrı | öz ms | ölçülen sürede pay");
        var systems = new Dictionary<string, (int points, int calls, long self)>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            int arrow = entry.label.LastIndexOf(" -> ", StringComparison.Ordinal);
            int start = arrow >= 0 ? arrow + 4 : 0;
            int dot = entry.label.IndexOf('.', start);
            string system = dot > start ? entry.label.Substring(start, dot - start)
                : entry.source.Substring(0, entry.source.IndexOf(':'));
            systems.TryGetValue(system, out var previous);
            systems[system] = (previous.points + 1, previous.calls + entry.calls, previous.self + entry.self);
        }
        var ranked = new List<string>(systems.Keys);
        ranked.Sort((a, b) => systems[b].self != systems[a].self
            ? systems[b].self.CompareTo(systems[a].self) : string.CompareOrdinal(a, b));
        foreach (string system in ranked)
        {
            var row = systems[system];
            report.Append(system).Append(" | ").Append(row.points).Append(" | ").Append(row.calls)
                .Append(" | ").Append(Ms(row.self)).Append(" | ").AppendLine(Percent(row.self, synchronousTicks));
        }
        report.AppendLine();
    }

    static string Ms(double ticks) => (ticks * 1000.0 / Stopwatch.Frequency).ToString("F3", CultureInfo.InvariantCulture);
    static string Percent(long ticks, long total) =>
        (total > 0 ? 100.0 * ticks / total : 0).ToString("F2", CultureInfo.InvariantCulture) + "%";
}
