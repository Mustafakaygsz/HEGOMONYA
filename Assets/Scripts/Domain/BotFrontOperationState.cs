using System;

public enum BotFrontPurpose { Hold = 0, Reinforce = 1, Concentrate = 2, Breakthrough = 3, Exploit = 4, Withdraw = 5 }
public enum BotFrontPhase { Assess = 0, Gathering = 1, Ready = 2, Pending = 3, Outcome = 4, Recovering = 5 }

public static class BotFrontPolicy
{
    // Kalibre edilmemiş politika sınırları; savaş ve hareket kuralı değildir.
    public const string Category = "land_front_operations", Gather = "front_concentration", Recover = "front_recovery";
    public const int Fronts = int.MaxValue, OffensiveOperations = int.MaxValue, ContactNodes = int.MaxValue, ContactEdges = int.MaxValue, CandidatePairs = int.MaxValue;
    public const int Sources = int.MaxValue, Donors = int.MaxValue, Movements = int.MaxValue, Attacks = int.MaxValue, MaximumQuantity = int.MaxValue;
    public const int WaitingTurns = 4, FollowUps = int.MaxValue, CooldownTurns = 2;
    // Bunlar kayıt/miktar temsil sınırlarıdır; ekonomik ordu hedefi değildir.
    public const double MaximumDemand = int.MaxValue;
}

// Bir cephe planının küçük niyeti. derived üyelik/harita/kuyruk saklanmaz.
// Cephe kimliği plan.id; operasyon kimliği (plan.id, generation).
[Serializable]
public sealed class BotFrontOperationMemory
{
    public string enemyTag, anchorOwnId, anchorEnemyId, stagingId, targetId, reasonCode = "front_hold";
    public BotFrontPurpose purpose;
    public BotFrontPhase phase;
    public int generation, objectiveTurn, lastProgressTurn, cooldownUntil, quantity, tier, experienceTier;
    public int orderId, acceptedTurn, lastAttemptTurn, followUps, actualSurvivors, actualLosses;
    public bool hasActualCombat, actualVictory;
    public BotResolutionState result;
    public long commitmentId, objectiveEvidence, failedEvidence;
    public string failedTargetId;
    public int assignedQuantity, presentQuantity, incomingQuantity, earliestArrivalPasses, unverifiedMobileQuantity, defenseGapQuantity;
    public double productionDeficit, opportunityScore;
    public int expectedLosses, expectedSurvivors;
    public int retainedProtection;
    public bool holdUncertain;
    public BotFrontOperationMemory Copy() => (BotFrontOperationMemory)MemberwiseClone();
}

public static class BotFrontExplanation
{
    public static string Purpose(BotFrontPurpose purpose)
    {
        switch (purpose)
        {
            case BotFrontPurpose.Reinforce: return "savunmayı takviye et";
            case BotFrontPurpose.Concentrate: return "kuvvet topla";
            case BotFrontPurpose.Breakthrough: return "sınırlı yarma dene";
            case BotFrontPurpose.Exploit: return "doğrulanmış yerel başarıyı değerlendir";
            case BotFrontPurpose.Withdraw: return "yasal hareketle toparlan";
            default: return "cepheyi koru";
        }
    }
    public static string Reason(string code)
    {
        switch (code)
        {
            case "front_hold": return "Mevcut cephe savunması korunuyor; desteklenen yeni taarruz seçilmedi.";
            case "front_reinforce": return "Yerel savunma açığı Aşama 9/10 takviye sahibine bırakıldı.";
            case "front_wait_reassessment": return "Güncel hedef, hat güvenliği veya hareket puanı yeniden değerlendirilecek.";
            case "front_selected": return "Gözlenen yasal hedef için sınırlı cephe operasyonu seçildi.";
            case "front_wait_arrival": return "Gerekli kuvvet henüz sahada değil; yasal toplanma, koşullu varış veya üretim bekleniyor.";
            case "front_attack_accepted": return "Saldırı kuyruğa kabul edildi; zafer ve işgal henüz doğrulanmadı.";
            case "front_emergency": return "Acil savunma önceliği nedeniyle kabul edilmemiş taarruz niyeti bırakıldı.";
            case "front_abandoned": return "İlerleme, güvenlik veya süre koşulu sağlanmadığından operasyon bırakıldı.";
            case "front_recovery": return "Yalnız serbest kuvvet için güvenli kara toparlanması seçildi.";
            case "front_success": return "Gerçek çözüm ve mevcut denetim yerel başarıyı doğruladı.";
            case "front_failed": return "Gerçek saldırı sonucu başarısız; bağımlı ilerleme durduruldu.";
            case "front_reconciled": return "Cephe üyelik değişimiyle operasyon sahipliği uzlaştırıldı.";
            case "front_closed": return "Savaş veya kara teması bitti; cephe niyeti kapatıldı.";
            case "front_limit": return "Sınırlı işlem bütçesi doldu; kalan ihtiyaç ertelendi.";
            default: return "Cephe değerlendirmesi: " + code;
        }
    }
}
