using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// The Fairy's ability: fly up with her wings (F), press F again to land. Goes on the FAIRY prefab only.
/// The owner controls the flight; the server only keeps the "is flying" state that everybody can see.
///
/// Carrying: the Fairy CAN fly while she carries an item. She picks it up on the ground (E), flies up (F) with the item
/// floating in front of her, and lets it go where she wants (E).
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

    private readonly NetworkVariable<bool> netFlying = new NetworkVariable<bool>(false); // the fairy is in the air

    private Rigidbody rb;

    // Owner only
    private bool flightLocal;   // this client is controlling a flight right now
    private bool isLanding;     // descending gradually
    private float flyTargetY;   // the height the fairy rises to
    private float flightTimer;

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
            // Smoothly rise to the target height, then hover there
            vy = Mathf.Clamp((flyTargetY - transform.position.y) * 4f, -riseSpeed, riseSpeed);
        }

        rb.linearVelocity = new Vector3(flat.x, vy, flat.z);

        if (Toy.MovementInput.sqrMagnitude > 0.01f)
        {
            Toy.EmitSoundRadius(flyNoiseRadius);
        }
    }

    // Owner: stop controlling the flight (gravity back on)
    public void StopLocalFlight()
    {
        if (!flightLocal) return;

        flightLocal = false;
        isLanding = false;
        rb.useGravity = true;
    }

    // Server: make the fairy fall (caught / played dead / thrown out / died)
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