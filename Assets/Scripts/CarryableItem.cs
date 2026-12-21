using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// An item that needs 1 to 4 toys to lift it together (you set the number per item in the Inspector).
///
/// How it plays:
///   - A toy gets close and presses E: it "joins" the carry.
///   - The item only leaves the ground when the number of toys that joined reaches "Required Carriers".
///   - While it is lifted, it FLOATS IN FRONT of the toys carrying it (so it is in their camera view) and follows them.
///     Every carrier "holds" it in front of himself; with several toys the item stays where their hands meet
///     (4 toys standing around the blanket, facing it = it stays in the middle).
///     The Robot holds it with its hand, also in front of itself (RobotArm: Carry Offset), so it moves with the Robot.
///   - If one toy presses E again, walks too far away, plays dead, gets caught, etc., the item drops.
///
/// Prefab / scene object setup:
///   NetworkObject
///   NetworkTransform   (Authority Mode = Server, sync Position + Rotation)
///   NetworkRigidbody   (so the other players' copies don't fight physics)
///   Rigidbody          (Use Gravity ON; raise Mass so a single toy can't push a heavy item around)
///   Collider(s)        (not a trigger)
///   CarryableItem (this script)
///
/// The SERVER is the only one who moves the item and decides who carries it.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class CarryableItem : NetworkBehaviour
{
    // Every spawned item (used by the toys to find the nearest one)
    public static readonly List<CarryableItem> All = new List<CarryableItem>();

    [Header("Carry Rules")]
    [SerializeField] private string itemName = "Item";
    [Tooltip("How many toys must carry it together (1 to 4)")]
    [Range(1, 4)]
    [SerializeField] private int requiredCarriers = 1;
    [Tooltip("How close a toy must be to the item (measured from the edge of its collider) to see the prompt and join. Works from every direction")]
    [SerializeField] private float pickupRange = 2f;
    [Tooltip("How far above/below the item a toy can still join")]
    [SerializeField] private float verticalReach = 1.5f;
    [Tooltip("A toy that gets farther than this from the item drops out of the carry")]
    [SerializeField] private float breakDistance = 4f;

    [Header("While Carried (the item floats in front of the toys)")]
    [Tooltip("Gap between the toy and the NEAR edge of the item (the size of the item is added by itself). Small things: 0.3 - 0.5. Big things: 0.8 - 1")]
    [SerializeField] private float holdDistance = 0.6f;
    [Tooltip("Height of the CENTER of the item above the center of the toy's body. Small things on a desk: 0 or a little below (-0.2). Raise it to put the item on something high (the bed)")]
    [SerializeField] private float liftHeight = 0.15f;
    [Tooltip("How quickly the item follows the carriers (higher = tighter)")]
    [SerializeField] private float followSpeed = 10f;
    [Tooltip("Carriers' walking speed is multiplied by this while the item is lifted")]
    [Range(0.1f, 1f)]
    [SerializeField] private float carrySpeedMultiplier = 0.7f;

    [Header("While Carried: physics")]
    [Tooltip("ON: while it is carried the item is a real physical object that is pulled to the toys' hands. Walls, the bin and the toy box STOP it, it does not go through them. OFF: the old way (it floats and goes through everything)")]
    [SerializeField] private bool solidWhileCarried = true;
    [Tooltip("How strongly it is pulled to the hands (higher = tighter, but it can shake against a wall)")]
    [SerializeField] private float pullStrength = 12f;
    [Tooltip("The fastest it can move while carried (meters per second)")]
    [SerializeField] private float maxCarrySpeed = 12f;

    [Header("While Carried: pose (optional)")]
    [Tooltip("ON: while it is carried, the item turns to the pose below (the hanger stands up and the hoodie hangs down). OFF: it keeps the way it lies")]
    [SerializeField] private bool useCarryRotation = false;
    [Tooltip("The pose while carried, relative to the way the carrier looks. Hanger lying flat with the hoodie pointing forward: (90, 0, 0) makes it stand up and the hoodie hang down. If it turns the wrong way, try (-90, 0, 0)")]
    [SerializeField] private Vector3 carryEulerAngles = Vector3.zero;
    [Tooltip("How fast the item turns to the pose (degrees per second)")]
    [SerializeField] private float rotateSpeed = 360f;
    [Tooltip("ON: when it is put down, it goes back to the way it was lying before it was lifted. OFF: it keeps the carried pose")]
    [SerializeField] private bool restoreRotationOnDrop = false;

    // Shared state (only the server writes these)
    private readonly NetworkVariable<int> netCarrierCount = new NetworkVariable<int>(0);
    private readonly NetworkVariable<bool> netLifted = new NetworkVariable<bool>(false);

    // Server only
    private readonly List<Player> carriers = new List<Player>();
    private Vector3 liftExtents; // half size of the item when it was lifted
    private Quaternion rotationBeforeLift;
    private bool physicalLift;      // this lift is driven by physics
    private bool gravityBeforeLift;
    private RigidbodyConstraints constraintsBeforeLift;

    private Rigidbody rb;
    private Collider[] colliders;

    // Read-only info (works on every machine because it reads the synced values)
    public string ItemName => itemName;
    public int RequiredCarriers => requiredCarriers;
    public int CarrierCount => netCarrierCount.Value;
    public bool IsLifted => netLifted.Value;
    public float PickupRange => pickupRange;
    public float SpeedMultiplier => carrySpeedMultiplier;
    public bool CanBeJoined => !netLifted.Value && netCarrierCount.Value < requiredCarriers;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        colliders = GetComponentsInChildren<Collider>();
    }

    private void OnValidate()
    {
        // The server accepts a join from a bit farther than the client check (network delay),
        // so the break distance must be bigger than that or the toy would drop right after joining
        breakDistance = Mathf.Max(breakDistance, pickupRange * 1.6f);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);

        if (IsServer)
        {
            foreach (Player p in carriers)
                if (p != null) p.ServerClearCarrying(NetworkObjectId);
            carriers.Clear();
        }

        base.OnNetworkDespawn();
    }

    #region Server logic

    private void Update()
    {
        if (!IsServer || !IsSpawned) return;

        // 1. Drop every carrier that can't carry anymore
        bool changed = false;
        for (int i = carriers.Count - 1; i >= 0; i--)
        {
            Player p = carriers[i];

            bool drop = p == null || !p.IsSpawned || p.IsBusyForCarry()
                        || !p.TryGetCarryReach(this, out Vector3 reachPoint, out float reachRange)
                        || FlatDistanceTo(reachPoint) > p.CarryBreakDistance(breakDistance);
            if (!drop) continue;

            carriers.RemoveAt(i);
            if (p != null) p.ServerClearCarrying(NetworkObjectId);
            changed = true;
        }
        if (changed) netCarrierCount.Value = carriers.Count;

        // 2. Lift when there are enough toys, drop when somebody leaves
        bool enough = carriers.Count >= requiredCarriers;
        if (enough && !netLifted.Value) BeginLift();
        else if (!enough && netLifted.Value) EndLift();

        // 3. Float in front of the carriers
        if (netLifted.Value) FollowCarriers();
        else FreezeWhenResting();
    }

    // The skateboard does NOT push the frozen items, and the items do not block it: the board simply slides past them.
    // (Toys still collide with the items normally.)
    private void OnCollisionEnter(Collision collision)
    {
        if (!IsServer) return;
        if (collision.collider.GetComponentInParent<Skateboard>() == null) return;

        if (colliders == null || colliders.Length == 0) colliders = GetComponentsInChildren<Collider>();
        foreach (Collider mine in colliders)
            if (mine != null) Physics.IgnoreCollision(collision.collider, mine, true);
    }

    // Nobody carries it and it lies still: it becomes solid and fixed, so the toys can NOT push it around.
    // It is free again the moment a toy lifts it (BeginLift), and falls normally when it is put down (EndLift).
    private float restTime;
    private void FreezeWhenResting()
    {
        if (rb.isKinematic || carriers.Count > 0) { restTime = 0f; return; }

        restTime = rb.linearVelocity.sqrMagnitude < 0.0025f ? restTime + Time.deltaTime : 0f;
        if (restTime < 0.5f) return;

        restTime = 0f;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.isKinematic = true;
    }

    // Called by the toy's RPC (on the server). Returns true if the toy joined.
    public bool ServerTryJoin(Player p)
    {
        if (!IsServer || p == null) return false;
        if (netLifted.Value) return false;
        if (carriers.Contains(p)) return false;
        if (carriers.Count >= requiredCarriers) return false;

        // The toy (or the Robot's hand) must be close enough. A bit of extra distance because of the network delay
        if (!p.TryGetCarryReach(this, out Vector3 reachPoint, out float reachRange)) return false;
        if (!IsInReach(reachPoint, reachRange * 1.5f)) return false;

        carriers.Add(p);
        netCarrierCount.Value = carriers.Count;
        return true;
    }

    // A toy chose to let go
    public void ServerRemove(Player p)
    {
        if (!IsServer) return;

        if (carriers.Remove(p))
            netCarrierCount.Value = carriers.Count;

        if (p != null) p.ServerClearCarrying(NetworkObjectId);
    }

    private void BeginLift()
    {
        restTime = 0f;
        liftExtents = GetBounds().extents;
        rotationBeforeLift = transform.rotation;

        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;

        physicalLift = solidWhileCarried && HasUsableCollider();
        if (physicalLift)
        {
            gravityBeforeLift = rb.useGravity;
            constraintsBeforeLift = rb.constraints;
            rb.isKinematic = false;
            rb.useGravity = false;
            rb.constraints = RigidbodyConstraints.FreezeRotation;
        }
        else
        {
            rb.isKinematic = true;
        }
        netLifted.Value = true;
    }

    private void EndLift()
    {
        netLifted.Value = false;
        if (physicalLift)
        {
            rb.useGravity = gravityBeforeLift;
            rb.constraints = constraintsBeforeLift;
            physicalLift = false;
        }
        rb.isKinematic = false;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;

        if (useCarryRotation && restoreRotationOnDrop) transform.rotation = rotationBeforeLift;
    }

    private void FollowCarriers()
    {
        if (!physicalLift)
        {
            Vector3 target = HoldPoint();
            float t = 1f - Mathf.Exp(-followSpeed * Time.deltaTime);
            transform.position = Vector3.Lerp(transform.position, target, t);
        }

        if (useCarryRotation)
        {
            Quaternion pose = Quaternion.Euler(0f, CarriersYaw(), 0f) * Quaternion.Euler(carryEulerAngles);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, pose, rotateSpeed * Time.deltaTime);
        }
    }

    // Physical carry: the item is pulled to the hands with a velocity, so the physics engine stops it at solid objects
    private void FixedUpdate()
    {
        if (!IsServer || !IsSpawned || !netLifted.Value || !physicalLift || rb.isKinematic) return;

        Vector3 toHands = HoldPoint() - rb.position;
        Vector3 velocity = toHands * pullStrength;
        rb.linearVelocity = Vector3.ClampMagnitude(velocity, maxCarrySpeed);
        rb.angularVelocity = Vector3.zero;
    }

    // An item with only concave Mesh Colliders / triggers cannot be a moving physical object
    private bool HasUsableCollider()
    {
        foreach (Collider c in GetComponentsInChildren<Collider>())
        {
            if (c == null || c.isTrigger) continue;
            MeshCollider mc = c as MeshCollider;
            if (mc != null && !mc.convex) continue;
            return true;
        }
        return false;
    }

    // The direction the carriers look (average). If they look at each other it stays as it is
    private float CarriersYaw()
    {
        Vector3 sum = Vector3.zero;
        foreach (Player p in carriers)
        {
            if (p == null) continue;
            Vector3 f = p.transform.forward;
            f.y = 0f;
            if (f.sqrMagnitude > 0.001f) sum += f.normalized;
        }

        if (sum.sqrMagnitude < 0.01f) return transform.eulerAngles.y;
        return Mathf.Atan2(sum.x, sum.z) * Mathf.Rad2Deg;
    }

    // Where the center of the item is held: the average of the places every carrier "holds" it
    private Vector3 HoldPoint()
    {
        Vector3 sum = Vector3.zero;
        int count = 0;

        foreach (Player p in carriers)
        {
            if (p == null) continue;

            Vector3 forward = p.transform.forward;
            forward.y = 0f;
            forward = forward.sqrMagnitude < 0.001f ? Vector3.forward : forward.normalized;

            // Only the half size of the item IN THE DIRECTION the toy looks is added (a long pen held sideways stays close)
            float halfSizeAhead = Mathf.Abs(forward.x) * liftExtents.x + Mathf.Abs(forward.z) * liftExtents.z;

            Vector3 anchor;
            RobotArm arm = p.GetComponent<RobotArm>();
            if (arm != null)
            {
                // The Robot holds the item with its hand, in front of itself (RobotArm: Carry Offset).
                // The item moves WITH the Robot, it does not stay at the place where the hand grabbed it
                anchor = arm.GetCarryHoldPosition(halfSizeAhead);
            }
            else
            {
                CarryController cc = p.GetComponent<CarryController>();
                if (cc != null && cc.GrabPoint != null)
                {
                    // The toy has a grab point (hand, mouth...): the item is held there
                    anchor = cc.GrabPoint.position;
                    if (cc.GrabPointAtItemEdge) anchor += forward * halfSizeAhead;
                }
                else
                {
                    // In front of the toy (in the direction it looks), a bit higher than its body center
                    anchor = p.transform.position + forward * (holdDistance + halfSizeAhead) + Vector3.up * liftHeight;
                }
            }

            sum += anchor;
            count++;
        }

        return count > 0 ? sum / count : transform.position;
    }

    #endregion

    #region Distance helpers (used by the toys on every machine)

    private Bounds GetBounds()
    {
        if (colliders == null || colliders.Length == 0)
            colliders = GetComponentsInChildren<Collider>();

        if (colliders.Length == 0) return new Bounds(transform.position, Vector3.one);

        Bounds b = colliders[0].bounds;
        for (int i = 1; i < colliders.Length; i++) b.Encapsulate(colliders[i].bounds);
        return b;
    }

    // The point of the item closest to a position (used by the Robot's hand to aim at the item)
    public Vector3 ClosestPoint(Vector3 position)
    {
        return GetBounds().ClosestPoint(position);
    }

    // Horizontal distance from a point to the edge of the item (0 if the point is over / inside the item)
    public float FlatDistanceTo(Vector3 pos)
    {
        Bounds b = GetBounds();
        Vector3 closest = b.ClosestPoint(new Vector3(pos.x, b.center.y, pos.z));
        return Vector2.Distance(new Vector2(closest.x, closest.z), new Vector2(pos.x, pos.z));
    }

    // Close enough from ANY direction (it does not matter where the camera looks)
    public bool IsInReach(Vector3 pos, float range)
    {
        Bounds b = GetBounds();
        if (Mathf.Abs(pos.y - b.center.y) > b.extents.y + verticalReach) return false;
        return FlatDistanceTo(pos) <= range;
    }

    // While a toy carries the item they must not collide with it (so it doesn't shove them around)
    public void SetCollisionWith(Collider other, bool ignore)
    {
        if (other == null) return;
        if (colliders == null || colliders.Length == 0)
            colliders = GetComponentsInChildren<Collider>();

        foreach (Collider c in colliders)
            if (c != null) Physics.IgnoreCollision(other, c, ignore);
    }

    #endregion

    private void OnDrawGizmosSelected()
    {
        // Yellow box = how close a toy must get to see the prompt and join
        Collider[] cols = GetComponentsInChildren<Collider>();
        if (cols.Length == 0) return;

        Bounds b = cols[0].bounds;
        for (int i = 1; i < cols.Length; i++) b.Encapsulate(cols[i].bounds);

        Gizmos.color = Color.yellow;
        Gizmos.DrawWireCube(b.center, b.size + new Vector3(pickupRange * 2f, 0f, pickupRange * 2f));
    }
}