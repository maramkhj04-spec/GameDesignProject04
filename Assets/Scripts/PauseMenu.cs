using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// The pause menu (Canvas). Esc opens it. LOCAL only: in multiplayer the game keeps running for everybody,
/// this only frees YOUR mouse and shows the menu. Resume, Settings, How to play, Main menu (leaves the game).
/// </summary>
public class PauseMenu : MonoBehaviour
{
    public GameObject pauseRoot;
    public Button resumeButton;
    public Button settingsButton;
    public Button howToPlayButton;
    public Button mainMenuButton;
    public SettingsPanel settings;
    public GameObject howToPlayRoot;
    public Button howToPlayBackButton;
    public string mainMenuScene = "MainMenu";

    private bool open;

    private void Awake()
    {
        ToyUIState.EnsureEventSystem();

        resumeButton.onClick.AddListener(Resume);
        settingsButton.onClick.AddListener(() => { pauseRoot.SetActive(false); settings.Open(); });
        howToPlayButton.onClick.AddListener(() => { pauseRoot.SetActive(false); howToPlayRoot.SetActive(true); });
        mainMenuButton.onClick.AddListener(() => { open = false; ToyUIState.GoToMainMenu(mainMenuScene); });
        howToPlayBackButton.onClick.AddListener(() => { howToPlayRoot.SetActive(false); pauseRoot.SetActive(true); });
        settings.Closed = () => pauseRoot.SetActive(true);

        pauseRoot.SetActive(false);
        howToPlayRoot.SetActive(false);
    }

    private void OnDisable()
    {
        if (open) { open = false; ToyUIState.Unblock(); }
    }

    private void Update()
    {
        if (Keyboard.current == null || !Keyboard.current.escapeKey.wasPressedThisFrame) return;

        if (!open) { Open(); return; }

        // Esc inside a sub screen goes back, Esc on the pause screen resumes
        if (settings.IsOpen) settings.Close();
        else if (howToPlayRoot.activeSelf) { howToPlayRoot.SetActive(false); pauseRoot.SetActive(true); }
        else Resume();
    }

    private void Open()
    {
        // The result screen (fail) has its own free mouse, don't open on top of it
        TaskManager tm = TaskManager.Instance;
        if (tm != null && tm.IsSpawned && tm.Result == DayResult.Failed) return;

        open = true;
        ToyUIState.Block();
        pauseRoot.SetActive(true);
    }

    private void Resume()
    {
        if (!open) return;
        open = false;
        pauseRoot.SetActive(false);
        howToPlayRoot.SetActive(false);
        if (settings.IsOpen) settings.Close();
        pauseRoot.SetActive(false);
        ToyUIState.Unblock();
    }
}
