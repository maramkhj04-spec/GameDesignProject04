using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// The connection screen (Canvas, its own scene): Host, Join with a code, Back, and the message banner.
/// It only presses the buttons of the existing ConnectionMenu (which lives on the NetworkManager object
/// of the main menu scene and stays alive when the scene changes).
/// Start the game from the MainMenu scene, so the NetworkManager exists.
/// </summary>
public class ConnectionUI : MonoBehaviour
{
    public Button hostButton;
    public Button joinButton;
    public TMP_InputField codeInput;
    public Button backButton;
    public GameObject messageRoot;
    public TMP_Text messageText;
    public TMP_InputField lanInput;
    public Button hostLanButton;
    public Button joinLanButton;
    public string mainMenuScene = "MainMenu";

    private ConnectionMenu connection;

    private void OnEnable() { ToyUIState.CanvasMenu = true; }
    private void OnDisable() { ToyUIState.CanvasMenu = false; }

    private void Awake()
    {
        ToyUIState.EnsureEventSystem();
        connection = FindFirstObjectByType<ConnectionMenu>();

        hostButton.onClick.AddListener(() => { if (connection != null) connection.HostGame(); });
        joinButton.onClick.AddListener(() => { if (connection != null) { connection.JoinCodeInput = codeInput.text; connection.JoinGame(); } });
        hostLanButton.onClick.AddListener(() => { if (connection != null) connection.HostLan(); });
        joinLanButton.onClick.AddListener(() => { if (connection != null) { connection.LanAddressInput = lanInput.text; connection.JoinLan(); } });
        backButton.onClick.AddListener(() => SceneManager.LoadScene(mainMenuScene));

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void Update()
    {
        string status = connection != null ? connection.Status
            : "No connection found. Start the game from the MainMenu scene.";

        bool show = !string.IsNullOrEmpty(status) && !status.StartsWith("Ready");
        if (messageRoot != null && messageRoot.activeSelf != show) messageRoot.SetActive(show);
        if (show && messageText != null) messageText.text = status;

        bool can = connection != null && connection.IsReady && !connection.IsBusy;
        hostButton.interactable = joinButton.interactable = can;
    }
}
