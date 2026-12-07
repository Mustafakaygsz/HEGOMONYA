using System;

public partial class ArmyManager
{
    int resolvingUnitTier;
    bool? resolvingTransport;
    string resolvingProfileProvince, resolvingProfileOwner;
    string selectedArmyProvince, selectedArmyOwner;
    int selectedArmyTier, selectedArmyRank;
    bool selectedArmyTransport;

    // Orders carry a complete profile. The scope also isolates defender lookups from the attacker.
    readonly struct ProfileScope : IDisposable
    {
        readonly ArmyManager army;
        readonly string province, owner;
        readonly int tier, rank;
        readonly bool? transport;
        public ProfileScope(ArmyManager army, string province, string owner, int tier, int rank, bool? transport)
        {
            this.army = army; this.province = army.resolvingProfileProvince; this.owner = army.resolvingProfileOwner;
            this.tier = army.resolvingUnitTier; this.rank = army.resolvingLandRank; this.transport = army.resolvingTransport;
            army.resolvingProfileProvince = province; army.resolvingProfileOwner = owner;
            army.resolvingUnitTier = tier; army.resolvingLandRank = rank; army.resolvingTransport = transport;
        }
        public void Dispose()
        {
            army.resolvingProfileProvince = province; army.resolvingProfileOwner = owner;
            army.resolvingUnitTier = tier; army.resolvingLandRank = rank; army.resolvingTransport = transport;
        }
    }

    bool MatchesCommandProfile(string province, string owner, int tier, int rank, bool transport = false)
    {
        if (resolvingProfileProvince != null)
            return province != resolvingProfileProvince || owner != resolvingProfileOwner
                || ((resolvingUnitTier <= 0 || tier == resolvingUnitTier)
                    && (resolvingLandRank < 0 || rank == resolvingLandRank)
                    && (!resolvingTransport.HasValue || transport == resolvingTransport.Value));
        if (resolvingUnitTier > 0 || resolvingLandRank >= 0)
            return (resolvingUnitTier <= 0 || tier == resolvingUnitTier) && (resolvingLandRank < 0 || rank == resolvingLandRank);
        return province != selectedArmyProvince || owner != selectedArmyOwner
            || (tier == selectedArmyTier && rank == selectedArmyRank && transport == selectedArmyTransport);
    }

    public bool SelectArmyProfile(string province, string owner, int tier, int rank, bool transport = false)
    {
        if (owner != CountryManager.Instance?.PlayerTag) return false;
        bool exists = IsSeaProvince(province)
            ? GetSeaTroopStacks(province).Exists(s => s.OwnerTag == owner && s.Tier == tier && s.ExperienceTier == rank && s.IsTransport == transport)
            : GetLandTroopStacks(province).Exists(s => s.OwnerTag == owner && s.Tier == tier && s.ExperienceTier == rank);
        if (!exists) return false;
        selectedArmyProvince = province; selectedArmyOwner = owner; selectedArmyTier = tier;
        selectedArmyRank = rank; selectedArmyTransport = transport;
        return true;
    }

    public bool IsArmyProfileSelected(string province, string owner, int tier, int rank, bool transport = false)
        => province == selectedArmyProvince && owner == selectedArmyOwner && tier == selectedArmyTier
            && rank == selectedArmyRank && transport == selectedArmyTransport;

    public void ClearArmyProfileSelection()
    {
        selectedArmyProvince = null;
        selectedArmyOwner = null;
        selectedArmyTier = 0;
        selectedArmyRank = 0;
        selectedArmyTransport = false;
    }

    public int GetAvailableTroopsForProfile(string province, string owner, int tier, int rank, bool transport = false)
    {
        using var profile = new ProfileScope(this, province, owner, tier, rank, transport);
        return GetAvailableTroopsForCountry(province, owner);
    }

    int ProfileAmount(string province, string owner, int tier, int rank, bool transport = false)
    {
        using var profile = new ProfileScope(this, province, owner, tier, rank, transport);
        return CommandAmount(province, owner);
    }

    int CommandTier(string province, string owner) => IsSeaProvince(province)
        ? GetSeaTroopStack(province, owner).Tier : GetCommandLandStack(province, owner).Tier;
    int CommandAmount(string province, string owner) => IsSeaProvince(province)
        ? GetSeaTroopStack(province, owner).Amount : GetCommandLandStack(province, owner).Amount;
    bool CommandTransport(string province, string owner) => IsSeaProvince(province) && GetSeaTroopStack(province, owner).IsTransport;
    string CommandProfileKey(string province, string owner) => SeaProfileKey(owner, CommandTier(province, owner),
        GetArmyExperienceRank(province, owner), CommandTransport(province, owner));
    static string SeaProfileKey(string owner, int tier, int rank, bool transport)
        => LandProfileKey(owner, tier, rank) + (transport ? "|transport" : "|fleet");

    bool OrderMatchesProfile(string province, string owner, bool hasProfile, int tier, int rank, bool transport)
        => !hasProfile || ((tier <= 0 || tier == CommandTier(province, owner))
            && rank == GetArmyExperienceRank(province, owner) && (!IsSeaProvince(province) || transport == CommandTransport(province, owner)));
}
