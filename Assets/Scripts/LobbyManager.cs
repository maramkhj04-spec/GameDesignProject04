using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// The lobby: everybody who joined waits here and presses READY.
/// When ALL the connected players are ready (and there are at least "Min Players"),
/// a short countdown starts and the server loads the game scene for everyone.
/// If somebody un-readies, or a new player joins, the countdown is cancelled.
///
/// Setup (Lobby scene):
///   - An empty GameObject with: NetworkObject + LobbyManager (this script).
///   - NO NetworkManager in this scene (it comes from the MainMenu scene and survives the scene change).
///   - The game scene name (Game Scene Name) must be in the Build Profiles / Build Settings scene list.
///
/// The screen is drawn with OnGUI (no Canvas needed), like the connection menu.
/// </summary>
public class LobbyManager : NetworkBehaviour
{
    [Header("Game")]
    [Tooltip("Exact name of the game scene (it must be in the Build Settings scene list)")]
    [SerializeField] private string gameSceneName = "Game";
    [Tooltip("The game can start only if at least this many players are connected (use 1 to test alone)")]
    [SerializeField] private int minPlayers = 2;
    [Tooltip("Seconds between 'everybody is ready' and the start of the game")]
    [SerializeField] private float countdownSeconds = 3f;

    // Seconds left in the countdown (-1 = no countdown). Server writes, everybody reads.
    private readonly NetworkVariable<int> netCountdown = new NetworkVariable<int>(-1);

    // ---- Server only ----
    private readonly Dictionary<ulong, bool> readyByClient = new Dictionary<ulong, bool>();
    private readonly List<ulong> removeBuffer = new List<ulong>();
    private float countdownTimer;
    private bool counting;
    private bool starting;
    private float syncTimer;

    // ---- Every machine: what the screen shows (sent by the server) ----
    private ulong[] shownIds = new ulong[0];
    private bool[] shownReady = new bool[0];

    // The lobby stage (the toys standing in front of the camera) reads the players from here
    public static LobbyManager Instance { get; private set; }
    public ulong[] PlayerIds => shownIds;
    public bool[] PlayerReady => shownReady;

    // For the Canvas lobby (LobbyUI)
    public int Countdown => netCountdown.Value;
    public int MinPlayers => minPlayers;
    public bool LocalReady
    {
        get
        {
            if (NetworkManager == null) return false;
            for (int i = 0; i < shownIds.Length; i++)
                if (shownIds[i] == NetworkManager.LocalClientId) return i < shownReady.Length && shownReady[i];
            return false;
        }
    }
    public void RequestReady(bool ready) => SetReadyRpc(ready);

    #region Network lifecycle

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        Instance = this;

