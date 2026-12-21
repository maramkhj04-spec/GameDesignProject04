using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// All the sound files of the game live in   Assets/Resources/Sounds/   (sound effects)
///                                           Assets/Resources/Music/    (music)
/// A file is found by its NAME (the list of names is in the sound list). No Inspector slot is needed.
/// A clip you drag into an Inspector slot always wins. The file is used only when the slot is EMPTY.
/// A missing file is simply silent (no error).
///
/// Variants: put "toy_footstep.wav", "toy_footstep_1.wav", "toy_footstep_2.wav"... and one of them plays at random.
/// </summary>
public static class SoundBank
{
    private const string SoundsFolder = "Sounds/";
    private static readonly Dictionary<string, AudioClip> cache = new Dictionary<string, AudioClip>();
    private static readonly Dictionary<string, AudioClip[]> variantCache = new Dictionary<string, AudioClip[]>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() { cache.Clear(); variantCache.Clear(); }

    /// <summary>The clip with this file name (null if there is no such file).</summary>
    public static AudioClip Get(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (cache.TryGetValue(name, out AudioClip c)) return c;
        c = Resources.Load<AudioClip>(SoundsFolder + name);
        cache[name] = c;
        return c;
    }

    /// <summary>The clip with this name, or one of its variants (name_1, name_2...) at random.</summary>
    public static AudioClip GetRandom(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (!variantCache.TryGetValue(name, out AudioClip[] list))
        {
            var found = new List<AudioClip>();
            AudioClip main = Get(name);
            if (main != null) found.Add(main);
            for (int i = 1; i <= 6; i++)
            {
                AudioClip v = Get(name + "_" + i);
                if (v != null) found.Add(v);
            }
            list = found.ToArray();
            variantCache[name] = list;
        }
        return list.Length == 0 ? null : list[UnityEngine.Random.Range(0, list.Length)];
    }

    /// <summary>A 3D one-shot at a position (follows the Sound effects slider).</summary>
    public static void PlayAt(string name, Vector3 position, float volume = 1f)
    {
        GameAudio.PlayAt(GetRandom(name), position, volume);
    }

    /// <summary>A 2D one-shot, the same for everybody (menus, jingles).</summary>
    public static void Play2D(string name, float volume = 1f)
    {
        AudioClip clip = GetRandom(name);
        if (clip == null) return;

        // Its own object that survives the scene change (the success jingle goes on while the next day loads)
        var go = new GameObject("Sound2D_" + name);
        UnityEngine.Object.DontDestroyOnLoad(go);
        AudioSource src = go.AddComponent<AudioSource>();
        src.clip = clip;
        src.spatialBlend = 0f;
        src.volume = Mathf.Clamp01(volume * GameSettings.Sfx);
        src.Play();
        UnityEngine.Object.Destroy(go, clip.length + 0.5f);
    }

    /// <summary>Fills an EMPTY slot with the file of this name.</summary>
    public static void Fill(ref AudioClip slot, string name)
    {
        if (slot == null) slot = Get(name);
    }
}

/// <summary>
/// Starts by itself in every scene. It (1) puts the sound files into the EMPTY clip slots of the game scripts,
/// (2) plays a click on every UI button, and (3) plays the music of the scene (Resources/Music).
/// </summary>
public class SoundBankRunner : MonoBehaviour
{
    // script, field, file name
    private static readonly string[,] Slots =
    {
        { "Player", "playDeadFallSfx", "toy_fall" },
        { "Player", "takeDamageSfx", "toy_hurt" },
        { "Player", "abilityUseSfx", "toy_ability" },
        { "Player", "interactSfx", "toy_interact" },
        { "Player", "thrownOutsideSfx", "toy_thrown_out" },
        { "Player", "spectatorDeathSfx", "toy_spectator_death" },
        { "CatAI", "alertSfx", "cat_alert" },
        { "CatAI", "attackSfx", "cat_attack" },
        { "AtticHatch", "openClip", "hatch_open" },
        { "AtticHatch", "closeClip", "hatch_close" },
        { "FrontDoor", "openClip", "front_door_open" },
        { "OpenableDoor", "openClip", "door_open" },
        { "OpenableDoor", "closeClip", "door_close" },
        { "KnockableProp", "impactClip", "prop_impact" },
        { "ReviveStation", "reviveClip", "toy_revive" },
        { "DeliveryZone", "deliveredClip", "item_placed" },
        { "WrongItemRefuser", "refuseClip", "item_refused" },
        { "HomeworkPaper", "completedClip", "homework_done" },
        { "CalendarMark", "markedClip", "calendar_marked" },
        { "AlarmClock", "alarmSetClip", "alarm_set" },
        { "ClockUI", "alarmRingClip", "alarm_ring" },
        { "TaskUI", "messageClip", "task_notification" },
        { "TaskUI", "journalClip", "journal_open" },
        { "HamsterCage", "hungryClip", "hamster_hungry" },
        { "HamsterCage", "happyClip", "hamster_happy" },
        { "HamsterCage", "refuseClip", "hamster_refuse" },
        { "LostHamster", "squeakClip", "lost_hamster_squeak" },
    };

