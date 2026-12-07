using System;
using System.Collections.Generic;
using UnityEngine;

public partial class DiplomacyManager
{
    [Serializable]
    public sealed class PeacePactSave
    {
        public string beneficiaryTag, payerTag;
        public int accessUntil, nonAggressionUntil;
    }
    readonly List<PeacePactSave> peaceTreatyPacts = new List<PeacePactSave>();

    public float GetPeaceCountryPower(string tag)
    {
        var economy = EconomyManager.Instance;
        var map = MapManager.Instance;
        return economy == null || map == null ? 1f : GetCountryDiplomaticMetrics(tag, economy, map).Power;
    }
    public int GetPeaceWarNumber(string a, string b)
        => _warDeclarationCounts.TryGetValue(MakeKey(a, b), out int count) ? Mathf.Max(1, count) : 1;

    public void ApplyPeaceTreatyPacts(string beneficiary, string payer, int accessTurns, int pactTurns)
    {
        if (string.IsNullOrEmpty(beneficiary) || string.IsNullOrEmpty(payer) || beneficiary == payer) return;
        if (accessTurns <= 0 && pactTurns <= 0) return;
        int turn = GetCurrentDiplomacyTurn();
        peaceTreatyPacts.Add(new PeacePactSave { beneficiaryTag = beneficiary, payerTag = payer,
            accessUntil = accessTurns > 0 ? turn + accessTurns : 0,
            nonAggressionUntil = pactTurns > 0 ? turn + pactTurns : 0 });
    }

    bool HasPeaceMilitaryAccess(string traveler, string owner)
    {
        int turn = GetCurrentDiplomacyTurn();
        foreach (var pact in peaceTreatyPacts)
            if (pact.beneficiaryTag == traveler && pact.payerTag == owner && turn < pact.accessUntil) return true;
        return false;
    }

    bool HasPeaceNonAggression(string a, string b)
    {
        int turn = GetCurrentDiplomacyTurn();
        foreach (var pact in peaceTreatyPacts)
            if (((pact.beneficiaryTag == a && pact.payerTag == b) ||
                (pact.beneficiaryTag == b && pact.payerTag == a)) && turn < pact.nonAggressionUntil) return true;
        return false;
    }

    public List<PeacePactSave> ExportPeaceTreatyPacts()
    {
        var result = new List<PeacePactSave>();
        int turn = GetCurrentDiplomacyTurn();
        foreach (var pact in peaceTreatyPacts)
            if (pact.accessUntil > turn || pact.nonAggressionUntil > turn)
                result.Add(new PeacePactSave { beneficiaryTag = pact.beneficiaryTag, payerTag = pact.payerTag,
                    accessUntil = pact.accessUntil, nonAggressionUntil = pact.nonAggressionUntil });
        return result;
    }
    public void ImportPeaceTreatyPacts(List<PeacePactSave> saved)
    {
        peaceTreatyPacts.Clear();
        if (saved == null) return;
        foreach (var pact in saved)
            if (pact != null && !string.IsNullOrEmpty(pact.beneficiaryTag) && !string.IsNullOrEmpty(pact.payerTag)
                && pact.beneficiaryTag != pact.payerTag)
                peaceTreatyPacts.Add(new PeacePactSave { beneficiaryTag = pact.beneficiaryTag, payerTag = pact.payerTag,
                    accessUntil = pact.accessUntil, nonAggressionUntil = pact.nonAggressionUntil });
    }
}
