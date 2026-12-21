using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

/// <summary>
/// Robot ability (F key): extends the right hand to the point in the middle of the screen (the crosshair).
/// A LineRenderer connects two points:
///   Arm Anchor  : FIXED point at the wrist, on the robot's body (never moves with the hand)
///   Hand Anchor : point on the palm, moves with the hand
///
/// Rest pose: when the hand is NOT extended it sits at the pose it has in the prefab, plus a small raise
/// ("Rest Raise Offset" / "Rest Raise Angle") so the arm does not hang straight down.
///
/// Auto retract: if there is nothing in front of the hand (no wall, item or toy within reach),
/// the hand comes back by itself. It stays out only while it is aiming at something, or holding an item.
///
/// Carrying (E key): the Robot does NOT pick items up with its body. With the hand extended,
/// aim at a CarryableItem and press E. The hand pulls the item to a carry point IN FRONT of the Robot
/// ("Carry Offset") and the item moves WITH the Robot, like with every other toy. The hand holds the item
/// until the hand is pulled back (F) or E is pressed again. See CarryController.TryGetCarryReach.
///
/// Ball (E key): with the hand extended, aim at a ThrowableBall and press E. The hand grabs it, comes back,
/// and the ball stays on the palm. E drops it, the right mouse button throws it (see ThrowableBall).
///
/// Put this on the Robot prefab (next to Player). No changes needed in other scripts.
///
/// >>> NEW (animation): with an "Animator" assigned (the Robot MODEL child), this script also drives two Animator layers:
///   Arm layer     : the raise-arm clip (Robot_hand_Baked). F raises the arm, the clip runs BACKWARDS to lower it.
///   Fingers layer : the hand clip (Hand.fbx "Baked"). The hand closes while it holds an item or the ball, else it opens.
/// The resting hand then follows the animation (the clips keep the hand bone at the wrist), so "Rest Raise" is not used.
/// The body layer (layer 0) is driven by ToyAnimator only.
///
/// Setup:
///   Aim Camera  : PlayerCamera
///   Arm Anchor  : empty object at the wrist. Child of the ROBOT BODY, NOT a child of the hand
///   Hand        : the hand model (a child of the robot, at its rest position, no Collider)
///   Hand Anchor : empty child of the HAND, on the palm where the line stays attached (the ball sits here too)
///   Line        : a LineRenderer with a material (the script sets Use World Space by itself)
///
/// Networking:
///   The OWNER decides (F key + where he aims) and writes two NetworkVariables.
///   Everybody (also the owner) reads them and moves the hand locally, so all players see the same arm.
///   While an item is held, every machine moves the hand to the item (Player already syncs the held item).
/// </summary>
[RequireComponent(typeof(Player))]
public class RobotArm : NetworkBehaviour
{
    [Header("References")]
    [SerializeField] private Transform aimCamera;    // Drag PlayerCamera here
    [SerializeField] private Transform armAnchor;    // Line start: fixed at the wrist (NOT a child of the hand)
    [SerializeField] private Transform hand;         // The hand model
    [SerializeField] private Transform handAnchor;   // Line end: on the palm (child of the hand)
    [SerializeField] private LineRenderer line;

    [Header("Reach")]
    [SerializeField] private float maxReach = 4f;        // Farthest the hand can go from the arm anchor
    [SerializeField] private float aimDistance = 10f;    // How far the crosshair ray looks
    [SerializeField] private LayerMask aimMask = ~0;
    [SerializeField] private Vector3 handRotationOffset; // Fix the hand direction if the model faces a different way

    [Header("Grab")]
    [Tooltip("How close the hand must be to an item or a ball (from the aim point to its edge) to grab it with E")]
    [SerializeField] private float grabRadius = 0.75f;

    [Header("Carrying an item (E)")]
    [Tooltip("Where the Robot holds a carried item, relative to its body: x = right, y = up, z = the gap between the wrist and the NEAR edge of the item. The hand pulls the item here, and from then on the item moves with the Robot")]
    [SerializeField] private Vector3 carryOffset = new Vector3(0.25f, 0.3f, 0.8f);

