using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// A chair, a sofa or a stool that the toys can carry (to climb on it), but that must go back to its place.
///
///   - The place is where the object stands when the game starts. Nothing to set up for that.
///   - When it is moved away, a task is written in the diary ("Put the chair back"). If it is not back when the alarm
///     rings, the day fails (like any other task).
///   - A see-through "ghost" shows its place, but ONLY when the object is close to it (so the ghost never covers
///     what is hidden behind the furniture, like the hoodie).
///   - When it is put down near its place, it snaps there exactly. The task is done again (and disappears from the diary).
///   - A furniture that is put down anywhere stays still (a toy can stand on it), until someone carries it again.
///
/// Setup (on the SAME object as CarryableItem):
///   NetworkObject, NetworkTransform (Authority Mode = Server), NetworkRigidbody, Rigidbody, a solid Collider,
///   CarryableItem (Required Carriers: chair 1, stool 1, sofa 2), TaskItem is NOT needed, FurnitureHome (this script).
///   In TaskManager: add a task with ONE step, tick "Starts Done And Hidden", and type the step's id in "Step Id" here.
/// Keep the object at the ROOT of the scene (not a child), like the other task objects.
///
/// The SERVER decides everything; every machine only draws the ghost.
/// </summary>
[RequireComponent(typeof(CarryableItem))]
[RequireComponent(typeof(Rigidbody))]
public class FurnitureHome : NetworkBehaviour
{
    public static readonly List<FurnitureHome> All = new List<FurnitureHome>();

    [Header("Task")]
    [Tooltip("The id of the step in TaskManager (the task 'Put the chair back'). It becomes NOT done when the furniture is moved and done when it is back")]
    [SerializeField] private string stepId = "";

    [Header("Place")]
    [Tooltip("It counts as moved when it is farther than this from its place (meters)")]
    [SerializeField] private float leaveDistance = 0.6f;
    [Tooltip("Put down closer than this to its place = it snaps back there (meters)")]
    [SerializeField] private float snapDistance = 1.2f;
    [Tooltip("How much higher or lower than its place it may be and still count as 'there'")]
    [SerializeField] private float heightTolerance = 0.6f;
    [Tooltip("It must lie still this long (seconds) before it snaps or freezes")]
    [SerializeField] private float settleSeconds = 0.5f;
    [Tooltip("ON: when it lies still anywhere, it stays still (a toy can stand on it without pushing it)")]
    [SerializeField] private bool freezeWhenSettled = true;

    [Header("Debug")]
    [Tooltip("ON: writes in the Console every time the task appears or disappears, with the distance, so we can see why")]
    [SerializeField] private bool debugLog = true;

    [Header("Ghost (shows the place)")]
    [SerializeField] private bool showGhost = true;
    [Tooltip("The ghost appears only when the furniture is closer than this to its place (meters)")]
    [SerializeField] private float ghostShowDistance = 2.5f;
    [Tooltip("Optional: a see-through material for the ghost. Empty = it makes a green see-through one by itself")]
    [SerializeField] private Material ghostMaterial;
    [SerializeField] private Color ghostColor = new Color(0.4f, 1f, 0.5f, 0.35f);

    private readonly NetworkVariable<bool> netAtHome = new NetworkVariable<bool>(true);

    private CarryableItem carryable;
    private Rigidbody rb;
    private Vector3 homePosition;
    private Quaternion homeRotation;
    private GameObject ghostRoot;
    private float calmTime; // server
    private Vector3 homeUpLocal = Vector3.up;
    private bool wasCarried; // server: a toy carried it since it was last at its place. Only then does it count as "moved"

    private void Awake()
    {
        carryable = GetComponent<CarryableItem>();
        rb = GetComponent<Rigidbody>();

        // Physics never turns it (it cannot tip over). Only the carriers turn it, by script.
        rb.constraints |= RigidbodyConstraints.FreezeRotation;

        // Which of its OWN axes points up when it stands at its place (works for any model rotation, e.g. X = -90)
        homeUpLocal = Quaternion.Inverse(transform.rotation) * Vector3.up;

        // Its place = where it stands in the scene (the same on every machine)
        homePosition = transform.position;
        homeRotation = transform.rotation;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        if (IsServer)
        {
            netAtHome.Value = true;
            FreezeNow();

            TaskManager tm = TaskManager.Instance;
            if (!string.IsNullOrEmpty(stepId) && tm != null && !tm.HasStep(stepId))
                Debug.LogError($"FurnitureHome '{name}': the Step Id '{stepId}' does not exist in TaskManager. Valid step ids: {tm.StepIdsText()}", this);
            if (string.IsNullOrEmpty(stepId))
                Debug.LogWarning($"FurnitureHome '{name}': it has NO Step Id, so moving it creates no task.", this);
        }
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        if (ghostRoot != null) Destroy(ghostRoot);
        base.OnNetworkDespawn();
    }

