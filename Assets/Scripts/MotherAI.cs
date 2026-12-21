using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Mother NPC - FSM (server-authoritative)
///
/// Patrol:   Waiting -> Moving -> Waiting ... (loops over the route)
/// Caught:   Alerted -> Grabbing -> PickingUp -> Carrying -> Throwing -> AfterCatch -> back to the route
/// Noise:    Investigating -> LookingAround -> back to the route
/// Notebook: TakingBook -> LeavingWithBook -> Away -> back to the route
/// Magazine (Day 3): TakingMagazine -> ReadingMagazine -> back to the route
///
///  Alerted         : she saw a toy that is NOT playing dead (the toy has "reactionTime" seconds to play dead)
///  Grabbing        : too late! the toy is frozen and she runs to it
///  PickingUp       : she stops next to the toy and bends down to pick it up (the pick-up animation plays)
///  Carrying        : she carries the toy to the nearest window (by real walking distance on the NavMesh)
///  Throwing        : she throws the toy outside; the toy stays out for the rest of the day
///  AfterCatch      : short pause, then she returns to her route
///  Investigating   : she heard an attention noise (a plate fell) and walks to where it came from
///  LookingAround   : she looks around there for a while, then goes back to her route
///  TakingBook      : she noticed the notebook on the table and walks to it (she still catches exposed toys)
///  LeavingWithBook : she carries the notebook to the Exit Point (the door). She ignores the toys now
///  Away            : she is outside. Nobody sees her and she sees nobody. After "Away Time" she comes back
///
/// She never stands still by mistake: if she can't reach a point (it is not on the NavMesh, or it is on another island)
/// she gives up on it after "Stall Seconds" and goes on, and the Console tells you which point and why.
/// She does NOT chase a toy that escaped her sight in time (the chase is the Cat's job in the GDD).
/// She only hears noises on her own floor (see "Max Height Difference").
/// </summary>
[RequireComponent(typeof(NavMeshAgent))]
public class MotherAI : NetworkBehaviour
{
    // The new states are at the END, so the numbers of the old ones don't change
    public enum MotherState
    {
        Waiting, Moving, Alerted, Grabbing, Carrying, Throwing, AfterCatch,
        Investigating, LookingAround,
        TakingBook, LeavingWithBook, Away,
        TakingMagazine, ReadingMagazine,
        PickingUp // NEW: at the END, so the numbers of the old states don't change
    }

    // Every spawned mother (the noise objects use this)
    public static readonly List<MotherAI> All = new List<MotherAI>();

    /// <summary>
    /// SERVER only: every Mother within range (on the same floor) hears an attention noise made at this position.
    /// Used by KnockableProp (a plate that falls).
    /// </summary>
    public static void BroadcastAttentionNoise(Vector3 position, float radius)
    {
        for (int i = 0; i < All.Count; i++)
        {
            MotherAI mother = All[i];
            if (mother == null || !mother.IsServer || !mother.IsSpawned) continue;

            Vector3 d = mother.transform.position - position;
            float height = Mathf.Abs(d.y);
            d.y = 0f;
            if (height > mother.maxHeightDifference || d.magnitude > radius) continue;

            mother.ServerHearNoise(position);
        }
    }

    [System.Serializable]
    public class PatrolPoint
    {
        public string label = "Point";
        public Transform point;                   // Empty GameObject placed in the scene (NOT a child of the Mother)
        public float minWaitTime = 3f;            // Wait time at this point (random between min and max)
        public float maxWaitTime = 3f;            // Set both equal for a fixed wait time
        public bool faceWaypointDirection = true; // Face the blue arrow (forward) of the point while waiting
    }

    [Header("Patrol Route (in order, loops forever)")]
    [SerializeField] private List<PatrolPoint> route = new List<PatrolPoint>();
    [SerializeField] private float walkSpeed = 2f;
    [SerializeField] private float turnSpeed = 180f;

    [Header("Vision (Line of Sight)")]
    [SerializeField] private Transform eyes;                  // Optional: put an empty object at her head height
    [SerializeField] private float viewDistance = 8f;
    [SerializeField, Range(10f, 360f)] private float viewAngle = 90f;
    [SerializeField] private LayerMask obstacleMask;          // Walls / furniture that block her sight (do NOT include players)
    [SerializeField] private float visionCheckInterval = 0.15f;

    [Header("Catch Rules")]
    [SerializeField] private float reactionTime = 1.5f;       // Time players have to play dead after being seen
    [SerializeField] private float afterCatchPause = 3f;      // She stops for a moment after throwing someone out

    // >>> NEW (item 7)
    [Header("Movement safety (she never stands still by mistake)")]
    [Tooltip("She should be walking but does not move for this long (seconds): the point can't be reached, so she goes on")]
    [SerializeField] private float stallSeconds = 2.5f;
    [Tooltip("Safety: one walk to a route point can't take longer than this (seconds)")]
    [SerializeField] private float moveLegTimeout = 25f;

    [Header("Attention noise (a plate falls...)")]
    [Tooltip("OFF: she ignores every noise (plates, the skateboard...) and only patrols and catches toys")]
    [SerializeField] private bool reactToNoise = true;
    [Tooltip("She only hears a noise made this high above / below her. Keep it smaller than the height of a floor, so she does not hear the floor above")]
    [SerializeField] private float maxHeightDifference = 2.5f;
    [Tooltip("Walking speed while she goes to see what happened")]
    [SerializeField] private float investigateSpeed = 3.5f;
    [Tooltip("How long she looks around when she gets there (seconds)")]
    [SerializeField] private float investigateLookTime = 4f;
    [Tooltip("Safety: she gives up walking to the noise after this long")]
    [SerializeField] private float investigateTimeout = 15f;
    [Tooltip("How far she turns left / right while looking around (degrees)")]
    [SerializeField] private float lookAngle = 80f;
    [SerializeField] private float lookTurnSpeed = 70f;

