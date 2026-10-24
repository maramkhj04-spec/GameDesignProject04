using System.Collections.Generic;
using Unity.Netcode;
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
///   Ladder Pivot : the ladder itself. It does NOT turn: it is pulled from the "Ladder Top Point" (the top end of the
///                  ladder while it is up in the attic) to the "Hatch Hinge Point" (where that top end must land when the
///                  ladder is down). "Ladder Pull Direction" = Free moves it in a straight line between the two points
///   "Is Open In Scene": for the hatch, ON = you placed it OPEN in the scene, the script closes it. For the ladder,
///                  ON = you placed it DOWN in the scene, the script pulls it up while the hatch is closed.
///   Ladder Collider (optional): a smooth ramp box along the ladder (a child of the Ladder Pivot). It is switched
///                  on only when the ladder is down, so the toys can walk up it
///
/// The SERVER decides when it opens / closes. Every machine plays the animation.
/// </summary>
public class AtticHatch : NetworkBehaviour
{
    public static readonly List<AtticHatch> All = new List<AtticHatch>();

    // The directions the ladder can be pulled in
    public enum LadderPullDirection
    {
        Free, // straight line from the top point to the hinge point (the safest)
        X,    // only along the world X axis
        Y,    // only along the world Y axis (Y is UP in Unity)
        Z     // only along the world Z axis
    }

    [Header("The rope (this object)")]
    [Tooltip("ON: only the Fairy can pull the rope. OFF (testing alone): any toy can")]
    [SerializeField] private bool onlyFairyCanPull = true;
    [Tooltip("The toy must be this close to the rope (measured from the edge of its collider) to pull it")]
    [SerializeField] private float pullRange = 3f;
    [Tooltip("Optional: the rope model. It moves down a little when the rope is pulled")]
    [SerializeField] private Transform ropeVisual;
    [SerializeField] private float ropePullDistance = 0.3f;
    // >>> NEW
    [Tooltip("ON: pulling the rope AGAIN closes the hatch (the ladder goes back up first). OFF: once it is open it stays open")]
    [SerializeField] private bool pullAgainToClose = true;
    // >>> NEW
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
    // >>> NEW
    [Tooltip("ON: the hatch always swings DOWN (its free edge goes down), whatever the sign of 'Hatch Open Angle'. It works when the hatch is placed CLOSED in the scene. OFF: the sign of 'Hatch Open Angle' decides")]
    [SerializeField] private bool hatchOpensDownward = true;

    [Header("The ladder")]
    [Tooltip("The ladder itself: the object that slides down when the hatch opens. The ladder model is this object or its child. It must NOT be marked Static")]
    [SerializeField] private Transform ladderPivot;
    [SerializeField] private float ladderTime = 1.2f;
    [Tooltip("The ladder starts to come down when the hatch is this open (0 to 1)")]
    [Range(0f, 1f)]
    [SerializeField] private float ladderStartsAt = 0.5f;
    [Tooltip("Optional: the ramp collider of the ladder. It is switched on only when the ladder is fully down")]
    [SerializeField] private Collider ladderCollider;
    [Tooltip("ON: the ladder is placed DOWN in the scene (its top is at the Hatch Hinge Point). While the hatch is closed the script slides it up to the Ladder Top Point. OFF: the ladder is placed UP (its top is at the Ladder Top Point)")]
    [SerializeField] private bool ladderIsOpenInScene = false;
    [Tooltip("ON: the ladder model is hidden while it is folded, and shown as soon as it starts to come down")]
    [SerializeField] private bool hideLadderWhileFolded = false;
    [Tooltip("The ladder model to hide / show (can be the Ladder Pivot itself, or the model under it). Empty = the Ladder Pivot")]
    [SerializeField] private GameObject ladderModel;

    // The ladder does NOT turn. It slides (it is pulled) from the Ladder Top Point to the Hatch Hinge Point.
    // The two points are just markers: two empty objects that you place in the scene yourself.
    [Header("Ladder points (the ladder slides from one point to the other)")]
    [Tooltip("Marker: where the TOP END of the ladder is while the ladder is pulled UP in the attic (the hatch is closed)")]
    [SerializeField] private Transform ladderTopPoint;
    [Tooltip("Marker: where the TOP END of the ladder ends up when the ladder is fully DOWN (at the hatch hinge)")]
    [SerializeField] private Transform hatchHingePoint;
    [Tooltip("Free = straight line from the top point to the hinge point (use this one). X / Y / Z = only along that world axis (Y is UP). If the chosen axis would not move the ladder, the script uses Free")]
    [SerializeField] private LadderPullDirection ladderPullDirection = LadderPullDirection.Free;

    [Header("Task")]
    [Tooltip("The Step Id in TaskManager that moves forward when the hatch opens")]
    [SerializeField] private string stepId = "atticOpen";

    [Header("Noise")]
    [Tooltip("The hatch is loud: the Cat and the Mother (same floor) hear it within this distance. 0 = silent")]
    [SerializeField] private float noiseRadius = 10f;

    [Header("Sound (optional)")]
    [SerializeField] private AudioClip openClip;
    // >>> NEW
    [Tooltip("Optional. Empty = the open sound is used when it closes too")]
    [SerializeField] private AudioClip closeClip;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;

    private readonly NetworkVariable<bool> netOpen = new NetworkVariable<bool>(false);

    private Quaternion hatchClosedRotation = Quaternion.identity;
    private Vector3 ropeClosedPosition;
    private Collider ropeCollider;

    private Vector3 ladderClosedPosition; // where the ladder sits while it is pulled UP (hatch closed)
    private Vector3 ladderPullOffset;     // how far it slides down: from the top point to the hinge point

