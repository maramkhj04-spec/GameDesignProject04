using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Day 3, task 3: the school report arrives at the front door at 10:00 AM (game time).
/// It makes NO sound: the girl only writes in her diary that it arrives at 10:00.
///
///   Before 10:00 : the envelope is hidden (nobody sees it, nobody can pick it up).
///   At 10:00     : it appears where you placed it in the scene (put it on the door mat, a little above the floor).
///   Day restarts : it hides again and arrives again at 10:00.
///
/// Setup: an empty object at the ROOT of the scene, named MailTask, with:
///   NetworkObject, MailDelivery (this script)
/// The envelope is a normal task item (see the setup steps): NetworkObject, NetworkTransform (Authority Mode = Server),
/// NetworkRigidbody, Rigidbody, Collider, CarryableItem (Required Carriers = 1), TaskItem (Item Id = envelope,
/// Step On First Grab = envelopeTaken). Drag its TaskItem into "Envelope".
/// </summary>
public class MailDelivery : NetworkBehaviour
{
    public static readonly List<MailDelivery> All = new List<MailDelivery>();

    [Header("The envelope")]
    [SerializeField] private TaskItem envelope;

    [Header("When")]
    [Tooltip("The game hour the envelope arrives (24h clock). 10 = 10:00 AM")]
    [SerializeField] private float arrivalHour = 10f;

    [Header("Message (optional)")]
    [Tooltip("ON: a short message shows on every screen when it arrives. OFF (default): it arrives silently")]
    [SerializeField] private bool showMessageWhenArrives = false;
    [SerializeField] private string arrivalMessage = "Something slid through the mail slot...";

    private bool initialized;
    private bool arrived;

    public bool HasArrived => arrived;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!All.Contains(this)) All.Add(this);

        if (IsServer && envelope == null)
            Debug.LogError("MailDelivery: drag the envelope (its TaskItem) into the 'Envelope' field.", this);
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned || envelope == null || !envelope.IsSpawned) return;

        GameClock clock = GameClock.Instance;
        if (clock == null || !clock.IsSpawned) return;

        float arrivalMinutes = arrivalHour * 60f;

        // The first moment: the envelope is not there yet
        if (!initialized)
        {
            initialized = true;
            arrived = false;
            envelope.ServerHide();
        }

        // The day started again (the clock went back before 10:00): the envelope goes away until 10:00
        if (arrived && clock.Minutes < arrivalMinutes - 1f)
        {
            arrived = false;
            envelope.ServerHide();
        }

        if (!arrived && clock.State == ClockState.Running && clock.Minutes >= arrivalMinutes)
            Arrive();
    }

    private void Arrive()
    {
        arrived = true;

        // Back to the place where you put it in the scene, visible and carryable (it falls the last bit by gravity)
        envelope.ServerResetToStart();
        Debug.Log("MailDelivery: the school report arrived at the front door");

        if (showMessageWhenArrives && TaskManager.Instance != null && !string.IsNullOrEmpty(arrivalMessage))
            TaskManager.Instance.ServerNotify(arrivalMessage, true);
    }

    /// <summary>SERVER. The day starts again: the envelope hides until 10:00.</summary>
    public void ServerReset()
    {
        if (!IsServer) return;

        arrived = false;
        if (envelope != null && envelope.IsSpawned) envelope.ServerHide();
    }

    public static void ServerResetAll()
    {
        foreach (MailDelivery mail in All.ToArray())
            if (mail != null) mail.ServerReset();
    }
}