    [Header("The notebook (Day 2)")]
    [Tooltip("The Item Id (TaskItem) of the notebook. She notices it only AFTER it was put on the table (delivered by a DeliveryZone)")]
    [SerializeField] private string notebookItemId = "notebook";
    [Tooltip("She notices the notebook when she is this close and looks at it. Keep it smaller than View Distance, so the toys must bring her close (with the noise)")]
    [SerializeField] private float notebookNoticeDistance = 5f;
    // >>> NEW (item 6)
    [Tooltip("Closer than this (meters) she notices the notebook even if she does not look straight at it, and even if something is in the way")]
    [SerializeField] private float notebookSenseRadius = 2.5f;
    [Tooltip("How close she gets to the notebook to take it")]
    [SerializeField] private float takeDistance = 1.5f;
    [Tooltip("An empty object at the door. It must be ON the NavMesh. She walks here with the notebook and goes out")]
    [SerializeField] private Transform exitPoint;
    [SerializeField] private float leaveSpeed = 3f;
    [Tooltip("Safety: if she can't reach the door in this time, she goes out anyway")]
    [SerializeField] private float leaveTimeout = 30f;
    [Tooltip("How long she stays outside (seconds). The toys do the other tasks meanwhile. For testing use a short time")]
    [SerializeField] private float awayTime = 90f;
    [Tooltip("Optional: the Step Id in TaskManager that moves forward when she takes the notebook")]
    [SerializeField] private string stepIdWhenTaken = "";

    [Header("The magazine (Day 3)")]
    [Tooltip("The Item Id (TaskItem) of the magazine. She notices it only AFTER it was put on the table (delivered by a DeliveryZone), like the notebook. Empty = she ignores magazines")]
    [SerializeField] private string magazineItemId = "magazine";
    [Tooltip("She reads the magazine for this long (seconds). She ignores the toys while she reads: it is the toys' chance to move. The notice distances and Take Distance of the notebook are used too")]
    [SerializeField] private float readSeconds = 6f;
    [Tooltip("ON: after she reads it, she takes the magazine with her (it disappears until the day starts again). OFF: she puts it back on the table")]
    [SerializeField] private bool takeMagazineAway = true;
    [Tooltip("Optional: the Step Id in TaskManager that moves forward when she picks up the magazine")]
    [SerializeField] private string magazineStepIdWhenTaken = "";

    [Header("Grab & Throw Out The Window")]
    [SerializeField] private List<ThrowWindow> windows = new List<ThrowWindow>();
    [SerializeField] private Transform holdPoint;             // Empty child of the Mother, in front of her chest
    [SerializeField] private float grabSpeed = 4f;            // Speed while running to the caught toy
    [SerializeField] private float carrySpeed = 2.5f;         // Speed while carrying the toy
    [SerializeField] private float grabDistance = 1.5f;       // How close she must get to pick the toy up
    [SerializeField] private float grabTimeout = 8f;          // If she can't reach the toy in this time, it is thrown out anyway
    [SerializeField] private float throwDuration = 0.8f;      // Time standing at the window before the throw
    [Tooltip("How long she bends down to pick the toy up (seconds). Match it to the pick-up animation. 0 = no pause")]
    [SerializeField] private float pickUpDuration = 1f;

    // The state is synced to everybody (for animations / debugging later).
    // All the AI code below keeps using the plain "state" property; only the server can change it.
    private readonly NetworkVariable<MotherState> netState = new NetworkVariable<MotherState>(MotherState.Waiting);
    private MotherState localState = MotherState.Waiting;
    private MotherState state
    {
        get => localState;
        set
        {
            localState = value;
            if (IsServer && IsSpawned) netState.Value = value;
        }
    }

    // True while she is outside: everybody hides her (the server writes it)
    private readonly NetworkVariable<bool> netGone = new NetworkVariable<bool>(false);

    private NavMeshAgent agent;
    private int currentIndex;
    private float waitTimer;
    private float visionTimer;

    // Alert / catch data
    private Player alertTarget;
    private float alertTimer;
    private MotherState stateBeforeInterrupt;

    private Player grabTarget;
    private float grabTimer;
    private float repathTimer;
    private ThrowWindow carryWindow;
    private float carryTimer;
    private float defaultStoppingDistance;
    private float throwTimer;
    private float pickUpTimer;
    private float afterCatchTimer;

    // Noise data
    private float investigateTimer;
    private float lookTimer;
    private float lookYaw;

    // Notebook data
    private TaskItem bookTarget;   // the notebook she goes to
    private TaskItem takenBook;    // the notebook she took (until the day starts again)
    private float bookCheckTimer;
    private float bookIgnoreTimer; // >>> NEW (item 6): after she gave up on a notebook she can't reach, she ignores it for a while
    private float leaveTimer;
    private float awayTimer;

    // >>> NEW: the day starts again (TaskManager.Result goes from Failed back to None)
    private DayResult lastDayResult = DayResult.None;

    // Magazine data (Day 3)
    private TaskItem magazineTarget;  // the magazine she goes to
    private TaskItem takenMagazine;   // the magazine she picked up (until the day starts again)
    private Vector3 magazineHomePosition;
    private Quaternion magazineHomeRotation;
    private float magazineCheckTimer;
    private float readTimer;

    // >>> NEW (item 7): stuck detection
    private float stallTimer;      // how long she should be walking but does not move
    private float legTimer;        // how long the current walk takes

    // To hide / show her (every machine)
    private Renderer[] renderers;
    private bool[] rendererWasOn;
    private Collider[] colliders;
    private bool[] colliderWasOn;

    // Used by Player to follow the Mother's hands while carried
    public Transform HoldPoint => holdPoint != null ? holdPoint : transform;

    // Used by BunnyHearing (works on clients too, because it reads the synced value)
    public MotherState CurrentState => netState.Value;

    // She is outside the house right now
    public bool IsAway => netGone.Value;

    private void Awake()
    {
        agent = GetComponent<NavMeshAgent>();

        renderers = GetComponentsInChildren<Renderer>(true);
        rendererWasOn = new bool[renderers.Length];
        for (int i = 0; i < renderers.Length; i++) rendererWasOn[i] = renderers[i].enabled;

        colliders = GetComponentsInChildren<Collider>(true);
        colliderWasOn = new bool[colliders.Length];
        for (int i = 0; i < colliders.Length; i++) colliderWasOn[i] = colliders[i].enabled;
    }

