using System;

// Yalnız Stage 5 kısa kanıtı. Çalıştırılabilir emir veya ikinci battle queue değildir.
[Serializable]
public sealed class BotLandAttackDecision
{
    public int quantity, tier, experienceTier, sourceRetained, sourceProtected;
    public float morale;
    public string defenderTag;
    public int defenderQuantity, defenderTier, defenderExperience;
    public float defenderMorale;
    public float attackerPower, defenderPower;
    public int expectedLosses, expectedSurvivors;
    public double targetValue, expectedLossValue, score;
    public int observedPopulation;
    public bool populationKnown;
    public bool recapture, capital, expectsOccupation, hasActualOutcome, actualVictory;
    public int actualAttackerLosses, actualDefenderLosses, actualSurvivors;
    public string actualController;
    public BotLandAttackDecision Copy() => (BotLandAttackDecision)MemberwiseClone();
}

public static class BotLandAttackPolicy
{
    public const string Category = "legal_land_attack";
    // Kalibre edilmemiş politika; oyun matematiği değildir.
    // Compatibility constants; tactical order counts are governed by quoted movement costs.
    public const int Sources = int.MaxValue, Pairs = int.MaxValue, Previews = int.MaxValue, Orders = int.MaxValue, Attempts = int.MaxValue, MinimumSurvivors = 1, QuantitySteps = 4;
    public const double MaximumLossFraction = 1, MinimumPowerRatio = 1;
    public const double BaseTargetValue = 4, RecaptureValue = 4, CapitalValue = 2;
    public const double ThreatRemovalValue = 2;
    public const double PopulationScale = 100000, MaximumPopulationValue = 2;
    public const double LossBudgetInBasicUnits = 8, PointWeight = .5, CommitmentWeight = .5;
    public const double MinimumScore = 0;
}

public static class BotLandAttackExplanation
{
    public static string Reason(string code)
    {
        switch (code)
        {
            case "attack_selected": return "Ortak hesap ve kaynak koruması uygun olduğundan yasal kara saldırısı seçildi.";
            case "attack_no_target": return "Mevcut savaşta uygun komşu kara hedefi yok.";
            case "attack_source_protected": return "Kaynak savunması veya mevcut kuvvet ataması sevke izin vermiyor.";
            case "attack_unknown_defense": return "Hedef savunması tam gözlenemiyor; boş kabul edilmedi.";
            case "attack_unfavorable": return "Ortak savaş hesabı bu miktar için kabul edilebilir sonuç vermiyor.";
            case "attack_insufficient_force": return "Mevcut güvenli sevk miktarı, ortak hesapta zafer veya yararlı kalan kuvvet için yetersiz.";
            case "attack_value_cost": return "Hedef tercihi beklenen kayıp ve anlık maliyeti karşılamıyor.";
            case "attack_wait_points": return "Diğer taahhütlerden sonra yeterli hareket puanı kalmıyor.";
            case "attack_front_owned": return "Bu kuvvet veya hedef etkin cephe operasyonunun sahipliğinde; bağımsız saldırı seçilmedi.";
            case "attack_pending": return "İlgili kuvvet veya hedef kabul edilmiş bir emre bağlı.";
            case "attack_participants": return "Birden çok düşman yığınının kaldığı hedefte güvenli işgal varsayılmadı.";
            case "attack_illegal": return "Güncel ortak kara saldırısı koşulları sağlanmıyor.";
            case "attack_changed": return "Gönderim öncesinde saldırı kanıtı değişti; eski aday kullanılmadı.";
            case "attack_rejected": return "Saldırı komutu reddedildi; geçici taahhüt bırakıldı.";
            case "attack_limit": return "Bu geçişin açık saldırı veya değerlendirme sınırına ulaşıldı.";
            case "attack_inputs": return "Savunma veya dünya okuması hazır değil.";
            default: return "Kara saldırısı gerekçesi: " + code;
        }
    }
    public static string Format(BotLandAttackDecision data)
    {
        if (data == null) return "";
        return " Sevk: " + data.quantity + " seviye " + data.tier + ", deneyim " + data.experienceTier
            + "; savunucu " + (data.defenderTag ?? "yok") + ": " + data.defenderQuantity
            + " seviye " + data.defenderTier + ", deneyim " + data.defenderExperience
            + ". Anlık tahmini kayıp/kalan: " + data.expectedLosses + "/" + data.expectedSurvivors
            + "; kaynakta kalan/korunan: " + data.sourceRetained + "/" + data.sourceProtected
            + "; zaferde yetkili işgal beklentisi: " + (data.expectsOccupation ? "var" : "yok")
            + ". Tahmin kuyruk öncesidir; sonraki dünya değişimleri sonucu değiştirebilir."
            + (data.hasActualOutcome ? " Gerçek karşılaşma: " + (data.actualVictory ? "zafer" : "geri püskürtülme")
                + "; saldıran/savunucu kaybı: " + data.actualAttackerLosses + "/" + data.actualDefenderLosses
                + "; hayatta kalan: " + data.actualSurvivors + "; gerçek denetleyici: " + data.actualController + "." : "");
    }
}
