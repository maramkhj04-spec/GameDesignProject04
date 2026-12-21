using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Cat NPC - FSM (server-authoritative). GDD 5.3: detects toys by SOUND and SIGHT and chases them.
///
///   Patrol       : walks to the next patrol point (or a random point if the list is empty)
///   LookAround   : at a point she turns left and right for a while      (random rest action)
///   Stand        : at a point she just stands for a while               (random rest action)
///   Sleep        : at a point she sleeps. She does NOT see or hear, only a toy VERY close wakes her
///   Waking       : just woke up. She looks at what woke her and does NOT attack yet
///   Investigate  : heard a noise -> goes to where it came from and looks around
///   Chase        : saw a toy -> runs after it. She gets tired after "Max Chase Time" and gives up
///   Attack       : close enough -> short wind-up, then ONE hit (PlayerHealth). The toy falls down for a moment
///   Recover      : short pause after the hit, then she WALKS AWAY and leaves that toy alone for a while
///   Search       : lost the toy -> goes to the last place it was seen, looks around, then back to Patrol
///   ChaseBall    : a ThrowableBall is moving near her -> she runs after it until it stops
///   PlayWithBall : the ball stopped -> she stays with it for a while, then goes back to Patrol
///
/// She never pushes a toy: her colliders are made triggers when the game starts ("Cat Does Not Push Toys"),
/// and she stops a little before the toy ("Chase Stop Distance"). The hit is only health + the knockdown.
///
/// To keep her out of a room (the girl's room), block the doorway with a NavMesh Modifier Volume (Not Walkable)
/// and put her Patrol Points in the corridor only.
///
/// Prefab setup:
///   NetworkObject
///   NetworkTransform   (Authority Mode = Server)
///   NavMeshAgent       (the NavMesh must be baked)
///   CatAI (this script)
///   Tag = "Cat"        (BunnyHearing uses this tag for the camera shake)
///   Optional: AudioSource for the alert / attack sounds
/// Add the prefab to the NetworkManager's Network Prefabs List (or place it in the scene as a NetworkObject like the Mother).
///
/// Noise: Player.EmitSoundRadius calls CatAI.BroadcastNoise on the server (clients send it with an RPC).
/// Ball: ThrowableBall registers itself in ThrowableBall.All, the cat checks it a few times per second.
/// </summary>
[RequireComponent(typeof(NavMeshAgent))]
public class CatAI : NetworkBehaviour
{
    public enum CatState
    {
        Patrol, LookAround, Stand, Sleep, Waking,
        Investigate, Chase, Attack, Recover, Search,
        ChaseBall, PlayWithBall
    }

    // Every spawned cat (Player uses this to deliver noises)
    public static readonly List<CatAI> All = new List<CatAI>();

    /// <summary>SERVER only: every cat within range hears a noise made at this position.</summary>
    public static void BroadcastNoise(Vector3 position, float radius)
    {
        for (int i = 0; i < All.Count; i++)
        {
            CatAI cat = All[i];
            if (cat == null || !cat.IsServer || !cat.IsSpawned) continue;
            if (Vector3.Distance(cat.transform.position, position) <= radius * cat.hearingMultiplier)
                cat.HearNoise(position);
        }
    }

    [Header("Patrol")]
    [Tooltip("Empty objects in the scene (NOT children of the cat). Leave empty to wander randomly around the start position")]
    [SerializeField] private List<Transform> patrolPoints = new List<Transform>();
    [SerializeField] private float wanderRadius = 10f;
    [SerializeField] private float walkSpeed = 2.5f;
    [SerializeField] private float turnSpeed = 240f;

    [Header("At a patrol point: what she does (chance weights)")]
    [Tooltip("Higher weight = she picks it more often. 0 = never")]
    [SerializeField] private float lookAroundWeight = 1f;
    [SerializeField] private float standWeight = 1f;
    [SerializeField] private float sleepWeight = 1f;
    [Tooltip("Min / Max seconds")]
    [SerializeField] private Vector2 lookAroundTime = new Vector2(2f, 4f);
    [SerializeField] private Vector2 standTime = new Vector2(2f, 4f);
    [SerializeField] private Vector2 sleepTime = new Vector2(8f, 15f);
    [SerializeField] private float lookTurnSpeed = 90f;
    [Tooltip("How far she turns left / right while looking around (degrees)")]
    [SerializeField] private float lookAngle = 90f;

