using System;
using System.Collections.Generic;

public static class BotNavalPolicy
{
    public const string Category = "basic_naval";
    // Kalibre edilmemiş politika sınırları; yetkili oyun menzili/matematiği değildir.
    public const int Sources = 4, Positions = 12, SearchDepth = 6, ReachQueries = 48, Previews = 32;
    public const int ReachLocations = 128, ExposureLocations = 128, ExposureThreats = 8, ThreatApproaches = 32;
    public const int Actions = int.MaxValue, TargetsPerReach = 8, Demands = 4, IntentTurns = 8, StalledTurns = 3, Cooldown = 2;
    public const double MaximumLossFraction = .35, MinimumExchange = 1.10, ThreatMargin = 1.10;
    public const double DemandLimit = BotTransportPolicy.MaximumDemand;
    public const double ExposureRatio = 1, LocalThreatValue = 4, LandObjectiveValue = 2, OpportunityValue = 1;
    public const double PointWeight = .20, StepWeight = .25;
}

[Serializable]
public sealed class BotNavalIntent
{
    // Yığın soy kimliği değildir: miktar/profil tahsisi, yalnız gerçek orderId sonucu ile ilerler.
    public string currentId, stationId, targetId, enemyTag, nextId, reasonCode;
    public int quantity, tier, experienceTier, createdTurn, lastProgressTurn, orderId;
    public ArmyActionKind action;
    public long escortMissionId;
    public long jointOperationId;
    public BotResolutionState result;
    public bool hasCombat, actualVictory;
    public int actualLosses, actualEnemyLosses, actualSurvivors, actualExperience;
    public List<string> remainingPath = new List<string>();
    public BotNavalIntent Copy() { var copy = (BotNavalIntent)MemberwiseClone();
        copy.remainingPath = remainingPath == null ? null : new List<string>(remainingPath); return copy; }
}

[Serializable]
public sealed class BotNavalDecision
{
    public int quantity, tier, experienceTier, movementRange, attackRange, targetDistance, protectedQuantity;
    public int expectedLosses, expectedEnemyLosses, expectedSurvivors;
    public bool uncertain = true, coastal, hasActualOutcome, actualVictory;
    public int actualLosses, actualEnemyLosses, actualSurvivors;
    public string enemyTag, purposeCode, objectiveId, stationId;
    public long escortMissionId;
    public bool transportTarget, beforeEnemyDirectOrders;
    public double demandRequired, demandExisting, demandAssigned, demandPending, demandUnmet;
    public int demandExpiresAfterTurn;
    public int demandNeededByTurn;
    public BotNavalDecision Copy() => (BotNavalDecision)MemberwiseClone();
}

// Geçiş ömrü; aday/üretim kuyruğu değildir. Aynı alanın bütün kıyıları tek talepte birleşir.
public sealed class BotNavalDemand
{
    public string CountryTag, SeaId, EvidenceCode;
    public long MissionId;
    public int Turn, ExpiresAfterTurn, MinimumTier = 1;
    public int NeededByTurn;
    public double Required, Existing, AcceptedAssigned, AcceptedPending, Unmet;
    public BotCommitmentPriority Priority;
    public bool Uncertain = true;
}

