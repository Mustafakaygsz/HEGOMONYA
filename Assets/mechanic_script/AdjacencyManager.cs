using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// adjacency_simple.json'ı okur ve kara komşusu sorgularını sağlar.
///
/// KURULUM:
/// - adjacency_simple.json dosyasını Resources/Data/ veya StreamingAssets/ altına koy
/// - Sahnedeki herhangi bir GO'ya bu scripti ekle (veya GameBootstrap'ta Initialize çağır)
/// </summary>
public class AdjacencyManager : MonoBehaviour
{
    // Yalnızca MapV2 adjacency verisi kullanılır; eski veri paketi devre dışıdır.
    private const string ActiveMapDataFolder = "Data/MapV2";
    public static AdjacencyManager Instance { get; private set; }

    // provinceId → kara komşuları listesi
    private Dictionary<string, List<string>> _landNeighbors = new();
    // provinceId → deniz komşuları listesi
    private Dictionary<string, List<string>> _seaNeighbors = new();
    // Geographic topology stays fixed during turns. Keep its merged lists separate
    // from mutable ownership/access rules, which pathfinding still checks live.
    private readonly Dictionary<string, IReadOnlyList<string>> _allNeighbors = new();
    private readonly Dictionary<string, IReadOnlyList<string>> _orderedNeighbors = new();
    private static readonly List<string> EmptyNeighbors = new();
    bool initialized;
    public void EnsureInitialized() { if (!initialized) { LoadAdjacency(); initialized = true; } }

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    void Start()
    {
        EnsureInitialized();
    }

    // ── Yükleme ──

    void LoadAdjacency()
    {
        _orderedNeighbors.Clear();
        _allNeighbors.Clear();
        string json = ReadFile("adjacency");
        if (string.IsNullOrEmpty(json))
        {
            MergeRuntimePixelNeighbors();
            return;
        }

        ParseAdjacency(json);
        MergeRuntimePixelNeighbors();
    }

    // MapManager, ID map'in sol/sağ kenarını da komşuluk olarak üretir.
    // Statik adjacency verisi eskiyse bu bağlantıları kaybetmemek için runtime
    // komşuluklarını mevcut listelere ekliyoruz.
    void MergeRuntimePixelNeighbors()
    {
        _orderedNeighbors.Clear();
        _allNeighbors.Clear();
        MapManager mapManager = MapManager.Instance;
        if (mapManager == null) return;

        foreach (ProvinceData province in mapManager.GetAllProvinces())
        {
            if (province == null || province.neighbors == null) continue;

            Dictionary<string, List<string>> target = province.IsSea
                ? _seaNeighbors
                : province.IsLand ? _landNeighbors : null;
            if (target == null) continue;

            if (!target.TryGetValue(province.id, out List<string> list))
            {
                list = new List<string>();
                target[province.id] = list;
            }

            foreach (string neighborId in province.neighbors)
            {
                ProvinceData neighbor = mapManager.GetProvince(neighborId);
                bool sameTraversalType = province.IsSea ? neighbor != null && neighbor.IsSea
                    : neighbor != null && neighbor.IsLand;
                if (sameTraversalType && !list.Contains(neighborId))
                    list.Add(neighborId);
            }
        }
    }

    void ParseAdjacency(string json)
    {
        _allNeighbors.Clear();
        // JsonUtility nested dict desteklemiyor; elle parse ediyoruz.
        // Format: { "ProvinceId": { "land_neighbors": [...], "sea_neighbors": [...] }, ... }

        _landNeighbors.Clear();
        _seaNeighbors.Clear();
        int i = 0;

        // Dış { } atla
        i = json.IndexOf('{');
        if (i < 0) return;
        i++; // '{' geç

        while (i < json.Length)
        {
            // Vilayet adını oku
            int keyStart = json.IndexOf('"', i);
            if (keyStart < 0) break;
            int keyEnd = json.IndexOf('"', keyStart + 1);
            if (keyEnd < 0) break;
            string provinceId = json.Substring(keyStart + 1, keyEnd - keyStart - 1);

            // Bu vilayet bloğunu bul { }
            int objStart = json.IndexOf('{', keyEnd);
            if (objStart < 0) break;
            int objEnd = FindMatchingBrace(json, objStart);
            if (objEnd < 0) break;

            string block = json.Substring(objStart, objEnd - objStart + 1);

            // land_neighbors dizisini çıkar
            List<string> landList = ExtractStringArray(block, "land_neighbors");
            _landNeighbors[provinceId] = landList;
            List<string> seaList = ExtractStringArray(block, "sea_neighbors");
            _seaNeighbors[provinceId] = seaList;

            i = objEnd + 1;
        }
    }

    /// <summary>
    /// JSON bloğunda "key": ["a","b",...] dizisini çıkarır.
    /// </summary>
    List<string> ExtractStringArray(string block, string key)
    {
        var result = new List<string>();

        int keyIdx = block.IndexOf($"\"{key}\"");
        if (keyIdx < 0) return result;

        int arrStart = block.IndexOf('[', keyIdx);
        if (arrStart < 0) return result;
        int arrEnd = block.IndexOf(']', arrStart);
        if (arrEnd < 0) return result;

        string arrContent = block.Substring(arrStart + 1, arrEnd - arrStart - 1);
        // "val1","val2" şeklini parçala
        int pos = 0;
        while (pos < arrContent.Length)
        {
            int q1 = arrContent.IndexOf('"', pos);
            if (q1 < 0) break;
            int q2 = arrContent.IndexOf('"', q1 + 1);
            if (q2 < 0) break;
            string val = arrContent.Substring(q1 + 1, q2 - q1 - 1).Trim();
            if (!string.IsNullOrEmpty(val)) result.Add(val);
            pos = q2 + 1;
        }

        return result;
    }

