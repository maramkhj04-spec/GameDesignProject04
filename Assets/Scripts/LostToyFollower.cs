using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

/// <summary>
/// The lost toy in the attic. Nobody carries it. A toy that stands near it and clicks (Left mouse button, the normal
/// Interact) wakes it up, and from then on it FOLLOWS that toy along a path of points that you place.
///
///   - It always walks to the path point that is CLOSEST to the toy it follows, one point after the other
///     (so it goes down the ladder step by step, and it walks back if the toy goes back).
///   - Click it again: it waits where it is. Click again: it follows again.
///   - When it reaches the LAST point of the path it stops there (it sits / stands still) and the task is done.
///   - Waking it up does the "found" step. Reaching the last point does the "home" step.
///   - It does not use physics or a NavMesh. It only moves from point to point, so put the points on the floor
///     and on the ladder where it must walk.
///
/// Setup (on the toy object):
///   NetworkObject, NetworkTransform (Authority Mode = Server, Position + Rotation), a Collider (NOT a trigger),
///   LostToyFollower (this script).
///   Layer = one of the layers ticked in the toys' "Interactable Layer" (Player component).
///   REMOVE CarryableItem, TaskItem and NetworkRigidbody from it (it is not carried anymore).
///   A Rigidbody is OK, the script makes it kinematic.
///   Keep it at the root of the scene (not under an object that has a NetworkObject).
///   Path: empty objects in the scene, in order. The first is near the toy, the LAST is where it must end
///   (for example on the floor next to the bed). Drag them into "Path" in that order.
///   Animator (optional): a bool parameter (default "Walking"). True = walk clip. False = the start pose.
/// </summary>
public class LostToyFollower : NetworkBehaviour
{
    public static readonly List<LostToyFollower> All = new List<LostToyFollower>();

    public enum State : byte { Asleep = 0, Following = 1, Waiting = 2, Home = 3 }

    [Header("Path (in order, the last one = where it ends)")]
    [SerializeField] private List<Transform> path = new List<Transform>();

    [Header("Movement")]
    [SerializeField] private float walkSpeed = 2f;
    [Tooltip("Degrees per second when it turns to look where it walks")]
    [SerializeField] private float turnSpeed = 540f;
    [Tooltip("It has reached a point when it is this close (meters)")]
    [SerializeField] private float arriveDistance = 0.1f;
    [Tooltip("ON: it turns only around the vertical axis")]
    [SerializeField] private bool keepUpright = true;
    [Tooltip("If the model looks sideways when it walks, turn it with this (degrees around Y)")]
    [SerializeField] private float modelYawOffset = 0f;

    [Header("Click")]
    [Tooltip("The toy must be this close to it (measured from its collider) to wake it or tell it to wait")]
    [SerializeField] private float useRange = 3f;
    [Tooltip("ON: only the Fairy can wake it. OFF: any toy")]
    [SerializeField] private bool onlyFairy = false;
    [Tooltip("ON: clicking again makes it wait, and again makes it follow. OFF: it keeps following")]
    [SerializeField] private bool clickAgainToWait = true;

    [Header("Task")]
    [Tooltip("The step in TaskManager that moves forward the first time it wakes up (for example toyFound). Empty = none")]
    [SerializeField] private string stepOnWake = "toyFound";
    [Tooltip("The step in TaskManager that moves forward when it reaches the last point (for example toyHome). Empty = none")]
    [SerializeField] private string stepOnHome = "toyHome";

    [Header("Animation (optional)")]
    [SerializeField] private Animator animator;
    [Tooltip("The bool parameter of the Animator: true while it walks")]
    [SerializeField] private string walkingParameter = "Walking";

    private readonly NetworkVariable<State> netState = new NetworkVariable<State>(State.Asleep);
    private readonly NetworkVariable<bool> netWalking = new NetworkVariable<bool>(false);
    private readonly NetworkVariable<ulong> netFollowId = new NetworkVariable<ulong>(ulong.MaxValue);

    private Collider col;
    private Rigidbody rb;
    private int walkingHash;
    private bool hasWalkingParam;

