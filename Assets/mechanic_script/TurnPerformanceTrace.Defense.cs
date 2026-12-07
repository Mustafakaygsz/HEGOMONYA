using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

internal sealed partial class TurnPerformanceTrace
{
    [Flags]
    internal enum DefenseMiss
    {
        None = 0, FirstResult = 1, Session = 2, WorldVersion = 4, Turn = 8,
        LedgerVersion = 16, Posture = 32, DirtyProvince = 64
    }

    [Flags]
    internal enum DefenseDirty
    {
        None = 0, NewProvince = 1, ProvinceState = 2, AllProvinceState = 4,
        Territory = 8, Building = 16, Relationship = 32, Capital = 64, ControlledSet = 128
    }

    internal struct DefenseSample
    {
        internal long started, elapsed, oldWorld, world, oldLedger, ledger;
        internal int oldTurn, turn, readProvinces, refreshedProvinces;
        internal bool hit, rebuild, completed;
        internal string country, caller, dirtyPhase, dirtyCountry;
        internal DefenseMiss miss;
        internal DefenseDirty dirty;
        internal BotStrategicPosture oldPosture, posture;
    }

    sealed class DefenseEntry
    {
        internal int calls, hits, rebuilds, skipped, errors, readProvinces, refreshedProvinces;
        internal long ticks, rebuildTicks;
        internal DefenseSample slowest;
        internal readonly int[] misses = new int[7];
        internal readonly int[] dirty = new int[8];
    }

    readonly Dictionary<(string phase, string caller), DefenseEntry> defenseEntries = new Dictionary<(string, string), DefenseEntry>();
    internal string BotPhase, BotCountry;
    internal int DefenseRegisteredPhases;

    void ResetDefenseDiagnostics()
    {
        defenseEntries.Clear(); BotPhase = BotCountry = null; DefenseRegisteredPhases = 0;
    }

    internal void RecordDefense(DefenseSample sample)
    {
        if (!active) return;
        sample.elapsed = Stopwatch.GetTimestamp() - sample.started;
        var key = (BotPhase ?? "tur_disinda", sample.caller ?? "bilinmeyen");
        if (!defenseEntries.TryGetValue(key, out var entry)) defenseEntries.Add(key, entry = new DefenseEntry());
        entry.calls++; entry.ticks += sample.elapsed;
        if (sample.hit) entry.hits++;
        else if (sample.rebuild) entry.rebuilds++;
        else entry.skipped++;
        if (!sample.completed && sample.rebuild) entry.errors++;
        entry.readProvinces += sample.readProvinces; entry.refreshedProvinces += sample.refreshedProvinces;
        if (sample.rebuild)
        {
            entry.rebuildTicks += sample.elapsed;
            for (int i = 0; i < entry.misses.Length; i++) if (((int)sample.miss & (1 << i)) != 0) entry.misses[i]++;
            for (int i = 0; i < entry.dirty.Length; i++) if (((int)sample.dirty & (1 << i)) != 0) entry.dirty[i]++;
            if (!entry.slowest.rebuild || sample.elapsed > entry.slowest.elapsed) entry.slowest = sample;
        }
        UnityEngine.Debug.Assert(entry.calls == entry.hits + entry.rebuilds + entry.skipped,
            "[SAVUNMA-PERF] Çağrı sonuç sayaçları eşleşmiyor.");
    }

