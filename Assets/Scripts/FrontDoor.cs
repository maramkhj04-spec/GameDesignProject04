using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;

/// <summary>
/// Rescue from outside (GDD): when the Mother throws a toy out of the window, a teammate who is INSIDE the house
/// goes to the front door and presses E. The door opens and every toy that is outside comes back in.
///
///   Toy inside, near the door, somebody is outside : "[E] Open the door"
///   Toy outside                                    : "A friend must open the front door (E)"
///
/// Setup (GAME scene only):
///   1. An empty object at the front door, on the INSIDE of the house (the toys press E near it), with:
///        NetworkObject + FrontDoor (this script).
///      It must be a scene object at the ROOT of the scene (not a child), like the other task objects.
///   2. A second empty object just inside the door, on the floor. Drag it into "Inside Point".
///      The rescued toys appear there (a few at once are spread around it a little).
///   3. Optional: drag an open-the-door sound, and use "On Door Opened" to play an animation (it runs on every machine).
///
/// The server decides everything; every machine only reads the key and draws the text.
/// </summary>
public class FrontDoor : NetworkBehaviour
{
    [Header("Where")]
    [Tooltip("Where the rescued toys appear: an empty object just INSIDE the door, on the floor")]
    [SerializeField] private Transform insidePoint;
    [Tooltip("How close to the door (meters) a toy must be to open it")]
    [SerializeField] private float useRange = 2.5f;
    [Tooltip("ON: the toy that was outside appears next to the friend who opened the door. OFF: at the Inside Point")]
    [SerializeField] private bool returnAtOpener = true;
    [Tooltip("When several toys come back together, they stand around the Inside Point at this distance")]
    [SerializeField] private float spreadRadius = 0.7f;

    [Header("Rules")]
    [Tooltip("Seconds before the door can be used again")]
    [SerializeField] private float cooldownSeconds = 1.5f;
    [Tooltip("The noise of the door: the Mother and the Cat hear it within this distance. 0 = silent")]
    [SerializeField] private float noiseRadius = 0f;

    [Header("Feedback")]
    [SerializeField] private AudioClip openClip;
    [Range(0f, 1f)]
    [SerializeField] private float volume = 1f;
    [Tooltip("Runs on EVERY machine when the door opens (play the door animation here)")]
    [SerializeField] private UnityEvent onDoorOpened;
    [SerializeField] private string rescuedMessage = "The back door is open!";
    [SerializeField] private bool showPrompt = true;

    // Server
    private float nextUseTime;

    // Every machine: what the player of this machine sees
    private float refreshTimer;
    private int outsideCount;
    private bool localCanOpen;
    private bool localIsOutside;

    private GUIStyle style;

    public Vector3 DoorPosition => transform.position;

    #region Helpers

    private Vector3 InsidePosition => insidePoint != null ? insidePoint.position : transform.position + transform.forward * 1f;
    private Quaternion InsideRotation => insidePoint != null ? insidePoint.rotation : transform.rotation;

    private bool InRange(Vector3 position, float range)
    {
        Vector3 d = position - transform.position;
        if (Mathf.Abs(d.y) > 2.5f) return false;
        d.y = 0f;
        return d.magnitude <= range;
    }

    // A toy that can open the door: it is inside, awake and free
    private static bool CanHelp(Player p)
    {
        return p != null && !p.IsThrownOutside() && !p.IsDeadSpectator() && !p.IsPlayingDead() && !p.IsCaught();
    }

    private static int CountOutside()
    {
        int n = 0;
        foreach (Player p in FindObjectsByType<Player>(FindObjectsSortMode.None))
            if (p != null && p.IsSpawned && p.IsThrownOutside()) n++;
        return n;
    }

