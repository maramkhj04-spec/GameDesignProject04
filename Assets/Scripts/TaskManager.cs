using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

[Serializable]
public class TaskStepDef
{
    [Tooltip("Short unique name. A DeliveryZone reports progress to it with this name (its Step Id). Example: blanket")]
    public string id = "step";
    [Tooltip("What the players must do. Short, clear, starts with a verb")]
    public string text = "Do something";
    [Tooltip("Optional tip shown under the step in the journal while it is not done (how to do it)")]
    public string hint = "";
    [Tooltip("How many times it must happen (3 pens = 3)")]
    [Min(1)] public int required = 1;
    [Tooltip("ON: this step is NOT written in the journal, but it still counts (the hoodie task shows one line, the steps in between work behind it)")]
    public bool hiddenInJournal = false;
}

[Serializable]
public class TaskDef
{
    public string id = "task";
    [Tooltip("Name of the task in the journal")]
    public string title = "Task";
    [Tooltip("What the girl wrote about it in her diary (her voice)")]
    [TextArea(2, 6)] public string diaryText = "";
    [Tooltip("ON: the next step only appears when the previous one is done (the others show ???). Good for 'find it, then use it' tasks")]
    public bool revealStepsOneByOne = false;
    public List<TaskStepDef> steps = new List<TaskStepDef>();

    // >>> NEW (item 5): extra (optional) tasks
    [Header("Extra task (optional)")]
    [Tooltip("ON: this is an EXTRA task. It is completely optional: the day can be completed without it, and nothing bad happens if it is not done. When it is done, the timer gives a reward (below), once")]
    public bool isExtraTask = false;
    [Tooltip("Reward: the clock runs at this speed while the reward lasts (0.5 = half speed, so the players have more time)")]
    [Range(0.05f, 1f)] public float rewardSlowFactor = 0.5f;
    [Tooltip("Reward: how long the slow clock lasts (real seconds)")]
    [Min(1f)] public float rewardSlowSeconds = 60f;

    // >>> NEW (furniture): a task that is written in the journal only while the furniture is out of its place
    [Header("Furniture task (optional)")]
    [Tooltip("ON: the task starts DONE and is hidden in the journal. FurnitureHome makes it 'not done' when the furniture is moved away (the task appears in the journal) and 'done' again when it is put back (it disappears). If it is not done when the alarm rings, the day fails")]
    public bool startsDoneAndHidden = false;
}

public enum DayResult { None = 0, Success = 1, Failed = 2 }

// Why the day failed (shown on the fail screen)
public enum FailReason { None = 0, TimeUp = 1, AllThrownOut = 2, AllKilled = 3, AlarmNotSet = 4 }

/// <summary>
/// The tasks of the day (GDD: the task list in the girl's diary). Server-authoritative, synced to everybody.
///
///   - The list is written in the Inspector. To fill it by itself: right click the component title (the game must NOT
///     be running) > "Fill with the Day 1 tasks" or "Fill with the Day 2 tasks". It REPLACES the whole list.
///   - A task is a list of STEPS. Steps are advanced by DeliveryZone, AtticHatch, HamsterCage, HomeworkPaper...
///     through TaskManager.Instance.ServerAddProgress("stepId").
///   - The journal is locked until a toy reads the diary on the desk (see DiaryBook). TaskUI draws it (TAB).
///   - EXTRA tasks (tick "Is Extra Task") are optional: the day is complete when every NORMAL task is done (even before
///     the alarm rings), and a failed extra task never makes the day fail. Completing an extra task slows the clock
///     (GameClock.ServerSlowTime), once per completion.
///   - The alarm rings with normal tasks not done = the day failed and starts again.
///
/// Setup: an empty GameObject in the GAME scene with NetworkObject + TaskManager.
/// The screen (journal, tracker) is TaskUI: add it yourself on another empty GameObject (it is not a network object).
/// </summary>
public class TaskManager : NetworkBehaviour
{
    public static TaskManager Instance { get; private set; }

    /// <summary>Every machine: a message for the toast on screen (text, isGoodNews).</summary>
    public static event Action<string, bool> NotificationReceived;

    /// <summary>Only on the machine of the player who just read the diary: open the journal page.</summary>
    public static event Action JournalOpenRequested;

    private const string Day1Intro =
        "Dear Diary,\nMom is checking my room today, and I'm at school until 3:00 PM! " +
        "If everything is perfect, maybe she will finally let me plan my 13th birthday party. " +
        "Here is my to-do list. I hope it all gets done before I come home...";

    private const string Day2Intro =
        "Dear Diary,\nI'm at school again, and I forgot my homework notebook on my desk! " +
        "If Mom finds it with a note on it, she will bring it to me. And that's not all: " +
        "my favorite toy is stuck in the attic, and I think my hamster is hungry. Please help me!";

    private const string Day3Intro =
        "Dear Diary,\nMy birthday is almost here and I'm at school until 3:00 PM! " +
        "Mom keeps forgetting the date, I know EXACTLY which present I want, and my school report arrives today... " +
        "Please help me fix all of it before I come home. Oh, and my hamster escaped!";

    [Header("The girl's diary")]
    [SerializeField] private string dayTitle = "Day 1";
    [TextArea(3, 8)]
    [SerializeField] private string diaryIntro = Day1Intro;
    [Tooltip("ON: the journal is open from the start (for testing). OFF: a toy must read the diary on the desk first")]
    [SerializeField] private bool journalStartsUnlocked = false;

