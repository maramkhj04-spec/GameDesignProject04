using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Toy player - CORE script (Netcode for GameObjects).
///
/// This script only does what EVERY toy does: walk, sprint, jump, make noise, interact, and keep the
/// shared state (spectator, health link). Everything special lives in its own component on the same prefab:
///
///   Every toy : PlayDeadController (Q)   MotherCatchHandler   CarryController (E)   PlayerHealth   PlayerCameraSetup
///   Giraffe   : GiraffeSeat   (the seat the others climb on)
///   Fairy     : FairyFlight (F)   + ToyClimber (C)
///   Robot     : RobotArm (F)      + ToyClimber (C)
///   Bunny     : BunnyHearing (F)  + ToyClimber (C)
///
/// Prefab setup (every toy prefab):
///   NetworkObject, NetworkTransform (Authority Mode = Owner), NetworkRigidbody, Rigidbody, Collider, AudioSource
///
/// Rules of thumb:
///   - The OWNER (the player controlling the toy) moves it and sends "commands" to the server.
///   - The SERVER is the only one who changes the shared state (NetworkVariables).
///   - The other scripts ask this one with the Is...() methods below ("can this toy act right now?").
/// </summary>
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(AudioSource))]
[RequireComponent(typeof(PlayDeadController))]
[RequireComponent(typeof(MotherCatchHandler))]
public class Player : NetworkBehaviour
{
    public enum ToyCharacterType { Giraffe, Fairy, Robot, Bunny }

    // "nobody" for the id references (carrier / climbing / carried item)
    public const ulong NoId = ulong.MaxValue;

    [Header("Toy Profile")]
    [SerializeField] private ToyCharacterType characterType;
    [SerializeField] private float moveSpeed = 5.0f;
    [SerializeField] private float sprintMultiplier = 1.4f;

    [Header("Jump")]
    [SerializeField] private float jumpForce = 6.0f;
    [SerializeField] private LayerMask groundLayers = ~0; // Everything by default
    [SerializeField] private float groundCheckExtra = 0.1f;
    [Tooltip("Jump strength while carrying a lifted item. 1 = the same jump as without an item, lower = a heavier item gives a lower jump")]
    [SerializeField] private float carryJumpMultiplier = 1f;

    [Header("Sound Emission (Cat Chase System)")]
    [SerializeField] private float walkNoiseRadius = 3.0f;
    [SerializeField] private float sprintNoiseRadius = 8.0f;
    [Tooltip("Clients send their noise to the server at most this often (seconds)")]
    [SerializeField] private float noiseSendInterval = 0.2f;

    [Header("Interaction (Left mouse button)")]
    [SerializeField] private float interactRange = 2.0f;
    [SerializeField] private LayerMask interactableLayer;
    [SerializeField] private Transform interactOrigin;   // Drag PlayerCamera here (First Person raycast origin)

