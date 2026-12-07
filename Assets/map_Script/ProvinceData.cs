using System.Collections.Generic;
using UnityEngine;

[System.Serializable]
public class ProvinceData
{
    // â”€â”€ JSON'dan gelen temel alanlar â”€â”€
    public string id;
    public string name;
    public string display_name_ascii;
    public string type;       // "land" | "lake" | "sea" | "ocean"
    public string group;
    public string color;      // "#rrggbb"
    public int encoding;
    public string owner_tag;
    // Senaryo başlangıcındaki değişmez ana vatan sahibi. Fetihlerde OwnerTag değişir,
    // bu alan değişmez ve eski save'lerde boşsa başlangıç sahibiyle doldurulur.
    public string core_owner_tag;
    public float cx;
    public float cy;
    public float min_x;
    public float min_y;
    public float max_x;
    public float max_y;

    // â”€â”€ JSON'dan gelen ekonomi/nÃ¼fus alanlarÄ± â”€â”€
    // Default deÄŸer YOK â€” JsonUtility JSON'daki deÄŸeri okusun
    public int ekonomi;
    public int nufus;
    public int sadakat;

    // â”€â”€ Sistem iÃ§in oluÅŸturulanlar (Otomatik Dolacak) â”€â”€
    public List<string> neighbors = new List<string>();
    [System.NonSerialized] public int pixelCount = 0;

    // â”€â”€ Runtime (Oyun iÃ§i) â”€â”€
    [System.NonSerialized] public Color mapColor;
    [System.NonSerialized] public Color displayColor;
    [System.NonSerialized] public string ownerTag = "";
    // Savas sirasinda haritayi fiilen yoneten taraf. Bos oldugunda sahip
    // kontrol eder; bu sayede eski kayitlar guvenle varsayilan davranisini korur.
    [System.NonSerialized] public string controllerTag = "";
    [System.NonSerialized] public string ownerName = "";
    [System.NonSerialized] public Color ownerColor = Color.clear;
    [System.NonSerialized] public bool hasOwner = false;

    // â”€â”€ Askeri (Runtime) â”€â”€
    [System.NonSerialized] public int wealth = 0;
    [System.NonSerialized] public int troops = 0;

    // â”€â”€ YardÄ±mcÄ± Kurallar â”€â”€
    public string OwnerTag
    {
        get => string.IsNullOrEmpty(ownerTag) ? owner_tag : ownerTag;
        set { ownerTag = value ?? ""; owner_tag = value ?? ""; FinanceWorldRevision.TerritoryChanged(id); }
    }

    public string ControllerTag
    {
        get => string.IsNullOrEmpty(controllerTag) ? OwnerTag : controllerTag;
        set { controllerTag = value ?? ""; FinanceWorldRevision.TerritoryChanged(id); }
    }

    // Harita ve vilayet etiketlerinde görünen sahip işgalciyi izler; kalıcı
    // sahiplik ve idari haklar OwnerTag üzerinden ayrı kalır.
    public string DisplayedOwnerTag => ControllerTag;

    public string CoreOwnerTag
    {
        get => !string.IsNullOrEmpty(core_owner_tag) ? core_owner_tag : owner_tag;
        set => core_owner_tag = value ?? "";
    }

    public bool HasOwner => !string.IsNullOrEmpty(OwnerTag) && OwnerTag != "SEA" && OwnerTag != "OCEAN";
    public bool IsLand => type == "land";
    public bool IsLake => type == "lake";
    public bool IsSea => type == "sea" || type == "ocean";
    public bool IsWater => IsLake || IsSea;
    public bool IsOcean => type == "ocean" || group == "ocean" || OwnerTag == "OCEAN";
    public bool IsOwned => HasOwner;

    public string DisplayName => !string.IsNullOrEmpty(name) ? name : (!string.IsNullOrEmpty(display_name_ascii) ? display_name_ascii : id);
}

[System.Serializable]
public class ProvinceList
{
    public List<ProvinceData> provinces;
}


/// <summary>Invalidates derived finance only; never settles or advances the simulation.</summary>
public static class FinanceWorldRevision
{
    public static long Value { get; private set; }
    public static long IncomeValue { get; private set; }
    public static long MapValue { get; private set; }
    public static long ReadValue { get; private set; }
    public static event System.Action<string> ProvinceStateChanged;
    public static event System.Action<string> ProvinceTerritoryChanged;
    public static void ReadChanged() { unchecked { ReadValue++; } }
    public static void Changed() { unchecked { Value++; IncomeValue++; ReadValue++; } }
    public static void MapChanged() { unchecked { MapValue++; Value++; IncomeValue++; ReadValue++; } }
    // Kuyruk değişir; teslim edilmemiş asker ülke gelir girdilerini değiştirmez.
    public static void ProductionQueueChanged() { unchecked { Value++; ReadValue++; } }
    public static void ProvinceChanged(string id)
    { Changed(); if (!string.IsNullOrEmpty(id)) ProvinceStateChanged?.Invoke(id); }
    public static void TerritoryChanged(string id)
    { MapChanged(); if (!string.IsNullOrEmpty(id)) ProvinceTerritoryChanged?.Invoke(id); }
}

