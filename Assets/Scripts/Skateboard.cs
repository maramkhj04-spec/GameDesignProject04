using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Skateboard (Netcode for GameObjects). Put it on the ROOT of the skateboard prefab.
///
/// How it plays:
///   - Walk to the board, press E ("Ride"). The toy stands on the SeatPoint.
///   - The board drives forward by itself. The mouse steers (the board turns toward where the toy looks).
///   - Press E again: the board stops and the toy steps off.
///   - Hit a wall / furniture: the board stops, the toy hops off backwards and the board is BLOCKED.
///     Push it to a clear spot (walk into it) and it can be ridden again.
///   - Riding makes noise: the Cat and the Mother hear it (Noise Radius).
///
/// Networking:
///   - The SERVER owns the board (it moves it). Everybody sees it through NetworkTransform (Authority = Server).
///   - The rider's machine moves its own toy to the SeatPoint (the toy is never parented, so no scale problems).
///   - The rider sends only its look direction (yaw) to the server.
/// </summary>
[DefaultExecutionOrder(1000)]
[RequireComponent(typeof(Rigidbody))]
public class Skateboard : NetworkBehaviour
{
    [Header("Input")]
    [Tooltip("Press this to ride / get off")]
    [SerializeField] private Key interactKey = Key.E;

    [Header("Points (children of the board)")]
    [Tooltip("An empty child placed in FRONT of the nose, on the board's center line. It tells the script where 'forward' is (the model is along X)")]
    [SerializeField] private Transform forwardPoint;
    [Tooltip("An empty child where the toy's pivot (transform.position) should be while it stands on the board")]
    [SerializeField] private Transform seatPoint;

    [Header("Movement")]
    [SerializeField] private float maxSpeed = 9f;
    [Tooltip("How fast the board reaches max speed (units/second per second)")]
    [SerializeField] private float acceleration = 8f;
    [Tooltip("How strongly the board turns toward the look direction. Higher = turns faster/snappier")]
    [SerializeField] private float steeringSensitivity = 4f;
    [Tooltip("Turn speed limit (degrees per second)")]
    [SerializeField] private float maxTurnRate = 140f;
    [Tooltip("How often the rider sends its look direction to the server (seconds)")]
    [SerializeField] private float steerSendInterval = 0.04f;

    [Header("Mount")]
    [Tooltip("How close (horizontal, in meters) the toy must be to the SeatPoint to ride")]
    [SerializeField] private float mountRadius = 1.8f;
    [Tooltip("Max height difference between the toy and the SeatPoint to ride")]
    [SerializeField] private float mountHeight = 1.5f;
    [Tooltip("If the rider gets farther than this from the seat (teleport, respawn...) it is released")]
    [SerializeField] private float releaseDistance = 3f;

    [Header("Crash")]
    [Tooltip("Layers that stop the board. The floor is ignored automatically (only walls / sides count)")]
    [SerializeField] private LayerMask obstacleLayers = ~0;
    [Tooltip("The board must be at least this fast to crash")]
    [SerializeField] private float crashSpeedThreshold = 2f;
    [Tooltip("How head-on the hit must be (0 = any touch, 1 = perfectly head-on). 0.25 is a good value")]
    [SerializeField] private float crashDot = 0.25f;
    [Tooltip("Funny hop when crashing: pushed backwards")]
    [SerializeField] private float hopBack = 3.5f;
    [Tooltip("Funny hop when crashing: pushed up")]
    [SerializeField] private float hopUp = 5f;

    [Header("Dismount")]
    [Tooltip("How far beside the board the toy lands when it steps off")]
    [SerializeField] private float dismountDistance = 1.2f;
    [Tooltip("Small hop when stepping off with E")]
    [SerializeField] private float manualHop = 2.5f;
    [Tooltip("Landing spot check: sphere radius")]
    [SerializeField] private float landingCheckRadius = 0.25f;
    [Tooltip("Landing spot check: height above the seat position (keeps the floor out of the check)")]
    [SerializeField] private float landingCheckHeight = 0.4f;

    [Header("Blocked (after a crash)")]
    [Tooltip("The board must be pushed at least this far from the crash spot")]
    [SerializeField] private float pushDistance = 1.5f;