    [Header("Audio & SFX System")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip footstepSfx;
    [SerializeField] private AudioClip playDeadFallSfx;
    [SerializeField] private AudioClip takeDamageSfx;
    [SerializeField] private AudioClip abilityUseSfx;
    [SerializeField] private AudioClip interactSfx;
    [SerializeField] private AudioClip thrownOutsideSfx;
    [SerializeField] private AudioClip spectatorDeathSfx;

    // Shared state that belongs to the core (the others own their own NetworkVariables)
    private readonly NetworkVariable<bool> netDeadSpectator = new NetworkVariable<bool>(false);

    // The other parts of this toy (null when the prefab doesn't have them)
    private PlayerHealth health;
    private PlayDeadController playDead;
    private MotherCatchHandler catchHandler;
    private FairyFlight flight;
    private ToyClimber climber;
    private GiraffeSeat seat;
    private CarryController carry;

    private Rigidbody rb;
    private Collider ownCollider;
    private Vector3 movementInput;
    private bool jumpRequested;
    private float nextNoiseSendTime;

    // ------------------------------------------------------------------
    // Things the other toy scripts need
    // ------------------------------------------------------------------
    public Rigidbody Body => rb;
    public float InteractRange => interactRange;   // how far the toy can click (the paper edges scale their hold range with it)
    public Collider BodyCollider => ownCollider;
    public Vector3 MovementInput => movementInput;
    public ToyCharacterType CharacterType => characterType;
    public float MoveSpeed => moveSpeed;
    public float JumpForce => jumpForce;
    public PlayerHealth Health => health;

    public AudioClip FootstepSfx => footstepSfx;
    public AudioClip AbilityUseSfx => abilityUseSfx;
    public AudioClip PlayDeadFallSfx => playDeadFallSfx;
    public AudioClip ThrownOutsideSfx => thrownOutsideSfx;

    // True only if the toy is thrown outside AND is not allowed to act there (see MotherCatchHandler)
    public bool IsFrozenOutside => catchHandler != null && catchHandler.IsFrozenOutside;

    // This machine controls the toy and nothing took the control away (dead-spectator / caught / frozen outside).
    // Playing dead is NOT checked here, because Q must still work to get up again.
    public bool CanReceiveInput => IsOwner && !netDeadSpectator.Value && !IsFrozenOutside && !IsCaught();

    // Same, and the toy is not lying "dead" on the floor: it can walk, use abilities, carry...
    // (riding the skateboard also takes the control: the board moves the toy, so walking / carrying / abilities are off)
    public bool CanAct => CanReceiveInput && !IsPlayingDead() && !IsRiding();

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        ownCollider = GetComponent<Collider>();

        health = GetComponent<PlayerHealth>();
        playDead = GetComponent<PlayDeadController>();
        catchHandler = GetComponent<MotherCatchHandler>();
        flight = GetComponent<FairyFlight>();
        climber = GetComponent<ToyClimber>();
        seat = GetComponent<GiraffeSeat>();
        carry = GetComponent<CarryController>();

        if (audioSource == null) audioSource = GetComponent<AudioSource>();
    }

    #region Network lifecycle

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (health != null) health.HealthChanged += OnHealthChanged;
        netDeadSpectator.OnValueChanged += OnSpectatorStateChanged;

