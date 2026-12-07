using System;
using UnityEngine;

public partial class ArmyManager
{
    public static event Action<string, int> OnTroopsDisbanded;

    [Header("Ordu Dağıtma")]
    [SerializeField, Min(0f), InspectorName("Dağıtma HP Maliyeti")]
    [Tooltip("Her onaylanan dağıtma işleminin sabit HP maliyeti; asker miktarından bağımsızdır.")]
    private float disbandHPCost = 1f;

    public float DisbandHPCost => float.IsNaN(disbandHPCost) || float.IsInfinity(disbandHPCost)
        ? 1f : ActionPointRules.OneDecimal(Mathf.Max(0f, disbandHPCost));

    public int GetDisbandableTroops(string provinceId, string actorTag)
    {
        if (string.IsNullOrEmpty(provinceId) || string.IsNullOrEmpty(actorTag)) return 0;
        ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
        if (province == null || (!province.IsLand && !province.IsSea)) return 0;
        // Mevcut doğrudan/rota emirlerine ayrılan askerleri koru.
        return GetAvailableTroopsForCountry(provinceId, actorTag);
    }

    /// <summary>
    /// Karada askerler bulundukları vilayetin (yabancıysa yabancının) nüfusuna
    /// döner. Denizde nüfus eklenmez. Başka ülkenin birliklerine dokunulmaz.
    /// </summary>
    bool disbandInProgress;
    public bool TryDisbandTroops(string provinceId, string actorTag, int amount, out string reason)
    {
        reason = "Dağıtma işlemi sürüyor.";
        if (disbandInProgress) return false;
        disbandInProgress = true;
        try { return TryDisbandTroopsCore(provinceId, actorTag, amount, out reason); }
        finally { disbandInProgress = false; }
    }

    bool TryDisbandTroopsCore(string provinceId, string actorTag, int amount, out string reason)
    {
        reason = "";
        if (string.IsNullOrEmpty(provinceId) || string.IsNullOrEmpty(actorTag))
        { reason = "Geçerli bir vilayet ve ordu seçin."; return false; }
        if (TurnManager.Instance != null && TurnManager.Instance.IsTransitioning)
        { reason = "Tur işlenirken ordu dağıtılamaz."; return false; }
        ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
        ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(provinceId);
        if (province == null || runtime == null || (!province.IsLand && !province.IsSea)
            || string.IsNullOrEmpty(actorTag))
        { reason = "Geçerli bir vilayet ve ordu seçin."; return false; }
        if (amount <= 0 || amount > GetDisbandableTroops(provinceId, actorTag))
        { reason = "Dağıtılabilecek asker miktarı yetersiz; hareket emrindeki askerler ayrı tutulur."; return false; }
        if (province.IsLand && (long)runtime.Population + amount > int.MaxValue)
        { reason = "Vilayet nüfusu üst sınırına ulaşıldı."; return false; }

        float cost = DisbandHPCost;
        CountryActionPoints points = CountryActionPoints.Current;
        if (cost > 0f && (points == null || !points.TrySpendHP(actorTag, cost)))
        { reason = "Ordu dağıtmak için yeterli HP yok."; return false; }
        int paidTurn = points != null ? points.RenewedTurn : 0;
        bool removed = province.IsSea
            ? RemoveSeaTroops(provinceId, actorTag, amount)
            : RemoveLandTroops(provinceId, actorTag, amount);
        if (!removed)
        {
            if (cost > 0f) points?.RefundHP(actorTag, cost, paidTurn);
            reason = "Ordu miktarı değişti; yeniden seçim yapın.";
            return false;
        }
        if (province.IsLand) runtime.Population += amount;
        OnTroopsDisbanded?.Invoke(provinceId, amount);
        MapManager.Instance?.RefreshMapMode();
        return true;
    }
}
