using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Carrying items together (E). An item (CarryableItem) needs 1-4 toys; it lifts when enough toys joined.
///   E near an item : join the carrying      E again : let go
/// The ball (ThrowableBall) works with the same E: pick it up, E again drops it.
/// The Robot carries with its extended hand (RobotArm), not with its body.
/// Task items (TaskItem) can add a rule: some items are only for the Fairy (the hanger).
/// A toy keeps the item while it jumps, while it climbs on the Giraffe, and the Fairy keeps it while she flies.
/// Goes on EVERY toy prefab.
/// </summary>
public class CarryController : ToyAbility
{
    [Header("Carrying (E key)")]
    [Tooltip("Shows the 'Press E to carry...' text at the bottom of the screen")]
    [SerializeField] private bool showCarryPrompt = true;

    [Header("Grab point (optional)")]
    [Tooltip("An empty object that marks WHERE this toy holds an item: a hand, the Giraffe's mouth, the front of the body. Put it as a child of the hand / mouth bone so it moves with the animation. Empty = the item is held in front of the toy (Hold Distance and Lift Height on the item). The Robot uses its own hand (RobotArm)")]
    [SerializeField] private Transform grabPoint;
    [Tooltip("ON: the item is pushed forward by half of its size, so the grab point touches the NEAR edge of the item. OFF: the CENTER of the item sits on the grab point")]
    [SerializeField] private bool grabPointAtItemEdge = true;

    // The item this toy is helping to carry (NoId = none)
    private readonly NetworkVariable<ulong> carryingItemId = new NetworkVariable<ulong>(Player.NoId);

    // Every machine keeps a reference to the item this toy is carrying
    private CarryableItem carriedItem;

    // The Robot's hand (null on the other toys)
    private RobotArm robotArm;

    // >>> NEW (inventory): the bag for the small items (null if the prefab has no ToyInventory)
    private ToyInventory inventory;

    private GUIStyle promptStyle;

    // The item this toy is carrying right now (null if none). Works on every machine.
    public CarryableItem CarriedItem
    {
        get
        {
            // If the reference was not set yet (the item spawned a moment later), find it now
            if (carriedItem == null && carryingItemId.Value != Player.NoId)
                carriedItem = ResolveItem(carryingItemId.Value);
            return carriedItem;
        }
    }

    // Where this toy holds items (null = in front of the toy)
    public Transform GrabPoint => grabPoint;
    public bool GrabPointAtItemEdge => grabPointAtItemEdge;

    // Selected toy: shows the grab point in the Scene view
    private void OnDrawGizmosSelected()
    {
        if (grabPoint == null) return;
        Gizmos.color = new Color(1f, 0.6f, 0.1f, 0.9f);
        Gizmos.DrawWireSphere(grabPoint.position, 0.08f);
        Gizmos.DrawLine(grabPoint.position, grabPoint.position + transform.forward * 0.25f);
    }

    public bool IsCarrying => carryingItemId.Value != Player.NoId;
    public bool IsCarryingLifted => CarriedItem != null && CarriedItem.IsLifted;

    private void Awake()
    {
        robotArm = GetComponent<RobotArm>();
        inventory = GetComponent<ToyInventory>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        carryingItemId.OnValueChanged += OnCarryingChanged;

        // Players who join late: find the item that is already being carried
        carriedItem = ResolveItem(carryingItemId.Value);
    }

    public override void OnNetworkDespawn()
    {
        carryingItemId.OnValueChanged -= OnCarryingChanged;
        base.OnNetworkDespawn();
    }

    private CarryableItem ResolveItem(ulong id)
    {
        NetworkObject obj = Toy.Resolve(id);
        return obj != null ? obj.GetComponent<CarryableItem>() : null;
    }

    private void Update()
    {
        if (!Toy.CanAct) return;

        if (Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame)
        {
            HandleCarryInput();
        }
    }

    // Where the reach to an item is measured from, and how close that point must be to the item.
    //   Normal toys : their body, using the item's Pickup Range.
    //   Robot       : before it holds the item, the point its extended hand is aiming at (Grab Radius).
    //                 Once it holds the item, the carry point in front of the Robot, because the item moves
    //                 with the Robot (the old aim point would be left behind).
    //                 With the hand pulled back it can't hold (returns false).
    public bool TryGetCarryReach(CarryableItem item, out Vector3 point, out float range)
    {
        if (robotArm != null)
        {
            point = IsCarrying ? robotArm.GetCarryHoldPosition(0f) : robotArm.AimPoint;
            range = robotArm.GrabRadius;
            return robotArm.IsExtended;
        }

        point = transform.position;
        range = item.PickupRange;
        return true;
    }

    // How far this toy can get from the item before it drops out of the carry.
    // The Robot holds from a distance, so its limit follows the reach of its arm.
    public float CarryBreakDistance(float defaultDistance)
    {
        return robotArm != null ? robotArm.MaxReach * 1.25f : defaultDistance;
    }