    [Header("Tasks of this day")]
    [SerializeField] private List<TaskDef> tasks = new List<TaskDef>();

    [Header("When the day ends")]
    [Tooltip("The day failed (alarm rang, tasks not done): the tasks and the clock start again after the result screen (GDD: the day resets)")]
    [SerializeField] private bool restartDayOnFail = true;
    [Tooltip("TESTING: when the day is a success and there is NO Next Scene Name, restart it so you can test again")]
    [SerializeField] private bool restartDayOnSuccess = true;
    [SerializeField] private float resultSeconds = 6f;
    [Tooltip("Server only: called when the day is completed")]
    [SerializeField] private UnityEvent onDayCompletedServer;

    [Header("Next day (scene)")]
    [Tooltip("Exact name of the next day's scene (it must be in the Build Settings scene list). It loads after the result screen when the day is a success. Empty = no next scene")]
    [SerializeField] private string nextSceneName = "";

    // Shared state (the server writes)
    private readonly NetworkVariable<bool> netJournalUnlocked = new NetworkVariable<bool>(false);
    private readonly NetworkVariable<int> netResult = new NetworkVariable<int>(0);
    private readonly NetworkVariable<int> netFailReason = new NetworkVariable<int>(0);
    private float downTimer; // server: how long all the toys have been out of the game
    private float nextDownCheck;

    // Progress of every step, in one flat array (server changes it, clients receive it)
    private int[] progress = new int[0];
    private int[] stepRequired = new int[0];
    private int[] taskOffset = new int[0];
    private readonly Dictionary<string, int> stepIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> warnedSteps = new HashSet<string>();

    private float resultTimer;

    // >>> NEW (item 5): the extra task rewards (server only)
    private readonly HashSet<int> rewardedTasks = new HashSet<int>(); // tasks whose reward was already given in this attempt
    private float slowEndTime;       // Time.time when the reward slow-down ends
    private float slowFactorNow = 1f;

    #region Read-only info (every machine)

    public string DayTitle => dayTitle;
    public string DiaryIntro => diaryIntro;
    public bool JournalUnlocked => netJournalUnlocked.Value;
    public DayResult Result => (DayResult)netResult.Value;
    public FailReason Reason => (FailReason)netFailReason.Value;

    public int TaskCount => tasks.Count;
    public TaskDef GetTask(int t) => tasks[t];

    public int StepProgress(int t, int s) => progress[taskOffset[t] + s];
    public bool IsStepDone(int t, int s) => progress[taskOffset[t] + s] >= stepRequired[taskOffset[t] + s];

    public bool IsStepDone(string stepId)
    {
        return TryFindStep(stepId, out int i) && progress[i] >= stepRequired[i];
    }

    /// <summary>True if a step with this id exists (the forgiving search of TryFindStep).</summary>
    public bool HasStep(string stepId)
    {
        return TryFindStep(stepId, out _);
    }

    /// <summary>All the step ids, for the messages ("valid ids: ...").</summary>
    public string StepIdsText()
    {
        List<string> ids = new List<string>();
        for (int t = 0; t < tasks.Count; t++)
            for (int s = 0; s < tasks[t].steps.Count; s++)
                ids.Add(tasks[t].steps[s].id);
        return string.Join(", ", ids);
    }

    // Finds a step by its id. FORGIVING: capital letters and spaces don't matter, and "pillow" also finds the step
    // "pillows" (and the other way round), because the Item Id and the Step Id look alike and are easy to mix up.
    private bool TryFindStep(string stepId, out int index)
    {
        index = -1;
        if (string.IsNullOrEmpty(stepId)) return false;

        string id = stepId.Trim();
        if (stepIndex.TryGetValue(id, out index)) return true;

        string other = id.EndsWith("s", StringComparison.OrdinalIgnoreCase) ? id.Substring(0, id.Length - 1) : id + "s";
        if (other.Length > 0 && stepIndex.TryGetValue(other, out index))
        {
            if (warnedSteps.Add(id))
                Debug.LogWarning($"TaskManager: the step id '{id}' was matched to the step '{other}'. It works, but better type exactly '{other}' in the zone's Step Id.");
            return true;
        }

        index = -1;
        return false;
    }

    public bool IsTaskDone(int t)
    {
        for (int s = 0; s < tasks[t].steps.Count; s++)
            if (!IsStepDone(t, s)) return false;
        return true;
    }

    // >>> CHANGED (item 5): the day is complete when every NORMAL task is done. Extra tasks never count.
    public bool AllTasksDone
    {
        get
        {
            bool anyRequired = false;
            for (int t = 0; t < tasks.Count; t++)
            {
                if (tasks[t].isExtraTask) continue; // optional
                anyRequired = true;
                if (!IsTaskDone(t)) return false;
            }
            return anyRequired;
        }
    }

    // All the tasks that are done (normal and extra)
    public int CompletedTasks
    {
        get
        {
            int n = 0;
            for (int t = 0; t < tasks.Count; t++)
                if (IsTaskDone(t)) n++;
            return n;
        }
    }

    // >>> NEW (item 5)
    public bool IsExtraTask(int t) => tasks[t].isExtraTask;

    public int RequiredTaskCount
    {
        get
        {
            int n = 0;
            for (int t = 0; t < tasks.Count; t++)
                if (!tasks[t].isExtraTask && !IsTaskHidden(t)) n++;
            return n;
        }
    }

