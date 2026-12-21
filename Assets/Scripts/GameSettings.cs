using System;
using UnityEngine;

/// <summary>
/// The player's settings (music, sound effects, voice, quality). Saved with PlayerPrefs, so they stay between games.
/// Local only: every player has their own settings. Nothing here goes over the network.
/// </summary>
public static class GameSettings
{
    private const string MusicKey = "ToyTogether.Music";
    private const string SfxKey = "ToyTogether.Sfx";
    private const string VoiceKey = "ToyTogether.Voice";
    private const string QualityKey = "ToyTogether.Quality";

    public static event Action Changed;

    private static float music = 1f, sfx = 1f, voice = 1f;
    private static int quality = 2; // 0 Low, 1 Medium, 2 High
    private static bool loaded;

    public static float Music { get { Load(); return music; } set { Load(); music = Mathf.Clamp01(value); Save(); } }
    public static float Sfx { get { Load(); return sfx; } set { Load(); sfx = Mathf.Clamp01(value); Save(); } }
    public static float Voice { get { Load(); return voice; } set { Load(); voice = Mathf.Clamp01(value); Save(); } }
    public static int Quality { get { Load(); return quality; } set { Load(); quality = Mathf.Clamp(value, 0, 2); Save(); } }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void ApplyAtStart()
    {
        Load();
        ApplyQuality();
    }

    private static void Load()
    {
        if (loaded) return;
        loaded = true;
        music = PlayerPrefs.GetFloat(MusicKey, 1f);
        sfx = PlayerPrefs.GetFloat(SfxKey, 1f);
        voice = PlayerPrefs.GetFloat(VoiceKey, 1f);
        quality = PlayerPrefs.GetInt(QualityKey, 2);
    }

    private static void Save()
    {
        PlayerPrefs.SetFloat(MusicKey, music);
        PlayerPrefs.SetFloat(SfxKey, sfx);
        PlayerPrefs.SetFloat(VoiceKey, voice);
        PlayerPrefs.SetInt(QualityKey, quality);
        PlayerPrefs.Save();
        ApplyQuality();
        Changed?.Invoke();
    }

    // Low = first quality level, High = last one, Medium = the one in the middle
    private static void ApplyQuality()
    {
        int count = QualitySettings.names.Length;
        if (count == 0) return;
        int level = quality == 0 ? 0 : quality == 2 ? count - 1 : count / 2;
        if (QualitySettings.GetQualityLevel() != level) QualitySettings.SetQualityLevel(level, true);
    }
}
