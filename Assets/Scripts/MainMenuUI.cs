using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// The main menu (Canvas): Play (opens the Connection scene), Settings, How to play, Quit.
/// </summary>
public class MainMenuUI : MonoBehaviour
{
    public GameObject mainRoot;
    public Button playButton;
    public Button settingsButton;
    public Button howToPlayButton;
    public Button quitButton;
    public SettingsPanel settings;
    public GameObject howToPlayRoot;
    public Button howToPlayBackButton;
    public string connectionScene = "Connection";

    private void OnEnable() { ToyUIState.CanvasMenu = true; }
    private void OnDisable() { ToyUIState.CanvasMenu = false; }

    private void Awake()
    {
        ToyUIState.EnsureEventSystem();

        // Back from a game: leave the old session and clear the old message
        ConnectionMenu connection = FindFirstObjectByType<ConnectionMenu>();
        if (connection != null) connection.ResetToMenu();

        playButton.onClick.AddListener(() => SceneManager.LoadScene(connectionScene));
        settingsButton.onClick.AddListener(() => { mainRoot.SetActive(false); settings.Open(); });
        howToPlayButton.onClick.AddListener(() => { mainRoot.SetActive(false); howToPlayRoot.SetActive(true); });
        howToPlayBackButton.onClick.AddListener(() => { howToPlayRoot.SetActive(false); mainRoot.SetActive(true); });
        settings.Closed = () => mainRoot.SetActive(true);
        if (quitButton != null) quitButton.onClick.AddListener(Quit);

        howToPlayRoot.SetActive(false);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private static void Quit()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }
}
