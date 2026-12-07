using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

/// <summary>
/// Oyun içi dinamik müzik yöneticisi (Açılış, Harita/Strateji, Savaş İlanı, Aktif Savaş ve Sıcak Çatışma).
/// Sahne hiyerarşisini veya UI tasarımını değiştirmez; çalışma zamanında otomatik başlatılır,
/// Resources/Music altındaki parçaları yükler ve durum geçişlerinde çift kaynakla yumuşak geçiş (crossfade) uygular.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(1010)]
public sealed class GameMusicManager : MonoBehaviour
{
    public enum MusicState
    {
        None = 0,
        Opening = 1,
        StrategyPeace = 2,
        WarEscalation = 3,
        WarActive = 4,
        BattleClash = 5
    }

    public static GameMusicManager Instance { get; private set; }

    [Header("Ses Seviyesi ve Geçiş Ayarları")]
    [SerializeField, Range(0f, 1f)] private float musicVolume = 0.42f;
    [SerializeField, Range(0.2f, 5f)] private float crossfadeDuration = 2.0f;
    [SerializeField, Range(0.15f, 2f)] private float combatCrossfadeDuration = 0.65f;
    [SerializeField] private bool muted;
    [SerializeField] private bool rememberSettings = true;
    [SerializeField] private AudioMixerGroup outputGroup;

    [Header("Müzik Katalogları (Boşsa Resources/Music altından otomatik yüklenir)")]
    [SerializeField] private AudioClip[] openingTracks = new AudioClip[0];
    [SerializeField] private AudioClip[] strategyTracks = new AudioClip[0];
    [SerializeField] private AudioClip[] warEscalationTracks = new AudioClip[0];
    [SerializeField] private AudioClip[] warLoopTracks = new AudioClip[0];
    [SerializeField] private AudioClip[] battleClashTracks = new AudioClip[0];

    private const string VolumeKey = "HEGOMONYA.Audio.MusicVolume";
    private const string MuteKey = "HEGOMONYA.Audio.MusicMuted";
    private const float TrackEndCrossfadeLeadTime = 1.8f;
    private const float StatePollInterval = 0.25f;

    private AudioSource activeSource;
    private AudioSource fadingSource;
    private MusicState currentState = MusicState.None;

    private int openingTrackIndex;
    private int strategyTrackIndex;
    private int warLoopTrackIndex;
    private int battleClashTrackIndex;

    private float crossfadeProgress = 1f;
    private float currentCrossfadeDuration = 2.0f;
    private float activeTrackNormalizeGain = 1f;
    private float fadingTrackNormalizeGain = 1f;

    private float duckMultiplier = 1f;
    private float duckTarget = 1f;
    private float duckHoldUntilTime;

    private bool initialOpeningTrackCompleted;
    private bool pendingWarEscalation;
    private float nextStatePollTime;

