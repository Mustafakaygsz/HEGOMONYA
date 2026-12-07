using System;
using System.Collections.Generic;
using UnityEngine;

public sealed partial class WarManager
{
    [Header("BarÄ±ÅŸ MasasÄ± - Sivil KayÄ±plar")]
    [SerializeField, Range(0f, 1f)] float peacePopulationLossRate = .10f;
    [SerializeField, Range(0f, 1f)] float peaceEconomyLossRate = .15f;
    readonly Dictionary<string, int> negotiationPoints = new Dictionary<string, int>();
    readonly List<double> negotiationLogEconomy = new List<double>();
    readonly List<double> negotiationLogPopulation = new List<double>();
    float nextNegotiationRefresh;
    long negotiationFinanceRevision = long.MinValue;
    public int NegotiationRevision { get; private set; }
    public static event Action<string, string> OnPeaceConferenceReady;

    void Update()
    {
        if (Time.unscaledTime < nextNegotiationRefresh) return;
        RefreshNegotiationPoints();
    }

    public void RefreshNegotiationPoints()
    {
        nextNegotiationRefresh = Time.unscaledTime + .5f;
        var map = MapManager.Instance;
        var economy = EconomyManager.Instance;
        if (map == null || economy == null) return;
        if (negotiationFinanceRevision == FinanceWorldRevision.Value) return;
        negotiationLogEconomy.Clear();
        negotiationLogPopulation.Clear();
        foreach (var p in map.GetAllProvinces())
        {
            if (p == null || !p.IsLand) continue;
            var r = economy.GetProvince(p.id);
            double e = Math.Max(0, r != null ? r.Economy : p.ekonomi);
            double n = Math.Max(0, r != null ? r.Population : p.nufus);
            negotiationLogEconomy.Add(Math.Log(1d + e));
            negotiationLogPopulation.Add(Math.Log(1d + n));
        }
        negotiationLogEconomy.Sort();
        negotiationLogPopulation.Sort();
        double lowE = PeaceNegotiationRules.QuantileSorted(negotiationLogEconomy, .01d);
        double highE = PeaceNegotiationRules.QuantileSorted(negotiationLogEconomy, .99d);
        double lowP = PeaceNegotiationRules.QuantileSorted(negotiationLogPopulation, .01d);
        double highP = PeaceNegotiationRules.QuantileSorted(negotiationLogPopulation, .99d);
        bool changed = false;
        foreach (var p in map.GetAllProvinces())
        {
            if (p == null || !p.IsLand) continue;
            var r = economy.GetProvince(p.id);
            double v = PeaceNegotiationRules.LogProvinceValue(r != null ? r.Economy : p.ekonomi,
                r != null ? r.Population : p.nufus, lowE, highE, lowP, highP);
            // The robust log score already lies in [0,1]; do not stretch it
            // again using the extreme provinces' composite scores.
            int points = PeaceNegotiationRules.ProvincePoints(v, 0d, 1d);
            if (!negotiationPoints.TryGetValue(p.id, out int old) || old != points) changed = true;
            negotiationPoints[p.id] = points;
        }
        if (changed) NegotiationRevision++;
        negotiationFinanceRevision = FinanceWorldRevision.Value;
    }

    public int GetNegotiationPoints(string provinceId)
        => provinceId != null && negotiationPoints.TryGetValue(provinceId, out int value) ? value : 1;

    void InitializePeaceConference(WarState war)
    {
        if (war == null || war.peaceInitialized) return;
        var diplomacy = DiplomacyManager.Instance;
        var economy = EconomyManager.Instance;
        if (diplomacy == null || economy == null || MapManager.Instance == null) return;
        war.firstStartingPower = diplomacy.GetPeaceCountryPower(war.firstTag);
        war.secondStartingPower = diplomacy.GetPeaceCountryPower(war.secondTag);
        war.firstPeaceIncome = EstimatePeaceIncome(war.firstTag, economy);
        war.secondPeaceIncome = EstimatePeaceIncome(war.secondTag, economy);
        war.accessTurns = PeaceNegotiationRules.Duration(war.firstTag, war.secondTag, war.startedTurn, "access");
        war.pactTurns = PeaceNegotiationRules.Duration(war.firstTag, war.secondTag, war.startedTurn, "pact");
        war.peaceInitialized = true;
    }

