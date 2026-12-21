using System;
using Unity.Netcode;
using UnityEngine;

public enum ClockState
{
    WaitingForPlayers, // the day has not started yet (the clock shows the start time)
    Running,           // time is moving
    AlarmRinging       // the alarm time was reached (the day is over)
}

/// <summary>
/// The game clock (server-authoritative, synced to every player).
///
///   - After the players joined, the day starts at "Start Hour" (8:00 AM) and time moves.
///   - Players set the alarm (see AlarmClock). It rings when the clock reaches "Alarm Hour" (3:00 PM).
///   - "Real Minutes For Day" is how long the whole span Start Hour -> Alarm Hour takes in real time (8 min).
///   - "Day Number" is the number of the day this SCENE is (Day 1 scene = 1, Day 2 scene = 2).
///   - When every task is done, TaskManager freezes the clock (ServerFreezeDay): the alarm does not ring.
///
/// Setup: an empty GameObject in the scene with NetworkObject + GameClock (it is a scene object, like the Mother).
/// Everything else (ClockUI, DayNightCycle, AlarmClock) only READS this clock through GameClock.Instance.
/// </summary>
public class GameClock : NetworkBehaviour
{
    public static GameClock Instance { get; private set; }

    // Server only: fired at the moment the alarm rings (use it later for "day failed -> reset" / "day done -> next")
    public static event Action AlarmRangOnServer;
    // The time ended and the players did NOT set the alarm (the day fails)
    public static event Action AlarmMissedOnServer;

    [Header("Day (game time)")]
    [Tooltip("The number of the day this scene is. Day 1 scene = 1, Day 2 scene = 2")]
    [SerializeField] private int dayNumber = 1;
    [Tooltip("The day starts at this hour (24h clock). 8 = 8:00 AM")]
    [SerializeField] private float startHour = 8f;
    [Tooltip("The alarm rings at this hour. 15 = 3:00 PM")]
    [SerializeField] private float alarmHour = 15f;
    [Tooltip("Real minutes the whole span Start Hour -> Alarm Hour takes (by default 7 game hours = 8 real minutes)")]
    [SerializeField] private float realMinutesForDay = 8f;

    [Header("Start")]
    [Tooltip("The day starts when this many players have joined the game")]
    [SerializeField] private int playersNeededToStart = 1;
    [Tooltip("Small pause after the players joined, before time starts moving")]
    [SerializeField] private float startDelaySeconds = 2f;
    [Tooltip("ON: time doesn't move until the alarm is set (as in the GDD: no time pressure before it). OFF: time moves from the start")]
    [SerializeField] private bool freezeClockUntilAlarmSet = false;
    [Tooltip("ON: if the time ends and the alarm was not set, the day fails (TaskManager shows 'alarm not set'). OFF: the clock waits for the alarm like before")]
    [SerializeField] private bool failIfAlarmNotSet = true;

    [Header("Testing")]
    [Tooltip("Speeds the clock up while testing (1 = normal, 10 = ten times faster). Put it back to 1 afterwards")]
    [SerializeField] private float debugTimeScale = 10f;

    // ------------------------------------------------------------------
    // Shared state (only the SERVER writes these)
    // ------------------------------------------------------------------
    private readonly NetworkVariable<float> netMinutes = new NetworkVariable<float>(0f);       // game minutes since midnight
    private readonly NetworkVariable<float> netRate = new NetworkVariable<float>(0f);          // game minutes per real second (0 = stopped)
    private readonly NetworkVariable<float> netAlarmMinutes = new NetworkVariable<float>(0f);  // the alarm time
    private readonly NetworkVariable<bool> netAlarmSet = new NetworkVariable<bool>(false);
    private readonly NetworkVariable<int> netDay = new NetworkVariable<int>(1);
    private readonly NetworkVariable<ClockState> netState = new NetworkVariable<ClockState>(ClockState.WaitingForPlayers);

    // Server only
    private float serverMinutes;
    private float alarmTarget;
    private float slowFactor = 1f;
    private float slowRemaining;
    private float startTimer;
    private bool serverFrozen; // the day was completed: the clock stands still and the alarm never rings
    private const float PublishStepMinutes = 0.25f; // the server sends the time about 3-4 times per real second

