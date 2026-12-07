using System;
using System.Collections.Generic;

// Politika varsayılanlarıdır; oyun kuralı ve kalibre edilmiş denge değerleri değildir.
public static class BotDiplomaticTuning
{
    public const string Category = "diplomatic_strategy", Preparation = "war_preparation", Gather = "preparation_gather";
    public const int MinimumPreparationTurns = 5, Partners = 8, WarPairs = 6, Donors = 4;
    public const int RetryTurns = 8, SuccessTurns = 4, Attempts = 3, MaximumPlanAge = 20;
    public const int MaximumQuantity = 128, MinimumSurvivors = 4;
    public const double SurpriseShare = .35, PowerMargin = 1.5, MaximumLossShare = .25;
    public static int WarRelationThreshold(string country)
    {
        uint hash = 2166136261;
        foreach (char ch in country ?? "") hash = unchecked((hash ^ ch) * 16777619);
        return -40 - (int)(hash % 21);
    }
}

public enum BotWarWarningChoice { Unannounced = 0, AwaitingUltimatum = 1 }

[Serializable]
public sealed class BotDiplomaticAttempt
{
    public string targetTag, purposeCode;
    public DiplomaticActionKind action;
    public int attemptedTurn, retryAfterTurn, rejections, relationBand;
    public BotDiplomaticAttempt Copy() => (BotDiplomaticAttempt)MemberwiseClone();
}

[Serializable]
public sealed class BotDiplomaticMemory
{
    public int lastPolicyTurn, nextWarSelectionTurn;
    public string lastReason, lastWarReason;
    public List<BotDiplomaticAttempt> attempts = new List<BotDiplomaticAttempt>();
    public BotDiplomaticMemory Copy()
    {
        var copy = (BotDiplomaticMemory)MemberwiseClone(); copy.attempts = new List<BotDiplomaticAttempt>();
        if (attempts != null) foreach (var item in attempts) copy.attempts.Add(item.Copy());
        return copy;
    }
}

[Serializable]
public sealed class BotWarPreparationMemory
{
    public string targetTag, stagingId, objectiveId, reasonCode;
    public int earliestDeclarationTurn, lastAssessedTurn, lastProgressTurn, requiredQuantity;
    public int tier, experienceTier, presentQuantity, pendingQuantity, retainedQuantity, retainedDeficit, declaredTurn, declarationAttempts;
    public long gatheringPlanId, operationPlanId;
    public BotWarWarningChoice warningChoice;
    public bool ready, opponentStrengthIncomplete;
    public BotWarPreparationMemory Copy() => (BotWarPreparationMemory)MemberwiseClone();
}

[Serializable]
public sealed class BotDiplomaticDecisionSummary
{
    public string benefitCode;
    public long needPlanId;
    public int creationTurn, earliestDeclarationTurn, requiredQuantity, presentQuantity, pendingQuantity;
    public bool incoming, accepted, acceptanceUnknown, ready, opponentStrengthIncomplete;
    public BotWarWarningChoice warningChoice;
    public BotDiplomaticDecisionSummary Copy() => (BotDiplomaticDecisionSummary)MemberwiseClone();
}

