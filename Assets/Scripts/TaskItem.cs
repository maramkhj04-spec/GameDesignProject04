using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

/// <summary>
/// Goes on every object that is part of a task (blanket, pillow, pen, trash, hoodie, hanger...), next to CarryableItem.
/// It gives the object:
///   - an identity ("pen", "pillow"...) that a DeliveryZone uses to accept it,
///   - optional special rules (only the Fairy can carry it, she may fly while carrying it),
///   - the "delivered" state: after a delivery the object is fixed in place (or disappears) and nobody can carry it anymore,
///   - a reset to its starting place (when the day starts again).
///
/// Setup (on the same object as CarryableItem):
///   NetworkObject, NetworkTransform (Authority Mode = Server), NetworkRigidbody, Rigidbody, Collider,
///   CarryableItem (Required Carriers = how many toys must lift it), TaskItem (this script).
///
/// Everything that changes is done by the SERVER; every machine reads the synced state.
/// </summary>
[RequireComponent(typeof(CarryableItem))]
[RequireComponent(typeof(Rigidbody))]
public class TaskItem : NetworkBehaviour
{
    public static readonly List<TaskItem> All = new List<TaskItem>();

    [Header("Identity")]
    [Tooltip("What kind of object it is. A DeliveryZone accepts objects by this name. Examples: blanket, pillow, pen, paper, trash, block, hoodie, hanger")]
    [SerializeField] private string itemId = "item";

    [Header("Special rules")]
    [Tooltip("ON: only the Fairy can pick it up (the hanger)")]
    [SerializeField] private bool onlyFairyCanCarry = false;
    [Tooltip("ON: the Fairy may fly while carrying it (the hanger must go up to the wardrobe handle). Normal items block flying")]
    [SerializeField] private bool fairyMayFlyWhileCarrying = false;
    [Tooltip("Optional: this task step is done the first time a toy grabs the item (press E near it). Use it for 'find' steps: the hoodie uses 'find'")]
    [SerializeField] private string stepOnFirstGrab = "";
    [Tooltip("Optional: nobody can pick it up until this task step is done (the hanger needs the step 'hanger' = the hoodie is on it). Empty = always")]
    [SerializeField] private string carryableAfterStepId = "";

    // Shared state (the server writes)
    private readonly NetworkVariable<bool> netLocked = new NetworkVariable<bool>(false);  // delivered and fixed in place
    private readonly NetworkVariable<bool> netHidden = new NetworkVariable<bool>(false);  // delivered and gone (thrown in the bin)

    private CarryableItem carryable;
    private Rigidbody rb;
    private Renderer[] renderers;
    private Collider[] colliders;
    private bool[] rendererWasOn;   // what was switched ON in the scene (a mesh switched off there must stay off)
    private bool[] colliderWasOn;
    private Vector3 startPosition;
    private Quaternion startRotation;
    private bool appliedHidden;

    // Server only
    private bool reportedFirstGrab;
    private bool wasCarried;
    private float idleTime;

    public string ItemId => itemId == null ? "" : itemId.Trim();
    public bool AllowFlyingWhileCarried => fairyMayFlyWhileCarrying;
    public bool IsDelivered => netLocked.Value || netHidden.Value;
    public bool WasCarried => wasCarried;   // (server) it was lifted at least once
    public float IdleTime => idleTime;      // (server) seconds since nobody touches it

    public bool CanBeCarriedBy(Player.ToyCharacterType type)
    {
        return !onlyFairyCanCarry || type == Player.ToyCharacterType.Fairy;
    }

    private bool StepGateOpen
    {
        get
        {
            if (string.IsNullOrEmpty(carryableAfterStepId)) return true;
            TaskManager tm = TaskManager.Instance;
            return tm != null && tm.IsStepDone(carryableAfterStepId);
        }
    }

