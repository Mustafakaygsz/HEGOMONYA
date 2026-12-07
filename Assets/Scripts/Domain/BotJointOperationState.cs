using System;
using System.Collections.Generic;

public static class BotJointPolicy
{
    public const string Category = "joint_operations", Gather = "joint_gather";
    // Kalibre edilmemiş karar politikası; kapasite, menzil veya savaş kuralı değildir.
    public const int Operations = BotMemoryLimits.OpenPlans, Sources = int.MaxValue, Targets = int.MaxValue, SeaLocations = 96, SeaSteps = 8;
    public const int Previews = 64, Donors = int.MaxValue, GatherAttempts = int.MaxValue, MaximumTroops = int.MaxValue - 1;
    public const int RouteSearches = int.MaxValue;
    public const int AttemptsPerEvidence = 2;
    public const int WaitingTurns = 4, MaximumTurns = 24, RecoveryTurns = 6, Reinforcements = int.MaxValue - 1, Cooldown = 3;
    public const double LossFraction = 1, PowerMargin = 1, CounterattackMargin = 1;
    public const double MaximumOccupationRisk = 25;
}

public enum BotJointPhase
{
    Gathering = 0, AwaitingProtection = 1, Embarking = 2, Transit = 3, FireSupport = 4,
    Landing = 5, Securing = 6, Reinforcing = 7, Returning = 8, Completed = 9, Invalidated = 10
}

// Stage 5'in küçük niyeti. Konum/miktar tahsisi bir ordu soy kimliği değildir.
[Serializable]
public sealed class BotJointOperation
{
    public string enemyTag, stagingId, targetId, currentId, nextId, reasonCode;
    public BotJointPhase phase;
    public int requiredQuantity, quantity, tier, experienceTier, orderId, acceptedTurn;
    public int createdTurn, lastProgressTurn, lastAttemptTurn, waitingSinceTurn, recoveryTurn, wave;
    public int expectedLosses, expectedSurvivors, actualLosses, actualSurvivors, landedQuantity;
    public int productionPending, incomingQuantity, gatheringQuantity, productionDeficit, earliestArrivalPasses, handoffTurn, fireAttempts;
    public long assignmentId, escortPlanId, firePlanId;
    public long assessmentEvidence;
    public bool atSea, hasCombat, actualVictory, reinforcement, targetUncertain, securityUncertain;
    public bool occupationObserved, recoveryUnavailable;
    public double protectionRequired, protectionAssigned, protectionEffective;
    public double loyalty, security, rebellionRisk;
    public BotResolutionState result;
    public ArmyActionKind command;
    public List<string> seaPath = new List<string>();
    public BotJointOperation Copy()
    { var copy = (BotJointOperation)MemberwiseClone(); copy.seaPath = new List<string>(seaPath); return copy; }
}

// Geçici üretim talebi: cephe/çıkarma sahibinin gerçek profili ve toplanma yeri; kayıt DTO'su değildir.
public sealed class BotLandProductionDemand
{
    public long PlanId;
    public string ProvinceId, PurposeCode;
    public int Tier, Quantity, NeededByTurn;
    public double Strength => Quantity * (double)MilitaryTierRules.Strength(Tier, false);
}

