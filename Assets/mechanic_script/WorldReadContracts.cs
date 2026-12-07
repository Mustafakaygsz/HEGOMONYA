using System;
using System.Collections.Generic;

// Değerler sorgu anının kopyasıdır. Koleksiyonlar salt okunur anlık görüntüdür;
// eski bir sonuç kendiliğinden güncellenmez. Yeni sorgu tamamlanmış değişiklikleri görür.
// SessionId + Turn + Version birlikte karşılaştırılır. Version tutucu bir geçersizleştirme
// sayacıdır; kabul edilmiş eylem sayısı veya bütün canlı kamu alanlarının sağlama toplamı değildir.
public interface IWorldReadView
{
    Guid SessionId { get; }
    int Turn { get; }
    long Version { get; }
    bool IsReady { get; }
    string ObserverTag { get; }
    int ProvinceCount { get; }
    WorldMapSummary GetWorldSummary();
    bool TryGetCountry(string tag, out WorldCountryIdentity country);
    bool TryGetProvince(string id, out WorldProvinceRead province);
    WorldProvinceTopology GetTopology(string id);
    IReadOnlyList<string> OwnedProvinceIds { get; }
    IReadOnlyList<string> ControlledProvinceIds { get; }
    IReadOnlyList<string> CoastalProvinceIds { get; }
    IReadOnlyList<string> GetFacilityProvinceIds(BuildingKind kind);
    IReadOnlyList<WorldBoundaryRead> GetBoundaries(string provinceId);
    WorldUnitObservation GetUnitsAt(string provinceId);
    bool TryGetLocalDefense(string provinceId, out WorldLocalDefenseRead defense);
    bool? CanApproach(WorldUnitRead unit, string targetId, int distance = 1, string viaId = null);
    IReadOnlyList<WorldUnitRead> OwnUnits { get; }
    WorldCountrySummary GetOwnSummary();
    CountryIncomeBreakdown GetOwnCurrentIncome();
    double GetOwnCurrentMilitaryUpkeep();
    WorldProductionEconomyRead GetOwnProductionEconomy();
    CountryFinancePlan GetOwnFinanceProjection();
    WorldRelationshipRead GetRelationship(string otherTag);
    void CopyRelationships(List<WorldRelationshipRead> destination);
    void CopyActiveWars(List<WorldStrategicWarRead> destination);
    void CopyPendingMovement(List<WorldPendingMovement> destination);
    void CopyPendingProduction(string provinceId, List<WorldPendingProduction> destination);
    bool TryGetBuilding(string provinceId, BuildingKind kind, out WorldBuildingRead building);
    GameplayActionValidation Evaluate(GameplayActionRequest request);
}

// Ortak bakım sahibinden tek değer görüntüsü. PopulationAfterPending, bütün kabul
// edilmiş üretimin tamamlandığı, nüfus büyümesiz tutucu senaryodur; bugünün bakımı değildir.
public readonly struct WorldProductionEconomyRead
{
    public readonly double ActualUpkeep, QuotedQueueUpkeep, PopulationAfterPending, ForceWithPending, BaseCostWithPending;
    public double CompletedQueueUpkeep => BaseCostWithPending * CountryFinanceRules.Logistics(PopulationAfterPending, ForceWithPending);
    internal WorldProductionEconomyRead(double actual, double quote, double population, double force, double cost)
    { ActualUpkeep = actual; QuotedQueueUpkeep = quote; PopulationAfterPending = population;
      ForceWithPending = force; BaseCostWithPending = cost; }
    public double WithAdditional(int quantity, int tier, bool ship)
        => (BaseCostWithPending + quantity * CountryFinanceRules.UnitUpkeep(tier, ship))
            * CountryFinanceRules.Logistics(Math.Max(0, PopulationAfterPending - quantity), ForceWithPending + quantity);
}

public readonly struct WorldMapSummary
{
    public readonly int LandProvinces, SeaProvinces, LakeProvinces, ActiveCountries;
    internal WorldMapSummary(int land, int sea, int lakes, int active)
    { LandProvinces = land; SeaProvinces = sea; LakeProvinces = lakes; ActiveCountries = active; }
}

public readonly struct WorldCountryIdentity
{
    public readonly string Tag, CapitalProvinceId;
    public readonly bool IsHuman, IsActive;
    public WorldCountryIdentity(string tag, string capital, bool human, bool active)
    { Tag = tag; CapitalProvinceId = capital; IsHuman = human; IsActive = active; }
}

