using UnityEngine;

/// <summary>
/// The Mother's sounds. It is added to the Mother by itself (MotherAI does it). It works on every machine,
/// because it reads the synced Mother state and her real movement.
///   mother_footstep : while she walks (variants _1, _2... allowed)
///   mother_alert    : she saw a toy that is not playing dead
///   mother_pickup   : she bends down and picks the toy up
///   mother_throw    : she throws the toy out of the window
/// </summary>
public class MotherSounds : MonoBehaviour
{
    [SerializeField] private float stepLength = 0.9f;   // meters between two footsteps
    [SerializeField] private float stillSpeed = 0.2f;
    [SerializeField] private float footstepVolume = 0.8f;

    private MotherAI mother;
    private Vector3 lastPos;
    private float stepDistance;
    private MotherAI.MotherState lastState;

    private void Awake()
    {
        mother = GetComponent<MotherAI>();
        lastPos = transform.position;
        if (mother != null) lastState = mother.CurrentState;
    }

    private void Update()
    {
        if (mother == null) return;

        // Footsteps: by the distance she really walked
        Vector3 d = transform.position - lastPos;
        d.y = 0f;
        lastPos = transform.position;
        float speed = d.magnitude / Mathf.Max(Time.deltaTime, 0.0001f);
        if (speed > stillSpeed && speed < 12f)
        {
            stepDistance += d.magnitude;
            if (stepDistance >= stepLength)
            {
                stepDistance = 0f;
                SoundBank.PlayAt("mother_footstep", transform.position, footstepVolume);
            }
        }

        // State changes
        MotherAI.MotherState now = mother.CurrentState;
        if (now != lastState)
        {
            switch (now)
            {
                case MotherAI.MotherState.Alerted:   SoundBank.PlayAt("mother_alert", transform.position); break;
                case MotherAI.MotherState.PickingUp: SoundBank.PlayAt("mother_pickup", transform.position); break;
                case MotherAI.MotherState.Throwing:  SoundBank.PlayAt("mother_throw", transform.position); break;
            }
            lastState = now;
        }
    }
}
