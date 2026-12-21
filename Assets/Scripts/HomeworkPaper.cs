using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// The homework paper (the main task of Day 2). The homework is DONE when:
///   1. enough hold points are held (two toys hold the paper so it does not slide), AND
///   2. the Fairy carries the pen and the TIP of the pen touches the paper (the Write Area).
/// Then the step moves forward in TaskManager (ServerAddProgress).
///
/// Later you can add a cutscene: hook it to "On Completed Server" (it runs on the server at the moment of completion),
/// or read IsDone.
///
/// Setup: an empty object at the ROOT of the scene, named HomeworkTask, with:
///   NetworkObject, HomeworkPaper (this script)
/// Do not put it inside another network object.
///
/// The pen (a separate object): NetworkObject, NetworkTransform (Authority Mode = Server), NetworkRigidbody, Rigidbody,
///   Collider, CarryableItem (Required Carriers = 1), TaskItem (Item Id = pen, Only Fairy Can Carry ON,
///   Fairy May Fly While Carrying ON) + an empty child at the tip of the pen.
/// </summary>
public class HomeworkPaper : NetworkBehaviour
{
    [Header("Hold points")]
    [Tooltip("The PaperCorner objects on the edge of the paper")]
    [SerializeField] private PaperCorner[] holdPoints;
    [Tooltip("How many of them must be held. 2 = the real game. For testing alone use 1 (or 0 = no holding needed)")]
    [SerializeField] private int holdPointsNeeded = 2;

    [Header("The pen")]
    [SerializeField] private CarryableItem pen;
    [Tooltip("An empty child of the pen, placed at its tip. Empty = the center of the pen is used")]
    [SerializeField] private Transform penTip;

    [Header("The paper")]
    [Tooltip("A box that covers the paper, a bit bigger and about 0.3 higher than the sheet. It is made a trigger by itself")]
    [SerializeField] private Collider writeArea;
    [Tooltip("Optional: the sheet, it turns green when the homework is done")]
    [SerializeField] private Renderer sheetRenderer;
    [SerializeField] private Color doneColor = new Color(0.55f, 1f, 0.6f);

    [Header("Task")]
    [Tooltip("The Step Id in TaskManager that moves forward when the homework is done")]
    [SerializeField] private string stepId = "write";
    [Tooltip("Server only: runs once when the homework is done (a cutscene can start here later)")]
    [SerializeField] private UnityEvent onCompletedServer;

    [Header("Feedback")]
    [SerializeField] private AudioClip completedClip;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;

    private readonly NetworkVariable<bool> netDone = new NetworkVariable<bool>(false);

    private float pollTimer;
    private Color normalColor = Color.white;
    private bool lookApplied;
    private bool shownDone;

    public bool IsDone => netDone.Value;

    private void Awake()
    {
        if (writeArea != null) writeArea.isTrigger = true;
        if (sheetRenderer != null) normalColor = sheetRenderer.material.color;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (IsServer) ValidateStep();
    }

    // Tells you in the Console if the Step Id does not exist (the most common mistake)
    private void ValidateStep()
    {
        TaskManager tm = TaskManager.Instance;
        if (tm == null || string.IsNullOrEmpty(stepId)) return;

        if (!tm.HasStep(stepId))
            Debug.LogError($"HomeworkPaper: the Step Id '{stepId}' does not exist in TaskManager. Valid step ids: {tm.StepIdsText()}", this);
    }

    #region The conditions (every machine can read them)

    private int HeldPointsCount()
    {
        if (holdPoints == null) return 0;

        int count = 0;
        foreach (PaperCorner point in holdPoints)
            if (point != null && point.IsHeld) count++;
        return count;
    }

    private int HeldPointsRequired()
    {
        int length = holdPoints != null ? holdPoints.Length : 0;
        return Mathf.Clamp(holdPointsNeeded, 0, length);
    }

    // The pen is lifted (the Fairy carries it) and its tip is inside the write area
    private bool PenTouchesPaper()
    {
        if (pen == null || writeArea == null) return false;
        if (!pen.IsLifted) return false;

        Vector3 tip = penTip != null ? penTip.position : pen.transform.position;
        Vector3 closest = writeArea.ClosestPoint(tip); // the point itself when it is inside
        return (closest - tip).sqrMagnitude < 0.0001f;
    }

    #endregion

    private void Update()
    {
        UpdateLook();

        if (!IsServer || !IsSpawned) return;

        pollTimer -= Time.deltaTime;
        if (pollTimer > 0f) return;
        pollTimer = 0.1f;

        TaskManager tm = TaskManager.Instance;

        // The day started again (the progress was reset): the paper can be written again
        if (netDone.Value)
        {
            if (tm != null && !string.IsNullOrEmpty(stepId) && tm.HasStep(stepId) && !tm.IsStepDone(stepId))
                netDone.Value = false;
            return;
        }

        // The day is over (alarm / all tasks done): nothing to do
        if (tm != null && tm.Result != DayResult.None) return;

        if (HeldPointsCount() < HeldPointsRequired()) return;
        if (!PenTouchesPaper()) return;

        Complete(tm);
    }

    private void Complete(TaskManager tm)
    {
        Debug.Log("HomeworkPaper: the pen reached the paper, the homework is done");
        netDone.Value = true;

        // If the step is already done (a test), there is nothing more to add
        if (tm != null && !string.IsNullOrEmpty(stepId) && !tm.IsStepDone(stepId))
            tm.ServerAddProgress(stepId, 1);

        DoneRpc();
        onCompletedServer?.Invoke();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void DoneRpc()
    {
        if (completedClip != null && writeArea != null)
            GameAudio.PlayAt(completedClip, writeArea.transform.position, volume);
    }

    // Every machine: the sheet turns green when the homework is done
    private void UpdateLook()
    {
        if (sheetRenderer == null) return;

        bool done = netDone.Value;
        if (lookApplied && done == shownDone) return;

        lookApplied = true;
        shownDone = done;
        sheetRenderer.material.color = done ? doneColor : normalColor;
    }

}