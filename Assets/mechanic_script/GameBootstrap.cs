using UnityEngine;

/// <summary>
/// Oyunun başlangıç noktası.
/// Awake sırası sorunu: MapManager kendi Awake'inde province'ları yükler.
/// Biz Start'ta başlatıyoruz, bu yüzden MapManager zaten hazır olur.
/// </summary>
public class GameBootstrap : MonoBehaviour
{
    [Header("Manager Referansları")]
    public MapManager mapManager;
    public EconomyManager economyManager;
    public ArmyManager armyManager;
    public NewGameUIManager uiManager;
    public TurnManager turnManager;

    void Awake()
    {
        DeterministicRandom.EnsureWorldSeed();
        NewGameUIManager newUI = NewGameUIManager.Instance;
        if (newUI == null) newUI = uiManager != null ? uiManager : FindObjectOfType<NewGameUIManager>();
        if (newUI != null && !newUI.isActiveAndEnabled) newUI = null;
        if (newUI != null) uiManager = newUI;

        // Referansları birbirine bağla
        if (turnManager != null)
        {
            turnManager.economyManager = economyManager;
            turnManager.armyManager = armyManager;
            turnManager.uiManager = uiManager;
        }

        if (economyManager != null)
            economyManager.mapManager = mapManager;

    }

    void Start()
    {
        // MapManager.Awake() zaten tamamlandı, province'lar yüklü.
        if (economyManager == null || mapManager == null)
        {
            Debug.LogError("[GameBootstrap] ❌ Manager referansları eksik! Inspector'ı kontrol et.");
            return;
        }

        economyManager.Initialize();
        Build buildings = GetComponent<Build>();
        if (buildings == null) buildings = gameObject.AddComponent<Build>();
        buildings.Initialize(mapManager, economyManager);
        if (turnManager != null && buildings.IsInitialized) turnManager.TryInitializeWorldRead();
        BuildingMapView buildingView = GetComponent<BuildingMapView>();
        if (buildingView == null) buildingView = gameObject.AddComponent<BuildingMapView>();
        buildingView.Initialize(buildings, mapManager);
        NewGameUIManager.Instance?.ConnectBuildings(buildings);
        // Resources prefab'i yon SVG'lerini build'e dahil eder; sahne atamasi gerekmez.
        TradeRouteVisualManager tradeVisuals = FindObjectOfType<TradeRouteVisualManager>();
        if (tradeVisuals == null)
        {
            GameObject prefab = Resources.Load<GameObject>("TradeRouteVisuals");
            if (prefab != null)
                tradeVisuals = Instantiate(prefab).GetComponent<TradeRouteVisualManager>();
            else
                Debug.LogError("[TradeRouteVisuals] Resources/TradeRouteVisuals prefab eksik.");
        }
        if (tradeVisuals != null)
            tradeVisuals.Initialize(mapManager, CountryManager.Instance, DiplomacyManager.Instance, turnManager);

        // TurnManager.Start() ile çakışmaması için burada da UI'ı çiz
        (NewGameUIManager.Instance != null ? NewGameUIManager.Instance : uiManager)?.RefreshAll();
    }
}