    public int CompletedRequiredTasks
    {
        get
        {
            int n = 0;
            for (int t = 0; t < tasks.Count; t++)
                if (!tasks[t].isExtraTask && !IsTaskHidden(t) && IsTaskDone(t)) n++;
            return n;
        }
    }

    public bool IsStepHidden(int t, int s) => tasks[t].steps[s].hiddenInJournal;

    // >>> NEW (furniture): a furniture task that is done is not shown (journal, tracker) and not counted
    public bool IsTaskHidden(int t) => tasks[t].startsDoneAndHidden && IsTaskDone(t);

    // The first step that is not done yet AND is written in the journal (-1 = none)
    public int ActiveVisibleStep(int t)
    {
        for (int s = 0; s < tasks[t].steps.Count; s++)
            if (!tasks[t].steps[s].hiddenInJournal && !IsStepDone(t, s)) return s;
        return -1;
    }

    // The first step of a task that is not done yet (-1 = the whole task is done)
    public int ActiveStep(int t)
    {
        for (int s = 0; s < tasks[t].steps.Count; s++)
            if (!IsStepDone(t, s)) return s;
        return -1;
    }

    #endregion

    private void Reset()
    {
        // Runs when the component is added: fills in the 4 tasks of Day 1 so you can edit them
        tasks = BuildDay1Defaults();
    }

    private void Awake()
    {
        Instance = this;
        BuildIndex();
    }

    private void BuildIndex()
    {
        if (tasks.Count == 0) tasks = BuildDay1Defaults();

        taskOffset = new int[tasks.Count + 1];
        stepIndex.Clear();

        int total = 0;
        for (int t = 0; t < tasks.Count; t++)
        {
            taskOffset[t] = total;
            total += tasks[t].steps.Count;
        }
        taskOffset[tasks.Count] = total;

        stepRequired = new int[total];
        progress = new int[total];

        int i = 0;
        for (int t = 0; t < tasks.Count; t++)
        {
            for (int s = 0; s < tasks[t].steps.Count; s++)
            {
                TaskStepDef step = tasks[t].steps[s];
                stepRequired[i] = Mathf.Max(1, step.required);

                string key = (step.id ?? "").Trim();
                if (stepIndex.ContainsKey(key))
                    Debug.LogWarning($"TaskManager: the step id '{key}' is used twice. Every step needs its own id.");
                else
                    stepIndex[key] = i;

                i++;
            }
        }

        ApplyStartProgress();
    }

    // >>> NEW (furniture): every step starts at 0, except the steps of furniture tasks, which start DONE
    private void ApplyStartProgress()
    {
        for (int t = 0; t < tasks.Count; t++)
        {
            for (int s = 0; s < tasks[t].steps.Count; s++)
            {
                int flat = taskOffset[t] + s;
                progress[flat] = tasks[t].startsDoneAndHidden ? stepRequired[flat] : 0;
            }
        }
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        Instance = this;

        if (IsServer)
        {
            netJournalUnlocked.Value = journalStartsUnlocked;
            netResult.Value = 0;
            netFailReason.Value = 0;

            GameClock.AlarmRangOnServer += OnAlarmRang;
            GameClock.AlarmMissedOnServer += OnAlarmMissed;
            NetworkManager.OnClientConnectedCallback += OnClientConnected;
            BroadcastProgress();

            // >>> NEW (item 6): a moment later, check that every step id used in the scene exists here
            Invoke(nameof(ValidateSceneStepIds), 1.5f);
        }
        else
        {
            RequestStateRpc(); // a player who just arrived asks for the current progress
        }
    }

    public override void OnNetworkDespawn()
    {
        GameClock.AlarmRangOnServer -= OnAlarmRang;
        GameClock.AlarmMissedOnServer -= OnAlarmMissed;
        if (IsServer && NetworkManager != null) NetworkManager.OnClientConnectedCallback -= OnClientConnected;
        if (Instance == this) Instance = null;
        base.OnNetworkDespawn();
    }

    #region Server: progress

    /// <summary>SERVER. A step moved forward (called by DeliveryZone...). Example: ServerAddProgress("pens")</summary>
    public void ServerAddProgress(string stepId, int amount = 1)
    {
        if (!IsServer || !IsSpawned) return;
        if (netResult.Value != 0) return; // the day is over

        if (!TryFindStep(stepId, out int i))
        {
            Debug.LogError($"TaskManager: there is no step called '{stepId}'. Check the Step Id of the zone. The valid step ids are: {StepIdsText()}");
            return;
        }
        if (progress[i] >= stepRequired[i]) return; // a step that is done never counts again (no second reward)

        progress[i] = Mathf.Min(stepRequired[i], progress[i] + Mathf.Max(1, amount));
        BroadcastProgress();

        if (progress[i] >= stepRequired[i])
        {
            FindStep(i, out int t, out int s);
            if (IsTaskDone(t))
            {
                // >>> CHANGED (item 5): an extra task gives its reward (once) instead of the normal message
                if (tasks[t].isExtraTask) ServerGiveExtraReward(t);
                else NotifyRpc($"Task complete: {tasks[t].title}", true);
            }
            else NotifyRpc($"Done: {tasks[t].steps[s].text}", true);
        }

        // Every NORMAL task is done, even before the alarm rings: the day is complete right now
        if (AllTasksDone) ServerCompleteDay();
    }

