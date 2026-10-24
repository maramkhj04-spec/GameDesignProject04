using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// The hungry hamster. It lives in the living room, its food is in the kitchen.
///
///   Hungry : while the cage did not get all its food, the hamster squeaks every few seconds. The squeak is QUIET and
///            only heard near the cage ("Audible Radius"): it fades to zero at that distance, and a toy farther away
///            hears nothing. When the cage gets all its food, it makes a happy sound and stops.
///   Food   : the DeliveryZone on the cage takes the RIGHT food (for example "hamsterfood", 3 portions).
///   Wrong  : the wrong food (for example "catfood") dropped in the cage is refused: it goes back to where it came
///            from (the kitchen), the hamster squeaks angrily, a message shows, and the noise can attract Mom and the Cat.
///
/// Setup: an EMPTY object over the cage (not the cage model), with:
///   NetworkObject, BoxCollider (a bit bigger than the cage, so food that touches the glass counts), DeliveryZone,
///   HamsterCage (this script)   (an AudioSource is added by itself)
///   DeliveryZone: Accepted Item Id = hamsterfood, Capacity = 3, Mode = Consume, Step Id = feed
///   HamsterCage : Feed Zone = that same DeliveryZone, Wrong Item Ids = catfood
/// The food items are TaskItems (Item Id = hamsterfood / catfood) next to a CarryableItem.
///
/// If you do not assign sounds, the script makes simple squeaks by itself.
/// </summary>
[RequireComponent(typeof(AudioSource))]
public class HamsterCage : NetworkBehaviour
{
    [Header("The food zone")]
    [Tooltip("The DeliveryZone that takes the right food (it can be on this same object)")]
    [SerializeField] private DeliveryZone feedZone;
    [Tooltip("The Item Ids the hamster refuses, separated by commas. Example: catfood")]
    [SerializeField] private string wrongItemIds = "catfood";

    [Header("Hungry sound")]
    [Tooltip("Optional. Empty = a squeak that the script makes by itself")]
    [SerializeField] private AudioClip hungryClip;
    [Tooltip("Min / Max seconds between two squeaks (for a calmer hamster use 8 and 15)")]
    [SerializeField] private Vector2 squeakInterval = new Vector2(8f, 15f);
    [Tooltip("Inside this distance (meters) the squeak is at full volume")]
    [SerializeField] private float fullVolumeDistance = 2f;
    [Tooltip("Beyond this distance (meters) it can't be heard. 'Audible Radius' below can make it smaller")]
    [SerializeField] private float hearDistance = 25f;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;

    // >>> NEW: the hamster is heard only close to its cage, and quietly
    [Header("Only near the cage (quiet)")]
    [Tooltip("The squeak is heard ONLY inside this distance (meters) from the cage: it fades to zero at this distance, and a toy farther away hears nothing. The smaller of this and 'Hear Distance' is used")]
    [SerializeField] private float audibleRadius = 7f;
    [Tooltip("How loud everything is, on top of 'Volume'. 1 = as before, lower = quieter")]
    [Range(0f, 1f)]
    [SerializeField] private float loudness = 0.35f;

    [Header("Happy and angry sounds (optional)")]
    [SerializeField] private AudioClip happyClip;
    [SerializeField] private AudioClip refuseClip;

    [Header("Wrong food")]
    [Tooltip("The angry squeak is a noise: Mom and the Cat hear it within this distance. 0 = silent")]
    [SerializeField] private float refuseNoiseRadius = 10f;
    [SerializeField] private string refuseMessage = "The hamster doesn't want that food!";

    private AudioSource audioSource;
    private BoxCollider feedBox;
    private readonly List<string> wrongIds = new List<string>();

    private bool initialized;
    private bool wasHungry;
    private float squeakTimer;
    private float wrongCheckTimer;

    private void Awake()
    {
        audioSource = GetComponent<AudioSource>();
        audioSource.playOnAwake = false;
        audioSource.loop = false;
        audioSource.spatialBlend = 1f; // 3D: it gets louder when you come closer
        audioSource.dopplerLevel = 0f;

        // >>> CHANGED: LINEAR. The old "Logarithmic" never goes down to zero after the max distance (the sound stays
        // at the same low level forever), so the squeak was heard everywhere. Linear reaches ZERO at the max distance.
        float radius = Mathf.Max(1f, Mathf.Min(hearDistance, audibleRadius));
        audioSource.rolloffMode = AudioRolloffMode.Linear;
        audioSource.minDistance = Mathf.Clamp(fullVolumeDistance, 0.1f, radius - 0.5f);
        audioSource.maxDistance = radius;

        if (hungryClip == null) hungryClip = MakeChirpClip("HamsterHungry", 1800f, 3000f, 0.15f, 2, 0.07f);
        if (happyClip == null) happyClip = MakeChirpClip("HamsterHappy", 1500f, 2600f, 0.28f, 1, 0f);
        if (refuseClip == null) refuseClip = MakeChirpClip("HamsterRefuse", 1000f, 450f, 0.3f, 2, 0.05f);

        if (feedZone != null) feedBox = feedZone.GetComponent<BoxCollider>();

        wrongIds.Clear();
        foreach (string id in (wrongItemIds ?? "").Split(','))
        {
            string trimmed = id.Trim();
            if (trimmed.Length > 0) wrongIds.Add(trimmed);
        }
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (feedZone == null)
            Debug.LogError("HamsterCage: assign the Feed Zone (the DeliveryZone of the cage).", this);
    }