    // >>> NEW (item 3): the rest pose of the hand
    [Header("Rest pose (the hand when it is NOT extended)")]
    [Tooltip("Moves the resting hand, in the ROBOT's directions: x = right, y = up, z = forward (meters). A small value, for example (0, 0.08, 0.05). All zeros = the pose of the prefab, as before")]
    [SerializeField] private Vector3 restRaiseOffset = new Vector3(0f, 0.08f, 0.05f);
    [Tooltip("Swings the resting hand forward / up around the Robot's left-right axis (degrees). 0 = the prefab pose, 15 - 25 = relaxed arm. If it swings the wrong way, make it negative")]
    [SerializeField] private float restRaiseAngle = 20f;

    [Header("Auto Retract")]
    [Tooltip("ON: the hand comes back by itself when there is nothing in front of it")]
    [SerializeField] private bool autoRetract = true;
    [Tooltip("How long (seconds) the hand stays out in the air, fully extended, before it comes back")]
    [SerializeField] private float airRetractDelay = 0.15f;

    [Header("Feel")]
    [SerializeField] private bool holdToExtend = false;  // false = press F to extend, press again to retract
    [SerializeField] private float extendTime = 0.25f;
    [SerializeField] private float retractTime = 0.2f;
    [SerializeField] private float followSpeed = 20f;    // How fast the hand follows the crosshair

    [Header("Line")]
    [SerializeField] private int lineSegments = 12;
    [SerializeField] private float sag = 0f;             // 0 = straight line. Try 0.2 for a soft rope look

    [Header("HUD (owner only)")]
    [SerializeField] private bool showBallPrompt = true;

    // >>> NEW (animation): the Arm and Fingers layers of the model's Animator
    [Header("Animation (optional, Arm + Fingers layers)")]
    [Tooltip("The Animator on the Robot MODEL child. Empty = no arm / finger animation (old behaviour)")]
    [SerializeField] private Animator animator;
    [SerializeField] private string armLayerName = "Arm";
    [SerializeField] private string armStateName = "ArmRaise";
    [SerializeField] private string fingerLayerName = "Fingers";
    [SerializeField] private string fingerStateName = "HandGrip";
    [Tooltip("Seconds to raise (or lower) the arm")]
    [SerializeField] private float armRaiseTime = 0.5f;
    [Tooltip("Seconds to close (or open) the fingers")]
    [SerializeField] private float gripTime = 0.15f;
    [Tooltip("The hand mesh renderers. The skinned hand mesh is NOT a child of the hand bone, so it is listed here (kept visible for the owner)")]
    [SerializeField] private Renderer[] handRenderers;

