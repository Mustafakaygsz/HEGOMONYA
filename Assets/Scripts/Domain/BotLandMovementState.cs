using System;
using System.Collections.Generic;

public enum BotLandStepStatus { Ready = 0, Pending = 1, Arrived = 2, Failed = 3, Cancelled = 4, Unobserved = 5 }

public static class BotLandMovementPolicy
{
    // Kalibre edilmemiş işleme politikası; yetkili oyun sınırı değildir.
    public const int Destinations = int.MaxValue, Sources = int.MaxValue, RouteSearches = int.MaxValue, VisitedLocations = 512;
    public const int OrdersPerPass = int.MaxValue, OpenPlans = BotMemoryLimits.OpenPlans, RouteLocations = 64;
    public const int BlockedTurns = 3, FailureRetries = 2;
    public const string Category = "safe_land_redeployment", Demand = "province_defense", Front = "front_redeployment";
}

// Aşama 5 planına ait küçük niyet. Yığın soy kimliği değildir; gerçek komut ID'si
// bir adımın miktar/profil tahsisinin konum değişimini kanıtlar.
[Serializable]
public sealed class BotLandMovementMemory
{
    public string purposeCode = BotLandMovementPolicy.Demand;
    public string sourceId, currentId, destinationId, nextId, reasonCode;
    public int quantity, tier, experienceTier, orderId, acceptedTurn, lastProgressTurn, lastAttemptTurn;
    public int blockedSinceTurn, failureRetries;
    public long commitmentId;
    public long failedEvidence;
    public BotLandStepStatus stepStatus;
    public bool orderIsRoute;
    public List<string> remainingPath = new List<string>();
    public BotLandMovementMemory Copy()
    { var copy = (BotLandMovementMemory)MemberwiseClone(); copy.remainingPath = new List<string>(remainingPath); return copy; }
}

// Kayıt, zaten hesaplanmış kısa kanıttır; açıklama için yeniden rota aranmaz.
[Serializable]
public sealed class BotLandMovementDecision
{
    public int quantity, tier, experienceTier, retainedProtection, minimumArrivalPasses;
    public double requiredCapability, satisfiedCapability, acceptedIncomingCapability, unmetCapability;
    public bool mergesOnArrival;
    public bool arrivalEstimateKnown;
    public BotLandMovementDecision Copy() => (BotLandMovementDecision)MemberwiseClone();
}

public static class BotLandMovementExplanation
{
    public static string Reason(string code)
    {
        switch (code)
        {
            case "land_selected": return "Gerçek yerel savunma ihtiyacına güvenli kara takviyesi seçildi.";
            case "land_wait_production": return "Kabul edilmiş üretimin tamamlanması bekleniyor; henüz fiziksel kuvvet veya varış sayılmıyor.";
            case "land_accepted": return "Bir sonraki kara adımı kabul edildi; varış henüz gerçekleşmedi.";
            case "land_arrived": return "Yetkili hareket sonucu hedefe varışı doğruladı.";
            case "land_progress": return "Yetkili hareket sonucu ara konuma ilerlemeyi doğruladı.";
            case "land_wait_points": return "Yasal adım için ayrılabilir ülke hareket puanı bekleniyor.";
            case "land_source_protected": return "Güncel kaynak savunması ayrılışa izin vermiyor.";
            case "land_no_releasable_force": return "Güvenle bırakılabilecek uyumlu kara kuvveti yok.";
            case "land_route_unsafe": return "Rota için yeterli güvenlik ve görüş kanıtı yok.";
            case "land_route_access": return "Kara bağlantısı var; güncel erişim, profil veya muharebe kısıtı güvenli sevke izin vermiyor.";
            case "land_no_route": return "Sınırlı kara bağlantısı aramasında rota bulunamadı.";
            case "land_limit": return "Bu geçişin aday, rota veya emir sınırına ulaşıldı; açık ihtiyaç sürüyor.";
            case "land_need_closed": return "Hedefte desteklenen açık ihtiyaç kalmadı; sevk planı kapatıldı.";
            case "land_pending": return "Kabul edilmiş hareket sürüyor; yinelenen emir verilmedi.";
            case "land_emergency_priority": return "Kabul edilmiş emri değiştirmeden acil savunma ihtiyacına emir önceliği veriliyor.";
            case "land_unobserved": return "Emrin nihai sonucu gözlenemedi; konum tahmin edilmedi ve emir tekrarlanmadı.";
            case "land_retry_limit": return "Gerçek turlarla izlenen ilerlemesizlik veya ret sınırı doldu.";
            case "land_force_changed": return "Tahsis edilen konumun gerçek miktar veya profili artık uyumlu değil.";
            case "land_rejected": return "Yetkili kara hareketi reddedildi; geçici taahhüt bırakıldı.";
            default: return "Kara sevk planının gerekçe kodu: " + code;
        }
    }
    public static string Format(BotLandMovementDecision data)
        => data == null ? "" : " Miktar/seviye/deneyim: " + data.quantity + "/" + data.tier + "/" + data.experienceTier
            + "; kaynakta korunan: " + data.retainedProtection
            + (data.arrivalEstimateKnown ? "; en erken varış: " + data.minimumArrivalPasses + " hareket çözümü (koşullu)."
                : "; varış süresi doğrulanamadı.")
            + (data.mergesOnArrival ? " Varışta mevcut uyumlu yığınla ortak kurala göre birleşir." : "");
}