    static float EstimatePeaceIncome(string tag, EconomyManager economy)
    {
        float income = 0;
        foreach (string id in economy.GetOwnedProvinces(tag)) income += economy.GetProvince(id)?.GetTaxIncome() ?? 0;
        return (float)System.Math.Max(0d, income * economy.GetManagementBudget(tag).taxRate);
    }

    void RecordPeaceCivilianLosses(WarState war, ArmyManager.CombatReport report)
    {
        var province = MapManager.Instance?.GetProvince(report.toId);
        var runtime = EconomyManager.Instance?.GetProvince(report.toId);
        if (province == null || !province.IsLand || runtime == null) return;
        string owner = province.OwnerTag;
        if (owner != war.firstTag && owner != war.secondTag) return;
        double troops = Math.Max(0, report.attackerSent) + (double)Math.Max(0, report.defenderInitial);
        int populationLoss = (int)Math.Min(Math.Max(0, runtime.Population), Math.Round(troops * peacePopulationLossRate));
        float economyLoss = Mathf.Min(Mathf.Max(0, runtime.Economy), (float)(troops * peaceEconomyLossRate));
        runtime.Population -= populationLoss;
        runtime.Economy -= economyLoss;
        if (owner == war.firstTag)
        { war.firstPopulationLoss += populationLoss; war.firstEconomyLoss += economyLoss; }
        else
        { war.secondPopulationLoss += populationLoss; war.secondEconomyLoss += economyLoss; }
    }

    public bool TryGetPeaceConference(string a, string b, out PeaceConferenceView view)
    {
        view = null;
        if (!TryGetWar(a, b, out WarState war) || DiplomacyManager.Instance?.IsAtWar(a, b) != true) return false;
        war = war.CopyForRead();
        EnsureWarBaselines(war);
        InitializePeaceConference(war);
        var economy = EconomyManager.Instance;
        var map = MapManager.Instance;
        if (economy == null || map == null || !war.peaceInitialized) return false;
        if (negotiationPoints.Count == 0) RefreshNegotiationPoints();
        TryGetWarScore(war.firstTag, war.secondTag, out float score);
        string winner = !string.IsNullOrEmpty(war.forcedPeaceWinner) ? war.forcedPeaceWinner
            : score >= 0 ? war.firstTag : war.secondTag;
        string loser = winner == war.firstTag ? war.secondTag : war.firstTag;
        int countryPoints = 0, occupied = 0;
        foreach (string id in economy.GetOwnedProvinces(loser))
        {
            var p = map.GetProvince(id);
            if (p == null || !p.IsLand) continue;
            countryPoints += GetNegotiationPoints(id);
            if (p.ControllerTag == winner) occupied += GetNegotiationPoints(id);
        }
        double winnerPower = winner == war.firstTag ? war.firstStartingPower : war.secondStartingPower;
        double loserPower = winner == war.firstTag ? war.secondStartingPower : war.firstStartingPower;
        double share = PeaceNegotiationRules.TerritoryShare(winnerPower, loserPower,
            DiplomacyManager.Instance.GetPeaceWarNumber(a, b));
        string player = CountryManager.Instance?.PlayerTag;
        string bot = player == a ? b : a;
        bool ready = !string.IsNullOrEmpty(war.forcedPeaceWinner) ||
            ((player == a || player == b) ? ShouldBotAcceptPeaceOffer(war, bot, player) : war.conferenceReady);
        int firstOccupied = GetOccupiedProvinces(war.firstTag, war.secondTag, map).Count;
        int secondOccupied = GetOccupiedProvinces(war.secondTag, war.firstTag, map).Count;
        float territorialBalance = firstOccupied / (float)Mathf.Max(1, war.secondStartingProvinceCount)
            - secondOccupied / (float)Mathf.Max(1, war.firstStartingProvinceCount);
        GetPeacePointProgress(war, war.firstTag, war.secondTag, out int firstEarned, out int firstMaximum);
        GetPeacePointProgress(war, war.secondTag, war.firstTag, out int secondEarned, out int secondMaximum);
        view = new PeaceConferenceView {
            firstTag = war.firstTag, secondTag = war.secondTag, startedTurn = war.startedTurn,
            beneficiaryTag = winner, payerTag = loser, countryPoints = countryPoints, occupiedPoints = occupied,
            budget = PeaceNegotiationRules.Budget(countryPoints, occupied, share),
            reparationsCost = PeaceNegotiationRules.Cost(countryPoints, .15),
            accessCost = PeaceNegotiationRules.Cost(countryPoints, .08), pactCost = PeaceNegotiationRules.Cost(countryPoints, .06),
            reparationsAmount = 30f * (loser == war.firstTag ? war.firstPeaceIncome : war.secondPeaceIncome),
            accessTurns = war.accessTurns, pactTurns = war.pactTurns, ready = ready,
            balance = Mathf.Clamp01(.5f + territorialBalance * .5f),
            firstNegotiationPoints = firstEarned, firstMaxNegotiationPoints = firstMaximum,
            secondNegotiationPoints = secondEarned, secondMaxNegotiationPoints = secondMaximum,
            firstCasualties = war.firstCasualties, secondCasualties = war.secondCasualties,
            firstTerritoryDelta = firstOccupied - secondOccupied, secondTerritoryDelta = secondOccupied - firstOccupied,
            firstPopulationLoss = war.firstPopulationLoss, secondPopulationLoss = war.secondPopulationLoss,
            firstEconomyLoss = war.firstEconomyLoss, secondEconomyLoss = war.secondEconomyLoss
        };
        return true;
    }

