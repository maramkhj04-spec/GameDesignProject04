using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Everything that happens to a toy when the Mother catches it:
///   caught (frozen) -> picked up (follows her hands) -> thrown out of the window (teleport)
/// MotherAI calls it (through the Player script) on the server.
/// Goes on EVERY toy prefab.
/// </summary>
public class MotherCatchHandler : ToyAbility
{
    [Header("Thrown Outside (by the Mother)")]
    [Tooltip("ON: the toy moves normally after being thrown out. OFF: it is frozen until the day ends (as in the GDD)")]
    [SerializeField] private bool canActWhenThrownOutside = true;

    private readonly NetworkVariable<bool> netCaught = new NetworkVariable<bool>(false);        // frozen, waiting to be carried
    private readonly NetworkVariable<bool> netThrownOutside = new NetworkVariable<bool>(false);
    private readonly NetworkVariable<ulong> carrierId = new NetworkVariable<ulong>(Player.NoId); // the Mother carrying this toy

    [Header("Safety")]
    [Tooltip("If a toy stays caught this long (seconds) and the Mother is NOT carrying it, it is freed. Stops a toy from staying frozen forever")]
    [SerializeField] private float maxCaughtSecondsWithoutCarrier = 8f;

    private float caughtSince;

    private bool wasCarried;
    private bool hasPendingTeleport;
    private Vector3 pendingTeleportPosition;

    public bool IsCaught => netCaught.Value;
    public bool IsThrownOutside => netThrownOutside.Value;
    public bool IsCarried => carrierId.Value != Player.NoId;

    // Thrown outside AND not allowed to act there
    public bool IsFrozenOutside => netThrownOutside.Value && !canActWhenThrownOutside;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        netThrownOutside.OnValueChanged += OnThrownOutsideChanged;
    }

    public override void OnNetworkDespawn()
    {
        netThrownOutside.OnValueChanged -= OnThrownOutsideChanged;
        base.OnNetworkDespawn();
    }

    private void OnThrownOutsideChanged(bool oldVal, bool newVal)
    {
        if (newVal)
        {
            Toy.PlaySFX(Toy.ThrownOutsideSfx);
            Toy.PlaySFX(Toy.PlayDeadFallSfx); // the toy's own fall sound (toy_fall_giraffe...), same as when the cat hits it
            Debug.Log("Caught by Mother! Thrown outside for the rest of the day.");
        }
    }

    // Server safety net: caught, but nobody carries the toy (the Mother left, was interrupted...) -> free again
    private void Update()
    {
        if (!IsServer || !IsSpawned || !netCaught.Value) return;

        if (carrierId.Value != Player.NoId)
        {
            caughtSince = Time.time; // being carried: fine, the timer restarts
            return;
        }

        if (Time.time - caughtSince >= maxCaughtSecondsWithoutCarrier) ServerRelease();
    }

    // Owner: follow the Mother's hands while carried, and apply the teleport out of the window
    private void LateUpdate()
    {
        if (!IsOwner) return;

        Rigidbody rb = Toy.Body;

        // While carried by the Mother: follow her hands
        if (carrierId.Value != Player.NoId)
        {
            NetworkObject carrierObj = Toy.Resolve(carrierId.Value);
            if (carrierObj != null)
            {
                if (!wasCarried)
                {
                    wasCarried = true;
                    rb.linearVelocity = Vector3.zero;
                    rb.isKinematic = true;
                }

                MotherAI mother = carrierObj.GetComponent<MotherAI>();
                transform.position = mother != null ? mother.HoldPoint.position : carrierObj.transform.position;
            }
            return;
        }

        // Released
        if (wasCarried)
        {
            wasCarried = false;
            rb.isKinematic = false;
            rb.linearVelocity = Vector3.zero;
        }

        // Teleport requested by the server (thrown out of the window)
        if (hasPendingTeleport)
        {
            hasPendingTeleport = false;
            transform.position = pendingTeleportPosition;
            rb.linearVelocity = Vector3.zero;
        }
    }

    #region Server side (called by MotherAI)

    // 1. The Mother's reaction time is over: the toy is frozen
    public void ServerSetCaught()
    {
        if (!IsServer) return;
        if (netThrownOutside.Value || Toy.IsDeadSpectator()) return;

        netCaught.Value = true;
        caughtSince = Time.time;
        ForceLand(); // a flying fairy that gets caught falls down
    }

    // 2. The Mother picked the toy up: it follows her hands
    public void ServerPickUp(NetworkObject mother)
    {
        if (!IsServer || mother == null) return;
        if (!netCaught.Value) return;

        carrierId.Value = mother.NetworkObjectId;
    }

    // 3. The Mother threw the toy out of the window
    public void ServerThrowOutside(Vector3 position)
    {
        if (!IsServer) return;

        carrierId.Value = Player.NoId;
        netCaught.Value = false;
        netThrownOutside.Value = true;
        ForceLand();
        TeleportRpc(position);
    }

    // Fallback: thrown out without the window trip (no window found / couldn't reach the toy)
    public void ServerCatchByMother()
    {
        if (!IsServer) return;

        carrierId.Value = Player.NoId;
        netCaught.Value = false;
        netThrownOutside.Value = true;
        ForceLand();
    }

    // >>> NEW: a friend opened the front door (FrontDoor calls it on the server): back inside the house, free again
    public void ServerReturnInside(Vector3 position)
    {
        if (!IsServer || !netThrownOutside.Value) return;

        carrierId.Value = Player.NoId;
        netCaught.Value = false;
        netThrownOutside.Value = false;
        TeleportRpc(position);
    }

    // >>> NEW: the day starts again (ToyRespawn calls it on the server): free again, not caught, not carried, not outside
    public void ServerResetForNewDay()
    {
        if (!IsServer) return;

        carrierId.Value = Player.NoId;
        netCaught.Value = false;
        netThrownOutside.Value = false;
    }

    // NEW: the Mother failed (could not reach the toy or the window): the toy is FREE again, it escaped. Nobody is thrown outside
    public void ServerRelease()
    {
        if (!IsServer) return;

        carrierId.Value = Player.NoId;
        netCaught.Value = false;
    }

    private void ForceLand()
    {
        FairyFlight flight = GetComponent<FairyFlight>();
        if (flight != null) flight.ServerForceLand();
    }

    // Goes only to the owner of this toy (the player controlling it)
    [Rpc(SendTo.Owner)]
    private void TeleportRpc(Vector3 position)
    {
        pendingTeleportPosition = position;
        hasPendingTeleport = true;
    }

    #endregion
}