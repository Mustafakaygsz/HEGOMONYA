using System;

// Oyun kuralı değildir. İlk değerler kalibre edilmemiştir; birimler Aşama 8 belgesindedir.
public static class BotProductionTuning
{
    public const int EmergencyActionsPerPass = 1;
    public const double BaselinePerHeldProvince = 0;
    public const double ThreatCoverage = 1.25;
    // AoH2 upkeep-capacity model; higher peacetime share is the requested low-upkeep adaptation.
    public const double PeaceMaintenanceShare = .45, WarMaintenanceShare = 1, PersonalityMaintenanceRange = .15;
    public const double LocalPopulationFraction = 1, NetIncomeMargin = .05;
    public static double IncomeMargin(bool atWar) => atWar ? 0 : NetIncomeMargin;
    public const int CostHorizonTurns = 6, EmergencyRunwayTurns = 3;
    public const int EmergencyPurchaseEquivalentTroops = 8, EmergencyPurchaseEquivalentShips = 1;

    // Ülke etiketi kararlı kişilik girdisidir; yükleme veya her tur yeni RNG tüketimiyle değişmez.
    public static double MaintenanceShare(string country, bool atWar)
    {
        uint hash = 2166136261;
        foreach (char ch in country ?? "") hash = unchecked((hash ^ ch) * 16777619);
        return atWar ? WarMaintenanceShare : PeaceMaintenanceShare + (hash % 1000) / 999d * PersonalityMaintenanceRange;
    }
}

// Sınırlı tanılama verisi; aday, emir veya yürütülebilir istek değildir.
[Serializable]
public sealed class BotProductionDecisionSummary
{
    public BotStrategicPosture posture;
    public bool ship, emergency;
    public int tier, quantity, minimumTurns;
    public double need, incrementalUpkeep, quotedUpkeep, projectedNet;
    public double gross, net, actualUpkeep, pendingUpkeep, planningMoney, unavailableMoney;
    public double protectedMoney, outstandingMoney, knownPayments, immediateCashDeficit;
    public BotProductionDecisionSummary Copy() => (BotProductionDecisionSummary)MemberwiseClone();
}

public static class BotProductionExplanation
{
    public static string Reason(string code)
    {
        switch (code)
        {
            case "production_land_selected": return "Bakım bütçesi veya görev açığı için yasal ve sürdürülebilir kara üretimi seçildi.";
            case "production_ship_selected": return "Görünür güncel kıyı tehdidinde doğrulanmış donanma açığı için üretim seçildi.";
            case "production_no_need": return "Mevcut kuvvet ve kabul edilmiş üretim bakım hedefini ve görev ihtiyacını karşılıyor.";
            case "production_no_supported_naval_demand": return "Desteklenen somut deniz ihtiyacı yok; kıyı veya liman varlığı yeterli değil.";
            case "production_inputs_unavailable": return "Tutarlı ülke, finans veya planlama kaynağı hazır değil.";
            case "production_unsustainable": return "Ek bakım sonrası net nakit payı veya acil nakit dayanma sınırı sağlanmıyor.";
            case "production_maintenance_pressure": return "Yetkili finans planında ödenemeyen askerî bakım var.";
            case "production_protected_resources": return "Diğer tahsisler ve korumalar sonrasında yeterli altın veya HP kalmıyor.";
            case "production_level_locked": return "Araştırma veya tamamlanmış askerî tesis önkoşulu sağlanmıyor.";
            case "production_population": return "Yerel nüfusu koruyan miktar sınırı veya gerçek insan gücü yetersiz.";
            case "production_capacity": return "Üretim yeri bekleyen iş nedeniyle bu geçişte kullanılamıyor.";
            case "production_location_danger": return "Görünür aynı-konum düşman kuvveti veya baskın komşu kara tehdidi üretim yerini eliyor.";
            case "production_no_legal_location": return "Mevcut profil, kontrol veya çıkış koşullarında yasal üretim yeri bulunamadı.";
            case "production_command_rejected": return "Güncel doğrulama veya kaynak edinme üretim komutunu reddetti; tekrar denenmedi.";
            case "production_processing_cap": return "Bu geçişin açık üretim işlem sınırına ulaşıldı.";
            default: return "Üretim gerekçe kodu: " + code;
        }
    }
    public static string Format(BotProductionDecisionSummary data)
    {
        if (data == null) return "";
        return " Duruş: " + BotStrategicExplanation.Name(data.posture)
            + "; açık: " + data.need.ToString("0.##") + " profil gücü"
            + (data.quantity > 0 ? "; " + (data.ship ? "gemi" : "asker") + " seviyesi " + data.tier
                + ", adet " + data.quantity + ", en erken " + data.minimumTurns + " üretim fazı" : "")
            + "; ek gelecek bakım " + data.incrementalUpkeep.ToString("0.####")
            + "; bakım sonrası tutucu net " + data.projectedNet.ToString("0.####")
            + (data.emergency ? ". Sınırlı acil savunma politikası." : ".");
    }
}