    [Header("Sleep")]
    [Tooltip("A sleeping cat wakes up ONLY if a toy gets this close (or makes a noise this close)")]
    [SerializeField] private float sleepWakeRadius = 2.5f;
    [Tooltip("After waking up she looks at the toy for this long before she can chase or attack")]
    [SerializeField] private float wakeUpTime = 2f;

    [Header("Sight")]
    [SerializeField] private Transform eyes;                  // Optional: empty object at her head height
    [SerializeField] private float viewDistance = 10f;
    [SerializeField, Range(10f, 360f)] private float viewAngle = 120f;
    [Tooltip("A toy this close is noticed even if it is behind her (but not through a wall)")]
    [SerializeField] private float senseRadius = 1.5f;
    [SerializeField] private LayerMask obstacleMask;          // Walls / furniture that block her sight (do NOT include players)
    [SerializeField] private float visionCheckInterval = 0.15f;

    [Header("Hearing")]
    [Tooltip("1 = normal. Higher = she hears from farther away")]
    [SerializeField] private float hearingMultiplier = 1f;
    [SerializeField] private float investigateSpeed = 3.5f;
    [SerializeField] private float investigateLookTime = 2.5f;
    [Tooltip("After she finishes checking a noise, she ignores new noises for this long (so she doesn't follow every step)")]
    [SerializeField] private float noiseCooldown = 2.5f;
    [Tooltip("While investigating, a new noise only changes her target if it is at least this far from the old one")]
    [SerializeField] private float investigateRetargetDistance = 4f;

    [Header("Chase")]
    [Tooltip("Toy walk = 5, sprint = 7. A value in between lets a sprinting toy escape")]
    [SerializeField] private float chaseSpeed = 6f;
    [Tooltip("She gives up after not seeing the toy for this long")]
    [SerializeField] private float loseSightTime = 1.5f;
    [SerializeField] private float loseTargetDistance = 12f;
    [Tooltip("She gets tired: after this many seconds of chasing / attacking she gives up")]
    [SerializeField] private float maxChaseTime = 8f;
    [Tooltip("After giving up she ignores toys for this long (unless a toy is right next to her)")]
    [SerializeField] private float giveUpCooldown = 6f;
    [SerializeField] private float searchLookTime = 4f;
    [SerializeField] private bool ignoreToysPlayingDead = false; // GDD: playing dead is for the Mother. Turn ON to let it fool the cat too

    [Header("Do not push the toys")]
    [Tooltip("ON: the cat's colliders are made triggers when the game starts, so she never pushes a toy or squeezes it against a wall. The hit is only health + the knockdown")]
    [SerializeField] private bool catDoesNotPushToys = true;
    [Tooltip("While chasing, she stops this far from the toy (keep it a bit smaller than Attack Range), so she never walks into it")]
    [SerializeField] private float chaseStopDistance = 1.2f;

    [Header("Attack")]
    [SerializeField] private float attackRange = 1.4f;
    [SerializeField] private float attackWindup = 0.3f;
    [SerializeField] private float hitTolerance = 0.6f;       // The toy can still be hit if it moved a little during the wind-up
    [SerializeField] private int attackDamage = 25;
    [SerializeField] private float attackCooldown = 1.2f;

    [Header("After a hit")]
    [Tooltip("ON: the toy that gets hit falls down for a moment like playing dead, then gets up by itself (see PlayDeadController: Knockdown Seconds)")]
    [SerializeField] private bool hitKnocksToyDown = true;
    [Tooltip("After she hits a toy she walks away and ignores THAT toy for this long, so it can get up and its health doesn't keep dropping")]
    [SerializeField] private float afterHitIgnoreTime = 8f;

    [Header("Ball (ThrowableBall)")]
    [Tooltip("She notices a MOVING ball within this distance")]
    [SerializeField] private float ballNoticeRange = 15f;
    [SerializeField] private float ballChaseSpeed = 6f;
    [Tooltip("How close she gets to the stopped ball before she starts playing with it")]
    [SerializeField] private float ballPlayDistance = 1.2f;
    [SerializeField] private float ballPlayTime = 3f;
    [Tooltip("Safety: she stops chasing a ball she can't reach after this long")]
    [SerializeField] private float ballChaseTimeout = 12f;
    [Tooltip("After playing with a ball she ignores balls for this long")]
    [SerializeField] private float ballIgnoreTime = 6f;
    [Tooltip("ON: a thrown ball can pull her away from a toy she is chasing (if the toy is not right next to her)")]
    [SerializeField] private bool ballDistractsChase = true;
    [Tooltip("A sleeping cat only wakes up for a moving ball this close")]
    [SerializeField] private float sleepBallWakeRange = 4f;

