using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Bringing a dead toy back to life (GDD: the Cat took all its HP and it became a spectator).
///
/// Every toy prefab gets its own material to be repaired with: the Bunny needs cotton, the Robot batteries...
/// When a toy is dead, its friends find the material in the house (objects with CarryableItem + TaskItem, whose
/// Item Id is the material), carry it next to the dead toy and put it down. Every piece is used up.
/// When enough pieces were brought, the toy comes back with part of its health and a few seconds without being hit.
///
/// Setup (on EVERY toy prefab, next to Player):
///   - Add this script. Set "Material Id" (the Item Id of the pieces), "Pieces Required" and a name to show.
/// Setup (in the game scene, for each kind of material):
///   - A few objects (more than needed, so there are spare ones): Rigidbody, NetworkObject, NetworkTransform (Authority Mode = Server),
///     NetworkRigidbody, CarryableItem (Required Carriers = 1), TaskItem (Item Id = the Material Id).
///
/// Everything that changes is done by the SERVER. Every machine draws the labels.
/// </summary>
public class ReviveStation : ToyAbility
{
    [Header("What brings this toy back")]
    [Tooltip("The Item Id (TaskItem) of the material. Bunny: cotton")]
    [SerializeField] private string materialId = "cotton";
    [Tooltip("The name shown on the screen")]
    [SerializeField] private string materialName = "cotton";
    [Tooltip("How many pieces must be brought")]
    [Min(1)]
    [SerializeField] private int piecesRequired = 3;

    [Header("Rules")]
    [Tooltip("The pieces must be put down this close to the dead toy")]
    [SerializeField] private float radius = 2.5f;
    [Tooltip("A piece must be put down for this long before it is used")]
    [SerializeField] private float settleSeconds = 0.3f;
    [Tooltip("Health the toy gets back (0.5 = half)")]
    [Range(0.1f, 1f)]
    [SerializeField] private float healthOnRevive = 0.5f;

    [Header("On screen")]
    [SerializeField] private bool showLabels = true;
    [Tooltip("Height of the label above the dead toy")]
    [SerializeField] private float labelHeight = 2.2f;
    [Tooltip("The pieces are marked on the screen when they are this close to the camera")]
    [SerializeField] private float markPiecesWithin = 40f;
    [SerializeField] private AudioClip reviveClip;

    // How many pieces were brought (the server writes)
    private readonly NetworkVariable<int> netPieces = new NetworkVariable<int>(0);

    private float pollTimer;

    // The "is back!" message (shared by every ReviveStation on this machine)
    private static string bannerText = "";
    private static float bannerUntil;

    private GUIStyle smallStyle;
    private GUIStyle bigStyle;

    public int Pieces => netPieces.Value;
    public int PiecesRequired => piecesRequired;

