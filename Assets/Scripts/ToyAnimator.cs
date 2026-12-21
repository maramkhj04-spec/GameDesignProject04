using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Drives the Animator of a toy (Bunny, Fairy, Giraffe...). Put it on the toy ROOT (next to Player).
/// It works on every machine, because it only reads synced things: the position and the Player state.
///
/// It plays the states of the toy's CONTROLLER by name (CrossFade). No parameters, no transitions.
/// It finds the state names by KEYWORDS in the clip names, so the same script works for every toy.
/// If a toy has no clip for something, it falls back (no Carry Walk clip: it uses Walk).
///
///   Caught                      : "caught", "catch"
///   Playing dead / Spectator    : "spectator", "playdead", "dying", "knockeddown"
///   Flying (Fairy)              : "carryfly" (when carrying), "fly"
///   In the air                  : "jump"
///   Carrying, walking / still   : "carry_walk", "carrywalk", "carry" / "carryidle"
///   Walking / Sprinting         : "walk", "run"  (a "Start..." walk clip plays once and holds its last frame)
///   Standing                    : "idle", "idel"
/// Clips with "lobby" / "looby" in the name are never used in the game. Clips with "OnGiraffe" are never picked by keyword.
/// It drives layer 0 (Base Layer) only. Other layers (the Robot's Arm / Fingers) belong to other scripts.
/// </summary>
public class ToyAnimator : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Player player;
    [Tooltip("The Animator of the toy MODEL (the child that holds the skeleton), with the game controller")]
    [SerializeField] private Animator animator;

    [Header("Keywords (lower case, first match wins)")]
    [SerializeField] private string[] idleKeys = { "idle", "idel" };
    [SerializeField] private string[] walkKeys = { "walk", "run" };
    // Used only when the toy has no walk / run clip (the Bunny walks with its "Waking" clip)
    private static readonly string[] fallbackWalkKeys = { "waking" };
    [SerializeField] private string[] jumpKeys = { "jump" };
    [SerializeField] private string[] carryIdleKeys = { "carryidle", "carry_idle" };
    [SerializeField] private string[] carryWalkKeys = { "carry_walk", "carrywalk", "carry" };
    [SerializeField] private string[] flyKeys = { "fly" };
    [SerializeField] private string[] carryFlyKeys = { "carryfly" };
    [SerializeField] private string[] deadKeys = { "playdead", "dying", "knockeddown" };
    [SerializeField] private string[] spectatorKeys = { "spectator" };
    [SerializeField] private string[] caughtKeys = { "caught", "catch" };

    [Header("Movement")]
    [Tooltip("Below this speed (meters per second) the toy counts as standing still")]
    [SerializeField] private float stillSpeed = 0.15f;
    [SerializeField] private float speedSmoothing = 10f;
    [SerializeField] private float crossFadeTime = 0.15f;

    [Header("Footsteps")]
    [Tooltip("Meters between two footsteps")]
    [SerializeField] private float stepLength = 0.9f;
    [SerializeField] private float footstepVolume = 0.7f;
    [Tooltip("The Giraffe's steps are this many times farther apart (2 = half as many footsteps)")]
    [SerializeField] private float giraffeStepMultiplier = 2f;
    [Tooltip("The other toys' steps (Bunny, Fairy, Robot) are this many times farther apart (2 = half as many footsteps)")]
    [SerializeField] private float otherToysStepMultiplier = 2f;

    [Tooltip("The Fairy plays only the first part of the footstep clip (seconds). 0 = the whole clip")]
    [SerializeField] private float fairyFootstepSeconds = 0.3f;
    [Tooltip("The Robot has wheels: instead of footsteps its sound plays once every this many seconds while it moves")]
    [SerializeField] private float robotSoundInterval = 4f;

    private float robotSoundTimer;
    private float stepDistance;
    private Vector3 lastPosition;
    private float smoothedSpeed;
    private string currentState = "";
    private readonly List<string> clipNames = new List<string>();
    private bool built;

    private void Reset()
    {
        player = GetComponent<Player>();
        animator = GetComponentInChildren<Animator>();
    }

    private void Awake()
    {
        if (player == null) player = GetComponent<Player>();
        if (animator == null) animator = GetComponentInChildren<Animator>();
        lastPosition = transform.position;
    }

    private void BuildClipList()
    {
        built = true;
        clipNames.Clear();
        if (animator == null || animator.runtimeAnimatorController == null) return;
        foreach (AnimationClip clip in animator.runtimeAnimatorController.animationClips)
        {
            if (clip == null) continue;
            string lower = clip.name.ToLowerInvariant();
            if (lower.Contains("lobby") || lower.Contains("looby")) continue;
            if (!clipNames.Contains(clip.name)) clipNames.Add(clip.name);
        }
    }

    // First clip name that contains one of the keywords (keywords are checked in order)
    private string Find(string[] keys)
    {
        foreach (string key in keys)
            foreach (string clip in clipNames)
            {
                string lower = clip.ToLowerInvariant();
                if (!lower.Contains(key)) continue;
                // "Carry" clips only for carry keys (Carry_Walk is not the normal walk)
                if (lower.Contains("carry") && !key.Contains("carry")) continue;
                // transition clips are never picked by keyword
                if (lower.Contains("flytoplaydead") || lower.Contains("startfly")) continue;
                // >>> CHANGED (Robot): "Robot_JumpOnGiraffe" is not the normal jump
                if (lower.Contains("ongiraffe")) continue;
                return clip;
            }
        return null;
    }

    private void Update()
    {
        if (player == null || animator == null || animator.runtimeAnimatorController == null) return;
        if (!built) BuildClipList();

        float dt = Mathf.Max(Time.deltaTime, 0.0001f);
        Vector3 delta = transform.position - lastPosition;
        delta.y = 0f;
        lastPosition = transform.position;
        smoothedSpeed = Mathf.Lerp(smoothedSpeed, delta.magnitude / dt, 1f - Mathf.Exp(-speedSmoothing * dt));
        bool moving = smoothedSpeed > stillSpeed;

        UpdateFootsteps(moving, delta.magnitude);

        Play(Wanted(moving));
        RestartFinishedLoop();
    }

    // A footstep every "Step Length" meters on the ground. The clip of the Player slot wins, else toy_footstep(_1, _2...)
    // The Robot (wheels) plays its sound once every "Robot Sound Interval" seconds instead. The Fairy plays only a cut of the clip.
    private void UpdateFootsteps(bool moving, float movedThisFrame)
    {
        bool robot = player.CharacterType == Player.ToyCharacterType.Robot;
        if (robot) robotSoundTimer -= Time.deltaTime;

        if (!moving || player.IsFlying() || player.IsPlayingDead() || player.IsCaught() || player.IsCarried()
            || player.IsDeadSpectator() || !player.IsGrounded())
        {
            stepDistance = 0f;
            return;
        }

        if (robot)
        {
            if (robotSoundTimer > 0f) return;
            robotSoundTimer = robotSoundInterval;
            AudioClip rollClip = FootstepClip();
            if (rollClip != null) player.PlaySFX(rollClip);
            return;
        }

        stepDistance += movedThisFrame;
        float length = stepLength * (player.CharacterType == Player.ToyCharacterType.Giraffe ? giraffeStepMultiplier : otherToysStepMultiplier);
        if (stepDistance < length) return;
        stepDistance = 0f;

        AudioClip clip = FootstepClip();
        if (clip == null) return;

        if (player.CharacterType == Player.ToyCharacterType.Fairy) player.PlaySFXCut(clip, fairyFootstepSeconds);
        else player.PlaySFX(clip);
    }

    // Inspector clip first, then the toy's own file (toy_footstep_giraffe...), then toy_footstep
    private AudioClip FootstepClip()
    {
        AudioClip clip = player.FootstepSfx;
        if (clip == null) clip = SoundBank.GetRandom("toy_footstep_" + player.CharacterType.ToString().ToLowerInvariant());
        if (clip == null) clip = SoundBank.GetRandom("toy_footstep");
        return clip;
    }

    private string Wanted(bool moving)
    {
        if (player.IsCaught()) return Find(caughtKeys) ?? Find(idleKeys);
        if (player.IsDeadSpectator()) return Find(spectatorKeys) ?? Find(deadKeys) ?? Find(idleKeys);
        if (player.IsPlayingDead()) return Find(deadKeys) ?? Find(idleKeys);

        bool carrying = player.IsCarrying();

        if (player.IsFlying())
            return (carrying ? Find(carryFlyKeys) : null) ?? Find(flyKeys) ?? Find(idleKeys);

        if (!player.IsGrounded()) return Find(jumpKeys) ?? Find(idleKeys);

        if (carrying)
        {
            string carryClip = moving ? Find(carryWalkKeys) : Find(carryIdleKeys);
            if (carryClip != null) return carryClip;
        }

        return moving ? (WalkClip() ?? Find(idleKeys)) : Find(idleKeys);
    }

    private string WalkClip()
    {
        return Find(walkKeys) ?? Find(fallbackWalkKeys);
    }

    private void Play(string clipName)
    {
        if (string.IsNullOrEmpty(clipName) || clipName == currentState) return;
        int hash = Animator.StringToHash(clipName);
        currentState = clipName;
        if (!animator.HasState(0, hash))
        {
            Debug.LogWarning($"ToyAnimator ({name}): the Animator has no state called '{clipName}'. The state name must match the clip name.", this);
            return;
        }
        animator.CrossFadeInFixedTime(hash, crossFadeTime, 0, 0f);
    }

    // A clip that is not set to loop stops on its last frame. This starts it again (safe backup)
    private void RestartFinishedLoop()
    {
        if (animator.IsInTransition(0)) return;
        AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(0);
        bool isLoopWanted = currentState == Find(idleKeys) || currentState == WalkClip() || currentState == Find(carryIdleKeys) || currentState == Find(carryWalkKeys);
        // >>> CHANGED (Robot): a "Start..." clip (Robot_Start_walking_Baked) plays once and holds its last frame
        if (currentState.ToLowerInvariant().Contains("start")) isLoopWanted = false;
        if (isLoopWanted && info.normalizedTime >= 1f && !info.loop && info.shortNameHash == Animator.StringToHash(currentState))
            animator.CrossFadeInFixedTime(info.shortNameHash, 0.05f, 0, 0f);
    }
}
