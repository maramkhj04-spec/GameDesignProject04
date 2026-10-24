using Unity.Netcode;
using UnityEngine;

/// <summary>
/// An object the toys can knock over to make a NOISE (a plate, a cup...). Nothing breaks.
///
///   Left mouse button (the normal Interact) on it, from close: it is pushed away from the toy and falls.
///   When it hits something hard enough (the floor), it makes a noise: the Mother comes to see what happened
///   (MotherAI.BroadcastAttentionNoise) and the Cat hears it too (CatAI.BroadcastNoise).
///   A toy that only touches it does not count: only the fall of the object makes the noise.
///
/// Setup:
///   NetworkObject
///   NetworkTransform   (Authority Mode = Server, sync Position + Rotation)
///   NetworkRigidbody
///   Rigidbody          (Use Gravity ON)
///   Collider           (NOT a trigger, on the SAME object as this script)
///   KnockableProp (this script)
///   Layer = one of the layers ticked in the toys' "Interactable Layer" (Player component)
/// Keep it at the root of the scene. Put it on a table or a shelf, and the floor needs a Collider.
///
/// The SERVER moves it and makes the noise.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class KnockableProp : NetworkBehaviour
{
    [Header("Kick (Left mouse button)")]
    [Tooltip("The toy must be this close to push it (checked on the server)")]
    [SerializeField] private float kickRange = 3f;
    [Tooltip("How fast it is pushed away from the toy")]
    [SerializeField] private float kickSpeed = 4f;
    [Tooltip("A little push upwards so it leaves the table")]
    [SerializeField] private float kickUpSpeed = 1.5f;

    [Header("Noise")]
    [Tooltip("It makes a noise only if it hits something at least this fast")]
    [SerializeField] private float minImpactSpeed = 2f;
    [Tooltip("Who hears it: the Mother (same floor) and the Cat within this distance")]
    [SerializeField] private float noiseRadius = 20f;
    [Tooltip("After a noise, a new one is ignored for this long (the object bounces a few times)")]
    [SerializeField] private float noiseCooldown = 2f;

    [Header("Sound (optional)")]
    [SerializeField] private AudioClip impactClip;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;

    private Rigidbody rb;
    private Vector3 startPosition;
    private Quaternion startRotation;
    private float nextNoiseTime;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        startPosition = transform.position;
        startRotation = transform.rotation;
    }

    private static bool IsToyBusy(Player p)
    {
        return p.IsPlayingDead() || p.IsCaught() || p.IsCarried() || p.IsDeadSpectator();
    }

    // Called by Player.InteractRpc on the SERVER when a toy clicks on this object (left mouse button)
    private void OnInteract(Player player)
    {
        if (!IsServer || !IsSpawned || player == null) return;
        if (IsToyBusy(player)) return;
        if (rb.isKinematic) return;
        if (Vector3.Distance(player.transform.position, transform.position) > kickRange) return;

        // Away from the toy (flat), a bit upwards
        Vector3 away = transform.position - player.transform.position;
        away.y = 0f;
        away = away.sqrMagnitude < 0.001f ? player.transform.forward : away.normalized;

        rb.AddForce(away * kickSpeed + Vector3.up * kickUpSpeed, ForceMode.VelocityChange);
        rb.AddTorque(Random.insideUnitSphere * 2f, ForceMode.VelocityChange);

        Debug.Log($"KnockableProp '{name}': pushed by the {player.CharacterType}");
    }

    // Server only: the object hit something
    private void OnCollisionEnter(Collision collision)
    {
        if (!IsServer || !IsSpawned) return;
        if (Time.time < nextNoiseTime) return;

        // A toy touching it is not a noise. Only the object hitting the floor / table is
        if (collision.collider.GetComponentInParent<Player>() != null) return;

        float impact = collision.relativeVelocity.magnitude;
        if (impact < minImpactSpeed) return;

        nextNoiseTime = Time.time + noiseCooldown;
        Vector3 position = transform.position;

        Debug.Log($"KnockableProp '{name}': NOISE at {position} (impact {impact:0.0}, radius {noiseRadius})");

        CatAI.BroadcastNoise(position, noiseRadius);
        MotherAI.BroadcastAttentionNoise(position, noiseRadius);
        ImpactRpc(position);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ImpactRpc(Vector3 position)
    {
        if (impactClip != null) AudioSource.PlayClipAtPoint(impactClip, position, volume);
    }

    /// <summary>SERVER. Back to the starting place (when the day starts again).</summary>
    public void ServerResetToStart()
    {
        if (!IsServer) return;

        rb.isKinematic = false;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        transform.SetPositionAndRotation(startPosition, startRotation);
        nextNoiseTime = 0f;
    }

    // The kick range in the Scene view (orange) when the object is selected
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.5f, 0f);
        Gizmos.DrawWireSphere(transform.position, kickRange);
    }
}