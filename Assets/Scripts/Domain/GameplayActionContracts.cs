using System;
using System.Collections.Generic;

// Sahne ve UI bağımlılığı olmayan, açıkça istenen eylemlerin ortak sözleşmesi.
public enum ActionFailure
{
    None, EntityMissing, InvalidAuthority, InvalidUnit, InvalidQuantity, InsufficientTreasury,
    InsufficientMovementPoints, InsufficientDiplomacyPoints, RequirementUnmet, InvalidRoute,
    AgreementRestriction, InvalidWarState, PendingOrderConflict, InvalidPeaceDemand,
    MechanicUnavailable, TurnTransition, StaleQuote, ReentrantExecution, ResolutionRejected, AgreementRejected
}

public enum ActionOutcomeKind { Rejected, Queued, Applied, FailedDuringResolution }

public readonly struct GameplayActionCost : IEquatable<GameplayActionCost>
{
    public readonly double Money, MaintenanceDelta, DeferredMoney, CounterpartyMoney;
    public readonly string Counterparty;
    public readonly bool MaintenanceIsProjection;
    public readonly float MovementPoints, DiplomacyPoints;
    public readonly int Turns, DemandPoints;
    public GameplayActionCost(double money = 0, float movementPoints = 0, float diplomacyPoints = 0,
        double maintenanceDelta = 0, int turns = 0, double deferredMoney = 0, int demandPoints = 0,
        double counterpartyMoney = 0, string counterparty = null, bool maintenanceIsProjection = false)
    {
        Money = money; MovementPoints = ActionPointRules.OneDecimal(movementPoints); DiplomacyPoints = ActionPointRules.OneDecimal(diplomacyPoints);
        MaintenanceDelta = maintenanceDelta; Turns = turns; DeferredMoney = deferredMoney; DemandPoints = demandPoints;
        CounterpartyMoney = counterpartyMoney; Counterparty = counterparty;
        MaintenanceIsProjection = maintenanceIsProjection;
    }
    public bool Equals(GameplayActionCost other) => Money.Equals(other.Money)
        && MovementPoints.Equals(other.MovementPoints) && DiplomacyPoints.Equals(other.DiplomacyPoints)
        && MaintenanceDelta.Equals(other.MaintenanceDelta) && Turns == other.Turns
        && DeferredMoney.Equals(other.DeferredMoney) && DemandPoints == other.DemandPoints
        && CounterpartyMoney.Equals(other.CounterpartyMoney) && Counterparty == other.Counterparty
        && MaintenanceIsProjection == other.MaintenanceIsProjection;
    public override bool Equals(object obj) => obj is GameplayActionCost other && Equals(other);
    public override int GetHashCode() => Money.GetHashCode() ^ MovementPoints.GetHashCode() ^ DiplomacyPoints.GetHashCode();
}

public sealed class GameplayActionValidation
{
    public readonly ActionFailure Failure;
    public readonly string Reason;
    public readonly GameplayActionCost Cost;
    public readonly int MaximumQuantity, LegalRange;
    public readonly double AvailableMoney;
    public readonly float AvailableMovementPoints, AvailableDiplomacyPoints;
    public bool Legal => Failure == ActionFailure.None;
    public GameplayActionValidation(ActionFailure failure, string reason, GameplayActionCost cost = default,
        int maximumQuantity = 0, int legalRange = 0, double availableMoney = 0,
        float availableMovementPoints = 0, float availableDiplomacyPoints = 0)
    {
        Failure = failure; Reason = reason ?? ""; Cost = cost; MaximumQuantity = maximumQuantity;
        LegalRange = legalRange; AvailableMoney = availableMoney;
        AvailableMovementPoints = availableMovementPoints; AvailableDiplomacyPoints = availableDiplomacyPoints;
    }
}

public readonly struct GameplayActionOutcome
{
    public readonly ActionOutcomeKind Kind;
    public readonly GameplayActionValidation Validation;
    // Yalnız mevcut hareket kuyruğunun gerçek routeId kimliği kullanılır.
    public readonly int? OrderId;
    public GameplayActionOutcome(ActionOutcomeKind kind, GameplayActionValidation validation, int? orderId = null)
    { Kind = kind; Validation = validation; OrderId = orderId; }
}

public abstract class GameplayActionRequest
{
    public string Actor { get; }
    protected GameplayActionRequest(string actor) { Actor = actor; }
}