    // Written by the owner, read by everybody
    private readonly NetworkVariable<bool> netExtended = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<Vector3> netAimPoint = new NetworkVariable<Vector3>(
        Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    private Player player;
    private Vector3 restLocalPos;
    private Quaternion restLocalRot;
    private float t;                  // 0 = hand at rest, 1 = fully extended
    private Vector3 smoothedPoint;    // Where the hand is heading (smoothed)
    private Vector3 localAim;         // Owner only: the point he is aiming at right now
    private bool visibilityFixed;
    private GUIStyle promptStyle;

    // Auto retract (owner only)
    private float airTimer;           // How long the hand has been out with nothing in front of it
    private bool autoRetracted;       // Hold mode: F is still held after the hand came back, wait until it is released

    // >>> NEW (animation)
    private int armLayer = -1;
    private int fingerLayer = -1;
    private int armStateHash;
    private int fingerStateHash;
    private float armT;               // 0 = arm down, 1 = arm raised (plays the clip forwards / backwards)
    private float gripT;              // 0 = hand open, 1 = hand closed
    private Vector3 animRestPos;      // the hand pose written by the Animator this frame
    private Quaternion animRestRot;

    // The Animator moves the resting hand (the clips keep the hand bone at the wrist)
    private bool UseAnimatedRest => animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null;

    private static readonly RaycastHit[] hits = new RaycastHit[16];

    // Used by Player / CarryableItem / ThrowableBall (the server reads these too, they are synced)
    public bool IsExtended => netExtended.Value;
    public Vector3 AimPoint => netAimPoint.Value;
    public float MaxReach => maxReach;
    public float GrabRadius => grabRadius;

    // Where a held ball sits: on the palm
    public Vector3 HandHoldPosition =>
        handAnchor != null ? handAnchor.position : (hand != null ? hand.position : transform.position);

    /// <summary>
    /// Where the CENTER of a carried item is held: in front of the Robot, a bit to the right and up.
    /// "halfSizeAhead" = half the size of the item in the direction the Robot looks, so a big item does not touch the Robot.
    /// The item follows this point, so it moves with the Robot (nothing is left behind and the arm does not stretch).
    /// </summary>
    public Vector3 GetCarryHoldPosition(float halfSizeAhead)
    {
        Vector3 origin = armAnchor != null ? armAnchor.position : transform.position;

        Vector3 forward = transform.forward;
        forward.y = 0f;
        forward = forward.sqrMagnitude < 0.001f ? Vector3.forward : forward.normalized;

        Vector3 right = transform.right;
        right.y = 0f;
        right = right.sqrMagnitude < 0.001f ? Vector3.right : right.normalized;

        return origin + right * carryOffset.x + Vector3.up * carryOffset.y + forward * (carryOffset.z + halfSizeAhead);
    }

    private void Awake()
    {
        player = GetComponent<Player>();

        if (hand != null)
        {
            restLocalPos = hand.localPosition;
            restLocalRot = hand.localRotation;
            animRestPos = hand.position;
            animRestRot = hand.rotation;
        }

        // >>> NEW (animation): find the two layers (-1 = layer not found, that part is skipped)
        if (animator != null)
        {
            armLayer = animator.GetLayerIndex(armLayerName);
            fingerLayer = animator.GetLayerIndex(fingerLayerName);
            armStateHash = Animator.StringToHash(armStateName);
            fingerStateHash = Animator.StringToHash(fingerStateName);
        }

        if (line != null)
        {
            line.useWorldSpace = true;
            line.positionCount = Mathf.Max(2, lineSegments + 1);
            line.enabled = false;
        }
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        netExtended.OnValueChanged += OnExtendedSfx;

        // Late joiners: start from the current state
        t = netExtended.Value ? 1f : 0f;
        smoothedPoint = netExtended.Value ? netAimPoint.Value : RestWorldPos;
    }

    public override void OnNetworkDespawn()
    {
        netExtended.OnValueChanged -= OnExtendedSfx;
        base.OnNetworkDespawn();
    }

    // Everybody hears the hand go out and come back (files: robot_hand_extend, robot_hand_retract)
    private void OnExtendedSfx(bool oldValue, bool newValue)
    {
        string file = newValue ? "robot_hand_extend" : "robot_hand_retract";
        if (!newValue && SoundBank.Get(file) == null) file = "robot_hand_extend";
        SoundBank.PlayAt(file, transform.position);
    }

    // >>> CHANGED (item 3): the rest pose is the pose of the prefab, plus the small raise.
    // Everything that uses it (the retracted hand, the start of the extend, the way back) stays the same.
    private Vector3 RestWorldPos
    {
        get
        {
            if (UseAnimatedRest) return animRestPos; // >>> NEW (animation)
            Vector3 basePos = hand.parent != null ? hand.parent.TransformPoint(restLocalPos) : restLocalPos;
            return basePos + transform.TransformDirection(restRaiseOffset);
        }
    }

    private Quaternion RestWorldRot
    {
        get
        {
            if (UseAnimatedRest) return animRestRot; // >>> NEW (animation)
            Quaternion baseRot = hand.parent != null ? hand.parent.rotation * restLocalRot : restLocalRot;

            // A positive angle swings a hanging hand forward / up (rotation around the Robot's left-right axis)
            return Quaternion.AngleAxis(-restRaiseAngle, transform.right) * baseRot;
        }
    }

    #region Owner input

    private void Update()
    {
        if (!IsOwner || hand == null || armAnchor == null || aimCamera == null) return;

        // The hand goes back if the toy is dead, caught, carried by the Mother or out of the game
        bool blocked = player.IsPlayingDead() || player.IsCaught() || player.IsCarried()
                       || player.IsThrownOutside() || player.IsDeadSpectator();
        if (blocked)
        {
            SetExtended(false);
            airTimer = 0f;
            return;
        }

        // Same rule as the camera: no input while the mouse is free (Esc)
        if (Keyboard.current != null && Cursor.lockState == CursorLockMode.Locked)
        {
            if (holdToExtend)
            {
                bool held = Keyboard.current.fKey.isPressed;
                if (!held) autoRetracted = false;          // F released: the hand can go out again
                SetExtended(held && !autoRetracted);
            }
            else if (Keyboard.current.fKey.wasPressedThisFrame)
            {
                SetExtended(!netExtended.Value);
            }

            // E with the hand out and a ball under it: grab the ball, then the hand comes back with it
            if (netExtended.Value && Keyboard.current.eKey.wasPressedThisFrame && TryGrabBall())
                return;
        }

        if (!netExtended.Value)
        {
            airTimer = 0f;
            return;
        }

        // While holding an item the hand stays on the item, so the crosshair is not needed
        if (player.CarriedItem != null)
        {
            airTimer = 0f;
            return;
        }

        localAim = ComputeAimPoint(out bool somethingInFront);
        if ((netAimPoint.Value - localAim).sqrMagnitude > 0.0001f)
            netAimPoint.Value = localAim;

        UpdateAutoRetract(somethingInFront);
    }

    // The ball under the hand (null if none, or if the toy already holds a ball / an item)
    private ThrowableBall FindBallUnderHand()
    {
        if (player.CarriedItem != null || ThrowableBall.IsHeldBy(player)) return null;
        return ThrowableBall.FindGrabbable(netAimPoint.Value, grabRadius);
    }

    private bool TryGrabBall()
    {
        ThrowableBall ball = FindBallUnderHand();
        if (ball == null) return false;

        ball.RequestHandGrab(player);

        // The hand comes back with the ball (in hold mode it waits until F is released)
        SetExtended(false);
        autoRetracted = true;
        airTimer = 0f;
        return true;
    }

    // Nothing in front of the hand (only air) -> after a short moment the hand comes back by itself
    private void UpdateAutoRetract(bool somethingInFront)
    {
        if (!autoRetract || somethingInFront)
        {
            airTimer = 0f;
            return;
        }

        // Wait until the hand is fully out, so it has time to travel before it comes back
        if (t < 0.99f) return;

        airTimer += Time.deltaTime;
        if (airTimer >= airRetractDelay)
        {
            airTimer = 0f;
            autoRetracted = true;
            SetExtended(false);
        }
    }

    private void SetExtended(bool value)
    {
        if (netExtended.Value != value) netExtended.Value = value;
    }

    // The point in the middle of the screen, limited to the arm's reach.
    // somethingInFront = the crosshair ray hit a wall / item / toy that the hand can reach.
    private Vector3 ComputeAimPoint(out bool somethingInFront)
    {
        Vector3 origin = aimCamera.position;
        Vector3 dir = aimCamera.forward;
        Vector3 point = origin + dir * aimDistance;
        somethingInFront = false;

        int n = Physics.RaycastNonAlloc(origin, dir, hits, aimDistance, aimMask, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            if (hits[i].transform.IsChildOf(transform)) continue; // ignore our own body
            if (hits[i].distance < best)
            {
                best = hits[i].distance;
                point = hits[i].point;
                somethingInFront = true;
            }
        }

        Vector3 from = armAnchor.position;
        Vector3 toPoint = point - from;

        // A hit that is too far for the hand does not count: the hand would only reach the air
        if (somethingInFront && toPoint.magnitude > maxReach + grabRadius)
            somethingInFront = false;

        if (toPoint.magnitude > maxReach)
            point = from + toPoint.normalized * maxReach;

        return point;
    }

    #endregion

    #region Hand + line (everybody)

    private void LateUpdate()
    {
        if (hand == null || armAnchor == null) return;

        // >>> NEW (animation): the Animator already wrote this frame's hand pose. Keep it as the rest pose.
        if (UseAnimatedRest)
        {
            animRestPos = hand.position;
            animRestRot = hand.rotation;
        }

        // PlayerCameraSetup hides all of the owner's renderers. The hand and the line must stay visible.
        if (IsOwner && !visibilityFixed) FixVisibility();

        bool extended = netExtended.Value;
        UpdateArmAnimation(extended); // >>> NEW (animation)
        float time = extended ? extendTime : retractTime;
        t = Mathf.MoveTowards(t, extended ? 1f : 0f, Time.deltaTime / Mathf.Max(0.01f, time));

        Vector3 restPos = RestWorldPos;
        Quaternion restRot = RestWorldRot;

        // Fully retracted: the hand sits at its rest pose
        if (t <= 0.0001f)
        {
            hand.position = restPos;
            hand.rotation = restRot;
            smoothedPoint = restPos;
            if (line != null) line.enabled = false;
            return;
        }

        if (extended)
        {
            // Holding an item: the hand goes to the item (and follows it while it is carried).
            // Otherwise: the hand goes to the crosshair point.
            CarryableItem held = player.CarriedItem;
            Vector3 target = held != null
                ? held.ClosestPoint(armAnchor.position)
                : (IsOwner ? localAim : netAimPoint.Value);

            smoothedPoint = Vector3.Lerp(smoothedPoint, target, 1f - Mathf.Exp(-followSpeed * Time.deltaTime));
        }

        float e = Mathf.SmoothStep(0f, 1f, t);
        hand.position = Vector3.Lerp(restPos, smoothedPoint, e);

        Vector3 look = smoothedPoint - armAnchor.position;
        if (look.sqrMagnitude > 0.0001f)
        {
            Quaternion aimRot = Quaternion.LookRotation(look.normalized) * Quaternion.Euler(handRotationOffset);
            hand.rotation = Quaternion.Slerp(restRot, aimRot, e);
        }

        DrawLine(e);
    }

    // >>> NEW (animation): F raises the arm (clip forwards), letting go lowers it (same clip backwards).
    // The fingers close while the Robot holds an item or the ball. Everybody runs this (the inputs are synced).
    private void UpdateArmAnimation(bool extended)
    {
        if (!UseAnimatedRest) return;
        float dt = Time.deltaTime;

        if (armLayer >= 0)
        {
            armT = Mathf.MoveTowards(armT, extended ? 1f : 0f, dt / Mathf.Max(0.01f, armRaiseTime));
            // The layer fades in at the start of the raise, so the arm leaves the body pose smoothly
            animator.SetLayerWeight(armLayer, Mathf.Clamp01(armT * 4f));
            animator.Play(armStateHash, armLayer, armT);
        }

        if (fingerLayer >= 0)
        {
            bool holding = player.CarriedItem != null || ThrowableBall.IsHeldBy(player);
            gripT = Mathf.MoveTowards(gripT, holding ? 1f : 0f, dt / Mathf.Max(0.01f, gripTime));
            animator.Play(fingerStateHash, fingerLayer, gripT);
        }
    }

    // Start = fixed point on the body (wrist). End = point on the palm (moves with the hand).
    private void DrawLine(float e)
    {
        if (line == null) return;

        Vector3 start = armAnchor.position;
        Vector3 end = handAnchor != null ? handAnchor.position : hand.position;

        line.enabled = true;
        int last = line.positionCount - 1;
        for (int i = 0; i <= last; i++)
        {
            float u = (float)i / last;
            Vector3 p = Vector3.Lerp(start, end, u);
            p += Vector3.down * sag * Mathf.Sin(Mathf.PI * u) * e; // soft curve in the middle
            line.SetPosition(i, p);
        }
    }

    private void FixVisibility()
    {
        visibilityFixed = true;

        foreach (Renderer r in hand.GetComponentsInChildren<Renderer>())
            r.shadowCastingMode = ShadowCastingMode.On;

        // >>> NEW (animation): the skinned hand mesh is not under the hand bone
        if (handRenderers != null)
            foreach (Renderer r in handRenderers)
                if (r != null) r.shadowCastingMode = ShadowCastingMode.On;

        if (line != null)
            line.shadowCastingMode = ShadowCastingMode.On;
    }

    #endregion

    #region HUD

    // "[E] Grab the ball" when the hand is out and touching a ball
    private void OnGUI()
    {
        if (!showBallPrompt || !IsSpawned || !IsOwner || !netExtended.Value) return;
        if (FindBallUnderHand() == null) return;
        if (ToyUIState.CanvasHud) { ToyHUD.Prompt("[E] Grab the ball with the hand"); return; }

        GUI.matrix = Matrix4x4.identity; // other OnGUI scripts scale the matrix

        if (promptStyle == null)
        {
            promptStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 24,
                fontStyle = FontStyle.Bold
            };
            promptStyle.normal.textColor = Color.white;
        }

        const string text = "[E] Grab the ball with the hand";
        Rect r = new Rect(0f, Screen.height - 140f, Screen.width, 50f);

        GUI.color = Color.black;
        GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, promptStyle);
        GUI.color = Color.white;
        GUI.Label(r, text, promptStyle);
    }

    #endregion

    private void OnDrawGizmosSelected()
    {
        if (armAnchor == null) return;

        // How far the hand reaches (magenta)
        Gizmos.color = Color.magenta;
        Gizmos.DrawWireSphere(armAnchor.position, maxReach);

        // Where a carried item is held (green)
        Gizmos.color = Color.green;
        Gizmos.DrawWireSphere(GetCarryHoldPosition(0f), 0.15f);
    }
}