public readonly struct WorldProvinceRead
{
    public readonly string Id, OwnerTag, ControllerTag;
    public readonly bool IsLand, IsSea, IsObserved;
    // Gizli değer sıfır değildir. Arazi/sahiplik haritası açık, garnizon/yerel durum görüşe bağlıdır.
    public readonly int? Population;
    public WorldProvinceRead(ProvinceData province, bool observed, int? population)
    { Id = province.id; OwnerTag = province.OwnerTag; ControllerTag = province.ControllerTag;
      IsLand = province.IsLand; IsSea = province.IsSea; IsObserved = observed; Population = population; }
}

public sealed class WorldProvinceTopology
{
    public string Id { get; }
    public bool IsLand { get; }
    public bool IsSea { get; }
    public bool IsCoastal => IsLand && SeaNeighbors.Count > 0;
    public IReadOnlyList<string> Neighbors { get; }
    public IReadOnlyList<string> LandNeighbors { get; }
    public IReadOnlyList<string> SeaNeighbors { get; }
    // Fiziksel kara/deniz bağlantısıdır; giriş izni/transport/menzil yasallığı değildir.
    public IReadOnlyList<string> TransitionNeighbors => IsLand ? SeaNeighbors : IsSea ? LandNeighbors : Array.Empty<string>();
    internal WorldProvinceTopology(ProvinceData province, IReadOnlyList<string> neighbors, MapManager map)
    {
        Id = province.id; IsLand = province.IsLand; IsSea = province.IsSea; Neighbors = neighbors;
        var land = new List<string>(); var sea = new List<string>();
        foreach (string id in neighbors)
        { var next = map.GetProvince(id); if (next?.IsLand == true) land.Add(id); if (next?.IsSea == true) sea.Add(id); }
        LandNeighbors = land.AsReadOnly(); SeaNeighbors = sea.AsReadOnly();
    }
}

public readonly struct WorldUnitRead
{
    // Mevcut oyun birimi (konum, sahip) yığınıdır; hareket eden kalıcı ayrı ordu ID'si yoktur.
    // Bu anahtar yığının konum kimliğidir, hareket boyunca kalıcı birlik kimliği diye kullanılmaz.
    public readonly string ProvinceId, OwnerTag;
    public readonly int Amount, Tier, ExperienceTier;
    public readonly bool IsAtSea, IsTransport;
    public readonly float Morale;
    public WorldUnitRead(string province, string owner, int amount, int tier, int experience, bool sea, bool transport, float morale = 75f)
    { ProvinceId = province; OwnerTag = owner; Amount = amount; Tier = tier;
      ExperienceTier = experience; IsAtSea = sea; IsTransport = transport; Morale = morale; }
}

// Yalnız gözlenen yerel durum. Garnizonun sadakat/risk azaltma etkisi mevcut oyunda yoktur.
public readonly struct WorldLocalDefenseRead
{
    public readonly float Loyalty, Security, RebellionRisk, TerrainAttack, TerrainDefense, Castle;
    public readonly RebellionState Rebellion;
    public readonly int RebelTroops;
    internal WorldLocalDefenseRead(ProvinceRuntimeData runtime)
    { Loyalty = runtime.Loyalty; Security = runtime.SecurityLevel; RebellionRisk = runtime.RebellionRisk;
      Rebellion = runtime.RebellionState; RebelTroops = runtime.RebelTroops;
      TerrainAttack = runtime.GetTerrainAttackMultiplier(); TerrainDefense = runtime.GetTerrainDefenseMultiplier();
      Castle = ArmyManager.GetLandCastleDefenseMultiplier(runtime.Id); }
}

public readonly struct WorldUnitObservation
{
    public readonly bool IsComplete;
    public readonly IReadOnlyList<WorldUnitRead> KnownUnits;
    internal WorldUnitObservation(bool complete, IReadOnlyList<WorldUnitRead> known)
    { IsComplete = complete; KnownUnits = known; }
}

public readonly struct WorldLevelQuantities
{
    public readonly long Level1, Level2, Level3;
    internal WorldLevelQuantities(long one, long two, long three) { Level1 = one; Level2 = two; Level3 = three; }
}

