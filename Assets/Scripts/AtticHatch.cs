using System.Collections.Generic;
using System.Text;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

/// <summary>
/// The attic rope. The Fairy flies up and pulls it (Left mouse button, the normal Interact): the hatch swings DOWN and
/// the ladder SLIDES down from the attic, so the toys can climb up and bring the lost toy down.
/// Pulling the rope AGAIN closes it: the ladder slides back up first, then the hatch closes.
///
/// Put this script on the ROPE object (it is the thing you click, so it needs a Collider):
///   NetworkObject, Collider (not a trigger), AtticHatch (this script)
///   Layer = one of the layers ticked in the toys' "Interactable Layer" (Player component)
/// Keep it at the root of the scene (or under objects that have no NetworkObject).
///
/// The rope must hang HIGH, so only the flying Fairy reaches it (the Fairy takes off about 3 m above the floor).
///
/// The hatch turns around a hinge (it swings DOWN), the ladder slides:
///   Hatch Pivot  : an empty object at the hinge of the hatch, the hatch model is its child (the hatch turns)
///   Ladder Pivot : the ladder itself. It does NOT turn. It stays where you placed it (the START: its top end is on the
///                  "Ladder Top Point") and it slides in a straight line until its top end is exactly on the
///                  "Hatch Hinge Point" (the END), and it stops there.
///                  The ladder must NOT be a child of the Hatch Pivot, must NOT be Static, and must not have an Animator
///   Ladder Collider (optional): a smooth ramp box along the ladder (a child of the Ladder Pivot). It is switched
///                  on only when the ladder is down, so the toys can walk up it
///
/// The movement is applied in LateUpdate, after the Animator, so nothing can overwrite it.
/// The SERVER decides when it opens / closes. Every machine plays the animation.
/// </summary>
public class AtticHatch : NetworkBehaviour
{
    public static readonly List<AtticHatch> All = new List<AtticHatch>();

    // Kept so your scene does not lose its settings. It is NOT used anymore (see "Ladder Pull Direction")
    public enum LadderPullDirection
    {
        Free,
        X,
        Y,
        Z
    }

    [Header("The rope (this object)")]
    [Tooltip("ON: only the Fairy can pull the rope. OFF (testing alone): any toy can")]
    [SerializeField] private bool onlyFairyCanPull = true;
    [Tooltip("The toy must be this close to the rope (measured from the edge of its collider) to pull it")]
    [SerializeField] private float pullRange = 3f;
    [Tooltip("Optional: the rope model. It moves down a little when the rope is pulled")]
    [SerializeField] private Transform ropeVisual;
    [SerializeField] private float ropePullDistance = 0.3f;
    [Tooltip("ON: pulling the rope AGAIN closes the hatch (the ladder goes back up first). OFF: once it is open it stays open")]
    [SerializeField] private bool pullAgainToClose = true;
    [Tooltip("After a pull, the rope can't be pulled again for this long (seconds), so the hatch and the ladder finish moving")]
    [SerializeField] private float pullCooldown = 2.5f;

    [Header("The hatch")]
    [Tooltip("An empty object at the hinge of the hatch")]
    [SerializeField] private Transform hatchPivot;
    [Tooltip("The hinge axis in the pivot's own space")]
    [SerializeField] private Vector3 hatchAxis = Vector3.right;
    [Tooltip("How far the hatch turns. With 'Hatch Opens Downward' ON only the size matters, the script picks the direction")]
    [SerializeField] private float hatchOpenAngle = 90f;
    [SerializeField] private float hatchTime = 0.8f;
    [Tooltip("ON: the hatch is placed OPEN in the scene. The script closes it by 'Hatch Open Angle' (the same angle, the other way). OFF: placed closed (as before)")]
    [SerializeField] private bool hatchIsOpenInScene = false;
    [Tooltip("ON: the hatch always swings DOWN (its free edge goes down), whatever the sign of 'Hatch Open Angle'. It works when the hatch is placed CLOSED in the scene. OFF: the sign of 'Hatch Open Angle' decides")]
    [SerializeField] private bool hatchOpensDownward = true;

