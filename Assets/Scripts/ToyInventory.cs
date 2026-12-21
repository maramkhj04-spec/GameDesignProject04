using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// The toy's BAG. It holds the SMALL items (the ones with StorableItem): the reviving materials and the hamster food.
/// Everything else is carried with E as before (CarryableItem).
///
///   E near a small item                  : it goes into the bag (CarryController asks this script)
///   E near a fallen teammate             : gives him the material from the bag (ReviveStation)
///   E near a place that wants the item   : gives it there (DeliveryZone: the hamster cage...)
///   G                                    : drops the last item of the bag in front of you (you can pick it up again)
///
/// The day starts again: the bag is emptied and the items go back to where they were.
///
/// Goes on EVERY toy prefab (next to CarryController).
/// Everything that changes is done by the SERVER. The list of the items in the bag is synced to everybody.
/// </summary>
public class ToyInventory : ToyAbility
{
    [Header("Bag")]
    [Tooltip("How many items the bag holds in total")]
    [Min(1)]
    [SerializeField] private int capacity = 3;
    [Tooltip("How close the toy must be to a fallen teammate or to a place (the hamster cage) to give the item with E")]
    [SerializeField] private float giveRange = 2.5f;
    [Tooltip("Seconds between two gives (the place needs a moment to take each item). Do not make it smaller than 0.5")]
    [SerializeField] private float giveCooldown = 0.5f;

    [Header("Drop (G key)")]
    [SerializeField] private bool allowDrop = true;
    [Tooltip("The dropped item appears this far in front of the toy")]
    [SerializeField] private float dropDistance = 0.9f;

    [Header("On screen")]
    [SerializeField] private bool showBag = true;

    // The items in the bag (the NetworkObject ids of the items, the server writes)
    private NetworkList<ulong> storedIds;

    // Server
    private float nextGiveTime;

    // Owner: what E would do right now (refreshed a few times per second)
    private float refreshTimer;
    private StorableItem nearStorable;
    private float nearStorableDistance;
    private TaskItem giveItem;
    private string giveLabel;

    private GUIStyle style;

    public int Count => storedIds != null ? storedIds.Count : 0;
    public int Capacity => capacity;
    public bool IsFull => Count >= capacity;
    public bool HasGiveTarget => giveItem != null;
    public string GiveLabel => giveLabel;

    private void Awake()
    {
        storedIds = new NetworkList<ulong>();
    }

    public override void OnNetworkDespawn()
    {
        // The toy leaves: what it carries in the bag goes back to the room
        if (IsServer && storedIds != null)
        {
            for (int i = 0; i < storedIds.Count; i++)
            {
                TaskItem item = GetStored(i);
                if (item != null && item.IsSpawned) item.ServerResetToStart();
            }
            storedIds.Clear();
        }

        base.OnNetworkDespawn();
    }

    #region Helpers (every machine)

    private TaskItem GetStored(int index)
    {
        NetworkObject obj = Toy.Resolve(storedIds[index]);
        return obj != null ? obj.GetComponent<TaskItem>() : null;
    }

    private static string LabelOf(TaskItem item)
    {
        StorableItem storable = item.GetComponent<StorableItem>();
        return storable != null ? storable.DisplayName : item.ItemId;
    }

    private bool BusyServerSide()
    {
        return Toy.IsPlayingDead() || Toy.IsCaught() || Toy.IsFrozenOutside || Toy.IsDeadSpectator();
    }

    // The fallen teammate or the place that wants an item of the bag (null if none is close)
    private bool FindGiveTarget(out TaskItem item, out ReviveStation station, out DeliveryZone zone, out string label)
    {
        item = null;
        station = null;
        zone = null;
        label = null;

        if (storedIds == null || storedIds.Count == 0) return false;

        // 1. A fallen teammate that needs this material
        foreach (ReviveStation rs in FindObjectsByType<ReviveStation>(FindObjectsSortMode.None))
        {
            if (rs == null || rs.gameObject == gameObject) continue;
            if (Vector3.Distance(rs.transform.position, transform.position) > giveRange) continue;

            for (int i = 0; i < storedIds.Count; i++)
            {
                TaskItem candidate = GetStored(i);
                if (candidate == null || !rs.WantsStored(candidate)) continue;

                Player dead = rs.GetComponent<Player>();
                string who = dead != null ? dead.CharacterType.ToString() : "teammate";
                item = candidate;
                station = rs;
                label = $"[E] Give {LabelOf(candidate)} to the {who}   ({rs.Pieces}/{rs.PiecesRequired})";
                return true;
            }
        }

        // 2. A place that takes it (the hamster cage...)
        foreach (DeliveryZone z in DeliveryZone.All)
        {
            if (z == null || z.DistanceFrom(transform.position) > giveRange) continue;

            for (int i = 0; i < storedIds.Count; i++)
            {
                TaskItem candidate = GetStored(i);
                if (candidate == null || !z.WantsStored(candidate)) continue;

                item = candidate;
                zone = z;
                label = $"[E] Give {LabelOf(candidate)} here";
                return true;
            }
        }

        return false;
    }

    #endregion

    #region Owner: what E can do (CarryController asks these)

    /// <summary>The small item close enough to put in the bag (and how far it is).</summary>
    public bool TryGetStorable(out StorableItem item, out float distance)
    {
        item = nearStorable;
        distance = nearStorableDistance;
        return item != null && item.CanBeStored;
    }

