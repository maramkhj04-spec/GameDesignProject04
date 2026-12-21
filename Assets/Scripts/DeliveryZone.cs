using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// An area where a task item is put down: the bed (blanket, pillows), the pencil box, the bin, the toy box,
/// the wardrobe handle... When an accepted item is released inside the area, the zone takes it and advances a task step.
///
/// How a delivery works (all on the SERVER):
///   1. The item must be of the kind the zone accepts (Accepted Item Id), the zone must not be full,
///      and its "Requires Step" (if any) must be done.
///   2. The item must have been carried, and nobody holds it now (it was released inside the area).
///   3. After a short "Settle Seconds" the zone accepts it:
///        LockOnSurface: the item rests ON TOP of what is under it (pillow on the mattress, trash in the bin) and is fixed there
///                      (RECOMMENDED: it never ends up inside the bed or the bin)
///        LockInPlace : the item snaps to the next snap point exactly (use it for a precise spot, like the wardrobe handle)
///        Consume     : the item disappears (trash in the bin)
///        CountOnly   : the item only counts once and stays free (the hoodie pulled out from under the bed)
///   4. TaskManager.ServerAddProgress(Step Id) is called.
///
/// Setup: an empty GameObject with BoxCollider (the box is the area, it is made a trigger), NetworkObject, DeliveryZone.
/// Make the box a bit BIGGER than the target (players drop things roughly above it).
/// Do NOT make the zone a child of a carryable item (its box would change that item's size). Put it on its own.
/// </summary>
[RequireComponent(typeof(BoxCollider))]
public class DeliveryZone : NetworkBehaviour
{
    public enum DeliveryMode { LockInPlace, Consume, CountOnly, LockOnSurface }

    public static readonly List<DeliveryZone> All = new List<DeliveryZone>();

    [Header("What it accepts")]
    [Tooltip("The Item Id (TaskItem) it accepts. Example: pillow")]
    [SerializeField] private string acceptedItemId = "item";
    [Tooltip("How many items it takes in total (2 pillows = 2)")]
    [SerializeField] private int capacity = 1;
    [Tooltip("Optional: the zone only works after this task step is done (pillows only after the blanket). Empty = always works")]
    [SerializeField] private string requiresStepId = "";

    [Header("Task progress")]
    [Tooltip("The step (TaskManager) that moves forward for every item delivered here. Example: pillows")]
    [SerializeField] private string stepId = "";

    [Header("What happens to the item")]
    [SerializeField] private DeliveryMode mode = DeliveryMode.LockInPlace;
    [Tooltip("The 1st item goes to point 1, the 2nd to point 2... With LockOnSurface only the position across and the turn matter, the height is found by itself. Empty = the item stays where it was put")]
    [SerializeField] private List<Transform> snapPoints = new List<Transform>();
    [Tooltip("Extra turn (degrees around the vertical axis) applied to the item when it is put down. If the pillow lies lengthwise instead of across the bed, try 90 or -90")]
    [SerializeField] private float extraYaw = 0f;
    [Tooltip("LockOnSurface: lifts the item a little above the surface. If the item looks sunk into the bed, raise it (0.05, 0.1...)")]
    [SerializeField] private float surfaceExtraHeight = 0.02f;
    [Tooltip("The item must be released for this long before it is accepted. Use a tiny value (0.05) for high zones, so the item doesn't fall out")]
    [SerializeField] private float settleSeconds = 0.2f;

    [Header("Opening (bin, toy box)")]
    [Tooltip("ON: the item is only taken when its CENTER is above the opening (inside the box, seen from above). An item held to the side of the bin or toy box, or pushed through its wall, is not taken. Use it with a box that covers only the OPENING")]
    [SerializeField] private bool dropFromAboveOnly = false;

    [Header("Feedback")]
    [Tooltip("Shown above the zone to the toy that carries a matching item (TaskUI)")]
    [SerializeField] private string hintText = "Put it here";
    [Tooltip("These objects appear after the first delivery (the hoodie on the hanger). Keep them switched off in the scene")]
    [SerializeField] private List<GameObject> showAfterFirstDelivery = new List<GameObject>();
    [Tooltip("One object per delivery: the 1st appears with the 1st item, the 2nd with the 2nd... (the made pillows). Keep them switched off in the scene")]
    [SerializeField] private List<GameObject> showPerDelivery = new List<GameObject>();
    [SerializeField] private AudioClip deliveredClip;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;
    [Tooltip("Noise made when something is put down here, the Cat hears it within this range (GDD: loud tasks draw the Cat). 0 = silent")]
    [SerializeField] private float noiseRadius = 0f;

