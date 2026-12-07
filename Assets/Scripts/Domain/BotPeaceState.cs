using System;
using System.Collections.Generic;

// Yalnız girişimler ve son azaltma turu saklanır; savaş, masa, birlik ve kabul edilmiş
// komut kayıtları kendi yetkili oyun sahiplerinde kalır.
public static class BotPeacePolicyLimits
{
    public const int Attempts = 64;
}

[Serializable]
public sealed class BotPeaceAttempt
{
    public string opponentTag, reasonCode;
    public int startedTurn, attemptedTurn;
    public BotSubmissionState submission;
    public BotPeaceAttempt Copy() => (BotPeaceAttempt)MemberwiseClone();
}

[Serializable]
public sealed class BotPeaceMemory
{
    public int lastDemobilizationTurn;
    public List<BotPeaceAttempt> attempts = new List<BotPeaceAttempt>();
    public BotPeaceMemory Copy()
    {
        var copy = (BotPeaceMemory)MemberwiseClone();
        copy.attempts = new List<BotPeaceAttempt>();
        if (attempts != null) foreach (var attempt in attempts) copy.attempts.Add(attempt.Copy());
        return copy;
    }
}

[Serializable]
public sealed class BotPeaceDecisionSummary
{
    public string opponentTag;
    public int startedTurn, budget, demandPoints, quantity;
    public bool reparations, militaryAccess, nonAggression, atSea;
    public double maintenanceDelta;
    public List<string> provinceIds = new List<string>();
    public BotPeaceDecisionSummary Copy()
    {
        var copy = (BotPeaceDecisionSummary)MemberwiseClone();
        copy.provinceIds = provinceIds == null ? null : new List<string>(provinceIds);
        return copy;
    }
}

internal static class BotPeaceValidation
{
    internal static bool Decision(BotPeaceDecisionSummary data)
    {
        if (data == null || data.startedTurn < 0 || data.budget < 0 || data.demandPoints < 0
            || data.demandPoints > data.budget
            || data.quantity < 0 || double.IsNaN(data.maintenanceDelta) || double.IsInfinity(data.maintenanceDelta)
            || data.provinceIds == null || data.provinceIds.Count > 4
            || !string.IsNullOrEmpty(data.opponentTag) && !BotMemoryValidation.Identity(data.opponentTag)) return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in data.provinceIds)
            if (!BotMemoryValidation.Identity(id) || !ids.Add(id)) return false;
        return true;
    }
    internal static bool Memory(BotPeaceMemory data, int turn)
    {
        if (data == null) return true;
        if (data.lastDemobilizationTurn < 0 || data.lastDemobilizationTurn > turn
            || data.attempts == null || data.attempts.Count > BotPeacePolicyLimits.Attempts) return false;
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attempt in data.attempts)
            if (attempt == null || !BotMemoryValidation.Identity(attempt.opponentTag)
                || !BotMemoryValidation.Code(attempt.reasonCode)
                || attempt.startedTurn < 1 || attempt.startedTurn > attempt.attemptedTurn
                || attempt.attemptedTurn > turn
                || !BotMemoryValidation.EnumRange((int)attempt.submission, (int)BotSubmissionState.Unknown)
                || !identities.Add(attempt.opponentTag + ":" + attempt.startedTurn)) return false;
        return true;
    }
}