    private void Awake()
    {
        carryable = GetComponent<CarryableItem>();
        rb = GetComponent<Rigidbody>();
        renderers = GetComponentsInChildren<Renderer>();
        colliders = GetComponentsInChildren<Collider>();
        rendererWasOn = new bool[renderers.Length];
        for (int i = 0; i < renderers.Length; i++) rendererWasOn[i] = renderers[i] != null && renderers[i].enabled;
        colliderWasOn = new bool[colliders.Length];
        for (int i = 0; i < colliders.Length; i++) colliderWasOn[i] = colliders[i] != null && colliders[i].enabled;
        startPosition = transform.position;
        startRotation = transform.rotation;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    private void Update()
    {
        // Server: how long has nobody touched it, and was it ever lifted (a zone only accepts objects that were carried there)
        if (!IsServer || !IsSpawned || IsDelivered) return;

        if (carryable.IsLifted) wasCarried = true;

        // "Find" steps: done the first time a toy grabs it
        if (!reportedFirstGrab && !string.IsNullOrEmpty(stepOnFirstGrab) && (carryable.CarrierCount > 0 || carryable.IsLifted))
        {
            reportedFirstGrab = true;
            if (TaskManager.Instance != null) TaskManager.Instance.ServerAddProgress(stepOnFirstGrab, 1);
        }

        if (carryable.IsLifted || carryable.CarrierCount > 0) idleTime = 0f;
        else idleTime += Time.deltaTime;
    }

    // Every machine
    private void LateUpdate()
    {
        bool locked = netLocked.Value;
        bool hidden = netHidden.Value;

        // A delivered object (or one that is not ready yet) leaves the list of carryable objects: no "Press E" for it
        bool canBeCarried = !locked && !hidden && StepGateOpen;
        bool inList = CarryableItem.All.Contains(carryable);

        if (canBeCarried && !inList && IsSpawned) CarryableItem.All.Add(carryable);
        else if (!canBeCarried && inList) CarryableItem.All.Remove(carryable);

        if (hidden != appliedHidden)
        {
            appliedHidden = hidden;
            for (int i = 0; i < renderers.Length; i++) if (renderers[i] != null) renderers[i].enabled = !hidden && rendererWasOn[i];
            for (int i = 0; i < colliders.Length; i++) if (colliders[i] != null) colliders[i].enabled = !hidden && colliderWasOn[i];
        }
    }

    #region Server API (called by DeliveryZone / TaskManager)

    /// <summary>The object stays where it is put (or snaps to a point) and can't be carried anymore.</summary>
    public void ServerLock(Vector3 position, Quaternion rotation)
    {
        if (!IsServer) return;

        carryable.enabled = false;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.isKinematic = true;
        transform.SetPositionAndRotation(position, rotation);
        netLocked.Value = true;
    }

    /// <summary>
    /// The object rests ON TOP of whatever is below the given point (the mattress, the table, the bin floor) and is fixed there.
    /// It never ends up inside the surface. "rotation" is how it faces (only the turn around the vertical axis matters).
    /// </summary>
    public void ServerLockOnSurface(Vector3 position, Quaternion rotation, float extraHeight = 0f)
    {
        if (!IsServer) return;

        carryable.enabled = false;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.isKinematic = true;

        // Put it at the point with the wanted rotation, so its size can be measured
        transform.SetPositionAndRotation(position, rotation);
        Physics.SyncTransforms();

        // Then lower it until its bottom touches the surface below
        if (TryFindSurfaceBelow(position, out float surfaceY))
        {
            float bottomToPivot = transform.position.y - GetBottomY();
            transform.position = new Vector3(position.x, surfaceY + bottomToPivot + extraHeight, position.z);
        }

        netLocked.Value = true;
    }

    // The first thing under the point (looking from a bit above it), ignoring this object, the toys and triggers
    private bool TryFindSurfaceBelow(Vector3 point, out float surfaceY)
    {
        surfaceY = 0f;

        Vector3 origin = point + Vector3.up * 2f;
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 8f, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (RaycastHit hit in hits)
        {
            if (hit.collider.GetComponentInParent<TaskItem>() == this) continue;
            if (hit.collider.GetComponentInParent<Player>() != null) continue;

            surfaceY = hit.point.y;
            return true;
        }
        return false;
    }

    // The lowest point of this object: the lowest of its colliders AND of its visible meshes,
    // so the model never sinks into the surface even if its collider is smaller than the mesh
    private float GetBottomY()
    {
        float min = float.MaxValue;

        foreach (Collider c in colliders)
            if (c != null && c.enabled && !c.isTrigger) min = Mathf.Min(min, c.bounds.min.y);

        foreach (Renderer r in renderers)
            if (r != null && r.enabled && !(r is ParticleSystemRenderer)) min = Mathf.Min(min, r.bounds.min.y);

        return min == float.MaxValue ? transform.position.y : min;
    }

    /// <summary>The object disappears (thrown in the bin).</summary>
    public void ServerHide()
    {
        if (!IsServer) return;

        carryable.enabled = false;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.isKinematic = true;
        netHidden.Value = true;
    }

    // >>> NEW (inventory): the item comes out of a bag. It appears at the position and counts as carried and let go
    public void ServerRestoreAt(Vector3 position)
    {
        if (!IsServer) return;

        carryable.enabled = true;
        netLocked.Value = false;
        netHidden.Value = false;

        rb.isKinematic = false;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;

        NetworkTransform netTransform = GetComponent<NetworkTransform>();
        if (netTransform != null && netTransform.CanCommitToTransform)
            netTransform.Teleport(position, transform.rotation, transform.localScale);
        else
            transform.position = position;

        wasCarried = true;
        idleTime = 0f;
    }

    /// <summary>Back to the starting place, carryable again (the day starts again).</summary>
    public void ServerResetToStart()
    {
        if (!IsServer) return;

        // Anybody still carrying it lets go first
        foreach (Player p in FindObjectsByType<Player>(FindObjectsSortMode.None))
            if (p.CarriedItem == carryable) carryable.ServerRemove(p);

        carryable.enabled = true;
        netLocked.Value = false;
        netHidden.Value = false;

        rb.isKinematic = false;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        transform.SetPositionAndRotation(startPosition, startRotation);

        wasCarried = false;
        reportedFirstGrab = false;
        idleTime = 0f;
    }

    public static void ServerResetAll()
    {
        foreach (TaskItem item in All.ToArray())
            if (item != null) item.ServerResetToStart();
    }

    #endregion
}