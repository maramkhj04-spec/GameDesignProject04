using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Bunny ability: hears far sounds. The camera shakes when noisy things are near.
///   Mother  : strong shake (stronger when she caught someone)
///   Cat     : light shake
///   Toys    : very light shake, only when they move (running = louder)
///
/// Put this on the Bunny prefab (next to Player). It runs only on the Bunny's own client,
/// so there is no network code: Mother and toys already sync their positions and states.
/// Day 3: it also hears the LOST HAMSTER from far away (the screen shakes more the closer it is).
/// Cats need the Unity tag "Cat" (Edit > Project Settings > Tags and Layers).
/// </summary>
public class BunnyHearing : NetworkBehaviour
{
    [Header("Camera")]
    [SerializeField] private Transform cameraTransform;   // Drag PlayerCamera here

    [Header("Mother")]
    [SerializeField] private float motherRange = 20f;
    [SerializeField] private float motherShake = 0.12f;
    [SerializeField] private float motherCatchMultiplier = 2f;   // When she is alerted / grabbing / carrying

    [Header("Cat (tag: Cat)")]
    [SerializeField] private float catRange = 12f;
    [SerializeField] private float catShake = 0.04f;

    [Header("Other toys")]
    [SerializeField] private float toyRange = 8f;
    [SerializeField] private float toyShake = 0.03f;
    [SerializeField] private float toyRunSpeed = 7f;             // Speed that counts as "loud"

    [Header("Lost hamster (Day 3 side quest)")]
    [Tooltip("The Bunny hears the lost hamster from this far (meters). Much farther than the other toys can hear it")]
    [SerializeField] private float hamsterRange = 22f;
    [SerializeField] private float hamsterShake = 0.05f;

    [Header("Shake feel")]
    [SerializeField] private float shakeFrequency = 25f;
    [SerializeField] private float smoothing = 5f;

    private Player self;
    private MotherAI mother;
    private Player[] players = new Player[0];
    private GameObject[] cats = new GameObject[0];
    private readonly Dictionary<Player, Vector3> lastPos = new Dictionary<Player, Vector3>();

    private Vector3 baseLocalPos;
    private float intensity;
    private float refreshTimer;
    private bool catTagWarned;
    private bool active; // true only on the Bunny's own client

    private void Awake()
    {
        self = GetComponent<Player>();
        enabled = false; // only the owner's Bunny uses this
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!IsOwner || cameraTransform == null) return;

        baseLocalPos = cameraTransform.localPosition;
        active = true;
        enabled = true;
    }

    public override void OnNetworkDespawn()
    {
        ResetCamera();
        active = false;
        enabled = false;
        base.OnNetworkDespawn();
    }

    private void OnDisable()
    {
        ResetCamera();
    }

    private void ResetCamera()
    {
        if (active && cameraTransform != null)
            cameraTransform.localPosition = baseLocalPos;
    }

    private void Update()
    {
        // Find things every second (not every frame)
        refreshTimer -= Time.deltaTime;
        if (refreshTimer <= 0f)
        {
            refreshTimer = 1f;
            mother = FindFirstObjectByType<MotherAI>();
            players = FindObjectsByType<Player>(FindObjectsSortMode.None);
            try { cats = GameObject.FindGameObjectsWithTag("Cat"); }
            catch (UnityException)
            {
                if (!catTagWarned) { Debug.LogWarning("BunnyHearing: the tag 'Cat' is not defined."); catTagWarned = true; }
            }
        }

        float target = 0f;
        Vector3 me = transform.position;

        // Mother
        if (mother != null)
        {
            float d = Vector3.Distance(me, mother.transform.position);
            if (d < motherRange)
            {
                float k = 1f - d / motherRange;
                float strength = k * k * motherShake;   // grows fast when she is close

                MotherAI.MotherState s = mother.CurrentState;
                if (s == MotherAI.MotherState.Alerted || s == MotherAI.MotherState.Grabbing || s == MotherAI.MotherState.PickingUp || s == MotherAI.MotherState.Carrying)
                    strength *= motherCatchMultiplier;

                target = Mathf.Max(target, strength);
            }
        }

        // Cats
        foreach (GameObject cat in cats)
        {
            if (cat == null) continue;
            float d = Vector3.Distance(me, cat.transform.position);
            if (d < catRange)
                target = Mathf.Max(target, (1f - d / catRange) * catShake);
        }

        // The lost hamster (only while it is lost): the closer, the stronger
        LostHamster hamster = LostHamster.Current;
        if (hamster != null && hamster.IsSpawned && hamster.IsLost)
        {
            float d = Vector3.Distance(me, hamster.transform.position);
            if (d < hamsterRange)
                target = Mathf.Max(target, (1f - d / hamsterRange) * hamsterShake);
        }

        // Other toys (speed is estimated from how much they moved this frame)
        foreach (Player p in players)
        {
            if (p == null || p == self) continue;

            Vector3 pos = p.transform.position;
            float speed = 0f;
            if (lastPos.TryGetValue(p, out Vector3 prev) && Time.deltaTime > 0f)
                speed = Vector3.Distance(pos, prev) / Time.deltaTime;
            lastPos[p] = pos;

            // A toy that is dead, caught, carried or out of the game makes no noise
            if (speed < 0.3f || p.IsPlayingDead() || p.IsThrownOutside() || p.IsDeadSpectator()
                || p.IsCaught() || p.IsCarried()) continue;

            float d = Vector3.Distance(me, pos);
            if (d < toyRange)
            {
                float loud = Mathf.Clamp01(speed / toyRunSpeed);
                target = Mathf.Max(target, (1f - d / toyRange) * loud * toyShake);
            }
        }

        intensity = Mathf.Lerp(intensity, target, smoothing * Time.deltaTime);
    }

    private void LateUpdate()
    {
        if (cameraTransform == null) return;

        float t = Time.time * shakeFrequency;
        Vector3 offset = new Vector3(Mathf.PerlinNoise(t, 0f) - 0.5f, Mathf.PerlinNoise(0f, t) - 0.5f, 0f) * 2f * intensity;
        cameraTransform.localPosition = baseLocalPos + offset;
    }
}