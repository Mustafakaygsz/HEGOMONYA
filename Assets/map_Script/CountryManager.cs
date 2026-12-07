using System.Collections.Generic;
using UnityEngine;
using System.IO;

[System.Serializable]
public class CountryData
{
    public string tag;
    public string name;
    public string display_name_ascii;
    public string primary_color;
    public string occupied_color;
    public int tech_level = 1;
    public int military_tech = 1;
    // Yeni oyundaki başlangıç hazinesi. Alan JSON'da yoksa EconomyManager
    // güvenli varsayılan değere (1000) geri döner.
    public float treasury;
    public string capital_province_id;
    public CountryLabelPositionData initial_label;
    [System.NonSerialized] public bool has_treasury;
    [System.NonSerialized] public Color primaryColor;
    [System.NonSerialized] public Color occupiedColor;
    public string DisplayName => !string.IsNullOrEmpty(name) ? name : (!string.IsNullOrEmpty(display_name_ascii) ? display_name_ascii : tag);
}

[System.Serializable]
public class CountryLabelPositionData
{
    public string text;
    public float u, v, angle, fontSize, characterSpacing, heightWorld;
    public bool coastal;
}

[System.Serializable]
public class CountryCapitalData
{
    public string tag;
    public string province_id;
}

[System.Serializable]
public class CountryCapitalList
{
    public List<CountryCapitalData> capitals = new List<CountryCapitalData>();
}

public class CountryManager : MonoBehaviour
{
    // â”€â”€ Singleton â”€â”€
    public static CountryManager Instance { get; private set; }
    // Harita sunumu, yalnız etkilenmiş ülkelerin footprint cache'ini yeniler.
    public static event System.Action<string, string> OnProvinceControllerChanged;

    public MapManager mapManager;

    // Etiket yÃ¶neticisinin tam isimleri okuyabilmesi iÃ§in public yapÄ±ldÄ±
    public Dictionary<string, CountryData> countries = new();

    private bool _countryDataLoaded;
    private readonly Dictionary<string, Coroutine> _conquestColorTransitions = new Dictionary<string, Coroutine>();
    private readonly Dictionary<string, string> _battlePresentationControllers = new Dictionary<string, string>();
    private readonly List<string> _battlePresentationProvinceIds = new List<string>();

    [Header("Oyuncu Ãœlkesi")]
    [Tooltip("Oyuncu tag'i tek buradan ayarlanir: ulke icin TR, izleyici modu icin izleyici yazin.")]
    public string PlayerTag = "";

