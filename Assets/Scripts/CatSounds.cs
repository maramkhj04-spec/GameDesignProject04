using UnityEngine;

/// <summary>
/// The Cat's footsteps and idle meows (the alert and attack sounds are in CatAI). It is added to the Cat by itself
/// (CatAI does it). It works on every machine.
///   cat_footstep : while she walks, sneaks or runs (variants _1, _2... allowed). Faster = quicker steps.
///   cat_meow     : now and then while she patrols, stands or looks around (variants _1, _2, _3... allowed)
/// </summary>
public class CatSounds : MonoBehaviour
{
    [SerializeField] private float stepLength = 2.2f;
    [SerializeField] private float stillSpeed = 0.15f;
    [SerializeField] private float footstepVolume = 0.6f;
    [Tooltip("Min / Max seconds between two idle meows")]
    [SerializeField] private Vector2 meowInterval = new Vector2(12f, 28f);

    private CatAI cat;
    private Vector3 lastPos;
    private float stepDistance;
    private float nextMeow;

    private void Awake()
    {
        cat = GetComponent<CatAI>();
        lastPos = transform.position;
        nextMeow = Time.time + Random.Range(meowInterval.x, meowInterval.y);
    }

    private void Update()
    {
        if (cat == null) return;

        Vector3 d = transform.position - lastPos;
        d.y = 0f;
        lastPos = transform.position;
        float speed = d.magnitude / Mathf.Max(Time.deltaTime, 0.0001f);

        bool busy = cat.CurrentState == CatAI.CatState.Attack || cat.CurrentState == CatAI.CatState.PlayWithBall;
        if (speed > stillSpeed && speed < 15f && !busy)
        {
            stepDistance += d.magnitude;
            if (stepDistance >= stepLength)
            {
                stepDistance = 0f;
                SoundBank.PlayAt("cat_footstep", transform.position, footstepVolume);
            }
        }

        CatAI.CatState s = cat.CurrentState;
        bool calm = s == CatAI.CatState.Patrol || s == CatAI.CatState.Stand || s == CatAI.CatState.LookAround;
        if (Time.time >= nextMeow)
        {
            nextMeow = Time.time + Random.Range(meowInterval.x, meowInterval.y);
            if (calm) SoundBank.PlayAt("cat_meow", transform.position);
        }
    }
}
