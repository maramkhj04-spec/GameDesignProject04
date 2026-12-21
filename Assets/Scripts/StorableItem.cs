using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Marks a SMALL task item that goes into the toy's BAG (ToyInventory) instead of being carried:
/// the reviving materials (plastic, cotton, screws, wood) and the hamster food.
///
///   E near it : the item goes into the bag (it disappears from the room).
///   Items that do NOT have this script are carried as before (CarryableItem).
///
/// Setup (on the same object as CarryableItem and TaskItem):
///   Add this script. The Item Id is still the one in TaskItem (cotton, hamsterfood...).
///   Display Name is only the text on the screen ("Cotton"). Empty = the Item Id.
/// </summary>
[RequireComponent(typeof(TaskItem))]
[RequireComponent(typeof(CarryableItem))]
public class StorableItem : MonoBehaviour
{
    public static readonly List<StorableItem> All = new List<StorableItem>();

    [Tooltip("The name shown on the screen. Empty = the Item Id of the TaskItem")]
    [SerializeField] private string displayName = "";
    [Tooltip("How close a toy must be (measured from the edge of the item) to put it in the bag")]
    [SerializeField] private float pickupRange = 2f;

    private TaskItem taskItem;
    private CarryableItem carryable;

    public TaskItem Task => taskItem;
    public CarryableItem Carryable => carryable;
    public float PickupRange => pickupRange;

    public string DisplayName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(displayName)) return displayName.Trim();
            return taskItem != null ? taskItem.ItemId : name;
        }
    }

    // Not in the bag of somebody, not delivered, and spawned
    public bool CanBeStored => taskItem != null && taskItem.IsSpawned && !taskItem.IsDelivered;

    private void Awake()
    {
        taskItem = GetComponent<TaskItem>();
        carryable = GetComponent<CarryableItem>();
    }

    private void OnEnable()
    {
        if (!All.Contains(this)) All.Add(this);
    }

    private void OnDisable()
    {
        All.Remove(this);
    }
}