    [Header("Fetih Gecisi")]
    [Range(0.05f, 0.8f)] public float conquestTransitionDuration = 0.22f;

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        PlayerTag = (PlayerTag ?? "").Trim().ToUpperInvariant();
    }

    void Start()
    {
        // 1. Ãœlke verilerini JSON'dan yÃ¼kle
        EnsureCountryDataLoaded();

        // 2. Renkleri vilayetlere ata
        AssignColorsToProvinces();

        // 3. HaritayÄ± boya
        mapManager.RefreshPaintColors();
    }

    // --- YARDIMCI METOTLAR ---

    /// <summary>
    /// Ãœlke JSON verisini bir kez yÃ¼kler. EconomyManager sahne baÅŸlangÄ±cÄ±nda
    /// CountryManager.Start() Ã¶nce Ã§alÄ±ÅŸsa bile hazine ayarlarÄ±na eriÅŸebilsin.
    /// </summary>
    public void EnsureCountryDataLoaded()
    {
        if (_countryDataLoaded) return;

        LoadCountries();
        LoadCapitals();
        _countryDataLoaded = true;
    }

    public IReadOnlyDictionary<string, CountryData> GetAllCountries()
    {
        EnsureCountryDataLoaded();
        return countries;
    }

    void LoadCountries()
    {
        string json = ReadFile("countries");
        if (json != null) ParseCountriesManual(json);
    }

    void ParseCountriesManual(string json)
    {
        json = json.Trim();
        if (json.StartsWith("{")) json = json.Substring(1, json.Length - 2).Trim();

        int i = 0;
        while (i < json.Length)
        {
            int tagStart = json.IndexOf('"', i); if (tagStart < 0) break;
            int tagEnd = json.IndexOf('"', tagStart + 1); if (tagEnd < 0) break;
            string tag = json.Substring(tagStart + 1, tagEnd - tagStart - 1);

            int objStart = json.IndexOf('{', tagEnd); if (objStart < 0) break;
            int objEnd = FindMatchingBrace(json, objStart); if (objEnd < 0) break;

            try
            {
                string objectJson = json.Substring(objStart, objEnd - objStart + 1);
                var cd = JsonUtility.FromJson<CountryData>(objectJson);
                if (cd != null)
                {
                    cd.tag = tag;
                    cd.has_treasury = objectJson.IndexOf("\"treasury\"", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    ColorUtility.TryParseHtmlString(NormalizeHex(cd.primary_color), out cd.primaryColor);
                    if (!string.IsNullOrEmpty(cd.occupied_color) && ColorUtility.TryParseHtmlString(NormalizeHex(cd.occupied_color), out cd.occupiedColor))
                    {
                        // JSON'da o ulke icin ozel isgal rengi tanimli.
                    }
                    else
                    {
                        // Isgal altindaki toprak, ilhak edilmis topraktan daha acik gorunur.
                        cd.occupiedColor = Color.Lerp(cd.primaryColor, Color.white, 0.4f);
                    }
                    if (cd.tech_level <= 0) cd.tech_level = 1;
                    if (cd.military_tech <= 0) cd.military_tech = cd.tech_level;
                    countries[tag] = cd;
                }
            }
            catch { }

            i = objEnd + 1;
        }
    }

    void AssignColorsToProvinces()
    {
        foreach (var p in mapManager.GetAllProvinces())
        {
            if (p.IsSea) continue;

            if (countries.TryGetValue(p.DisplayedOwnerTag, out CountryData c))
            {
                if (string.IsNullOrEmpty(p.controllerTag)) p.ControllerTag = c.tag;
                p.displayColor = p.ControllerTag != p.OwnerTag ? c.occupiedColor : c.primaryColor;

                // ğŸŒŸ YENÄ° EKLENDÄ°: ArtÄ±k Ã¼lkenin tam adÄ±nÄ± da ÅŸehre kaydediyoruz.
                p.ownerName = c.DisplayName;

                p.hasOwner = true;
            }
        }
    }

    static int FindMatchingBrace(string s, int start)
    {
        int depth = 0; bool inStr = false;
        for (int i = start; i < s.Length; i++)
        {
            if (s[i] == '"' && (i == 0 || s[i - 1] != '\\')) inStr = !inStr;
            if (inStr) continue;
            if (s[i] == '{') depth++; else if (s[i] == '}') { if (--depth == 0) return i; }
        }
        return -1;
    }

    // â”€â”€ PUBLIC API â”€â”€

    /// <summary>
    /// Verilen vilayet oyuncuya ait mi?
    /// </summary>
    public bool IsPlayerProvince(string provinceId)
    {
        // MapManager.Instance null ise hata vermemesi iÃ§in ?. kullanalÄ±m
        var province = MapManager.Instance?.GetProvince(provinceId);
        if (province == null) return false;

        string tag = province.OwnerTag;
        return tag == PlayerTag;
    }

    /// <summary>
    /// Oyuncu Ã¼lkesinin tam adÄ±nÄ± dÃ¶ndÃ¼rÃ¼r.
    /// </summary>
    public string GetPlayerCountryName()
    {
        if (string.IsNullOrEmpty(PlayerTag)) return "Bilinmiyor";
        return countries.TryGetValue(PlayerTag, out CountryData c) ? c.DisplayName : PlayerTag;
    }

    void LoadCapitals()
    {
        TextAsset asset = Resources.Load<TextAsset>(mapManager != null && mapManager.UsesHexWorld ? "Data/HexWorld/gameplay_capitals" : "Data/capitals");
        if (asset == null) return;

        CountryCapitalList list = JsonUtility.FromJson<CountryCapitalList>(asset.text);
        if (list == null || list.capitals == null) return;

        foreach (CountryCapitalData capital in list.capitals)
        {
            if (capital == null || string.IsNullOrEmpty(capital.tag) || string.IsNullOrEmpty(capital.province_id)) continue;
            if (countries.TryGetValue(capital.tag, out CountryData country))
                country.capital_province_id = capital.province_id;
        }
    }

    /// <summary>
    /// JSON'daki yeni oyun başlangıç hazinesini döndürür.
    /// </summary>
    public bool TryGetConfiguredTreasury(string countryTag, out float value)
    {
        value = 0f;
        if (string.IsNullOrEmpty(countryTag)) return false;

        EnsureCountryDataLoaded();
        if (!countries.TryGetValue(countryTag, out CountryData country) || country == null)
            return false;

        if (!country.has_treasury || float.IsNaN(country.treasury) || float.IsInfinity(country.treasury) || country.treasury < 0f)
            return false;

        value = country.treasury;
        return true;
    }

    public bool HasOwnedLandProvinces(string countryTag)
    {
        if (string.IsNullOrEmpty(countryTag)) return false;

        EconomyManager economy = EconomyManager.Instance;
        if (economy != null)
            return economy.GetOwnedProvinces(countryTag).Count > 0;

        if (mapManager == null) return false;
        foreach (ProvinceData province in mapManager.GetAllProvinces())
        {
            if (province != null && province.IsLand && province.OwnerTag == countryTag)
                return true;
        }
        return false;
    }

    public string GetCapitalProvinceId(string countryTag)
    {
        if (string.IsNullOrEmpty(countryTag) || mapManager == null) return "";

        if (countries.TryGetValue(countryTag, out CountryData country) && !string.IsNullOrEmpty(country.capital_province_id))
        {
            ProvinceData capital = mapManager.GetProvince(country.capital_province_id);
            if (capital != null && capital.IsLand && capital.OwnerTag == countryTag)
                return capital.id;
        }

        // Baslangic baskenti isgal edildiyse en guclu elde kalan vilayet gecici merkez olur.
        EconomyManager economy = EconomyManager.Instance;
        List<string> ownedProvinceIds = economy != null ? economy.GetOwnedProvinces(countryTag) : null;
        if (ownedProvinceIds == null || ownedProvinceIds.Count == 0) return "";

        string fallbackId = "";
        float fallbackScore = float.MinValue;
        foreach (string provinceId in ownedProvinceIds)
        {
            ProvinceData province = mapManager.GetProvince(provinceId);
            ProvinceRuntimeData runtime = economy.GetProvince(provinceId);
            if (province == null || runtime == null || !province.IsLand) continue;

            float score = runtime.Economy + (runtime.Population * 0.01f) + (runtime.Loyalty * 10f);
            if (score <= fallbackScore) continue;

            fallbackScore = score;
            fallbackId = province.id;
        }

        return fallbackId;
    }


    /// <summary>
    /// Ulkenin askeri teknoloji seviyesini dondurur.
    /// JSON'da military_tech yoksa tech_level kullanilir.
    /// </summary>
    public int GetMilitaryTechLevel(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return 1;
        if (!countries.TryGetValue(tag, out CountryData c)) return 1;

        int tech = c.military_tech > 0 ? c.military_tech : c.tech_level;
        return Mathf.Max(1, tech);
    }

    public void SetMilitaryTechLevel(string tag, int level)
    {
        if (string.IsNullOrEmpty(tag)) return;
        if (!countries.TryGetValue(tag, out CountryData c)) return;
        c.military_tech = Mathf.Max(1, level);
    }

    // Hareket/combat sonucu yalnizca fiili kontrol degisir; anayasal sahiplik
    // baris konferansina kadar OwnerTag'de kalir.
    public bool OccupyProvince(string provinceId, string occupierTag)
    {
        if (mapManager == null || string.IsNullOrEmpty(provinceId) || string.IsNullOrEmpty(occupierTag)) return false;
        ProvinceData p = mapManager.GetProvince(provinceId);
        if (p == null || p.IsSea) return false;

        string oldControllerTag = p.ControllerTag;
        p.ControllerTag = occupierTag;
        p.hasOwner = true;

        ApplyControllerVisualForProvince(p, occupierTag);
        // Paint texture tek kez LateUpdate'te uygulanir; her fetihte senkron
        // GPU upload yapmak tur icindeki savas akisini durdurur.
        mapManager.RepaintProvinceFast(p, false);
        RefreshAllProvinceColorsForTag(oldControllerTag);
        RefreshAllProvinceColorsForTag(occupierTag);
        StartConquestColorTransition(p, occupierTag);
        if (oldControllerTag != occupierTag)
            OnProvinceControllerChanged?.Invoke(oldControllerTag, occupierTag);
        return true;
    }

    public string GetProvincePresentationController(ProvinceData province)
    {
        if (province == null) return null;
        return _battlePresentationControllers.TryGetValue(province.id, out string controller)
            ? controller : province.ControllerTag;
    }

    public void BeginBattleOccupationPresentation(IReadOnlyList<ArmyManager.CombatReport> reports)
    {
        EndBattleOccupationPresentation();
        if (reports == null || mapManager == null) return;
        foreach (ArmyManager.CombatReport report in reports)
        {
            if (report == null || !report.hasPresentationState || string.IsNullOrEmpty(report.controllerBefore) ||
                _battlePresentationControllers.ContainsKey(report.toId)) continue;
            ProvinceData province = mapManager.GetProvince(report.toId);
            if (province == null || !province.IsLand) continue;
            _battlePresentationControllers[province.id] = report.controllerBefore;
            CancelConquestColorTransition(province.id);
            ApplyProvincePresentation(province, report.controllerBefore);
            mapManager.RepaintProvinceFast(province, false);
        }
    }

    public void PresentBattleOccupation(ArmyManager.CombatReport report)
    {
        if (report == null || !report.hasPresentationState || mapManager == null ||
            string.IsNullOrEmpty(report.controllerAfter)) return;
        ProvinceData province = mapManager.GetProvince(report.toId);
        if (province == null || !province.IsLand || !_battlePresentationControllers.ContainsKey(province.id)) return;
        _battlePresentationControllers[province.id] = report.controllerAfter;
        ApplyProvincePresentation(province, report.controllerAfter);
        mapManager.RepaintProvinceFast(province, false);
        if (report.controllerBefore != report.controllerAfter)
            StartConquestColorTransition(province, report.controllerAfter);
    }

    public void EndBattleOccupationPresentation()
    {
        if (_battlePresentationControllers.Count == 0) return;
        _battlePresentationProvinceIds.Clear();
        _battlePresentationProvinceIds.AddRange(_battlePresentationControllers.Keys);
        _battlePresentationControllers.Clear();
        foreach (string id in _battlePresentationProvinceIds)
        {
            ProvinceData province = mapManager?.GetProvince(id);
            if (province == null) continue;
            CancelConquestColorTransition(id);
            ApplyProvincePresentation(province, province.ControllerTag);
            mapManager.RepaintProvinceFast(province, false);
        }
        _battlePresentationProvinceIds.Clear();
    }

    // Geriye donuk cagricilar icin isgal anlami korunur.
    public bool ConquerProvince(string provinceId, string newOwnerTag) => OccupyProvince(provinceId, newOwnerTag);

    // Kalici sahiplik yalnizca baris antlasmasi sonucunda degisir.
    public bool AnnexProvince(string provinceId, string newOwnerTag)
    {
        if (mapManager == null || string.IsNullOrEmpty(provinceId) || string.IsNullOrEmpty(newOwnerTag)) return false;
        ProvinceData p = mapManager.GetProvince(provinceId);
        if (p == null || p.IsSea) return false;

        CancelConquestColorTransition(provinceId);
        string oldOwnerTag = p.OwnerTag;
        string oldControllerTag = p.ControllerTag;
        var armyRuntime = EconomyManager.Instance?.GetProvince(provinceId);
        string previousTroopOwner = !string.IsNullOrEmpty(armyRuntime?.TroopOwnerTag) ? armyRuntime.TroopOwnerTag : oldOwnerTag;
        ArmyManager.Instance?.PreserveTroopActionOnOwnerChange(provinceId, previousTroopOwner, newOwnerTag);
        p.OwnerTag = newOwnerTag;
        p.ControllerTag = newOwnerTag;
        p.hasOwner = true;
        ApplyControllerVisualForProvince(p, newOwnerTag);
        mapManager.RepaintProvinceFast(p, false);
        armyRuntime?.SetTroopOwnerTag(newOwnerTag);
        EconomyManager.Instance?.TransferProvinceOwnership(provinceId, oldOwnerTag, newOwnerTag);
        EconomyManager.Instance?.GetProvince(provinceId)?.OnConquered();

        if (oldOwnerTag != newOwnerTag && !HasOwnedLandProvinces(oldOwnerTag))
        {
            ArmyManager.Instance?.RemoveAllTroopsForCountry(oldOwnerTag);
            DiplomacyManager.Instance?.ResolveCountryElimination(oldOwnerTag);
        }

        RefreshAllProvinceColorsForTag(oldOwnerTag);
        RefreshAllProvinceColorsForTag(newOwnerTag);
        if (oldControllerTag != newOwnerTag)
            OnProvinceControllerChanged?.Invoke(oldControllerTag, newOwnerTag);
        return true;
    }

    void StartConquestColorTransition(ProvinceData province, string controllerTag)
    {
        if (province == null || string.IsNullOrEmpty(province.id) || string.IsNullOrEmpty(controllerTag)) return;
        CancelConquestColorTransition(province.id);
        Coroutine transition = StartCoroutine(AnimateConquestColorTransition(province, controllerTag));
        if (transition != null) _conquestColorTransitions[province.id] = transition;
    }

    void CancelConquestColorTransition(string provinceId)
    {
        if (string.IsNullOrEmpty(provinceId) || !_conquestColorTransitions.TryGetValue(provinceId, out Coroutine transition)) return;
        if (transition != null) StopCoroutine(transition);
        _conquestColorTransitions.Remove(provinceId);
    }

    System.Collections.IEnumerator AnimateConquestColorTransition(ProvinceData province, string newOwnerTag)
    {
        if (province == null || mapManager == null) yield break;
        if (!countries.TryGetValue(newOwnerTag, out CountryData c) || c == null)
        {
            mapManager.RebuildPaintAll();
            yield break;
        }

        // Fetih esnasinda secili/tiklama tintini kapat.
        mapManager.ClearSelectionTint();

        Color target = newOwnerTag != province.OwnerTag ? c.occupiedColor : c.primaryColor;
        Color start = Color.Lerp(target, Color.white, 0.45f); // acik ton
        float duration = Mathf.Max(0.05f, conquestTransitionDuration);
        float elapsed = 0f;
        while (elapsed < duration)
        {
            if (GetProvincePresentationController(province) != newOwnerTag)
            {
                _conquestColorTransitions.Remove(province.id);
                yield break;
            }
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            float eased = Mathf.SmoothStep(0f, 1f, t);
            province.displayColor = Color.Lerp(start, target, eased);
            mapManager.RepaintProvinceFast(province, false);
            yield return null;
        }

        province.displayColor = target;
        mapManager.RepaintProvinceFast(province, false);
        _conquestColorTransitions.Remove(province.id);
    }

    void RefreshAllProvinceColorsForTag(string tag)
    {
        if (string.IsNullOrEmpty(tag) || mapManager == null) return;
        List<string> ownedProvinceIds = EconomyManager.Instance?.GetOwnedProvinces(tag);
        if (ownedProvinceIds != null && ownedProvinceIds.Count > 0)
        {
            for (int i = 0; i < ownedProvinceIds.Count; i++)
            {
                ProvinceData province = mapManager.GetProvince(ownedProvinceIds[i]);
                if (province != null && province.ControllerTag == tag) ApplyControllerVisualForProvince(province, tag);
            }
            return;
        }

        foreach (var province in mapManager.GetAllProvinces())
        {
            if (province.ControllerTag == tag)
                ApplyControllerVisualForProvince(province, tag);
        }
    }

    void ApplyControllerVisualForProvince(ProvinceData province, string controllerTag)
    {
        if (province == null || string.IsNullOrEmpty(controllerTag) || !countries.ContainsKey(controllerTag)) return;
        province.ControllerTag = controllerTag;
        ApplyProvincePresentation(province, GetProvincePresentationController(province));
    }

    void ApplyProvincePresentation(ProvinceData province, string controllerTag)
    {
        if (province == null || string.IsNullOrEmpty(controllerTag)) return;
        if (countries.TryGetValue(controllerTag, out CountryData c) && c != null)
        {
            province.displayColor = controllerTag != province.OwnerTag ? c.occupiedColor : c.primaryColor;
            province.ownerName = c.DisplayName;
            province.ownerColor = c.primaryColor;
            province.hasOwner = true;
        }
    }

    static string NormalizeHex(string h) => string.IsNullOrEmpty(h) ? "#808080" : (h.StartsWith("#") && h.Length == 4 ? "#" + h[1] + h[1] + h[2] + h[2] + h[3] + h[3] : h);

    string ReadFile(string f)
    {
        if (f == "countries" && mapManager != null && mapManager.UsesHexWorld)
            return Resources.Load<TextAsset>("Data/HexWorld/gameplay_countries")?.text;
        var a = Resources.Load<TextAsset>($"Data/{f}");
        if (a != null) return a.text;

        string path = Path.Combine(Application.streamingAssetsPath, f + ".json");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }
}