    void GetPeacePointProgress(WarState war, string beneficiary, string payer, out int earned, out int maximum)
    {
        int total = 0, occupied = 0;
        foreach (string id in EconomyManager.Instance.GetOwnedProvinces(payer))
        {
            var province = MapManager.Instance.GetProvince(id);
            if (province == null || !province.IsLand) continue;
            int points = GetNegotiationPoints(id);
            total += points;
            if (province.ControllerTag == beneficiary) occupied += points;
        }
        bool first = beneficiary == war.firstTag;
        double share = PeaceNegotiationRules.TerritoryShare(
            first ? war.firstStartingPower : war.secondStartingPower,
            first ? war.secondStartingPower : war.firstStartingPower,
            DiplomacyManager.Instance.GetPeaceWarNumber(beneficiary, payer));
        maximum = PeaceNegotiationRules.Budget(total, total, share);
        earned = PeaceNegotiationRules.Budget(total, occupied, share);
    }

    public PeaceTreatyTerms CreatePeaceTerms(PeaceConferenceView view)
        => new PeaceTreatyTerms { firstTag = view.firstTag, secondTag = view.secondTag,
            startedTurn = view.startedTurn, beneficiaryTag = view.beneficiaryTag };

    public int GetPeaceTermsCost(PeaceTreatyTerms terms, PeaceConferenceView view)
    {
        int total = (terms.reparations ? view.reparationsCost : 0) + (terms.militaryAccess ? view.accessCost : 0)
            + (terms.nonAggression ? view.pactCost : 0);
        if (terms.provinceIds != null) foreach (string id in terms.provinceIds) total += GetNegotiationPoints(id);
        return total;
    }

    public bool IsPeaceProvinceEligible(string id, PeaceConferenceView view)
    {
        var p = MapManager.Instance?.GetProvince(id);
        return p != null && p.IsLand && p.OwnerTag == view.payerTag && p.ControllerTag == view.beneficiaryTag;
    }