    [Header("Look around (after a noise / when she lost a toy)")]
    [SerializeField] private float lookSpinSpeed = 90f;
    [SerializeField] private float goToTimeout = 10f;         // Safety: stop walking to an unreachable point after this long

    [Header("Audio (optional)")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip alertSfx;              // When she starts a chase
    [SerializeField] private AudioClip attackSfx;             // When she hits

    // The state is synced to everybody (animations / debugging).
    private readonly NetworkVariable<CatState> netState = new NetworkVariable<CatState>(CatState.Patrol);
    private CatState localState = CatState.Patrol;
    private CatState state
    {
        get => localState;
        set
        {
            localState = value;
            if (IsServer && IsSpawned) netState.Value = value;
        }
    }
    public CatState CurrentState => netState.Value;

    private NavMeshAgent agent;
    private Vector3 spawnPosition;
    private float baseStoppingDistance = 0.2f;

    // Patrol / rest actions
    private int patrolIndex = -1;
    private float restTimer;
    private float lookYaw;

    // Sleep / Waking
    private float wakeTimer;
    private Vector3 wakeLookPos;

    // Investigate / Search
    private Vector3 goalPoint;
    private bool arrived;
    private float lookTimer;
    private float stateTimer;
    private float investigateRetargetTimer;

    // Chase / Attack
    private Player target;
    private Vector3 lastKnownPos;
    private float lostTimer;
    private float repathTimer;
    private float attackTimer;
    private float recoverTimer;
    private float chaseTimer;

    // After a hit
    private Player recentlyHit;
    private float recentlyHitTimer;
    private bool justHit;

    // Ball
    private ThrowableBall ball;
    private float ballPlayTimer;

    // Cooldowns
    private float noiseIgnoreTimer;
    private float chaseCooldownTimer;
    private float ballIgnoreTimer;

    // Vision
    private float visionTimer;
    private float playersRefreshTimer;
    private Player[] players = new Player[0];

    private void Awake()
    {
        agent = GetComponent<NavMeshAgent>();

        // Runs on EVERY machine: the cat's colliders can't push the toy (the toy's owner simulates its own body)
        if (catDoesNotPushToys)
        {
            foreach (Collider c in GetComponentsInChildren<Collider>(true))
            {
                if (c is MeshCollider mesh && !mesh.convex) continue; // a non-convex mesh can't be a trigger
                c.isTrigger = true;
            }
        }
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        // Footsteps and idle meows (CatSounds). Files: Resources/Sounds
        if (GetComponent<CatSounds>() == null) gameObject.AddComponent<CatSounds>();

        // Clients only receive the position from NetworkTransform; the AI runs on the server (host)
        if (!IsServer)
        {
            agent.enabled = false;
            return;
        }

        if (agent.stoppingDistance < 0.2f) agent.stoppingDistance = 0.2f;
        baseStoppingDistance = agent.stoppingDistance;
        agent.speed = walkSpeed;
        spawnPosition = transform.position;

        if (!agent.isOnNavMesh)
        {
            if (NavMesh.SamplePosition(transform.position, out NavMeshHit hit, 3f, NavMesh.AllAreas))
                agent.Warp(hit.position);
            else
                Debug.LogWarning("CatAI: could not place the Cat on the NavMesh. Did you bake the NavMesh?");
        }

        EnterPatrol();
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned || !agent.isOnNavMesh) return;

        // While chasing she stops a little before the toy (she never walks into it)
        agent.stoppingDistance = state == CatState.Chase ? chaseStopDistance : baseStoppingDistance;

        float dt = Time.deltaTime;
        if (noiseIgnoreTimer > 0f) noiseIgnoreTimer -= dt;
        if (chaseCooldownTimer > 0f) chaseCooldownTimer -= dt;
        if (ballIgnoreTimer > 0f) ballIgnoreTimer -= dt;
        if (investigateRetargetTimer > 0f) investigateRetargetTimer -= dt;

        // The toy she hit: she leaves it alone until this runs out
        if (recentlyHitTimer > 0f)
        {
            recentlyHitTimer -= dt;
            if (recentlyHitTimer <= 0f) recentlyHit = null;
        }

        // How long the cat has been busy with a toy (chase + attacks)
        if (state == CatState.Chase || state == CatState.Attack || state == CatState.Recover) chaseTimer += dt;

        // Refresh the list of toys every second (not every frame)
        playersRefreshTimer -= dt;
        if (playersRefreshTimer <= 0f)
        {
            playersRefreshTimer = 1f;
            players = FindObjectsByType<Player>(FindObjectsSortMode.None);
        }

        visionTimer -= dt;
        bool visionTick = visionTimer <= 0f;
        if (visionTick) visionTimer = visionCheckInterval;

        switch (state)
        {
            case CatState.Patrol:       UpdatePatrol(visionTick);       break;
            case CatState.LookAround:   UpdateLookAround(visionTick);   break;
            case CatState.Stand:        UpdateStand(visionTick);        break;
            case CatState.Sleep:        UpdateSleep(visionTick);        break;
            case CatState.Waking:       UpdateWaking();                 break;
            case CatState.Investigate:  UpdateInvestigate(visionTick);  break;
            case CatState.Chase:        UpdateChase(visionTick);        break;
            case CatState.Attack:       UpdateAttack();                 break;
            case CatState.Recover:      UpdateRecover();                break;
            case CatState.Search:       UpdateSearch(visionTick);       break;
            case CatState.ChaseBall:    UpdateChaseBall();              break;
            case CatState.PlayWithBall: UpdatePlayWithBall();           break;
        }
    }