    // server
    private int index = -1;            // the last point it has reached (-1 = none yet)
    private bool wakeStepGiven;
    private bool homeStepGiven;
    private Vector3 startPosition;
    private Quaternion startRotation;

    public State Current => netState.Value;

    private void Awake()
    {
        col = GetComponent<Collider>();
        rb = GetComponent<Rigidbody>();
        if (rb != null) { rb.isKinematic = true; rb.useGravity = false; }

        if (animator == null) animator = GetComponentInChildren<Animator>();
        if (animator != null && !string.IsNullOrEmpty(walkingParameter))
        {
            walkingHash = Animator.StringToHash(walkingParameter);
            foreach (AnimatorControllerParameter p in animator.parameters)
                if (p.nameHash == walkingHash && p.type == AnimatorControllerParameterType.Bool) hasWalkingParam = true;
        }

        startPosition = transform.position;
        startRotation = transform.rotation;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        if (IsServer)
        {
            TaskManager tm = TaskManager.Instance;
            if (tm != null)
            {
                if (!string.IsNullOrEmpty(stepOnWake) && !tm.HasStep(stepOnWake))
                    Debug.LogError($"LostToyFollower '{name}': the step '{stepOnWake}' does not exist in TaskManager. Valid step ids: {tm.StepIdsText()}", this);
                if (!string.IsNullOrEmpty(stepOnHome) && !tm.HasStep(stepOnHome))
                    Debug.LogError($"LostToyFollower '{name}': the step '{stepOnHome}' does not exist in TaskManager. Valid step ids: {tm.StepIdsText()}", this);
            }
            if (path.Count == 0)
                Debug.LogWarning($"LostToyFollower '{name}': the Path is empty, so it will not move.", this);
        }
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    // The walking sound (file: losttoy_walk). A loop that plays only while it walks. Every machine.
    private AudioSource walkSource;

    private void UpdateWalkSound()
    {
        AudioClip clip = SoundBank.Get("losttoy_walk");
        if (clip == null) return;

        if (walkSource == null)
        {
            walkSource = gameObject.AddComponent<AudioSource>();
            walkSource.clip = clip;
            walkSource.loop = true;
            walkSource.playOnAwake = false;
            walkSource.spatialBlend = 1f;
            walkSource.rolloffMode = AudioRolloffMode.Linear;
            walkSource.maxDistance = 20f;
            walkSource.volume = 0f;
        }

        bool walking = netWalking.Value;
        walkSource.volume = Mathf.MoveTowards(walkSource.volume, walking ? GameSettings.Sfx : 0f, Time.deltaTime * 6f);
        if (walking && !walkSource.isPlaying) walkSource.Play();
        else if (!walking && walkSource.isPlaying && walkSource.volume <= 0.01f) walkSource.Pause();
    }

    private void Update()
    {
        UpdateWalkSound();

        // Every machine: the walk animation follows the synced bool
        if (animator != null && hasWalkingParam)
            animator.SetBool(walkingHash, netWalking.Value);

        if (!IsServer || !IsSpawned) return;
        if (netState.Value != State.Following) { SetWalking(false); return; }

        Player follow = GetFollowedPlayer();
        if (follow == null || path.Count == 0) { SetWalking(false); return; }

        // The path point that is closest to the toy that it follows
        int want = ClosestPointIndex(follow.transform.position);

        int target;
        if (index < 0) target = 0;                                   // first it goes to the start of the path
        else if (want > index) target = Mathf.Min(index + 1, path.Count - 1);
        else if (want < index) target = Mathf.Max(index - 1, 0);
        else target = -1;                                            // it is already at the closest point

        if (target < 0 || path[target] == null) { SetWalking(false); return; }

        Vector3 goal = path[target].position;
        Vector3 to = goal - transform.position;

        if (to.magnitude <= arriveDistance)
        {
            transform.position = goal;
            index = target;
            if (index == path.Count - 1) ArriveHome();
            return;
        }

        SetWalking(true);
        transform.position = Vector3.MoveTowards(transform.position, goal, walkSpeed * Time.deltaTime);
        Face(to);
    }

    private void Face(Vector3 direction)
    {
        if (keepUpright) direction.y = 0f;
        if (direction.sqrMagnitude < 0.0001f) return;

        Quaternion look = Quaternion.LookRotation(direction.normalized, Vector3.up) * Quaternion.Euler(0f, modelYawOffset, 0f);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, look, turnSpeed * Time.deltaTime);
    }