    // >>> NEW: the hatch can simply DISAPPEAR when the rope is pulled (no hinge needed), and shows again when it closes
    [Header("The hatch disappears (instead of turning)")]
    [Tooltip("ON: the hatch does NOT turn. It disappears when the rope is pulled and shows again when it closes (after the ladder is back up). The Hatch Pivot and the hinge settings are not used then")]
    [SerializeField] private bool hatchDisappears = false;
    [Tooltip("The hatch model to hide / show. Empty = the Hatch Pivot object. It must NOT be a parent of the ladder or of this rope")]
    [SerializeField] private GameObject hatchModel;

    [Header("The ladder")]
    [Tooltip("The ladder itself: the object that slides down when the hatch opens. The ladder model is this object or its child. It must NOT be marked Static")]
    [SerializeField] private Transform ladderPivot;
    [SerializeField] private float ladderTime = 1.2f;
    [Tooltip("The ladder starts to come down when the hatch is this open (0 to 1)")]
    [Range(0f, 1f)]
    [SerializeField] private float ladderStartsAt = 0.5f;
    [Tooltip("Optional: the ramp collider of the ladder. It is switched on only when the ladder is fully down")]
    [SerializeField] private Collider ladderCollider;
    // >>> CHANGED: this setting is NOT USED anymore. The ladder always starts where you placed it. Leave it OFF.
    [Tooltip("NOT USED anymore. The ladder always starts where you placed it (its top end on the Ladder Top Point) and slides to the Hatch Hinge Point. Leave it OFF")]
    [SerializeField] private bool ladderIsOpenInScene = false;
    [Tooltip("ON: the ladder model is hidden while it is folded, and shown as soon as it starts to come down")]
    [SerializeField] private bool hideLadderWhileFolded = false;
    [Tooltip("The ladder model to hide / show (can be the Ladder Pivot itself, or the model under it). Empty = the Ladder Pivot")]
    [SerializeField] private GameObject ladderModel;
    [Tooltip("ON: any Animator on the ladder (or above it) is switched off when the game starts. An Animator overwrites the position of the object every frame, so the ladder would not slide")]
    [SerializeField] private bool disableLadderAnimators = true;

    // The ladder does NOT turn. It slides from where it is (the Ladder Top Point) to the Hatch Hinge Point.
    // The two points are just markers: two empty objects that you place in the scene yourself.
    [Header("Ladder points (the ladder slides from one point to the other)")]
    [Tooltip("START marker: where the TOP END of the ladder is, in the place where you put the ladder in the scene")]
    [SerializeField] private Transform ladderTopPoint;
    [Tooltip("END marker: where the TOP END of the ladder must end up when it is fully DOWN (at the hatch hinge)")]
    [SerializeField] private Transform hatchHingePoint;
    // >>> CHANGED: this setting is NOT USED anymore. Restricting the move to one axis made the ladder stop halfway.
#pragma warning disable 0414
    [Tooltip("NOT USED anymore. The ladder always moves in a straight line, the WHOLE way, to the Hatch Hinge Point")]
    [SerializeField] private LadderPullDirection ladderPullDirection = LadderPullDirection.Free;
#pragma warning restore 0414

    [Header("Task")]
    [Tooltip("The Step Id in TaskManager that moves forward when the hatch opens")]
    [SerializeField] private string stepId = "atticOpen";

    [Header("Noise")]
    [Tooltip("The hatch is loud: the Cat and the Mother (same floor) hear it within this distance. 0 = silent")]
    [SerializeField] private float noiseRadius = 10f;

    [Header("Sound (optional)")]
    [SerializeField] private AudioClip openClip;
    [Tooltip("Optional. Empty = the open sound is used when it closes too")]
    [SerializeField] private AudioClip closeClip;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;

    private readonly NetworkVariable<bool> netOpen = new NetworkVariable<bool>(false);

    private Quaternion hatchClosedRotation = Quaternion.identity;
    private Vector3 ropeClosedPosition;
    private Collider ropeCollider;