    // >>> NEW (items 1-2): the item or the ball this toy would pick up with E right now (the nearer one wins).
    // The Robot never picks a ball with its body: it uses its hand (RobotArm).
    private void ChooseTarget(out CarryableItem item, out ThrowableBall ball)
    {
        item = FindNearestCarryable();
        ball = null;

        if (robotArm != null || Toy.CarriedItem != null) return;

        ball = ThrowableBall.FindNearBody(transform.position);
        if (ball == null || item == null) return;

        // Both are in reach: the nearer one
        float itemDistance = float.MaxValue;
        if (TryGetCarryReach(item, out Vector3 reachPoint, out float reachRange))
            itemDistance = item.FlatDistanceTo(reachPoint);

        if (ball.DistanceTo(transform.position) < itemDistance) item = null;
        else ball = null;
    }

    // >>> NEW (inventory): the small item (it goes into the bag) is nearer than the item or ball that E would pick up
    private bool StorableWins(CarryableItem item, ThrowableBall ball, out StorableItem small)
    {
        small = null;
        if (inventory == null || !inventory.TryGetStorable(out StorableItem found, out float foundDistance)) return false;

        float otherDistance = float.MaxValue;
        if (item != null && TryGetCarryReach(item, out Vector3 reachPoint, out float reachRange))
            otherDistance = item.FlatDistanceTo(reachPoint);
        else if (ball != null)
            otherDistance = ball.DistanceTo(transform.position);

        if (foundDistance > otherDistance) return false;

        small = found;
        return true;
    }

    // E: if the toy holds a ball -> drop it. If already helping to carry something -> let go.
    // Otherwise pick up the nearest item (or ball).
    private void HandleCarryInput()
    {
        // >>> CHANGED (items 1-2): E also drops the ball the toy holds
        ThrowableBall heldBall = ThrowableBall.GetHeldBy(Toy);
        if (heldBall != null)
        {
            heldBall.RequestDrop();
            return;
        }

        if (IsCarrying)
        {
            LeaveCarryRpc();
            return;
        }

        // A toy that is flying or riding the Giraffe can't pick up a NEW item
        if (Toy.IsFlightActive() || Toy.IsFlying() || Toy.IsClimbing()) return;

        // >>> CHANGED (items 1-2): the ball is picked up with E like every other item
        ChooseTarget(out CarryableItem item, out ThrowableBall ball);

        // >>> NEW (inventory): a small item that is nearer goes into the bag
        if (StorableWins(item, ball, out StorableItem small))
        {
            if (!inventory.IsFull) inventory.RequestStore(small);
            return;
        }

        if (item != null) JoinCarryRpc(item.NetworkObjectId);
        else if (ball != null) ball.RequestBodyPickup(Toy);
        // >>> NEW (inventory): nothing to pick up: give from the bag (a fallen teammate, the hamster cage...)
        else if (inventory != null && inventory.HasGiveTarget) inventory.RequestGive();
    }

    // The nearest item this toy could join right now (null if none is close enough)
    private CarryableItem FindNearestCarryable()
    {
        CarryableItem best = null;
        float bestDist = float.MaxValue;

        foreach (CarryableItem item in CarryableItem.All)
        {
            if (item == null || !item.CanBeJoined) continue;
            if (item.TryGetComponent(out StorableItem _)) continue; // >>> NEW: small items go into the bag, not in the hands
            if (!Toy.CanCarry(item)) continue; // e.g. only the Fairy can carry the hanger
            if (!TryGetCarryReach(item, out Vector3 reachPoint, out float reachRange)) continue;
            if (!item.IsInReach(reachPoint, reachRange)) continue;

            float d = item.FlatDistanceTo(reachPoint);
            if (d < bestDist)
            {
                best = item;
                bestDist = d;
            }
        }
        return best;
    }

