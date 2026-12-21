using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// A small ball ONE toy can pick up and throw. The Cat runs after it until it stops (see CatAI).
///
/// Pick up (every toy, like every other carryable item):
///   E near the ball     : pick it up. The ball floats in front of the toy. E again drops it.
///   The Robot           : extend the hand (F), aim at the ball, press E. The ball stays on the palm.
///   Left mouse button   : still works as before (the normal Interact), for the toys without a hand.
/// Throw (everybody who holds it, optional): Right mouse button, where the camera looks.
///
/// Prefab setup:
///   NetworkObject
///   NetworkTransform   (Authority Mode = Server, sync Position + Rotation)
///   NetworkRigidbody
///   Rigidbody          (Use Gravity ON)
///   SphereCollider     (NOT a trigger, on the SAME object as this script)
///   ThrowableBall (this script)
///   Layer = one of the layers in the Player's "Interactable Layer" mask (only needed for the Left mouse button pick up)
///           (the Robot's hand aims with RobotArm "Aim Mask", so the ball must be inside that mask too)
/// Add the prefab to the NetworkManager's Network Prefabs List (or place it in the scene as a NetworkObject).
/// Tip: a Physic Material with some Bounciness on the collider makes it bounce nicely.
///
/// The SERVER is the only one who moves the ball and decides who holds it.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class ThrowableBall : NetworkBehaviour
{
    // Every spawned ball (the Cat uses this to find a moving ball)
    public static readonly List<ThrowableBall> All = new List<ThrowableBall>();

    private const ulong NoId = ulong.MaxValue; // "nobody"

    [Header("Pick up")]
    // >>> CHANGED (items 1-2): this setting is NOT USED anymore. Every toy can pick the ball up. It stays here only so
    // >>> your prefabs keep their settings (nothing was renamed or removed).
    [Tooltip("NOT USED anymore: every toy can pick the ball up now (the Robot with its hand). Kept so your prefab does not lose its settings")]
    [SerializeField] private bool onlyRobotCanPickUp = true;
    [Tooltip("The toy must be this close to the ball to pick it up with the Left mouse button (checked on the server)")]
    [SerializeField] private float pickupRange = 3.5f;
    // >>> NEW (item 1): the range of the E pick up
    [Tooltip("The toy must be this close to the ball (from its edge) to pick it up with E")]
    [SerializeField] private float bodyPickupRange = 2.5f;

    [Header("Holding (relative to the toy's body: x = right, y = up, z = forward). Used only if the toy has no Grab Point (CarryController). The Robot holds it in its hand instead")]
    [SerializeField] private Vector3 holdOffset = new Vector3(0.35f, 0.6f, 0.9f);
    [SerializeField] private float holdFollowSpeed = 25f;

    [Header("Throw")]
    [SerializeField] private float throwSpeed = 12f;
    [Tooltip("A little push upwards so the throw makes an arc")]
    [SerializeField] private float throwUpBias = 0.2f;
    [Tooltip("The ball ignores the toy that threw it for this long (so it doesn't hit its own hand)")]
    [SerializeField] private float throwIgnoreTime = 0.3f;

    [Header("When does the Cat think the ball is moving")]
    [SerializeField] private float stopSpeed = 0.4f;
    [Tooltip("The ball must stay slow for this long before it counts as stopped")]
    [SerializeField] private float settleTime = 0.5f;

    [Header("HUD (owner of the holding toy only)")]
    [SerializeField] private bool showPrompt = true;

    // Shared state (only the server writes it)
    private readonly NetworkVariable<ulong> netHolderId = new NetworkVariable<ulong>(NoId);

    private Rigidbody rb;
    private Collider[] colliders;
    private GUIStyle promptStyle;

    // Server only
    private float stillTimer;

    // Read by CatAI (server)
    public bool IsMoving { get; private set; }
    public bool IsHeld => netHolderId.Value != NoId;

    // The toy holding the ball (null if nobody). Works on every machine.
    private Player Holder
    {
        get
        {
            ulong id = netHolderId.Value;
            if (id == NoId || NetworkManager == null || NetworkManager.SpawnManager == null) return null;
            return NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id, out NetworkObject obj)
                ? obj.GetComponent<Player>()
                : null;
        }
    }

    // >>> NEW: where the ball started (the day starts again: a ball that a toy holds goes back here)
    private Vector3 startPosition;
    private Quaternion startRotation;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        colliders = GetComponentsInChildren<Collider>();
        startPosition = transform.position;
        startRotation = transform.rotation;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        netHolderId.OnValueChanged += OnHolderChanged;

        // Late joiners: apply the state that already exists
        SetCollidersEnabled(!IsHeld);
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        netHolderId.OnValueChanged -= OnHolderChanged;
        base.OnNetworkDespawn();
    }

    // Every machine: while the ball is in a toy's hands its colliders are off (it must not push the toy)
    private void OnHolderChanged(ulong oldId, ulong newId)
    {
        SetCollidersEnabled(newId == NoId);

        // The Robot's hand closes on the ball (file: robot_hand_grab)
        if (newId != NoId && Holder != null && Holder.GetComponent<RobotArm>() != null)
            SoundBank.PlayAt("robot_hand_grab", transform.position);
    }

    // Server: the ball hits something (files: ball_bounce). Everybody hears it.
    private float lastBounceTime;

    private void OnCollisionEnter(Collision collision)
    {
        if (!IsServer || !IsSpawned || IsHeld) return;
        if (collision.relativeVelocity.magnitude < 1.2f) return;
        if (Time.time - lastBounceTime < 0.12f) return;
        lastBounceTime = Time.time;
        BallSfxRpc(1);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void BallSfxRpc(byte which)
    {
        SoundBank.PlayAt(which == 0 ? "ball_throw" : "ball_bounce", transform.position);
    }

    private void SetCollidersEnabled(bool value)
    {
        foreach (Collider c in colliders)
            if (c != null) c.enabled = value;
    }

    #region Helpers used by RobotArm / CarryController (every machine)

    // Distance from a point to the surface of the ball
    public float DistanceTo(Vector3 point)
    {
        float best = float.MaxValue;
        foreach (Collider c in colliders)
        {
            if (c == null || !c.enabled) continue;
            best = Mathf.Min(best, Vector3.Distance(c.ClosestPoint(point), point));
        }
        return best == float.MaxValue ? Vector3.Distance(transform.position, point) : best;
    }

    // The nearest free ball within "radius" of a point (null if none)
    public static ThrowableBall FindGrabbable(Vector3 point, float radius)
    {
        ThrowableBall best = null;
        float bestDist = radius;

        foreach (ThrowableBall b in All)
        {
            if (b == null || !b.IsSpawned || b.IsHeld) continue;

            float d = b.DistanceTo(point);
            if (d <= bestDist)
            {
                best = b;
                bestDist = d;
            }
        }
        return best;
    }

    // >>> NEW (item 1): the nearest free ball that a toy standing at "position" can pick up with E (null if none)
    public static ThrowableBall FindNearBody(Vector3 position)
    {
        ThrowableBall best = null;
        float bestDist = float.MaxValue;

        foreach (ThrowableBall b in All)
        {
            if (b == null || !b.IsSpawned || b.IsHeld) continue;

            float d = b.DistanceTo(position);
            if (d <= b.bodyPickupRange && d < bestDist)
            {
                best = b;
                bestDist = d;
            }
        }
        return best;
    }

    // Is this toy already holding a ball?
    public static bool IsHeldBy(Player player)
    {
        foreach (ThrowableBall b in All)
            if (b != null && b.Holder == player) return true;
        return false;
    }

    // >>> NEW (item 1): the ball this toy holds (null if none)
    public static ThrowableBall GetHeldBy(Player player)
    {
        foreach (ThrowableBall b in All)
            if (b != null && b.Holder == player) return b;
        return null;
    }

    // The Robot's hand grabs the ball (RobotArm calls this on the owner's machine)
    public void RequestHandGrab(Player player)
    {
        if (player == null || !IsSpawned || IsHeld) return;
        GrabWithHandRpc(player.NetworkObjectId);
    }

    // >>> NEW (item 1): a toy picks the ball up with E (CarryController calls this on the owner's machine)
    public void RequestBodyPickup(Player player)
    {
        if (player == null || !IsSpawned || IsHeld) return;
        BodyPickupRpc(player.NetworkObjectId);
    }

    // >>> NEW (item 1): the holder drops the ball with E (it falls where the toy is)
    public void RequestDrop()
    {
        if (!IsSpawned || !IsHeld) return;
        DropRpc();
    }

    #endregion

    #region Pick up (server)

    // Called by Player.InteractRpc on the SERVER when a toy clicks on the ball (left mouse button)
    private void OnInteract(Player player)
    {
        if (!IsServer || !IsSpawned || player == null) return;
        // >>> CHANGED (items 1-2): the "Only Robot Can Pick Up" rule was removed from here
        if (player.GetComponent<RobotArm>() != null) return;  // the Robot always grabs with its hand (E)
        if (IsHeld) return;
        if (IsToyBusy(player)) return;
        if (player.CarriedItem != null) return; // its hands are busy with a heavy item
        if (Vector3.Distance(player.transform.position, transform.position) > pickupRange) return;

        ServerAttach(player);
    }

    // >>> NEW (item 1): E pick up. The server checks the sender, the distance and the toy's state
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void BodyPickupRpc(ulong playerNetId, RpcParams rpcParams = default)
    {
        if (IsHeld) return;
        if (!NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(playerNetId, out NetworkObject obj)) return;

        Player player = obj.GetComponent<Player>();
        if (player == null || rpcParams.Receive.SenderClientId != player.OwnerClientId) return;

        if (player.GetComponent<RobotArm>() != null) return; // the Robot grabs with its hand
        if (IsToyBusy(player) || player.CarriedItem != null) return;
        if (DistanceTo(player.transform.position) > bodyPickupRange * 1.5f) return; // a bit of tolerance for network delay

        ServerAttach(player);
    }

    // >>> NEW (item 1): E drop. Only the toy that holds the ball can do it
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void DropRpc(RpcParams rpcParams = default)
    {
        Player holder = Holder;
        if (holder == null) return;
        if (rpcParams.Receive.SenderClientId != holder.OwnerClientId) return;

        Release(holder, Vector3.zero);
    }

    // The Robot's hand: the server checks the sender, the hand and the distance
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void GrabWithHandRpc(ulong playerNetId, RpcParams rpcParams = default)
    {
        if (IsHeld) return;
        if (!NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(playerNetId, out NetworkObject obj)) return;

        Player player = obj.GetComponent<Player>();
        RobotArm arm = obj.GetComponent<RobotArm>();
        if (player == null || arm == null) return;
        if (rpcParams.Receive.SenderClientId != player.OwnerClientId) return;

        if (!arm.IsExtended) return;
        if (IsToyBusy(player) || player.CarriedItem != null) return;
        if (DistanceTo(arm.AimPoint) > arm.GrabRadius * 1.5f) return; // a bit of tolerance for network delay

        ServerAttach(player);
    }

    private void ServerAttach(Player player)
    {
        // One ball per toy
        foreach (ThrowableBall other in All)
            if (other != null && other.Holder == player) return;

        netHolderId.Value = player.NetworkObjectId;
        SetCollidersEnabled(false);

        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.isKinematic = true;
        IsMoving = false;
        stillTimer = 0f;
    }

    private static bool IsToyBusy(Player p)
    {
        return p.IsPlayingDead() || p.IsCaught() || p.IsCarried() || p.IsDeadSpectator();
    }

    #endregion

    #region Update

    private void Update()
    {
        if (!IsSpawned) return;

        // Owner of the holding toy: right mouse button throws
        Player holder = Holder;
        if (holder != null && holder.IsOwner && !IsToyBusy(holder)
            && Mouse.current != null && Cursor.lockState == CursorLockMode.Locked
            && Mouse.current.rightButton.wasPressedThisFrame)
        {
            Camera cam = holder.GetComponentInChildren<Camera>();
            Vector3 dir = cam != null && cam.enabled ? cam.transform.forward : holder.transform.forward;
            ThrowRpc(dir);
        }

        if (!IsServer) return;

        if (holder != null)
        {
            // Drop the ball (no throw) if the toy can't hold it anymore
            if (IsToyBusy(holder) || holder.CarriedItem != null)
            {
                Release(holder, Vector3.zero);
                return;
            }

            IsMoving = false;
            return;
        }

        // The holder disappeared (left the game): the ball falls
        if (netHolderId.Value != NoId)
        {
            Release(null, Vector3.zero);
            return;
        }

        // Is the ball still moving? (the Cat reads this)
        if (rb.linearVelocity.magnitude > stopSpeed)
        {
            stillTimer = 0f;
            IsMoving = true;
        }
        else
        {
            stillTimer += Time.deltaTime;
            if (stillTimer >= settleTime) IsMoving = false;
        }
    }

    // The ball follows the hand AFTER the toy and its hand have moved this frame
    private void LateUpdate()
    {
        if (!IsServer || !IsSpawned) return;

        Player holder = Holder;
        if (holder == null) return;

        // Robot: the ball stays on the palm
        RobotArm arm = holder.GetComponent<RobotArm>();
        if (arm != null)
        {
            transform.position = arm.HandHoldPosition;
            return;
        }

        // The toy has a Grab Point (hand, mouth...): the ball stays on it
        CarryController carry = holder.GetComponent<CarryController>();
        if (carry != null && carry.GrabPoint != null)
        {
            transform.position = carry.GrabPoint.position;
            return;
        }

        // Other toys: in front of the body
        Vector3 target = holder.transform.TransformPoint(holdOffset);
        float t = 1f - Mathf.Exp(-holdFollowSpeed * Time.deltaTime);
        transform.position = Vector3.Lerp(transform.position, target, t);
    }

    #endregion

    #region Throw / Release (server)

    // The owner of the holding toy sends this. Everybody can call an RPC like this,
    // so the server checks who sent it.
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ThrowRpc(Vector3 direction, RpcParams rpcParams = default)
    {
        Player holder = Holder;
        if (holder == null) return;
        if (rpcParams.Receive.SenderClientId != holder.OwnerClientId) return;
        if (IsToyBusy(holder)) return;

        if (direction.sqrMagnitude < 0.01f) direction = holder.transform.forward;
        direction = (direction.normalized + Vector3.up * throwUpBias).normalized;

        Release(holder, direction * throwSpeed);
    }

    // >>> NEW: SERVER. The day starts again (ToyRespawn calls it for the ball the toy holds): the toy lets it go and the
    // ball goes back to the place where it started
    public void ServerResetToStart()
    {
        if (!IsServer || !IsSpawned) return;

        if (IsHeld) Release(Holder, Vector3.zero);

        NetworkTransform netTransform = GetComponent<NetworkTransform>();
        if (netTransform != null && netTransform.CanCommitToTransform)
            netTransform.Teleport(startPosition, startRotation, transform.localScale);
        else
            transform.SetPositionAndRotation(startPosition, startRotation);

        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        IsMoving = false;
    }

    private void Release(Player thrower, Vector3 velocity)
    {
        netHolderId.Value = NoId;
        SetCollidersEnabled(true);

        rb.isKinematic = false;
        rb.linearVelocity = velocity;
        rb.angularVelocity = velocity.sqrMagnitude > 0.01f ? Random.insideUnitSphere * 5f : Vector3.zero;

        stillTimer = 0f;
        IsMoving = velocity.sqrMagnitude > 0.01f;

        if (velocity.sqrMagnitude > 0.01f) BallSfxRpc(0); // file: ball_throw

        // Don't hit the toy that threw it, for a moment
        if (thrower != null && velocity.sqrMagnitude > 0.01f)
        {
            Collider throwerCollider = thrower.GetComponent<Collider>();
            if (throwerCollider != null) StartCoroutine(IgnoreThrowerRoutine(throwerCollider));
        }
    }

    private IEnumerator IgnoreThrowerRoutine(Collider throwerCollider)
    {
        SetIgnore(throwerCollider, true);
        yield return new WaitForSeconds(throwIgnoreTime);
        SetIgnore(throwerCollider, false);
    }

    private void SetIgnore(Collider other, bool ignore)
    {
        if (other == null) return;
        foreach (Collider c in colliders)
            if (c != null) Physics.IgnoreCollision(c, other, ignore);
    }

    #endregion

    #region HUD

    private void OnGUI()
    {
        if (!showPrompt || !IsSpawned) return;

        Player holder = Holder;
        if (holder == null || !holder.IsOwner || IsToyBusy(holder)) return;
        if (ToyUIState.CanvasHud) { ToyHUD.Prompt("Carrying the ball   -   [E] Drop      [Right Mouse] Throw"); return; }

        GUI.matrix = Matrix4x4.identity; // other OnGUI scripts scale the matrix

        if (promptStyle == null)
        {
            promptStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 24,
                fontStyle = FontStyle.Bold
            };
            promptStyle.normal.textColor = Color.white;
        }

        // >>> CHANGED (item 1): E drops it, the right mouse button is only an extra (throw)
        const string text = "Carrying the ball   -   [E] Drop      [Right Mouse] Throw";
        Rect r = new Rect(0f, Screen.height - 200f, Screen.width, 50f);

        GUI.color = Color.black;
        GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, promptStyle);
        GUI.color = Color.white;
        GUI.Label(r, text, promptStyle);
    }

    #endregion
}