    public List<string> AutoSelectPeaceProvinces(PeaceConferenceView view, int budget)
    {
        var map = MapManager.Instance;
        var economy = EconomyManager.Instance;
        var candidates = new List<PeaceNegotiationRules.Province>();
        if (map == null || economy == null) return new List<string>();
        foreach (string id in economy.GetOwnedProvinces(view.payerTag))
        {
            if (!IsPeaceProvinceEligible(id, view)) continue;
            var p = map.GetProvince(id);
            var node = new PeaceNegotiationRules.Province { id = id, points = GetNegotiationPoints(id),
                coastal = IsCoastalProvince(p, map), distance = double.MaxValue };
            foreach (string ownId in economy.GetOwnedProvinces(view.beneficiaryTag))
            {
                var own = map.GetProvince(ownId);
                if (own == null) continue;
                double dx = Math.Abs(p.cx - own.cx); dx = Math.Min(dx, Math.Abs(1 - dx));
                double dy = p.cy - own.cy;
                node.distance = Math.Min(node.distance, dx * dx + dy * dy);
            }
            foreach (string neighborId in p.neighbors)
            {
                var neighbor = map.GetProvince(neighborId);
                if (neighbor != null && neighbor.IsSea && neighbor.neighbors != null)
                {
                    // Direct sea adjacency only: land -> one sea -> land.
                    // Never follow sea-to-sea edges or scan unrelated coasts.
                    foreach (string coastId in neighbor.neighbors)
                    {
                        if (coastId == id || !IsPeaceProvinceEligible(coastId, view)) continue;
                        var coast = map.GetProvince(coastId);
                        if (IsCoastalProvince(coast, map) && !node.seaNeighbors.Contains(coastId))
                            node.seaNeighbors.Add(coastId);
                    }
                }
                if (neighbor?.IsLand != true) continue;
                if (neighbor.OwnerTag == view.beneficiaryTag) node.border = true;
                if (IsPeaceProvinceEligible(neighborId, view)) node.neighbors.Add(neighborId);
            }
            candidates.Add(node);
        }
        return PeaceNegotiationRules.Select(candidates, budget);
    }

    void BeginPeaceConference(WarState war, string forcedWinner = null)
    {
        if (war == null || DiplomacyManager.Instance?.IsAtWar(war.firstTag, war.secondTag) != true) return;
        if (!string.IsNullOrEmpty(forcedWinner)) war.forcedPeaceWinner = forcedWinner;
        war.conferenceReady = true;
        RefreshNegotiationPoints();
        string player = CountryManager.Instance?.PlayerTag;
        if (war.firstTag == player || war.secondTag == player)
        {
            string opponent = war.firstTag == player ? war.secondTag : war.firstTag;
            if (!war.conferenceNotified && war.pendingPeaceOffer == null && GameNotificationPanel.Instance != null)
            {
                war.conferenceNotified = true;
                string receipt = "conference:" + MakeKey(war.firstTag, war.secondTag) + ":" + war.startedTurn;
                GameNotificationPanel.Instance.PublishPeaceConference(opponent, receipt);
                OnPeaceConferenceReady?.Invoke(war.firstTag, war.secondTag);
            }
            return;
        }
        // Botlar arası konferans hazır kalır. Şart seçimi sonraki bot politikasının sorumluluğudur.
    }

    public bool TrySubmitPeaceTerms(PeaceTreatyTerms terms, out string reason)
    {
        reason = "Barış konferansı artık geçerli değil.";
        if (terms == null || string.IsNullOrEmpty(terms.firstTag) || string.IsNullOrEmpty(terms.secondTag)
            || !TryGetPeaceConference(terms.firstTag, terms.secondTag, out var view)) return false;
        string player = CountryManager.Instance?.PlayerTag;
        string requester = player == terms.firstTag || player == terms.secondTag ? player : view.beneficiaryTag;
        var request = new PeaceActionRequest(requester, terms);
        var quote = GameplayActionCommands.Evaluate(request);
        if (!quote.Legal) { reason = quote.Reason; return false; }
        var outcome = GameplayActionCommands.Execute(request, quote.Cost);
        reason = outcome.Kind == ActionOutcomeKind.Queued ? "Barış teklifi gönderildi. Yanıt gelecek tur gelecek."
            : outcome.Kind == ActionOutcomeKind.Applied ? "Barış antlaşması imzalandı." : outcome.Validation.Reason;
        return outcome.Kind == ActionOutcomeKind.Applied || outcome.Kind == ActionOutcomeKind.Queued;
    }
}