    // The nearest item close to the BODY (not the hand). Used to guide the Robot when its hand is not out
    private CarryableItem FindNearestByBody()
    {
        CarryableItem best = null;
        float bestDist = float.MaxValue;

        foreach (CarryableItem item in CarryableItem.All)
        {
            if (item == null || !item.CanBeJoined || !Toy.CanCarry(item)) continue;
            if (item.TryGetComponent(out StorableItem _)) continue; // >>> NEW: small items go into the bag
            if (!item.IsInReach(transform.position, item.PickupRange + 1.5f)) continue;

            float d = item.FlatDistanceTo(transform.position);
            if (d < bestDist)
            {
                best = item;
                bestDist = d;
            }
        }
        return best;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void JoinCarryRpc(ulong itemNetId)
    {
        if (IsCarrying || IsBusyForCarry()) return;

        CarryableItem item = ResolveItem(itemNetId);
        if (item == null) return;
        if (!Toy.CanCarry(item)) return; // the server checks the rule too
        if (item.TryGetComponent(out StorableItem _)) return; // >>> NEW: small items go into the bag

        if (item.ServerTryJoin(Toy))
            carryingItemId.Value = itemNetId;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void LeaveCarryRpc()
    {
        CarryableItem item = ResolveItem(carryingItemId.Value);
        if (item != null) item.ServerRemove(Toy);
        else carryingItemId.Value = Player.NoId;
    }

    // Called by the CarryableItem (on the server) when this toy is no longer carrying it
    public void ServerClearCarrying(ulong itemId)
    {
        if (!IsServer) return;
        if (carryingItemId.Value == itemId) carryingItemId.Value = Player.NoId;
    }

    // Used by the CarryableItem (server): a toy that is doing something else can't carry.
    // Jumping, flying (the Fairy) and CLIMBING on the Giraffe do NOT make a toy busy: it keeps the item.
    // The Robot can't carry when its hand is pulled back (it lets go of the item).
    public bool IsBusyForCarry()
    {
        return Toy.IsPlayingDead() || Toy.IsCaught() || Toy.IsFrozenOutside || Toy.IsDeadSpectator()
               || (robotArm != null && !robotArm.IsExtended);
    }

    // Runs on every machine when this toy starts / stops carrying an item
    private void OnCarryingChanged(ulong oldId, ulong newId)
    {
        CarryableItem oldItem = ResolveItem(oldId);
        CarryableItem newItem = ResolveItem(newId);

        // The owner simulates its own toy, so it must ignore the item's colliders while carrying it
        if (IsOwner)
        {
            if (oldItem != null) oldItem.SetCollisionWith(Toy.BodyCollider, false);
            if (newItem != null) newItem.SetCollisionWith(Toy.BodyCollider, true);
        }

        carriedItem = newItem;
    }

    #region On-screen prompt (only for the owner)

    private string GetCarryPrompt()
    {
        // >>> CHANGED (item 1): while the toy holds the ball, the ball shows its own text ("[E] Drop  [Right Mouse] Throw")
        if (ThrowableBall.GetHeldBy(Toy) != null) return null;

        CarryableItem current = CarriedItem;
        if (IsCarrying && current != null)
        {
            if (current.IsLifted)
                return $"Carrying {current.ItemName}   -   [E] Drop";

            return $"{current.ItemName}: waiting for helpers {current.CarrierCount}/{current.RequiredCarriers}   -   [E] Cancel";
        }

        if (Toy.IsFlightActive() || Toy.IsFlying() || Toy.IsClimbing()) return null;

        // >>> CHANGED (items 1-2): the item or the ball, whichever is nearer
        ChooseTarget(out CarryableItem near, out ThrowableBall nearBall);

        // >>> NEW (inventory): the small item that goes into the bag
        if (StorableWins(near, nearBall, out StorableItem small))
        {
            if (inventory.IsFull) return $"Your bag is full ({inventory.Count}/{inventory.Capacity})   -   [G] Drop";
            return $"[E] Put {small.DisplayName} in the bag   ({inventory.Count}/{inventory.Capacity})";
        }

        if (near == null && nearBall != null) return "[E] Pick up the ball";

        if (near == null)
        {
            // >>> NEW (inventory): a fallen teammate or a place that wants something from the bag
            if (inventory != null && inventory.HasGiveTarget) return inventory.GiveLabel;

            // The Robot grabs with its hand: if an item is close but the hand is not out, say what to do
            if (robotArm != null)
            {
                CarryableItem close = FindNearestByBody();
                if (close != null)
                    return $"{close.ItemName} is close:   [F] extend your hand, aim at it, then [E] grab";
            }
            return null;
        }

        // The Robot grabs with its hand
        if (robotArm != null)
            return $"[E] Grab {near.ItemName} with the hand   ({near.CarrierCount}/{near.RequiredCarriers} toys needed)";

        if (near.RequiredCarriers <= 1)
            return $"[E] Pick up {near.ItemName}";

        return $"[E] Carry {near.ItemName}   ({near.CarrierCount}/{near.RequiredCarriers} toys needed)";
    }

    private void OnGUI()
    {
        if (!showCarryPrompt || !IsSpawned || !IsOwner) return;
        if (!Toy.CanAct) return;

        string text = GetCarryPrompt();
        if (string.IsNullOrEmpty(text)) return;
        if (ToyUIState.CanvasHud) { ToyHUD.Prompt(text); return; }

        GUI.matrix = Matrix4x4.identity; // other OnGUI scripts (the connection menu) scale the matrix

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

        Rect r = new Rect(0f, Screen.height - 140f, Screen.width, 50f);

        GUI.color = Color.black; // simple shadow so the text is readable on any background
        GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, promptStyle);
        GUI.color = Color.white;
        GUI.Label(r, text, promptStyle);
    }

    #endregion
}