    private void Update()
    {
        UpdateGhost(); // every machine

        if (!IsServer || !IsSpawned) return;

        bool busy = carryable.IsLifted || carryable.CarrierCount > 0;

        Vector3 delta = rb.position - homePosition;
        float height = Mathf.Abs(delta.y);
        delta.y = 0f;
        float distance = delta.magnitude;

        if (busy) wasCarried = true;

        // 1. It was carried away: the task appears.
        //    If it moved WITHOUT being carried (the game is starting, physics), it goes back quietly. No message.
        bool away = distance > leaveDistance || height > heightTolerance;
        if (netAtHome.Value && away)
        {
            if (wasCarried)
            {
                netAtHome.Value = false;
                ReportStep(false);
            }
            else if (!busy)
            {
                MoveTo(homePosition, homeRotation);
                FreezeNow();
                calmTime = 0f;
                return;
            }
        }

        // 2. It lies still (nobody carries it)
        if (busy)
        {
            calmTime = 0f;
            return;
        }

        // Safety: if it is tilted for any reason, it stands up again (it keeps the direction it faces)
        Vector3 upNow = transform.TransformDirection(homeUpLocal);
        if (Vector3.Angle(upNow, Vector3.up) > 3f)
        {
            rb.angularVelocity = Vector3.zero;
            transform.rotation = Quaternion.FromToRotation(upNow, Vector3.up) * transform.rotation;
        }

        bool still = rb.isKinematic || rb.linearVelocity.sqrMagnitude < 0.01f;
        calmTime = still ? calmTime + Time.deltaTime : 0f;
        if (calmTime < settleSeconds) return;

        if (!netAtHome.Value && distance <= snapDistance && height <= heightTolerance)
            SnapHome();
        else if (freezeWhenSettled && !rb.isKinematic)
            FreezeNow();
    }

    #region Server

    private void ReportStep(bool done)
    {
        if (debugLog)
        {
            Vector3 d = rb.position - homePosition;
            Debug.Log($"FurnitureHome '{name}': step '{stepId}' -> {(done ? "DONE" : "NEW TASK")} | home={homePosition} now={rb.position} flat={new Vector2(d.x, d.z).magnitude:F2} height={Mathf.Abs(d.y):F2} kinematic={rb.isKinematic} lifted={carryable.IsLifted}", this);
        }
        if (string.IsNullOrEmpty(stepId) || TaskManager.Instance == null) return;
        TaskManager.Instance.ServerSetStepDone(stepId, done);
    }

    private void FreezeNow()
    {
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.isKinematic = true;
    }

    private void SnapHome()
    {
        MoveTo(homePosition, homeRotation);
        FreezeNow();
        netAtHome.Value = true;
        wasCarried = false;
        PlacedSfxRpc(); // file: furniture_placed
        ReportStep(true);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void PlacedSfxRpc()
    {
        SoundBank.PlayAt("furniture_placed", transform.position);
    }

    private void MoveTo(Vector3 position, Quaternion rotation)
    {
        NetworkTransform netTransform = GetComponent<NetworkTransform>();
        if (netTransform != null && netTransform.CanCommitToTransform)
            netTransform.Teleport(position, rotation, transform.localScale);
        else
            transform.SetPositionAndRotation(position, rotation);
    }

    // The day starts again: back to its place (called by TaskManager.ServerResetAll, which also resets the task)
    private void ServerResetHome()
    {
        if (!IsServer || !IsSpawned) return;

        // Anybody still carrying it lets go first
        foreach (Player p in FindObjectsByType<Player>(FindObjectsSortMode.None))
            if (p.CarriedItem == carryable) carryable.ServerRemove(p);

        MoveTo(homePosition, homeRotation);
        FreezeNow();
        netAtHome.Value = true;
        wasCarried = false;
        calmTime = 0f;
    }

    public static void ServerResetAll()
    {
        foreach (FurnitureHome f in All.ToArray())
            if (f != null) f.ServerResetHome();
    }

    #endregion

    #region Ghost (every machine)

    private void UpdateGhost()
    {
        bool show = false;

        if (showGhost && IsSpawned && !netAtHome.Value)
        {
            Vector3 d = transform.position - homePosition;
            d.y = 0f;
            show = d.magnitude <= ghostShowDistance;
        }

        if (show && ghostRoot == null) BuildGhost();
        if (ghostRoot != null && ghostRoot.activeSelf != show) ghostRoot.SetActive(show);
    }

    // A see-through copy of the furniture, standing at its place (no colliders, no scripts)
    private void BuildGhost()
    {
        ghostRoot = new GameObject(name + "_Ghost");
        ghostRoot.transform.SetPositionAndRotation(homePosition, homeRotation);
        ghostRoot.transform.localScale = transform.lossyScale;

        Material material = ghostMaterial != null ? ghostMaterial : MakeGhostMaterial();

        foreach (MeshFilter filter in GetComponentsInChildren<MeshFilter>())
        {
            MeshRenderer source = filter.GetComponent<MeshRenderer>();
            if (source == null || !source.enabled || filter.sharedMesh == null) continue;

            // Where this part is, relative to the furniture
            Matrix4x4 relative = transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;

            GameObject part = new GameObject("part");
            part.transform.SetParent(ghostRoot.transform, false);
            part.transform.localPosition = relative.GetColumn(3);
            part.transform.localRotation = relative.rotation;
            part.transform.localScale = relative.lossyScale;

            part.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            MeshRenderer renderer = part.AddComponent<MeshRenderer>();

            Material[] materials = new Material[Mathf.Max(1, filter.sharedMesh.subMeshCount)];
            for (int i = 0; i < materials.Length; i++) materials[i] = material;
            renderer.sharedMaterials = materials;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        ghostRoot.SetActive(false);
    }

    private Material MakeGhostMaterial()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Sprites/Default");
        if (shader == null) return null;

        Material m = new Material(shader);
        m.SetFloat("_Surface", 1f); // transparent
        m.SetFloat("_Blend", 0f);
        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.SetOverrideTag("RenderType", "Transparent");
        m.renderQueue = (int)RenderQueue.Transparent;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", ghostColor);
        m.color = ghostColor;
        return m;
    }

    #endregion

    private void OnDrawGizmosSelected()
    {
        Vector3 home = Application.isPlaying ? homePosition : transform.position;
        Gizmos.color = new Color(0.4f, 1f, 0.5f);
        Gizmos.DrawWireSphere(home, snapDistance);
        Gizmos.color = new Color(1f, 0.85f, 0.3f);
        Gizmos.DrawWireSphere(home, ghostShowDistance);
    }
}