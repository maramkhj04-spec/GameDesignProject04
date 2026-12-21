using UnityEngine;

/// <summary>
/// Drives the Mother's Animator. Put it on the Mother ROOT (next to MotherAI).
/// It works on EVERY machine (host and clients), because it only reads:
///   - the synced Mother state (MotherAI.CurrentState)
///   - how fast she really moves (her position), so the walk matches the NavMesh speed
///
/// Animator parameters (names can be changed in the Inspector):
///   Speed    (float)   0 = idle, walkSpeed = walk, grabSpeed = run. Use it in a Blend Tree.
///   Carrying (bool)    true while she holds a toy (pick-up and walking to the window)
///   PickUp   (trigger) she bends down to pick the toy up
///   Throw    (trigger) she throws the toy out of the window
/// </summary>
public class MotherAnimator : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private MotherAI mother;
    [Tooltip("The Animator of the character model (usually on the model child)")]
    [SerializeField] private Animator animator;

    [Header("Animator parameter names")]
    [SerializeField] private string speedParam = "Speed";
    [SerializeField] private string carryingParam = "Carrying";
    [SerializeField] private string pickUpTrigger = "PickUp";
    [SerializeField] private string throwTrigger = "Throw";

    [Header("Animator state names (must match the boxes in the Animator window)")]
    [SerializeField] private string locomotionState = "Locomotion";
    [SerializeField] private string carryLocomotionState = "CarryLocomotion";
    [SerializeField] private string pickUpState = "PickUp";
    [SerializeField] private string throwState = "Throw";
    [SerializeField] private float crossFadeTime = 0.15f;

    [Header("Smoothing")]
    [Tooltip("Higher = the Speed value follows faster")]
    [SerializeField] private float speedSmoothing = 10f;

    private Vector3 lastPosition;
    private float smoothedSpeed;
    private MotherAI.MotherState lastState;
    private bool started;

    private void Reset()
    {
        mother = GetComponent<MotherAI>();
        animator = GetComponentInChildren<Animator>();
    }

    private void Awake()
    {
        if (mother == null) mother = GetComponent<MotherAI>();
        if (animator == null) animator = GetComponentInChildren<Animator>();
        lastPosition = transform.position;
    }

    private void Update()
    {
        if (mother == null || animator == null) return;

        // Real speed (flat), from the position: works on clients too (their NavMeshAgent is off)
        Vector3 delta = transform.position - lastPosition;
        delta.y = 0f;
        lastPosition = transform.position;

        float dt = Mathf.Max(Time.deltaTime, 0.0001f);
        float rawSpeed = delta.magnitude / dt;
        if (rawSpeed > 20f) rawSpeed = 0f; // she was teleported (new day, back from outside): not a run
        smoothedSpeed = Mathf.Lerp(smoothedSpeed, rawSpeed, 1f - Mathf.Exp(-speedSmoothing * dt));

        MotherAI.MotherState state = mother.CurrentState;

        // Standing still on purpose = 0 (this removes the small slide while she turns)
        bool standing = state == MotherAI.MotherState.Waiting
                     || state == MotherAI.MotherState.Alerted
                     || state == MotherAI.MotherState.PickingUp
                     || state == MotherAI.MotherState.Throwing
                     || state == MotherAI.MotherState.AfterCatch
                     || state == MotherAI.MotherState.LookingAround
                     || state == MotherAI.MotherState.ReadingMagazine;

        animator.SetFloat(speedParam, standing ? 0f : smoothedSpeed);

        // Holding a toy: from the moment she bends down until the throw starts
        animator.SetBool(carryingParam, state == MotherAI.MotherState.PickingUp || state == MotherAI.MotherState.Carrying);

        // One-time actions, on the frame the state changes
        if (!started)
        {
            started = true;
            lastState = state;
            return;
        }

        if (state != lastState)
        {
            // We play the states by NAME, so it works even if the Animator transitions are not set up
            if (state == MotherAI.MotherState.PickingUp) Play(pickUpState);
            else if (state == MotherAI.MotherState.Throwing) Play(throwState);
            else if (state == MotherAI.MotherState.Carrying) Play(carryLocomotionState);
            else if (lastState == MotherAI.MotherState.PickingUp || lastState == MotherAI.MotherState.Carrying || lastState == MotherAI.MotherState.Throwing)
                Play(locomotionState);
            lastState = state;
        }
    }

    private void Play(string stateName)
    {
        int hash = Animator.StringToHash(stateName);
        if (!animator.HasState(0, hash))
        {
            Debug.LogWarning("MotherAnimator: the Animator has no state called '" + stateName + "'", this);
            return;
        }
        animator.CrossFadeInFixedTime(hash, crossFadeTime, 0);
    }
}