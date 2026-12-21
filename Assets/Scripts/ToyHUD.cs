using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The in-game HUD (Canvas). LOCAL ONLY: it shows the data of the toy this player controls.
/// Top-left health, top-center time, top-right notifications, center interaction prompt,
/// bottom-right ability, bottom-left bag.
/// Other scripts can show a prompt with ToyHUD.Prompt("[E] Open the door").
/// </summary>
public class ToyHUD : MonoBehaviour
{
    [Header("Health")]
    public Image[] hearts;
    public Sprite heartFull;
    public Sprite heartEmpty;

    [Header("Time")]
    public TMP_Text dayText;
    public TMP_Text timeText;
    public TMP_Text alarmText;
    public Image progressFill;

    [Header("Notifications")]
    public GameObject notifyRoot;
    public TMP_Text notifyText;
    public Color goodColor = new Color(0.20f, 0.45f, 0.25f);
    public Color badColor = new Color(0.65f, 0.20f, 0.20f);
    public float notifySeconds = 4f;

    [Header("Interaction prompt")]
    public GameObject promptRoot;
    public TMP_Text promptText;

    [Header("Ability")]
    public GameObject abilityRoot;
    public TMP_Text abilityKeyText;
    public TMP_Text abilityNameText;
    public TMP_Text abilityStateText;

    [Header("Bag")]
    public GameObject bagRoot;
    public TMP_Text bagText;

    public static ToyHUD Instance { get; private set; }

    private static string pendingPrompt;
    private static float promptUntil;

    private Player player;
    private PlayerHealth health;
    private ToyInventory bag;
    private FairyFlight fairy;
    private RobotArm robot;
    private float findTimer;
    private float notifyUntil;

    // Any script can call this every frame it wants a prompt in the middle of the screen
    public static void Prompt(string text)
    {
        pendingPrompt = text;
        promptUntil = Time.unscaledTime + 0.15f;
    }

    private void OnEnable()
    {
        Instance = this;
        ToyUIState.CanvasHud = true; // the old OnGUI HUD hides itself
        TaskManager.NotificationReceived += OnNotification;
    }

    private void OnDisable()
    {
        if (Instance == this) Instance = null;
        ToyUIState.CanvasHud = false;
        TaskManager.NotificationReceived -= OnNotification;
    }

    private void Start()
    {
        if (notifyRoot != null) notifyRoot.SetActive(false);
        if (promptRoot != null) promptRoot.SetActive(false);
    }

    private void OnNotification(string text, bool good)
    {
        if (notifyRoot == null || notifyText == null) return;
        notifyRoot.SetActive(true);
        notifyText.text = text;
        notifyText.color = good ? goodColor : badColor;
        notifyUntil = Time.unscaledTime + notifySeconds;
    }

    private void FindLocalPlayer()
    {
        player = null; health = null; bag = null; fairy = null; robot = null;
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || nm.LocalClient == null || nm.LocalClient.PlayerObject == null) return;

        GameObject go = nm.LocalClient.PlayerObject.gameObject;
        player = go.GetComponent<Player>();
        health = go.GetComponentInChildren<PlayerHealth>();
        bag = go.GetComponentInChildren<ToyInventory>();
        fairy = go.GetComponentInChildren<FairyFlight>();
        robot = go.GetComponentInChildren<RobotArm>();
    }

    private void Update()
    {
        findTimer -= Time.unscaledDeltaTime;
        if (player == null && findTimer <= 0f)
        {
            findTimer = 0.5f;
            FindLocalPlayer();
        }

        UpdateHealth();
        UpdateTime();
        UpdateNotification();
        UpdatePrompt();
        UpdateAbility();
        UpdateBag();
    }

    private void UpdateHealth()
    {
        if (hearts == null) return;
        int full = 0;
        if (health != null) full = Mathf.CeilToInt(health.Normalized * hearts.Length - 0.001f);
        for (int i = 0; i < hearts.Length; i++)
        {
            if (hearts[i] == null) continue;
            hearts[i].gameObject.SetActive(player != null);
            hearts[i].sprite = i < full ? heartFull : heartEmpty;
        }
    }

    private void UpdateTime()
    {
        GameClock clock = GameClock.Instance;
        if (clock == null || !clock.IsSpawned) return;

        if (dayText != null) dayText.text = $"Day {clock.Day}";
        if (timeText != null) timeText.text = clock.TimeText;
        if (progressFill != null) progressFill.fillAmount = clock.Progress01;
        if (alarmText != null)
        {
            alarmText.text = clock.AlarmSet ? "Alarm set" : "Set the alarm!";
            alarmText.color = clock.AlarmSet ? goodColor : badColor;
        }
    }

    private void UpdateNotification()
    {
        if (notifyRoot != null && notifyRoot.activeSelf && Time.unscaledTime > notifyUntil)
            notifyRoot.SetActive(false);
    }

    private void UpdatePrompt()
    {
        if (promptRoot == null) return;
        bool show = Time.unscaledTime < promptUntil && !string.IsNullOrEmpty(pendingPrompt);
        if (promptRoot.activeSelf != show) promptRoot.SetActive(show);
        if (show && promptText != null) promptText.text = pendingPrompt;
    }

    // Every toy has its own ability banner
    private void UpdateAbility()
    {
        if (abilityRoot == null) return;
        abilityRoot.SetActive(player != null);
        if (player == null) return;

        string key = "", name = "", state = "";
        switch (player.CharacterType)
        {
            case Player.ToyCharacterType.Fairy:
                key = "F"; name = "Fly";
                state = fairy != null && fairy.IsFlying ? "Flying" : "";
                break;
            case Player.ToyCharacterType.Robot:
                key = "F"; name = "Robot arm";
                state = robot != null && robot.IsExtended ? "Arm out - E grab" : "";
                break;
            case Player.ToyCharacterType.Bunny:
                key = ""; name = "Super hearing"; state = "High jump";
                break;
            case Player.ToyCharacterType.Giraffe:
                key = ""; name = "Climbable"; state = "Friends press C";
                break;
        }

        if (abilityKeyText != null) { abilityKeyText.text = key; abilityKeyText.transform.parent.gameObject.SetActive(key != ""); }
        if (abilityNameText != null) abilityNameText.text = name;
        if (abilityStateText != null) abilityStateText.text = state;
    }

    private void UpdateBag()
    {
        if (bagRoot == null) return;
        bagRoot.SetActive(player != null && bag != null);
        if (bag != null && bagText != null) bagText.text = $"Bag {bag.Count}/{bag.Capacity}";
    }
}
