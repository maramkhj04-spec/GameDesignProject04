using UnityEngine;

/// <summary>
/// The girl's diary on the desk. Until a toy reads it, it pulses with a light (the "visual cue" from the GDD:
/// notice the notebook) and TaskUI shows a "!" above it. A toy that looks at it and presses the Left mouse button
/// (the Player's interact) opens the journal page for that toy. The first click also unlocks the journal for
/// everybody: from then on TAB opens it for all the toys.
///
/// The desk is high: the players need the Giraffe (C to climb) to get to it, as in the GDD.
///
/// Setup:
///   1. Put this on the diary object (a cube for now) that has a Collider. The script must be on the SAME object as the collider.
///   2. Put that object on a layer ticked in the toys' "Interactable Layer" (Player component).
///   3. Optional: add a Point Light as a child, drag it into "Cue Light" (it pulses until the diary is opened).
/// </summary>
public class DiaryBook : MonoBehaviour
{
    public static DiaryBook Instance { get; private set; }

    [Header("Visual cue")]
    [SerializeField] private Light cueLight;
    [SerializeField] private float cueMaxIntensity = 3f;
    [SerializeField] private float pulseSpeed = 3f;
    [Tooltip("Where TaskUI draws the '!' above the diary")]
    [SerializeField] private Vector3 markerOffset = new Vector3(0f, 0.6f, 0f);

    public Vector3 MarkerPosition => transform.position + markerOffset;

    private void Awake()
    {
        Instance = this;
    }

    // Called by Player.InteractRpc on the SERVER when a toy interacts with this object
    private void OnInteract(Player interactor)
    {
        Debug.Log($"DiaryBook: {interactor.name} interacted with the diary");

        TaskManager tm = TaskManager.Instance;
        if (tm != null && tm.IsServer) tm.ServerReadDiary(interactor.OwnerClientId);
    }

    private void Update()
    {
        if (cueLight == null) return;

        TaskManager tm = TaskManager.Instance;
        bool locked = tm != null && tm.IsSpawned && !tm.JournalUnlocked;

        if (locked)
        {
            cueLight.enabled = true;
            cueLight.intensity = cueMaxIntensity * (0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(Time.time * pulseSpeed)));
        }
        else if (cueLight.enabled)
        {
            cueLight.enabled = false; // found: the cue is not needed anymore
        }
    }
}