public sealed class RecruitmentActionRequest : GameplayActionRequest
{
    public readonly string ProvinceId, LaunchSeaId;
    public readonly int Quantity, Tier;
    public readonly bool Ship;
    public RecruitmentActionRequest(string actor, string provinceId, int quantity, int tier, bool ship = false, string launchSeaId = null)
        : base(actor) { ProvinceId = provinceId; Quantity = quantity; Tier = tier; Ship = ship; LaunchSeaId = launchSeaId; }
}

public enum ArmyActionKind
{
    // Kimlikler hareket kayıtlarında saklanır; mevcut değerleri değiştirmeyin.
    LandMovement = 0, Embark = 1, SeaMovement = 2, Disembark = 3, LandAttack = 4, NavalAttack = 5, Bombardment = 6,
    LandingAttack = 7, CoastalDefense = 8, Merge = 9, SplitMovement = 10
}

public sealed class ArmyActionRequest : GameplayActionRequest
{
    // A group is identified by owner, province, tier, experience and transport kind.
    public readonly string SourceId, TargetId;
    public readonly int Quantity, Tier;
    public readonly ArmyActionKind Kind;
    public readonly int ExperienceRank;
    public readonly bool? Transport;
    public ArmyActionRequest(string actor, string sourceId, string targetId, int quantity, int tier, ArmyActionKind kind,
        int experienceRank = -1, bool? transport = null)
        : base(actor) { SourceId = sourceId; TargetId = targetId; Quantity = quantity; Tier = tier; Kind = kind;
            ExperienceRank = experienceRank; Transport = transport; }
}

public sealed class DisbandActionRequest : GameplayActionRequest
{
    public readonly string ProvinceId;
    public readonly int Quantity, Tier;
    public DisbandActionRequest(string actor, string provinceId, int quantity, int tier) : base(actor)
    { ProvinceId = provinceId; Quantity = quantity; Tier = tier; }
}

public sealed class ArmyRouteActionRequest : GameplayActionRequest
{
    readonly string[] route;
    public readonly int Quantity, Tier;
    public readonly int ExperienceRank;
    public readonly bool? Transport;
    public ArmyRouteActionRequest(string actor, IEnumerable<string> path, int quantity, int tier,
        int experienceRank = -1, bool? transport = null) : base(actor)
    { route = path == null ? null : new List<string>(path).ToArray(); Quantity = quantity; Tier = tier;
        ExperienceRank = experienceRank; Transport = transport; }
    public IReadOnlyList<string> Path => route == null ? null : Array.AsReadOnly(route);
    internal List<string> CopyPath() => route == null ? null : new List<string>(route);
}

public sealed class BuildingActionRequest : GameplayActionRequest
{
    public readonly string ProvinceId;
    public readonly BuildingKind Building;
    public readonly int TargetLevel;
    public BuildingActionRequest(string actor, string provinceId, BuildingKind building, int targetLevel) : base(actor)
    { ProvinceId = provinceId; Building = building; TargetLevel = targetLevel; }
}

public enum InvestmentActionKind { Research, Population }
public sealed class InvestmentActionRequest : GameplayActionRequest
{
    // Mevcut mekanik sabit altın değil, brüt gelirin oranını seçer.
    public readonly InvestmentActionKind Kind;
    public readonly double Rate;
    public InvestmentActionRequest(string actor, InvestmentActionKind kind, double rate) : base(actor) { Kind = kind; Rate = rate; }
}

public enum DiplomaticActionKind { ImproveRelations, DeteriorateRelations, NonAggression, MilitaryAccess, Alliance, DeclareWar, Trade, Ultimatum, CancelTrade, RevokeAccess, LeaveAlliance }
public sealed class DiplomaticActionRequest : GameplayActionRequest
{
    public readonly string Target;
    public readonly DiplomaticActionKind Kind;
    public DiplomaticActionRequest(string actor, string target, DiplomaticActionKind kind) : base(actor) { Target = target; Kind = kind; }
}

public sealed class PeaceActionRequest : GameplayActionRequest
{
    readonly PeaceTreatyTerms terms;
    public PeaceActionRequest(string actor, PeaceTreatyTerms requestedTerms) : base(actor) { terms = Copy(requestedTerms); }
    public PeaceTreatyTerms GetTerms() => Copy(terms);
    static PeaceTreatyTerms Copy(PeaceTreatyTerms source) => source == null ? null : new PeaceTreatyTerms
    {
        firstTag = source.firstTag, secondTag = source.secondTag, beneficiaryTag = source.beneficiaryTag,
        startedTurn = source.startedTurn, reparations = source.reparations, militaryAccess = source.militaryAccess,
        nonAggression = source.nonAggression, provinceIds = source.provinceIds == null ? null : new List<string>(source.provinceIds)
    };
}
