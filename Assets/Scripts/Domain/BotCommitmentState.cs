using System;
using System.Collections.Generic;

public enum BotCommitmentKind { Action = 0, Protection = 1 }
public enum BotCommitmentLifetime { Phase = 0, Turn = 1, Persistent = 2 }
public enum BotCommitmentPriority { Discretionary = 0, Normal = 1, Emergency = 2 }
public enum BotCommitmentStatus
{
    Held = 0, Executing = 1, Accepted = 2, Released = 3, Expired = 4,
    Invalidated = 5, Resolved = 6, Rejected = 7, Unknown = 8, Cancelled = 9
}
public enum BotCommitmentFailure
{
    None = 0, InvalidIdentity = 1, Duplicate = 2, InvalidOwner = 3, InvalidRequest = 4,
    MissingEntity = 5, UnsupportedScope = 6, InsufficientResources = 7,
    InsufficientForce = 8, Stale = 9, Busy = 10, Capacity = 11, Coverage = 12
}
public enum BotCommitmentRejectionPolicy { Release = 0, Preserve = 1 }

// Kimlik bellek oturumuyla birlikte anlamlıdır; eski yükleme/oyun kimliği yeniden alınamaz.
public readonly struct BotCommitmentKey
{
    public readonly string SessionId;
    public readonly long Id;
    public BotCommitmentKey(string sessionId, long id) { SessionId = sessionId; Id = id; }
}

[Serializable]
public sealed class BotForceRequirement
{
    public string provinceId;
    public int quantity, tier, experienceTier;
    public bool atSea, transport;
    public BotForceRequirement Copy() => (BotForceRequirement)MemberwiseClone();
}

// Değiştirilebilir çağrı girdisi hizmete alınırken derin kopyalanır.
[Serializable]
public sealed class BotCommitmentRequest
{
    public long planId; // 0: yalnız yaratan fazın geçici sahibi; Phase ömrü zorunlu.
    public BotCommitmentKind kind;
    public BotCommitmentLifetime lifetime;
    public BotCommitmentPriority priority;
    public string purposeCode, reasonCode;
    public double money;
    public float movementPoints, diplomacyPoints;
    public bool overrideEligible; // İleride açık override politikası için niyet; bu sürüm preempt etmez.
    public List<BotForceRequirement> forces = new List<BotForceRequirement>();
    public BotCommitmentRequest Copy()
    {
        var copy = (BotCommitmentRequest)MemberwiseClone();
        copy.forces = forces == null ? null : new List<BotForceRequirement>();
        if (forces != null) foreach (var force in forces) copy.forces.Add(force?.Copy());
        return copy;
    }
}

[Serializable]
public sealed class BotCommitmentEntry
{
    public long id;
    public string countryTag, phaseId, reasonCode;
    public int createdTurn, updatedTurn, allocationTurn, movementOrderId;
    public BotCommitmentStatus status;
    public BotCommitmentRequest request;
    public BotCommitmentEntry Copy()
    { var copy = (BotCommitmentEntry)MemberwiseClone(); copy.request = request.Copy(); return copy; }
}

[Serializable]
public sealed class BotCommitmentSaveState
{
    public string sessionId;
    public long nextId;
    public List<BotCommitmentEntry> entries = new List<BotCommitmentEntry>();
}

public readonly struct BotCommitmentResult
{
    public readonly BotCommitmentFailure Failure;
    public readonly string ReasonCode;
    public readonly BotCommitmentEntry Entry;
    public bool Success => Failure == BotCommitmentFailure.None;
    internal BotCommitmentResult(BotCommitmentFailure failure, string reason, BotCommitmentEntry entry = null)
    { Failure = failure; ReasonCode = reason; Entry = entry?.Copy(); }
}

public readonly struct BotPlanningAvailability
{
    public readonly BotCommitmentFailure Failure;
    public readonly string ReasonCode;
    public readonly double Money;
    public readonly double ProtectedMoney, ActionMoney;
    public readonly float MovementPoints, DiplomacyPoints;
    internal BotPlanningAvailability(BotCommitmentFailure failure, string reason, double money = 0, float hp = 0, float dp = 0,
        double protectedMoney = 0, double actionMoney = 0)
    { Failure = failure; ReasonCode = reason; Money = money; MovementPoints = hp; DiplomacyPoints = dp;
      ProtectedMoney = protectedMoney; ActionMoney = actionMoney; }
}

public static class BotCommitmentLimits
{
    public const int SchemaVersion = 1, PerCountry = 256, TerminalPerCountry = 32, Forces = 8;
    public const int SessionEntries = 8192, IssuedPerPhase = 256;
}

public static class BotCommitmentExplanation
{
    public static string Format(string code)
    {
        switch (code)
        {
            case "commitment_acquired": return "Planlama taahhüdü ayrıldı; oyun kaynağı harcanmadı.";
            case "commitment_resized": return "Taahhüt bütün bileşenleriyle değiştirildi.";
            case "commitment_accepted": return "Komut kabul edildi; kaynak hesabı yetkili oyun sahibine geçti.";
            case "commitment_released": return "İç planlama taahhüdü bırakıldı.";
            case "commitment_expired": return "Taahhüdün açık ömrü doldu.";
            case "commitment_resource_loss": return "Güncel kaynaklar taahhüdü karşılamıyor.";
            case "commitment_stack_changed": return "Birlik konum kimliği değişti; yeniden atama gerekiyor.";
            case "commitment_load_rebind": return "Yüklenen birlik ataması yeniden bağlanmalı.";
            case "commitment_plan_closed": return "Plan artık etkin değil; iç tahsisler bırakıldı.";
            case "commitment_resolved": return "Bağlı hareket emri sonuçlandı.";
            case "commitment_cancelled": return "Yetkili hareket emri iptal edildi.";
            case "commitment_unobserved": return "Kabul edilen emrin nihai sonucu gözlenemedi.";
            case "commitment_command_exception": return "Komut sonucu belirsiz; otomatik tekrar yapılmaz.";
            case "commitment_result_uncorrelated": return "Komut kabul edildi; tekil sipariş kimliği olmadığı için nihai sonuç bağlanamıyor.";
            case "commitment_resources_insufficient": return "Diğer taahhütler ve korumalar sonrasında yeterli kaynak kalmıyor.";
            case "commitment_force_insufficient": return "Diğer atamalar ve korumalar sonrasında yeterli kuvvet kalmıyor.";
            case "commitment_force_missing": return "Beklenen sahip, konum veya birlik profili mevcut değil.";
            case "commitment_coverage_insufficient": return "Taahhüt bu komutun kaynak ve kuvvet kapsamını karşılamıyor.";
            case "commitment_quote_stale": return "Yetkili komut maliyeti değişti; güncel teklif gerekiyor.";
            case "commitment_owner_invalid": return "Ülke, plan veya geçici sahip bu işlem için geçerli değil.";
            case "commitment_not_held": return "Taahhüt kullanılabilir iç tahsis durumunda değil.";
            case "commitment_executing": return "Komut uygulanıyor; yeniden giriş kapalı.";
            case "commitment_command_rejected": return "Komut reddedildi; açık bırakma politikası uygulandı.";
            case "commitment_resolution_failed": return "Kabul edilen hareket emri çözümde başarısız oldu; oyun sahibinin iade kuralı geçerli.";
            default: return "Taahhüt işleminin gerekçe kodu: " + code;
        }
    }
}
