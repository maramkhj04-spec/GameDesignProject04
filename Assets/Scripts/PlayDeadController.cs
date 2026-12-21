using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Play dead (Q): the toy tips over and lies still like an ordinary toy. This is the only way to avoid
/// being caught by the Mother. Press Q again to stand up.
///
/// Knocked down: when the Cat hits a toy, the toy falls down by itself like playing dead, its screen goes dark for a
/// moment (it "closes its eyes"), and after "Knockdown Seconds" it gets up by itself. Q does not work meanwhile.
///
/// Goes on EVERY toy prefab.
/// </summary>
public class PlayDeadController : ToyAbility
{
    [Header("Play Dead (Q key)")]
    [Tooltip("Small starting push when the toy tips over (radians per second). Gravity does the rest")]
    [SerializeField] private float toppleSpeed = 3f;
    [Tooltip("While lying dead the toy turns slower and slower (stops it from rolling / rocking, e.g. a capsule or sphere collider)")]
    [SerializeField] private float deadAngularDamping = 4f;
    [Tooltip("After this many seconds lying on the floor, the toy is locked in place (no more rotating)")]
    [SerializeField] private float deadSettleTime = 1.5f;

    [Header("Knocked down by the Cat")]
    [Tooltip("When the Cat hits this toy it falls down for this many seconds, then gets up by itself. Q does not work during that time")]
    [SerializeField] private float knockdownSeconds = 2.5f;
    [Tooltip("The screen of the toy that was hit goes dark for a moment (it closes its eyes) and then opens again")]
    [SerializeField] private bool blinkScreen = true;

    private readonly NetworkVariable<bool> netPlayingDead = new NetworkVariable<bool>(false);
    private readonly NetworkVariable<bool> netKnockedDown = new NetworkVariable<bool>(false);

    private Rigidbody rb;
    private Collider ownCollider;

    private float uprightHalfHeight;    // collider half height while standing
    private float yawBeforeDead;        // the direction the toy was facing before it fell
    private float normalAngularDamping; // the Rigidbody's angular damping while alive
    private float deadTimer;            // seconds since the toy started to fall
    private bool deadSettled;           // the toy is locked on the floor

    private float knockdownEndTime;     // server: when the toy gets up
    private float knockStartTime;       // owner: when the knockdown reached this machine (for the screen)
    private float blinkAlpha;           // owner: how dark the screen is

    public bool IsDead => netPlayingDead.Value;
    public bool IsKnockedDown => netKnockedDown.Value;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        ownCollider = GetComponent<Collider>();
        uprightHalfHeight = ownCollider != null ? ownCollider.bounds.extents.y : 0.5f;
        normalAngularDamping = rb.angularDamping;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        netPlayingDead.OnValueChanged += OnPlayDeadChanged;
        netKnockedDown.OnValueChanged += OnKnockedDownChanged;

