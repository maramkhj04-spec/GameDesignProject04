using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Sound effects go through GameAudio.PlayAt (it follows the Sound effects slider).
/// A small helper also scales the long-living audio sources: music (Music slider) and the sources of the
/// toys, the cat, the hamster, the alarm and the ambient sound (Sound effects slider). It remembers each source's own volume.
/// Local only: every player hears the game with their own settings.
/// </summary>
public static class GameAudio
{
    public static void PlayAt(AudioClip clip, Vector3 position, float volume = 1f)
    {
        if (clip == null) return;
        AudioSource.PlayClipAtPoint(clip, position, Mathf.Clamp01(volume * GameSettings.Sfx));
    }
}

public class GameAudioApplier : MonoBehaviour
{
    private readonly Dictionary<AudioSource, float> baseVolume = new Dictionary<AudioSource, float>();
    private float timer;

    private void OnEnable() { GameSettings.Changed += OnSettingsChanged; }
    private void OnDisable() { GameSettings.Changed -= OnSettingsChanged; }

    // A slider moved: apply it right now, not at the next 0.25 s tick
    private void OnSettingsChanged() { timer = 0f; Apply(); timer = 0.25f; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        var go = new GameObject("GameAudioApplier");
        DontDestroyOnLoad(go);
        go.AddComponent<GameAudioApplier>();
    }

    private void Update()
    {
        timer -= Time.unscaledDeltaTime;
        if (timer > 0f) return;
        timer = 0.25f;
        Apply();
    }

    private void Apply()
    {
        AudioSource[] all = FindObjectsByType<AudioSource>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (AudioSource s in all)
        {
            if (s == null) continue;

            float scale;
            if (s.GetComponent<AmbientSource>() != null) scale = GameSettings.Sfx;
            else if (s.GetComponent<MusicSource>() != null) scale = GameSettings.Music;
            else if (s.GetComponent<ClockUI>() != null || s.GetComponentInParent<Player>() != null
                     || s.GetComponentInParent<CatAI>() != null || s.GetComponent<HamsterCage>() != null
                     || s.GetComponent<LostHamster>() != null) scale = GameSettings.Sfx;
            else if (s.loop && s.playOnAwake && s.GetComponentInParent<Unity.Netcode.NetworkObject>() == null) scale = GameSettings.Music;
            else continue;

            if (!baseVolume.TryGetValue(s, out float b))
            {
                b = s.volume;
                baseVolume[s] = b;
            }
            s.volume = b * scale;
        }

        // forget the sources that were destroyed
        if (baseVolume.Count > 200)
        {
            var dead = new List<AudioSource>();
            foreach (var pair in baseVolume) if (pair.Key == null) dead.Add(pair.Key);
            foreach (var d in dead) baseVolume.Remove(d);
        }
    }
}