internal static class BotDiplomaticValidation
{
    internal static bool Memory(BotDiplomaticMemory data, int turn)
    {
        if (data == null) return true; // Önceki şemalar.
        if (data.lastPolicyTurn < 0 || data.lastPolicyTurn > turn || data.nextWarSelectionTurn < 0
            || data.lastReason != null && !BotMemoryValidation.Code(data.lastReason)
            || data.lastWarReason != null && !BotMemoryValidation.Code(data.lastWarReason)
            || data.attempts == null || data.attempts.Count > BotDiplomaticTuning.Partners) return false;
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in data.attempts)
            if (a == null || !BotMemoryValidation.Identity(a.targetTag) || !targets.Add(a.targetTag)
                || !BotMemoryValidation.Code(a.purposeCode) || !BotMemoryValidation.EnumRange((int)a.action, (int)DiplomaticActionKind.LeaveAlliance)
                || a.attemptedTurn < 1 || a.attemptedTurn > turn || a.retryAfterTurn < a.attemptedTurn
                || a.rejections < 0 || a.rejections > BotDiplomaticTuning.Attempts || a.relationBand < -10 || a.relationBand > 10) return false;
        return true;
    }
    internal static bool Preparation(BotWarPreparationMemory data, BotPlanMemory plan, int turn)
    {
        if (data == null) return true;
        return plan.categoryCode == BotDiplomaticTuning.Preparation && plan.preparationTargetCountryTag == data.targetTag
            && BotMemoryValidation.Identity(data.targetTag) && data.targetTag != plan.countryTag
            && BotMemoryValidation.Identity(data.stagingId) && BotMemoryValidation.Identity(data.objectiveId)
            && BotMemoryValidation.Code(data.reasonCode)
            && (long)data.earliestDeclarationTurn == (long)plan.createdTurn + BotDiplomaticTuning.MinimumPreparationTurns
            && data.lastAssessedTurn >= plan.createdTurn && data.lastAssessedTurn <= turn
            && data.lastProgressTurn >= plan.createdTurn && data.lastProgressTurn <= turn
            && data.requiredQuantity > 0
            && data.presentQuantity >= 0 && data.pendingQuantity >= 0 && data.retainedQuantity >= 0 && data.retainedDeficit >= 0 && data.tier >= 1 && data.tier <= 3
            && data.experienceTier >= 0 && data.experienceTier <= 3
            && data.declaredTurn >= 0 && data.declaredTurn <= turn
            && (data.declaredTurn == 0 || data.declaredTurn >= data.earliestDeclarationTurn)
            && data.gatheringPlanId >= 0 && data.operationPlanId >= 0
            && data.declarationAttempts >= 0 && data.declarationAttempts <= BotDiplomaticTuning.Attempts
            && BotMemoryValidation.EnumRange((int)data.warningChoice, 1);
    }
    internal static bool Decision(BotDiplomaticDecisionSummary data) => data == null
        || BotMemoryValidation.Code(data.benefitCode) && data.needPlanId >= 0 && data.creationTurn >= 0 && data.earliestDeclarationTurn >= data.creationTurn
            && data.requiredQuantity >= 0 && data.presentQuantity >= 0 && data.pendingQuantity >= 0
            && BotMemoryValidation.EnumRange((int)data.warningChoice, 1);
}

