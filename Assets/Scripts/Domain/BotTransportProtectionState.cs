using System;

public static class BotTransportPolicy
{
    public const string Category = "transport_protection";
    // Kalibre edilmemiş karar kotaları; oyun menzili veya hasar formülü değildir.
    public const int Missions = BotMemoryLimits.OpenPlans, FleetCandidates = 8, Threats = 8, Locations = 96, Previews = 24, Actions = int.MaxValue;
    public const int StalledTurns = 3, MaximumTurns = 12;
    public const double CargoBonus = 3, MaximumDemand = int.MaxValue - 1d;
    public const double CargoValueLimit = 16;
}

public enum BotEscortPhase { Requested = 0, Rendezvous = 1, Ready = 2, Following = 3, Waiting = 4, Completed = 5, Invalidated = 6 }

// Stage 15 bu sözleşmeyi etkin ülke/faz bağlamında kullanabilir. Hareket emri değildir.
public sealed class BotEscortRequest
{
    public string CountryTag, ForceLocationId, SupportedSeaId;
    public long OriginPlanId;
    public int ForceQuantity; // 0: mevcut tam yığın; Stage 15 açık kısmi tahsisi verir.
}

[Serializable]
public sealed class BotEscortMission
{
    // Kalıcı ordu soy kimliği yok: konum/profil ve yalnız gerçek kabul edilmiş orderId izlenir.
    public string forceId, nextForceId, seaId, escortId, reasonCode;
    public int forceAmount, forceTier, forceExperience, forceOrderId;
    public int escortAmount, escortTier, escortExperience;
    public long originPlanId, navalPlanId, assignmentId;
    public int createdTurn, lastProgressTurn, lastAttemptTurn;
    public BotEscortPhase phase;
    public bool forceAtSea, routeUnknown = true, threatUnknown, exposed, holdRecommended;
    public bool forceOrderIsRoute;
    public double required, assigned, effective, deficit;
    public int observedCargoReduction;
    public int immediateThreats, nextThreats, expectedCargoLoss;
    public BotEscortMission Copy() => (BotEscortMission)MemberwiseClone();
}

public static class BotEscortExplanation
{
    public static string Reason(string code)
    {
        switch (code)
        {
            case "escort_requested": return "Gerçek taşınan kuvvet için koruma istendi.";
            case "escort_assigned": return "Uyumlu filo aynı taahhüt defterinde bu kuvvete ayrıldı.";
            case "escort_rendezvous": return "Desteklenen deniz kesimine yasal koruma mevzisi seçildi; henüz varılmış sayılmaz.";
            case "escort_ready": return "Gözlenen yakın tehdit yok; mevzideki filo otomatik kalkan değildir.";
            case "escort_following": return "Kabul edilmiş geçiş izleniyor; korunan orduya yeni emir verilmedi.";
            case "escort_pending": return "Gerçek emir sonucu bekleniyor; aynı hareket tekrarlanmadı.";
            case "escort_insufficient": return "Tehdit giderme yeteneği veya zamanlama yetersiz; açıklık sürüyor.";
            case "escort_unknown": return "Çevre denizlerde görüş eksik; bilinen tehditler ve sıradaki gerçek adım değerlendirilerek belirsizlik altında ilerlenebilir.";
            case "escort_threat_removal": return "Gerçek yakın tehdide ortak deniz saldırısı seçildi; sonuç koşulludur.";
            case "escort_diversion_rejected": return "Koruma görevi sürerken başka hedef için filo ayrılamaz.";
            case "escort_released": return "Bu geçişte koruma ihtiyacı kalmadı; iç atama bırakıldı.";
            case "escort_landed": return "Yetkili çıkarma sonucu alındı; ilgili deniz koruması tamamlandı.";
            case "escort_identity_changed": return "Kuvvet kayboldu, bölündü veya profili değişti; eski kimlik izlenmiyor.";
            case "escort_closed": return "İstek, kaynak plan veya ilerleme koşulu kapandı; iç görev bırakıldı.";
            default: return "Deniz koruma gerekçe kodu: " + code;
        }
    }
    public static string Format(BotEscortMission data) => data == null ? "" : " Korunan konum/miktar/seviye/deneyim: "
        + data.forceId + "/" + data.forceAmount + "/" + data.forceTier + "/" + data.forceExperience
        + "; filo/mevzi: " + data.escortId + "/" + data.seaId + "; gereken/atanmış/etkili/açık yetenek: "
        + data.required.ToString("0.##") + "/" + data.assigned.ToString("0.##") + "/" + data.effective.ToString("0.##")
        + "/" + data.deficit.ToString("0.##") + "; gözlenen asker azalması: " + data.observedCargoReduction
        + "; şimdiki/sonraki konum tehdidi: " + data.immediateThreats + "/" + data.nextThreats
        + "; bağımsız saldırı üst sınırında asker riski: " + data.expectedCargoLoss
        + (data.exposed ? ". Mevcut veya kabul edilmiş sonraki konumda açıklık var." : "")
        + (data.routeUnknown || data.threatUnknown ? " Rota/tehdit belirsizliği sürüyor." : "")
        + ". Yakın filo otomatik hasar azaltmaz; kabul edilmiş saldırı henüz tehdit giderme değildir.";
}