    public void RequestStore(StorableItem item)
    {
        if (item == null || IsFull) return;

        NetworkObject obj = item.GetComponent<NetworkObject>();
        if (obj != null) StoreRpc(obj.NetworkObjectId);
    }

    public void RequestGive()
    {
        GiveRpc();
    }

    private void Update()
    {
        if (!IsSpawned || !IsOwner) return;

        if (!Toy.CanAct)
        {
            nearStorable = null;
            giveItem = null;
            return;
        }

        // G: drop the last item
        if (allowDrop && storedIds.Count > 0 && Keyboard.current != null && Keyboard.current.gKey.wasPressedThisFrame)
            DropRpc();

        refreshTimer -= Time.deltaTime;
        if (refreshTimer > 0f) return;
        refreshTimer = 0.2f;

        RefreshTargets();
    }

    private void RefreshTargets()
    {
        // A small item that is close
        nearStorable = null;
        nearStorableDistance = float.MaxValue;

        foreach (StorableItem s in StorableItem.All)
        {
            if (s == null || !s.CanBeStored) continue;
            if (!s.Carryable.IsInReach(transform.position, s.PickupRange)) continue;

            float d = s.Carryable.FlatDistanceTo(transform.position);
            if (d < nearStorableDistance)
            {
                nearStorable = s;
                nearStorableDistance = d;
            }
        }

        // A place or a teammate that wants something from the bag
        if (FindGiveTarget(out TaskItem item, out ReviveStation station, out DeliveryZone zone, out string label))
        {
            giveItem = item;
            giveLabel = label;
        }
        else
        {
            giveItem = null;
            giveLabel = null;
        }
    }

    #endregion

    #region Server

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void StoreRpc(ulong itemNetId)
    {
        if (BusyServerSide() || storedIds.Count >= capacity) return;

        NetworkObject obj = Toy.Resolve(itemNetId);
        StorableItem storable = obj != null ? obj.GetComponent<StorableItem>() : null;
        if (storable == null || !storable.CanBeStored) return;

        // A bit of extra distance because of the network delay
        if (!storable.Carryable.IsInReach(transform.position, storable.PickupRange * 1.5f)) return;

        storable.Task.ServerHide(); // it disappears from the room
        storedIds.Add(itemNetId);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void GiveRpc()
    {
        if (Time.time < nextGiveTime || BusyServerSide()) return;
        if (!FindGiveTarget(out TaskItem item, out ReviveStation station, out DeliveryZone zone, out string label)) return;

        ulong id = item.NetworkObjectId;
        bool given = station != null ? station.ServerGive(item) : zone.ServerInsert(item);
        if (!given) return;

        RemoveStored(id);
        nextGiveTime = Time.time + giveCooldown;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void DropRpc()
    {
        if (!allowDrop || BusyServerSide() || storedIds.Count == 0) return;

        int last = storedIds.Count - 1;
        TaskItem item = GetStored(last);
        storedIds.RemoveAt(last);
        if (item == null) return;

        Vector3 forward = transform.forward;
        forward.y = 0f;
        forward = forward.sqrMagnitude < 0.001f ? Vector3.forward : forward.normalized;

        item.ServerRestoreAt(transform.position + forward * dropDistance + Vector3.up * 0.3f);
    }

    private void RemoveStored(ulong id)
    {
        for (int i = 0; i < storedIds.Count; i++)
        {
            if (storedIds[i] != id) continue;
            storedIds.RemoveAt(i);
            return;
        }
    }

    /// <summary>
    /// SERVER. The day starts again (ToyRespawn calls it by itself): the bag is emptied, the items go back to their place.
    /// </summary>
    public void ServerResetForNewDay()
    {
        if (!IsServer || storedIds == null) return;

        for (int i = 0; i < storedIds.Count; i++)
        {
            TaskItem item = GetStored(i);
            if (item != null && item.IsSpawned) item.ServerResetToStart();
        }
        storedIds.Clear();
    }

    #endregion

    #region On screen (only for the owner)

    private void OnGUI()
    {
        if (ToyUIState.CanvasHud) return; // the Canvas HUD is on
        if (!showBag || !IsSpawned || !IsOwner) return;
        if (Event.current.type != EventType.Repaint) return;
        if (storedIds.Count == 0 || Toy.IsDeadSpectator()) return;

        // "cotton x2, hamster food x1"
        Dictionary<string, int> groups = new Dictionary<string, int>();
        for (int i = 0; i < storedIds.Count; i++)
        {
            TaskItem item = GetStored(i);
            if (item == null) continue;

            string label = LabelOf(item);
            groups[label] = groups.TryGetValue(label, out int n) ? n + 1 : 1;
        }

        List<string> parts = new List<string>();
        foreach (KeyValuePair<string, int> pair in groups) parts.Add($"{pair.Key} x{pair.Value}");

        string text = $"Bag {storedIds.Count}/{capacity}:  {string.Join(",  ", parts)}";
        if (allowDrop) text += "     [G] Drop";

        GUI.matrix = Matrix4x4.identity;

        if (style == null)
        {
            style = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
        }

        Rect r = new Rect(24f, Screen.height - 70f, 900f, 36f);
        style.normal.textColor = Color.black; // shadow
        GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, style);
        style.normal.textColor = new Color(1f, 0.95f, 0.7f);
        GUI.Label(r, text, style);
    }

    #endregion
}