    private int ClosestPointIndex(Vector3 position)
    {
        int best = 0;
        float bestDist = float.MaxValue;
        for (int i = 0; i < path.Count; i++)
        {
            if (path[i] == null) continue;
            float d = (path[i].position - position).sqrMagnitude;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    private Player GetFollowedPlayer()
    {
        if (netFollowId.Value == ulong.MaxValue) return null;
        if (NetworkManager == null || NetworkManager.SpawnManager == null) return null;
        if (!NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(netFollowId.Value, out NetworkObject obj)) return null;
        return obj != null ? obj.GetComponent<Player>() : null;
    }

    private void SetWalking(bool value)
    {
        if (netWalking.Value != value) netWalking.Value = value;
    }

    private void ArriveHome()
    {
        netState.Value = State.Home;
        SetWalking(false);

        if (!homeStepGiven && !string.IsNullOrEmpty(stepOnHome) && TaskManager.Instance != null)
        {
            homeStepGiven = true;
            if (TaskManager.Instance.HasStep(stepOnHome)) TaskManager.Instance.ServerAddProgress(stepOnHome, 1);
        }
    }

    // Called by Player.InteractRpc on the SERVER when a toy clicks on it (left mouse button)
    private void OnInteract(Player player)
    {
        if (!IsServer || !IsSpawned || player == null) return;
        if (netState.Value == State.Home) return; // it is home, the job is done

        if (player.IsPlayingDead() || player.IsCaught() || player.IsCarried() || player.IsDeadSpectator()) return;
        if (onlyFairy && player.CharacterType != Player.ToyCharacterType.Fairy) return;

        if (col != null)
        {
            Vector3 closest = col.ClosestPoint(player.transform.position);
            if (Vector3.Distance(closest, player.transform.position) > useRange) return;
        }

        if (netState.Value == State.Following)
        {
            if (!clickAgainToWait) return;
            // Another toy clicks: it follows that toy instead
            if (netFollowId.Value != player.NetworkObjectId) { netFollowId.Value = player.NetworkObjectId; return; }
            netState.Value = State.Waiting;
            SetWalking(false);
            return;
        }

        // Asleep or waiting: it follows the toy that clicked
        if (netState.Value == State.Asleep) WakeSfxRpc(); // file: losttoy_wake
        netFollowId.Value = player.NetworkObjectId;
        netState.Value = State.Following;

        if (!wakeStepGiven && !string.IsNullOrEmpty(stepOnWake) && TaskManager.Instance != null)
        {
            wakeStepGiven = true;
            if (TaskManager.Instance.HasStep(stepOnWake)) TaskManager.Instance.ServerAddProgress(stepOnWake, 1);
        }
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void WakeSfxRpc()
    {
        SoundBank.PlayAt("losttoy_wake", transform.position);
    }

    // The day starts again: it goes back to where it was and sleeps again.
    // (TaskManager.ServerResetAll can call this, like FurnitureHome.ServerResetAll)
    public static void ServerResetAll()
    {
        foreach (LostToyFollower t in All.ToArray())
            if (t != null && t.IsServer && t.IsSpawned) t.ResetToy();
    }

    private void ResetToy()
    {
        netState.Value = State.Asleep;
        netFollowId.Value = ulong.MaxValue;
        SetWalking(false);
        index = -1;
        wakeStepGiven = false;
        homeStepGiven = false;
        NetworkTransform netTransform = GetComponent<NetworkTransform>();
        if (netTransform != null && netTransform.CanCommitToTransform)
            netTransform.Teleport(startPosition, startRotation, transform.localScale);
        else
            transform.SetPositionAndRotation(startPosition, startRotation);
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.cyan;
        for (int i = 0; i < path.Count; i++)
        {
            if (path[i] == null) continue;
            Gizmos.DrawSphere(path[i].position, 0.12f);
            if (i > 0 && path[i - 1] != null) Gizmos.DrawLine(path[i - 1].position, path[i].position);
        }
    }
}
