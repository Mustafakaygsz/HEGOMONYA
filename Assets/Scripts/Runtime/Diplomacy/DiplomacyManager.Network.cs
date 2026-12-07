using System;
using Hegemonya.Diplomacy;
using UnityEngine;

public partial class DiplomacyManager
{
    const int CurrentNetworkVersion = 4;
    const int LegacyScenarioSeed = 17041923;

    [Header("Diplomasi Senaryosu")]
    [Tooltip("Yeni oyunda 100 senaryo ailesinden ve yeni bir seed'den otomatik secim yapar.")]
    [SerializeField] bool randomizeScenarioOnNewGame = true;
    [SerializeField, Range(0, DiplomacyScenarioCatalog.ScenarioCount - 1)] int fixedScenarioId;
    [SerializeField] int fixedScenarioSeed = 1931459;

    private readonly struct RelationshipKey : IEquatable<RelationshipKey>
    {
        public readonly string FromTag;
        public readonly string ToTag;

        public RelationshipKey(string fromTag, string toTag)
        {
            FromTag = fromTag;
            ToTag = toTag;
        }

        public bool Equals(RelationshipKey other)
        {
            return string.Equals(FromTag, other.FromTag, StringComparison.Ordinal) &&
                string.Equals(ToTag, other.ToTag, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is RelationshipKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int fromHash = FromTag != null ? StringComparer.Ordinal.GetHashCode(FromTag) : 0;
                int toHash = ToTag != null ? StringComparer.Ordinal.GetHashCode(ToTag) : 0;
                return (fromHash * 397) ^ toHash;
            }
        }
    }

    private DiplomacyScenarioDescriptor _activeScenario;
    private int _activeScenarioId;
    private int _activeScenarioSeed;
    private bool _useLegacyInitialRelations;
    int initialRelationsVersion = CurrentNetworkVersion;
    bool compressedInitialRelations => initialRelationsVersion == 2;

    public int ActiveScenarioId => _activeScenarioId;
    public int ActiveScenarioSeed => _activeScenarioSeed;
    public string ActiveScenarioName => _useLegacyInitialRelations ? "Eski Kayit Duzeni" : _activeScenario.Name;
    public DiplomacyScenarioDescriptor ActiveScenario => _activeScenario;
    public int StoredRelationshipCount => _relationships.Count;

    void InitializeNewGameScenario()
    {
        int seed = randomizeScenarioOnNewGame ? CreateRuntimeScenarioSeed() : fixedScenarioSeed;
        if (seed == 0) seed = 1;

        int scenarioId = randomizeScenarioOnNewGame
            ? DiplomacyScenarioCatalog.NormalizeScenarioId(unchecked(seed ^ (int)0x9E3779B9u))
            : DiplomacyScenarioCatalog.NormalizeScenarioId(fixedScenarioId);
        ConfigureScenario(scenarioId, seed);

    }

    void ConfigureScenario(int scenarioId, int scenarioSeed, int networkVersion = CurrentNetworkVersion)
    {
        _activeScenarioId = DiplomacyScenarioCatalog.NormalizeScenarioId(scenarioId);
        _activeScenarioSeed = scenarioSeed == 0 ? 1 : scenarioSeed;
        _activeScenario = DiplomacyScenarioCatalog.GetScenario(_activeScenarioId);
        _useLegacyInitialRelations = false;
        initialRelationsVersion = networkVersion;
    }

    void ConfigureLegacyScenario()
    {
        _activeScenarioId = 0;
        _activeScenarioSeed = LegacyScenarioSeed;
        _activeScenario = DiplomacyScenarioCatalog.GetScenario(_activeScenarioId);
        _useLegacyInitialRelations = true;
        initialRelationsVersion = 0;
    }

    int CreateRuntimeScenarioSeed()
    {
        long ticks = DateTime.UtcNow.Ticks;
        int seed = unchecked((int)ticks ^ (int)(ticks >> 32) ^ Environment.TickCount ^ GetInstanceID());
        return seed == 0 ? 1 : seed;
    }

    public DiplomaticPersonality GetCountryPersonality(string countryTag)
    {
        return DiplomacyNetworkGenerator.GetCountryPersonality(_activeScenario, _activeScenarioSeed, countryTag);
    }