    [Header("Pushing (nobody rides it)")]
    [Tooltip("A toy that walks into the board pushes it at up to this speed (m/s)")]
    [SerializeField] private float walkPushSpeed = 2.5f;
    [Tooltip("Free space needed around the board to unblock it")]
    [SerializeField] private float clearRadius = 0.5f;
    [Tooltip("Height above the board pivot of the 'is it clear' check (keeps the floor out of the check)")]
    [SerializeField] private float clearCheckHeight = 0.35f;
    [Tooltip("The check also looks this far in front of the board")]
    [SerializeField] private float clearForwardDistance = 1.0f;

    [Header("Noise (Cat + Mother)")]
    [SerializeField] private float noiseRadius = 10f;
    [SerializeField] private float noiseInterval = 0.25f;

    [Header("Wheels (optional)")]
    [SerializeField] private bool spinWheels = false;
    [SerializeField] private Transform[] wheels;
    [Tooltip("Wheel radius in meters (bigger = slower spin)")]
    [SerializeField] private float wheelRadius = 0.05f;
    [Tooltip("The wheel's axle in its LOCAL space (try (0,0,1) or (1,0,0) until it rolls the right way; use (0,0,-1) to flip)")]
    [SerializeField] private Vector3 wheelAxis = new Vector3(0f, 0f, 1f);

    [Header("Prompt")]
    [SerializeField] private string rideText = "Ride the skateboard";
    [SerializeField] private string getOffText = "Get off";
    [SerializeField] private string blockedText = "Blocked! Push the skateboard to a clear area";

    // ------------------------------------------------------------------
    // Shared state (server writes, everybody reads)
    // ------------------------------------------------------------------
    private readonly NetworkVariable<ulong> riderId = new NetworkVariable<ulong>(Player.NoId);
    private readonly NetworkVariable<bool> blocked = new NetworkVariable<bool>(false);

    private static readonly List<Skateboard> All = new List<Skateboard>();

    /// <summary>True if this toy is standing on any skateboard (used by Player).</summary>
    public static bool IsRiding(Player p)
    {
        if (p == null) return false;
        ulong id = p.NetworkObjectId;
        for (int i = 0; i < All.Count; i++)
            if (All[i] != null && All[i].riderId.Value == id) return true;
        return false;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() { All.Clear(); }

    // ------------------------------------------------------------------
    private Rigidbody rb;
    private NetworkTransform netTransform;
    private Collider[] ownColliders;

    private Vector3 localForward = Vector3.forward;  // 'forward' of the board in the board's own space (flat)
    private float forwardYawOffset;                  // yaw of localForward

    // server
    private float heading;      // world yaw of the board's forward
    private float steerYaw;     // the yaw the rider wants
    private float speed;
    private float nextNoiseTime;
    private float nextUnlockCheck;
    private Vector3 crashPosition;
    private Vector3 startPosition;
    private Quaternion startRotation;
    private DayResult lastDayResult = DayResult.None;

    // rider (any machine)
    private Player riderPlayer;
    private bool kinematicApplied;
    private float suppressFollowUntil;
    private float nextSteerSend;

    // local player / prompt
    private Player localToy;
    private float nextFindTime;
    private string promptText = "";
    private GUIStyle promptStyle;

    // wheels
    private Vector3 lastWheelPos;

    private static readonly Collider[] overlapBuffer = new Collider[16];

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        netTransform = GetComponent<NetworkTransform>();
        ownColliders = GetComponentsInChildren<Collider>(true);

        // The board can turn left and right, but it can never tip over (a push, a hit...)
        rb.constraints |= RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;

        if (forwardPoint == null || seatPoint == null)
            Debug.LogError($"{name}: assign ForwardPoint and SeatPoint on the Skateboard component.");

        if (forwardPoint != null)
        {
            Vector3 lf = transform.InverseTransformPoint(forwardPoint.position);
            lf.y = 0f;
            if (lf.sqrMagnitude > 0.0001f) localForward = lf.normalized;
        }
        forwardYawOffset = Mathf.Atan2(localForward.x, localForward.z) * Mathf.Rad2Deg;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        riderId.OnValueChanged += OnRiderChanged;

        if (IsServer)
        {
            startPosition = transform.position;
            startRotation = transform.rotation;
            heading = WorldYaw();
            steerYaw = heading;

            TaskManager tm = TaskManager.Instance;
            lastDayResult = tm != null ? tm.Result : DayResult.None;
        }

        lastWheelPos = transform.position;
        ApplyRider();
    }