        if (health == null) Debug.LogWarning($"{name}: add a PlayerHealth component to this toy prefab (the Cat needs it).");
        if (playDead == null) Debug.LogError($"{name}: add a PlayDeadController component to this toy prefab.");
        if (catchHandler == null) Debug.LogError($"{name}: add a MotherCatchHandler component to this toy prefab.");
        if (carry == null) Debug.LogWarning($"{name}: add a CarryController component if this toy should carry items.");
    }

    public override void OnNetworkDespawn()
    {
        if (health != null) health.HealthChanged -= OnHealthChanged;
        netDeadSpectator.OnValueChanged -= OnSpectatorStateChanged;

        base.OnNetworkDespawn();
    }

    // Finds a spawned network object by its id (the carrier / the Giraffe being climbed / the carried item)
    public NetworkObject Resolve(ulong id)
    {
        if (id == NoId || NetworkManager == null || NetworkManager.SpawnManager == null) return null;
        return NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id, out NetworkObject obj) ? obj : null;
    }

    #endregion

    private void Update()
    {
        if (!CanAct)
        {
            jumpRequested = false;
            movementInput = Vector3.zero; // no old key press is left when the toy gets the control back
            return;
        }

        // Jump input (Spacebar) - not while flying or riding the Giraffe. Carrying an item does NOT stop the jump
        if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame
            && !IsFlightActive() && !IsClimbing() && !IsRiding())
        {
            jumpRequested = true;
        }

        HandleMovementInput();

        // Interact Input (Left Mouse Button)
        if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame
            && Cursor.lockState == CursorLockMode.Locked)
        {
            // Send the camera's position and direction so the server raycasts from where the player is looking
            Transform origin = interactOrigin != null ? interactOrigin : transform;
            InteractRpc(origin.position, origin.forward);
        }
    }

    private void FixedUpdate()
    {
        if (!IsOwner) return;

        // Caught / thrown out / spectator: stop sliding (keep falling with gravity)
        if (IsCaught() || IsFrozenOutside || netDeadSpectator.Value)
        {
            jumpRequested = false;
            if (!rb.isKinematic)
                rb.linearVelocity = new Vector3(0f, rb.linearVelocity.y, 0f);
            return;
        }

        // Playing dead: PlayDeadController handles the fall
        if (IsPlayingDead()) return;

        // Flying (FairyFlight), riding the Giraffe (ToyClimber) and riding the skateboard move the toy themselves
        if (IsFlightActive() || IsClimbing() || IsRiding())
        {
            jumpRequested = false;
            return;
        }

        // A lifted item is heavy: no sprinting, and everybody carrying it walks slower
        CarryableItem carried = CarriedItem;
        bool carryingLifted = carried != null && carried.IsLifted;

        bool isSprinting = Keyboard.current != null && Keyboard.current.leftShiftKey.isPressed && !carryingLifted;
        float currentSpeed = isSprinting ? moveSpeed * sprintMultiplier : moveSpeed;
        if (carryingLifted) currentSpeed *= carried.SpeedMultiplier;

        // Apply movement physics (relative to the direction the player is facing - First Person)
        Vector3 targetVelocity = transform.TransformDirection(movementInput) * currentSpeed;
        float verticalVelocity = rb.linearVelocity.y;

        // Jump only when standing on something
        if (jumpRequested && IsGrounded())
        {
            verticalVelocity = jumpForce * (carryingLifted ? carryJumpMultiplier : 1f);
        }
        jumpRequested = false;

        rb.linearVelocity = new Vector3(targetVelocity.x, verticalVelocity, targetVelocity.z);

        // Emit noise to attract Cat NPC if moving
        if (movementInput.sqrMagnitude > 0.01f)
        {
            EmitSoundRadius(isSprinting ? sprintNoiseRadius : walkNoiseRadius);
        }
    }

    #region Input, Ground & Noise

    private void HandleMovementInput()
    {
        float moveX = 0f;
        float moveZ = 0f;

        if (Keyboard.current != null)
        {
            if (Keyboard.current.aKey.isPressed || Keyboard.current.leftArrowKey.isPressed) moveX -= 1f;
            if (Keyboard.current.dKey.isPressed || Keyboard.current.rightArrowKey.isPressed) moveX += 1f;
            if (Keyboard.current.sKey.isPressed || Keyboard.current.downArrowKey.isPressed) moveZ -= 1f;
            if (Keyboard.current.wKey.isPressed || Keyboard.current.upArrowKey.isPressed) moveZ += 1f;
        }

        if (Gamepad.current != null)
        {
            Vector2 stick = Gamepad.current.leftStick.ReadValue();
            if (stick.sqrMagnitude > 0.01f)
            {
                moveX = stick.x;
                moveZ = stick.y;
            }
        }

        movementInput = new Vector3(moveX, 0f, moveZ).normalized;
    }

    public bool IsGrounded()
    {
        // Ray starts at the collider center, so it ignores our own collider and hits the ground below
        float halfHeight = ownCollider != null ? ownCollider.bounds.extents.y : 0.5f;
        Vector3 origin = ownCollider != null ? ownCollider.bounds.center : transform.position;
        return Physics.Raycast(origin, Vector3.down, halfHeight + groundCheckExtra, groundLayers, QueryTriggerInteraction.Ignore);
    }

    // The biggest noise this toy can really make (the server uses it to ignore impossible noise from a client)
    public float MaxNoiseRadius
    {
        get
        {
            float max = Mathf.Max(walkNoiseRadius, sprintNoiseRadius);
            if (flight != null) max = Mathf.Max(max, flight.FlyNoiseRadius);
            return max;
        }
    }

    // The Cat AI runs on the SERVER only, so the noise has to reach the server:
    //   host (server) : delivered directly
    //   client        : sent with an RPC (at most every "Noise Send Interval" seconds, to keep the traffic low)
    public void EmitSoundRadius(float radius)
    {
        if (IsServer)
        {
            CatAI.BroadcastNoise(transform.position, radius);
            return;
        }

        if (Time.time < nextNoiseSendTime) return;
        nextNoiseSendTime = Time.time + noiseSendInterval;
        EmitNoiseRpc(transform.position, radius);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void EmitNoiseRpc(Vector3 position, float radius)
    {
        CatAI.BroadcastNoise(position, Mathf.Min(radius, MaxNoiseRadius));
    }

    #endregion

    #region Interaction

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void InteractRpc(Vector3 rayOrigin, Vector3 rayDirection)
    {
        if (Physics.Raycast(rayOrigin, rayDirection, out RaycastHit hit, interactRange, interactableLayer))
        {
            PlayInteractSfxRpc();
            hit.collider.SendMessage("OnInteract", this, SendMessageOptions.DontRequireReceiver);
        }
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void PlayInteractSfxRpc()
    {
        PlaySFX(interactSfx);
    }

    #endregion

    #region Health & Spectator

    // Called by the Cat (on the server). Forwards to this toy's own PlayerHealth.
    public void ServerTakeDamage(int amount)
    {
        if (!IsServer || netDeadSpectator.Value) return;
        if (health != null) health.ServerTakeDamage(amount);
    }

    // Called by PlayerHealth (on the server) when the HP reaches 0
    public void ServerBecomeSpectator()
    {
        if (!IsServer) return;

        netDeadSpectator.Value = true;
        if (flight != null) flight.ServerForceLand();
    }

    // Called by ReviveStation (on the server): the dead toy comes back to life with part of its health
    public void ServerRevive(float healthFraction)
    {
        if (!IsServer || !netDeadSpectator.Value) return;

        netDeadSpectator.Value = false;
        if (health != null) health.ServerRevive(healthFraction);
    }

    private void OnHealthChanged(int oldHp, int newHp)
    {
        if (newHp < oldHp)
        {
            PlaySFX(takeDamageSfx);
            Debug.Log($"{gameObject.name} was hit by the Cat! HP: {newHp}");
        }
    }

    private void OnSpectatorStateChanged(bool oldVal, bool newVal)
    {
        if (newVal)
        {
            PlaySFX(spectatorDeathSfx);
            Debug.Log("Player lost all HP to the cat and became a Spectator!");
            // Turn off renderers or activate spectator camera
        }
    }

    #endregion

    #region Mother Catch (called by MotherAI on the server) - the work is done in MotherCatchHandler

    public void ServerSetCaught()
    {
        if (catchHandler != null) catchHandler.ServerSetCaught();
    }

    public void ServerPickUp(NetworkObject mother)
    {
        if (catchHandler != null) catchHandler.ServerPickUp(mother);
    }

    public void ServerThrowOutside(Vector3 position)
    {
        if (catchHandler != null) catchHandler.ServerThrowOutside(position);
    }

    public void ServerCatchByMother()
    {
        if (catchHandler != null) catchHandler.ServerCatchByMother();
    }

    #endregion

    #region Carrying (forwarded to CarryController, used by CarryableItem / RobotArm)

    public CarryableItem CarriedItem => carry != null ? carry.CarriedItem : null;

    public bool TryGetCarryReach(CarryableItem item, out Vector3 point, out float range)
    {
        if (carry != null) return carry.TryGetCarryReach(item, out point, out range);

        point = transform.position;
        range = item.PickupRange;
        return true;
    }

    public float CarryBreakDistance(float defaultDistance)
    {
        return carry != null ? carry.CarryBreakDistance(defaultDistance) : defaultDistance;
    }

    public void ServerClearCarrying(ulong itemId)
    {
        if (carry != null) carry.ServerClearCarrying(itemId);
    }

    public bool IsBusyForCarry()
    {
        return carry != null ? carry.IsBusyForCarry() : true;
    }

    public bool IsCarrying() => carry != null && carry.IsCarrying;
    public bool IsCarryingLifted() => carry != null && carry.IsCarryingLifted;

    // --- Task items (TaskItem): special rules, like the hanger ---

    // The Fairy may fly while carrying this item (the hanger has to go up to the wardrobe handle)
    public bool CarriedItemAllowsFlying
    {
        get
        {
            CarryableItem item = CarriedItem;
            if (item == null) return false;

            TaskItem rule = item.GetComponent<TaskItem>();
            return rule != null && rule.AllowFlyingWhileCarried;
        }
    }

    // False if the item is only for another toy (only the Fairy can carry the hanger)
    public bool CanCarry(CarryableItem item)
    {
        if (item == null) return false;

        TaskItem rule = item.GetComponent<TaskItem>();
        return rule == null || rule.CanBeCarriedBy(characterType);
    }

    #endregion

    #region Audio Helpers

    public void PlaySFX(AudioClip clip)
    {
        if (clip != null && audioSource != null)
        {
            audioSource.PlayOneShot(clip);
        }
    }

    // Plays only the first "seconds" of the clip (for a long clip used as a short sound, like a footstep)
    private AudioSource cutSource;
    private int cutToken;
    public void PlaySFXCut(AudioClip clip, float seconds)
    {
        if (clip == null || audioSource == null) return;
        if (seconds <= 0f || seconds >= clip.length) { audioSource.PlayOneShot(clip); return; }

        if (cutSource == null)
        {
            cutSource = gameObject.AddComponent<AudioSource>();
            cutSource.playOnAwake = false;
            cutSource.loop = false;
            cutSource.outputAudioMixerGroup = audioSource.outputAudioMixerGroup;
            cutSource.spatialBlend = audioSource.spatialBlend;
            cutSource.minDistance = audioSource.minDistance;
            cutSource.maxDistance = audioSource.maxDistance;
            cutSource.rolloffMode = audioSource.rolloffMode;
            cutSource.dopplerLevel = audioSource.dopplerLevel;
            cutSource.spread = audioSource.spread;
            cutSource.volume = audioSource.volume;
        }

        cutSource.Stop();
        cutSource.clip = clip;
        cutSource.Play();
        StartCoroutine(StopCutAfter(++cutToken, seconds));
    }

    private IEnumerator StopCutAfter(int token, float seconds)
    {
        yield return new WaitForSeconds(seconds);
        if (token == cutToken && cutSource != null) cutSource.Stop();
    }

    #endregion

    // ------------------------------------------------------------------
    // State questions (used by MotherAI, CatAI, the abilities, the items...)
    // ------------------------------------------------------------------
    public bool IsThrownOutside() => catchHandler != null && catchHandler.IsThrownOutside;
    public bool IsDeadSpectator() => netDeadSpectator.Value;
    public bool IsCaught() => catchHandler != null && catchHandler.IsCaught;
    public bool IsCarried() => catchHandler != null && catchHandler.IsCarried;
    public bool IsPlayingDead() => playDead != null && playDead.IsDead;

    public bool IsFlying() => flight != null && flight.IsFlying;
    public bool IsFlightActive() => flight != null && flight.IsFlightActive;
    public bool IsClimbing() => climber != null && climber.IsClimbing;
    public bool IsRiding() => Skateboard.IsRiding(this);   // standing on a skateboard

    public Transform GetClimbAttachPoint() => seat != null ? seat.SeatPoint : null;
    public ToyCharacterType GetCharacterType() => characterType;
}