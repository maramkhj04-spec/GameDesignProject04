using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

/// <summary>
/// When the day starts again (the alarm rang and the tasks were not done), every toy:
///   1. lets go of what it carries (the item in its hands, or the ball),
///   2. stops flying, stands up (play dead / knocked down), and is free again (caught / thrown out by the Mother),
///   3. gets FULL health (a dead toy comes back to life),
///   4. goes back to the place where it was spawned at the start (its spawn point).
///
/// How it knows: TaskManager.Result goes from Failed (or Success, when "Restart Day On Success" is ON) back to None.
/// TaskManager is not changed.
///
/// Goes on EVERY toy prefab (Giraffe, Fairy, Robot, Bunny).
///
/// Other parts of the toy can reset themselves: add a method
///     public void ServerResetForNewDay()
/// to that script and this script calls it by itself (SendMessage).
/// PlayDeadController and MotherCatchHandler already have it.
///
/// The OWNER of the toy moves it (the position belongs to its owner), so the server sends it an RPC.
/// </summary>
[DefaultExecutionOrder(1000)] // runs after the other scripts, so nothing moves the toy back in the same frame
public class ToyRespawn : NetworkBehaviour
{
    public static readonly List<ToyRespawn> All = new List<ToyRespawn>();

    [Tooltip("The owner moves the toy this long (seconds) AFTER the reset, so the toy has already stood up and been released. Do not make it 0")]
    [SerializeField] private float moveDelay = 0.2f;

    private Vector3 startPosition;
    private Quaternion startRotation;

    private Rigidbody rb;
    private NetworkTransform netTransform;

    private DayResult lastResult = DayResult.None;

    // Owner: the move waits a little, after the network variables of the reset were applied
    private bool pendingRespawn;
    private float pendingTime;
    private Vector3 pendingPosition;
    private Quaternion pendingRotation;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        netTransform = GetComponent<NetworkTransform>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        // The toy is at its spawn point right now (the server has the real position)
        startPosition = transform.position;
        startRotation = transform.rotation;

        TaskManager tm = TaskManager.Instance;
        lastResult = tm != null ? tm.Result : DayResult.None;
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned) return;

        TaskManager tm = TaskManager.Instance;
        if (tm == null) return;

        // The result screen is over and the day starts again
        DayResult result = tm.Result;
        if (lastResult != DayResult.None && result == DayResult.None) ServerRespawn();
        lastResult = result;
    }

    /// <summary>SERVER. Sends this toy back to its spawn point with full health.</summary>
    public void ServerRespawn()
    {
        if (!IsServer || !IsSpawned) return;

        Player player = GetComponent<Player>();

        // 1. It lets go of what it carries
        if (player != null && player.CarriedItem != null)
            player.CarriedItem.ServerRemove(player);

        // 1b. A ball in its hands falls and goes back to where it started
        if (player != null)
        {
            ThrowableBall heldBall = ThrowableBall.GetHeldBy(player);
            if (heldBall != null) heldBall.ServerResetToStart();
        }

        // 2. The Fairy stops flying
        FairyFlight flight = GetComponent<FairyFlight>();
        if (flight != null) flight.ServerForceLand();

        // 3. Full health (a dead toy is brought back to life)
        if (player != null)
        {
            if (player.IsDeadSpectator()) player.ServerRevive(1f);
            else if (player.Health != null) player.Health.ServerResetHealth();
        }

        // 4. The other parts reset themselves (play dead, caught / thrown out by the Mother, and the ones you add later)
        SendMessage("ServerResetForNewDay", SendMessageOptions.DontRequireReceiver);

        // 5. Back to the spawn point (the owner moves its own toy)
        RespawnRpc(startPosition, startRotation);

        Debug.Log($"ToyRespawn: {name} goes back to its spawn point {startPosition}, full health");
    }

    [Rpc(SendTo.Owner)]
    private void RespawnRpc(Vector3 position, Quaternion rotation)
    {
        pendingPosition = position;
        pendingRotation = rotation;
        pendingTime = Time.time + Mathf.Max(0f, moveDelay);
        pendingRespawn = true;
    }

    private void LateUpdate()
    {
        if (!pendingRespawn || !IsOwner) return;
        if (Time.time < pendingTime) return;
        pendingRespawn = false;

        if (rb != null)
        {
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            rb.position = pendingPosition;
            rb.rotation = pendingRotation;
        }

        transform.SetPositionAndRotation(pendingPosition, pendingRotation);
        Physics.SyncTransforms();

        // No sliding from the old place to the new one on the other screens
        if (netTransform != null && netTransform.CanCommitToTransform)
            netTransform.Teleport(pendingPosition, pendingRotation, transform.localScale);
    }

    // Right click the component title while the game runs (on the host) to try it without losing the day
    [ContextMenu("TEST: send this toy back to its spawn point (game running, on the host)")]
    private void DebugRespawn()
    {
        if (!IsServer || !IsSpawned)
        {
            Debug.Log("ToyRespawn: run this on the host while the game is playing.");
            return;
        }
        ServerRespawn();
    }
}