    public override void OnNetworkDespawn()
    {
        riderId.OnValueChanged -= OnRiderChanged;
        ReleaseLocal(riderPlayer);
        SetIgnore(riderPlayer, false);
        riderPlayer = null;
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    private void OnRiderChanged(ulong oldId, ulong newId)
    {
        ApplyRider();
        if (newId != Player.NoId) SoundBank.PlayAt("skateboard_mount", transform.position); // file: skateboard_mount
    }

    // The rolling sound (file: skateboard_roll, a loop). It plays only while somebody rides and the board moves.
    private AudioSource rollSource;
    private Vector3 rollLastPos;

    private void UpdateRollSound()
    {
        float speed = (transform.position - rollLastPos).magnitude / Mathf.Max(Time.deltaTime, 0.0001f);
        rollLastPos = transform.position;

        AudioClip clip = SoundBank.Get("skateboard_roll");
        bool wanted = clip != null && riderId.Value != Player.NoId && speed > 0.3f && speed < 25f;

        if (rollSource == null)
        {
            if (!wanted) return;
            rollSource = gameObject.AddComponent<AudioSource>();
            rollSource.loop = true;
            rollSource.playOnAwake = false;
            rollSource.spatialBlend = 1f;
            rollSource.rolloffMode = AudioRolloffMode.Linear;
            rollSource.maxDistance = 20f;
            rollSource.clip = clip;
        }

        float target = wanted ? Mathf.Clamp01(speed / 6f) * GameSettings.Sfx : 0f;
        rollSource.volume = Mathf.MoveTowards(rollSource.volume, target, Time.deltaTime * 4f);
        rollSource.pitch = 0.85f + Mathf.Clamp01(speed / 8f) * 0.3f;

        if (wanted && !rollSource.isPlaying) rollSource.Play();
        else if (!wanted && rollSource.isPlaying && rollSource.volume <= 0.01f) rollSource.Pause();
    }

    // ------------------------------------------------------------------
    // Direction helpers (flat, independent from the model's axis)
    // ------------------------------------------------------------------
    private Vector3 WorldForward()
    {
        Vector3 f = transform.TransformDirection(localForward);
        f.y = 0f;
        return f.sqrMagnitude > 0.0001f ? f.normalized : Vector3.forward;
    }

    private float WorldYaw()
    {
        Vector3 f = WorldForward();
        return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
    }

    private static Vector3 YawToDir(float yaw)
    {
        float r = yaw * Mathf.Deg2Rad;
        return new Vector3(Mathf.Sin(r), 0f, Mathf.Cos(r));
    }

    // ------------------------------------------------------------------
    // Rider bookkeeping (all machines)
    // ------------------------------------------------------------------
    private Player ResolveRider()
    {
        ulong id = riderId.Value;
        if (id == Player.NoId || NetworkManager == null || NetworkManager.SpawnManager == null) return null;
        return NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id, out NetworkObject obj)
            ? obj.GetComponent<Player>() : null;
    }

    private void ApplyRider()
    {
        Player now = ResolveRider();
        if (now == riderPlayer) return;

        if (riderPlayer != null)
        {
            SetIgnore(riderPlayer, false);
            ReleaseLocal(riderPlayer);
        }
        riderPlayer = now;
        if (riderPlayer != null) SetIgnore(riderPlayer, true);
    }