public static class BotJointExplanation
{
    public static string Reason(string code)
    {
        if (code != null && code.StartsWith("joint_requires_", StringComparison.Ordinal))
            return "Gelişim aşaması için eksik tesis/araştırma önkoşulu kaydedildi: " + code;
        switch (code)
        {
            case "joint_selected": return "Mevcut savaş için kıyı hedefi ve deniz güzergâhı seçildi; görülmeyen hedef savunması belirsizdir.";
            case "joint_gather": return "Aynı operasyon için uyumlu kara kuvveti ve zamanında üretim bekleniyor.";
            case "joint_protection": return "Bilinen deniz tehdidi veya sıradaki gerçek geçiş için koruma koşulu henüz sağlanmadı.";
            case "joint_accepted": return "Ortak komut kabul edildi; geçiş veya işgal henüz tamamlanmadı.";
            case "joint_progress": return "Yetkili sonuç gerçek konum ve kalan kuvveti doğruladı.";
            case "joint_pending": return "Kabul edilmiş emir bekleniyor; aynı emir tekrarlanmadı.";
            case "joint_fire": return "Kıyı ateşi sonucu bekleniyor; gelecekteki hasar çıkarma gücüne eklenmedi.";
            case "joint_landing_blocked": return "Güncel çıkarma, katılımcı veya kalan kuvvet koşulu yeterli değil.";
            case "joint_beachhead": return "Gerçek çıkarma sonrasında yerel savunma ve işgal güvenliği değerlendiriliyor.";
            case "joint_reinforce": return "Gözlenen köprübaşı açığı için sınırlı, uyumlu ikinci dalga hazırlanıyor.";
            case "joint_handoff": return "Köprübaşı Stage 9 savunmasına ve sonraki Stage 12 kara geçişine bırakıldı.";
            case "joint_return": return "Amaç kapanınca yalnız yasal deniz adımlarıyla geri dönüş deneniyor.";
            case "joint_returned": return "Yetkili sonuç eve gerçek kara dönüşünü doğruladı; ilk istila hedefi tamamlanmış sayılmadı.";
            case "joint_stranded": return "Yasal çıkarma veya dönüş bulunamadı; birlik ve görev korunarak değişen koşullar bekleniyor.";
            case "joint_recovered": return "Açık görevi olmayan taşıma ordusu yeniden operasyona bağlandı.";
            case "joint_retarget": return "Denizdeki ordunun mevcut gücüyle kazanabileceği yeni kıyı hedefi seçildi.";
            case "joint_identity": return "Kuvvet profili veya emir sonucu çözülemedi; eski geçiş tekrar edilmiyor.";
            case "joint_landing_failed": return "Çıkarma işlendi fakat başarılı işgal ve yerleşmiş birlik doğrulanmadı.";
            case "joint_prerequisite": return "Zamanında üretim, kaynak savunması veya ekonomik önkoşul sağlanmıyor; gelişim sonraki aşamaya ait.";
            case "joint_closed": return "Amaç, bekleme veya süre sınırı kapandı; kullanılmamış iç atamalar bırakıldı.";
            case "joint_limit": return "Bu geçişin kıyı, rota veya önizleme kotası doldu; kalan fırsatlar değerlendirilmedi.";
            default: return "Ortak operasyon gerekçe kodu: " + code;
        }
    }
    public static string Format(BotJointOperation data) => data == null ? "" : " Ortak operasyon fazı: "
        + Phase(data.phase) + "; hedef/toplanma/mevcut: " + data.targetId + "/" + data.stagingId + "/" + data.currentId
        + "; gereken/atanan/seviye/deneyim: " + data.requiredQuantity + "/" + data.quantity + "/" + data.tier + "/" + data.experienceTier
        + "; kabul edilmiş gelen/yolda toplanan/kuyruktaki/açık asker: " + data.incomingQuantity + "/" + data.gatheringQuantity + "/" + data.productionPending + "/" + data.productionDeficit
        + "; koruma gereken/atanmış/etkili: " + data.protectionRequired.ToString("0.##") + "/" + data.protectionAssigned.ToString("0.##")
        + "/" + data.protectionEffective.ToString("0.##") + "; gerçek köprübaşı yığını: " + data.landedQuantity + "; takviye dalgası: " + data.wave
        + "; gözlenen sadakat/güvenlik/isyan riski: " + data.loyalty.ToString("0.#") + "/" + data.security.ToString("0.#") + "/" + data.rebellionRisk.ToString("0.#")
        + "; koşullu en erken varış: " + data.earliestArrivalPasses + " çözüm geçişi."
        + (data.targetUncertain || data.securityUncertain ? " Görüş/güvenlik belirsizliği sürüyor." : "");
    static string Phase(BotJointPhase phase)
    {
        switch (phase)
        {
            case BotJointPhase.Gathering: return "toplanma";
            case BotJointPhase.AwaitingProtection: return "koruma bekleme";
            case BotJointPhase.Embarking: return "denize giriş";
            case BotJointPhase.Transit: return "deniz geçişi";
            case BotJointPhase.FireSupport: return "kıyı ateşi bekleme";
            case BotJointPhase.Landing: return "çıkarma";
            case BotJointPhase.Securing: return "köprübaşı değerlendirmesi";
            case BotJointPhase.Reinforcing: return "takviye";
            case BotJointPhase.Returning: return "geri dönüş";
            case BotJointPhase.Completed: return "tamamlandı";
            default: return "geçersizleşti";
        }
    }
}
