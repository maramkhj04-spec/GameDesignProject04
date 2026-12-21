using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// Day 3, side quest: the hamster ESCAPED from its cage and hides somewhere in the house.
///
///   - At the start of every day (and when the day restarts) the SERVER picks one of the "Hide Spots" at random
///     (never the same one twice in a row) and puts the hamster there.
///   - While it is lost, it squeaks every few seconds. The squeak is QUIET and only heard near the hamster
///     ("Audible Radius"). The Bunny hears it from much farther: its screen shakes (see BunnyHearing).
///   - It is "found" the first time a toy picks it up (E). After that it stops squeaking.
///   - Put it back in the cage: a DeliveryZone over the cage (Accepted Item Id = hamster).
///
/// Setup: the hamster object (a small cube / model) with:
///   NetworkObject, NetworkTransform (Authority Mode = Server), NetworkRigidbody, Rigidbody, Collider,
///   CarryableItem (Required Carriers = 1), TaskItem (Item Id = hamster, Step On First Grab = hamsterFound),
///   LostHamster (this script)   (an AudioSource is added by itself)
/// Hide Spots: empty objects placed in different places of the house (behind the couch, under the table, in a corner...).
/// If you do not assign a sound, the script makes a simple squeak by itself.
/// </summary>
[RequireComponent(typeof(AudioSource))]
public class LostHamster : NetworkBehaviour
{
    public static readonly List<LostHamster> All = new List<LostHamster>();

    // The hamster of this scene (the Bunny reads it)
    public static LostHamster Current { get; private set; }

    [Header("Hiding places")]
    [Tooltip("Empty objects where the hamster can hide. One of them is picked at random at the start of the day")]
    [SerializeField] private List<Transform> hideSpots = new List<Transform>();

    [Header("Pose")]
    [Tooltip("How the hamster is turned when it is put at a Hide Spot, so it stands on its legs (the model is turned 90 degrees on X inside the object). If it lies on its back or its face, try (90, 0, 0)")]
    [SerializeField] private Vector3 restEulerAngles = new Vector3(-90f, 0f, 0f);

    [Header("Squeak")]
    [Tooltip("Optional. Empty = a squeak that the script makes by itself")]
    [SerializeField] private AudioClip squeakClip;
    [Tooltip("Min / Max seconds between two squeaks")]
    [SerializeField] private Vector2 squeakInterval = new Vector2(5f, 10f);
    [Tooltip("Inside this distance (meters) the squeak is at full volume")]
    [SerializeField] private float fullVolumeDistance = 1.5f;
    [Tooltip("The squeak is heard ONLY inside this distance (meters). A toy farther away hears nothing (the Bunny hears it with its screen shake)")]
    [SerializeField] private float audibleRadius = 6f;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;
    [Tooltip("How loud it is, on top of Volume. Lower = quieter")]
    [Range(0f, 1f)]
    [SerializeField] private float loudness = 0.4f;
    [Tooltip("The squeak is also a small noise for the Cat and the Mother within this distance. 0 = silent for them (default)")]
    [SerializeField] private float squeakNoiseRadius = 0f;

    // The hamster is lost until a toy picks it up for the first time (the server writes it)
    private readonly NetworkVariable<bool> netLost = new NetworkVariable<bool>(true);

    private AudioSource audioSource;
    private TaskItem taskItem;
    private CarryableItem carryable;
    private Rigidbody rb;

    private bool placedThisDay;
    private int lastSpot = -1;
    private float squeakTimer;

    public bool IsLost => netLost.Value;

    private void Awake()
    {
        audioSource = GetComponent<AudioSource>();
        taskItem = GetComponent<TaskItem>();
        carryable = GetComponent<CarryableItem>();
        rb = GetComponent<Rigidbody>();

        audioSource.playOnAwake = false;
        audioSource.loop = false;
        audioSource.spatialBlend = 1f; // 3D: it gets louder when you come closer
        audioSource.dopplerLevel = 0f;

        // Linear: the sound reaches ZERO at the audible radius (the other roll-off never goes down to zero)
        float radius = Mathf.Max(1f, audibleRadius);
        audioSource.rolloffMode = AudioRolloffMode.Linear;
        audioSource.minDistance = Mathf.Clamp(fullVolumeDistance, 0.1f, radius - 0.5f);
        audioSource.maxDistance = radius;

        if (squeakClip == null) squeakClip = MakeChirpClip("LostHamsterSqueak", 2000f, 3200f, 0.14f, 2, 0.06f);

        squeakTimer = Random.Range(1f, 3f);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);
        Current = this;

