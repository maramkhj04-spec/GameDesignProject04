using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// The Fairy's ability: fly up with her wings (F), press F again to land. Goes on the FAIRY prefab only.
/// The owner controls the flight; the server only keeps the "is flying" state that everybody can see.
///
/// Carrying: the Fairy CAN fly while she carries an item. She picks it up on the ground (E), flies up (F) with the item
/// floating in front of her, and lets it go where she wants (E).
///
/// Stairs: while she flies she keeps the same height ABOVE THE GROUND under her. Flying up the stairs she rises,
/// flying down the stairs she goes lower (see "Follow the ground").
/// </summary>
public class FairyFlight : ToyAbility
{
    [Header("Fairy Flight (F key)")]
    [Tooltip("How high above the take-off point the fairy rises (make it reach the wardrobe handle)")]
    [SerializeField] private float flyHeight = 3.0f;
    [Tooltip("Maximum speed while rising")]
    [SerializeField] private float riseSpeed = 3.0f;
    [Tooltip("Speed of the gradual descent when landing")]
    [SerializeField] private float landSpeed = 1.5f;
    [Tooltip("Horizontal speed while flying = moveSpeed x this")]
    [SerializeField] private float flySpeedMultiplier = 1.0f;
    [Tooltip("Seconds the fairy can stay in the air before she starts landing by herself. 0 = unlimited")]
    [SerializeField] private float maxFlightTime = 10f;
    [Tooltip("Noise radius while flying (the cat hears you within this range). Walking uses Walk Noise Radius")]
    [SerializeField] private float flyNoiseRadius = 1.5f;

    // >>> NEW: follow the ground (stairs)
    [Header("Follow the ground (stairs)")]
    [Tooltip("ON: while flying, she keeps her height ABOVE THE GROUND under her. Up the stairs she rises, down the stairs she goes lower. OFF: she stays at the height of the take-off (as before)")]
    [SerializeField] private bool followGround = true;
    [Tooltip("What counts as ground under her (floors, stairs, furniture). Everything = all of them. Items, toys, the Mother and the Cat never count")]
    [SerializeField] private LayerMask followLayers = ~0;
    [Tooltip("How fast her flying height changes, and her maximum up / down speed after she reached her height (meters per second). Higher = she follows the stairs faster")]
    [SerializeField] private float followSpeed = 5f;
    [Tooltip("She also looks this far in front of her (meters), so she rises BEFORE she hits the stairs. 0 = only under her")]
    [SerializeField] private float lookAhead = 0.8f;
    [Tooltip("She never goes higher than this above her take-off height (meters), so she does not rise to the ceiling over a tall piece of furniture")]
    [SerializeField] private float maxExtraHeight = 4f;

    private readonly NetworkVariable<bool> netFlying = new NetworkVariable<bool>(false); // the fairy is in the air

    private Rigidbody rb;

    // Owner only
    private bool flightLocal;   // this client is controlling a flight right now
    private bool isLanding;     // descending gradually
    private float flyTargetY;   // the height the fairy rises to
    private float flightTimer;

    // >>> NEW: owner only, for following the ground
    private float takeoffTargetY;   // the height of the take-off target (the limit for maxExtraHeight)
    private float lastGroundY;      // the ground height under her the last time it was found
    private float groundOffset;     // how high her center was above the ground at take-off
    private bool reachedHeight;     // she reached the take-off height once
    private static readonly RaycastHit[] groundHits = new RaycastHit[16];

    public bool IsFlying => netFlying.Value;          // synced: everybody knows
    public bool IsFlightActive => flightLocal;         // owner only: this machine is flying her right now
    public float FlyNoiseRadius => flyNoiseRadius;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        netFlying.OnValueChanged += OnFlyingChanged;

