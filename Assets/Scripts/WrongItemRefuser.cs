using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Goes on the SAME object as a DeliveryZone. The DeliveryZone takes the RIGHT item; this script refuses the WRONG ones:
/// a wrong item that is put down inside the zone goes back to where it started, a message shows, and (optional) a noise
/// is made that the Mother and the Cat can hear.
///
/// It works like the wrong food of the hamster cage, but for any item. Day 3 uses it for the decoy magazines:
///   DeliveryZone    : Accepted Item Id = magazine
///   WrongItemRefuser: Wrong Item Ids   = decoymagazine
///
/// Setup: on the object of the DeliveryZone (it uses its BoxCollider):
///   NetworkObject, BoxCollider, DeliveryZone, WrongItemRefuser (this script)
/// The wrong items must be task items (TaskItem with that Item Id) next to a CarryableItem.
/// </summary>
[RequireComponent(typeof(BoxCollider))]
public class WrongItemRefuser : NetworkBehaviour
{
    [Header("What it refuses")]
    [Tooltip("The Item Ids that are refused, separated by commas. Example: decoymagazine")]
    [SerializeField] private string wrongItemIds = "decoymagazine";

    [Header("Feedback")]
    [SerializeField] private string refuseMessage = "That is not the right one!";
    [Tooltip("Mom and the Cat hear the refusal within this distance. 0 = silent")]
    [SerializeField] private float noiseRadius = 0f;
    [SerializeField] private AudioClip refuseClip;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;

    private BoxCollider box;
    private readonly List<string> wrongIds = new List<string>();
    private float checkTimer;

    private void Awake()
    {
        box = GetComponent<BoxCollider>();

        wrongIds.Clear();
        foreach (string id in (wrongItemIds ?? "").Split(','))
        {
            string trimmed = id.Trim();
            if (trimmed.Length > 0) wrongIds.Add(trimmed);
        }
    }

    private bool IsWrong(string itemId)
    {
        foreach (string wrong in wrongIds)
            if (string.Equals(itemId, wrong, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned || wrongIds.Count == 0) return;

        checkTimer -= Time.deltaTime;
        if (checkTimer > 0f) return;
        checkTimer = 0.2f;

        Vector3 center = box.transform.TransformPoint(box.center);
        Vector3 half = Vector3.Scale(box.size, box.transform.lossyScale) * 0.5f;
        Collider[] hits = Physics.OverlapBox(center, half, box.transform.rotation, ~0, QueryTriggerInteraction.Ignore);

        List<TaskItem> seen = new List<TaskItem>();
        for (int i = 0; i < hits.Length; i++)
        {
            TaskItem item = hits[i].GetComponentInParent<TaskItem>();
            if (item == null || seen.Contains(item)) continue;
            seen.Add(item);

            if (!item.IsSpawned || item.IsDelivered) continue;
            if (!IsWrong(item.ItemId)) continue;

            // It must have been carried here and let go (not still in the hands of a toy)
            if (!item.WasCarried || item.IdleTime < 0.3f) continue;

            Refuse(item);
        }
    }

    private void Refuse(TaskItem item)
    {
        Debug.Log($"WrongItemRefuser '{name}': refused '{item.name}' (Item Id '{item.ItemId}')");

        // It goes back to where it started and can be carried again
        item.ServerResetToStart();

        RefuseRpc();

        if (noiseRadius > 0f)
        {
            Vector3 position = transform.position;
            CatAI.BroadcastNoise(position, noiseRadius);
            MotherAI.BroadcastAttentionNoise(position, noiseRadius);
        }

        TaskManager tm = TaskManager.Instance;
        if (tm != null && !string.IsNullOrEmpty(refuseMessage)) tm.ServerNotify(refuseMessage, false);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void RefuseRpc()
    {
        if (refuseClip != null) GameAudio.PlayAt(refuseClip, transform.position, volume);
    }
}