    [Header("Testing")]
    [Tooltip("ON: the Console tells you why this zone does not take an item (wrong Item Id, not carried, waiting for a step...). Turn it on for a zone that does not work")]
    [SerializeField] private bool debugWhyNotTaken = false;

    private readonly NetworkVariable<int> netCount = new NetworkVariable<int>(0);

    private BoxCollider box;
    private readonly HashSet<TaskItem> counted = new HashSet<TaskItem>(); // server
    private float pollTimer;
    private float nextWhyLog;

    public string HintText => hintText;
    public Vector3 Center => box != null ? box.transform.TransformPoint(box.center) : transform.position;
    public int Count => netCount.Value;
    public bool IsFull => netCount.Value >= capacity;

    private void Awake()
    {
        box = GetComponent<BoxCollider>();
        box.isTrigger = true;

        // A zone that is not a network object is never registered: no hint, and it takes nothing
        NetworkObject own = GetComponent<NetworkObject>();
        NetworkObject parent = GetComponentInParent<NetworkObject>(true);
        if (own == null && parent == null)
            Debug.LogError($"DeliveryZone '{name}': this object has NO NetworkObject component. Add one, otherwise the zone shows no hint and takes nothing.", this);
        else if (own == null)
            Debug.LogWarning($"DeliveryZone '{name}': it has no NetworkObject of its own and depends on its parent '{parent.name}'. If the parent is switched off or never spawns, this zone never works. Put the zone at the root of the scene with its own NetworkObject.", this);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        if (IsServer) ValidateStepIds();

        if (debugWhyNotTaken)
            Debug.Log($"DeliveryZone '{name}': REGISTERED (accepts Item Id '{acceptedItemId}', capacity {capacity}, step '{stepId}', requires step '{requiresStepId}')", this);
    }