    private bool IsMaterial(TaskItem item)
    {
        return string.Equals(item.ItemId, (materialId ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }

    #region Server: take the pieces

    private void Update()
    {
        if (!IsServer || !IsSpawned) return;

        // Only a dead toy can be repaired
        if (!Toy.IsDeadSpectator())
        {
            if (netPieces.Value != 0) netPieces.Value = 0;
            return;
        }

        pollTimer -= Time.deltaTime;
        if (pollTimer > 0f) return;
        pollTimer = 0.1f;

        CheckForPieces();
    }

    private void CheckForPieces()
    {
        Collider[] hits = Physics.OverlapSphere(transform.position, radius, ~0, QueryTriggerInteraction.Ignore);

        List<TaskItem> seen = new List<TaskItem>();
        for (int i = 0; i < hits.Length; i++)
        {
            TaskItem item = hits[i].GetComponentInParent<TaskItem>();
            if (item == null || seen.Contains(item)) continue;
            seen.Add(item);

            if (!item.IsSpawned || item.IsDelivered || !IsMaterial(item)) continue;
            if (!item.WasCarried) continue;                 // it must be carried here, not just lying there
            if (item.IdleTime < settleSeconds) continue;    // still in the hands of a toy, or just let go

            item.ServerHide(); // the piece is used up
            netPieces.Value++;
            Debug.Log($"ReviveStation ({Toy.CharacterType}): took a piece of '{materialId}' ({netPieces.Value}/{piecesRequired})", this);

            if (netPieces.Value >= piecesRequired)
            {
                Revive();
                return;
            }
        }
    }

    // >>> NEW (inventory): does this fallen toy need this piece? (the piece is hidden while it is in a bag)
    public bool WantsStored(TaskItem item)
    {
        return item != null && Toy.IsDeadSpectator() && netPieces.Value < piecesRequired && IsMaterial(item);
    }

    // >>> NEW (inventory): SERVER. A teammate gives a piece from its bag
    public bool ServerGive(TaskItem item)
    {
        if (!IsServer || !IsSpawned || !WantsStored(item)) return false;

        item.ServerHide(); // the piece is used up
        netPieces.Value++;
        Debug.Log($"ReviveStation ({Toy.CharacterType}): got a piece of '{materialId}' from a bag ({netPieces.Value}/{piecesRequired})", this);

        if (netPieces.Value >= piecesRequired) Revive();
        return true;
    }

    private void Revive()
    {
        netPieces.Value = 0;
        Toy.ServerRevive(healthOnRevive);
        RevivedRpc();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void RevivedRpc()
    {
        bannerText = $"The {Toy.CharacterType} is back!";
        bannerUntil = Time.unscaledTime + 4f;

        if (reviveClip != null) GameAudio.PlayAt(reviveClip, transform.position, 1f);
    }

    #endregion

    // Right click the component title in the Inspector while the game runs (on the host) to test quickly
    [ContextMenu("TEST: kill this toy (host only)")]
    private void DebugKill()
    {
        if (!IsServer || Toy.Health == null)
        {
            Debug.Log("ReviveStation: run this on the host, while the game is playing.");
            return;
        }
        Toy.Health.ServerTakeDamage(100000);
    }

    [ContextMenu("TEST: revive this toy now (host only)")]
    private void DebugRevive()
    {
        if (!IsServer)
        {
            Debug.Log("ReviveStation: run this on the host, while the game is playing.");
            return;
        }
        Revive();
    }

    #region On screen

    private void OnGUI()
    {
        if (!showLabels || !IsSpawned) return;
        if (Event.current.type != EventType.Repaint) return;

        EnsureStyles();
        GUI.matrix = Matrix4x4.identity;

        // "The Bunny is back!" (drawn once per machine: by the toy this player controls)
        if (IsOwner && Time.unscaledTime < bannerUntil)
        {
            float alpha = Mathf.Clamp01((bannerUntil - Time.unscaledTime) / 0.8f);
            DrawText(new Rect(0f, 70f, Screen.width, 50f), bannerText, bigStyle, new Color(0.55f, 1f, 0.6f, alpha));
        }

        if (!Toy.IsDeadSpectator()) return;

        float pulse = 0.7f + 0.3f * Mathf.Sin(Time.unscaledTime * 4f);

        // The dead player sees what his friends must do
        if (IsOwner)
        {
            DrawText(new Rect(0f, Screen.height - 160f, Screen.width, 40f),
                     $"You are down!  Your friends must bring {piecesRequired} {materialName}   ({netPieces.Value}/{piecesRequired})",
                     bigStyle, new Color(1f, 0.85f, 0.4f, pulse));
        }

        Camera cam = TaskUI.ViewCamera();
        if (cam == null) return;

        // Everybody else sees it above the body
        if (!IsOwner)
        {
            Vector3 screen = cam.WorldToScreenPoint(transform.position + Vector3.up * labelHeight);
            if (screen.z > 0f)
            {
                Rect r = new Rect(screen.x - 200f, Screen.height - screen.y - 20f, 400f, 40f);
                DrawText(r, $"{Toy.CharacterType} needs {materialName}   ({netPieces.Value}/{piecesRequired})",
                         smallStyle, new Color(1f, 0.85f, 0.4f, pulse));
            }
        }

        // The pieces to collect are marked
        foreach (TaskItem item in TaskItem.All)
        {
            if (item == null || item.IsDelivered || !IsMaterial(item)) continue;
            if ((item.transform.position - cam.transform.position).sqrMagnitude > markPiecesWithin * markPiecesWithin) continue;

            Vector3 screen = cam.WorldToScreenPoint(item.transform.position + Vector3.up * 0.7f);
            if (screen.z <= 0f) continue;

            Rect r = new Rect(screen.x - 100f, Screen.height - screen.y - 14f, 200f, 28f);
            DrawText(r, "+ " + materialName, smallStyle, new Color(0.7f, 1f, 0.75f, pulse));
        }
    }

    private static void DrawText(Rect r, string text, GUIStyle style, Color color)
    {
        style.normal.textColor = new Color(0f, 0f, 0f, color.a);
        GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, style); // shadow
        style.normal.textColor = color;
        GUI.Label(r, text, style);
    }

    private void EnsureStyles()
    {
        if (smallStyle != null) return;

        smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 17, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        bigStyle = new GUIStyle(GUI.skin.label) { fontSize = 24, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
    }

    #endregion

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.85f, 0.3f);
        Gizmos.DrawWireSphere(transform.position, radius);
    }
}
