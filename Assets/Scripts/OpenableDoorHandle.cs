using UnityEngine;

/// <summary>
/// Put this on a child object that has a Collider, when the OpenableDoor script is on a PARENT.
/// The click (Left mouse button) only reaches the object that has the collider, so this passes it up to the door.
/// The child needs: Collider (NOT a trigger) and a Layer ticked in the toys' "Interactable Layer".
/// No NetworkObject is needed on the child.
/// </summary>
public class OpenableDoorHandle : MonoBehaviour
{
    // Called by Player.InteractRpc on the SERVER (same message as every other interactable)
    private void OnInteract(Player player)
    {
        OpenableDoor door = GetComponentInParent<OpenableDoor>();
        if (door != null) door.Interact(player);
    }
}