    /// <summary>
    /// SERVER (>>> NEW, furniture). Sets a step to "done" or "not done" (used by FurnitureHome:
    /// moved away = not done, put back = done). When the last open task becomes done, the day is complete.
    /// </summary>
    public void ServerSetStepDone(string stepId, bool done)
    {
        if (!IsServer || !IsSpawned) return;
        if (netResult.Value != 0) return; // the day is over

        if (!TryFindStep(stepId, out int i))
        {
            Debug.LogError($"TaskManager: there is no step called '{stepId}'. The valid step ids are: {StepIdsText()}");
            return;
        }

        int target = done ? stepRequired[i] : 0;
        if (progress[i] == target) return;

        progress[i] = target;
        BroadcastProgress();

        FindStep(i, out int t, out int s);
        if (done)
        {
            NotifyRpc($"Done: {tasks[t].steps[s].text}", true);
            if (AllTasksDone) ServerCompleteDay();
        }
        else
        {
            NotifyRpc($"New task: {tasks[t].steps[s].text}", false);
        }
    }

    // >>> NEW (item 5): the time reward of an extra task. It can be given ONCE per completion:
    //   - ServerAddProgress runs this only at the moment the last step is done (a done step never counts again),
    //   - "rewardedTasks" blocks a second reward for the same task until the day starts again.
    // The reward slows the clock (GameClock.ServerSlowTime). A reward that arrives while a slow-down is still running
    // adds its seconds to the rest of the time, so no reward is lost and none is doubled.
    private void ServerGiveExtraReward(int t)
    {
        TaskDef task = tasks[t];

        if (!rewardedTasks.Add(t))
        {
            NotifyRpc($"Extra task complete: {task.title}", true);
            return;
        }

        GameClock clock = GameClock.Instance;
        if (clock == null || clock.State != ClockState.Running)
        {
            NotifyRpc($"Extra task complete: {task.title}", true);
            return;
        }

        float remaining = Mathf.Max(0f, slowEndTime - Time.time);
        float factor = remaining > 0f ? Mathf.Min(slowFactorNow, task.rewardSlowFactor) : task.rewardSlowFactor;
        float seconds = remaining + task.rewardSlowSeconds;

        slowEndTime = Time.time + seconds;
        slowFactorNow = factor;
        clock.ServerSlowTime(factor, seconds);

        NotifyRpc($"Extra task complete: {task.title}! Time slows down for {task.rewardSlowSeconds:0} seconds.", true);
        Debug.Log($"TaskManager: extra task '{task.title}' done, the clock runs at x{factor:0.##} for {seconds:0} seconds");
    }

    /// <summary>SERVER. Shows a message at the top of every screen (used by scripts like the hamster cage).</summary>
    public void ServerNotify(string text, bool good)
    {
        if (!IsServer || !IsSpawned) return;
        NotifyRpc(text, good);
    }

    /// <summary>
    /// SERVER. A toy clicked the diary (called by DiaryBook).
    /// The first time, the journal is unlocked for EVERYBODY (from then on TAB opens it, no need to go to the diary again).
    /// Every time, the journal page opens on the screen of the toy that clicked.
    /// </summary>
    public void ServerReadDiary(ulong readerClientId)
    {
        if (!IsServer || !IsSpawned) return;

        if (!netJournalUnlocked.Value)
        {
            netJournalUnlocked.Value = true;
            NotifyRpc("The girl's diary is open! From now on, press TAB to read the tasks.", true);
        }

        OpenJournalRpc(readerClientId);
    }

    /// <summary>SERVER. Unlocks the journal without opening any page.</summary>
    public void ServerUnlockJournal()
    {
        if (!IsServer || netJournalUnlocked.Value) return;
        netJournalUnlocked.Value = true;
        NotifyRpc("The girl's diary is open! From now on, press TAB to read the tasks.", true);
    }

    /// <summary>SERVER. Everything back to the start of the day (tasks, items, zones, the attic hatch).</summary>
    public void ServerResetAll()
    {
        if (!IsServer) return;

        ApplyStartProgress(); // (furniture tasks start done again)
        BroadcastProgress();

        TaskItem.ServerResetAll();
        FurnitureHome.ServerResetAll();  // >>> NEW: chairs, sofas and stools go back to their places
        DeliveryZone.ServerResetAll();
        AtticHatch.ServerResetAll();
        CalendarMark.ServerResetAll();   // Day 3: the calendar is clean again
        LostHamster.ServerResetAll();    // Day 3: the hamster hides in a new place
        LostToyFollower.ServerResetAll(); // Day 2: the lost toy goes back to the attic and sleeps again
        MailDelivery.ServerResetAll();   // Day 3: the envelope hides until 10:00 again (must run AFTER TaskItem.ServerResetAll)
        // Everybody is alive again with full health (a dead toy comes back too)
        foreach (Player p in FindObjectsByType<Player>(FindObjectsSortMode.None))
        {
            if (p.IsDeadSpectator()) p.ServerRevive(1f);
            else if (p.Health != null) p.Health.ServerResetHealth();
        }
        // >>> NEW (item 5): a new attempt: the extra rewards can be earned again (the clock itself restarts in GameClock)
        rewardedTasks.Clear();
        slowEndTime = 0f;
        slowFactorNow = 1f;

        netResult.Value = 0;
        netFailReason.Value = 0;
        downTimer = 0f;
        resultTimer = 0f;
    }

    private void FindStep(int flatIndex, out int task, out int step)
    {
        task = 0;
        for (int t = 0; t < tasks.Count; t++)
        {
            if (flatIndex >= taskOffset[t] && flatIndex < taskOffset[t + 1])
            {
                task = t;
                break;
            }
        }
        step = flatIndex - taskOffset[task];
    }

