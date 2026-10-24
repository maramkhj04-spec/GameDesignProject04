using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Day and night: turns the sun (a Directional Light) and changes its colour and brightness with the game time.
/// It only READS GameClock, so it works the same on every player's screen.
///
/// Setup: add this to your Directional Light (or any object) and drag the light into "Sun".
///   8:00 AM = morning sun, noon = overhead, 3:00 PM = afternoon. Past sunset the light turns into dim moonlight,
///   so it also works if you later let the clock run into the evening.
/// </summary>
public class DayNightCycle : MonoBehaviour
{
    [Header("Sun")]
    [Tooltip("The Directional Light that acts as the sun / moon")]
    [SerializeField] private Light sun;
    [Tooltip("Hour the sun rises (24h clock)")]
    [SerializeField] private float sunriseHour = 6f;
    [Tooltip("Hour the sun sets (24h clock)")]
    [SerializeField] private float sunsetHour = 18f;
    [Tooltip("Compass direction the sun travels in (rotation around Y)")]
    [SerializeField] private float sunYaw = -30f;

    [Header("Sun light")]
    [SerializeField] private Color dayColor = new Color(1f, 0.96f, 0.88f);
    [SerializeField] private Color dawnDuskColor = new Color(1f, 0.6f, 0.3f);
    [SerializeField] private Color nightColor = new Color(0.35f, 0.42f, 0.7f);
    [SerializeField] private float dayIntensity = 1.2f;
    [SerializeField] private float dawnDuskIntensity = 0.35f;
    [SerializeField] private float nightIntensity = 0.08f;

    [Header("Ambient light (optional)")]
    [Tooltip("ON: also changes the ambient light. Needs Lighting > Environment > Environment Lighting > Source = Color (or the sky ambient will stay as it is)")]
    [SerializeField] private bool controlAmbient = false;
    [SerializeField] private Color dayAmbient = new Color(0.6f, 0.65f, 0.72f);
    [SerializeField] private Color nightAmbient = new Color(0.05f, 0.06f, 0.12f);

    private void Reset()
    {
        sun = RenderSettings.sun;
        if (sun == null) sun = GetComponent<Light>();
    }

    private void Update()
    {
        GameClock clock = GameClock.Instance;
        if (clock == null || sun == null) return;

        Apply(clock.Hours);
    }

    private void Apply(float hour)
    {
        float dayLength = Mathf.Max(1f, sunsetHour - sunriseHour);
        float nightLength = Mathf.Max(1f, 24f - dayLength);

        // pitch: 0 = sun on the horizon at sunrise, 90 = overhead, 180 = on the horizon at sunset, 180-360 = night
        float pitch;
        if (hour >= sunriseHour && hour <= sunsetHour)
        {
            pitch = (hour - sunriseHour) / dayLength * 180f;
        }
        else
        {
            float sinceSunset = hour > sunsetHour ? hour - sunsetHour : hour + 24f - sunsetHour;
            pitch = 180f + sinceSunset / nightLength * 180f;
        }

        bool night = pitch > 180f;
        float lightPitch = night ? pitch - 180f : pitch; // at night the light is the moon, which crosses the sky the same way

        sun.transform.rotation = Quaternion.Euler(lightPitch, sunYaw, 0f);

        float height = Mathf.Sin(lightPitch * Mathf.Deg2Rad);   // 0 at the horizon, 1 overhead
        float k = Mathf.Clamp01(height * 2.5f);                  // 0 near the horizon -> 1 once the sun is up

        if (!night)
        {
            sun.color = Color.Lerp(dawnDuskColor, dayColor, k);
            sun.intensity = Mathf.Lerp(dawnDuskIntensity, dayIntensity, k);
        }
        else
        {
            sun.color = nightColor;
            sun.intensity = nightIntensity;
        }

        if (controlAmbient)
        {
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = Color.Lerp(nightAmbient, dayAmbient, night ? 0f : k);
        }
    }
}