public readonly struct WorldCountrySummary
{
    public readonly int OwnedProvinces, ControlledProvinces, CoastalProvinces;
    public readonly WorldLevelQuantities LandTroops, CombatShips, TransportedTroops;
    public readonly double Treasury, ResearchScore;
    public readonly float LastCompletedNetIncome, LastReportedIncome, LastReportedUpkeep;
    public readonly ActionPointView Points;
    internal WorldCountrySummary(int owned, int controlled, int coastal, WorldLevelQuantities land,
        WorldLevelQuantities ships, WorldLevelQuantities transported, EconomyManager economy, string tag)
    { OwnedProvinces = owned; ControlledProvinces = controlled; CoastalProvinces = coastal;
      LandTroops = land; CombatShips = ships; TransportedTroops = transported;
      Treasury = economy.GetTreasuryExact(tag); ResearchScore = economy.GetResearchScore(tag);
      LastCompletedNetIncome = economy.GetLastNet(tag); LastReportedIncome = economy.GetLastIncome(tag);
      LastReportedUpkeep = economy.GetLastUpkeep(tag); Points = economy.ActionPoints.GetView(tag); }
}

public readonly struct WorldBoundaryRead
{
    public readonly string NeighborProvinceId, NeighborOwnerTag, NeighborControllerTag;
    public readonly bool DifferentLegalOwner, DifferentController;
    internal WorldBoundaryRead(ProvinceData source, ProvinceData neighbor)
    { NeighborProvinceId = neighbor.id; NeighborOwnerTag = neighbor.OwnerTag; NeighborControllerTag = neighbor.ControllerTag;
      DifferentLegalOwner = source.OwnerTag != neighbor.OwnerTag; DifferentController = source.ControllerTag != neighbor.ControllerTag; }
}

public readonly struct WorldRelationshipRead
{
    public readonly string OtherTag;
    public readonly bool AtWar, Allied, MilitaryAccess, IncomingMilitaryAccess, NonAggression, Trade;
    internal WorldRelationshipRead(string observer, string other, DiplomacyManager diplomacy)
    { OtherTag = other; AtWar = diplomacy != null && diplomacy.IsAtWar(observer, other);
      Allied = diplomacy != null && diplomacy.IsAllianceActive(observer, other);
      MilitaryAccess = diplomacy != null && diplomacy.IsMilitaryAccessActive(observer, other);
      IncomingMilitaryAccess = diplomacy != null && diplomacy.IsMilitaryAccessActive(other, observer);
      NonAggression = diplomacy != null && diplomacy.IsNonAggressionActive(observer, other);
      Trade = diplomacy != null && diplomacy.IsTradePactActive(observer, other); }
}

// Yalnız gözlemcinin kendi savaş kanıtı; düşman ülke gücü/hazinesi içermez.
public readonly struct WorldStrategicWarRead
{
    public readonly string OpponentTag;
    public readonly int? DurationTurns;
    public readonly double? OwnExhaustion;
    internal WorldStrategicWarRead(string opponent, int? duration, double? exhaustion)
    { OpponentTag = opponent; DurationTurns = duration; OwnExhaustion = exhaustion; }
}

public readonly struct WorldBuildingRead
{
    public readonly int CompletedLevel;
    public readonly int? RemainingTurns;
    public readonly bool? IsUpgrading;
    internal WorldBuildingRead(Build buildings, string id, BuildingKind kind, bool ownProject)
    { CompletedLevel = buildings.GetLevel(id, kind); RemainingTurns = ownProject ? (int?)buildings.GetRemainingTurns(id, kind) : null;
      IsUpgrading = ownProject ? (bool?)buildings.IsUpgrading(id, kind) : null; }
}

public readonly struct WorldPendingMovement
{
    public readonly int OrderId, Amount, Tier, ExperienceTier;
    public readonly string FromProvinceId, NextProvinceId;
    public readonly bool IsRoute;
    public readonly ArmyActionKind? Kind;
    internal WorldPendingMovement(int id, int amount, string from, string next, bool route, ArmyActionKind? kind,
        int tier = 0, int experience = -1)
    { OrderId = id; Amount = amount; FromProvinceId = from; NextProvinceId = next; IsRoute = route; Kind = kind;
      Tier = tier; ExperienceTier = experience; }
}

public readonly struct WorldPendingProduction
{
    public readonly int Amount, Tier, RemainingTurns;
    public readonly bool IsShip;
    public readonly bool CurrentlyCompatible;
    public readonly string LaunchSeaId;
    internal WorldPendingProduction(int amount, int tier, int turns, bool ship, string launch, bool compatible = false)
    { Amount = amount; Tier = tier; RemainingTurns = turns; IsShip = ship; LaunchSeaId = launch; CurrentlyCompatible = compatible; }
}
