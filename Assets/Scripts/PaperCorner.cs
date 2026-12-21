using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A hold point on the homework paper (put it on the EDGE of the paper). A toy looks at it and clicks the
/// Left mouse button (the normal Interact) to HOLD it, so the paper does not slide. Click again to let go.
/// Any toy can hold it, and every toy holds only ONE point at a time (it has one hand).
///
/// The point lets go by itself when the toy that holds it:
///   - walks farther than "Hold Range" from the point,
///   - plays dead, gets caught by the Mother, is carried, or is out of the game.
///
/// Setup (one object per hold point, for example a small cube on the edge of the paper):
///   NetworkObject, Collider (not a trigger), PaperCorner (this script)
///   Layer = one of the layers ticked in the toys' "Interactable Layer" (Player component)
/// Do NOT put it under an object that has a NetworkObject.
///
/// The SERVER decides who holds the point. Every machine only shows the color.
/// HomeworkPaper reads IsHeld from the points.
/// </summary>
public class PaperCorner : NetworkBehaviour
{
    // Every spawned hold point
    public static readonly List<PaperCorner> All = new List<PaperCorner>();

    [Header("Holding")]
    [Tooltip("The toy must stay within this distance (flat) from the point, or it lets go")]
    [SerializeField] private float holdRange = 3f;
    [Tooltip("The Interact Range of a normal toy. A toy with a longer reach (the Giraffe) holds from farther: Hold Range x (its Interact Range / this)")]
    [SerializeField] private float normalInteractRange = 2f;

    [Header("Look")]
    [Tooltip("The part that changes color. Empty = the first Renderer on this object")]
    [SerializeField] private Renderer cornerRenderer;
    [SerializeField] private Color freeColor = new Color(1f, 0.85f, 0.2f);
    [SerializeField] private Color heldColor = new Color(0.3f, 0.9f, 0.4f);

    // The toy that holds this point (the server writes it, everybody reads it)
    private readonly NetworkVariable<ulong> netHolderId = new NetworkVariable<ulong>(Player.NoId);

    private bool shownHeld;
    private bool colorApplied;

    public bool IsHeld => netHolderId.Value != Player.NoId;

    // The toy holding the point (null if nobody). Works on every machine.
    public Player Holder => ResolvePlayer(netHolderId.Value);

    private void Awake()
    {
        if (cornerRenderer == null) cornerRenderer = GetComponentInChildren<Renderer>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    private Player ResolvePlayer(ulong id)
    {
        if (id == Player.NoId || NetworkManager == null || NetworkManager.SpawnManager == null) return null;

        return NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id, out NetworkObject obj)
            ? obj.GetComponent<Player>()
            : null;
    }

    private static bool IsToyBusy(Player p)
    {
        return p.IsPlayingDead() || p.IsCaught() || p.IsCarried() || p.IsDeadSpectator() || p.IsThrownOutside();
    }

    // The hold range of this toy: bigger toys (a longer Interact Range) may stand farther from the point
    private float RangeFor(Player p)
    {
        float scale = p != null && normalInteractRange > 0.01f ? Mathf.Max(1f, p.InteractRange / normalInteractRange) : 1f;
        return holdRange * scale;
    }

    private float FlatDistanceTo(Vector3 position)
    {
        Vector3 d = position - transform.position;
        d.y = 0f;
        return d.magnitude;
    }

    #region Click (server)

    // Called by Player.InteractRpc on the SERVER when a toy clicks on this point (left mouse button)
    private void OnInteract(Player player)
    {
        if (player == null) return;
        if (!IsServer) return;
        if (!IsSpawned)
        {
            Debug.LogWarning($"PaperCorner '{name}': it was clicked but it is NOT SPAWNED (its NetworkObject is missing or did not spawn), so it can not be held");
            return;
        }

        // The toy that holds it clicks again: let go
        if (netHolderId.Value == player.NetworkObjectId)
        {
            ServerRelease();
            return;
        }

        // Somebody else holds it
        if (IsHeld) { Debug.Log($"PaperCorner '{name}': already held by another toy"); return; }

        // Rules
        if (IsToyBusy(player)) { Debug.Log($"PaperCorner '{name}': the toy is busy (dead / caught / carried)"); return; }
        if (FlatDistanceTo(player.transform.position) > RangeFor(player))
        {
            Debug.Log($"PaperCorner '{name}': the toy is too far ({FlatDistanceTo(player.transform.position):F2} m, Hold Range {RangeFor(player):F2} m)");
            return;
        }

        // A toy holds only ONE point at a time (it has one hand)
        foreach (PaperCorner other in All)
            if (other != null && other != this && other.netHolderId.Value == player.NetworkObjectId)
            {
                Debug.Log($"PaperCorner '{name}': this toy already holds '{other.name}'");
                return;
            }

        netHolderId.Value = player.NetworkObjectId;
        Debug.Log($"PaperCorner '{name}': the {player.CharacterType} holds it");
    }

    /// <summary>SERVER. Lets go of the point (also used when the day starts again).</summary>
    public void ServerRelease()
    {
        if (!IsServer || !IsHeld) return;

        netHolderId.Value = Player.NoId;
        Debug.Log($"PaperCorner '{name}': let go");
    }

    #endregion

    private void Update()
    {
        // Every machine: show the color
        bool held = IsHeld;
        if (!colorApplied || held != shownHeld)
        {
            colorApplied = true;
            shownHeld = held;
            if (cornerRenderer != null) cornerRenderer.material.color = held ? heldColor : freeColor;
        }

        // Server: does the toy still hold it?
        if (!IsServer || !IsSpawned || !held) return;

        Player holder = ResolvePlayer(netHolderId.Value);
        if (holder == null || !holder.IsSpawned || IsToyBusy(holder)
            || FlatDistanceTo(holder.transform.position) > RangeFor(holder))
        {
            ServerRelease();
        }
    }

    // The range in the Scene view (green) when the point is selected
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.green;
        Gizmos.DrawWireSphere(transform.position, holdRange);
    }
}