    // The board and its rider never collide (the rider stands on the seat)
    private void SetIgnore(Player p, bool ignore)
    {
        if (p == null || ownColliders == null) return;
        Collider[] theirs = p.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < ownColliders.Length; i++)
        {
            if (ownColliders[i] == null) continue;
            for (int j = 0; j < theirs.Length; j++)
                if (theirs[j] != null) Physics.IgnoreCollision(ownColliders[i], theirs[j], ignore);
        }
    }

    // The rider's own machine gives the toy's physics back
    private void ReleaseLocal(Player p)
    {
        if (p == null || !p.IsOwner || !kinematicApplied) return;
        kinematicApplied = false;
        if (p.Body != null) p.Body.isKinematic = false;
    }

    // ------------------------------------------------------------------
    // Update: input, prompt, steering, noise-free client work
    // ------------------------------------------------------------------
    private void Update()
    {
        if (riderId.Value != Player.NoId && riderPlayer == null) ApplyRider(); // late spawn of the rider

        if (IsServer) ServerWatchDayRestart();

        UpdateRollSound();
        HandleLocalInput();
    }

    private Player FindLocalToy()
    {
        if (localToy != null && localToy.IsSpawned) return localToy;
        localToy = null;
        if (Time.time < nextFindTime) return null;
        nextFindTime = Time.time + 0.5f;

        Player[] all = FindObjectsByType<Player>(FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
            if (all[i].IsOwner) { localToy = all[i]; break; }
        return localToy;
    }

    private bool NearSeat(Player p, float extra)
    {
        if (p == null || seatPoint == null) return false;
        Vector3 d = p.transform.position - seatPoint.position;
        float dy = Mathf.Abs(d.y);
        d.y = 0f;
        return d.magnitude <= mountRadius + extra && dy <= mountHeight + extra;
    }

    private void HandleLocalInput()
    {
        promptText = "";
        Player me = FindLocalToy();
        if (me == null || !IsSpawned) return;

        bool pressed = Keyboard.current != null && interactKey != Key.None
                       && Keyboard.current[interactKey].wasPressedThisFrame;
        bool iAmRiding = riderPlayer == me;

        if (iAmRiding)
        {
            promptText = $"[{interactKey}] {getOffText}";
            if (pressed && me.CanReceiveInput) RequestDismountRpc();

            // send the look direction (the board turns toward it)
            float yaw = me.transform.eulerAngles.y;
            if (IsServer) steerYaw = yaw;
            else if (Time.time >= nextSteerSend)
            {
                nextSteerSend = Time.time + steerSendInterval;
                SteerRpc(yaw);
            }
            return;
        }

        if (riderId.Value != Player.NoId) return;      // somebody else is riding it
        if (!NearSeat(me, 0f)) return;
        if (!me.CanAct || IsRiding(me)) return;

        if (blocked.Value)
        {
            promptText = blockedText;
            return;
        }

        if (!me.IsGrounded()) return;

        promptText = $"[{interactKey}] {rideText}";
        if (pressed) RequestMountRpc();
    }

    private void LateUpdate()
    {
        // The rider's own machine keeps its toy on the seat
        if (riderPlayer != null && riderPlayer.IsOwner && seatPoint != null && Time.time >= suppressFollowUntil)
        {
            Rigidbody body = riderPlayer.Body;
            if (body != null)
            {
                if (!kinematicApplied)
                {
                    body.linearVelocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                    body.isKinematic = true;
                    kinematicApplied = true;
                }
                riderPlayer.transform.position = seatPoint.position;
            }
        }

        SpinWheels();
    }

    private void SpinWheels()
    {
        Vector3 pos = transform.position;
        if (spinWheels && wheels != null && wheelRadius > 0.0001f)
        {
            float dist = Vector3.Dot(pos - lastWheelPos, WorldForward());
            float deg = dist / wheelRadius * Mathf.Rad2Deg;
            for (int i = 0; i < wheels.Length; i++)
                if (wheels[i] != null) wheels[i].Rotate(wheelAxis, deg, Space.Self);
        }
        lastWheelPos = pos;
    }

    private void OnGUI()
    {
        if (string.IsNullOrEmpty(promptText)) return;

        if (promptStyle == null)
        {
            promptStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 22,
                fontStyle = FontStyle.Bold
            };
            promptStyle.normal.textColor = Color.white;
        }

        Rect r = new Rect(0f, Screen.height - 240f, Screen.width, 40f);
        Color old = GUI.color;
        GUI.color = Color.black;
        GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), promptText, promptStyle);
        GUI.color = old;
        GUI.Label(r, promptText, promptStyle);
    }

    // ------------------------------------------------------------------
    // Requests from the clients (server validates everything)
    // ------------------------------------------------------------------
    private static Player FindToyOfClient(ulong clientId)
    {
        Player[] all = FindObjectsByType<Player>(FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
            if (all[i].OwnerClientId == clientId) return all[i];
        return null;
    }

    private static bool ServerToyIsFree(Player p)
    {
        return p != null && p.IsSpawned
            && !p.IsPlayingDead() && !p.IsCaught() && !p.IsCarried() && !p.IsFrozenOutside
            && !p.IsDeadSpectator() && !p.IsThrownOutside()
            && !p.IsClimbing() && !p.IsFlightActive() && !p.IsFlying()
            && !p.IsCarrying() && !IsRiding(p);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestMountRpc(RpcParams rpcParams = default)
    {
        if (riderId.Value != Player.NoId || blocked.Value) return;

        Player p = FindToyOfClient(rpcParams.Receive.SenderClientId);
        if (!ServerToyIsFree(p) || !NearSeat(p, 1f)) return;

        heading = WorldYaw();
        steerYaw = p.transform.eulerAngles.y;
        speed = 0f;
        nextNoiseTime = 0f;
        riderId.Value = p.NetworkObjectId;
        ApplyRider();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestDismountRpc(RpcParams rpcParams = default)
    {
        if (riderPlayer == null || riderPlayer.OwnerClientId != rpcParams.Receive.SenderClientId) return;
        ServerDismount(false);
    }

    [Rpc(SendTo.Server, Delivery = RpcDelivery.Unreliable, InvokePermission = RpcInvokePermission.Everyone)]
    private void SteerRpc(float yaw, RpcParams rpcParams = default)
    {
        if (riderPlayer == null || riderPlayer.OwnerClientId != rpcParams.Receive.SenderClientId) return;
        steerYaw = yaw;
    }

    // Server -> everybody; only the rider's own machine moves its toy
    [Rpc(SendTo.ClientsAndHost)]
    private void DismountRpc(ulong toyObjectId, Vector3 position, Vector3 velocity)
    {
        if (NetworkManager == null || NetworkManager.SpawnManager == null) return;
        if (!NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(toyObjectId, out NetworkObject obj)) return;

        Player p = obj.GetComponent<Player>();
        if (p == null || !p.IsOwner) return;

        suppressFollowUntil = Time.time + 0.3f; // don't snap back to the seat if the state change arrives late
        kinematicApplied = false;

        Rigidbody body = p.Body;
        if (body != null) body.isKinematic = false;

        p.transform.position = position;
        NetworkTransform nt = p.GetComponent<NetworkTransform>();
        if (nt != null) nt.Teleport(position, p.transform.rotation, p.transform.localScale);

        if (body != null)
        {
            body.linearVelocity = velocity;
            body.angularVelocity = Vector3.zero;
        }
    }

    // ------------------------------------------------------------------
    // Server: driving, crash, dismount, noise, blocked, reset
    // ------------------------------------------------------------------
    private void FixedUpdate()
    {
        if (!IsServer || !IsSpawned) return;

        if (riderId.Value != Player.NoId)
        {
            ServerDrive();
        }
        else
        {
            // Safety: if it got tilted for any reason, it stands up again (keeps the direction it faces)
            if (Vector3.Angle(transform.up, Vector3.up) > 3f)
            {
                rb.angularVelocity = Vector3.zero;
                rb.MoveRotation(Quaternion.Euler(0f, transform.eulerAngles.y, 0f));
            }
        }

        if (riderId.Value == Player.NoId && blocked.Value && Time.time >= nextUnlockCheck)
        {
            nextUnlockCheck = Time.time + 0.2f;
            ServerTryUnblock();
        }
    }

    private void ServerDrive()
    {
        // The rider is gone (disconnected, teleported, caught, down...): let go
        if (riderPlayer == null)
        {
            ServerDismount(false, false);
            return;
        }
        if (!ServerRiderStillOk(riderPlayer))
        {
            ServerDismount(false, false);
            return;
        }

        float dt = Time.fixedDeltaTime;

        // smooth steering toward the look direction
        float diff = Mathf.DeltaAngle(heading, steerYaw);
        float turn = Mathf.Clamp(diff * steeringSensitivity, -maxTurnRate, maxTurnRate) * dt;
        if (Mathf.Abs(turn) > Mathf.Abs(diff)) turn = diff;
        heading += turn;

        speed = Mathf.MoveTowards(speed, maxSpeed, acceleration * dt);

        Vector3 dir = YawToDir(heading);
        Vector3 v = rb.linearVelocity;
        rb.linearVelocity = new Vector3(dir.x * speed, v.y, dir.z * speed);
        rb.MoveRotation(Quaternion.Euler(0f, heading - forwardYawOffset, 0f));

        // noise
        if (speed > 0.5f && Time.time >= nextNoiseTime)
        {
            nextNoiseTime = Time.time + noiseInterval;
            CatAI.BroadcastNoise(transform.position, noiseRadius);
            MotherAI.BroadcastAttentionNoise(transform.position, noiseRadius);
        }
    }

    private bool ServerRiderStillOk(Player p)
    {
        if (p.IsPlayingDead() || p.IsCaught() || p.IsCarried() || p.IsFrozenOutside || p.IsDeadSpectator()
            || p.IsThrownOutside() || p.IsClimbing() || p.IsFlightActive() || p.IsFlying() || p.IsCarrying())
            return false;

        if (seatPoint != null && Vector3.Distance(p.transform.position, seatPoint.position) > releaseDistance)
            return false;

        return true;
    }

    // placeToy = false: just let go (no hop, no landing spot)
    private void ServerDismount(bool crash, bool placeToy = true)
    {
        Player p = riderPlayer;

        speed = 0f;
        Vector3 v = rb.linearVelocity;
        rb.linearVelocity = new Vector3(0f, v.y, 0f);

        if (p != null && placeToy)
        {
            Vector3 fwd = YawToDir(heading);
            Vector3 pos;
            Vector3 vel;

            if (crash)
            {
                pos = FindLandingSpot(-fwd, true);
                vel = -fwd * hopBack + Vector3.up * hopUp;
            }
            else
            {
                pos = FindLandingSpot(Vector3.Cross(Vector3.up, fwd), false);
                vel = Vector3.up * manualHop;
            }
            DismountRpc(p.NetworkObjectId, pos, vel);
        }

        riderId.Value = Player.NoId;
        ApplyRider();
    }

    // Looks for a free spot: the preferred direction first, then the other sides
    private Vector3 FindLandingSpot(Vector3 preferred, bool preferredIsBack)
    {
        Vector3 seat = seatPoint != null ? seatPoint.position : transform.position;
        Vector3 fwd = YawToDir(heading);
        Vector3 right = Vector3.Cross(Vector3.up, fwd);

        Vector3[] dirs = preferredIsBack
            ? new[] { -fwd, right, -right, fwd }
            : new[] { right, -right, -fwd, fwd };

        float dist = preferredIsBack ? dismountDistance * 0.8f : dismountDistance;
        for (int i = 0; i < dirs.Length; i++)
        {
            Vector3 p = seat + dirs[i] * dist;
            if (IsLandingClear(p)) return p;
        }
        return seat + Vector3.up * 0.3f;
    }

    private bool IsLandingClear(Vector3 pos)
    {
        Vector3 c = pos + Vector3.up * landingCheckHeight;
        int n = Physics.OverlapSphereNonAlloc(c, landingCheckRadius, overlapBuffer, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            Collider col = overlapBuffer[i];
            if (col == null) continue;
            if (col.attachedRigidbody == rb) continue;                 // the board
            if (col.GetComponentInParent<Player>() != null) continue;  // toys
            if (col.GetComponentInParent<CarryableItem>() != null) continue;
            return false;
        }
        return true;
    }

    // ---- Crash ----
    private void OnCollisionEnter(Collision collision) { ServerCheckCrash(collision); }
    private void OnCollisionStay(Collision collision) { ServerCheckCrash(collision); ServerWalkPush(collision); }

    // A toy that walks into the free board pushes it (also when the toy's body is not moved by physics on the server)
    private Player pushPlayer;
    private Vector3 pushLastPos;
    private void ServerWalkPush(Collision collision)
    {
        if (!IsServer || !IsSpawned || riderId.Value != Player.NoId) return;

        Player p = collision.collider.GetComponentInParent<Player>();
        if (p == null) return;

        Vector3 pos = p.transform.position;
        Vector3 moved = pushPlayer == p ? pos - pushLastPos : Vector3.zero;
        pushPlayer = p;
        pushLastPos = pos;

        moved.y = 0f;
        float walkSpeed = moved.magnitude / Mathf.Max(Time.fixedDeltaTime, 0.001f);
        if (walkSpeed < 0.3f) return;                                      // just standing next to it

        Vector3 dir = moved.normalized;
        Vector3 toBoard = transform.position - pos;
        toBoard.y = 0f;
        if (toBoard.sqrMagnitude < 0.0001f || Vector3.Dot(dir, toBoard.normalized) < 0.3f) return;   // not walking into it

        Vector3 v = rb.linearVelocity;
        Vector3 push = dir * Mathf.Min(walkSpeed, walkPushSpeed);
        rb.linearVelocity = new Vector3(push.x, v.y, push.z);
    }

    private void ServerCheckCrash(Collision collision)
    {
        if (!IsServer || !IsSpawned || riderId.Value == Player.NoId) return;
        if (speed < crashSpeedThreshold) return;

        Collider other = collision.collider;
        if (other == null || other.isTrigger) return;
        if ((obstacleLayers.value & (1 << other.gameObject.layer)) == 0) return;
        if (other.GetComponentInParent<Player>() != null) return;
        if (other.GetComponentInParent<CarryableItem>() != null) return;

        Vector3 fwd = YawToDir(heading);
        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint c = collision.GetContact(i);
            if (c.normal.y > 0.6f) continue;                       // floor / ramps are fine
            if (Vector3.Dot(fwd, c.normal) < -crashDot)
            {
                ServerCrash();
                return;
            }
        }
    }

    private void ServerCrash()
    {
        blocked.Value = true;
        crashPosition = transform.position;
        ServerDismount(true);
        rb.linearVelocity = Vector3.zero;
        nextUnlockCheck = Time.time + 0.5f;
    }

    // ---- Blocked ----
    private void ServerTryUnblock()
    {
        if (Vector3.Distance(transform.position, crashPosition) < pushDistance) return;
        if (IsAreaBlocked()) return;
        blocked.Value = false;
    }

    private bool IsAreaBlocked()
    {
        Vector3 fwd = WorldForward();
        Vector3 origin = transform.position + Vector3.up * clearCheckHeight;

        int n = Physics.OverlapSphereNonAlloc(origin, clearRadius, overlapBuffer, obstacleLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++) if (IsObstacle(overlapBuffer[i])) return true;

        RaycastHit[] hits = Physics.SphereCastAll(origin, clearRadius * 0.6f, fwd, clearForwardDistance, obstacleLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < hits.Length; i++) if (IsObstacle(hits[i].collider)) return true;

        return false;
    }

    private bool IsObstacle(Collider col)
    {
        if (col == null || col.isTrigger) return false;
        if (col.attachedRigidbody == rb) return false;
        if (col.GetComponentInParent<Player>() != null) return false;
        if (col.GetComponentInParent<CarryableItem>() != null) return false;
        return true;
    }

    // ---- Day restart: the board goes back to where it started ----
    private void ServerWatchDayRestart()
    {
        TaskManager tm = TaskManager.Instance;
        if (tm == null) return;

        DayResult result = tm.Result;
        bool restarted = lastDayResult != DayResult.None && result == DayResult.None;
        lastDayResult = result;
        if (!restarted) return;

        speed = 0f;
        blocked.Value = false;
        riderId.Value = Player.NoId;
        ApplyRider();

        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        transform.SetPositionAndRotation(startPosition, startRotation);
        rb.position = startPosition;
        rb.rotation = startRotation;
        if (netTransform != null) netTransform.Teleport(startPosition, startRotation, transform.localScale);

        heading = WorldYaw();
        steerYaw = heading;
        lastWheelPos = transform.position;
    }
}