        if (IsServer)
        {
            NetworkManager.OnClientConnectedCallback += OnClientConnected;
            NetworkManager.OnClientDisconnectCallback += OnClientDisconnected;
            SyncClientList();
            BroadcastState();
        }
        else
        {
            // A client that just arrived asks the server for the current list
            RequestStateRpc();
        }
    }

    public override void OnNetworkDespawn()
    {
        if (Instance == this) Instance = null;

        if (IsServer && NetworkManager != null)
        {
            NetworkManager.OnClientConnectedCallback -= OnClientConnected;
            NetworkManager.OnClientDisconnectCallback -= OnClientDisconnected;
        }
        base.OnNetworkDespawn();
    }

    #endregion

    #region Server logic

    private void OnClientConnected(ulong clientId)
    {
        SyncClientList();
        BroadcastState();
    }

    private void OnClientDisconnected(ulong clientId)
    {
        readyByClient.Remove(clientId);
        SyncClientList();
        BroadcastState();
    }

    private bool IsConnected(ulong id)
    {
        var ids = NetworkManager.ConnectedClientsIds;
        for (int i = 0; i < ids.Count; i++)
            if (ids[i] == id) return true;
        return false;
    }

    // Makes the ready list match the players that are really connected
    private void SyncClientList()
    {
        if (!IsServer || NetworkManager == null) return;

        bool changed = false;

        var ids = NetworkManager.ConnectedClientsIds;
        for (int i = 0; i < ids.Count; i++)
        {
            if (!readyByClient.ContainsKey(ids[i]))
            {
                readyByClient[ids[i]] = false; // a new player always starts not ready
                changed = true;
            }
        }

        removeBuffer.Clear();
        foreach (var kv in readyByClient)
            if (!IsConnected(kv.Key)) removeBuffer.Add(kv.Key);

        foreach (ulong id in removeBuffer)
        {
            readyByClient.Remove(id);
            changed = true;
        }

        if (changed) BroadcastState();
    }

    private void BroadcastState()
    {
        ulong[] ids = new ulong[readyByClient.Count];
        bool[] ready = new bool[readyByClient.Count];

        int i = 0;
        foreach (var kv in readyByClient)
        {
            ids[i] = kv.Key;
            ready[i] = kv.Value;
            i++;
        }

        Array.Sort(ids, ready); // same order on every screen
        StateRpc(ids, ready);
    }

    private bool AllReady()
    {
        if (readyByClient.Count < minPlayers) return false;

        foreach (var kv in readyByClient)
            if (!kv.Value) return false;

        return true;
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned || starting) return;

        // Now and then, make sure the list matches who is really connected
        syncTimer -= Time.deltaTime;
        if (syncTimer <= 0f)
        {
            syncTimer = 0.5f;
            SyncClientList();
        }

        if (AllReady())
        {
            if (!counting)
            {
                counting = true;
                countdownTimer = countdownSeconds;
            }

            countdownTimer -= Time.deltaTime;
            int shown = Mathf.Max(0, Mathf.CeilToInt(countdownTimer));
            if (netCountdown.Value != shown) netCountdown.Value = shown;

            if (countdownTimer <= 0f) StartGame();
        }
        else if (counting)
        {
            // Somebody un-readied or a new player joined: cancel
            counting = false;
            netCountdown.Value = -1;
        }
    }

    private void StartGame()
    {
        starting = true;
        netCountdown.Value = 0;

        // The server loads the scene, every client follows automatically
        SceneEventProgressStatus status = NetworkManager.SceneManager.LoadScene(gameSceneName, LoadSceneMode.Single);
        if (status != SceneEventProgressStatus.Started)
        {
            Debug.LogError($"LobbyManager: could not load the scene '{gameSceneName}' ({status}). " +
                           "Is the name exact, and is the scene in the Build Settings scene list?");
            starting = false;
            counting = false;
            netCountdown.Value = -1;
        }
    }

    #endregion

    #region RPCs

    // Anyone can press READY. The server knows who sent it.
    [Rpc(SendTo.Server)]
    private void SetReadyRpc(bool ready, RpcParams rpcParams = default)
    {
        if (starting) return;

        ulong sender = rpcParams.Receive.SenderClientId;
        SyncClientList();
        if (!readyByClient.ContainsKey(sender)) return;

        readyByClient[sender] = ready;
        BroadcastState();
    }

    [Rpc(SendTo.Server)]
    private void RequestStateRpc()
    {
        SyncClientList();
        BroadcastState();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void StateRpc(ulong[] ids, bool[] ready)
    {
        shownIds = ids;
        shownReady = ready;
    }

    #endregion

    #region Screen (OnGUI)

    private void OnGUI()
    {
        if (!IsSpawned) return;
        if (ToyUIState.CanvasMenu) return; // the Canvas lobby is on

        GUI.matrix = Matrix4x4.Scale(Vector3.one * 1.5f); // bigger, easier to read (same as the connection menu)

        const float width = 320f;
        float x = Screen.width / 1.5f - width - 15f; // right side of the screen
        GUILayout.BeginArea(new Rect(x, 15f, width, 420f), GUI.skin.box);

        GUILayout.Label("LOBBY");

        string code = ConnectionMenu.CurrentJoinCode;
        if (!string.IsNullOrEmpty(code))
        {
            GUILayout.Label("Join code:  " + code);
            if (GUILayout.Button("Copy code")) GUIUtility.systemCopyBuffer = code;
        }

        GUILayout.Space(8f);
        GUILayout.Label("Players:");

        ulong me = NetworkManager.LocalClientId;
        bool meReady = false;

        for (int i = 0; i < shownIds.Length; i++)
        {
            ulong id = shownIds[i];
            bool ready = i < shownReady.Length && shownReady[i];

            string label = "Player " + (i + 1);
            if (id == NetworkManager.ServerClientId) label += " (host)";
            if (id == me)
            {
                label += " (you)";
                meReady = ready;
            }

            GUILayout.Label(label + "   -   " + (ready ? "READY" : "not ready"));
        }

        GUILayout.Space(8f);

        int countdown = netCountdown.Value;
        if (countdown >= 0)
            GUILayout.Label("Starting in " + countdown + "...");
        else if (shownIds.Length < minPlayers)
            GUILayout.Label($"Waiting for players ({shownIds.Length}/{minPlayers})");
        else
            GUILayout.Label("The game starts when everybody is ready");

        if (GUILayout.Button(meReady ? "Cancel Ready" : "READY", GUILayout.Height(36f)))
            SetReadyRpc(!meReady);

        GUILayout.EndArea();
    }

    #endregion
}