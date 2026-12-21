using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Climbing on the Giraffe (the other half is GiraffeSeat, on the Giraffe).
///   C near the Giraffe : climb up        C again : climb down
///   Space while on top : jump off forward (use it to hop onto the desk)
/// Goes on the FAIRY, ROBOT and BUNNY prefabs (the Giraffe doesn't climb herself).
/// </summary>
public class ToyClimber : ToyAbility
{
    [Header("Climbing (C key)")]
    [SerializeField] private float climbRange = 2.5f;

    // The Giraffe this toy is riding (NoId = not climbing)
    private readonly NetworkVariable<ulong> climbingOnId = new NetworkVariable<ulong>(Player.NoId);

    // Owner only
    private bool wasClimbing;
    private bool dismountJump;
    private NetworkObject climbedGiraffe;

    public bool IsClimbing => climbingOnId.Value != Player.NoId;

    private void Update()
    {
        if (IsServer && IsClimbing) ValidateClimb();
        if (!Toy.CanAct) return;
        if (Toy.IsFlightActive()) return; // the fairy can't climb while flying

        if (Keyboard.current == null) return;

        if (Keyboard.current.cKey.wasPressedThisFrame)
        {
            if (IsClimbing) DismountRpc();
            else TryClimb();
        }
        else if (IsClimbing && Keyboard.current.spaceKey.wasPressedThisFrame)
        {
            dismountJump = true;
            DismountRpc();
        }
    }

    // Owner: while riding, the toy follows the seat. After getting off, it gets its physics back.
    private void LateUpdate()
    {
        if (!IsOwner) return;

        Rigidbody rb = Toy.Body;

        // Riding on the Giraffe: follow the seat
        if (IsClimbing)
        {
            NetworkObject giraffeObj = Toy.Resolve(climbingOnId.Value);
            GiraffeSeat giraffeSeat = giraffeObj != null ? giraffeObj.GetComponent<GiraffeSeat>() : null;
            Transform seatPoint = giraffeSeat != null ? giraffeSeat.SeatPoint : null;
            if (seatPoint != null)
            {
                if (!wasClimbing)
                {
                    wasClimbing = true;
                    climbedGiraffe = giraffeObj;
                    rb.linearVelocity = Vector3.zero;
                    rb.isKinematic = true;
                    SetClimbCollision(giraffeObj, true);
                }
                transform.position = seatPoint.position;
            }
            return;
        }

        // Got off the Giraffe
        if (wasClimbing)
        {
            wasClimbing = false;
            rb.isKinematic = false;
            SetClimbCollision(climbedGiraffe, false);
            climbedGiraffe = null;
            rb.linearVelocity = dismountJump
                ? transform.forward * Toy.MoveSpeed + Vector3.up * Toy.JumpForce
                : Vector3.zero;
            dismountJump = false;
        }
    }

    private void TryClimb()
    {
        

        GiraffeSeat best = null;
        float bestDist = climbRange;

        foreach (GiraffeSeat s in FindObjectsByType<GiraffeSeat>(FindObjectsSortMode.None))
        {
            if (s.gameObject == gameObject) continue;
            float d = Vector3.Distance(transform.position, s.transform.position);
            if (d <= bestDist)
            {
                best = s;
                bestDist = d;
            }
        }

        if (best == null) return;

        NetworkObject giraffeObj = best.GetComponent<NetworkObject>();
        if (giraffeObj != null) ClimbRpc(giraffeObj.NetworkObjectId);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void ClimbRpc(ulong giraffeNetId)
    {
        if (IsClimbing) return;

        NetworkObject giraffeObj = Toy.Resolve(giraffeNetId);
        if (giraffeObj == null) return;

        Player giraffe = giraffeObj.GetComponent<Player>();
        GiraffeSeat giraffeSeat = giraffeObj.GetComponent<GiraffeSeat>();
        if (giraffe == null || giraffe == Toy) return;
        if (giraffeSeat == null || giraffeSeat.SeatPoint == null) return;

        if (Toy.IsFlying() || Toy.IsPlayingDead() || Toy.IsCaught() || Toy.IsFrozenOutside || Toy.IsDeadSpectator()) return;
        if (giraffe.IsPlayingDead() || giraffe.IsCaught() || giraffe.IsFrozenOutside || giraffe.IsDeadSpectator()) return;

        if (Vector3.Distance(transform.position, giraffe.transform.position) > climbRange * 1.5f) return;

        // One rider at a time (there is only one seat)
        foreach (ToyClimber other in FindObjectsByType<ToyClimber>(FindObjectsSortMode.None))
            if (other.climbingOnId.Value == giraffeNetId) return;

        climbingOnId.Value = giraffeNetId;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void DismountRpc()
    {
        climbingOnId.Value = Player.NoId;
    }

    // >>> NEW: the day starts again (ToyRespawn calls it on the server): the toy gets off the Giraffe
    public void ServerResetForNewDay()
    {
        if (!IsServer) return;
        climbingOnId.Value = Player.NoId;
    }

    // Server: drop the rider if anything takes control of either toy
    private void ValidateClimb()
    {
        if (!IsServer) return;

        NetworkObject giraffeObj = Toy.Resolve(climbingOnId.Value);
        Player giraffe = giraffeObj != null ? giraffeObj.GetComponent<Player>() : null;

        bool riderBusy = Toy.IsFlying() || Toy.IsPlayingDead() || Toy.IsCaught() || Toy.IsFrozenOutside || Toy.IsDeadSpectator();
        bool giraffeBusy = giraffe == null || giraffe.IsPlayingDead() || giraffe.IsCaught()
                           || giraffe.IsFrozenOutside || giraffe.IsDeadSpectator();

        if (riderBusy || giraffeBusy) climbingOnId.Value = Player.NoId;
    }

    // While riding, ignore collisions with the Giraffe so the rider doesn't shove it around
    private void SetClimbCollision(NetworkObject giraffeObj, bool ignore)
    {
        Collider own = Toy.BodyCollider;
        if (giraffeObj == null || own == null) return;

        foreach (Collider c in giraffeObj.GetComponentsInChildren<Collider>())
            Physics.IgnoreCollision(own, c, ignore);
    }
}
