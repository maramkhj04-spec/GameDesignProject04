using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Drives the Cat's Animator. Put it on the Cat ROOT (next to CatAI).
/// It works on EVERY machine (host and clients), because it only reads:
///   - the synced cat state (CatAI.CurrentState)
///   - how fast she really moves (her position)
///
/// It uses the CONTROLLER "Cat.controller": every clip is a state in it, and this script plays the state by name
/// (CrossFade). There are no parameters and no transitions to set up.
/// The state names must match the boxes in the Animator window (they are "Skinned Mesh 2|Walk", and so on).
///
///   Patrol       : Walk (Idle when she stands still)      Investigate : Sneak (Idle Alert when still)
///   LookAround   : Idle Alert                             Chase       : Run
///   Stand        : Idle                                   Attack      : Bite
///   Sleep        : Sit   (there are NO sleep clips)       Recover     : Idle
///   Waking       : Idle                                   Search      : Walk / Idle Alert
///   ChaseBall    : Run                                    PlayWithBall: Play Bow, then Fetch
///
/// Extras: while she patrols and she is standing (a pause of the patrol, Look Around or Stand), every few seconds
/// she plays one extra clip: Howl, Flip, Scratch Ear or Sit. They never play while she walks, or when she notices a toy.
/// Bark, Death, Fall, Swim, Sleep and Rest Pose are NOT used.
/// </summary>
public class CatAnimator : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private CatAI cat;
    [Tooltip("The Animator of the cat MODEL (the child that holds the cat.fbx skeleton), with Cat.controller")]
    [SerializeField] private Animator animator;

    [Header("Animator state names (must match the boxes in the Animator window)")]
    [Tooltip("The part of the state name before the clip name")]
    [SerializeField] private string prefix = "Skinned Mesh 2|";
    [SerializeField] private string idleState = "Idle";
    [SerializeField] private string idleAlertState = "Idle_Alert";
    [SerializeField] private string walkState = "Walk";
    [SerializeField] private string sneakState = "Sneak_Cat";
    [SerializeField] private string runState = "Run_Cat";
    [SerializeField] private string biteState = "Bite";
    [SerializeField] private string sitState = "Sit";
    [SerializeField] private string playBowState = "Play_Bow_Cat";
    [SerializeField] private string fetchState = "Fetch";

    [Header("Extras (random, while she patrols and stands still)")]
    [SerializeField] private bool playExtras = true;
    [SerializeField] private List<string> extraStates = new List<string> { "Howl_Cat", "Flip_Cat", "Scratch_Ear_Cat", "Sit" };
    [Tooltip("Min / Max seconds between two extras")]
    [SerializeField] private Vector2 extraInterval = new Vector2(6f, 14f);
    [Tooltip("Safety: an extra is cut after this long (seconds)")]
    [SerializeField] private float extraMaxSeconds = 5f;

    [Header("Movement")]
    [Tooltip("Below this speed (meters per second) she counts as standing still")]
    [SerializeField] private float stillSpeed = 0.15f;
    [SerializeField] private float speedSmoothing = 10f;
    [SerializeField] private float crossFadeTime = 0.2f;
    [Tooltip("How long the Play Bow lasts before Fetch starts (seconds)")]
    [SerializeField] private float playBowSeconds = 1.2f;

    private Vector3 lastPosition;
    private float smoothedSpeed;

    private string currentState = "";
    private CatAI.CatState lastCatState;
    private float stateStartTime;

    private bool playingExtra;
    private float extraEndTime;
    private float nextExtraTime;

    private void Reset()
    {
        cat = GetComponent<CatAI>();
        animator = GetComponentInChildren<Animator>();
    }

    private void Awake()
    {
        if (cat == null) cat = GetComponent<CatAI>();
        if (animator == null) animator = GetComponentInChildren<Animator>();
        lastPosition = transform.position;
        ScheduleExtra();
    }

    private void Update()
    {
        if (cat == null || animator == null || animator.runtimeAnimatorController == null) return;

        // How fast she really moves (works on every machine)
        float dt = Mathf.Max(Time.deltaTime, 0.0001f);
        float speed = (transform.position - lastPosition).magnitude / dt;
        lastPosition = transform.position;
        smoothedSpeed = Mathf.Lerp(smoothedSpeed, speed, 1f - Mathf.Exp(-speedSmoothing * dt));
        bool moving = smoothedSpeed > stillSpeed;

        CatAI.CatState state = cat.CurrentState;
        if (state != lastCatState)
        {
            lastCatState = state;
            stateStartTime = Time.time;
            playingExtra = false; // a new cat state always cuts an extra
            ScheduleExtra();
        }

        // An extra is playing: let it finish
        if (playingExtra)
        {
            if (!ExtrasAllowed(state, moving) || Time.time >= extraEndTime) playingExtra = false;
            else return;
        }

        // Random extra while she stands still during the patrol
        if (playExtras && ExtrasAllowed(state, moving) && Time.time >= nextExtraTime && extraStates.Count > 0)
        {
            string extra = extraStates[Random.Range(0, extraStates.Count)];
            if (!string.IsNullOrEmpty(extra))
            {
                PlayState(extra, true);
                playingExtra = true;
                extraEndTime = Time.time + ClipSeconds(extra);
                ScheduleExtra();
                return;
            }
        }

        PlayState(WantedState(state, moving), false);
        RestartFinishedLoop();
    }

    // Extras only in the patrol: walking pauses (Patrol and standing still), Look Around, Stand
    private static bool ExtrasAllowed(CatAI.CatState state, bool moving)
    {
        if (state == CatAI.CatState.LookAround || state == CatAI.CatState.Stand) return true;
        return state == CatAI.CatState.Patrol && !moving;
    }

    private string WantedState(CatAI.CatState state, bool moving)
    {
        switch (state)
        {
            case CatAI.CatState.Patrol:       return moving ? walkState : idleState;
            case CatAI.CatState.LookAround:   return idleAlertState;
            case CatAI.CatState.Stand:        return idleState;
            case CatAI.CatState.Sleep:        return sitState;          // no sleep clips: she sits
            case CatAI.CatState.Waking:       return idleState;
            case CatAI.CatState.Investigate:  return moving ? sneakState : idleAlertState;
            case CatAI.CatState.Chase:        return runState;
            case CatAI.CatState.Attack:       return biteState;
            case CatAI.CatState.Recover:      return idleState;
            case CatAI.CatState.Search:       return moving ? walkState : idleAlertState;
            case CatAI.CatState.ChaseBall:    return runState;
            case CatAI.CatState.PlayWithBall: return (Time.time - stateStartTime) < playBowSeconds ? playBowState : fetchState;
            default:                          return idleState;
        }
    }

    private void PlayState(string shortName, bool force)
    {
        if (string.IsNullOrEmpty(shortName)) return;
        string full = prefix + shortName;
        if (!force && full == currentState) return;

        int hash = Animator.StringToHash(full);
        if (!animator.HasState(0, hash))
        {
            // Warn once per missing state
            if (full != currentState) Debug.LogWarning($"CatAnimator: the Animator has no state called '{full}'. Check the state names.", this);
            currentState = full;
            return;
        }

        currentState = full;
        animator.CrossFadeInFixedTime(hash, crossFadeTime, 0, 0f);
    }

    // A clip that is not set to loop stops at its last frame. This starts it again, so Idle / Walk / Run never freeze.
    // (The "Cat: Set Clip Loops" menu makes this unnecessary, but it is a safe backup.)
    private void RestartFinishedLoop()
    {
        if (playingExtra || currentState == prefix + biteState) return;
        if (animator.IsInTransition(0)) return;

        AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(0);
        if (info.normalizedTime >= 1f && !info.loop && info.shortNameHash == Animator.StringToHash(currentState))
            animator.CrossFadeInFixedTime(info.shortNameHash, 0.05f, 0, 0f);
    }

    // How long an extra lasts: the real clip length if the Animator can tell, else the safe limit
    private float ClipSeconds(string shortName)
    {
        if (animator.runtimeAnimatorController != null)
        {
            foreach (AnimationClip clip in animator.runtimeAnimatorController.animationClips)
                if (clip != null && clip.name == prefix + shortName)
                    return Mathf.Clamp(clip.length + crossFadeTime, 0.5f, extraMaxSeconds);
        }
        return extraMaxSeconds;
    }

    private void ScheduleExtra()
    {
        nextExtraTime = Time.time + Random.Range(extraInterval.x, extraInterval.y);
    }
}
