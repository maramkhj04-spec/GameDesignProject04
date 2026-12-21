using UnityEngine;

/// <summary>
/// Shows the game clock and the alarm alert. It draws itself with OnGUI (like the connection menu),
/// so there is no Canvas to build.
///
///   Top right  : Day, the time, the alarm status and a bar that fills up until the alarm time.
///   Alarm time : a red screen "TIME'S UP!" and a looping alarm sound for everybody.
///
/// Setup: add this to any GameObject in the scene (for example an empty one called "ClockUI").
/// Optional: drag an alarm sound into "Alarm Ring Clip". Without one, a simple beep is generated.
/// </summary>
[RequireComponent(typeof(AudioSource))]
public class ClockUI : MonoBehaviour
{
    [Header("Alarm sound")]
    [Tooltip("Played in a loop while the alarm is ringing. Leave empty to use a generated beep")]
    [SerializeField] private AudioClip alarmRingClip;
    [Range(0f, 1f)]
    [SerializeField] private float alarmVolume = 0.8f;

    [Header("Look")]
    [SerializeField] private Color panelColor = new Color(0f, 0f, 0f, 0.55f);
    [SerializeField] private Color alertColor = new Color(0.85f, 0.05f, 0.05f, 1f);

    private AudioSource source;
    private bool wasRinging;
    private float ringStartTime;

    private GUIStyle smallStyle;
    private GUIStyle timeStyle;
    private GUIStyle alertTitleStyle;
    private GUIStyle alertTextStyle;

    private void Awake()
    {
        source = GetComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = true;
        source.spatialBlend = 0f; // 2D: everybody hears it the same, wherever they are
        source.volume = alarmVolume;

        if (alarmRingClip == null) alarmRingClip = MakeBeepClip();
        source.clip = alarmRingClip;
    }

    private void Update()
    {
        GameClock clock = GameClock.Instance;
        bool ringing = clock != null && clock.IsSpawned && clock.State == ClockState.AlarmRinging;

        if (ringing && !wasRinging)
        {
            ringStartTime = Time.unscaledTime;
            source.volume = alarmVolume;
            if (source.clip != null) source.Play();
        }
        else if (!ringing && wasRinging)
        {
            source.Stop();
        }

        wasRinging = ringing;
    }

    #region Drawing

    private void OnGUI()
    {
        if (ToyUIState.CanvasHud) return; // the Canvas HUD is on
        GameClock clock = GameClock.Instance;
        if (clock == null || !clock.IsSpawned) return;

        EnsureStyles();

        // Work in a 720p-like space so everything scales with the window
        float s = Mathf.Max(0.75f, Screen.height / 720f);
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
        float vw = Screen.width / s;
        float vh = Screen.height / s;

        DrawClockPanel(clock, vw);

        if (clock.State == ClockState.AlarmRinging)
            DrawAlert(clock, vw, vh);

        GUI.color = Color.white;
        GUI.matrix = Matrix4x4.identity;
    }

    private void DrawClockPanel(GameClock clock, float vw)
    {
        Rect panel = new Rect(vw - 262f, 12f, 250f, 104f);
        FillRect(panel, panelColor);

        GUI.Label(new Rect(panel.x + 10f, panel.y + 4f, 120f, 22f), $"Day {clock.Day}", smallStyle);
        GUI.Label(new Rect(panel.x, panel.y + 18f, panel.width, 46f), clock.TimeText, timeStyle);

        string status;
        switch (clock.State)
        {
            case ClockState.WaitingForPlayers: status = "Waiting for players..."; break;
            case ClockState.AlarmRinging: status = "ALARM!"; break;
            default:
                status = clock.AlarmSet
                    ? $"Alarm set for {GameClock.FormatTime(clock.AlarmMinutes)}"
                    : "Alarm not set yet";
                break;
        }
        GUI.Label(new Rect(panel.x + 10f, panel.y + 64f, panel.width - 20f, 20f), status, smallStyle);

        // Bar: how much of the day is gone (green -> red)
        Rect bar = new Rect(panel.x + 10f, panel.y + 88f, panel.width - 20f, 8f);
        FillRect(bar, new Color(1f, 1f, 1f, 0.2f));
        Rect fill = new Rect(bar.x, bar.y, bar.width * clock.Progress01, bar.height);
        FillRect(fill, Color.Lerp(new Color(0.3f, 0.85f, 0.35f), new Color(0.9f, 0.2f, 0.2f), clock.Progress01));
    }

    private void DrawAlert(GameClock clock, float vw, float vh)
    {
        float fade = Mathf.Clamp01((Time.unscaledTime - ringStartTime) / 0.4f);      // quick fade-in
        float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6f);                // pulsing red

        // The whole screen turns red
        Color overlay = alertColor;
        overlay.a = (0.28f + 0.22f * pulse) * fade;
        FillRect(new Rect(0f, 0f, vw, vh), overlay);

        // Message box in the middle
        Rect box = new Rect(vw * 0.5f - 280f, vh * 0.5f - 100f, 560f, 200f);
        Color boxColor = new Color(0f, 0f, 0f, 0.72f * fade);
        FillRect(box, boxColor);

        GUI.color = new Color(1f, 1f, 1f, fade);
        GUI.Label(new Rect(box.x, box.y + 22f, box.width, 80f), "TIME'S UP!", alertTitleStyle);
        GUI.Label(new Rect(box.x, box.y + 108f, box.width, 36f), "The alarm is ringing!", alertTextStyle);
        GUI.Label(new Rect(box.x, box.y + 142f, box.width, 36f), $"It is {clock.TimeText}  -  Day {clock.Day}", alertTextStyle);
        GUI.color = Color.white;
    }

    private static void FillRect(Rect r, Color c)
    {
        GUI.color = c;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = Color.white;
    }

    private void EnsureStyles()
    {
        if (smallStyle != null) return;

        smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, alignment = TextAnchor.MiddleLeft };
        smallStyle.normal.textColor = Color.white;

        timeStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 36,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };
        timeStyle.normal.textColor = Color.white;

        alertTitleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 64,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };
        alertTitleStyle.normal.textColor = new Color(1f, 0.85f, 0.85f);

        alertTextStyle = new GUIStyle(GUI.skin.label) { fontSize = 22, alignment = TextAnchor.MiddleCenter };
        alertTextStyle.normal.textColor = Color.white;
    }

    #endregion

    // A simple alarm beep (two short beeps per second, loops with no click). Used when no clip is assigned.
    private static AudioClip MakeBeepClip()
    {
        const int sampleRate = 44100;
        int samples = sampleRate; // exactly 1 second, so it loops seamlessly
        float[] data = new float[samples];

        for (int i = 0; i < samples; i++)
        {
            float t = i / (float)sampleRate;
            float phase = t % 0.5f;                 // two beeps per second
            if (phase < 0.25f)
            {
                float envelope = Mathf.Min(1f, Mathf.Min(phase / 0.01f, (0.25f - phase) / 0.01f)); // no clicks
                data[i] = Mathf.Sin(2f * Mathf.PI * 880f * t) * 0.45f * envelope;
            }
        }

        AudioClip clip = AudioClip.Create("GeneratedAlarmBeep", samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }
}