    void AppendDefenseReport(StringBuilder report)
    {
        if (defenseEntries.Count == 0) return;
        int calls = 0, hits = 0, rebuilds = 0, skipped = 0, errors = 0;
        foreach (var entry in defenseEntries.Values)
        { calls += entry.calls; hits += entry.hits; rebuilds += entry.rebuilds; skipped += entry.skipped; errors += entry.errors; }
        report.AppendLine().Append("[SAVUNMA-PERF] Assess çağrı=").Append(calls).Append(" | hazır sonuç=").Append(hits)
            .Append(" | yeniden hesap=").Append(rebuilds).Append(" | koruma/uygunsuz ülke dönüşü=").Append(skipped)
            .Append(" | yarım kalan hesap=").Append(errors).AppendLine();
        report.Append("Çağrı kuralı: ").Append(DefenseRegisteredPhases)
            .Append(" kayıtlı faz; strategic_state ve province_defense hariç her faz öncesinde Assess. Tam geçişte ülke başına ")
            .Append(Math.Max(0, DefenseRegisteredPhases - 2)).AppendLine(" ön kontrol. context.Defense erişimleri ayrıca çağırır.");
        report.AppendLine("Faz | çağrı yolu | çağrı/hazır/yeniden/atlanan | toplam ms / yeniden ms | yerel tehdit okuma / kuvvet yenileme | yeniden hesap nedenleri | yerel kirlenme nedenleri");
        var ranked = new List<KeyValuePair<(string phase, string caller), DefenseEntry>>(defenseEntries);
        ranked.Sort((a, b) => b.Value.ticks.CompareTo(a.Value.ticks));
        foreach (var item in ranked)
        {
            var entry = item.Value;
            report.Append(item.Key.phase).Append(" | ").Append(item.Key.caller).Append(" | ")
                .Append(entry.calls).Append('/').Append(entry.hits).Append('/').Append(entry.rebuilds).Append('/').Append(entry.skipped)
                .Append(" | ").Append(Ms(entry.ticks)).Append(" / ").Append(Ms(entry.rebuildTicks))
                .Append(" | ").Append(entry.readProvinces).Append(" / ").Append(entry.refreshedProvinces).Append(" | ");
            AppendDefenseReasons(report, entry.misses, false); report.Append(" | ");
            AppendDefenseReasons(report, entry.dirty, true); report.AppendLine();
        }
        ranked.Sort((a, b) => b.Value.slowest.elapsed.CompareTo(a.Value.slowest.elapsed));
        report.AppendLine("En uzun 6 yeniden hesap örneği (değişim, önbellekteki değer -> çağrı başındaki değer):");
        for (int i = 0; i < Math.Min(6, ranked.Count); i++)
        {
            var item = ranked[i]; var sample = item.Value.slowest;
            if (!sample.rebuild) break;
            report.Append(sample.country).Append(" | ").Append(item.Key.phase).Append('/').Append(item.Key.caller)
                .Append(" | ").Append(Ms(sample.elapsed)).Append(" ms | neden=").Append(sample.miss)
                .Append(" | dünya=").Append(sample.oldWorld).Append("->").Append(sample.world)
                .Append(" | taahhüt=").Append(sample.oldLedger).Append("->").Append(sample.ledger)
                .Append(" | tur=").Append(sample.oldTurn).Append("->").Append(sample.turn)
                .Append(" | duruş=").Append(sample.oldPosture).Append("->").Append(sample.posture)
                .Append(" | yerel neden=").Append(sample.dirty)
                .Append(" | ilk yeniden okunan ilin son kirletilme fazı/ülkesi=")
                .Append(sample.dirtyPhase ?? "tur_disinda/yeni_il").Append('/').Append(sample.dirtyCountry ?? "-").AppendLine();
        }
        report.Append("Neden adetleri, o nedenle yeniden hesaplanan çağrı sayısıdır; aynı hesapta örtüşebilir. WorldVersion=dünya sürümü; LedgerVersion=birlik/taahhüt kullanılabilirlik sürümü; ")
            .Append("DirtyProvince=yerel veri kirli. Yeniden hesap, bütün tehditlerin yeniden tarandığı anlamına gelmez: yerel okuma ve kuvvet yenileme ayrı sayılır. ")
            .Append("Savunma süreleri üstteki TUR-PERF sürelerinin içindedir; ayrıca toplamayın.");
    }

    static void AppendDefenseReasons(StringBuilder report, int[] counts, bool dirty)
    {
        bool any = false;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] == 0) continue;
            if (any) report.Append(',');
            report.Append(dirty ? ((DefenseDirty)(1 << i)).ToString() : ((DefenseMiss)(1 << i)).ToString())
                .Append('=').Append(counts[i]);
            any = true;
        }
        if (!any) report.Append('-');
    }
}