    // The little sounds the scripts make by themselves when a slot is empty. A real file replaces them.
    private static readonly HashSet<string> GeneratedNames = new HashSet<string>
    {
        "HamsterHungry", "HamsterHappy", "HamsterRefuse", "LostHamsterSqueak", "GeneratedAlarmBeep"
    };

    private struct Entry { public Type type; public FieldInfo field; public string file; }
    private readonly List<Entry> entries = new List<Entry>();
    private readonly HashSet<int> clickedButtons = new HashSet<int>();

    private AudioSource music;
    private float timer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        var go = new GameObject("SoundBankRunner");
        DontDestroyOnLoad(go);
        go.AddComponent<SoundBankRunner>();
    }

    private void Awake()
    {
        Assembly asm = typeof(SoundBankRunner).Assembly;
        for (int i = 0; i < Slots.GetLength(0); i++)
        {
            Type t = asm.GetType(Slots[i, 0]);
            if (t == null) continue;
            FieldInfo f = t.GetField(Slots[i, 1], BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (f == null || f.FieldType != typeof(AudioClip)) continue;
            entries.Add(new Entry { type = t, field = f, file = Slots[i, 2] });
        }

        music = gameObject.AddComponent<AudioSource>();
        music.loop = true;
        music.playOnAwake = false;
        music.spatialBlend = 0f;
        music.volume = 0.6f;

        SceneManager.sceneLoaded += OnSceneLoaded;
        PlayMusicFor(SceneManager.GetActiveScene().name);
    }

    private void OnDestroy() { SceneManager.sceneLoaded -= OnSceneLoaded; }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        clickedButtons.Clear();
        PlayMusicFor(scene.name);
        timer = 0f;
    }

    private void Update()
    {
        // Music follows the Music slider
        if (music != null) music.volume = 0.6f * GameSettings.Music;

        timer -= Time.unscaledDeltaTime;
        if (timer > 0f) return;
        timer = 1.5f;

        FillSlots();
        HookButtons();
    }

    private void FillSlots()
    {
        foreach (Entry e in entries)
        {
            UnityEngine.Object[] found = FindObjectsByType(e.type, FindObjectsInactive.Include, FindObjectsSortMode.None);
            if (found.Length == 0) continue;

            AudioClip generic = SoundBank.Get(e.file);

            foreach (UnityEngine.Object o in found)
            {
                var current = e.field.GetValue(o) as AudioClip;
                if (current != null && !GeneratedNames.Contains(current.name)) continue;

                // A toy can have its own file: toy_fall_giraffe, toy_fall_fairy, toy_fall_robot, toy_fall_bunny
                AudioClip clip = generic;
                Player toy = o as Player;
                if (toy != null)
                {
                    AudioClip own = SoundBank.Get(e.file + "_" + toy.CharacterType.ToString().ToLowerInvariant());
                    if (own != null) clip = own;
                }

                if (clip == null || current == clip) continue;
                e.field.SetValue(o, clip);

                // The alarm ring is also set on its AudioSource
                ClockUI clock = o as ClockUI;
                if (clock != null)
                {
                    AudioSource src = clock.GetComponent<AudioSource>();
                    if (src != null) { bool wasPlaying = src.isPlaying; src.clip = clip; if (wasPlaying) src.Play(); }
                }
            }
        }
    }

    // Every button in the game gets a click sound
    private void HookButtons()
    {
        Button[] buttons = FindObjectsByType<Button>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (Button b in buttons)
        {
            if (b == null) continue;
            if (!clickedButtons.Add(b.GetInstanceID())) continue;
            b.onClick.AddListener(PlayClick);
        }
    }

    private static void PlayClick() { SoundBank.Play2D("ui_click"); }

    // Music: Resources/Music/<name>. Menu scenes share one track.
    private void PlayMusicFor(string sceneName)
    {
        if (music == null) return;

        // A scene that already has its own music source keeps it
        foreach (MusicSource m in FindObjectsByType<MusicSource>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (m != null && m.gameObject != gameObject) { music.Stop(); return; }

        string lower = sceneName.ToLowerInvariant();
        string[] candidates;
        if (lower == "mainmenu" || lower == "connection") candidates = new[] { "music_menu" };
        else if (lower == "lobby") candidates = new[] { "music_lobby", "music_menu" };
        else candidates = new[] { "music_" + lower, "music_day" };

        AudioClip clip = null;
        foreach (string c in candidates)
        {
            clip = Resources.Load<AudioClip>("Music/" + c);
            if (clip != null) break;
        }

        if (clip == null) { music.Stop(); music.clip = null; return; }
        if (music.clip == clip && music.isPlaying) return; // the same track keeps playing (menu -> connection)
        music.clip = clip;
        music.Play();
    }
}