    // Every machine: the smooth time that is shown on screen
    private float displayMinutes;

    // ------------------------------------------------------------------
    // Read-only info for the UI and the other scripts
    // ------------------------------------------------------------------
    public float Minutes => displayMinutes;
    public float Hours => displayMinutes / 60f;
    public ClockState State => netState.Value;
    public bool AlarmSet => netAlarmSet.Value;
    public int Day => netDay.Value;
    public float StartMinutes => startHour * 60f;
    public float AlarmMinutes => netAlarmMinutes.Value > 0f ? netAlarmMinutes.Value : alarmHour * 60f;

    // 0 at the start hour, 1 at the alarm time
    public float Progress01 => Mathf.Clamp01(Mathf.InverseLerp(StartMinutes, AlarmMinutes, displayMinutes));

    public string TimeText => FormatTime(displayMinutes);

    // Game minutes that pass in one real second, from the "real minutes for the day" setting
    private float BaseRate
    {
        get
        {
            float span = Mathf.Max(0.01f, alarmHour - startHour) * 60f;
            return span / (Mathf.Max(0.1f, realMinutesForDay) * 60f);
        }
    }

    public static string FormatTime(float minutes)
    {
        int total = Mathf.FloorToInt(minutes);
        int h24 = (total / 60) % 24;
        int m = total % 60;
        int h12 = h24 % 12 == 0 ? 12 : h24 % 12;
        return $"{h12}:{m:00} {(h24 < 12 ? "AM" : "PM")}";
    }

    private void Awake()
    {
        Instance = this;
        displayMinutes = startHour * 60f;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        Instance = this;
        netMinutes.OnValueChanged += OnMinutesChanged;

        if (IsServer)
        {
            alarmTarget = alarmHour * 60f;
            serverMinutes = startHour * 60f;
            displayMinutes = serverMinutes;
            serverFrozen = false;

            netMinutes.Value = serverMinutes;
            netAlarmMinutes.Value = alarmTarget;
            netAlarmSet.Value = false;
            netDay.Value = Mathf.Max(1, dayNumber);
            netRate.Value = 0f;
            netState.Value = ClockState.WaitingForPlayers;
            startTimer = 0f;
        }
        else
        {
            displayMinutes = netMinutes.Value;
        }
    }

    public override void OnNetworkDespawn()
    {
        netMinutes.OnValueChanged -= OnMinutesChanged;
        if (Instance == this) Instance = null;
        base.OnNetworkDespawn();
    }

    private void Update()
    {
        if (!IsSpawned) return;

        if (IsServer)
        {
            ServerTick();
            displayMinutes = serverMinutes;
        }
        else
        {
            // Between the server's updates every machine keeps the time moving by itself, so the clock is smooth
            displayMinutes += netRate.Value * Time.deltaTime;
            if (netState.Value == ClockState.AlarmRinging || netState.Value == ClockState.WaitingForPlayers)
                displayMinutes = netMinutes.Value;
        }
    }

    // A new time arrived from the server: gently correct the local time (or jump if it is far off)
    private void OnMinutesChanged(float previous, float current)
    {
        if (IsServer) return;

        float error = current - displayMinutes;
        if (Mathf.Abs(error) > 2f) displayMinutes = current;
        else displayMinutes += error * 0.5f;
    }

    #region Server: the clock

    private void ServerTick()
    {
        switch (netState.Value)
        {
            case ClockState.WaitingForPlayers:
                SetRate(0f);
                if (ReadyPlayers() >= playersNeededToStart)
                {
                    startTimer += Time.deltaTime;
                    if (startTimer >= startDelaySeconds) ServerStartDay(netDay.Value);
                }
                else
                {
                    startTimer = 0f;
                }
                break;

            case ClockState.Running:
                // The day was completed: the clock stands still
                if (serverFrozen)
                {
                    SetRate(0f);
                    break;
                }
                TickRunning(Time.deltaTime);
                break;

            case ClockState.AlarmRinging:
                SetRate(0f);
                break;
        }
    }