        // Players who join late: apply the state that already exists
        rb.useGravity = !netFlying.Value;
    }

    public override void OnNetworkDespawn()
    {
        netFlying.OnValueChanged -= OnFlyingChanged;
        base.OnNetworkDespawn();
    }

    private void Update()
    {
        if (!Toy.CanAct || Toy.CharacterType != Player.ToyCharacterType.Fairy) return;

        // Flight time limit: when it runs out she starts landing by herself
        if (flightLocal && !isLanding && maxFlightTime > 0f)
        {
            flightTimer += Time.deltaTime;
            if (flightTimer >= maxFlightTime) isLanding = true;
        }

        if (Keyboard.current != null && Keyboard.current.fKey.wasPressedThisFrame)
        {
            ToggleFlight();
        }
    }

    private void FixedUpdate()
    {
        if (!IsOwner || !flightLocal) return;

        // Safety: if something took control of the toy (caught / thrown out / died / played dead), stop the flight
        if (!Toy.CanAct)
        {
            StopLocalFlight();
            return;
        }

        HandleFlightPhysics();
    }

    private void ToggleFlight()
    {
        if (!flightLocal)
        {
            // Riding the Giraffe: no. Carrying an item is fine: she flies with it
            if (Toy.IsClimbing()) return;

            // Take off: rise to flyHeight above the current position
            flyTargetY = transform.position.y + flyHeight;
            flightTimer = 0f;
            isLanding = false;
            flightLocal = true;
            rb.useGravity = false;

            // >>> NEW: remember the ground under her, to follow it later
            takeoffTargetY = flyTargetY;
            reachedHeight = false;
            if (TryFindGroundBelow(transform.position, out float groundY)) lastGroundY = groundY;
            else lastGroundY = transform.position.y - HalfHeight();
            groundOffset = transform.position.y - lastGroundY;

            SetFlyingRpc(true);
        }
        else if (!isLanding)
        {
            // Pressed again: start the gradual landing
            isLanding = true;
        }
    }

    private void HandleFlightPhysics()
    {
        Vector3 flat = transform.TransformDirection(Toy.MovementInput) * (Toy.MoveSpeed * flySpeedMultiplier);
        float vy;

        if (isLanding)
        {
            // Gradual descent until touching something
            vy = -landSpeed;
            if (Toy.IsGrounded())
            {
                StopLocalFlight();
                SetFlyingRpc(false);
                vy = 0f;
            }
        }
        else
        {
            // >>> NEW: the target height follows the ground (stairs)
            if (followGround) UpdateFollowTarget(flat);

            if (!reachedHeight && transform.position.y >= takeoffTargetY - 0.2f) reachedHeight = true;
            float limit = (followGround && reachedHeight) ? Mathf.Max(riseSpeed, followSpeed) : riseSpeed;

            // Smoothly rise to the target height, then hover there
            vy = Mathf.Clamp((flyTargetY - transform.position.y) * 4f, -limit, limit);
        }

        rb.linearVelocity = new Vector3(flat.x, vy, flat.z);

        if (Toy.MovementInput.sqrMagnitude > 0.01f)
        {
            Toy.EmitSoundRadius(flyNoiseRadius);
        }
    }

    #region Follow the ground (stairs)

    private float HalfHeight()
    {
        Collider body = Toy.BodyCollider;
        return body != null ? body.bounds.extents.y : 0.5f;
    }

    // Moves the target height: ground under her (and a bit in front of her) + the height she had at take-off + fly height
    private void UpdateFollowTarget(Vector3 flatVelocity)
    {
        float ground = float.MinValue;
        bool found = false;

        // Under her
        if (TryFindGroundBelow(transform.position, out float below))
        {
            ground = below;
            found = true;
        }

        // In front of her: she rises before she reaches the stairs
        Vector3 direction = new Vector3(flatVelocity.x, 0f, flatVelocity.z);
        if (lookAhead > 0f && direction.sqrMagnitude > 0.01f)
        {
            Vector3 ahead = transform.position + direction.normalized * lookAhead;
            if (TryFindGroundBelow(ahead, out float inFront))
            {
                ground = found ? Mathf.Max(ground, inFront) : inFront;
                found = true;
            }
        }

        // Nothing found (over a hole): keep the last ground height
        if (!found) ground = lastGroundY;
        lastGroundY = ground;

        float wanted = ground + groundOffset + flyHeight;
        wanted = Mathf.Min(wanted, takeoffTargetY + maxExtraHeight);

        flyTargetY = Mathf.MoveTowards(flyTargetY, wanted, followSpeed * Time.fixedDeltaTime);
    }

    // The height of the ground under a point (items, toys, the Mother and the Cat are ignored)
    private bool TryFindGroundBelow(Vector3 origin, out float groundY)
    {
        groundY = 0f;

        int count = Physics.RaycastNonAlloc(origin, Vector3.down, groundHits, 40f, followLayers, QueryTriggerInteraction.Ignore);

        float best = float.MaxValue;
        bool found = false;

        for (int i = 0; i < count; i++)
        {
            Collider c = groundHits[i].collider;
            if (c == null) continue;
            if (c.transform.IsChildOf(transform)) continue;
            if (c.GetComponentInParent<Player>() != null) continue;
            if (c.GetComponentInParent<CarryableItem>() != null) continue;
            if (c.GetComponentInParent<MotherAI>() != null) continue;
            if (c.GetComponentInParent<CatAI>() != null) continue;

            if (groundHits[i].distance < best)
            {
                best = groundHits[i].distance;
                groundY = groundHits[i].point.y;
                found = true;
            }
        }
        return found;
    }

    #endregion

    // Owner: stop controlling the flight (gravity back on)
    public void StopLocalFlight()
    {
        if (!flightLocal) return;

        flightLocal = false;
        isLanding = false;
        rb.useGravity = true;
    }

    // Server: make the fairy fall (caught / played dead / thrown out / died / the day starts again)
    public void ServerForceLand()
    {
        if (!IsServer) return;
        netFlying.Value = false;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void SetFlyingRpc(bool value)
    {
        if (value)
        {
            if (Toy.CharacterType != Player.ToyCharacterType.Fairy || Toy.IsClimbing()
                || Toy.IsPlayingDead() || Toy.IsCaught() || Toy.IsFrozenOutside || Toy.IsDeadSpectator())
                return;
        }

        netFlying.Value = value;
    }

    private void OnFlyingChanged(bool oldVal, bool newVal)
    {
        // Everybody (also the other players' copies of this toy) turns gravity off while she flies
        if (rb != null) rb.useGravity = !newVal;

        if (newVal)
        {
            Toy.PlaySFX(Toy.AbilityUseSfx);
        }
        else if (IsOwner)
        {
            // The server ended the flight (caught / played dead / died)
            flightLocal = false;
            isLanding = false;
        }
    }
}
