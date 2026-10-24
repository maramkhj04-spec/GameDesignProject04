using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Gives every player a different toy at a different spawn point, when the GAME scene is loaded
/// (after the lobby), and also to a player who joins while the game is running.
///
/// Setup (Game scene only, NOT in the lobby):
///   - Put this on any GameObject in the Game scene (it does NOT have to be on the NetworkManager).
///   - Fill "Toy Prefabs" in this order: 0 Giraffe, 1 Fairy, 2 Robot, 3 Bunny (each must have a NetworkObject
///     and be in the NetworkManager's Network Prefabs List).
///   - Put a ToySpawnPoint on 4 empty objects in the scene (slot 0..3).
///   - Clear the "Player Prefab" field on the NetworkManager, otherwise Netcode also spawns that prefab.
///
/// With 2 players they get toys 0 and 1, with 3 players toys 0, 1 and 2, and so on (in the order they joined).
/// </summary>
public class ToySpawner : MonoBehaviour
{
    [SerializeField] private List<NetworkObject> toyPrefabs = new List<NetworkObject>();

    private readonly Dictionary<ulong, int> slotByClient = new Dictionary<ulong, int>();
    private NetworkManager nm;
    private bool hooked;

    private void OnEnable()
    {
        TryHook();
    }

    private void Update()
    {
        // Only the server (host) spawns the toys. If the NetworkManager wasn't ready yet, try again.
        if (!hooked) TryHook();
    }

    private void OnDestroy()
    {
        if (!hooked || nm == null) return;

        nm.OnClientDisconnectCallback -= OnClientDisconnected;
        if (nm.SceneManager != null) nm.SceneManager.OnSceneEvent -= OnSceneEvent;
    }

    private void TryHook()
    {
        nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || !nm.IsServer || nm.SceneManager == null) return;

        nm.SceneManager.OnSceneEvent += OnSceneEvent;
        nm.OnClientDisconnectCallback += OnClientDisconnected;
        hooked = true;

        if (nm.NetworkConfig != null && nm.NetworkConfig.PlayerPrefab != null)
            Debug.LogWarning("ToySpawner: the NetworkManager has a Player Prefab assigned. Clear it, or each player gets two toys.");
    }

    private void OnSceneEvent(SceneEvent sceneEvent)
    {
        switch (sceneEvent.SceneEventType)
        {
            // The game scene finished loading for everybody (coming from the lobby)
            case SceneEventType.LoadEventCompleted:
                if (sceneEvent.SceneName != gameObject.scene.name) return;

                // Spawn in order of client id, so the toys match what the lobby showed (player 1 = first toy...)
                List<ulong> orderedIds = new List<ulong>();
                if (nm.IsHost) orderedIds.Add(nm.LocalClientId); // the host's own player
                foreach (ulong clientId in sceneEvent.ClientsThatCompleted)
                    if (!orderedIds.Contains(clientId)) orderedIds.Add(clientId);
                orderedIds.Sort();

                foreach (ulong orderedId in orderedIds)
                    SpawnToyFor(orderedId);
                break;

            // A player joined while the game is already running: his scene is ready now
            case SceneEventType.SynchronizeComplete:
                SpawnToyFor(sceneEvent.ClientId);
                break;
        }
    }

    private void OnClientDisconnected(ulong clientId)
    {
        slotByClient.Remove(clientId); // the slot (toy) is free for the next player
    }

    private void SpawnToyFor(ulong clientId)
    {
        if (nm == null || !nm.IsServer) return;

        // Already has a toy: don't add another
        if (nm.ConnectedClients.TryGetValue(clientId, out var client) && client.PlayerObject != null) return;

        if (toyPrefabs.Count == 0)
        {
            Debug.LogError("ToySpawner: the Toy Prefabs list is empty.");
            return;
        }

        int slot;
        if (!slotByClient.TryGetValue(clientId, out slot))
        {
            slot = GetFreeSlot();
            if (slot < 0)
            {
                Debug.LogWarning("ToySpawner: no free toy slot (game is full). Disconnecting the client.");
                nm.DisconnectClient(clientId);
                return;
            }
            slotByClient[clientId] = slot;
        }

        // Find the spawn point for this slot
        Vector3 pos = Vector3.right * slot * 2f; // fallback if no spawn point exists
        Quaternion rot = Quaternion.identity;
        foreach (var sp in FindObjectsByType<ToySpawnPoint>(FindObjectsSortMode.None))
        {
            if (sp.slot != slot) continue;
            pos = sp.transform.position;
            rot = sp.transform.rotation;
            break;
        }

        NetworkObject toy = Instantiate(toyPrefabs[slot], pos, rot);
        toy.SpawnAsPlayerObject(clientId, true);
    }

    private int GetFreeSlot()
    {
        for (int i = 0; i < toyPrefabs.Count; i++)
            if (toyPrefabs[i] != null && !slotByClient.ContainsValue(i)) return i;
        return -1;
    }
}