        // Players who join late: apply the state that already exists
        if (netPlayingDead.Value) rb.constraints = RigidbodyConstraints.None;
    }

    public override void OnNetworkDespawn()
    {
        netPlayingDead.OnValueChanged -= OnPlayDeadChanged;
        netKnockedDown.OnValueChanged -= OnKnockedDownChanged;
        base.OnNetworkDespawn();
    }

    private void Update()
    {
        // Server: the knockdown is over, the toy gets up by itself
        if (IsServer && IsSpawned && netKnockedDown.Value && Time.time >= knockdownEndTime)
        {
            netKnockedDown.Value = false;
            netPlayingDead.Value = false;
        }

        if (IsOwner) UpdateBlink();

        if (!Toy.CanReceiveInput) return;

        if (Keyboard.current != null && Keyboard.current.qKey.wasPressedThisFrame)
        {
            TogglePlayDeadRpc();
        }
    }

    private void FixedUpdate()
    {
        // Playing dead: the toy falls, then it is locked on the floor
        if (!IsDead || !Toy.CanReceiveInput) return;
        SettleDeadToy();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void TogglePlayDeadRpc()
    {
        // Knocked down by the Cat: the toy gets up only when the time is over
        if (netKnockedDown.Value) return;

        netPlayingDead.Value = !netPlayingDead.Value;

        // Playing dead in the air = the fairy falls (falling physics)
        if (netPlayingDead.Value)
        {
            FairyFlight flight = GetComponent<FairyFlight>();
            if (flight != null) flight.ServerForceLand();
        }
    }

    /// <summary>
    /// SERVER. The Cat hit this toy: it falls down like playing dead and gets up by itself after "Knockdown Seconds".
    /// If the toy is already playing dead on purpose, nothing changes (it stays down until the player gets up).
    /// </summary>
    public void ServerKnockDown()
    {
        if (!IsServer || !IsSpawned) return;
        if (netPlayingDead.Value) return;
        if (knockdownSeconds <= 0f) return;

        knockdownEndTime = Time.time + knockdownSeconds;
        netKnockedDown.Value = true;
        netPlayingDead.Value = true;

        FairyFlight flight = GetComponent<FairyFlight>();
        if (flight != null) flight.ServerForceLand();
    }

    // >>> NEW: the day starts again (ToyRespawn calls it on the server): the toy stands up, no knockdown
    public void ServerResetForNewDay()
    {
        if (!IsServer || !IsSpawned) return;
        netKnockedDown.Value = false;
        netPlayingDead.Value = false;
    }

    private void OnKnockedDownChanged(bool oldVal, bool newVal)
    {
        if (newVal) knockStartTime = Time.time;
    }

    private void OnPlayDeadChanged(bool oldVal, bool newVal)
    {
        // Dead = rotation is free (the toy can tip over). Alive = locked upright again.
        rb.constraints = newVal ? RigidbodyConstraints.None : RigidbodyConstraints.FreezeRotation;

        if (newVal)
        {
            Toy.PlaySFX(Toy.PlayDeadFallSfx);
            Debug.Log($"{gameObject.name} played dead to fool the Mother!");
            if (IsOwner) TopplePhysics();
        }
        else if (IsOwner)
        {
            StandUp();
        }
    }

    // The owner simulates its own toy, so it is the one that knocks it over
    private void TopplePhysics()
    {
        FairyFlight flight = GetComponent<FairyFlight>();
        if (flight != null) flight.StopLocalFlight();
        if (rb.isKinematic) return;

        // Start of the fall: the settle timer starts, and the toy turns slower and slower
        // (a round collider would otherwise keep rolling / rocking for a long time)
        deadTimer = 0f;
        deadSettled = false;
        rb.angularDamping = deadAngularDamping;

        yawBeforeDead = transform.eulerAngles.y;

        // It falls to its left or to its right (random)
        Vector3 side = transform.right * (Random.value < 0.5f ? 1f : -1f);
        side.y = 0f;
        side.Normalize();

        // Stop the walking (keep falling with gravity)
        rb.linearVelocity = new Vector3(0f, rb.linearVelocity.y, 0f);

        // A box standing flat is very stable: a plain spin just makes it wobble and fall back.
        // So we move the center of mass past the edge of its base, and gravity tips it over by itself.
        Bounds b = ownCollider != null ? ownCollider.bounds : new Bounds(transform.position, Vector3.one);
        float reach = Mathf.Max(b.extents.x, b.extents.z) * 1.15f;
        rb.centerOfMass = transform.InverseTransformPoint(rb.worldCenterOfMass + side * reach);

        // A small push to start the fall (axis = up x side makes the top lean towards "side")
        rb.angularVelocity = Vector3.Cross(Vector3.up, side) * toppleSpeed;
    }

    // Owner, every physics step while playing dead: after the fall, lock the toy on the floor
    private void SettleDeadToy()
    {
        if (deadSettled || rb.isKinematic) return;

        deadTimer += Time.fixedDeltaTime;
        if (deadTimer < deadSettleTime) return;

        deadSettled = true;
        rb.angularVelocity = Vector3.zero;
        rb.ResetCenterOfMass();
        rb.constraints = RigidbodyConstraints.FreezeRotation; // no more rolling / rocking / spinning
    }

    // Q again (or the knockdown is over): back on its feet, facing the same way as before
    private void StandUp()
    {
        rb.angularDamping = normalAngularDamping;
        deadSettled = false;
        rb.ResetCenterOfMass(); // back to the normal center of mass
        if (rb.isKinematic) return;

        // A lying toy is lower than a standing one: lift it a little so it doesn't stand inside the floor
        float lyingHalfHeight = ownCollider != null ? ownCollider.bounds.extents.y : uprightHalfHeight;
        float lift = Mathf.Max(0f, uprightHalfHeight - lyingHalfHeight) + 0.05f;

        transform.position += Vector3.up * lift;
        transform.rotation = Quaternion.Euler(0f, yawBeforeDead, 0f);
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
    }

    #region Screen: the toy "closes its eyes" when the Cat hits it (owner only)

    private void UpdateBlink()
    {
        float target = 0f;

        if (blinkScreen && netKnockedDown.Value)
        {
            float t = Time.time - knockStartTime;
            float closing = Mathf.Clamp01(t / 0.2f);                       // quickly dark
            float opening = Mathf.Clamp01((knockdownSeconds - t) / 0.7f);  // slowly opens before it gets up
            target = Mathf.Min(closing, opening);
        }

        blinkAlpha = target;
    }

    private void OnGUI()
    {
        if (!IsSpawned || !IsOwner || blinkAlpha <= 0.01f) return;

        GUI.matrix = Matrix4x4.identity; // other OnGUI scripts scale the matrix
        GUI.depth = -1000;               // on top of the other HUD

        GUI.color = new Color(0f, 0f, 0f, blinkAlpha);
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
        GUI.color = Color.white;
    }

    #endregion
}