public static class BotNavalExplanation
{
    public static string Reason(string code)
    {
        switch (code)
        {
            case "naval_attack": return "Ortak hesapta yararlı deniz saldırısı seçildi.";
            case "naval_transport_intercept": return "Görünen taşınan kara kuvvetine yasal saldırı seçildi; hedefin çözüm anında kalması koşulludur.";
            case "naval_transport_position": return "Görünen taşınan kuvvete karşı koşullu önleme mevzisi seçildi; gelecekte hedefin kalması garanti değil.";
            case "naval_transport_timing": return "Düşman doğrudan emri önce çözülebilir; çıkarma öncesi önleme doğrulanamadı.";
            case "escort_rendezvous": return BotEscortExplanation.Reason(code);
            case "escort_threat_removal": return BotEscortExplanation.Reason(code);
            case "escort_diversion_rejected": return BotEscortExplanation.Reason(code);
            case "naval_fire": return "Görünen kara kuvvetine yasal kıyı ateşi seçildi; işgal değildir.";
            case "naval_move": return "Doğrulanmış hedefe yararlı deniz mevzisine ilerleme seçildi.";
            case "naval_wait_points": return "Ortak HP havuzu veya korunmuş kaynaklar deniz emrine yetmiyor.";
            case "naval_pending": return "Kabul edilmiş adım bekleniyor; emir yeniden verilmedi.";
            case "naval_protection": return "Doğrulanmış yerel tehdit nedeniyle gerekli filo miktarı tutuldu.";
            case "naval_blocked": return "Gözlenen yasal deniz geçişi bulunamadı; engel üzerinden atlanmadı.";
            case "naval_range": return "Gözlenen hedef için yetkili menzil veya geçiş uygun değil.";
            case "naval_risk": return "Beklenen kayıp veya elde kalan yetenek politika sınırını karşılamıyor.";
            case "naval_unknown": return "Eksik görüş veya birden fazla düşman yığını güvenilir yerel değerlendirmeyi engelliyor.";
            case "naval_resolved": return "Yetkili emir uygulandı; gerçek varış ve muharebe sonucu ayrı uzlaştırıldı.";
            case "naval_failed": return "Emir başarısız, iptal edilmiş veya sonucu gözlenememiş; niyet kapatıldı.";
            case "naval_closed": return "Hedef, savaş, profil veya ilerleme koşulu geçersiz; iç niyet kapatıldı.";
            case "naval_limit": return "Sınırlı deniz işlem kotasına ulaşıldı.";
            case "naval_demand": return "Gözlenen yerel savaş filosu için sınırlı üretim açığı bildirildi.";
            case "naval_no_target": return "Yararlı ve desteklenen deniz hedefi yok; bekleniyor.";
            default: return "Deniz kararının gerekçe kodu: " + code;
        }
    }
    public static string Format(BotNavalDecision data) => data == null ? ""
        : data.purposeCode == "naval_production_need" ? " Deniz alanı için gereken/mevcut/atanmış/bekleyen/açık profil gücü: "
            + data.demandRequired.ToString("0.##") + "/" + data.demandExisting.ToString("0.##") + "/"
            + data.demandAssigned.ToString("0.##") + "/" + data.demandPending.ToString("0.##") + "/" + data.demandUnmet.ToString("0.##")
            + "; geçerli son tur: " + data.demandExpiresAfterTurn + ". Gelecek varış ve üretim tamamlanması koşulludur."
            + (data.demandNeededByTurn > 0 ? " İhtiyaç turu: " + data.demandNeededByTurn + "; üretim mevcut açıklığı anında kapatmaz." : "")
        : " Gemi miktarı/seviye/deneyim: "
        + data.quantity + "/" + data.tier + "/" + data.experienceTier + "; hareket/ateş menzili: "
        + data.movementRange + "/" + data.attackRange + "; korunacak miktar: " + data.protectedQuantity
        + "; koşullu beklenen kendi/düşman kaybı: " + data.expectedLosses + "/" + data.expectedEnemyLosses
        + (data.hasActualOutcome ? "; gerçek kendi/düşman kaybı: " + data.actualLosses + "/" + data.actualEnemyLosses : "")
        + "; hedef/mevzi: " + data.objectiveId + "/" + data.stationId
        + (data.transportTarget ? "; hedef taşınan kara kuvvetidir; çıkarma öncesi doğrudan emir sırası: " + (data.beforeEnemyDirectOrders ? "önce" : "doğrulanmadı") : "")
        + (data.escortMissionId > 0 ? "; koruma görevi: " + data.escortMissionId : "")
        + ". Kuyruk sırası ve sonraki düşman davranışı belirsizdir.";
}
