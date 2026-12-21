using UnityEngine;

/// <summary>
/// The alarm clock prop on the girl's desk / bedside table. A player looks at it and presses the Left mouse
/// button (the Player's interact) to SET THE ALARM to the alarm hour (3:00 PM). It rings when the game clock gets there.
///
/// Setup:
///   1. Put this on the alarm clock object. The object needs a Collider.
///   2. Put the object on a layer that is ticked in the toys' "Interactable Layer" (Player component).
///   3. Optional: drag a short "click / ding" sound into "Alarm Set Clip" (the audio cue when the alarm is set).
///
/// The Player's interact calls OnInteract on the SERVER (through SendMessage), so we can set the alarm directly.
/// </summary>
public class AlarmClock : MonoBehaviour
{
    [Tooltip("Played on every player's machine when the alarm gets set (the audio cue from the GDD)")]
    [SerializeField] private AudioClip alarmSetClip;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;

    private bool initialized;
    private bool wasSet;

    // Called by Player.InteractRpc on the server when somebody interacts with this object
    private void OnInteract(Player interactor)
    {
        GameClock clock = GameClock.Instance;
        if (clock == null) { Debug.LogWarning("AlarmClock: there is no GameClock in this scene."); return; }
        if (!clock.IsServer) return;

        if (clock.State != ClockState.Running)
        {
            Debug.LogWarning($"AlarmClock: the alarm cannot be set now, the clock state is {clock.State} (it starts when enough players have joined, see Players Needed To Start on the GameClock).");
            return;
        }
        if (clock.AlarmSet) { Debug.Log("AlarmClock: the alarm is already set."); return; }

        clock.ServerSetAlarm();
    }

    // Everybody (not only the host) hears the audio cue, because the alarm state is synced
    private void Update()
    {
        GameClock clock = GameClock.Instance;
        if (clock == null || !clock.IsSpawned) return;

        bool isSet = clock.AlarmSet;

        // The first check only remembers the current state (so a player joining late doesn't hear the cue)
        if (initialized && isSet && !wasSet && alarmSetClip != null)
            GameAudio.PlayAt(alarmSetClip, transform.position, volume);

        wasSet = isSet;
        initialized = true;
    }
}