    private float hatchSign;              // >>> NEW: +1 / -1 = the direction that swings the hatch down, 0 = use the sign of Hatch Open Angle
    private float nextPullTime;           // >>> NEW: server, the rope can be pulled again after this time

    private float hatchAmount;   // 0 = closed, 1 = open
    private float ladderAmount;  // 0 = up, 1 = down

    public bool IsOpen => netOpen.Value;

    // True when the ladder and both points are assigned, so the ladder can slide
    private bool HasLadderPoints => ladderPivot != null && ladderTopPoint != null && hatchHingePoint != null;

    // >>> NEW: how far the hatch turns when it is open (with its sign)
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

        // No turning: the ladder slides from the top point (up) to the hinge point (down)
        if (HasLadderPoints)
        {
            ladderPullOffset = ComputeLadderPullOffset();

            // If you placed the ladder DOWN in the scene, its "up" position is the scene position moved back by the offset
            ladderClosedPosition = ladderIsOpenInScene
                ? ladderPivot.position - ladderPullOffset
                : ladderPivot.position;

            Debug.Log($"AtticHatch: the ladder will slide by {ladderPullOffset} ({ladderPullOffset.magnitude:0.00} m) " +
                      "from the Ladder Top Point to the Hatch Hinge Point.", this);

#if UNITY_EDITOR
            if (ladderPivot.gameObject.isStatic)
                Debug.LogWarning("AtticHatch: the ladder object is marked STATIC, it can't move. Untick Static (top right of the Inspector).", this);
#endif
        }
        else if (ladderPivot != null)
        {
            Debug.LogWarning("AtticHatch: assign the Ladder Top Point and the Hatch Hinge Point, otherwise the ladder will not move.", this);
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

        // >>> CHANGED: the rope works both ways. Open -> pull -> closes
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

    // >>> NEW: the rope was pulled again: the ladder goes up, then the hatch closes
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

    // >>> NEW
    [Rpc(SendTo.ClientsAndHost)]
    private void ClosedRpc()
    {
        AudioClip clip = closeClip != null ? closeClip : openClip;
        if (clip != null) AudioSource.PlayClipAtPoint(clip, transform.position, volume);
    }

    // >>> NEW: right click the component title while the game runs (on the host) to open / close the hatch without the Fairy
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

    private void Update()
    {
        bool open = netOpen.Value;
        float dt = Time.deltaTime;

        // >>> CHANGED: when it closes, the hatch waits until the ladder is back up (before, both moved together)
        if (open || ladderAmount <= 0.02f)
            hatchAmount = Mathf.MoveTowards(hatchAmount, open ? 1f : 0f, dt / Mathf.Max(0.05f, hatchTime));

        // The ladder starts when the hatch is open enough, and goes back up first when the hatch closes
        bool ladderWanted = open && hatchAmount >= ladderStartsAt;
        ladderAmount = Mathf.MoveTowards(ladderAmount, ladderWanted ? 1f : 0f, dt / Mathf.Max(0.05f, ladderTime));

        ApplyPose();
    }

    private void ApplyPose()
    {
        float h = Mathf.SmoothStep(0f, 1f, hatchAmount);
        float l = Mathf.SmoothStep(0f, 1f, ladderAmount);

        if (hatchPivot != null)
            hatchPivot.localRotation = hatchClosedRotation * Quaternion.AngleAxis(HatchAngle * h, SafeAxis(hatchAxis));

        // The ladder slides from the top point down to the hinge point (no turning)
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

    // >>> CHANGED: from the top point to the hinge point. If the chosen axis would not move the ladder (the two points are
    // at the same place on that axis), it uses the straight line, so the ladder always comes down.
    private Vector3 ComputeLadderPullOffset()
    {
        Vector3 toHinge = hatchHingePoint.position - ladderTopPoint.position;
        Vector3 along;

        switch (ladderPullDirection)
        {
            case LadderPullDirection.X: along = new Vector3(toHinge.x, 0f, 0f); break;
            case LadderPullDirection.Y: along = new Vector3(0f, toHinge.y, 0f); break;
            case LadderPullDirection.Z: along = new Vector3(0f, 0f, toHinge.z); break;
            default:                    along = toHinge; break;
        }

        if (toHinge.magnitude < 0.05f)
        {
            Debug.LogWarning("AtticHatch: the Ladder Top Point and the Hatch Hinge Point are almost at the SAME place, so the ladder has nowhere to go. Move one of them.", this);
            return along;
        }

        if (along.magnitude < 0.05f)
        {
            Debug.LogWarning($"AtticHatch: the points do not differ on the axis '{ladderPullDirection}' (Y is UP in Unity), so the ladder would not move. " +
                             "It slides in a straight line instead. Set 'Ladder Pull Direction' to Free.", this);
            return toHinge;
        }

        if (ladderPullDirection != LadderPullDirection.Free && along.magnitude < toHinge.magnitude * 0.9f)
        {
            Debug.LogWarning($"AtticHatch: the axis '{ladderPullDirection}' covers only {along.magnitude:0.00} m of the {toHinge.magnitude:0.00} m between the points, " +
                             "so the ladder stops short of the Hatch Hinge Point. Set 'Ladder Pull Direction' to Free.", this);
        }

        return along;
    }

    // >>> NEW: tries both turning directions and picks the one that ends LOWER (the hatch swings down).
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

    // How close a toy must be to pull the rope (orange)
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.5f, 0f);
        Gizmos.DrawWireSphere(transform.position, pullRange);

        // The two points (green = top of the ladder, red = hinge) and the path between them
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