    #region Hearing (called by CatAI.BroadcastNoise on the server)

    public void HearNoise(Vector3 position)
    {
        if (!IsServer || !IsSpawned) return;

        // Right after checking a noise she ignores new ones (but a chase is never interrupted by this)
        if (state != CatState.Chase && noiseIgnoreTimer > 0f) return;

        switch (state)
        {
            case CatState.Patrol:
            case CatState.LookAround:
            case CatState.Stand:
            case CatState.Search:
                EnterInvestigate(position);
                break;

            case CatState.Sleep:
                // Asleep: only a noise VERY close to her wakes her up
                if (FlatDistance(position) <= sleepWakeRadius) EnterWaking(position);
                break;

            case CatState.Investigate:
                // Keep looking at the same place. Only a clearly different place (and not too often) changes the target
                if (investigateRetargetTimer <= 0f
                    && (position - goalPoint).sqrMagnitude > investigateRetargetDistance * investigateRetargetDistance)
                    EnterInvestigate(position);
                break;

            case CatState.Chase:
                // The noise comes from the toy she is chasing: she has not lost it
                if (target != null && (position - target.transform.position).sqrMagnitude < 4f)
                {
                    lostTimer = 0f;
                    lastKnownPos = position;
                }
                break;

            // Waking / Attack / Recover / ChaseBall / PlayWithBall: busy, ignores noises
        }
    }

    #endregion

    #region State: Patrol

    private void EnterPatrol()
    {
        state = CatState.Patrol;
        target = null;
        ball = null;
        agent.speed = walkSpeed;
        GoToNextPatrolPoint();
    }

    private void GoToNextPatrolPoint()
    {
        agent.isStopped = false;

        // Route mode: next valid point in the list
        if (patrolPoints.Count > 0)
        {
            for (int i = 0; i < patrolPoints.Count; i++)
            {
                patrolIndex = (patrolIndex + 1) % patrolPoints.Count;
                if (patrolPoints[patrolIndex] != null)
                {
                    SetDestinationNear(patrolPoints[patrolIndex].position);
                    return;
                }
            }
        }

        // Wander mode: random point around the start position
        Vector3 random = spawnPosition + Random.insideUnitSphere * wanderRadius;
        if (NavMesh.SamplePosition(random, out NavMeshHit hit, wanderRadius, NavMesh.AllAreas))
            agent.SetDestination(hit.position);
    }

    private void UpdatePatrol(bool visionTick)
    {
        if (visionTick && (TryStartChase() || TryNoticeBall())) return;

        if (HasArrived()) EnterRestAction();
    }

    #endregion

    #region Rest actions: LookAround / Stand / Sleep

    // She reached a patrol point: pick what to do there (random, using the weights)
    private void EnterRestAction()
    {
        agent.isStopped = true;
        agent.ResetPath();

        float look = Mathf.Max(0f, lookAroundWeight);
        float stand = Mathf.Max(0f, standWeight);
        float sleep = Mathf.Max(0f, sleepWeight);
        float total = look + stand + sleep;

        if (total <= 0f)
        {
            EnterStand();
            return;
        }

        float r = Random.value * total;
        if (r < look) EnterLookAround();
        else if (r < look + stand) EnterStand();
        else EnterSleep();
    }

    private float RandomTime(Vector2 range)
    {
        return Random.Range(range.x, Mathf.Max(range.x, range.y));
    }

    // --- LookAround: turns left and right ---

