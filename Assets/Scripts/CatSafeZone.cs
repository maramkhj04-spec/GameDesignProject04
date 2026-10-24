using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A safe area for the toys, for example the girl's room: the Cat does not see, hear or attack a toy inside it,
/// and she ignores the noises made inside.
///
/// Setup: an empty GameObject with a BoxCollider that covers the whole room (floor to ceiling) + this script.
/// The collider is made a trigger by itself. Keep the Layer on Default (NOT the Interactable layer).
/// No NetworkObject needed.
///
/// Note: this does not stop the Cat from walking in. Block the doorway with a NavMesh Modifier Volume
/// (Not Walkable) and keep her Patrol Points in the corridor.
/// </summary>
[RequireComponent(typeof(Collider))]
public class CatSafeZone : MonoBehaviour
{
    public static readonly List<CatSafeZone> All = new List<CatSafeZone>();

    private Collider area;

    private void Awake()
    {
        area = GetComponent<Collider>();
        area.isTrigger = true;
    }

    private void OnEnable()
    {
        if (!All.Contains(this)) All.Add(this);
    }

    private void OnDisable()
    {
        All.Remove(this);
    }

    private bool Inside(Vector3 position)
    {
        if (area == null || !area.enabled) return false;

        Vector3 closest = area.ClosestPoint(position); // the point itself when it is inside
        return (closest - position).sqrMagnitude < 0.0001f;
    }

    /// <summary>True if the position is inside any safe zone.</summary>
    public static bool Contains(Vector3 position)
    {
        for (int i = 0; i < All.Count; i++)
            if (All[i] != null && All[i].Inside(position)) return true;
        return false;
    }

    // The area in the Scene view (blue)
    private void OnDrawGizmos()
    {
        BoxCollider b = GetComponent<BoxCollider>();
        if (b == null) return;

        Matrix4x4 old = Gizmos.matrix;
        Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, transform.lossyScale);
        Gizmos.color = new Color(0.3f, 0.6f, 1f, 0.9f);
        Gizmos.DrawWireCube(b.center, b.size);
        Gizmos.matrix = old;
    }
}