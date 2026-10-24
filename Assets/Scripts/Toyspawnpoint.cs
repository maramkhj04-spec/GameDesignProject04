using UnityEngine;

/// <summary>
/// Put this on an empty GameObject where a toy should appear.
/// Slot: 0 = Giraffe, 1 = Fairy, 2 = Robot, 3 = Bunny (same order as the Toy Prefabs list in ToySpawner).
/// </summary>
public class ToySpawnPoint : MonoBehaviour
{
    public int slot;

    private void OnDrawGizmos()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, 0.3f);
        Gizmos.DrawLine(transform.position, transform.position + transform.forward * 0.8f);
    }
}