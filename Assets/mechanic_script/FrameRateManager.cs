using System;
using UnityEngine;

/// <summary>
/// Oyunun hedef kare hizini merkezi olarak uygular.
/// Ayarlar UI'si ileride bu sinifi kullanarak secimi degistirebilir.
/// </summary>
[DefaultExecutionOrder(-1000)]
public sealed class FrameRateManager : MonoBehaviour
{
    public enum FrameRateLimit
    {
        Fps30 = 30,
        Fps45 = 45,
        Fps60 = 60,
        Fps90 = 90,
        Fps120 = 120,
        Unlimited = -1
    }

    public static FrameRateManager Instance { get; private set; }

    [SerializeField]
    [InspectorName("Başlangıç FPS Sınırı")]
    [Tooltip("Play Mode baslangicinda uygulanacak FPS siniri. UI ayarlari baglanana kadar buradan denenebilir.")]
    FrameRateLimit initialLimit = FrameRateLimit.Fps60;

    public FrameRateLimit CurrentLimit { get; private set; } = FrameRateLimit.Fps60;
    public int CurrentFramesPerSecond => (int)CurrentLimit;

    public event Action<FrameRateLimit> LimitChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        if (Instance != null) return;

        GameObject root = new GameObject("FrameRateManager");
        DontDestroyOnLoad(root);
        root.AddComponent<FrameRateManager>();
    }

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            // This component can share GameControl with the world bootstrap.
            // Removing its host would prevent the new scene from initializing.
            Destroy(this);
            return;
        }

        // Persist only a dedicated FPS object, never GameControl or its children.
        if (transform.parent != null || transform.childCount > 0 || GetComponents<Component>().Length > 2)
        {
            var root = new GameObject("FrameRateManager");
            var persistent = root.AddComponent<FrameRateManager>();
            if (persistent != null) persistent.SetLimit(initialLimit);
            Destroy(this);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);
        CurrentLimit = initialLimit;
        ApplyLimit(CurrentLimit);
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    /// <summary>
    /// Yeni limiti uygular ve UI'nin dinleyebilmesi icin degisim eventi yayinlar.
    /// </summary>
    public void SetLimit(FrameRateLimit limit)
    {
        if (!IsSupportedLimit(limit)) return;

        bool changed = CurrentLimit != limit;
        CurrentLimit = limit;
        ApplyLimit(limit);

        if (changed) LimitChanged?.Invoke(limit);
    }

    /// <summary>
    /// Dropdown gibi UI kontrollerinden gelen sayisal secimi guvenli sekilde uygular.
    /// Sınırsız secenegi -1 ile temsil edilir.
    /// </summary>
    public bool TrySetLimit(int framesPerSecond)
    {
        FrameRateLimit limit;
        if (!TryParseLimit(framesPerSecond, out limit)) return false;

        SetLimit(limit);
        return true;
    }

    public static bool IsSupportedLimit(FrameRateLimit limit)
    {
        return limit == FrameRateLimit.Fps30 ||
               limit == FrameRateLimit.Fps45 ||
               limit == FrameRateLimit.Fps60 ||
               limit == FrameRateLimit.Fps90 ||
               limit == FrameRateLimit.Fps120 ||
               limit == FrameRateLimit.Unlimited;
    }

    public static bool TryParseLimit(int framesPerSecond, out FrameRateLimit limit)
    {
        switch (framesPerSecond)
        {
            case 30: limit = FrameRateLimit.Fps30; return true;
            case 45: limit = FrameRateLimit.Fps45; return true;
            case 60: limit = FrameRateLimit.Fps60; return true;
            case 90: limit = FrameRateLimit.Fps90; return true;
            case 120: limit = FrameRateLimit.Fps120; return true;
            case -1: limit = FrameRateLimit.Unlimited; return true;
            default:
                limit = FrameRateLimit.Fps60;
                return false;
        }
    }

    public static FrameRateLimit[] GetAvailableLimits()
    {
        return new[]
        {
            FrameRateLimit.Fps30,
            FrameRateLimit.Fps45,
            FrameRateLimit.Fps60,
            FrameRateLimit.Fps90,
            FrameRateLimit.Fps120,
            FrameRateLimit.Unlimited
        };
    }

    static void ApplyLimit(FrameRateLimit limit)
    {
        // VSync acikken Application.targetFrameRate limiti goz ardi edilir.
        // Secilebilir FPS degerlerinin gercekten uygulanmasi icin kapatiyoruz.
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = (int)limit;
    }
}