    // >>> NEW: is the camera of THIS player close enough to hear the hamster?
    private bool ListenerIsNear()
    {
        Camera cam = TaskUI.ViewCamera();
        if (cam == null) return false;

        return Vector3.Distance(cam.transform.position, transform.position) <= audioSource.maxDistance;
    }

    private void Update()
    {
        if (!IsSpawned || feedZone == null) return;

        // Hungry until the cage got all its food (every machine plays its own sound)
        bool hungry = !feedZone.IsFull;

        if (!initialized)
        {
            initialized = true;
            wasHungry = hungry;
            squeakTimer = Random.Range(1f, 2.5f);
        }

        // It just got the last portion
        if (wasHungry && !hungry && ListenerIsNear())
            audioSource.PlayOneShot(happyClip, volume * loudness);
        wasHungry = hungry;

        if (hungry)
        {
            squeakTimer -= Time.deltaTime;
            if (squeakTimer <= 0f)
            {
                squeakTimer = Random.Range(squeakInterval.x, Mathf.Max(squeakInterval.x, squeakInterval.y));

                // Only a toy that is near the cage hears it (the others hear nothing at all)
                if (ListenerIsNear()) audioSource.PlayOneShot(hungryClip, volume * loudness);
            }
        }

        // Server: refuse the wrong food (a few times per second)
        if (IsServer)
        {
            wrongCheckTimer -= Time.deltaTime;
            if (wrongCheckTimer <= 0f)
            {
                wrongCheckTimer = 0.2f;
                CheckWrongFood();
            }
        }
    }

    #region Wrong food (server)

    private bool IsWrong(string itemId)
    {
        foreach (string wrong in wrongIds)
            if (string.Equals(itemId, wrong, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void CheckWrongFood()
    {
        if (feedBox == null || wrongIds.Count == 0) return;

        Vector3 center = feedBox.transform.TransformPoint(feedBox.center);
        Vector3 half = Vector3.Scale(feedBox.size, feedBox.transform.lossyScale) * 0.5f;
        Collider[] hits = Physics.OverlapBox(center, half, feedBox.transform.rotation, ~0, QueryTriggerInteraction.Ignore);

        List<TaskItem> seen = new List<TaskItem>();
        for (int i = 0; i < hits.Length; i++)
        {
            TaskItem item = hits[i].GetComponentInParent<TaskItem>();
            if (item == null || seen.Contains(item)) continue;
            seen.Add(item);

            if (!item.IsSpawned || item.IsDelivered) continue;
            if (!IsWrong(item.ItemId)) continue;

            // It must have been carried here and let go (not still in the hands of a toy)
            if (!item.WasCarried || item.IdleTime < 0.3f) continue;

            Refuse(item);
        }
    }

    private void Refuse(TaskItem item)
    {
        Debug.Log($"HamsterCage: refused '{item.name}' (Item Id '{item.ItemId}')");

        // It goes back to where it started (the kitchen) and can be carried again
        item.ServerResetToStart();

        RefuseRpc();

        if (refuseNoiseRadius > 0f)
        {
            Vector3 position = transform.position;
            CatAI.BroadcastNoise(position, refuseNoiseRadius);
            MotherAI.BroadcastAttentionNoise(position, refuseNoiseRadius);
        }

        TaskManager tm = TaskManager.Instance;
        if (tm != null && !string.IsNullOrEmpty(refuseMessage)) tm.ServerNotify(refuseMessage, false);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void RefuseRpc()
    {
        // The angry squeak is also quiet, and only near the cage
        if (ListenerIsNear()) audioSource.PlayOneShot(refuseClip, volume * loudness);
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

    // How far the squeak is heard in the Scene view (blue) when the cage is selected
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0.4f, 0.6f, 1f);
        Gizmos.DrawWireSphere(transform.position, Mathf.Max(1f, Mathf.Min(hearDistance, audibleRadius)));
    }
}