        if (IsServer && (hideSpots == null || hideSpots.Count == 0))
            Debug.LogError("LostHamster: add at least one Hide Spot, otherwise the hamster stays where it is.", this);
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        if (Current == this) Current = null;
        base.OnNetworkDespawn();
    }

    // Is the camera of THIS player close enough to hear the hamster?
    private bool ListenerIsNear()
    {
        Camera cam = TaskUI.ViewCamera();
        if (cam == null) return false;

        return Vector3.Distance(cam.transform.position, transform.position) <= audioSource.maxDistance;
    }

    private void Update()
    {
        if (!IsSpawned) return;

        // Every machine: squeak while the hamster is lost
        if (netLost.Value)
        {
            squeakTimer -= Time.deltaTime;
            if (squeakTimer <= 0f)
            {
                squeakTimer = Random.Range(squeakInterval.x, Mathf.Max(squeakInterval.x, squeakInterval.y));

                if (ListenerIsNear()) audioSource.PlayOneShot(squeakClip, volume * loudness);

                if (IsServer && squeakNoiseRadius > 0f)
                {
                    CatAI.BroadcastNoise(transform.position, squeakNoiseRadius);
                    MotherAI.BroadcastAttentionNoise(transform.position, squeakNoiseRadius);
                }
            }
        }

        if (!IsServer) return;
        if (taskItem == null || !taskItem.IsSpawned) return;

        // The first moment of the day: go and hide
        if (!placedThisDay) ServerPlaceAtRandomSpot();

        // Found: a toy picked it up for the first time
        if (netLost.Value && carryable != null && (carryable.CarrierCount > 0 || carryable.IsLifted))
        {
            netLost.Value = false;
            Debug.Log("LostHamster: the hamster was found");
        }
    }

    #region Server

    private void ServerPlaceAtRandomSpot()
    {
        placedThisDay = true;
        netLost.Value = true;

        if (hideSpots == null || hideSpots.Count == 0) return;

        // A random spot, never the same one twice in a row
        int index = Random.Range(0, hideSpots.Count);
        if (hideSpots.Count > 1 && index == lastSpot) index = (index + 1 + Random.Range(0, hideSpots.Count - 1)) % hideSpots.Count;
        lastSpot = index;

        Transform spot = hideSpots[index];
        if (spot == null) return;

        if (rb != null)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        // Only the turn around the vertical axis of the spot is used, then the hamster is tilted onto its legs
        Quaternion standing = Quaternion.Euler(0f, spot.eulerAngles.y, 0f) * Quaternion.Euler(restEulerAngles);

        transform.SetPositionAndRotation(spot.position, standing);

        // Jump there at once (no sliding across the room on the other players' screens)
        NetworkTransform netTransform = GetComponent<NetworkTransform>();
        if (netTransform != null) netTransform.Teleport(spot.position, standing, transform.localScale);

        Debug.Log($"LostHamster: hiding at '{spot.name}'");
    }

    /// <summary>SERVER. The day starts again: it hides in a new place and is lost again.</summary>
    public void ServerReset()
    {
        if (!IsServer) return;
        placedThisDay = false; // Update puts it in a new spot
        netLost.Value = true;
    }

    public static void ServerResetAll()
    {
        foreach (LostHamster hamster in All.ToArray())
            if (hamster != null) hamster.ServerReset();
    }

    #endregion

    // A few quick chirps that glide from one pitch to another (used when no sound is assigned)
    private static AudioClip MakeChirpClip(string clipName, float startHz, float endHz, float chirpSeconds, int chirps, float gapSeconds)
    {
        const int sampleRate = 44100;
        float total = chirps * chirpSeconds + Mathf.Max(0, chirps - 1) * gapSeconds;
        int samples = Mathf.Max(1, Mathf.CeilToInt(total * sampleRate));
        float[] data = new float[samples];

        float period = chirpSeconds + gapSeconds;
        float phase = 0f;

        for (int i = 0; i < samples; i++)
        {
            float t = i / (float)sampleRate;
            int index = Mathf.FloorToInt(t / period);
            float local = t - index * period;
            if (index >= chirps || local > chirpSeconds) continue; // silence between the chirps

            float k = local / chirpSeconds;
            phase += 2f * Mathf.PI * Mathf.Lerp(startHz, endHz, k) / sampleRate;
            if (phase > 2f * Mathf.PI) phase -= 2f * Mathf.PI;

            float envelope = Mathf.Sin(Mathf.PI * k); // fades in and out, so there is no click
            data[i] = Mathf.Sin(phase) * envelope * 0.5f;
        }

        AudioClip clip = AudioClip.Create(clipName, samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    // The hiding places (blue) in the Scene view when the hamster is selected
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0.4f, 0.6f, 1f);
        if (hideSpots != null)
            foreach (Transform spot in hideSpots)
                if (spot != null) Gizmos.DrawWireSphere(spot.position, 0.25f);

        Gizmos.color = new Color(0.4f, 0.6f, 1f, 0.35f);
        Gizmos.DrawWireSphere(transform.position, Mathf.Max(1f, audibleRadius));
    }
}
