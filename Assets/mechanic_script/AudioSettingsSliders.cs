using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

[DisallowMultipleComponent]
public sealed class AudioSettingsSliders : MonoBehaviour
{
    [Header("Ses Ayarları")]
    [SerializeField, InspectorName("Ana Ses Sliderı")] private Slider masterVolumeSlider;
    [SerializeField, InspectorName("Müzik Sliderı")] private Slider musicVolumeSlider;
    [SerializeField, InspectorName("Ses Efekti Sliderı")] private Slider effectsVolumeSlider;

    private const string MasterVolumeKey = "HEGOMONYA.Audio.MasterVolume";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void RestoreMasterVolume()
    {
        AudioListener.volume = Mathf.Clamp01(PlayerPrefs.GetFloat(MasterVolumeKey, AudioListener.volume));
    }

    private void OnEnable()
    {
        InitializeSlider(masterVolumeSlider, AudioListener.volume, SetMasterVolume);
        InitializeSlider(musicVolumeSlider,
            GameMusicManager.EnsureInstance()?.MusicVolume ?? 0f, SetMusicVolume);
        InitializeSlider(effectsVolumeSlider,
            SoundEffectManager.EnsureInstance()?.EffectsVolume ?? 0f, SetEffectsVolume);
    }

    private void Start()
    {
        // Scene managers may load saved settings in Awake after this component is enabled.
        if (masterVolumeSlider != null)
            masterVolumeSlider.SetValueWithoutNotify(AudioListener.volume);
        if (musicVolumeSlider != null && GameMusicManager.Instance != null)
            musicVolumeSlider.SetValueWithoutNotify(GameMusicManager.Instance.MusicVolume);
        if (effectsVolumeSlider != null && SoundEffectManager.Instance != null)
            effectsVolumeSlider.SetValueWithoutNotify(SoundEffectManager.Instance.EffectsVolume);
    }

    private void OnDisable()
    {
        if (masterVolumeSlider != null)
            masterVolumeSlider.onValueChanged.RemoveListener(SetMasterVolume);
        if (musicVolumeSlider != null)
            musicVolumeSlider.onValueChanged.RemoveListener(SetMusicVolume);
        if (effectsVolumeSlider != null)
            effectsVolumeSlider.onValueChanged.RemoveListener(SetEffectsVolume);
    }

    private static void InitializeSlider(Slider slider, float volume, UnityAction<float> onChanged)
    {
        if (slider == null) return;
        slider.wholeNumbers = false;
        slider.minValue = 0f;
        slider.maxValue = 1f;
        slider.SetValueWithoutNotify(volume);
        slider.onValueChanged.AddListener(onChanged);
    }

    private void SetMasterVolume(float volume)
    {
        AudioListener.volume = Mathf.Clamp01(volume);
        PlayerPrefs.SetFloat(MasterVolumeKey, AudioListener.volume);
    }

    private void SetMusicVolume(float volume)
    {
        GameMusicManager.EnsureInstance()?.SetMusicVolume(volume);
    }

    private void SetEffectsVolume(float volume)
    {
        SoundEffectManager.EnsureInstance()?.SetEffectsVolume(volume);
    }
}
