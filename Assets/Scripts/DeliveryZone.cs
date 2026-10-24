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

    [Header("Feedback")]
    [Tooltip("Shown above the zone to the toy that carries a matching item (TaskUI)")]
    [SerializeField] private string hintText = "Put it here";
    [Tooltip("These objects appear after the first delivery (the hoodie on the hanger). Keep them switched off in the scene")]
    [SerializeField] private List<GameObject> showAfterFirstDelivery = new List<GameObject>();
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
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        if (IsServer) ValidateStepIds();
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

        if (!IsServer || !IsSpawned) return;

        pollTimer -= Time.deltaTime;
        if (pollTimer > 0f) return;
        pollTimer = 0.1f;

        CheckForItems();
    }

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

            if (!item.WasCarried)
            {
                WhyNot($"'{item.name}' is inside but was never carried (lift it with E and put it down inside the zone)");
                continue;
            }

            if (item.IdleTime < settleSeconds) continue; // still in the hands of the toys, or just let go

            Accept(item);
        }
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

        if (!string.IsNullOrEmpty(stepId) && TaskManager.Instance != null)
            TaskManager.Instance.ServerAddProgress(stepId, 1);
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
        if (deliveredClip != null) AudioSource.PlayClipAtPoint(deliveredClip, Center, volume);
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