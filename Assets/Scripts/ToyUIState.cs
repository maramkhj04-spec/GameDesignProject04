using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;

/// <summary>
/// Shared UI state (local only).
///   CanvasHud : true while the Canvas HUD exists in the scene. The old OnGUI HUD hides itself then.
///               To go back to the old HUD, just disable the ToyHUD object.
///   Blocking  : true while a menu is open. The mouse is free and a click does not lock it again.
/// </summary>
public static class ToyUIState
{
    public static bool CanvasHud;
    public static bool CanvasMenu; // the Canvas main menu / lobby is in the scene (the old OnGUI ones hide)

    private static int blockers;
    public static bool Blocking => blockers > 0;

    public static void Block()
    {
        blockers++;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    public static void Unblock(bool lockCursor = true)
    {
        blockers = Mathf.Max(0, blockers - 1);
        if (blockers == 0 && lockCursor && SceneManager.GetActiveScene().name != "MainMenu"
            && SceneManager.GetActiveScene().name != "Lobby")
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }

    // Leave the game (host or client) and go to the main menu
    public static void GoToMainMenu(string menuScene = "MainMenu")
    {
        blockers = 0;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        NetworkManager nm = NetworkManager.Singleton;
        if (nm != null && nm.IsListening) nm.Shutdown();
        SceneManager.LoadScene(menuScene);
    }

    // Buttons and sliders need an EventSystem that works with the new Input System
    public static void EnsureEventSystem()
    {
        EventSystem es = Object.FindFirstObjectByType<EventSystem>();
        if (es == null)
        {
            var go = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            return;
        }

        var old = es.GetComponent<StandaloneInputModule>();
        if (old != null) Object.Destroy(old);
        if (es.GetComponent<InputSystemUIInputModule>() == null) es.gameObject.AddComponent<InputSystemUIInputModule>();
    }
}