    static int FindMatchingBrace(string s, int start)
    {
        int depth = 0; bool inStr = false;
        for (int i = start; i < s.Length; i++)
        {
            if (s[i] == '"' && (i == 0 || s[i - 1] != '\\')) inStr = !inStr;
            if (inStr) continue;
            if (s[i] == '{') depth++;
            else if (s[i] == '}') { if (--depth == 0) return i; }
        }
        return -1;
    }

    string ReadFile(string fileName)
    {
        if (MapManager.Instance != null && MapManager.Instance.UsesHexWorld)
            return Resources.Load<TextAsset>("Data/HexWorld/gameplay_" + fileName)?.text;
        var asset = Resources.Load<TextAsset>($"{ActiveMapDataFolder}/{fileName}");
        return asset != null ? asset.text : null;
    }

    // ── PUBLIC API ──

    /// <summary>
    /// Bir vilayetin kara komşularını döndürür.
    /// adjacency_simple.json'da yoksa MapManager'ın neighbors listesine fallback yapar.
    /// </summary>
    public List<string> GetLandNeighbors(string provinceId)
    {
        if (string.IsNullOrEmpty(provinceId)) return EmptyNeighbors;
        // 1. adjacency_simple'dan bak
        if (_landNeighbors.TryGetValue(provinceId, out List<string> list))
            return list;

        // 2. Fallback: MapManager'ın pixel-based neighbors listesi (sadece kara olanlar)
        ProvinceData pd = MapManager.Instance?.GetProvince(provinceId);
        if (pd == null) return EmptyNeighbors;

        var fallback = new List<string>();
        foreach (string nId in pd.neighbors)
        {
            ProvinceData n = MapManager.Instance?.GetProvince(nId);
            if (n != null && n.IsLand)
                fallback.Add(nId);
        }
        _landNeighbors[provinceId] = fallback;
        return fallback;
    }

    /// <summary>
    /// İki vilayet kara komşusu mu?
    /// </summary>
    public bool AreLandNeighbors(string fromId, string toId)
    {
        if (string.IsNullOrEmpty(fromId) || string.IsNullOrEmpty(toId)) return false;
        if (_landNeighbors.TryGetValue(fromId, out List<string> list)) return list.Contains(toId);

        ProvinceData pd = MapManager.Instance?.GetProvince(fromId);
        if (pd == null || pd.neighbors == null) return false;

        MapManager mm = MapManager.Instance;
        for (int i = 0; i < pd.neighbors.Count; i++)
        {
            string neighborId = pd.neighbors[i];
            if (neighborId != toId) continue;

            ProvinceData neighbor = mm?.GetProvince(neighborId);
            return neighbor != null && neighbor.IsLand;
        }

        return false;
    }

    /// <summary>
    /// Bir vilayetin deniz komşularını döndürür.
    /// JSON'da yoksa MapManager neighbors içinden sea olanları fallback eder.
    /// </summary>
    public List<string> GetSeaNeighbors(string provinceId)
    {
        if (string.IsNullOrEmpty(provinceId)) return EmptyNeighbors;
        if (_seaNeighbors.TryGetValue(provinceId, out List<string> list))
            return list;

        ProvinceData pd = MapManager.Instance?.GetProvince(provinceId);
        if (pd == null) return EmptyNeighbors;

        var fallback = new List<string>();
        foreach (string nId in pd.neighbors)
        {
            ProvinceData n = MapManager.Instance?.GetProvince(nId);
            if (n != null && n.IsSea)
                fallback.Add(nId);
        }
        _seaNeighbors[provinceId] = fallback;
        return fallback;
    }

    /// <summary>
    /// Land + Sea komsularini birlestirir (tekrarlar temizlenir).
    /// </summary>
    public List<string> GetAllNeighbors(string provinceId)
    {
        // Preserve the existing fresh-list contract for callers that modify it.
        return new List<string>(GetAllNeighborsReadOnly(provinceId));
    }

    /// <summary>
    /// Cached, read-only geographic neighbors for hot loops. Use indexed access
    /// to avoid allocating an interface enumerator. Order matches the legacy merge.
    /// </summary>
    public IReadOnlyList<string> GetAllNeighborsReadOnly(string provinceId)
    {
        if (string.IsNullOrEmpty(provinceId)) return Array.Empty<string>();
        if (_allNeighbors.TryGetValue(provinceId, out IReadOnlyList<string> cached)) return cached;

        List<string> land = GetLandNeighbors(provinceId);
        List<string> sea = GetSeaNeighbors(provinceId);
        // Do not cache misses before MapManager has finished loading its topology.
        if (land.Count == 0 && sea.Count == 0) return Array.Empty<string>();

        HashSet<string> set = new HashSet<string>();
        foreach (string id in land) set.Add(id);
        foreach (string id in sea) set.Add(id);
        IReadOnlyList<string> merged = new List<string>(set).AsReadOnly();
        _allNeighbors[provinceId] = merged;
        return merged;
    }

    // Eski hareket tüketicilerinin sırası korunur. Karar okuması sıralı bir görünümü bir kez hazırlar.
    public IReadOnlyList<string> GetAllNeighborsDeterministicReadOnly(string provinceId)
    {
        if (string.IsNullOrEmpty(provinceId)) return Array.Empty<string>();
        if (_orderedNeighbors.TryGetValue(provinceId, out var result)) return result;
        var ordered = new List<string>(GetAllNeighborsReadOnly(provinceId));
        ordered.Sort(StringComparer.Ordinal);
        return _orderedNeighbors[provinceId] = ordered.AsReadOnly();
    }
}
