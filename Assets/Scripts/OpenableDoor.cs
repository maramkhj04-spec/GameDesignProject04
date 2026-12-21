using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A cabinet door or a drawer that the toys open and close (Left mouse button, the normal Interact).
///
///   Hinge : the door turns around a hinge (a cabinet door).
///   Slide : the part slides along a direction (a drawer).
///
/// The SERVER decides open / closed (it is synced). Every machine moves the part by itself, so it is smooth.
///
/// Setup:
///   1. DOOR (hinge): an empty object "DoorPivot" AT THE HINGE (not a network object). The door model is its child.
///      DRAWER (slide): no pivot needed, the drawer itself moves.
///   2. On the object the toys click (the door or the drawer front), add:
///        NetworkObject, Collider (NOT a trigger), OpenableDoor (this script)
///      Layer = one of the layers ticked in the toys' "Interactable Layer" (Player component).
///      Keep it at the root of the scene, or under objects that have no NetworkObject.
///   3. Moving Part: hinge = DoorPivot, slide = the drawer object itself (leave empty = this object).
///   4. Hinge: set Hinge Axis (usually Y = 0,1,0) and Open Angle. Try -90 if it opens the wrong way.
///      Slide: set Slide Direction (in the part's own space, for example 0,0,1) and Slide Distance.
///   If the colliders are on CHILD objects (the model is made of several parts), put OpenableDoorHandle on each
///   of those children. The click only reaches the object that has the collider.
///   5. Optional: Step Id = a task step that is done when it is opened for the first time (for example a hidden
///      item that the toys must find in the drawer). Empty = no task.
/// </summary>
public class OpenableDoor : NetworkBehaviour
{
    public enum Mode { Hinge, Slide }

    [Header("What moves")]
    [SerializeField] private Mode mode = Mode.Hinge;
    [Tooltip("Hinge: the pivot at the hinge. Slide: the drawer. Empty = this object")]
    [SerializeField] private Transform movingPart;

    [Header("Hinge")]
    [SerializeField] private Vector3 hingeAxis = Vector3.up;
    [SerializeField] private float openAngle = 90f;

    [Header("Slide")]
    [SerializeField] private Vector3 slideDirection = Vector3.forward;
    [SerializeField] private float slideDistance = 0.4f;

    [Header("Behaviour")]
    [Tooltip("Seconds the movement takes")]
    [SerializeField] private float moveTime = 0.5f;
    [Tooltip("The toy must be this close to the door (meters, from its collider)")]
    [SerializeField] private float useRange = 3f;
    [Tooltip("Pressing again closes it. OFF: once it is open it stays open")]
    [SerializeField] private bool canClose = true;
    [Tooltip("After a click it can't be clicked again for this long (seconds)")]
    [SerializeField] private float cooldown = 0.4f;

    [Header("Task (optional)")]
    [Tooltip("A TaskManager step that gets +1 the first time it is opened. Empty = no task")]
    [SerializeField] private string stepId = "";

    [Header("Sounds (optional)")]
    [SerializeField] private AudioClip openClip;
    [SerializeField] private AudioClip closeClip;
    [Range(0f, 1f)] [SerializeField] private float volume = 1f;

    private readonly NetworkVariable<bool> netOpen = new NetworkVariable<bool>(false);

    private Transform part;
    private Collider col;
    private Vector3 closedLocalPos;
    private Quaternion closedLocalRot;
    private float amount;       // 0 = closed, 1 = open
    private float nextUseTime;  // server
    private bool stepGiven;     // server

    public bool IsOpen => netOpen.Value;

    private void Awake()
    {
        col = GetComponent<Collider>();
        part = movingPart != null ? movingPart : transform;
        closedLocalPos = part.localPosition;
        closedLocalRot = part.localRotation;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        amount = netOpen.Value ? 1f : 0f; // a toy that joins late sees the right state at once
        Apply();
    }

    private void Update()
    {
        float target = netOpen.Value ? 1f : 0f;
        if (Mathf.Approximately(amount, target)) return;

        float step = moveTime <= 0.01f ? 1f : Time.deltaTime / moveTime;
        amount = Mathf.MoveTowards(amount, target, step);
        Apply();
    }

    private void Apply()
    {
        // Smooth in and out
        float k = Mathf.SmoothStep(0f, 1f, amount);

        if (mode == Mode.Hinge)
        {
            Vector3 axis = hingeAxis.sqrMagnitude < 0.0001f ? Vector3.up : hingeAxis.normalized;
            part.localRotation = closedLocalRot * Quaternion.AngleAxis(openAngle * k, axis);
        }
        else
        {
            Vector3 dir = slideDirection.sqrMagnitude < 0.0001f ? Vector3.forward : slideDirection.normalized;
            part.localPosition = closedLocalPos + dir * (slideDistance * k);
        }
    }

    // Called by Player.InteractRpc on the SERVER when a toy clicks on it (left mouse button)
    private void OnInteract(Player player)
    {
        Interact(player);
    }

    // Also called by OpenableDoorHandle (a collider on a child object passes the click to this script)
    public void Interact(Player player)
    {
        if (!IsServer || !IsSpawned || player == null) return;
        if (Time.time < nextUseTime) return;

        if (player.IsPlayingDead() || player.IsCaught() || player.IsCarried() || player.IsDeadSpectator()) return;

        if (col != null)
        {
            Vector3 closest = col.ClosestPoint(player.transform.position);
            if (Vector3.Distance(closest, player.transform.position) > useRange) return;
        }

        if (netOpen.Value)
        {
            if (!canClose) return;
            netOpen.Value = false;
            PlayRpc(false);
        }
        else
        {
            netOpen.Value = true;
            PlayRpc(true);

            if (!stepGiven && !string.IsNullOrEmpty(stepId) && TaskManager.Instance != null)
            {
                stepGiven = true;
                if (TaskManager.Instance.HasStep(stepId)) TaskManager.Instance.ServerAddProgress(stepId, 1);
                else Debug.LogError($"OpenableDoor '{name}': the Step Id '{stepId}' does not exist in TaskManager. Valid step ids: {TaskManager.Instance.StepIdsText()}", this);
            }
        }

        nextUseTime = Time.time + cooldown;
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void PlayRpc(bool opened)
    {
        AudioClip clip = opened ? openClip : closeClip;
        if (clip != null) GameAudio.PlayAt(clip, transform.position, volume);
    }
}