    // Tells you in the Console if a Step Id in this zone does not exist (the most common mistake)
    private void ValidateStepIds()
    {
        TaskManager tm = TaskManager.Instance;
        if (tm == null) return;

        if (!string.IsNullOrEmpty(stepId) && !tm.HasStep(stepId))
            Debug.LogError($"DeliveryZone '{name}': the Step Id '{stepId}' does not exist. Valid step ids: {tm.StepIdsText()}", this);

        if (!string.IsNullOrEmpty(requiresStepId) && !tm.HasStep(requiresStepId))
            Debug.LogError($"DeliveryZone '{name}': the Requires Step Id '{requiresStepId}' does not exist. Valid step ids: {tm.StepIdsText()}", this);

        if (string.IsNullOrEmpty(stepId))
            Debug.LogWarning($"DeliveryZone '{name}': this zone has NO Step Id, so delivering here will not move any task. Type the Step Id in the Inspector.", this);
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    private bool Matches(TaskItem item)
    {
        return string.Equals(item.ItemId, (acceptedItemId ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private bool PrerequisiteDone()
    {
        if (string.IsNullOrEmpty(requiresStepId)) return true;
        TaskManager tm = TaskManager.Instance;
        return tm != null && tm.IsStepDone(requiresStepId);
    }

    /// <summary>Used by TaskUI: would this zone take the item the player is carrying right now?</summary>
    public bool WantsItem(TaskItem item)
    {
        if (item == null || item.IsDelivered) return false;
        if (!Matches(item) || IsFull) return false;
        return PrerequisiteDone();
    }

    private void Update()
    {
        // Every machine: show the objects that appear after a delivery (the hoodie on the hanger)
        bool show = netCount.Value > 0;
        for (int i = 0; i < showAfterFirstDelivery.Count; i++)
        {
            GameObject g = showAfterFirstDelivery[i];
            if (g != null && g.activeSelf != show) g.SetActive(show);
        }

        // >>> NEW: object number i appears when at least i+1 items were delivered (and disappears again after a reset)
        for (int i = 0; i < showPerDelivery.Count; i++)
        {
            GameObject g = showPerDelivery[i];
            bool showThis = netCount.Value > i;
            if (g != null && g.activeSelf != showThis) g.SetActive(showThis);
        }

        if (debugWhyNotTaken && IsSpawned) HintDebug();

        if (!IsServer || !IsSpawned) return;

        pollTimer -= Time.deltaTime;
        if (pollTimer > 0f) return;
        pollTimer = 0.1f;

        CheckForItems();
    }

    #region Debug: why is the hint not shown?

    private float hintDebugTimer;

    // The task item the local player holds up right now (the same one TaskUI uses to draw the hint)
    private static TaskItem LocalHeldTaskItem()
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || nm.LocalClient == null || nm.LocalClient.PlayerObject == null) return null;

        Player p = nm.LocalClient.PlayerObject.GetComponent<Player>();
        if (p == null || p.CarriedItem == null || !p.CarriedItem.IsLifted) return null;

        return p.CarriedItem.GetComponent<TaskItem>();
    }

    // Runs on EVERY machine (the hint is drawn on the screen of the player who carries the item)
    private void HintDebug()
    {
        hintDebugTimer -= Time.deltaTime;
        if (hintDebugTimer > 0f) return;

        TaskItem held = LocalHeldTaskItem();
        if (held == null) return;

        // Only zones close to the player talk, so the log is not flooded
        if (Vector3.Distance(held.transform.position, Center) > 8f) return;
        hintDebugTimer = 3f;

        string why;
        if (held.IsDelivered) why = "the item is already delivered";
        else if (!Matches(held)) why = $"ITEM ID MISMATCH: you carry '{held.ItemId}' but this zone accepts '{acceptedItemId}'";
        else if (IsFull) why = $"the zone is FULL ({netCount.Value}/{capacity})";
        else if (!PrerequisiteDone()) why = $"waiting for the step '{requiresStepId}' (Requires Step Id)";
        else why = null;

        if (why == null)
            Debug.Log($"DeliveryZone '{name}': it WANTS '{held.name}', the hint must be on your screen. Put the item down INSIDE the green box.", this);
        else
            Debug.Log($"DeliveryZone '{name}': it does NOT want '{held.name}' -> {why}", this);
    }

    #endregion

    #region Server: take the items

    private void CheckForItems()
    {
        if (IsFull) return;

        if (!PrerequisiteDone())
        {
            WhyNot($"waiting: the step '{requiresStepId}' must be done first");
            return;
        }

        Vector3 center = box.transform.TransformPoint(box.center);
        Vector3 half = Vector3.Scale(box.size, box.transform.lossyScale) * 0.5f;
        Collider[] hits = Physics.OverlapBox(center, half, box.transform.rotation, ~0, QueryTriggerInteraction.Ignore);

        List<TaskItem> seen = new List<TaskItem>();
        for (int i = 0; i < hits.Length; i++)
        {
            TaskItem item = hits[i].GetComponentInParent<TaskItem>();
            if (item == null || seen.Contains(item)) continue;
            seen.Add(item);

            if (IsFull) return;
            if (!item.IsSpawned || item.IsDelivered) continue;

            if (!Matches(item))
            {
                WhyNot($"'{item.name}' is inside but its Item Id is '{item.ItemId}' and this zone accepts '{acceptedItemId}'");
                continue;
            }

            if (counted.Contains(item)) continue;

            if (dropFromAboveOnly && !CenterOverOpening(item))
            {
                WhyNot($"'{item.name}' touches the box but its center is not above the opening (drop it from above, over the opening)");
                continue;
            }

            if (!item.WasCarried)
            {
                WhyNot($"'{item.name}' is inside but was never carried (lift it with E and put it down inside the zone)");
                continue;
            }

            if (item.IdleTime < settleSeconds)
            {
                WhyNot($"'{item.name}' is inside, waiting for it to settle (it was just let go, or a toy still holds it)");
                continue; // still in the hands of the toys, or just let go
            }

            Accept(item);
        }

        if (seen.Count == 0)
            WhyNot("the box is EMPTY: no task item touches it. Put the item down so that it is INSIDE the green box in the Scene view (make the box bigger or move it), and check that no solid collider (the bed, the cage) keeps the item out of the box");
    }

    // >>> NEW: is the middle of the item over the opening (inside the box in X and Z)?
    private bool CenterOverOpening(TaskItem item)
    {
        Bounds b = new Bounds(item.transform.position, Vector3.zero);
        Collider[] cols = item.GetComponentsInChildren<Collider>();
        for (int i = 0; i < cols.Length; i++) if (cols[i] != null && cols[i].enabled) b.Encapsulate(cols[i].bounds);

        Vector3 local = box.transform.InverseTransformPoint(b.center) - box.center;
        Vector3 half = box.size * 0.5f;
        return Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.z) <= half.z;
    }

    private void WhyNot(string reason)
    {
        if (!debugWhyNotTaken || Time.time < nextWhyLog) return;
        nextWhyLog = Time.time + 2f;
        Debug.Log($"DeliveryZone '{name}': {reason}", this);
    }

    private void Accept(TaskItem item)
    {
        int index = netCount.Value;
        counted.Add(item);
        netCount.Value = index + 1;

        switch (mode)
        {
            case DeliveryMode.LockInPlace:
            case DeliveryMode.LockOnSurface:
            {
                Vector3 position = item.transform.position;
                Quaternion rotation = item.transform.rotation;
                if (index < snapPoints.Count && snapPoints[index] != null)
                {
                    position = snapPoints[index].position;
                    rotation = snapPoints[index].rotation;
                }
                rotation = Quaternion.Euler(0f, extraYaw, 0f) * rotation;

                if (mode == DeliveryMode.LockOnSurface) item.ServerLockOnSurface(position, rotation, surfaceExtraHeight);
                else item.ServerLock(position, rotation);
                break;
            }

            case DeliveryMode.Consume:
                item.ServerHide();
                break;

            case DeliveryMode.CountOnly:
                break; // stays free
        }

        Debug.Log($"DeliveryZone '{name}': took '{item.name}' ({netCount.Value}/{capacity}) -> step '{stepId}'", this);

        DeliveredRpc();
        if (noiseRadius > 0f) CatAI.BroadcastNoise(Center, noiseRadius);

        if (string.IsNullOrEmpty(stepId))
        {
            Debug.LogWarning($"DeliveryZone '{name}': this zone has NO Step Id, so no task moves forward. Type the Step Id in the Inspector.", this);
        }
        else if (TaskManager.Instance != null)
        {
            if (TaskManager.Instance.IsStepDone(stepId))
                Debug.LogWarning($"DeliveryZone '{name}': the step '{stepId}' was ALREADY done, so nothing moves. Did you copy this zone from another one and forget to change its Step Id?", this);

            TaskManager.Instance.ServerAddProgress(stepId, 1);
        }
    }

    // >>> NEW (inventory): would this zone take this item from a bag? (the item is hidden while it is in the bag)
    public bool WantsStored(TaskItem item)
    {
        if (item == null || !Matches(item) || IsFull) return false;
        return PrerequisiteDone();
    }

    // >>> NEW (inventory): how far a point is from the area (0 = inside it)
    public float DistanceFrom(Vector3 position)
    {
        if (box == null) return Vector3.Distance(Center, position);
        return Vector3.Distance(box.ClosestPoint(position), position);
    }

    // >>> NEW (inventory): SERVER. A toy gives an item from its bag: it appears in the zone and is taken right away
    public bool ServerInsert(TaskItem item)
    {
        if (!IsServer || !IsSpawned || !WantsStored(item)) return false;

        item.ServerRestoreAt(Center);
        Accept(item);
        return true;
    }

    private void ServerReset()
    {
        if (!IsServer) return;
        counted.Clear();
        netCount.Value = 0;
    }

    public static void ServerResetAll()
    {
        foreach (DeliveryZone zone in All.ToArray())
            if (zone != null) zone.ServerReset();
    }

    #endregion

    [Rpc(SendTo.ClientsAndHost)]
    private void DeliveredRpc()
    {
        if (deliveredClip != null) GameAudio.PlayAt(deliveredClip, Center, volume);
    }

    // The area in the Scene view (green) and the snap points (yellow)
    private void OnDrawGizmos()
    {
        BoxCollider b = GetComponent<BoxCollider>();
        if (b == null) return;

        Matrix4x4 old = Gizmos.matrix;
        Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, transform.lossyScale);
        Gizmos.color = new Color(0.2f, 1f, 0.4f, 0.9f);
        Gizmos.DrawWireCube(b.center, b.size);
        Gizmos.matrix = old;

        Gizmos.color = Color.yellow;
        foreach (Transform p in snapPoints)
            if (p != null) Gizmos.DrawWireSphere(p.position, 0.12f);
    }
}