    private static Player LocalToy()
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || nm.LocalClient == null || nm.LocalClient.PlayerObject == null) return null;
        return nm.LocalClient.PlayerObject.GetComponent<Player>();
    }

    #endregion

    #region Every machine: the key

    private void Update()
    {
        if (!IsSpawned) return;

        Player me = LocalToy();
        if (me == null)
        {
            localCanOpen = false;
            localIsOutside = false;
            return;
        }

        refreshTimer -= Time.deltaTime;
        if (refreshTimer <= 0f)
        {
            refreshTimer = 0.25f;
            outsideCount = CountOutside();
        }

        localIsOutside = me.IsThrownOutside() && !me.IsDeadSpectator();

        localCanOpen = me.CanAct && CanHelp(me) && !me.IsCarrying()
                       && outsideCount > 0 && InRange(me.transform.position, useRange);

        if (localCanOpen && Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame)
            OpenDoorRpc();
    }

    #endregion

    #region Server

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void OpenDoorRpc(RpcParams rpcParams = default)
    {
        if (Time.time < nextUseTime) return;

        // Who pressed E (a bit of extra distance because of the network delay)
        ulong sender = rpcParams.Receive.SenderClientId;
        if (!NetworkManager.ConnectedClients.TryGetValue(sender, out NetworkClient client) || client.PlayerObject == null) return;

        Player opener = client.PlayerObject.GetComponent<Player>();
        if (!CanHelp(opener)) return;
        if (!InRange(opener.transform.position, useRange * 1.5f)) return;

        // The toys that are outside
        List<MotherCatchHandler> outside = new List<MotherCatchHandler>();
        foreach (Player p in FindObjectsByType<Player>(FindObjectsSortMode.None))
        {
            if (p == null || !p.IsSpawned || !p.IsThrownOutside()) continue;

            MotherCatchHandler handler = p.GetComponent<MotherCatchHandler>();
            if (handler != null) outside.Add(handler);
        }
        if (outside.Count == 0) return;

        nextUseTime = Time.time + cooldownSeconds;

        // They come back in, around the Inside Point
        Vector3 center = returnAtOpener ? opener.transform.position + opener.transform.forward * 1f : InsidePosition;
        for (int i = 0; i < outside.Count; i++)
        {
            Vector3 offset = Vector3.zero;
            if (outside.Count > 1)
            {
                float angle = i * Mathf.PI * 2f / outside.Count;
                offset = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * spreadRadius;
            }
            outside[i].ServerReturnInside(center + offset);
        }

        if (noiseRadius > 0f)
        {
            CatAI.BroadcastNoise(transform.position, noiseRadius);
            MotherAI.BroadcastAttentionNoise(transform.position, noiseRadius);
        }

        TaskManager tm = TaskManager.Instance;
        if (tm != null && !string.IsNullOrEmpty(rescuedMessage)) tm.ServerNotify(rescuedMessage, true);

        DoorOpenedRpc();
        Debug.Log($"FrontDoor: opened, {outside.Count} toy(s) are back inside");
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void DoorOpenedRpc()
    {
        if (openClip != null) GameAudio.PlayAt(openClip, transform.position, volume);
        onDoorOpened?.Invoke();
    }

    #endregion

    #region On screen

    private void OnGUI()
    {
        if (!showPrompt || !IsSpawned) return;
        if (Event.current.type != EventType.Repaint) return;

        string text = null;
        if (localCanOpen) text = $"[E] Open the back door   ({outsideCount} outside)";
        else if (localIsOutside) text = "You are outside!  A friend must open the back door";
        else if (outsideCount > 0) text = "A friend is outside!  Go open the back door";
        if (text == null) return;
        if (ToyUIState.CanvasHud) { ToyHUD.Prompt(text); return; }

        GUI.matrix = Matrix4x4.identity;

        if (style == null)
        {
            style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 24, fontStyle = FontStyle.Bold };
        }

        Rect r = new Rect(0f, Screen.height - 190f, Screen.width, 50f);
        style.normal.textColor = Color.black; // shadow
        GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, style);
        style.normal.textColor = localCanOpen ? Color.white : new Color(1f, 0.85f, 0.4f);
        GUI.Label(r, text, style);
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0.3f, 0.8f, 1f);
        Gizmos.DrawWireSphere(transform.position, useRange);

        Gizmos.color = Color.green;
        Vector3 inside = InsidePosition;
        Gizmos.DrawWireSphere(inside, Mathf.Max(0.2f, spreadRadius));
        Gizmos.DrawLine(transform.position, inside);
    }

    #endregion
}