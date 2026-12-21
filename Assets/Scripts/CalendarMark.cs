using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Day 3, task 1: marking the girl's birthday on the kitchen calendar.
/// The calendar is HIGH, so only the Fairy can do it. The mark is made when ALL of this is true (checked on the server):
///   1. the step "Requires Step Id" is done (the pen was put on the kitchen counter),
///   2. the Fairy carries the pen (lifted) and is FLYING,
///   3. the TIP of the pen stays inside the "Mark Area" (a box over the birthday date) for "Mark Seconds".
/// Then the step moves forward in TaskManager (ServerAddProgress) and the red circle appears on the calendar.
///
/// Setup: an empty object at the ROOT of the scene, named CalendarTask, with:
///   NetworkObject, CalendarMark (this script)
/// Do not put it inside another network object.
///   Pen            : the pen's CarryableItem
///   Pen Tip        : an empty child at the tip of the pen (empty = the center of the pen is used)
///   Mark Area      : a BoxCollider over the birthday date (it is made a trigger by itself). Make it THICK
///                    (about 1 m deep in front of the calendar), so the pen tip enters it when the Fairy hovers in front of the date
///   Mark Visual    : (optional) the red circle on the calendar. Keep it switched OFF in the scene, it appears when the mark is made
/// </summary>
public class CalendarMark : NetworkBehaviour
{
    public static readonly List<CalendarMark> All = new List<CalendarMark>();

    [Header("The pen")]
    [SerializeField] private CarryableItem pen;
    [Tooltip("An empty child of the pen, placed at its tip. Empty = the center of the pen is used")]
    [SerializeField] private Transform penTip;

    [Header("The calendar")]
    [Tooltip("A box over the birthday date, thick in front of the calendar. It is made a trigger by itself")]
    [SerializeField] private Collider markArea;
    [Tooltip("Optional: the red circle on the calendar. Keep it OFF in the scene")]
    [SerializeField] private GameObject markVisual;

    [Header("Rules")]
    [Tooltip("ON: only the Fairy can make the mark (the calendar is too high for the others)")]
    [SerializeField] private bool onlyFairy = true;
    [Tooltip("ON: the Fairy must be flying while she marks")]
    [SerializeField] private bool requireFlying = true;
    [Tooltip("The pen tip must stay in the area this long (seconds), like drawing the circle")]
    [SerializeField] private float markSeconds = 1.5f;

    [Header("Task")]
    [Tooltip("The Step Id in TaskManager that moves forward when the mark is made")]
    [SerializeField] private string stepId = "mark";
    [Tooltip("The mark only works after this step is done (the pen on the kitchen counter). Empty = always works")]
    [SerializeField] private string requiresStepId = "penKitchen";

    [Header("Feedback")]
    [SerializeField] private AudioClip markedClip;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;

    private readonly NetworkVariable<bool> netDone = new NetworkVariable<bool>(false);

    private float pollTimer;
    private float markTimer;     // server
    private float shownTimer;    // every machine: for the test text (server value only)

    public bool IsDone => netDone.Value;

    private void Awake()
    {
        if (markArea != null) markArea.isTrigger = true;
        if (markVisual != null) markVisual.SetActive(false);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        if (IsServer) ValidateSteps();
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    // Tells you in the Console if a Step Id does not exist (the most common mistake)
    private void ValidateSteps()
    {
        TaskManager tm = TaskManager.Instance;
        if (tm == null) return;

        if (!string.IsNullOrEmpty(stepId) && !tm.HasStep(stepId))
            Debug.LogError($"CalendarMark: the Step Id '{stepId}' does not exist in TaskManager. Valid step ids: {tm.StepIdsText()}", this);

        if (!string.IsNullOrEmpty(requiresStepId) && !tm.HasStep(requiresStepId))
            Debug.LogError($"CalendarMark: the Requires Step Id '{requiresStepId}' does not exist in TaskManager. Valid step ids: {tm.StepIdsText()}", this);
    }

    #region The conditions (server)

    private bool PrerequisiteDone(TaskManager tm)
    {
        if (string.IsNullOrEmpty(requiresStepId)) return true;
        return tm != null && tm.IsStepDone(requiresStepId);
    }

    // The toy that carries the pen up in the air right now (null if none)
    private Player FindMarker()
    {
        if (pen == null || !pen.IsLifted) return null;

        foreach (Player p in FindObjectsByType<Player>(FindObjectsSortMode.None))
        {
            if (p == null || !p.IsSpawned) continue;
            if (p.CarriedItem != pen) continue;
            if (onlyFairy && p.CharacterType != Player.ToyCharacterType.Fairy) continue;
            if (requireFlying && !p.IsFlying()) continue;
            return p;
        }
        return null;
    }

    private bool TipInArea()
    {
        if (pen == null || markArea == null) return false;

        Vector3 tip = penTip != null ? penTip.position : pen.transform.position;
        Vector3 closest = markArea.ClosestPoint(tip); // the point itself when it is inside
        return (closest - tip).sqrMagnitude < 0.0001f;
    }

    #endregion

    private void Update()
    {
        // Every machine: the red circle shows when the mark is made
        if (markVisual != null && markVisual.activeSelf != netDone.Value)
            markVisual.SetActive(netDone.Value);

        if (!IsServer || !IsSpawned) return;

        pollTimer -= Time.deltaTime;
        if (pollTimer > 0f) return;
        float dt = 0.1f;
        pollTimer = dt;

        TaskManager tm = TaskManager.Instance;

        // The day started again (the progress was reset): the calendar is clean again
        if (netDone.Value)
        {
            if (tm != null && !string.IsNullOrEmpty(stepId) && tm.HasStep(stepId) && !tm.IsStepDone(stepId))
                ServerReset();
            return;
        }

        // The day is over: nothing to do
        if (tm != null && tm.Result != DayResult.None) return;

        if (!PrerequisiteDone(tm) || FindMarker() == null || !TipInArea())
        {
            markTimer = 0f;
            shownTimer = 0f;
            return;
        }

        markTimer += dt;
        shownTimer = markTimer;
        if (markTimer >= markSeconds) Complete(tm);
    }

    private void Complete(TaskManager tm)
    {
        Debug.Log("CalendarMark: the Fairy marked the birthday on the calendar");
        netDone.Value = true;
        markTimer = 0f;

        if (tm != null && !string.IsNullOrEmpty(stepId) && !tm.IsStepDone(stepId))
            tm.ServerAddProgress(stepId, 1);

        DoneRpc();
    }

    /// <summary>SERVER. The calendar is clean again (the day starts again).</summary>
    public void ServerReset()
    {
        if (!IsServer) return;
        netDone.Value = false;
        markTimer = 0f;
        shownTimer = 0f;
    }

    public static void ServerResetAll()
    {
        foreach (CalendarMark mark in All.ToArray())
            if (mark != null) mark.ServerReset();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void DoneRpc()
    {
        if (markedClip != null && markArea != null)
            GameAudio.PlayAt(markedClip, markArea.transform.position, volume);
    }

}