    private Vector3 ladderClosedPosition; // the START: where the ladder is when the game starts (pulled UP)
    private Vector3 ladderPullOffset;     // the whole way: from the Ladder Top Point to the Hatch Hinge Point
    private Vector3 ladderHeadStart;      // where the top end of the ladder is at the start (the Ladder Top Point)

    private float hatchSign;              // +1 / -1 = the direction that swings the hatch down, 0 = use the sign of Hatch Open Angle
    private float nextPullTime;           // server: the rope can be pulled again after this time

    private float hatchAmount;   // 0 = closed, 1 = open
    private float ladderAmount;  // 0 = up (start), 1 = down (end)

    private string ladderWarnings = "";

    public bool IsOpen => netOpen.Value;

    // True when the ladder and both points are assigned, so the ladder can slide
    private bool HasLadderPoints => ladderPivot != null && ladderTopPoint != null && hatchHingePoint != null;

    // How far the hatch turns when it is open (with its sign)
    private float HatchAngle => hatchSign != 0f ? hatchSign * Mathf.Abs(hatchOpenAngle) : hatchOpenAngle;

    private void Awake()
    {
        ropeCollider = GetComponent<Collider>();

        // If the object is placed OPEN in the scene, the closed pose is "open turned back"
        if (hatchPivot != null)
        {
            Quaternion scene = hatchPivot.localRotation;
            hatchClosedRotation = hatchIsOpenInScene
                ? scene * Quaternion.AngleAxis(-hatchOpenAngle, SafeAxis(hatchAxis))
                : scene;

            // The hatch swings DOWN: pick the direction (+ or -) that ends lower
            if (hatchOpensDownward && !hatchIsOpenInScene) hatchSign = ChooseHatchSign();
        }

        // Remove what could stop the ladder from moving, and tell what was found
        if (ladderPivot != null) PrepareLadder();

        // >>> CHANGED: the ladder starts where it is now and slides the WHOLE way, in a straight line, to the hinge point
        if (HasLadderPoints)
        {
            ladderHeadStart = ladderTopPoint.position;
            ladderPullOffset = ComputeLadderPullOffset();
            ladderClosedPosition = ladderPivot.position;

            if (ladderIsOpenInScene)
            {
                ladderWarnings += "'Ladder Is Open In Scene' is ON, but it is not used anymore (the ladder starts where it is). Turn it OFF.\n";
                Debug.LogWarning("AtticHatch: 'Ladder Is Open In Scene' is not used anymore. The ladder starts where you placed it. Turn it OFF.", this);
            }

            Debug.Log($"AtticHatch: the ladder will slide by {ladderPullOffset} ({ladderPullOffset.magnitude:0.00} m) " +
                      "from the Ladder Top Point to the Hatch Hinge Point.", this);
        }
        else
        {
            string missing = (ladderPivot == null ? "Ladder Pivot  " : "")
                           + (ladderTopPoint == null ? "Ladder Top Point  " : "")
                           + (hatchHingePoint == null ? "Hatch Hinge Point" : "");
            ladderWarnings += "The ladder will NOT move. Assign: " + missing + "\n";
            Debug.LogWarning("AtticHatch: the ladder will NOT move. These are not assigned: " + missing, this);
        }

        if (ropeVisual != null) ropeClosedPosition = ropeVisual.localPosition;

        if (ladderCollider != null) ladderCollider.enabled = false;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        // Players who join late: the hatch is already open
        if (netOpen.Value)
        {
            hatchAmount = 1f;
            ladderAmount = 1f;
        }
        ApplyPose();

        if (IsServer) ValidateStep();
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    // Tells you in the Console if the Step Id does not exist (the most common mistake)
    private void ValidateStep()
    {
        TaskManager tm = TaskManager.Instance;
        if (tm == null || string.IsNullOrEmpty(stepId)) return;

        if (!tm.HasStep(stepId))
            Debug.LogError($"AtticHatch: the Step Id '{stepId}' does not exist in TaskManager. Valid step ids: {tm.StepIdsText()}", this);
    }

    // The things that stop an object from moving by script
    private void PrepareLadder()
    {
        StringBuilder sb = new StringBuilder();

        // 1. An Animator overwrites the position of its object every frame
        Animator[] animators = ladderPivot.GetComponentsInChildren<Animator>(true);
        Animator parentAnimator = ladderPivot.GetComponentInParent<Animator>();
        bool foundAnimator = animators.Length > 0 || parentAnimator != null;

        if (foundAnimator)
        {
            if (disableLadderAnimators)
            {
                foreach (Animator a in animators) a.enabled = false;
                if (parentAnimator != null) parentAnimator.enabled = false;
                sb.AppendLine("An Animator was found on / above the ladder: switched OFF.");
                Debug.LogWarning("AtticHatch: an Animator was found on / above the ladder. It was switched off, because it overwrites the movement.", this);
            }
            else
            {
                sb.AppendLine("WARNING: an Animator on / above the ladder can overwrite its position.");
                Debug.LogWarning("AtticHatch: an Animator on / above the ladder can overwrite its position (Disable Ladder Animators is OFF).", this);
            }
        }

        // 2. A Rigidbody that is not kinematic fights with the script (gravity, physics)
        Rigidbody body = ladderPivot.GetComponentInParent<Rigidbody>();
        if (body != null && !body.isKinematic)
        {
            body.isKinematic = true;
            sb.AppendLine("A Rigidbody was found on / above the ladder: made Kinematic.");
            Debug.LogWarning("AtticHatch: a Rigidbody on / above the ladder was made Kinematic (physics must not move the ladder).", this);
        }

        // 3. A NetworkTransform can put the ladder back to the position it synchronizes
        if (ladderPivot.GetComponentInParent<NetworkTransform>() != null)
        {
            sb.AppendLine("WARNING: a NetworkTransform is on / above the ladder. Remove it (this script moves the ladder on every machine).");
            Debug.LogWarning("AtticHatch: a NetworkTransform is on / above the ladder. Remove it, this script moves the ladder on every machine.", this);
        }

        // 4. A ladder that is a child of the hatch turns WITH the hatch
        if (hatchPivot != null && ladderPivot.IsChildOf(hatchPivot))
        {
            sb.AppendLine("WARNING: the ladder is a CHILD of the Hatch Pivot, so it turns with the hatch. Move it out of it.");
            Debug.LogWarning("AtticHatch: the ladder is a child of the Hatch Pivot, so it turns with the hatch. Move it out.", this);
        }

#if UNITY_EDITOR
        // 5. A Static object can't be moved (the mesh is combined with the others)
        if (ladderPivot.gameObject.isStatic)
        {
            sb.AppendLine("WARNING: the ladder is marked STATIC, it can't move. Untick Static (top right of the Inspector).");
            Debug.LogWarning("AtticHatch: the ladder object is marked STATIC, it can't move. Untick Static (top right of the Inspector).", this);
        }
#endif

        ladderWarnings += sb.ToString();
    }

    #region Pull the rope (server)

    // Called by Player.InteractRpc on the SERVER when a toy clicks on the rope (left mouse button)
    private void OnInteract(Player player)
    {
        if (!IsServer || !IsSpawned || player == null) return;
        if (Time.time < nextPullTime) return; // the hatch is still moving

        if (player.IsPlayingDead() || player.IsCaught() || player.IsCarried() || player.IsDeadSpectator()) return;
        if (onlyFairyCanPull && player.CharacterType != Player.ToyCharacterType.Fairy) return;

        Vector3 closest = ropeCollider != null ? ropeCollider.ClosestPoint(player.transform.position) : transform.position;
        if (Vector3.Distance(player.transform.position, closest) > pullRange) return;

        // The rope works both ways. Open -> pull -> closes
        if (netOpen.Value)
        {
            if (!pullAgainToClose) return;
            ServerCloseByRope(player);
        }
        else
        {
            ServerOpen(player);
        }
    }

    private void ServerOpen(Player puller)
    {
        netOpen.Value = true;
        nextPullTime = Time.time + pullCooldown;
        Debug.Log($"AtticHatch: {Who(puller)} pulled the rope, the hatch opens");

        MakeNoise();
        OpenedRpc();

        TaskManager tm = TaskManager.Instance;
        if (tm != null && !string.IsNullOrEmpty(stepId) && tm.HasStep(stepId) && !tm.IsStepDone(stepId))
            tm.ServerAddProgress(stepId, 1); // a step that is done never counts again
    }

    // The rope was pulled again: the ladder goes up, then the hatch closes
    private void ServerCloseByRope(Player puller)
    {
        netOpen.Value = false;
        nextPullTime = Time.time + pullCooldown;
        Debug.Log($"AtticHatch: {Who(puller)} pulled the rope again, the hatch closes");

        MakeNoise();
        ClosedRpc();
    }

    private static string Who(Player puller)
    {
        return puller != null ? "the " + puller.CharacterType : "a test";
    }

    private void MakeNoise()
    {
        if (noiseRadius <= 0f) return;

        Vector3 position = transform.position;
        CatAI.BroadcastNoise(position, noiseRadius);
        MotherAI.BroadcastAttentionNoise(position, noiseRadius);
    }

    /// <summary>SERVER. Closes the hatch again (the day starts again).</summary>
    public void ServerClose()
    {
        if (!IsServer) return;
        netOpen.Value = false;
        nextPullTime = 0f;
    }

    public static void ServerResetAll()
    {
        foreach (AtticHatch hatch in All.ToArray())
            if (hatch != null) hatch.ServerClose();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void OpenedRpc()
    {
        if (openClip != null) AudioSource.PlayClipAtPoint(openClip, transform.position, volume);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ClosedRpc()
    {
        AudioClip clip = closeClip != null ? closeClip : openClip;
        if (clip != null) AudioSource.PlayClipAtPoint(clip, transform.position, volume);
    }

    // Right click the component title while the game runs (on the host) to open / close the hatch without the Fairy
    [ContextMenu("TEST: open / close the hatch (game running, on the host)")]
    private void DebugToggle()
    {
        if (!IsServer || !IsSpawned)
        {
            Debug.Log("AtticHatch: run this on the host while the game is playing.");
            return;
        }

        if (netOpen.Value) ServerCloseByRope(null);
        else ServerOpen(null);
    }

    #endregion

    #region Animation (every machine)

    // The amounts (how open the hatch is, how far down the ladder is)
    private void Update()
    {
        bool open = netOpen.Value;
        float dt = Time.deltaTime;

        // When it closes, the hatch waits until the ladder is back up
        if (open || ladderAmount <= 0.02f)
            hatchAmount = Mathf.MoveTowards(hatchAmount, open ? 1f : 0f, dt / Mathf.Max(0.05f, hatchTime));

        // The ladder starts when the hatch is open enough, and goes back up first when the hatch closes
        bool ladderWanted = open && hatchAmount >= ladderStartsAt;
        ladderAmount = Mathf.MoveTowards(ladderAmount, ladderWanted ? 1f : 0f, dt / Mathf.Max(0.05f, ladderTime));
    }

    // The pose is applied in LateUpdate, AFTER the Animators, so nothing can overwrite it
    private void LateUpdate()
    {
        ApplyPose();
    }

    private void ApplyPose()
    {
        float h = Mathf.SmoothStep(0f, 1f, hatchAmount);
        float l = Mathf.SmoothStep(0f, 1f, ladderAmount);

        if (hatchDisappears)
        {
            // The hatch is hidden as soon as it opens, and shows again only when it is fully closed
            GameObject hatch = hatchModel != null ? hatchModel : (hatchPivot != null ? hatchPivot.gameObject : null);
            if (hatch != null)
            {
                bool showHatch = hatchAmount <= 0.001f;
                if (hatch.activeSelf != showHatch) hatch.SetActive(showHatch);
            }
        }
        else if (hatchPivot != null)
            hatchPivot.localRotation = hatchClosedRotation * Quaternion.AngleAxis(HatchAngle * h, SafeAxis(hatchAxis));

        // The ladder slides from its start to the hinge point: at l = 1 its top end is exactly on the Hatch Hinge Point
        if (HasLadderPoints)
            ladderPivot.position = ladderClosedPosition + ladderPullOffset * l;

        if (ropeVisual != null)
            ropeVisual.localPosition = ropeClosedPosition + Vector3.down * (ropePullDistance * h);

        // The folded ladder is hidden, it shows up when it starts to come down
        if (hideLadderWhileFolded)
        {
            GameObject model = ladderModel != null ? ladderModel : (ladderPivot != null ? ladderPivot.gameObject : null);
            if (model != null)
            {
                bool show = ladderAmount > 0.001f;
                if (model.activeSelf != show) model.SetActive(show);
            }
        }

        // The ramp works only when the ladder is fully down
        if (ladderCollider != null)
        {
            bool on = ladderAmount >= 0.99f;
            if (ladderCollider.enabled != on) ladderCollider.enabled = on;
        }
    }

    private static Vector3 SafeAxis(Vector3 axis)
    {
        return axis.sqrMagnitude < 0.0001f ? Vector3.right : axis.normalized;
    }

    // >>> CHANGED: the WHOLE way, in a straight line, from the Ladder Top Point to the Hatch Hinge Point.
    // (Before, only the part along one axis was used, and the ladder stopped short.)
    private Vector3 ComputeLadderPullOffset()
    {
        Vector3 toHinge = hatchHingePoint.position - ladderTopPoint.position;

        if (toHinge.magnitude < 0.05f)
        {
            ladderWarnings += "The Ladder Top Point and the Hatch Hinge Point are at the SAME place: the ladder has nowhere to go.\n";
            Debug.LogWarning("AtticHatch: the Ladder Top Point and the Hatch Hinge Point are almost at the SAME place, so the ladder has nowhere to go. Move one of them.", this);
        }

        return toHinge;
    }

    // Tries both turning directions and picks the one that ends LOWER (the hatch swings down).
    // Returns 0 when it can't tell (then the sign of Hatch Open Angle is used).
    private float ChooseHatchSign()
    {
        Quaternion saved = hatchPivot.localRotation;
        float magnitude = Mathf.Abs(hatchOpenAngle);
        Vector3 axis = SafeAxis(hatchAxis);

        hatchPivot.localRotation = hatchClosedRotation * Quaternion.AngleAxis(magnitude, axis);
        float plusY = HatchCenterY();

        hatchPivot.localRotation = hatchClosedRotation * Quaternion.AngleAxis(-magnitude, axis);
        float minusY = HatchCenterY();

        hatchPivot.localRotation = saved;

        if (Mathf.Abs(plusY - minusY) < 0.01f)
        {
            Debug.LogWarning("AtticHatch: could not tell which way is DOWN for the hatch (is the hatch model a child of the Hatch Pivot?). " +
                             "The sign of 'Hatch Open Angle' is used: make it negative if the hatch opens upward.", this);
            return 0f;
        }

        return plusY < minusY ? 1f : -1f;
    }

    // The height of the middle of the hatch model (the average of its renderers)
    private float HatchCenterY()
    {
        Renderer[] renderers = hatchPivot.GetComponentsInChildren<Renderer>();
        if (renderers.Length > 0)
        {
            float sum = 0f;
            foreach (Renderer r in renderers) sum += r.transform.TransformPoint(r.localBounds.center).y;
            return sum / renderers.Length;
        }

        return hatchPivot.childCount > 0 ? hatchPivot.GetChild(0).position.y : hatchPivot.position.y;
    }

    #endregion

    #region Test HUD


    private static string Yes(Object o)
    {
        return o != null ? "yes" : "NO";
    }

    #endregion

    // How close a toy must be to pull the rope (orange)
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.5f, 0f);
        Gizmos.DrawWireSphere(transform.position, pullRange);

        // The two points (green = start, the top of the ladder, red = end, the hinge) and the path between them
        if (ladderTopPoint != null && hatchHingePoint != null)
        {
            Gizmos.color = Color.green;
            Gizmos.DrawWireSphere(ladderTopPoint.position, 0.1f);
            Gizmos.color = Color.red;
            Gizmos.DrawWireSphere(hatchHingePoint.position, 0.1f);
            Gizmos.color = Color.white;
            Gizmos.DrawLine(ladderTopPoint.position, hatchHingePoint.position);
        }
    }
}