    public override void OnNetworkSpawn()
    {
        if (!All.Contains(this)) All.Add(this);

        // Footsteps, alert, pick-up and throw sounds (MotherSounds). Files: Resources/Sounds
        if (GetComponent<MotherSounds>() == null) gameObject.AddComponent<MotherSounds>();

        netGone.OnValueChanged += OnGoneChanged;
        ApplyGone(netGone.Value); // players who join late

        // Clients only receive the position from NetworkTransform; the AI runs on the server (host)
        if (!IsServer)
        {
            agent.enabled = false;
            return;
        }

        if (agent.stoppingDistance < 0.2f) agent.stoppingDistance = 0.2f;
        defaultStoppingDistance = agent.stoppingDistance;
        agent.speed = walkSpeed;

        if (exitPoint == null)
            Debug.LogWarning("MotherAI: no Exit Point assigned. After she takes the notebook she will go to her first route point.");

        if (route.Count == 0 || route[0].point == null)
        {
            Debug.LogWarning("MotherAI: the route is empty or the first point is missing!");
            return;
        }

        // Start standing at the first point of the route
        if (!agent.Warp(route[0].point.position))
            Debug.LogWarning("MotherAI: could not place the Mother on the NavMesh. Did you bake the NavMesh?");

        // >>> NEW (item 7): check the NavMesh and the points now, so the Console names the problem instead of guessing
        ValidateRoute();

        currentIndex = 0;
        EnterWaiting();
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        netGone.OnValueChanged -= OnGoneChanged;
        base.OnNetworkDespawn();
    }

    private void OnGoneChanged(bool oldVal, bool newVal)
    {
        ApplyGone(newVal);
    }

    // Every machine: she is hidden while she is outside (what was hidden before stays hidden)
    private void ApplyGone(bool gone)
    {
        for (int i = 0; i < renderers.Length; i++)
            if (renderers[i] != null) renderers[i].enabled = !gone && rendererWasOn[i];

        for (int i = 0; i < colliders.Length; i++)
            if (colliders[i] != null) colliders[i].enabled = !gone && colliderWasOn[i];
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned || route.Count == 0) return;

        CheckNewDay(); // >>> NEW

        if (bookIgnoreTimer > 0f) bookIgnoreTimer -= Time.deltaTime;