    private void EnterLookAround()
    {
        state = CatState.LookAround;
        agent.isStopped = true;
        restTimer = RandomTime(lookAroundTime);
        PickLookYaw();
    }

    private void PickLookYaw()
    {
        lookYaw = transform.eulerAngles.y + Random.Range(-lookAngle, lookAngle);
    }

    private void UpdateLookAround(bool visionTick)
    {
        if (visionTick && (TryStartChase() || TryNoticeBall())) return;

        Quaternion goal = Quaternion.Euler(0f, lookYaw, 0f);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, goal, lookTurnSpeed * Time.deltaTime);
        if (Quaternion.Angle(transform.rotation, goal) < 3f) PickLookYaw();

        restTimer -= Time.deltaTime;
        if (restTimer <= 0f) EnterPatrol();
    }

    // --- Stand: waits ---

    private void EnterStand()
    {
        state = CatState.Stand;
        agent.isStopped = true;
        restTimer = RandomTime(standTime);
    }

    private void UpdateStand(bool visionTick)
    {
        if (visionTick && (TryStartChase() || TryNoticeBall())) return;

        restTimer -= Time.deltaTime;
        if (restTimer <= 0f) EnterPatrol();
    }

    // --- Sleep: no sight, no hearing. Only a toy VERY close (or a moving ball very close) wakes her ---

    private void EnterSleep()
    {
        state = CatState.Sleep;
        agent.isStopped = true;
        restTimer = RandomTime(sleepTime);
    }

    private void UpdateSleep(bool visionTick)
    {
        if (visionTick)
        {
            Player close = FindToyWithin(sleepWakeRadius);
            if (close != null)
            {
                EnterWaking(close.transform.position);
                return;
            }

            ThrowableBall moving = FindMovingBall(sleepBallWakeRange);
            if (moving != null && ballIgnoreTimer <= 0f)
            {
                EnterChaseBall(moving);
                return;
            }
        }

        restTimer -= Time.deltaTime;
        if (restTimer <= 0f)
            EnterWaking(transform.position + transform.forward); // woke up by herself
    }

    // --- Waking: she looks at what woke her. No chase and no attack yet ---

    private void EnterWaking(Vector3 lookAt)
    {
        state = CatState.Waking;
        agent.isStopped = true;
        wakeTimer = wakeUpTime;
        wakeLookPos = lookAt;
    }

    private void UpdateWaking()
    {
        RotateTowardsDirection(wakeLookPos - transform.position);

        wakeTimer -= Time.deltaTime;
        if (wakeTimer <= 0f) EnterPatrol(); // from here the normal sight rules apply again
    }

    #endregion

    #region State: Investigate (heard a noise)

    private void EnterInvestigate(Vector3 position)
    {
        state = CatState.Investigate;
        goalPoint = position;
        arrived = false;
        stateTimer = 0f;
        lookTimer = investigateLookTime;
        investigateRetargetTimer = 1.5f;
        agent.isStopped = false;
        agent.speed = investigateSpeed;
        SetDestinationNear(position);
    }

    private void UpdateInvestigate(bool visionTick)
    {
        if (visionTick && (TryStartChase() || TryNoticeBall())) return;
        GoAndLook();
    }

    #endregion

    #region State: Search (lost the toy)

    private void EnterSearch(Vector3 position)
    {
        state = CatState.Search;
        target = null;
        goalPoint = position;
        arrived = false;
        stateTimer = 0f;
        lookTimer = searchLookTime;
        agent.isStopped = false;
        agent.speed = investigateSpeed;
        SetDestinationNear(position);
    }

    private void UpdateSearch(bool visionTick)
    {
        if (visionTick && (TryStartChase() || TryNoticeBall())) return;
        GoAndLook();
    }

    // Shared by Investigate and Search: walk to the point, then turn around for a while, then go back to Patrol
    private void GoAndLook()
    {
        if (!arrived)
        {
            stateTimer += Time.deltaTime;
            if (HasArrived() || stateTimer >= goToTimeout)
            {
                arrived = true;
                agent.isStopped = true;
            }
            return;
        }

        transform.Rotate(0f, lookSpinSpeed * Time.deltaTime, 0f);
        lookTimer -= Time.deltaTime;
        if (lookTimer <= 0f)
        {
            noiseIgnoreTimer = noiseCooldown; // she checked it: now she ignores new noises for a moment
            EnterPatrol();
        }
    }

    #endregion

    #region State: Chase

    private bool TryStartChase()
    {
        Player best = FindBestVisibleTarget(false);
        if (best == null) return false;

        // After giving up she ignores toys, unless one is right next to her
        if (chaseCooldownTimer > 0f && FlatDistance(best.transform.position) > senseRadius) return false;

        EnterChase(best, true);
        return true;
    }

    private void EnterChase(Player newTarget, bool freshChase)
    {
        state = CatState.Chase;
        target = newTarget;
        lostTimer = 0f;
        repathTimer = 0f;
        lastKnownPos = newTarget.transform.position;
        if (freshChase) chaseTimer = 0f;

        agent.isStopped = false;
        agent.speed = chaseSpeed;
        SetDestinationNear(lastKnownPos);

        if (freshChase) PlaySfxRpc(0);
    }

    // She is tired: she gives up and ignores toys for a while
    private void GiveUpChase()
    {
        chaseCooldownTimer = giveUpCooldown;
        EnterSearch(lastKnownPos);
    }

    private void UpdateChase(bool visionTick)
    {
        if (!IsValidTarget(target))
        {
            EnterSearch(lastKnownPos);
            return;
        }

        if (chaseTimer >= maxChaseTime)
        {
            GiveUpChase();
            return;
        }

        if (visionTick)
        {
            // A thrown ball can pull her away (not if the toy is right next to her)
            if (ballDistractsChase && ballIgnoreTimer <= 0f
                && FlatDistance(target.transform.position) > attackRange * 2f)
            {
                ThrowableBall moving = FindMovingBall(ballNoticeRange);
                if (moving != null)
                {
                    EnterChaseBall(moving);
                    return;
                }
            }

            // Same toy still seen? If it is untouchable right now (just hit), switch to another visible toy
            if (CanDetect(target.transform))
            {
                lastKnownPos = target.transform.position;
                lostTimer = 0f;
            }

            if (target.Health != null && target.Health.IsInvulnerable)
            {
                Player other = FindBestVisibleTarget(true);
                if (other != null && other != target)
                {
                    target = other;
                    lostTimer = 0f;
                    lastKnownPos = other.transform.position;
                }
            }
        }

        lostTimer += Time.deltaTime;

        float dist = FlatDistance(target.transform.position);
        if (lostTimer >= loseSightTime || dist > loseTargetDistance)
        {
            EnterSearch(lastKnownPos);
            return;
        }

        // Close enough and the toy can take damage: attack
        bool untouchable = target.Health != null && target.Health.IsInvulnerable;
        if (dist <= attackRange && !untouchable)
        {
            EnterAttack();
            return;
        }

        // Keep following (re-path now and then, the toy moves)
        repathTimer -= Time.deltaTime;
        if (repathTimer <= 0f)
        {
            repathTimer = 0.2f;
            SetDestinationNear(target.transform.position);
        }
    }

    #endregion

    #region State: Attack / Recover

    private void EnterAttack()
    {
        state = CatState.Attack;
        attackTimer = attackWindup;
        agent.isStopped = true;
        agent.ResetPath();
        agent.velocity = Vector3.zero; // she stops right here, she does not slide into the toy
    }

    private void UpdateAttack()
    {
        if (!IsValidTarget(target))
        {
            EnterSearch(lastKnownPos);
            return;
        }

        RotateTowardsDirection(target.transform.position - transform.position);

        attackTimer -= Time.deltaTime;
        if (attackTimer > 0f) return;

        // The hit lands only if the toy is still in range (it had the wind-up time to get away)
        bool inRange = FlatDistance(target.transform.position) <= attackRange + hitTolerance;
        bool untouchable = target.Health != null && target.Health.IsInvulnerable;
        if (inRange && !untouchable) HitToy(target);

        EnterRecover();
    }

    // ONE hit: health goes down, the toy falls down for a moment, and she will walk away afterwards
    private void HitToy(Player toy)
    {
        bool landed;
        if (toy.Health != null)
        {
            landed = toy.Health.ServerTakeDamage(attackDamage);
        }
        else
        {
            toy.ServerTakeDamage(attackDamage);
            landed = true;
        }

        if (!landed) return;

        PlaySfxRpc(1);

        // She leaves THIS toy alone for a while
        recentlyHit = toy;
        recentlyHitTimer = afterHitIgnoreTime;
        justHit = true;

        // The toy falls down like playing dead, then gets up by itself (not if it just died)
        if (hitKnocksToyDown && !toy.IsDeadSpectator())
        {
            PlayDeadController dead = toy.GetComponent<PlayDeadController>();
            if (dead != null) dead.ServerKnockDown();
        }
    }

    private void EnterRecover()
    {
        state = CatState.Recover;
        recoverTimer = attackCooldown;
        agent.isStopped = true;
    }

    private void UpdateRecover()
    {
        recoverTimer -= Time.deltaTime;
        if (recoverTimer > 0f) return;

        // She hit the toy: she walks away (no chasing it again)
        if (justHit)
        {
            justHit = false;
            EnterPatrol();
            return;
        }

        if (!IsValidTarget(target))
        {
            EnterSearch(lastKnownPos);
            return;
        }

        if (chaseTimer >= maxChaseTime) GiveUpChase();
        else EnterChase(target, false);
    }

    #endregion

    #region State: ChaseBall / PlayWithBall

    // The nearest moving ball within range (null if none)
    private ThrowableBall FindMovingBall(float range)
    {
        ThrowableBall best = null;
        float bestDist = range;

        for (int i = 0; i < ThrowableBall.All.Count; i++)
        {
            ThrowableBall b = ThrowableBall.All[i];
            if (b == null || !b.IsSpawned || !b.IsMoving) continue;

            float d = FlatDistance(b.transform.position);
            if (d <= bestDist)
            {
                best = b;
                bestDist = d;
            }
        }
        return best;
    }

    private bool TryNoticeBall()
    {
        if (ballIgnoreTimer > 0f) return false;

        ThrowableBall moving = FindMovingBall(ballNoticeRange);
        if (moving == null) return false;

        EnterChaseBall(moving);
        return true;
    }

    private void EnterChaseBall(ThrowableBall b)
    {
        state = CatState.ChaseBall;
        ball = b;
        target = null;
        stateTimer = 0f;
        repathTimer = 0f;

        agent.isStopped = false;
        agent.speed = ballChaseSpeed;
        SetDestinationNear(b.transform.position);
    }

    private void UpdateChaseBall()
    {
        if (ball == null || !ball.IsSpawned)
        {
            EnterPatrol();
            return;
        }

        // Somebody picked the ball up: she goes to where it was
        if (ball.IsHeld)
        {
            EnterSearch(ball.transform.position);
            return;
        }

        stateTimer += Time.deltaTime;
        if (stateTimer >= ballChaseTimeout)
        {
            ballIgnoreTimer = ballIgnoreTime;
            EnterPatrol();
            return;
        }

        // The ball stopped and she is next to it: she plays with it
        float dist = FlatDistance(ball.transform.position);
        if (!ball.IsMoving && (dist <= ballPlayDistance || HasArrived()))
        {
            EnterPlayWithBall();
            return;
        }

        // The ball moves, so she keeps updating where to run
        repathTimer -= Time.deltaTime;
        if (repathTimer <= 0f)
        {
            repathTimer = 0.2f;
            SetDestinationNear(ball.transform.position);
        }
    }

    private void EnterPlayWithBall()
    {
        state = CatState.PlayWithBall;
        ballPlayTimer = ballPlayTime;
        agent.isStopped = true;
        agent.ResetPath();
    }

    private void UpdatePlayWithBall()
    {
        if (ball == null || !ball.IsSpawned)
        {
            EnterPatrol();
            return;
        }

        if (ball.IsHeld)
        {
            EnterSearch(ball.transform.position);
            return;
        }

        // Thrown again while she plays: she runs after it again
        if (ball.IsMoving)
        {
            EnterChaseBall(ball);
            return;
        }

        RotateTowardsDirection(ball.transform.position - transform.position);

        ballPlayTimer -= Time.deltaTime;
        if (ballPlayTimer <= 0f)
        {
            ballIgnoreTimer = ballIgnoreTime; // she is bored of it for a while
            EnterPatrol();
        }
    }

    #endregion

    #region Helpers

    // A toy the cat can go after: in the game, not dead / thrown outside / caught by the Mother / carried,
    // and not the toy she just hit
    private bool IsValidTarget(Player p)
    {
        if (p == null || !p.IsSpawned) return false;
        if (p.IsDeadSpectator() || p.IsThrownOutside() || p.IsCaught() || p.IsCarried()) return false;
        if (ignoreToysPlayingDead && p.IsPlayingDead()) return false;
        if (p == recentlyHit && recentlyHitTimer > 0f) return false;
        return true;
    }

    // The nearest toy within a flat distance (no sight check: used by the sleeping cat)
    private Player FindToyWithin(float radius)
    {
        Player best = null;
        float bestDist = radius;

        foreach (Player p in players)
        {
            if (!IsValidTarget(p)) continue;

            float d = FlatDistance(p.transform.position);
            if (d <= bestDist)
            {
                best = p;
                bestDist = d;
            }
        }
        return best;
    }

    private Player FindBestVisibleTarget(bool skipInvulnerable)
    {
        Player best = null;
        float bestDist = float.MaxValue;

        foreach (Player p in players)
        {
            if (!IsValidTarget(p)) continue;
            if (skipInvulnerable && p.Health != null && p.Health.IsInvulnerable) continue;

            float d = FlatDistance(p.transform.position);
            if (d >= bestDist) continue;
            if (!CanDetect(p.transform)) continue;

            best = p;
            bestDist = d;
        }
        return best;
    }

    private Vector3 EyePosition => eyes != null ? eyes.position : transform.position + Vector3.up * 0.5f;

    // Sees it in the vision cone, or it is right next to her
    private bool CanDetect(Transform t)
    {
        if (CanSee(t, false, viewDistance)) return true;
        return FlatDistance(t.position) <= senseRadius && CanSee(t, true, senseRadius + 0.5f);
    }

    private bool CanSee(Transform t, bool ignoreAngle, float maxDistance)
    {
        Vector3 eye = EyePosition;
        Vector3 toTarget = t.position - eye;

        if (toTarget.magnitude > maxDistance) return false;

        if (!ignoreAngle)
        {
            Vector3 flatForward = transform.forward; flatForward.y = 0f;
            Vector3 flatToTarget = toTarget; flatToTarget.y = 0f;
            if (Vector3.Angle(flatForward, flatToTarget) > viewAngle * 0.5f) return false;
        }

        if (Physics.Linecast(eye, t.position, obstacleMask)) return false;
        return true;
    }

    private float FlatDistance(Vector3 position)
    {
        Vector3 d = position - transform.position;
        d.y = 0f;
        return d.magnitude;
    }

    private bool HasArrived()
    {
        return !agent.pathPending && agent.remainingDistance <= agent.stoppingDistance + 0.05f;
    }

    private void SetDestinationNear(Vector3 position)
    {
        if (NavMesh.SamplePosition(position, out NavMeshHit hit, 2f, NavMesh.AllAreas))
            agent.SetDestination(hit.position);
        else
            agent.SetDestination(position);
    }

    private void RotateTowardsDirection(Vector3 dir)
    {
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.001f) return;

        Quaternion targetRot = Quaternion.LookRotation(dir.normalized, Vector3.up);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRot, turnSpeed * Time.deltaTime);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void PlaySfxRpc(byte which)
    {
        AudioClip clip = which == 0 ? alertSfx : attackSfx;
        if (clip == null) return;
        if (audioSource != null) audioSource.PlayOneShot(clip);
        else GameAudio.PlayAt(clip, transform.position); // no AudioSource on the cat: still plays (follows the Sound effects slider)
    }

    #endregion

    #region Gizmos (visible in the Scene view when the Cat is selected)

    private void OnDrawGizmosSelected()
    {
        // Patrol route
        Gizmos.color = Color.cyan;
        for (int i = 0; i < patrolPoints.Count; i++)
        {
            if (patrolPoints[i] == null) continue;
            Gizmos.DrawWireSphere(patrolPoints[i].position, 0.25f);

            int next = (i + 1) % patrolPoints.Count;
            if (patrolPoints.Count > 1 && patrolPoints[next] != null)
                Gizmos.DrawLine(patrolPoints[i].position, patrolPoints[next].position);
        }

        // Vision cone
        Vector3 eye = EyePosition;
        Gizmos.color = Color.yellow;
        Vector3 left = Quaternion.Euler(0f, -viewAngle * 0.5f, 0f) * transform.forward;
        Vector3 right = Quaternion.Euler(0f, viewAngle * 0.5f, 0f) * transform.forward;
        Gizmos.DrawLine(eye, eye + left * viewDistance);
        Gizmos.DrawLine(eye, eye + right * viewDistance);

        // Close sense + attack range + the distance she stops at while chasing
        Gizmos.color = new Color(1f, 0.5f, 0f);
        Gizmos.DrawWireSphere(transform.position, senseRadius);
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, attackRange);
        Gizmos.color = Color.magenta;
        Gizmos.DrawWireSphere(transform.position, chaseStopDistance);

        // Sleep: a toy inside this circle wakes her up
        Gizmos.color = new Color(0.4f, 0.6f, 1f);
        Gizmos.DrawWireSphere(transform.position, sleepWakeRadius);
    }

    #endregion
}