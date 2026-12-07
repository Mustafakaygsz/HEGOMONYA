using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Yerel oyuncunun 2D ses efektleri. Sahne dosyasını veya hiyerarşi tasarımını değiştirmez;
/// Inspector'da ayrılmış AudioSource/AudioClip referansları varsa onları kullanır,
/// eksik olanları çalışma zamanında Resources/SFX altından otomatik tamamlar.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(1000)]
public sealed class SoundEffectManager : MonoBehaviour
{
    public enum Effect
    {
        UIClick = 0, UIConfirm = 1, UICancel = 2, UIError = 3,
        PanelOpen = 4, PanelClose = 5, ProvinceSelect = 6, TurnEnd = 7,
        ArmyRecruit = 8, ArmyMove = 9, BattleStart = 10, BattleVictory = 11,
        BattleDefeat = 12, WarDeclared = 13, PeaceSigned = 14,
        DiplomacyAccepted = 15, DiplomacyRejected = 16, BuildingComplete = 17,
        TradeComplete = 18, ResearchComplete = 19, Notification = 20,
        GoldPayment = 21,
        GoldSlider = 22,
        BuildingConstructUpgradeClick = 23,
        ShipMove = 24,
        ShipAttack = 25,
        ShipLaunch = 26,
        MapModeChange = 27,
        LandArmyMove = 28,
        AttackingSoldier = 29,
        WarButtonFirstClick = 30,
        DefendingSoldier = 31,
        DefendingShipCannon = 32,
        FullOccupation = 33,
        ProductionPanelOpen = 34,
        WarDeclared2 = 35
    }

    [Serializable]
    public sealed class SoundEntry
    {
        public Effect effect;
        public AudioClip[] clips = new AudioClip[0];
        [Range(0f, 1f)] public float volume = 1f;
        [Min(0f)] public float cooldown = 0.08f;
        [Tooltip("Daha küçük değer daha önceliklidir. Kritik sesler için 32, UI için 128 önerilir.")]
        [Range(0, 256)] public int priority = 128;
    }

    public static SoundEffectManager Instance { get; private set; }

    [Header("Yalnızca ses efektlerine ayrılmış kaynaklar")]
    [Tooltip("Müzik/ambiyans kaynaklarını buraya atamayın. Boş kaynak kalmadığında düşük öncelikli yeni ses atlanır.")]
    [SerializeField] private AudioSource[] sources = new AudioSource[0];
    [SerializeField] private AudioMixerGroup outputGroup;
    [Header("Efekt kataloğu")]
    [SerializeField] private SoundEntry[] sounds = new SoundEntry[0];
    [Header("Oyuncu ayarları")]
    [SerializeField, Range(0f, 1f)] private float effectsVolume = 1f;
    [SerializeField] private bool muted;
    [SerializeField] private bool rememberSettings = true;

    private const string VolumeKey = "HEGOMONYA.Audio.SfxVolume";
    private const string MuteKey = "HEGOMONYA.Audio.SfxMuted";
    private const int DefaultRuntimeSourceCount = 8;

    private readonly Dictionary<Effect, SoundEntry> catalog = new Dictionary<Effect, SoundEntry>();
    private readonly Dictionary<Effect, float> lastPlayed = new Dictionary<Effect, float>();
    private readonly Dictionary<AudioSource, Effect> activeSourceEffects = new Dictionary<AudioSource, Effect>();
    private readonly HashSet<int> hookedButtonIds = new HashSet<int>();
    private readonly List<AudioSource> runtimeSources = new List<AudioSource>();
    // Oyun simülasyonunun UnityEngine.Random durumunu etkilemez.
    private readonly System.Random variationRandom = new System.Random();

    private UnityAction defaultButtonClickAction;
    private int pendingDefaultClickFrame = -1;
    private int lastSpecificEffectFrame = -1;
    private float nextButtonScanTime;

