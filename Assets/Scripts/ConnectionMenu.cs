using System;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Multiplayer;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Minimal Host / Join menu. No Canvas or UI objects needed: it draws itself with OnGUI.
///
///   Host Game      -> creates a session (Relay), shows a join code, and takes the host to the LOBBY scene.
///   Join by code   -> type the host's code and join. The client follows the host to the lobby automatically.
///
/// Setup: add this to ONE GameObject in the MAIN MENU scene that also has your NetworkManager.
/// Needs: Multiplayer Services, a project linked to Unity Cloud, and an internet connection.
/// </summary>
public class ConnectionMenu : MonoBehaviour
{
    // The game we are in. These survive the scene changes, so the lobby can show the join code.
    public static string CurrentJoinCode { get; private set; } = "";
    public static ISession CurrentSession { get; private set; }

    [SerializeField] private int maxPlayers = 4;
    [Tooltip("Exact name of the lobby scene (it must be in the Build Settings scene list)")]
    [SerializeField] private string lobbySceneName = "Lobby";

    [Header("No internet (LAN / same computer)")]
    [Tooltip("The port used by the LAN mode (the same on the host and the client)")]
    [SerializeField] private ushort lanPort = 7777;
    private string lanAddress = "127.0.0.1";

    private string joinCode = "";
    private string status = "Signing in...";
    private ISession session;
    private bool ready;
    private bool busy;

    // For the Canvas main menu (MainMenuUI)
    public string Status => status;
    public bool IsReady => ready;
    public bool IsBusy => busy;
    // The player came back to the main menu: leave the old session and clear the old message
    public void ResetToMenu()
    {
        if (busy) return;
        ISession old = session;
        session = null;
        CurrentSession = null;
        CurrentJoinCode = "";
        if (old != null)
        {
            try { _ = old.LeaveAsync(); }
            catch (Exception e) { Debug.LogException(e); }
        }
        if (ready) status = "Ready. Host a game, or join with a code.";
    }

    public string JoinCodeInput { get => joinCode; set => joinCode = value ?? ""; }
    public string LanAddressInput { get => lanAddress; set => lanAddress = value ?? ""; }

    private async void Start()
    {
        Debug.Log("[ConnectionMenu] Start running on " + (Application.isEditor ? "editor" : "build"));
        try
        {
            if (UnityServices.State == ServicesInitializationState.Uninitialized)
                await UnityServices.InitializeAsync();

            if (!AuthenticationService.Instance.IsSignedIn)
            {
                // A new random identity on every run, so the main editor and the Multiplayer Play Mode players
                // don't share the same account. (Remove this line for a shipped game.)
                AuthenticationService.Instance.SwitchProfile("p" + Guid.NewGuid().ToString("N").Substring(0, 20));
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
            }

            ready = true;
            status = "Ready. Host a game, or join with a code.";
        }
        catch (Exception e)
        {
            status = "Sign-in failed: " + e.Message + "  (is the project linked to Unity Cloud, and are you online?)";
            Debug.LogException(e);
        }
    }

    public async void HostGame()
    {
        if (busy || !ready) return;
        if (!HasNetworkManager()) return;
        busy = true;
        status = "Creating session...";
        try
        {
            var options = new SessionOptions { MaxPlayers = maxPlayers }.WithRelayNetwork();
            session = await MultiplayerService.Instance.CreateSessionAsync(options);

            CurrentSession = session;
            CurrentJoinCode = session.Code;
            status = "Hosting. Opening the lobby...";

            GoToLobby();
        }
        catch (Exception e)
        {
            status = "Could not host: " + e.Message;
            Debug.LogException(e);
        }
        busy = false;
    }