    public int GetCountryScenarioBloc(string countryTag)
    {
        return DiplomacyNetworkGenerator.GetCountryBloc(_activeScenario, _activeScenarioSeed, countryTag);
    }

    public DiplomaticConnectionKind GetScenarioConnection(string fromTag, string toTag)
    {
        if (_useLegacyInitialRelations) return DiplomaticConnectionKind.Neutral;
        return DiplomacyNetworkGenerator.CreateInitialRelationship(
            _activeScenario,
            _activeScenarioSeed,
            fromTag,
            toTag).Connection;
    }

    static float GetLegacyInitialTrustSeed(string fromTag, string toTag)
    {
        unchecked
        {
            int hash = 17;
            for (int i = 0; i < fromTag.Length; i++) hash = (hash * 31) + fromTag[i];
            hash = (hash * 31) + '>';
            for (int i = 0; i < toTag.Length; i++) hash = (hash * 31) + toTag[i];
            return (hash & 0x7fffffff) % 21 - 10;
        }
    }

    RelationshipProfile GetOrCreateRelationship(string fromTag, string toTag)
    {
        RelationshipKey key = new RelationshipKey(fromTag, toTag);
        if (!_relationships.TryGetValue(key, out RelationshipProfile profile))
        {
            GetInitialRelationshipAtCurrentTurn(fromTag, toTag, out float trust, out DiplomaticApproach approach);
            profile = new RelationshipProfile
            {
                trust = trust,
                approach = approach,
                lastUpdatedTurn = GetCurrentDiplomacyTurn(),
                maintenanceGroup = AoH2RelationRules.MaintenanceGroup(fromTag),
                friendly = AoH2RelationRules.Friendly(trust, InitiallyFriendly(fromTag, toTag))
            };
            _relationships[key] = profile;
        }
        return profile;
    }

    void GetRelationshipValues(
        string fromTag,
        string toTag,
        out float trust,
        out float grievance,
        out float threat,
        out DiplomaticApproach approach)
    {
        RelationshipKey key = new RelationshipKey(fromTag, toTag);
        if (_relationships.TryGetValue(key, out RelationshipProfile profile))
        {
            // Salt okunur sorgu aynı bozunum kuralını kopya üzerinde değerlendirir.
            var projected = new RelationshipProfile { trust = profile.trust, grievance = profile.grievance,
                threat = profile.threat, approach = profile.approach, lastUpdatedTurn = profile.lastUpdatedTurn,
                maintenanceGroup = profile.maintenanceGroup, friendly = profile.friendly };
            AdvanceProfileToCurrentTurn(projected);
            trust = projected.trust;
            grievance = projected.grievance;
            threat = projected.threat;
            approach = projected.approach;
            return;
        }

        GetInitialRelationshipAtCurrentTurn(fromTag, toTag, out trust, out approach);
        grievance = 0f;
        threat = 0f;
    }

    void GetInitialRelationshipAtCurrentTurn(
        string fromTag,
        string toTag,
        out float trust,
        out DiplomaticApproach approach)
    {
        if (_useLegacyInitialRelations)
        {
            trust = GetLegacyInitialTrustSeed(fromTag, toTag);
            approach = DiplomaticApproach.Moderate;
            return;
        }

        InitialDiplomaticRelationship initial = DiplomacyNetworkGenerator.CreateInitialRelationship(
            _activeScenario,
            _activeScenarioSeed,
            fromTag,
            toTag,
            legacyOpinion: initialRelationsVersion < 4);
        trust = initial.Trust * (compressedInitialRelations ? .125f : 1f);
        trust = AoH2RelationRules.Normalize(trust, AoH2RelationRules.MaintenanceSteps(1, GetCurrentDiplomacyTurn(),
            AoH2RelationRules.MaintenanceGroup(fromTag)));
        approach = ConvertInitialApproach(initial.Approach);

    }

    static DiplomaticApproach ConvertInitialApproach(InitialDiplomaticApproach approach)
    {
        switch (approach)
        {
            case InitialDiplomaticApproach.Wary: return DiplomaticApproach.Wary;
            case InitialDiplomaticApproach.Friendly: return DiplomaticApproach.Friendly;
            default: return DiplomaticApproach.Moderate;
        }
    }
}