    public float EffectsVolume => effectsVolume;
    public bool IsMuted => muted;
    public static bool WasSpecificEffectPlayedThisFrame =>
        Instance != null && Instance.lastSpecificEffectFrame == Time.frameCount;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetInstance()
    {
        Instance = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureRuntimeBootstrap()
    {
        if (Application.isBatchMode || !Application.isPlaying) return;
        EnsureInstance();
        GameMusicManager.EnsureInstance();
    }

    public static SoundEffectManager EnsureInstance()
    {
        if (Instance != null) return Instance;
        if (!Application.isPlaying || Application.isBatchMode) return null;

        SoundEffectManager existing = FindObjectOfType<SoundEffectManager>();
        if (existing != null)
        {
            Instance = existing;
            return existing;
        }

        GameObject host = new GameObject("SoundEffectManager_Runtime");
        host.hideFlags = HideFlags.DontSave;
        DontDestroyOnLoad(host);
        Instance = host.AddComponent<SoundEffectManager>();
        return Instance;
    }

    public static bool IsLocalPlayer(string countryTag)
    {
        if (string.IsNullOrWhiteSpace(countryTag)) return false;
        string playerTag = CountryManager.Instance != null ? CountryManager.Instance.PlayerTag : null;
        if (string.IsNullOrWhiteSpace(playerTag) || NewGameUIManager.IsSpectatorTag(playerTag)) return false;
        return string.Equals(countryTag.Trim(), playerTag.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool Play(Effect effect)
    {
        if (!Application.isPlaying || Application.isBatchMode) return false;
        SoundEffectManager manager = EnsureInstance();
        return manager != null && manager.TryPlay(effect);
    }

    public static void Stop(Effect effect)
    {
        if (!Application.isPlaying || Application.isBatchMode || Instance == null) return;
        Instance.StopEffect(effect);
    }

    public static void NotifyButtonClicked()
    {
        if (!Application.isPlaying || Application.isBatchMode) return;
        SoundEffectManager manager = EnsureInstance();
        if (manager != null)
            manager.pendingDefaultClickFrame = Time.frameCount;
    }

    private void Awake()
    {
        defaultButtonClickAction = OnAnySceneButtonClicked;
        if (rememberSettings)
        {
            effectsVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(VolumeKey, effectsVolume));
            muted = PlayerPrefs.GetInt(MuteKey, muted ? 1 : 0) != 0;
        }
        EnsureRuntimeSources();
        RebuildCatalog();
    }

    private void OnEnable()
    {
        if (Instance == null) Instance = this;
        else if (Instance != this)
            Debug.LogWarning("SoundEffectManager: Birden fazla yönetici etkin; Instance ilk yöneticiyi kullanır.", this);

        SceneManager.sceneLoaded += OnSceneLoaded;
        nextButtonScanTime = 0f;
    }

    private void OnDisable()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        StopAll();
        lastPlayed.Clear();
        if (Instance == this) Instance = null;
    }

    private void LateUpdate()
    {
        if (!Application.isPlaying || Application.isBatchMode) return;

        if (Time.unscaledTime >= nextButtonScanTime)
        {
            nextButtonScanTime = Time.unscaledTime + 0.75f;
            HookSceneButtons();
        }

        if (pendingDefaultClickFrame == Time.frameCount)
        {
            pendingDefaultClickFrame = -1;
            if (lastSpecificEffectFrame != Time.frameCount)
                TryPlay(Effect.UIClick);
        }
        else if (pendingDefaultClickFrame >= 0 && Time.frameCount > pendingDefaultClickFrame)
        {
            pendingDefaultClickFrame = -1;
        }
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        nextButtonScanTime = 0f;
    }

    private void OnAnySceneButtonClicked()
    {
        pendingDefaultClickFrame = Time.frameCount;
    }

    public void HookButton(Button button)
    {
        if (button == null) return;
        int id = button.GetInstanceID();
        if (!hookedButtonIds.Add(id)) return;
        if (defaultButtonClickAction == null) defaultButtonClickAction = OnAnySceneButtonClicked;
        button.onClick.RemoveListener(defaultButtonClickAction);
        button.onClick.AddListener(defaultButtonClickAction);
    }

    private void HookSceneButtons()
    {
        Button[] allButtons = Resources.FindObjectsOfTypeAll<Button>();
        if (allButtons == null) return;
        for (int i = 0; i < allButtons.Length; i++)
        {
            Button button = allButtons[i];
            if (button == null || !button.gameObject.scene.IsValid()) continue;
            HookButton(button);
        }
    }

    private void EnsureRuntimeSources()
    {
        bool hasValidInspectorSource = false;
        if (sources != null)
        {
            for (int i = 0; i < sources.Length; i++)
            {
                if (sources[i] != null)
                {
                    hasValidInspectorSource = true;
                    break;
                }
            }
        }
        if (hasValidInspectorSource || !Application.isPlaying) return;

        runtimeSources.RemoveAll(s => s == null);
        while (runtimeSources.Count < DefaultRuntimeSourceCount)
        {
            AudioSource src = gameObject.AddComponent<AudioSource>();
            src.hideFlags = HideFlags.DontSave;
            src.playOnAwake = false;
            src.loop = false;
            src.spatialBlend = 0f;
            src.volume = effectsVolume;
            src.mute = muted;
            if (outputGroup != null) src.outputAudioMixerGroup = outputGroup;
            runtimeSources.Add(src);
        }
        sources = runtimeSources.ToArray();
    }

    public void RebuildCatalog()
    {
        catalog.Clear();
        lastPlayed.Clear();
        if (sounds != null)
        {
            foreach (SoundEntry entry in sounds)
            {
                if (entry == null) continue;
                if (catalog.ContainsKey(entry.effect))
                {
                    Debug.LogWarning("SoundEffectManager: Tekrarlanan efekt atlandı: " + entry.effect, this);
                    continue;
                }
                catalog.Add(entry.effect, entry);
            }
        }
        EnsureDefaultResourceEntries();
    }

    private void EnsureDefaultResourceEntries()
    {
        RegisterDefault(Effect.UIClick, 0.9f, 0.03f, 128, "SesEfektiOlmayanButonlardaCalacak");
        RegisterDefault(Effect.UIConfirm, 0.9f, 0.05f, 120, "SesEfektiOlmayanButonlardaCalacak");
        RegisterDefault(Effect.UICancel, 0.85f, 0.05f, 128, "SesEfektiOlmayanButonlardaCalacak");
        RegisterDefault(Effect.GoldPayment, 1f, 0.08f, 96, "AltinSesiOdemeler");
        RegisterDefault(Effect.TradeComplete, 1f, 0.08f, 96, "AltinSesiOdemeler");
        RegisterDefault(Effect.GoldSlider, 0.45f, 0.14f, 140, "AltinSesiSlider");
        RegisterDefault(Effect.BuildingConstructUpgradeClick, 1f, 0.08f, 80, "BinaKurmaBinaYukseltmeTiklamasi");
        RegisterDefault(Effect.BuildingComplete, 1f, 0.08f, 80, "BinaKurmaBinaYukseltmeTiklamasi");
        RegisterDefault(Effect.ShipMove, 1f, 0.1f, 72, "GemiHareket");
        RegisterDefault(Effect.ShipAttack, 1f, 0.08f, 48, "GemiSaldiriSesi");
        RegisterDefault(Effect.ShipLaunch, 1f, 0.08f, 64, "GemiSuyaInme");
        RegisterDefault(Effect.MapModeChange, 0.95f, 0.06f, 96, "HaritaModuDegistirme");
        RegisterDefault(Effect.LandArmyMove, 1f, 0.08f, 72, "KaraOrdusuHareketSesi");
        RegisterDefault(Effect.ArmyMove, 1f, 0.08f, 72, "KaraOrdusuHareketSesi");
        RegisterDefault(Effect.AttackingSoldier, 1f, 0.08f, 48, "SaldiranAskerSesi");
        RegisterDefault(Effect.BattleStart, 1f, 0.08f, 48, "SaldiranAskerSesi");
        RegisterDefault(Effect.WarDeclared, 1f, 0.15f, 32, "SavasIlaniSesi", "SavasIlaniSesi2");
        RegisterDefault(Effect.WarDeclared2, 1f, 0.15f, 32, "SavasIlaniSesi2");
        RegisterDefault(Effect.WarButtonFirstClick, 1f, 0.05f, 32, "SavasButonunaBasincaCalanIlkses");
        RegisterDefault(Effect.DefendingSoldier, 1f, 0.08f, 52, "SavunanAskerSesi");
        RegisterDefault(Effect.DefendingShipCannon, 1f, 0.08f, 48, "SavunanGemiTopAtisi");
        RegisterDefault(Effect.FullOccupation, 1f, 0.5f, 24, "TamamenIsgalSonrasiSesi");
        RegisterDefault(Effect.PeaceSigned, 1f, 0.5f, 24, "TamamenIsgalSonrasiSesi");
        RegisterDefault(Effect.BattleVictory, 1f, 0.5f, 24, "TamamenIsgalSonrasiSesi");
        RegisterDefault(Effect.ProductionPanelOpen, 1f, 0.1f, 88, "UretimPaneliAcilincaGelecekSes");
        RegisterDefault(Effect.PanelOpen, 1f, 0.1f, 88, "UretimPaneliAcilincaGelecekSes");
    }

    private void RegisterDefault(Effect effect, float volume, float cooldown, int priority, params string[] resourceNames)
    {
        if (catalog.TryGetValue(effect, out SoundEntry existing) && existing != null && HasValidClip(existing.clips))
            return;

        List<AudioClip> loaded = new List<AudioClip>();
        if (resourceNames != null)
        {
            for (int i = 0; i < resourceNames.Length; i++)
            {
                string name = resourceNames[i];
                if (string.IsNullOrEmpty(name)) continue;
                AudioClip clip = Resources.Load<AudioClip>("SFX/" + name);
                if (clip != null) loaded.Add(clip);
            }
        }
        if (loaded.Count == 0) return;

        if (existing != null)
        {
            existing.clips = loaded.ToArray();
            return;
        }

        catalog[effect] = new SoundEntry
        {
            effect = effect,
            clips = loaded.ToArray(),
            volume = volume,
            cooldown = cooldown,
            priority = priority
        };
    }

    private static bool HasValidClip(AudioClip[] clips)
    {
        if (clips == null) return false;
        for (int i = 0; i < clips.Length; i++)
            if (clips[i] != null) return true;
        return false;
    }

    /// <summary>Eksik klip, kaynak, susturma veya cooldown durumunda false döner.</summary>
    public bool TryPlay(Effect effect)
    {
        if (effect != Effect.UIClick)
            lastSpecificEffectFrame = Time.frameCount;

        if (!isActiveAndEnabled) return false;
        if (catalog.Count == 0) RebuildCatalog();
        EnsureRuntimeSources();

        if (muted || effectsVolume <= 0f ||
            !catalog.TryGetValue(effect, out SoundEntry entry) || entry.volume <= 0f)
            return false;

        float now = Time.unscaledTime;
        if (lastPlayed.TryGetValue(effect, out float previous) && now - previous < Mathf.Max(0f, entry.cooldown))
            return false;

        AudioClip clip = PickClip(entry.clips);
        int priority = Mathf.Clamp(entry.priority, 0, 256);
        AudioSource source = FindSource(priority);
        if (clip == null || source == null) return false;

        source.Stop();
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = 0f;
        source.pitch = 1f;
        source.priority = priority;
        source.volume = effectsVolume * Mathf.Clamp01(entry.volume);
        source.mute = muted;
        if (outputGroup != null) source.outputAudioMixerGroup = outputGroup;
        source.clip = clip;
        source.Play();
        activeSourceEffects[source] = effect;
        lastPlayed[effect] = now;
        if (effect == Effect.WarDeclared || effect == Effect.WarDeclared2 ||
            effect == Effect.PeaceSigned || effect == Effect.FullOccupation || effect == Effect.BattleVictory)
        {
            GameMusicManager.Instance?.TriggerTemporaryDuck(0.55f, 1.8f);
        }
        return true;
    }

    public void StopEffect(Effect effect)
    {
        if (sources == null) return;
        for (int i = 0; i < sources.Length; i++)
        {
            AudioSource source = sources[i];
            if (source == null || !source.isPlaying) continue;
            if (activeSourceEffects.TryGetValue(source, out Effect playingEffect) && playingEffect == effect)
                source.Stop();
        }
    }

    /// <summary>Button.onClick gibi UnityEvent bağlantıları için enum adıyla çağrı.</summary>
    public void PlayByName(string effectName)
    {
        if (!string.IsNullOrEmpty(effectName) &&
            Enum.TryParse(effectName, true, out Effect effect) && Enum.IsDefined(typeof(Effect), effect))
            TryPlay(effect);
    }

    private AudioClip PickClip(AudioClip[] clips)
    {
        if (clips == null || clips.Length == 0) return null;
        int validCount = 0;
        foreach (AudioClip clip in clips) if (clip != null) validCount++;
        if (validCount == 0) return null;
        int index = variationRandom.Next(validCount);
        foreach (AudioClip clip in clips)
            if (clip != null && index-- == 0) return clip;
        return null;
    }

    private AudioSource FindSource(int priority)
    {
        if (sources == null) return null;
        AudioSource candidate = null;
        foreach (AudioSource source in sources)
        {
            if (source == null || !source.isActiveAndEnabled) continue;
            if (!source.isPlaying) return source;
            if (source.priority > priority && (candidate == null || source.priority > candidate.priority))
                candidate = source;
        }
        return candidate;
    }

    public void SetEffectsVolume(float volume)
    {
        effectsVolume = Mathf.Clamp01(volume);
        ApplySettings();
    }

    public void SetMuted(bool value)
    {
        muted = value;
        ApplySettings();
    }

    private void ApplySettings()
    {
        if (sources != null)
            foreach (AudioSource source in sources)
                if (source != null) { source.volume = effectsVolume; source.mute = muted; }
        if (!rememberSettings) return;
        PlayerPrefs.SetFloat(VolumeKey, effectsVolume);
        PlayerPrefs.SetInt(MuteKey, muted ? 1 : 0);
    }

    public void StopAll()
    {
        if (sources == null) return;
        foreach (AudioSource source in sources) if (source != null) source.Stop();
    }
}