    // The host loads the lobby scene. Every player who joins (now or later) is taken to the same scene by Netcode.
    private async void GoToLobby()
    {
        // Netcode starts a moment after the session is created: wait for it
        float waited = 0f;
        while (waited < 10f)
        {
            NetworkManager waiting = NetworkManager.Singleton;
            if (waiting != null && waiting.IsListening && waiting.IsServer && waiting.SceneManager != null) break;

            await Task.Yield();
            waited += Time.unscaledDeltaTime;
        }

        NetworkManager net = NetworkManager.Singleton;
        if (net == null || !net.IsServer || net.SceneManager == null)
        {
            status = "Netcode did not start, so the lobby could not open.";
            Debug.LogError(status);
            return;
        }

        SceneEventProgressStatus result = net.SceneManager.LoadScene(lobbySceneName, LoadSceneMode.Single);
        if (result != SceneEventProgressStatus.Started)
        {
            status = $"Could not open the lobby scene '{lobbySceneName}' ({result}). Check the name and the Build Settings.";
            Debug.LogError(status);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // NO INTERNET MODE (LAN / same computer). It does not use Unity's online services at all, so it works
    // when the online Host fails. Same computer (Multiplayer Play Mode): the client uses 127.0.0.1.
    // Two computers on the same network: the client types the host's IPv4 address (ipconfig).
    // ---------------------------------------------------------------------------------------------
    public void HostLan()
    {
        if (busy || !HasNetworkManager()) return;

        NetworkManager nm = NetworkManager.Singleton;
        UnityTransport transport = nm.GetComponent<UnityTransport>();
        if (transport == null)
        {
            status = "The NetworkManager has no Unity Transport component.";
            Debug.LogError(status);
            return;
        }

        transport.SetConnectionData("127.0.0.1", lanPort, "0.0.0.0"); // listens on every network card

        if (!nm.StartHost())
        {
            status = "Could not start the LAN host (is the port already used by another game window?).";
            Debug.LogError(status);
            return;
        }

        CurrentJoinCode = "LAN mode: clients type this computer's IP (port " + lanPort + ")";
        status = "Hosting (LAN). Opening the lobby...";
        GoToLobby();
    }

    public void JoinLan()
    {
        if (busy || !HasNetworkManager()) return;

        string address = lanAddress.Trim();
        if (address.Length == 0) { status = "Type the host's IP address first."; return; }

        NetworkManager nm = NetworkManager.Singleton;
        UnityTransport transport = nm.GetComponent<UnityTransport>();
        if (transport == null)
        {
            status = "The NetworkManager has no Unity Transport component.";
            Debug.LogError(status);
            return;
        }

        transport.SetConnectionData(address, lanPort);

        if (!nm.StartClient())
        {
            status = "Could not start the LAN client.";
            Debug.LogError(status);
            return;
        }

        status = "Connecting to " + address + "... (the host's lobby opens by itself)";
    }

    public async void JoinGame()
    {
        if (busy || !ready) return;
        string code = joinCode.Trim().ToUpperInvariant();
        if (code.Length == 0) { status = "Type the host's code first."; return; }
        if (!HasNetworkManager()) return;

        busy = true;
        status = "Joining...";
        try
        {
            session = await MultiplayerService.Instance.JoinSessionByCodeAsync(code);

            CurrentSession = session;
            CurrentJoinCode = session.Code;
            status = "Joined. Waiting for the host's lobby...";
            // Nothing else to do: Netcode brings us to the host's scene (the lobby) by itself
        }
        catch (Exception e)
        {
            status = "Could not join: " + e.Message;
            Debug.LogException(e);
        }
        busy = false;
    }

    // Multiplayer Services starts Netcode through NetworkManager.Singleton, so one must exist in the scene
    private bool HasNetworkManager()
    {
        if (NetworkManager.Singleton != null) return true;
        status = "No NetworkManager in this scene. Add one (NetworkManager + Unity Transport components).";
        Debug.LogError(status);
        return false;
    }

    private async void LeaveGame()
    {
        if (session == null || busy) return;
        busy = true;
        try { await session.LeaveAsync(); }
        catch (Exception e) { Debug.LogException(e); }
        session = null;
        CurrentSession = null;
        CurrentJoinCode = "";
        status = "Left the session.";
        busy = false;
    }

    private void OnGUI()
    {
        if (ToyUIState.CanvasMenu) return; // the Canvas main menu is on
        if (SceneManager.GetActiveScene().name != "MainMenu") return; // the old box is only for the main menu scene
        GUI.matrix = Matrix4x4.Scale(Vector3.one * 1.5f); // bigger, easier to read
        GUILayout.BeginArea(new Rect(15, 15, 320, 420), GUI.skin.box);

        GUILayout.Label(status);

        if (session == null)
        {
            GUI.enabled = ready && !busy;

            if (GUILayout.Button("Host Game", GUILayout.Height(32))) HostGame();

            GUILayout.Space(8);
            GUILayout.Label("Join code:");
            joinCode = GUILayout.TextField(joinCode, 12);
            if (GUILayout.Button("Join by Code", GUILayout.Height(32))) JoinGame();

            GUI.enabled = true;

            // No internet needed
            GUILayout.Space(14);
            GUILayout.Label("No internet (LAN / same computer):");
            lanAddress = GUILayout.TextField(lanAddress, 30);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Host (LAN)", GUILayout.Height(30))) HostLan();
            if (GUILayout.Button("Join (LAN)", GUILayout.Height(30))) JoinLan();
            GUILayout.EndHorizontal();
        }
        else
        {
            GUILayout.Label("Join code:  " + session.Code);
            GUILayout.Label($"Players: {session.PlayerCount} / {session.MaxPlayers}");

            if (GUILayout.Button("Copy code")) GUIUtility.systemCopyBuffer = session.Code;
            if (GUILayout.Button("Leave")) LeaveGame();
            GUILayout.Label("(Press Esc to free the mouse)");
        }

        GUILayout.EndArea();
    }
}