public static class BotDiplomaticExplanation
{
    public static string Reason(string code)
    {
        switch (code)
        {
            case "dip_access_route": return "Mevcut sevk niyetinin sıradaki kara geçişi gerçek erişim istiyor.";
            case "dip_partner_maintenance": return "Kullanılan ortakla ilişki, gerekli anlaşmayı desteklemek için iyileştiriliyor.";
            case "dip_rival_pressure": return "Sınırdaki rakiple ilişki savaş hazırlığı için kötüleştiriliyor.";
            case "dip_exposure_reduction": return "Mevcut savaş veya toparlanma sırasında başka bir sınırda saldırmazlık değerlendiriliyor.";
            case "dip_allied_corridor": return "Ortak savaş ve gerekli kara geçişi ittifakı destekliyor; yabancı askerler hazır destek sayılmıyor.";
            case "dip_no_supported_benefit": return "Güncel ihtiyaç yeni bir diplomatik işlem gerektirmiyor; ilişki kötüleştirme için de desteklenen yarar yok.";
            case "dip_offer_conflict": return "Teklif mevcut savaş hazırlığıyla çelişiyor.";
            case "dip_offer_applied": return "Gelen teklif ortak kabul ve gerçek anlaşma uygulaması üzerinden sonuçlandı.";
            case "dip_offer_rejected": return "Gelen teklif güncel uygunluk veya stratejik ihtiyaç nedeniyle reddedildi.";
            case "prep_selected": return "Gözlenen kara hedefi için kalıcı hazırlık seçildi; henüz savaş ilan edilmedi.";
            case "prep_no_target": return "Sınırlı ve gözleme dayalı değerlendirme yeni savaş için uygun kara hedefi bulmadı.";
            case "prep_processing_limit": return "Mevcut açık plan sınırı yeni hazırlık ve toplama niyetine yer bırakmıyor.";
            case "prep_legacy_intent_retired": return "Süresi ve hazırlık kanıtı olmayan eski hedef işareti yürütme yetkisi vermedi; mevcut planın diğer işi korundu.";
            case "prep_minimum_turns": return "Beş tamamlanmış oyun turu henüz geçmedi.";
            case "prep_force_wait": return "Korunan savunma dışında yeterli hazır ve kullanılabilir kuvvet yok.";
            case "prep_ready": return "Güncel kara hazırlığı yeterli; süre ve diğer ilan koşulları ayrıca denetlenir.";
            case "prep_information_wait": return "Gerekli hedef veya yakın karşı kuvvet gözlemi eksik; bilinmeyen kuvvet sıfır sayılmadı.";
            case "prep_economy_wait": return "Güncel bakım, üretim yükü veya nakit dayanma süresi yeni savaşı desteklemiyor.";
            case "prep_supply_wait": return "Sınırlı yasal toplama ve sürdürülebilir üretim önizlemesi gereken kuvveti doğrulamadı.";
            case "prep_unchanged_failure": return "Önceki kapanan hazırlığın kuvvet ve ihtiyaç kanıtı değişmedi; sayaç ve uyarı tercihi yeniden üretilmedi.";
            case "prep_defense_wait": return "Ulusal savunma veya mevcut savaş yeni savaşa öncelikli.";
            case "prep_ultimatum_pending": return "Uyarı tercihi saklandı; gerçek ültimatom mekaniği bağlanmadan bu plan ilan veremez.";
            case "prep_surprise_selected": return "Önceden uyarılmayan ilan tercihi saklandı; beş tur şartı geçerlidir.";
            case "prep_treaty_closed": return "Hedefle anlaşma veya değişen amaç savaş hazırlığını kapattı.";
            case "prep_purpose_closed": return "İlişki normalleştiği için önceki düşmanca hazırlık amacı kapatıldı.";
            case "prep_peace_cooldown": return "Yetkili barış sonrası yeniden savaş değerlendirme süresi devam ediyor.";
            case "prep_invalid": return "Hedef, denetim, profil veya kara yaklaşımı artık hazırlık amacını desteklemiyor.";
            case "prep_timeout": return "Sınırlı hazırlık süresi doldu; plan ve kendi iç niyetleri kapatıldı.";
            case "prep_war_applied": return "Ortak komut gerçek savaşı oluşturdu; askerî planlama mevcut cephe sahibine geçer.";
            case "prep_existing_war": return "Savaş zaten var; yeni ilan gönderilmeden hazırlık kapatıldı.";
            case "prep_active_war": return "Aktif savaşlar sürerken yeni savaş hazırlığı yapılmaz; kuvvetler mevcut cephelere ayrılır.";
            case "prep_declaration_rejected": return "İlan reddedildi; geçici kaynak taahhüdü bırakıldı.";
            default: return "Diplomatik karar gerekçesi: " + code;
        }
    }
    public static string Format(BotDiplomaticDecisionSummary data) => data == null ? ""
        : (data.creationTurn > 0 ? " Hazırlık başlangıcı/en erken ilan: " + data.creationTurn + "/" + data.earliestDeclarationTurn
            + "; gereken/hazır/kuyruk: " + data.requiredQuantity + "/" + data.presentQuantity + "/" + data.pendingQuantity + "." : "")
            + (data.acceptanceUnknown ? " Kabul belirsizdir." : "")
            + (data.opponentStrengthIncomplete ? " Rakibin ülke çapındaki toplam kuvveti bilinmiyor." : "");
}