        switch (state)
        {
            case MotherState.Waiting:         UpdateWaiting();         break;
            case MotherState.Moving:          UpdateMoving();          break;
            case MotherState.Alerted:         UpdateAlerted();         break;
            case MotherState.Grabbing:        UpdateGrabbing();        break;
            case MotherState.PickingUp:       UpdatePickingUp();       break;
            case MotherState.Carrying:        UpdateCarrying();        break;
            case MotherState.Throwing:        UpdateThrowing();        break;
            case MotherState.AfterCatch:      UpdateAfterCatch();      break;
            case MotherState.Investigating:   UpdateInvestigating();   break;
            case MotherState.LookingAround:   UpdateLookingAround();   break;
            case MotherState.TakingBook:      UpdateTakingBook();      break;
            case MotherState.LeavingWithBook: UpdateLeavingWithBook(); break;
            case MotherState.Away:            UpdateAway();            break;
            case MotherState.TakingMagazine:  UpdateTakingMagazine();  break;
            case MotherState.ReadingMagazine: UpdateReadingMagazine(); break;
        }
    }

    #region New day (the day starts again)

    // >>> NEW: when the day starts again, she starts it again too
    private void CheckNewDay()
    {
        TaskManager tm = TaskManager.Instance;
        if (tm == null) return;

        DayResult result = tm.Result;
        bool restarted = lastDayResult != DayResult.None && result == DayResult.None;
        lastDayResult = result;

        if (restarted) ServerResetForNewDay();
    }

    /// <summary>
    /// SERVER. The day starts again: she forgets the toy she was chasing or carrying (the toys free themselves, see
    /// MotherCatchHandler), the notebook and the magazine, comes back from outside, and goes back to the first point of
    /// her route like at the start of the game.
    /// </summary>
    public void ServerResetForNewDay()
    {
        if (!IsServer || !IsSpawned || route.Count == 0) return;

        alertTarget = null;
        grabTarget = null;
        carryWindow = null;

        bookTarget = null;
        takenBook = null;
        magazineTarget = null;
        takenMagazine = null;
        bookIgnoreTimer = 0f;

        stallTimer = 0f;
        legTimer = 0f;

        netGone.Value = false; // back in the house (if she was outside with the notebook)

        agent.stoppingDistance = defaultStoppingDistance;
        agent.speed = walkSpeed;

        currentIndex = 0;
        if (route[0].point != null) agent.Warp(route[0].point.position);

        EnterWaiting();
        Debug.Log("MotherAI: the day starts again, she goes back to the start of her route");
    }

    #endregion

    #region Movement safety (item 7)

    // >>> NEW (item 7): at the start, tells you in the Console if she is off the NavMesh, or if a route point (or the exit)
    // is not on the NavMesh or can't be reached from where she starts (another island: another floor, a Not Walkable
    // volume in the way, a door that is too narrow). Nothing is assumed: the NavMesh itself is asked.
    private void ValidateRoute()
    {
        if (!agent.isOnNavMesh)
        {
            Debug.LogError("MotherAI check: the Mother is NOT on the NavMesh, so she can't move. Bake the NavMesh of THIS scene and put her start point on it.", this);
            return;
        }

        NavMeshPath path = new NavMeshPath();

        for (int i = 0; i < route.Count; i++)
            CheckPointReachable(route[i].point, $"route point {i} '{route[i].label}'", path);

        if (exitPoint != null) CheckPointReachable(exitPoint, "the Exit Point", path);
    }

    private void CheckPointReachable(Transform point, string what, NavMeshPath path)
    {
        if (point == null)
        {
            Debug.LogWarning($"MotherAI check: {what} has no Transform assigned.", this);
            return;
        }

        if (!NavMesh.SamplePosition(point.position, out NavMeshHit hit, 1f, NavMesh.AllAreas))
        {
            Debug.LogWarning($"MotherAI check: {what} is NOT on the NavMesh (nothing within 1 m). She can't walk there.", this);
            return;
        }

        if (!agent.CalculatePath(hit.position, path) || path.status != NavMeshPathStatus.PathComplete)
            Debug.LogWarning($"MotherAI check: {what} can't be fully reached from her start (path: {path.status}). " +
                             "It is on another NavMesh island.", this);
    }

    private void ResetStall()
    {
        stallTimer = 0f;
        legTimer = 0f;
    }

    // True when she should be walking but does not move for "Stall Seconds" (the point can't be reached, or she is blocked)
    private bool AgentStalled()
    {
        if (!agent.enabled || agent.isStopped || agent.pathPending)
        {
            stallTimer = 0f;
            return false;
        }

        bool noPath = !agent.isOnNavMesh || !agent.hasPath || agent.pathStatus == NavMeshPathStatus.PathInvalid;
        bool notMoving = agent.velocity.sqrMagnitude < 0.0025f;

        if (noPath || notMoving) stallTimer += Time.deltaTime;
        else stallTimer = 0f;

        return stallTimer >= stallSeconds;
    }

    private string StallReason()
    {
        if (!agent.isOnNavMesh) return "she is NOT on the NavMesh";
        if (agent.pathStatus == NavMeshPathStatus.PathInvalid) return "there is no path to the point (it is not on the NavMesh)";
        if (agent.pathStatus == NavMeshPathStatus.PathPartial) return "the path is PARTIAL: the point is on another NavMesh island (another floor, or a Not Walkable volume is in the way)";
        return "something blocks her (a door that is too narrow for the agent radius, or the speed is 0)";
    }

    #endregion

    #region State: Waiting

    private void EnterWaiting()
    {
        state = MotherState.Waiting;
        agent.isStopped = true;
        agent.ResetPath();

        PatrolPoint p = route[currentIndex];
        waitTimer = Random.Range(p.minWaitTime, Mathf.Max(p.minWaitTime, p.maxWaitTime));
    }

    private void UpdateWaiting()
    {
        if (CheckForExposedPlayer()) return;
        if (CheckForNotebook()) return;

        PatrolPoint p = route[currentIndex];

        // Turn to face the direction set by the point
        if (p.faceWaypointDirection && p.point != null)
            RotateTowardsDirection(p.point.forward);

        waitTimer -= Time.deltaTime;
        if (waitTimer <= 0f)
        {
            currentIndex = (currentIndex + 1) % route.Count; // Next point (loops back to the first)
            EnterMoving();
        }
    }

    #endregion

    #region State: Moving

    private void EnterMoving()
    {
        state = MotherState.Moving;
        ResetStall();

        // Skip points that have no Transform assigned
        for (int i = 0; i < route.Count; i++)
        {
            if (route[currentIndex].point != null) break;
            Debug.LogWarning($"MotherAI: point '{route[currentIndex].label}' has no Transform assigned, skipping it.");
            currentIndex = (currentIndex + 1) % route.Count;
        }

        if (route[currentIndex].point == null)
        {
            EnterWaiting();
            return;
        }

        agent.isStopped = false;
        agent.stoppingDistance = defaultStoppingDistance;
        agent.speed = walkSpeed;
        agent.SetDestination(route[currentIndex].point.position);
    }

    private void UpdateMoving()
    {
        if (CheckForExposedPlayer()) return;
        if (CheckForNotebook()) return;

        if (HasArrived())
        {
            EnterWaiting();
            return;
        }

        // >>> CHANGED (item 7): before, she waited here forever when the point could not be reached.
        // Now she gives up on that point and goes on to the next one, and the Console says which point and why.
        legTimer += Time.deltaTime;
        bool stalled = AgentStalled();
        if (stalled || legTimer >= moveLegTimeout)
        {
            Debug.LogWarning($"MotherAI: she could not reach the route point '{route[currentIndex].label}' " +
                             $"({(stalled ? StallReason() : "the walk took too long")}). She goes on to the next point.", this);

            currentIndex = (currentIndex + 1) % route.Count;
            EnterMoving();
        }
    }

    #endregion

    #region State: Investigating / LookingAround (she heard an attention noise)

    /// <summary>
    /// SERVER. A noise that she must check (called by BroadcastAttentionNoise).
    /// She only reacts while she is on her route (Waiting / Moving). If she is busy (she saw a toy, she carries one,
    /// she already goes to a noise, she is outside) the noise is ignored.
    /// </summary>
    public void ServerHearNoise(Vector3 position)
    {
        if (!IsServer || !IsSpawned || route.Count == 0) return;
        if (!reactToNoise) return;
        if (state != MotherState.Waiting && state != MotherState.Moving) return;

        if (CheckForNotebook()) return;
        EnterInvestigating(position);
    }

    private void EnterInvestigating(Vector3 position)
    {
        state = MotherState.Investigating;
        investigateTimer = 0f;
        ResetStall();

        agent.isStopped = false;
        agent.speed = investigateSpeed;
        SetDestinationNear(position);

        Debug.Log($"MotherAI: heard a noise, going to {position}");
    }

    private void UpdateInvestigating()
    {
        // She still sees: a toy that is not playing dead is caught (the same as on her route)
        if (CheckForExposedPlayer()) return;
        if (CheckForNotebook()) return;

        investigateTimer += Time.deltaTime;

        // >>> CHANGED (item 7): she also stops walking when she can't get any closer to the noise
        if (HasArrived() || investigateTimer >= investigateTimeout || AgentStalled())
            EnterLookingAround();
    }

    private void EnterLookingAround()
    {
        state = MotherState.LookingAround;
        agent.isStopped = true;
        agent.ResetPath();

        lookTimer = investigateLookTime;
        PickLookYaw();
    }

    private void PickLookYaw()
    {
        lookYaw = transform.eulerAngles.y + Random.Range(-lookAngle, lookAngle);
    }

    private void UpdateLookingAround()
    {
        if (CheckForExposedPlayer()) return;
        if (CheckForNotebook()) return;

        // Turn left and right
        Quaternion goal = Quaternion.Euler(0f, lookYaw, 0f);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, goal, lookTurnSpeed * Time.deltaTime);
        if (Quaternion.Angle(transform.rotation, goal) < 3f) PickLookYaw();

        lookTimer -= Time.deltaTime;
        if (lookTimer <= 0f)
            EnterMoving(); // back to her route
    }

    #endregion

    #region States: TakingBook / LeavingWithBook / Away (the notebook on the table)

    // Does she see the notebook that was put on the table? (checked a few times per second)
    private bool CheckForNotebook()
    {
        if (CheckForMagazine()) return true;

        bookCheckTimer -= Time.deltaTime;
        if (bookCheckTimer > 0f) return false;
        bookCheckTimer = visionCheckInterval;

        if (bookIgnoreTimer > 0f) return false;
        if (string.IsNullOrEmpty(notebookItemId)) return false;

        // The notebook she took stays "delivered" (hidden) until the day starts again: then she can take it again
        if (takenBook != null)
        {
            if (takenBook.IsDelivered) return false;
            takenBook = null;
        }

        string wanted = notebookItemId.Trim();
        foreach (TaskItem item in TaskItem.All)
        {
            if (item == null || !item.IsSpawned) continue;
            if (!string.Equals(item.ItemId, wanted, System.StringComparison.OrdinalIgnoreCase)) continue;
            if (!item.IsDelivered) continue; // only after it was put on the table

            if (!CanNoticeNotebook(item)) continue;

            EnterTakingBook(item);
            return true;
        }
        return false;
    }

    // >>> NEW (item 6): close to it she notices the notebook without looking straight at it. Farther away she must see it,
    // and the notebook's own collider no longer blocks the view (before, a collider of the notebook on a layer of the
    // Obstacle Mask could hide it from her).
    private bool CanNoticeNotebook(TaskItem book)
    {
        Vector3 flat = book.transform.position - transform.position;
        flat.y = 0f;
        if (Mathf.Abs(book.transform.position.y - transform.position.y) > maxHeightDifference) return false;
        if (flat.magnitude <= notebookSenseRadius) return true;

        // The point is a little above the notebook, so the table itself does not block the view
        return CanSeePoint(book.transform.position + Vector3.up * 0.15f, notebookNoticeDistance, book.transform);
    }

    private void EnterTakingBook(TaskItem book)
    {
        bookTarget = book;
        state = MotherState.TakingBook;
        ResetStall();

        agent.isStopped = false;
        agent.speed = investigateSpeed;
        agent.stoppingDistance = Mathf.Min(defaultStoppingDistance, Mathf.Max(0.05f, takeDistance * 0.5f));
        SetDestinationNear(book.transform.position);

        Debug.Log("MotherAI: she noticed the notebook");
    }

    private void UpdateTakingBook()
    {
        // She still sees the toys on her way to the notebook
        if (CheckForExposedPlayer()) return;

        if (bookTarget == null || !bookTarget.IsSpawned)
        {
            bookTarget = null;
            EnterMoving();
            return;
        }

        Vector3 flat = bookTarget.transform.position - transform.position;
        flat.y = 0f;

        if (flat.magnitude <= takeDistance)
        {
            TakeBook();
            return;
        }

        legTimer += Time.deltaTime;
        if (HasArrived() || AgentStalled() || legTimer >= moveLegTimeout)
        {
            if (flat.magnitude <= takeDistance * 2.5f)
            {
                TakeBook();
            }
            else
            {
                Debug.LogWarning($"MotherAI: she could not get to the notebook ({StallReason()}). She ignores it for 10 seconds.", this);
                bookTarget = null;
                bookIgnoreTimer = 10f;
                EnterMoving();
            }
        }
    }

    private void TakeBook()
    {
        takenBook = bookTarget;
        bookTarget = null;

        Debug.Log("MotherAI: she took the notebook");

        if (!string.IsNullOrEmpty(stepIdWhenTaken) && TaskManager.Instance != null && TaskManager.Instance.HasStep(stepIdWhenTaken))
            TaskManager.Instance.ServerAddProgress(stepIdWhenTaken, 1);

        EnterLeavingWithBook();
    }

    private void EnterLeavingWithBook()
    {
        state = MotherState.LeavingWithBook;
        leaveTimer = 0f;
        ResetStall();

        agent.isStopped = false;
        agent.stoppingDistance = defaultStoppingDistance;
        agent.speed = leaveSpeed;

        Vector3 exit = exitPoint != null ? exitPoint.position : route[0].point.position;
        SetDestinationNear(exit);
    }

    private void UpdateLeavingWithBook()
    {
        // The notebook is in her hands (it follows her). She ignores the toys now
        if (takenBook != null)
            takenBook.transform.SetPositionAndRotation(HoldPoint.position, HoldPoint.rotation);

        leaveTimer += Time.deltaTime;

        // >>> CHANGED (item 7): she goes out also when she can't get any closer to the exit (before, she stood at the
        // end of the path for the whole Leave Timeout)
        bool stalled = AgentStalled();
        if (HasArrived() || stalled || leaveTimer >= leaveTimeout)
        {
            if (stalled)
                Debug.LogWarning($"MotherAI: she could not walk all the way to the Exit Point ({StallReason()}). She goes out from here.", this);

            EnterAway();
        }
    }

    private void EnterAway()
    {
        state = MotherState.Away;
        awayTimer = awayTime;

        agent.isStopped = true;
        agent.ResetPath();

        // The notebook goes out with her, and she disappears
        if (takenBook != null) takenBook.ServerHide();
        netGone.Value = true;

        Debug.Log($"MotherAI: she went out with the notebook, she comes back in {awayTime} seconds");
    }

    private void UpdateAway()
    {
        awayTimer -= Time.deltaTime;
        if (awayTimer > 0f) return;

        // She is back: she shows up at the door and goes on with her route
        netGone.Value = false;
        Debug.Log("MotherAI: she is back");
        EnterMoving();
    }

    #endregion

    #region States: TakingMagazine / ReadingMagazine (the magazine on the living room table, Day 3)

    // Does she see the magazine that was put on the table? (checked a few times per second)
    private bool CheckForMagazine()
    {
        magazineCheckTimer -= Time.deltaTime;
        if (magazineCheckTimer > 0f) return false;
        magazineCheckTimer = visionCheckInterval;

        if (bookIgnoreTimer > 0f) return false;
        if (string.IsNullOrEmpty(magazineItemId)) return false;

        // The magazine she already read stays "delivered" until the day starts again: then she can take it again
        if (takenMagazine != null)
        {
            if (takenMagazine.IsDelivered) return false;
            takenMagazine = null;
        }

        string wanted = magazineItemId.Trim();
        foreach (TaskItem item in TaskItem.All)
        {
            if (item == null || !item.IsSpawned) continue;
            if (!string.Equals(item.ItemId, wanted, System.StringComparison.OrdinalIgnoreCase)) continue;
            if (!item.IsDelivered) continue; // only after it was put on the table

            if (!CanNoticeNotebook(item)) continue; // the same notice rules as the notebook

            EnterTakingMagazine(item);
            return true;
        }
        return false;
    }

    private void EnterTakingMagazine(TaskItem magazine)
    {
        magazineTarget = magazine;
        state = MotherState.TakingMagazine;
        ResetStall();

        agent.isStopped = false;
        agent.speed = investigateSpeed;
        SetDestinationNear(magazine.transform.position);

        Debug.Log("MotherAI: she noticed the magazine");
    }

    private void UpdateTakingMagazine()
    {
        // She still sees the toys on her way to the magazine
        if (CheckForExposedPlayer()) return;

        if (magazineTarget == null || !magazineTarget.IsSpawned)
        {
            magazineTarget = null;
            EnterMoving();
            return;
        }

        Vector3 flat = magazineTarget.transform.position - transform.position;
        flat.y = 0f;

        if (flat.magnitude <= takeDistance)
        {
            PickUpMagazine();
            return;
        }

        // She can't get closer: she takes it if she is near enough, otherwise she gives up for a while
        if (AgentStalled())
        {
            if (flat.magnitude <= takeDistance * 2.5f)
            {
                PickUpMagazine();
            }
            else
            {
                Debug.LogWarning($"MotherAI: she could not get to the magazine ({StallReason()}). She ignores it for 10 seconds.", this);
                magazineTarget = null;
                bookIgnoreTimer = 10f;
                EnterMoving();
            }
        }
    }

    // She picks it up: it follows her hands from now on
    private void PickUpMagazine()
    {
        takenMagazine = magazineTarget;
        magazineTarget = null;

        magazineHomePosition = takenMagazine.transform.position;
        magazineHomeRotation = takenMagazine.transform.rotation;

        Debug.Log("MotherAI: she picked up the magazine");

        if (!string.IsNullOrEmpty(magazineStepIdWhenTaken) && TaskManager.Instance != null && TaskManager.Instance.HasStep(magazineStepIdWhenTaken))
            TaskManager.Instance.ServerAddProgress(magazineStepIdWhenTaken, 1);

        state = MotherState.ReadingMagazine;
        readTimer = readSeconds;
        agent.isStopped = true;
        agent.ResetPath();
    }

    private void UpdateReadingMagazine()
    {
        // The magazine is in her hands (it follows her). She is busy reading and ignores the toys
        if (takenMagazine != null)
            takenMagazine.transform.SetPositionAndRotation(HoldPoint.position, HoldPoint.rotation);

        readTimer -= Time.deltaTime;
        if (readTimer > 0f) return;

        FinishReadingMagazine();
    }

    private void FinishReadingMagazine()
    {
        if (takenMagazine != null)
        {
            if (takeMagazineAway) takenMagazine.ServerHide();   // she takes it with her
            else takenMagazine.transform.SetPositionAndRotation(magazineHomePosition, magazineHomeRotation); // she puts it back
        }

        Debug.Log("MotherAI: she finished reading the magazine");
        EnterMoving(); // back to her route
    }

    #endregion

    #region State: Alerted (she saw a toy that is not playing dead)

    private void EnterAlerted(Player target)
    {
        stateBeforeInterrupt = state;
        state = MotherState.Alerted;
        alertTarget = target;
        alertTimer = 0f;
        agent.isStopped = true;
        agent.velocity = Vector3.zero; // stop dead, no sliding towards the toy
    }

    private void UpdateAlerted()
    {
        // Target left / disappeared / played dead in time -> go back to what she was doing
        if (alertTarget == null || !IsExposed(alertTarget) || !CanSee(alertTarget.transform))
        {
            ResumePreviousState();
            return;
        }

        // Look at the toy
        RotateTowardsDirection(alertTarget.transform.position - transform.position);

        alertTimer += Time.deltaTime;
        if (alertTimer >= reactionTime)
        {
            // Too late! The Mother runs to grab the toy.
            // The toy is NOT frozen yet: it is caught only when she really reaches it (see UpdateGrabbing).
            grabTarget = alertTarget;
            alertTarget = null;
            EnterGrabbing();
        }
    }

    private void ResumePreviousState()
    {
        alertTarget = null;
        state = stateBeforeInterrupt;

        // Waiting and LookingAround keep their remaining timer; the others continue to the same destination
        agent.isStopped = (state == MotherState.Waiting || state == MotherState.LookingAround);
        stallTimer = 0f; // she was standing still on purpose
    }

    #endregion

    #region State: Grabbing (running to the caught toy)

    // She could NOT pick the toy up (too far / no path): the toy escapes, it is free again
    private void ReleaseToy(Player toy)
    {
        if (toy == null) return;

        MotherCatchHandler handler = toy.GetComponent<MotherCatchHandler>();
        if (handler != null) handler.ServerRelease();
        else toy.ServerCatchByMother();
    }

    // She already HOLDS the toy: it is always thrown out of a window, nothing frees it.
    // If she cannot walk to the window, the toy is thrown out of the nearest window anyway.
    private void ThrowAnyway(Player toy)
    {
        if (toy == null) return;

        ThrowWindow best = carryWindow;
        if (best == null)
        {
            float bestDistance = float.MaxValue;
            foreach (ThrowWindow w in windows)
            {
                if (w == null) continue;
                float d = Vector3.Distance(w.ThrowPosition, toy.transform.position);
                if (d < bestDistance) { bestDistance = d; best = w; }
            }
        }

        if (best != null) toy.ServerThrowOutside(best.ThrowPosition);
        else toy.ServerCatchByMother();
    }

    // How close she must get before bending down: never closer than her own body (scaled radius), so she doesn't push the toy
    private float GrabRange()
    {
        float bodyRadius = agent.radius * Mathf.Max(transform.lossyScale.x, transform.lossyScale.z);
        return Mathf.Max(grabDistance, bodyRadius + 0.5f);
    }

    private void EnterGrabbing()
    {
        state = MotherState.Grabbing;
        grabTimer = 0f;
        ResetStall();
        agent.stoppingDistance = Mathf.Max(0.05f, GrabRange() - 0.3f);
        repathTimer = 0f;
        agent.isStopped = false;
        agent.speed = grabSpeed;
        SetDestinationNear(grabTarget.transform.position);
    }

    private void UpdateGrabbing()
    {
        if (grabTarget == null)
        {
            EnterAfterCatch();
            return;
        }

        grabTimer += Time.deltaTime;

        // The toy is not a valid target any more (it was thrown out, or it died): she gives up
        if (grabTarget.IsThrownOutside() || grabTarget.IsDeadSpectator())
        {
            ReleaseToy(grabTarget);
            grabTarget = null;
            EnterAfterCatch();
            return;
        }

        // Close enough (flat distance, ignoring height)?
        Vector3 flat = grabTarget.transform.position - transform.position;
        flat.y = 0f;
        if (flat.magnitude <= GrabRange() &&
            Mathf.Abs(grabTarget.transform.position.y - (transform.position.y - agent.baseOffset * transform.lossyScale.y)) <= maxHeightDifference)
        {
            grabTarget.ServerSetCaught(); // she reached it: NOW the toy is caught (frozen)
            BeginPickUp();
            return;
        }

        // Couldn't reach the toy: throw it out anyway (without the window trip) so the game never gets stuck
        if (grabTimer >= grabTimeout)
        {
            ReleaseToy(grabTarget);
            grabTarget = null;
            EnterAfterCatch();
            return;
        }

        // Update the destination now and then (the toy might have been pushed)
        repathTimer -= Time.deltaTime;
        if (repathTimer <= 0f)
        {
            repathTimer = 0.25f;
            SetDestinationNear(grabTarget.transform.position);
        }
    }

    #endregion

    #region State: PickingUp (she bends down and picks the toy up)

    // NEW: she stops next to the frozen toy for "Pick Up Duration" seconds (the pick-up animation), then carries it
    private void BeginPickUp()
    {
        if (pickUpDuration <= 0f)
        {
            StartCarrying();
            return;
        }

        state = MotherState.PickingUp;
        pickUpTimer = pickUpDuration;
        agent.isStopped = true;
        agent.ResetPath();
        agent.velocity = Vector3.zero;
    }

    private void UpdatePickingUp()
    {
        if (grabTarget == null)
        {
            EnterAfterCatch();
            return;
        }

        RotateTowardsDirection(grabTarget.transform.position - transform.position);

        pickUpTimer -= Time.deltaTime;
        if (pickUpTimer <= 0f) StartCarrying();
    }

    #endregion

    #region State: Carrying (walking to the nearest window)

    private void StartCarrying()
    {
        carryWindow = FindNearestWindow();
        if (carryWindow == null)
        {
            Debug.LogWarning("MotherAI: no reachable window found. Add windows to the list and check the NavMesh.");
            ReleaseToy(grabTarget);
            grabTarget = null;
            EnterAfterCatch();
            return;
        }

        grabTarget.ServerPickUp(NetworkObject);

        state = MotherState.Carrying;
        carryTimer = 0f;
        ResetStall();
        agent.stoppingDistance = defaultStoppingDistance;
        agent.isStopped = false;
        agent.speed = carrySpeed;
        SetDestinationNear(carryWindow.StandPosition);
    }

    private void UpdateCarrying()
    {
        if (grabTarget == null || carryWindow == null)
        {
            if (grabTarget != null) ThrowAnyway(grabTarget);
            grabTarget = null;
            carryWindow = null;
            EnterAfterCatch();
            return;
        }

        carryTimer += Time.deltaTime;
        if (!HasArrived() && (AgentStalled() || carryTimer >= moveLegTimeout))
        {
            // >>> CHANGED: the message also shows the state of the agent, so you can see WHY she could not arrive
            Debug.LogWarning("MotherAI: carrying path blocked; completing the catch to avoid leaving the player frozen. " +
                             $"(hasPath {agent.hasPath}, remaining {agent.remainingDistance:0.00} m, path {agent.pathStatus}, stopping distance {agent.stoppingDistance:0.00})", this);
            ThrowAnyway(grabTarget);
            grabTarget = null;
            carryWindow = null;
            EnterAfterCatch();
            return;
        }

        if (HasArrived())
        {
            state = MotherState.Throwing;
            agent.isStopped = true;
            throwTimer = throwDuration;
        }
    }

    #endregion

    #region State: Throwing

    private void UpdateThrowing()
    {
        if (carryWindow != null)
            RotateTowardsDirection(carryWindow.StandForward);

        throwTimer -= Time.deltaTime;
        if (throwTimer > 0f) return;

        if (carryWindow != null)
            carryWindow.PlayThrowEffects();

        if (grabTarget != null && carryWindow != null)
            grabTarget.ServerThrowOutside(carryWindow.ThrowPosition);

        grabTarget = null;
        carryWindow = null;
        EnterAfterCatch();
    }

    #endregion

    #region State: AfterCatch

    private void EnterAfterCatch()
    {
        state = MotherState.AfterCatch;
        agent.isStopped = true;
        afterCatchTimer = afterCatchPause;
    }

    private void UpdateAfterCatch()
    {
        afterCatchTimer -= Time.deltaTime;
        if (afterCatchTimer <= 0f)
            EnterMoving(); // Go back to the route (towards the point she was heading to / standing at)
    }

    #endregion

    #region Helpers

    // >>> FIXED: "arrived" = she stands close to the destination she was sent to (flat distance).
    // The old test needed agent.hasPath, but Unity DROPS the path the moment the agent arrives, so hasPath is false at
    // the destination and she never "arrived": at the window she waited until the stall timer gave up, and the toy was
    // released there instead of being thrown out. This test does not depend on hasPath.
    // A destination she can't really reach (PathPartial) is still far from her, so it does not count as arrived.
    private bool HasArrived()
    {
        if (!agent.enabled || !agent.isOnNavMesh || agent.pathPending) return false;

        Vector3 destination = agent.destination;
        if (float.IsInfinity(destination.x) || float.IsInfinity(destination.y) || float.IsInfinity(destination.z))
            return false; // there is no destination (the path was reset, or there was no NavMesh near the target)

        Vector3 flat = destination - transform.position;
        flat.y = 0f;
        return flat.magnitude <= agent.stoppingDistance + 0.3f;
    }

    private void SetDestinationNear(Vector3 position)
    {
        if (!agent.enabled || !agent.isOnNavMesh) return;
        NavMeshQueryFilter filter = new NavMeshQueryFilter
        {
            agentTypeID = agent.agentTypeID,
            areaMask = agent.areaMask
        };
        // The Mother's root can sit far above the floor (Base Offset x scale), so we do NOT use her height.
        // 1) sample at the target's real position (floor under the toy), 2) fall back to her own height.
        if (NavMesh.SamplePosition(position, out NavMeshHit hit, 4f, filter) ||
            NavMesh.SamplePosition(new Vector3(position.x, transform.position.y, position.z), out hit, 4f, filter))
            agent.SetDestination(hit.position);
        else
        {
            agent.ResetPath();
            Debug.LogWarning("MotherAI: no NavMesh near destination " + position, this);
        }
    }

    // The nearest window by REAL walking distance on the NavMesh (not straight-line distance)
    private ThrowWindow FindNearestWindow()
    {
        ThrowWindow best = null;
        float bestLength = float.MaxValue;
        NavMeshPath path = new NavMeshPath();

        foreach (ThrowWindow w in windows)
        {
            if (w == null || !w.IsAvailable) continue;
            if (!NavMesh.SamplePosition(w.StandPosition, out NavMeshHit hit, 2f, NavMesh.AllAreas)) continue;
            if (!agent.CalculatePath(hit.position, path)) continue;
            if (path.status != NavMeshPathStatus.PathComplete) continue;

            float length = PathLength(path);
            if (length < bestLength)
            {
                bestLength = length;
                best = w;
            }
        }
        return best;
    }

    private float PathLength(NavMeshPath path)
    {
        float length = 0f;
        Vector3[] corners = path.corners;
        for (int i = 1; i < corners.Length; i++)
            length += Vector3.Distance(corners[i - 1], corners[i]);
        return length;
    }

    // Checks every few moments (not every frame) if she can see a toy that must hide
    private bool CheckForExposedPlayer()
    {
        visionTimer -= Time.deltaTime;
        if (visionTimer > 0f) return false;
        visionTimer = visionCheckInterval;

        foreach (Player p in FindObjectsByType<Player>(FindObjectsSortMode.None))
        {
            if (!IsExposed(p)) continue;

            if (CanSee(p.transform))
            {
                EnterAlerted(p);
                return true;
            }
        }
        return false;
    }

    // A toy is "exposed" if it is active in the game and NOT playing dead
    private bool IsExposed(Player p)
    {
        return !p.IsPlayingDead() && !p.IsThrownOutside() && !p.IsDeadSpectator() && !p.IsCaught();
    }

    private Vector3 EyePosition => eyes != null ? eyes.position : transform.position + Vector3.up * 1f;

    private bool CanSee(Transform target)
    {
        return CanSeePoint(target.position, viewDistance);
    }

    // Can she see this point? Distance, angle (in front of her), and nothing in between (walls, furniture).
    // >>> CHANGED (item 6): "ignoreRoot" = an object whose own colliders do not count as "in the way" (the notebook)
    private bool CanSeePoint(Vector3 targetPos, float maxDistance, Transform ignoreRoot = null)
    {
        Vector3 eye = EyePosition;
        Vector3 toTarget = targetPos - eye;

        // 1. Distance
        if (toTarget.magnitude > maxDistance) return false;

        // 2. Angle (flat, ignoring height)
        Vector3 flatForward = transform.forward; flatForward.y = 0f;
        Vector3 flatToTarget = toTarget; flatToTarget.y = 0f;
        if (Vector3.Angle(flatForward, flatToTarget) > viewAngle * 0.5f) return false;

        // 3. Nothing blocking the view (walls, furniture)
        if (Physics.Linecast(eye, targetPos, out RaycastHit hit, obstacleMask))
        {
            if (ignoreRoot == null || !hit.collider.transform.IsChildOf(ignoreRoot)) return false;
        }

        return true;
    }

    private void RotateTowardsDirection(Vector3 dir)
    {
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.001f) return;

        Quaternion targetRot = Quaternion.LookRotation(dir.normalized, Vector3.up);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRot, turnSpeed * Time.deltaTime);
    }

    #endregion

    #region Gizmos (visible in the Scene view when the Mother is selected)

    private void OnDrawGizmosSelected()
    {
        // Route
        Gizmos.color = Color.cyan;
        for (int i = 0; i < route.Count; i++)
        {
            if (route[i].point == null) continue;
            Gizmos.DrawWireSphere(route[i].point.position, 0.25f);

            int next = (i + 1) % route.Count;
            if (route.Count > 1 && route[next].point != null)
                Gizmos.DrawLine(route[i].point.position, route[next].point.position);
        }

        // Vision cone
        Vector3 eye = EyePosition;
        Gizmos.color = Color.yellow;
        Vector3 left = Quaternion.Euler(0f, -viewAngle * 0.5f, 0f) * transform.forward;
        Vector3 right = Quaternion.Euler(0f, viewAngle * 0.5f, 0f) * transform.forward;
        Gizmos.DrawLine(eye, eye + left * viewDistance);
        Gizmos.DrawLine(eye, eye + right * viewDistance);

        // How close she must be to notice the notebook (orange), and the close range where she always notices it (red)
        Gizmos.color = new Color(1f, 0.5f, 0f);
        Gizmos.DrawWireSphere(transform.position, notebookNoticeDistance);
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, notebookSenseRadius);

        // The door she goes out of (red)
        if (exitPoint != null)
        {
            Gizmos.color = Color.red;
            Gizmos.DrawWireSphere(exitPoint.position, 0.4f);
            Gizmos.DrawLine(transform.position, exitPoint.position);
        }
    }

    #endregion
}