    private void TickRunning(float dt)
    {
        // Side quests slow time down for a while (see ServerSlowTime)
        if (slowRemaining > 0f)
        {
            slowRemaining -= dt;
            if (slowRemaining <= 0f) slowFactor = 1f;
        }

        bool alarmSet = netAlarmSet.Value;
        bool frozenBeforeAlarm = freezeClockUntilAlarmSet && !alarmSet;
        bool waitingAtAlarmTime = serverMinutes >= alarmTarget && !alarmSet;

        // The time ended and the alarm was not set: the day fails
        if (waitingAtAlarmTime && failIfAlarmNotSet && !frozenBeforeAlarm)
        {
            serverMinutes = alarmTarget;
            netMinutes.Value = serverMinutes;
            SetRate(0f);
            netState.Value = ClockState.AlarmRinging;
            AlarmMissedOnServer?.Invoke();
            return;
        }

        if (frozenBeforeAlarm || waitingAtAlarmTime)
        {
            // The clock stands still (the alarm was not set in time, or we wait for it). It moves on / rings once it is set.
            SetRate(0f);
            if (!Mathf.Approximately(netMinutes.Value, serverMinutes)) netMinutes.Value = serverMinutes;
            return;
        }

        float rate = BaseRate * Mathf.Max(0f, debugTimeScale) * slowFactor;
        SetRate(rate);
        serverMinutes += rate * dt;

        if (serverMinutes >= alarmTarget)
        {
            serverMinutes = alarmTarget;

            if (alarmSet)
            {
                netMinutes.Value = serverMinutes;
                SetRate(0f);
                netState.Value = ClockState.AlarmRinging;
                AlarmRangOnServer?.Invoke();
                return;
            }
        }

        if (Mathf.Abs(serverMinutes - netMinutes.Value) >= PublishStepMinutes)
            netMinutes.Value = serverMinutes;
    }

    private void SetRate(float rate)
    {
        if (Mathf.Abs(netRate.Value - rate) > 0.0005f) netRate.Value = rate;
    }

    // How many players have a toy in the game
    private int ReadyPlayers()
    {
        int count = 0;
        foreach (var pair in NetworkManager.ConnectedClients)
            if (pair.Value.PlayerObject != null) count++;
        return count;
    }

    #endregion

    #region Server: control (call these from other scripts, on the server)

    // Starts (or restarts) a day at the start hour with the alarm not set yet
    public void ServerStartDay(int day)
    {
        if (!IsServer) return;

        alarmTarget = alarmHour * 60f;
        serverMinutes = startHour * 60f;
        slowFactor = 1f;
        slowRemaining = 0f;
        startTimer = 0f;
        serverFrozen = false;

        netDay.Value = day;
        netAlarmSet.Value = false;
        netAlarmMinutes.Value = alarmTarget;
        netMinutes.Value = serverMinutes;
        netState.Value = ClockState.Running;
    }

    // The day failed: same day again from the start hour
    public void ServerResetDay() => ServerStartDay(netDay.Value);

    // The day was a success: the next day starts (in the same scene)
    public void ServerNextDay() => ServerStartDay(netDay.Value + 1);

    // The day was completed (all tasks done): the clock stops where it is and the alarm will never ring
    public void ServerFreezeDay()
    {
        if (!IsServer) return;

        serverFrozen = true;
        netMinutes.Value = serverMinutes;
        SetRate(0f);
    }

    // The players set the alarm (it will ring at the alarm hour)
    public void ServerSetAlarm()
    {
        if (!IsServer) return;
        if (netState.Value != ClockState.Running || netAlarmSet.Value) return;

        netAlarmSet.Value = true;
        Debug.Log($"GameClock: alarm set for {FormatTime(alarmTarget)}");
    }

    // Slows the clock to "factor" (0.5 = half speed) for "seconds" real seconds. Use it for the side quests.
    public void ServerSlowTime(float factor, float seconds)
    {
        if (!IsServer) return;
        slowFactor = Mathf.Clamp(factor, 0.05f, 1f);
        slowRemaining = Mathf.Max(0f, seconds);
    }

    #endregion
}