    public float MusicVolume => musicVolume;
    public bool IsMuted => muted;
    public MusicState CurrentState => currentState;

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
    }

    public static GameMusicManager EnsureInstance()
    {
        if (Instance != null) return Instance;
        if (!Application.isPlaying || Application.isBatchMode) return null;

        GameMusicManager existing = FindObjectOfType<GameMusicManager>();
        if (existing != null)
        {
            Instance = existing;
            return existing;
        }

        GameObject host = new GameObject("GameMusicManager_Runtime");
        host.hideFlags = HideFlags.DontSave;
        DontDestroyOnLoad(host);
        Instance = host.AddComponent<GameMusicManager>();
        return Instance;
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;

        if (rememberSettings)
        {
            musicVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(VolumeKey, musicVolume));
            muted = PlayerPrefs.GetInt(MuteKey, muted ? 1 : 0) != 0;
        }

        EnsureAudioSources();
        EnsureDefaultMusicCatalog();
    }

    private void OnEnable()
    {
        if (Instance == null) Instance = this;

        SceneManager.sceneLoaded += OnSceneLoaded;
        DiplomacyManager.OnWarDeclared += OnWarDeclared;
        DiplomacyManager.OnPeaceMade += OnPeaceMade;
        TurnManager.OnBattlePlaybackChanged += OnBattlePlaybackChanged;

        nextStatePollTime = 0f;
    }

    private void Start()
    {
        EvaluateMusicState(forceImmediate: true);
    }

    private void OnDisable()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        DiplomacyManager.OnWarDeclared -= OnWarDeclared;
        DiplomacyManager.OnPeaceMade -= OnPeaceMade;
        TurnManager.OnBattlePlaybackChanged -= OnBattlePlaybackChanged;

        if (Instance == this) Instance = null;
    }

    private void Update()
    {
        if (!Application.isPlaying || Application.isBatchMode) return;

        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
        UpdateDucking(dt);
        UpdateCrossfade(dt);

        if (Time.unscaledTime >= nextStatePollTime)
        {
            nextStatePollTime = Time.unscaledTime + StatePollInterval;
            EvaluateMusicState(forceImmediate: false);
        }

        CheckTrackProgression();
    }

    private void EnsureAudioSources()
    {
        if (activeSource == null)
            activeSource = CreateMusicSource("MusicChannel_A");
        if (fadingSource == null)
            fadingSource = CreateMusicSource("MusicChannel_B");
    }

    private AudioSource CreateMusicSource(string channelName)
    {
        GameObject child = new GameObject(channelName);
        child.hideFlags = HideFlags.DontSave;
        child.transform.SetParent(transform, false);

        AudioSource src = child.AddComponent<AudioSource>();
        src.hideFlags = HideFlags.DontSave;
        src.playOnAwake = false;
        src.loop = false;
        src.spatialBlend = 0f;
        src.priority = 16;
        src.volume = 0f;
        src.mute = muted;
        if (outputGroup != null) src.outputAudioMixerGroup = outputGroup;
        return src;
    }

    private void EnsureDefaultMusicCatalog()
    {
        if (!HasValidClips(openingTracks))
        {
            openingTracks = LoadClips(
                "Music/AcilisMuzigi_KoroEpik",
                "Music/AcilisMuzigi_AskeriGerilim");
        }

        if (!HasValidClips(strategyTracks))
        {
            strategyTracks = LoadClips(
                "Music/HaritaStrateji_SogukSavas",
                "Music/HaritaStrateji_KaranlikOrkestra",
                "Music/AcilisMuzigi_AskeriGerilim");
        }

        if (!HasValidClips(warEscalationTracks))
        {
            warEscalationTracks = LoadClips(
                "Music/SavasIlani_GerilimYukselisi",
                "Music/AcilisMuzigi_KoroEpik");
        }

        if (!HasValidClips(warLoopTracks))
        {
            warLoopTracks = LoadClips(
                "Music/SavasEsna_EpikOrkestra",
                "Music/AcilisMuzigi_KoroEpik",
                "Music/HaritaStrateji_KaranlikOrkestra",
                "Music/AcilisMuzigi_AskeriGerilim");
        }

        if (!HasValidClips(battleClashTracks))
        {
            battleClashTracks = LoadClips(
                "Music/SavasCatisma_VurmaliAksiyon",
                "Music/SavasIlani_GerilimYukselisi");
        }
    }

    private static AudioClip[] LoadClips(params string[] resourcePaths)
    {
        List<AudioClip> list = new List<AudioClip>();
        if (resourcePaths == null) return list.ToArray();

        for (int i = 0; i < resourcePaths.Length; i++)
        {
            string path = resourcePaths[i];
            if (string.IsNullOrEmpty(path)) continue;
            AudioClip clip = Resources.Load<AudioClip>(path);
            if (clip != null) list.Add(clip);
        }
        return list.ToArray();
    }

    private static bool HasValidClips(AudioClip[] clips)
    {
        if (clips == null) return false;
        for (int i = 0; i < clips.Length; i++)
        {
            if (clips[i] != null) return true;
        }
        return false;
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        nextStatePollTime = 0f;
        if (IsMenuScene(scene.name))
        {
            initialOpeningTrackCompleted = false;
            pendingWarEscalation = false;
            TransitionToState(MusicState.Opening, crossfadeDuration);
        }
        else
        {
            EvaluateMusicState(forceImmediate: false);
        }
    }

    private void OnWarDeclared(string attackerTag, string defenderTag)
    {
        if (!IsRelevantDiplomaticPair(attackerTag, defenderTag)) return;

        TriggerTemporaryDuck(0.55f, 2.2f);
        pendingWarEscalation = true;
        initialOpeningTrackCompleted = true;

        if (currentState != MusicState.BattleClash)
            TransitionToState(MusicState.WarEscalation, combatCrossfadeDuration);
    }

    private void OnPeaceMade(string firstTag, string secondTag)
    {
        if (!IsRelevantDiplomaticPair(firstTag, secondTag)) return;

        TriggerTemporaryDuck(0.6f, 1.8f);
        nextStatePollTime = 0f;
    }

    private void OnBattlePlaybackChanged(bool isBattleActive)
    {
        nextStatePollTime = 0f;
        if (isBattleActive)
        {
            initialOpeningTrackCompleted = true;
            TransitionToState(MusicState.BattleClash, combatCrossfadeDuration);
        }
        else
        {
            EvaluateMusicState(forceImmediate: false);
        }
    }

    public void TriggerTemporaryDuck(float multiplier, float durationSeconds)
    {
        duckTarget = Mathf.Clamp(multiplier, 0.2f, 1f);
        duckHoldUntilTime = Mathf.Max(duckHoldUntilTime, Time.unscaledTime + Mathf.Max(0.1f, durationSeconds));
    }

    private void UpdateDucking(float dt)
    {
        if (Time.unscaledTime >= duckHoldUntilTime)
            duckTarget = 1f;

        float speed = duckTarget < duckMultiplier ? 6f : 1.5f;
        duckMultiplier = Mathf.MoveTowards(duckMultiplier, duckTarget, speed * dt);
    }

    private void EvaluateMusicState(bool forceImmediate)
    {
        MusicState desired = DetermineDesiredState();
        if (desired == MusicState.None) return;

        if (desired != currentState)
        {
            float fade = forceImmediate ? 0.35f :
                (desired == MusicState.BattleClash || desired == MusicState.WarEscalation ? combatCrossfadeDuration : crossfadeDuration);
            TransitionToState(desired, fade);
        }
    }

    private MusicState DetermineDesiredState()
    {
        Scene activeScene = SceneManager.GetActiveScene();
        if (IsMenuScene(activeScene.name))
            return MusicState.Opening;

        if (TurnManager.Instance != null && TurnManager.Instance.IsBattlePlaybackActive)
            return MusicState.BattleClash;

        bool atWar = IsLocalOrObservedCountryAtWar();
        if (atWar)
        {
            if (pendingWarEscalation || currentState == MusicState.WarEscalation)
                return MusicState.WarEscalation;
            return MusicState.WarActive;
        }

        pendingWarEscalation = false;

        bool cartographicIntroRunning = MapManager.Instance != null && !MapManager.Instance.IsMapMovementEnabled;
        if (cartographicIntroRunning || !initialOpeningTrackCompleted)
            return MusicState.Opening;

        return MusicState.StrategyPeace;
    }

    private static bool IsMenuScene(string sceneName)
    {
        if (string.IsNullOrEmpty(sceneName)) return false;
        return sceneName.IndexOf("Menu", StringComparison.OrdinalIgnoreCase) >= 0 ||
               sceneName.IndexOf("Acilis", StringComparison.OrdinalIgnoreCase) >= 0 ||
               sceneName.IndexOf("Intro", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsRelevantDiplomaticPair(string a, string b)
    {
        if (SoundEffectManager.IsLocalPlayer(a) || SoundEffectManager.IsLocalPlayer(b))
            return true;
        return NewGameUIManager.Instance != null && NewGameUIManager.Instance.IsSpectatorMode;
    }

    private static bool IsLocalOrObservedCountryAtWar()
    {
        DiplomacyManager diplomacy = DiplomacyManager.Instance;
        CountryManager countries = CountryManager.Instance;
        if (diplomacy == null || countries == null) return false;

        string playerTag = countries.PlayerTag;
        if (string.IsNullOrWhiteSpace(playerTag) || NewGameUIManager.IsSpectatorTag(playerTag))
            return false;

        return diplomacy.IsCountryAtWar(playerTag.Trim());
    }

    private void TransitionToState(MusicState newState, float fadeSeconds)
    {
        EnsureAudioSources();
        EnsureDefaultMusicCatalog();

        currentState = newState;
        AudioClip nextClip = SelectNextClipForState(newState);
        if (nextClip == null) return;

        if (activeSource != null && activeSource.isPlaying && activeSource.clip == nextClip)
            return;

        StartCrossfadeToClip(nextClip, fadeSeconds);
    }

    private void CheckTrackProgression()
    {
        if (activeSource == null || activeSource.clip == null) return;

        bool nearEnd = false;
        if (activeSource.isPlaying)
        {
            float remaining = activeSource.clip.length - activeSource.time;
            if (remaining <= TrackEndCrossfadeLeadTime && crossfadeProgress >= 1f)
                nearEnd = true;
        }
        else if (crossfadeProgress >= 1f)
        {
            nearEnd = true;
        }

        if (!nearEnd) return;

        if (currentState == MusicState.Opening)
        {
            Scene activeScene = SceneManager.GetActiveScene();
            bool inMenu = IsMenuScene(activeScene.name);
            bool introStillRunning = MapManager.Instance != null && !MapManager.Instance.IsMapMovementEnabled;
            if (!inMenu && !introStillRunning)
            {
                initialOpeningTrackCompleted = true;
                MusicState nextState = DetermineDesiredState();
                TransitionToState(nextState, crossfadeDuration);
                return;
            }
        }
        else if (currentState == MusicState.WarEscalation)
        {
            pendingWarEscalation = false;
            MusicState nextState = IsLocalOrObservedCountryAtWar() ? MusicState.WarActive : MusicState.StrategyPeace;
            TransitionToState(nextState, crossfadeDuration);
            return;
        }

        AudioClip nextClip = SelectNextClipForState(currentState);
        if (nextClip != null)
            StartCrossfadeToClip(nextClip, crossfadeDuration);
    }

    private AudioClip SelectNextClipForState(MusicState state)
    {
        switch (state)
        {
            case MusicState.Opening:
                return PickSequential(openingTracks, ref openingTrackIndex);
            case MusicState.StrategyPeace:
                return PickSequential(strategyTracks, ref strategyTrackIndex);
            case MusicState.WarEscalation:
                pendingWarEscalation = false;
                int escalationIdx = 0;
                return PickSequential(warEscalationTracks, ref escalationIdx);
            case MusicState.WarActive:
                return PickSequential(warLoopTracks, ref warLoopTrackIndex);
            case MusicState.BattleClash:
                return PickSequential(battleClashTracks, ref battleClashTrackIndex);
            default:
                return PickSequential(strategyTracks, ref strategyTrackIndex);
        }
    }

    private static AudioClip PickSequential(AudioClip[] pool, ref int index)
    {
        if (pool == null || pool.Length == 0) return null;

        int count = pool.Length;
        for (int attempt = 0; attempt < count; attempt++)
        {
            int current = ((index % count) + count) % count;
            index = (current + 1) % count;
            if (pool[current] != null)
                return pool[current];
        }
        return null;
    }

    private static float GetClipNormalizeGain(AudioClip clip)
    {
        if (clip == null || string.IsNullOrEmpty(clip.name)) return 1f;
        if (clip.name.IndexOf("SogukSavas", StringComparison.OrdinalIgnoreCase) >= 0)
            return 0.92f;
        if (clip.name.IndexOf("VurmaliAksiyon", StringComparison.OrdinalIgnoreCase) >= 0)
            return 0.90f;
        return 1f;
    }

    private void StartCrossfadeToClip(AudioClip nextClip, float fadeSeconds)
    {
        if (nextClip == null) return;

        AudioSource previous = activeSource;
        activeSource = fadingSource;
        fadingSource = previous;

        fadingTrackNormalizeGain = activeTrackNormalizeGain;
        activeTrackNormalizeGain = GetClipNormalizeGain(nextClip);

        activeSource.Stop();
        activeSource.clip = nextClip;
        activeSource.time = 0f;
        activeSource.loop = false;
        activeSource.spatialBlend = 0f;
        activeSource.mute = muted;
        if (outputGroup != null) activeSource.outputAudioMixerGroup = outputGroup;

        bool hadPlayingSource = fadingSource != null && fadingSource.isPlaying && fadingSource.clip != null;
        currentCrossfadeDuration = hadPlayingSource ? Mathf.Max(0.15f, fadeSeconds) : 0.25f;
        crossfadeProgress = 0f;

        activeSource.volume = 0f;
        activeSource.Play();
    }

    private void UpdateCrossfade(float dt)
    {
        float targetBaseVolume = muted ? 0f : musicVolume * duckMultiplier;

        if (crossfadeProgress < 1f)
        {
            crossfadeProgress = Mathf.Clamp01(crossfadeProgress + dt / Mathf.Max(0.1f, currentCrossfadeDuration));
            float smooth = Mathf.SmoothStep(0f, 1f, crossfadeProgress);

            if (activeSource != null)
            {
                activeSource.mute = muted;
                activeSource.volume = targetBaseVolume * activeTrackNormalizeGain * smooth;
            }

            if (fadingSource != null)
            {
                fadingSource.mute = muted;
                fadingSource.volume = targetBaseVolume * fadingTrackNormalizeGain * (1f - smooth);
                if (crossfadeProgress >= 1f && fadingSource.isPlaying)
                    fadingSource.Stop();
            }
        }
        else
        {
            if (activeSource != null)
            {
                activeSource.mute = muted;
                activeSource.volume = targetBaseVolume * activeTrackNormalizeGain;
            }
            if (fadingSource != null && fadingSource.isPlaying)
            {
                fadingSource.volume = 0f;
                fadingSource.Stop();
            }
        }
    }

    public void SetMusicVolume(float volume)
    {
        musicVolume = Mathf.Clamp01(volume);
        ApplySettings();
    }

    public void SetMuted(bool value)
    {
        muted = value;
        ApplySettings();
    }

    private void ApplySettings()
    {
        if (activeSource != null) activeSource.mute = muted;
        if (fadingSource != null) fadingSource.mute = muted;

        if (!rememberSettings) return;
        PlayerPrefs.SetFloat(VolumeKey, musicVolume);
        PlayerPrefs.SetInt(MuteKey, muted ? 1 : 0);
    }
}