    private void OnClientConnected(ulong clientId)
    {
        BroadcastProgress();
    }

    private void BroadcastProgress()
    {
        ProgressRpc((int[])progress.Clone());
    }

    #endregion

    #region Server: the day ends

    // SUCCESS: all the NORMAL tasks are done. Works before the alarm rings too.
    // The clock stops (the alarm will not ring), the result screen shows, then the next scene loads (see Update).
    private void ServerCompleteDay()
    {
        if (!IsServer || !IsSpawned || netResult.Value != 0) return;

        netResult.Value = (int)DayResult.Success;
        resultTimer = resultSeconds;

        if (GameClock.Instance != null) GameClock.Instance.ServerFreezeDay();

        NotifyRpc("Day complete! The room is perfect before she comes home.", true);
    }

    // The alarm rang: if the normal tasks are done the day is a success (just in case), otherwise it failed.
    // Extra tasks never make the day fail.
    private void OnAlarmRang()
    {
        if (!IsServer || !IsSpawned || netResult.Value != 0) return;

        if (AllTasksDone)
        {
            ServerCompleteDay();
            return;
        }

        ServerFailDay(FailReason.TimeUp);
    }

    // The time ended and the alarm was never set
    private void OnAlarmMissed()
    {
        if (!IsServer || !IsSpawned || netResult.Value != 0) return;

        if (AllTasksDone)
        {
            ServerCompleteDay();
            return;
        }

        ServerFailDay(FailReason.AlarmNotSet);
    }

    // The day failed for a reason (the fail screen shows it)
    private void ServerFailDay(FailReason reason)
    {
        if (!IsServer || !IsSpawned || netResult.Value != 0) return;

        netFailReason.Value = (int)reason;
        netResult.Value = (int)DayResult.Failed;
        resultTimer = resultSeconds;
        NotifyRpc($"The day failed ({CompletedRequiredTasks}/{RequiredTaskCount} tasks done).", false);
    }

    // Every toy is out of the game (thrown outside or knocked down by the cat) for a moment: the day fails
    private void ServerCheckPlayersDown()
    {
        if (netResult.Value != 0) { downTimer = 0f; return; }
        if (Time.time < nextDownCheck) return;
        nextDownCheck = Time.time + 0.25f;

        GameClock clock = GameClock.Instance;
        if (clock == null || clock.State != ClockState.Running) { downTimer = 0f; return; }

        int total = 0, thrown = 0, dead = 0;
        foreach (var client in NetworkManager.ConnectedClientsList)
        {
            if (client.PlayerObject == null) continue;
            Player p = client.PlayerObject.GetComponent<Player>();
            if (p == null) continue;
            total++;
            if (p.IsThrownOutside()) thrown++;
            else if (p.IsDeadSpectator()) dead++;
        }

        if (total == 0 || thrown + dead < total) { downTimer = 0f; return; }

        downTimer += 0.25f;
        if (downTimer < 1f) return; // it must last a moment (no false alarm while the toys spawn)

        ServerFailDay(dead >= thrown ? FailReason.AllKilled : FailReason.AllThrownOut);
    }

    private void Update()
    {
        if (IsServer && IsSpawned) ServerCheckPlayersDown();
        if (!IsServer || !IsSpawned || resultTimer <= 0f) return;

        resultTimer -= Time.deltaTime;
        if (resultTimer > 0f) return;

        bool failed = netResult.Value == (int)DayResult.Failed;

        if (!failed)
        {
            onDayCompletedServer?.Invoke();

            // The next day is another scene
            if (!string.IsNullOrEmpty(nextSceneName))
            {
                resultTimer = 0f;
                ServerLoadNextScene();
                return;
            }
        }

        bool restart = failed ? restartDayOnFail : restartDayOnSuccess;
        if (restart)
        {
            ServerResetAll(); // also clears the result
            if (GameClock.Instance != null) GameClock.Instance.ServerResetDay();
        }
        else
        {
            resultTimer = 0f; // leave the result on screen
        }
    }

    // Loads the next day's scene for EVERYBODY (the same way the host opens the lobby).
    // The toys are destroyed with this scene and the ToySpawner of the next scene spawns them again.
    private void ServerLoadNextScene()
    {
        if (!IsServer || string.IsNullOrEmpty(nextSceneName)) return;

        NetworkManager net = NetworkManager;
        if (net == null || !net.IsServer || net.SceneManager == null)
        {
            Debug.LogError("TaskManager: the Netcode scene manager is not ready, the next scene was not loaded.");
            return;
        }

        SceneEventProgressStatus status = net.SceneManager.LoadScene(nextSceneName, LoadSceneMode.Single);
        if (status != SceneEventProgressStatus.Started)
            Debug.LogError($"TaskManager: could not load the scene '{nextSceneName}' ({status}). Check the name and the Build Settings scene list.");
    }

    #endregion

    #region RPCs

