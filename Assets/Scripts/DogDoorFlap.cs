using System.Collections;
using UnityEngine;

/// <summary>
/// Swings the small (dog) door open and closes it again.
/// Put it on any object, drag the door flap into "Flap", and call Open() from FrontDoor -> On Door Opened.
/// It runs on every machine because FrontDoor's On Door Opened event runs on every machine.
/// </summary>
public class DogDoorFlap : MonoBehaviour
{
    [SerializeField] private Transform flap;
    [Tooltip("Local axis the flap turns around (the hinge). Try (1,0,0) for a flap hinged at the top")]
    [SerializeField] private Vector3 hingeAxis = new Vector3(1f, 0f, 0f);
    [SerializeField] private float openAngle = 70f;
    [SerializeField] private float openTime = 0.25f;
    [Tooltip("How long it stays open")]
    [SerializeField] private float stayOpenTime = 8f;

    private Quaternion closedRotation;
    private Coroutine running;
    private float closeAtTime;

    private void Awake()
    {
        if (flap == null) flap = transform;
        closedRotation = flap.localRotation;
    }

    public void Open()
    {
        // Opened again while it is still open: it only stays open longer (it does not close and open again)
        closeAtTime = Time.time + stayOpenTime;
        if (running == null) running = StartCoroutine(OpenRoutine());
    }

    private IEnumerator OpenRoutine()
    {
        Quaternion openRotation = closedRotation * Quaternion.AngleAxis(openAngle, hingeAxis.normalized);
        yield return Turn(flap.localRotation, openRotation, openTime);
        while (Time.time < closeAtTime) yield return null;
        yield return Turn(openRotation, closedRotation, openTime);
        running = null;
    }

    private IEnumerator Turn(Quaternion from, Quaternion to, float time)
    {
        float t = 0f;
        while (t < time)
        {
            t += Time.deltaTime;
            flap.localRotation = Quaternion.Slerp(from, to, Mathf.Clamp01(t / Mathf.Max(time, 0.01f)));
            yield return null;
        }
        flap.localRotation = to;
    }
}