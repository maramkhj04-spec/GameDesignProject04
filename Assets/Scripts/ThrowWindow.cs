using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// A window the Mother can throw a caught toy out of.
/// Put this on an empty GameObject placed at the window, with two child points:
///   StandPoint : where the Mother stands (must be on the NavMesh, blue arrow facing the window)
///   ThrowPoint : where the toy lands outside (slightly above the outside ground)
/// This script does NOT need NetworkIdentity: the server only reads its positions.
/// </summary>
public class ThrowWindow : MonoBehaviour
{
    [Header("Points")]
    [SerializeField] private Transform standPoint;
    [SerializeField] private Transform throwPoint;

    [Header("State")]
    [Tooltip("Untick to close this window (the Mother will ignore it)")]
    [SerializeField] private bool isAvailable = true;

    [Header("Future: Open Animation (leave empty in the prototype)")]
    [SerializeField] private Animator animator;
    [SerializeField] private string openTrigger = "Open";
    [SerializeField] private UnityEvent onThrow;

    public bool IsAvailable => isAvailable;
    public Vector3 StandPosition => standPoint != null ? standPoint.position : transform.position;
    public Vector3 StandForward => standPoint != null ? standPoint.forward : transform.forward;
    public Vector3 ThrowPosition => throwPoint != null ? throwPoint.position : transform.position + transform.forward * 1.5f;

    public void SetAvailable(bool value)
    {
        isAvailable = value;
    }

    // Called by the Mother (on the server) at the moment of the throw
    public void PlayThrowEffects()
    {
        if (animator != null && !string.IsNullOrEmpty(openTrigger))
            animator.SetTrigger(openTrigger);

        if (onThrow != null)
            onThrow.Invoke();
    }

    private void OnDrawGizmos()
    {
        Vector3 stand = StandPosition;
        Vector3 thrown = ThrowPosition;

        Gizmos.color = Color.green;
        Gizmos.DrawWireSphere(stand, 0.3f);
        Gizmos.DrawLine(stand, stand + StandForward * 0.8f);

        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(thrown, 0.3f);

        Gizmos.color = Color.white;
        Gizmos.DrawLine(stand, thrown);
    }
}