    [Rpc(SendTo.Server)]
    private void RequestStateRpc()
    {
        BroadcastProgress();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ProgressRpc(int[] values)
    {
        if (IsServer) return; // the server already has the real numbers
        if (values.Length != progress.Length) return;
        progress = values;
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void NotifyRpc(string text, bool good)
    {
        NotificationReceived?.Invoke(text, good);
    }

    // Goes to everybody, but only the machine of the player who clicked the diary opens the page
    [Rpc(SendTo.ClientsAndHost)]
    private void OpenJournalRpc(ulong readerClientId)
    {
        if (NetworkManager != null && NetworkManager.LocalClientId == readerClientId)
            JournalOpenRequested?.Invoke();
    }

    #endregion

    #region Step id check (item 6)

    // >>> NEW (item 6): the names of the fields where the scripts of the scene keep a Step Id
    private static readonly string[] stepFieldNames =
        { "stepId", "stepIdWhenTaken", "stepOnFirstGrab", "carryableAfterStepId", "requiresStepId" };

    // Looks at every script in the scene (HomeworkPaper, DeliveryZone, AtticHatch, MotherAI, TaskItem...) that has a Step
    // Id, and tells you in the Console if this TaskManager has no step with that name. A step id that does not exist is
    // the most common reason for "the task does not complete": the step silently never moves forward.
    [ContextMenu("Check the step ids in the scene")]
    private void ValidateSceneStepIds()
    {
        int checkedCount = 0;
        int problems = 0;

        foreach (MonoBehaviour behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
        {
            if (behaviour == null || behaviour == this) continue;

            Type type = behaviour.GetType();
            if (type.Namespace != null) continue; // only your own scripts, not Unity / Netcode / packages

            foreach (string fieldName in stepFieldNames)
            {
                FieldInfo field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field == null || field.FieldType != typeof(string)) continue;

                string value = (string)field.GetValue(behaviour);
                if (string.IsNullOrEmpty(value)) continue;

                checkedCount++;
                if (HasStep(value)) continue;

                problems++;
                Debug.LogError($"TaskManager check: {type.Name} on '{behaviour.name}' uses the step id '{value}' ({fieldName}), " +
                               $"but this TaskManager has no such step. Valid step ids: {StepIdsText()}", behaviour);
            }
        }

        Debug.Log($"TaskManager check: {checkedCount} step ids in the scene were checked, {problems} problems.");
    }

    #endregion

    #region Inspector tools (right click the component title)

    // Right click the component title in the Inspector: shows every step id in the Console (to copy them into the zones)
    [ContextMenu("Print all step ids")]
    private void DebugPrintStepIds()
    {
        Debug.Log("TaskManager step ids (use them in the Step Id of the zones): " + StepIdsText());
    }

    // Fills the day title, the diary text and the whole list of tasks. The game must NOT be running.
    [ContextMenu("Fill with the Day 1 tasks (replaces the list)")]
    private void FillWithDay1()
    {
        if (Application.isPlaying)
        {
            Debug.Log("TaskManager: do this when the game is NOT running.");
            return;
        }

        dayTitle = "Day 1";
        diaryIntro = Day1Intro;
        tasks = BuildDay1Defaults();
        MarkEdited("Day 1");
    }

    [ContextMenu("Fill with the Day 2 tasks (replaces the list)")]
    private void FillWithDay2()
    {
        if (Application.isPlaying)
        {
            Debug.Log("TaskManager: do this when the game is NOT running.");
            return;
        }

        dayTitle = "Day 2";
        diaryIntro = Day2Intro;
        tasks = BuildDay2Defaults();
        MarkEdited("Day 2");
    }

    [ContextMenu("Fill with the Day 3 tasks (replaces the list)")]
    private void FillWithDay3()
    {
        if (Application.isPlaying)
        {
            Debug.Log("TaskManager: do this when the game is NOT running.");
            return;
        }

        dayTitle = "Day 3";
        diaryIntro = Day3Intro;
        tasks = BuildDay3Defaults();
        MarkEdited("Day 3");
    }

    private void MarkEdited(string what)
    {
#if UNITY_EDITOR
        UnityEditor.EditorUtility.SetDirty(this);
#endif
        Debug.Log($"TaskManager: the list was filled with the {what} tasks. Step ids: {StepIdsText()}");
    }

    // Right click the component title in the Inspector while the game runs (on the host) to test quickly.
    // Completes every task: the day ends right away and the next scene loads after the result screen.
    [ContextMenu("TEST: complete every task")]
    private void DebugCompleteAll()
    {
        if (!IsServer)
        {
            Debug.Log("TaskManager: run this on the host while the game is playing.");
            return;
        }

        for (int i = 0; i < progress.Length; i++) progress[i] = stepRequired[i];
        BroadcastProgress();
        NotifyRpc("(test) every task completed", true);
        ServerCompleteDay();
    }

    // Right click the component title while the game runs (on the host): loads the next scene right now
    [ContextMenu("TEST: load next scene now")]
    private void DebugLoadNextScene()
    {
        if (!IsServer)
        {
            Debug.Log("TaskManager: run this on the host while the game is playing.");
            return;
        }
        ServerLoadNextScene();
    }

    #endregion

    // The 4 tasks of Day 1, written like the girl's diary (edit them in the Inspector)
    private static List<TaskDef> BuildDay1Defaults()
    {
        return new List<TaskDef>
        {
            new TaskDef
            {
                id = "bed",
                title = "Make my bed",
                diaryText = "My blanket and my pillows fell on the floor AGAIN. The blanket is SO heavy, nobody can lift it alone! Blanket first, then the pillows.",
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "blanket", required = 1,
                        text = "Lift the blanket together and lay it on the bed",
                        hint = "It is too heavy for one toy: stand next to it and press E together. It lifts when everybody joined. Walk to the bed and press E to put it down."
                    },
                    new TaskStepDef
                    {
                        id = "pillows", required = 2,
                        text = "Put both pillows on the bed",
                        hint = "Each pillow needs 2 toys. Do the blanket first!"
                    }
                }
            },
            new TaskDef
            {
                id = "desk",
                title = "Tidy my desk",
                diaryText = "My desk is a disaster! My pens are everywhere and my pencil box is empty. There are loose papers too.",
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "pens", required = 3,
                        text = "Put the 3 pens back in the pencil box",
                        hint = "The desk is high: climb on the Giraffe (C) and jump onto it. Pick up a pen with E, drop it over the box with E."
                    },
                    new TaskStepDef
                    {
                        id = "papers", required = 2,
                        text = "Put the loose papers on the paper tray"
                    }
                }
            },
            new TaskDef
            {
                id = "floor",
                title = "Clean the floor",
                diaryText = "I dropped snack wrappers and paper balls everywhere, and Mom HATES that. The bin is by the door, and my blocks go back in the toy box.",
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "trash", required = 5,
                        text = "Throw the 5 pieces of trash in the bin"
                    },
                    new TaskStepDef
                    {
                        id = "blocks", required = 3,
                        text = "Put the 3 toy blocks back in the toy box"
                    }
                }
            },
            new TaskDef
            {
                id = "hoodie",
                title = "Find my hoodie",
                diaryText = "I can't find my favorite hoodie ANYWHERE! It must be somewhere in my room. When you find it, put it on a hanger and hang it on the wardrobe handle where it belongs.",
                steps = new List<TaskStepDef>
                {
                    // Work behind the scenes (not written in the journal)
                    new TaskStepDef { id = "find", required = 1, hiddenInJournal = true, text = "Find the hoodie" },
                    new TaskStepDef { id = "hanger", required = 1, hiddenInJournal = true, text = "Put the hoodie on the hanger" },

                    // The only line the players read: it gets its check when the hoodie hangs on the wardrobe
                    new TaskStepDef
                    {
                        id = "hang", required = 1,
                        text = "Find the girl's lost favorite hoodie",
                        hint = "It is heavy: 2 toys must carry it to the hanger. Only the Fairy can carry the hanger: E to pick it up, F to fly up, then E to hang it on the wardrobe handle."
                    }
                }
            }
        };
    }

    // The tasks of Day 2. The step ids must match the Step Id of the scripts:
    //   write      : HomeworkPaper
    //   bookDown   : the DeliveryZone of the living room table (Accepted Item Id = notebook)
    //   bookTaken  : MotherAI (Step Id When Taken)
    //   atticOpen  : AtticHatch
    //   toyFound   : the lost toy's TaskItem (Step On First Grab)
    //   toyHome    : the DeliveryZone in the girl's room (Accepted Item Id = losttoy)
    //   foodTaken  : the hamster food's TaskItem (Step On First Grab)
    //   feed       : the DeliveryZone of the hamster cage (Accepted Item Id = hamsterfood, Capacity 3)
    // The hamster task is an EXTRA task (optional): when it is done the clock slows down.
    private static List<TaskDef> BuildDay2Defaults()
    {
        return new List<TaskDef>
        {
            new TaskDef
            {
                id = "homework",
                title = "Do my homework",
                diaryText = "My homework paper keeps sliding on the desk when I write! I need somebody to hold it down while somebody else writes the note. And be careful: the Cat walks around the hallway all day.",
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "write", required = 1,
                        text = "Hold the paper and write the note",
                        hint = "Two toys hold the paper by its edges (left mouse button). The Fairy carries the pen (E) and touches the paper with its tip."
                    }
                }
            },
            new TaskDef
            {
                id = "notebook",
                title = "Bring my notebook to Mom",
                diaryText = "Mom is downstairs. If she finds my notebook with the note on the living room table, she will bring it to me at school. But she must not see you, and the Cat is in the hallway!",
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "bookDown", required = 1,
                        text = "Carry the notebook downstairs and put it on the living room table",
                        hint = "The notebook is heavy: 2 toys must carry it. If the Cat or Mom looks at you, play dead (Q)."
                    },
                    new TaskStepDef
                    {
                        id = "bookTaken", required = 1,
                        text = "Make Mom notice the notebook",
                        hint = "Knock something down to make a noise (left mouse button), then play dead (Q) until Mom has taken the notebook."
                    }
                }
            },
            new TaskDef
            {
                id = "rescue",
                title = "Save my lost toy",
                diaryText = "My favorite toy is stuck in the attic! The hatch is way too high, but the rope is hanging right there. If only somebody could fly up and pull it...",
                revealStepsOneByOne = true,
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "atticOpen", required = 1,
                        text = "Open the attic hatch",
                        hint = "The rope hangs too high to reach: the Fairy flies up (F) and pulls it with the left mouse button. It is loud!"
                    },
                    new TaskStepDef
                    {
                        id = "toyFound", required = 1,
                        text = "Find the lost toy in the attic",
                        hint = "Walk up the ladder. The attic is dark and dusty."
                    },
                    new TaskStepDef
                    {
                        id = "toyHome", required = 1,
                        text = "Bring the toy down to my room",
                        hint = "Carry it (E) down the ladder and put it on my bed."
                    }
                }
            },
            new TaskDef
            {
                id = "hamster",
                title = "Feed the hungry hamster",
                diaryText = "I think my hamster is hungry, I can hear him squeaking all the time! His food is in the kitchen, but be careful: the Cat's food looks almost the same. Only 3 portions, please!",
                revealStepsOneByOne = true,
                isExtraTask = true,
                rewardSlowFactor = 0.5f,
                rewardSlowSeconds = 60f,
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "foodTaken", required = 1,
                        text = "Get the hamster's food from the kitchen",
                        hint = "Follow the squeaking. There are two kinds of food: the hamster eats the small seeds, NOT the Cat's fish bits."
                    },
                    new TaskStepDef
                    {
                        id = "feed", required = 3,
                        text = "Give the hamster 3 portions of food",
                        hint = "Carry the food to the cage in the living room and drop it over the cage (E). The wrong food makes him squeak angrily, and Mom may hear it!"
                    }
                }
            }
        };
    }

    // The tasks of Day 3. The step ids must match the Step Id of the scripts:
    //   penFound       : the pen's TaskItem (Step On First Grab)
    //   penKitchen     : the DeliveryZone on the kitchen counter (Accepted Item Id = pen, Mode = CountOnly)
    //   mark           : CalendarMark (the Fairy flies up with the pen and marks the date)
    //   magazineFound  : the RIGHT magazine's TaskItem (Step On First Grab)
    //   magazineTable  : the DeliveryZone of the living room table (Accepted Item Id = magazine)
    //   envelopeTaken  : the envelope's TaskItem (Step On First Grab). MailDelivery makes it arrive at 10:00
    //   envelopeHidden : the DeliveryZone under the bed (Accepted Item Id = envelope)
    //   hamsterFound   : the hamster's TaskItem (Step On First Grab). LostHamster hides it
    //   hamsterBack    : the DeliveryZone of the hamster cage (Accepted Item Id = hamster)
    // The hamster task is an EXTRA task (optional): when it is done the clock slows down.
    private static List<TaskDef> BuildDay3Defaults()
    {
        return new List<TaskDef>
        {
            new TaskDef
            {
                id = "birthday",
                title = "Remind Mom about my birthday",
                diaryText = "Mom keeps forgetting that my birthday is coming! The calendar in the kitchen has no mark on it at all. Find a pen in my room, take it to the kitchen, and mark my birthday on the calendar. It hangs very high, only somebody who can fly will reach it. And be careful: the Cat and Mom walk around the house!",
                revealStepsOneByOne = true,
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "penFound", required = 1,
                        text = "Find a pen in my room",
                        hint = "Look around my room. Any toy can carry a pen: stand next to it and press E."
                    },
                    new TaskStepDef
                    {
                        id = "penKitchen", required = 1,
                        text = "Carry the pen to the kitchen and put it on the counter",
                        hint = "Walk carefully: if Mom or the Cat looks at you, play dead (Q). The counter is high: climb on the Giraffe (C), then drop the pen on the counter (E)."
                    },
                    new TaskStepDef
                    {
                        id = "mark", required = 1,
                        text = "Mark my birthday on the calendar",
                        hint = "Only the Fairy can reach it: she picks the pen up (E), flies up (F) and holds the pen on my birthday for a moment."
                    }
                }
            },
            new TaskDef
            {
                id = "gift",
                title = "Find my perfect gift",
                diaryText = "I saw my PERFECT birthday present in a magazine: a purple bicycle! If Mom sees that page, maybe she will finally buy it for me. Find the magazine with the bicycle on its cover and leave it on the living room table, right in front of Mom. But Mom must not see you moving around, and my other magazines are NOT the right one!",
                revealStepsOneByOne = true,
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "magazineFound", required = 1,
                        text = "Find the magazine with the bicycle on its cover",
                        hint = "The magazines are heavy: 2 toys must carry each one (E together). Compare the covers!"
                    },
                    new TaskStepDef
                    {
                        id = "magazineTable", required = 1,
                        text = "Put the magazine on the living room table",
                        hint = "Carry it past the Cat and Mom without being seen. If one of them looks at you, play dead (Q). The wrong magazine goes back to where it was."
                    }
                }
            },
            new TaskDef
            {
                id = "report",
                title = "Hide my school report",
                diaryText = "My school report arrives at 10:00 AM today, and my grades are... not great. If Mom reads it, there will be NO birthday present! The envelope drops at the front door. Please pick it up as soon as it arrives and hide it under my bed.",
                revealStepsOneByOne = true,
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "envelopeTaken", required = 1,
                        text = "Pick up the school report at the front door",
                        hint = "It arrives at 10:00 AM, and it makes no sound: watch the clock. Any toy can carry it (E)."
                    },
                    new TaskStepDef
                    {
                        id = "envelopeHidden", required = 1,
                        text = "Hide it under my bed",
                        hint = "Carry it back to my room and drop it under the bed (E). Don't let Mom or the Cat see you!"
                    }
                }
            },
            new TaskDef
            {
                id = "hamster",
                title = "Find my lost hamster",
                diaryText = "OH NO! My hamster escaped from his cage and I can't find him anywhere! I can hear him squeaking somewhere in the house, but very quietly. Please find him and put him back in his cage before Mom steps on him. The Bunny has the best ears of all of you!",
                revealStepsOneByOne = true,
                isExtraTask = true,
                rewardSlowFactor = 0.5f,
                rewardSlowSeconds = 60f,
                steps = new List<TaskStepDef>
                {
                    new TaskStepDef
                    {
                        id = "hamsterFound", required = 1,
                        text = "Find the lost hamster",
                        hint = "Listen for the quiet squeaks. The Bunny hears him from far away: its screen shakes more the closer he is. He hides in a different place every day."
                    },
                    new TaskStepDef
                    {
                        id = "hamsterBack", required = 1,
                        text = "Put the hamster back in his cage",
                        hint = "Carry him (E) to the cage in the living room and drop him inside."
                    }
                }
            }
        };
    }
}