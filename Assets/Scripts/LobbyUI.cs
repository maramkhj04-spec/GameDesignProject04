using System.Text;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The lobby screen (Canvas). LOCAL only. It READS LobbyManager (the server sends the player list) and
/// the READY button asks the server through LobbyManager.RequestReady.
///   Top left : a small banner with the number of players and the toy name of each player.
///   Top right: the join code (with a Copy button).
///   Bottom   : the status ("Waiting for players", "Starting in 3...") and the green READY button.
/// The toy of player number i is the same one the lobby stage shows: Giraffe, Fairy, Robot, Bunny.
/// </summary>
public class LobbyUI : MonoBehaviour
{
    public static readonly string[] ToyNames = { "Giraffe", "Fairy", "Robot", "Bunny" };

    public TMP_Text playersTitle;
    public TMP_Text playersList;
    public GameObject codeRoot;
    public TMP_Text codeText;
    public Button copyButton;
    public TMP_Text statusText;
    public Button readyButton;
    public TMP_Text readyLabel;
    public Image readyImage;
    public Sprite readySprite;      // green
    public Sprite cancelSprite;     // pink

    private void OnEnable() { ToyUIState.CanvasMenu = true; }
    private void OnDisable() { ToyUIState.CanvasMenu = false; }

    private void Awake()
    {
        ToyUIState.EnsureEventSystem();
        readyButton.onClick.AddListener(() =>
        {
            LobbyManager lm = LobbyManager.Instance;
            if (lm != null) lm.RequestReady(!lm.LocalReady);
        });
        if (copyButton != null) copyButton.onClick.AddListener(() => GUIUtility.systemCopyBuffer = ConnectionMenu.CurrentJoinCode);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void Update()
    {
        LobbyManager lm = LobbyManager.Instance;
        NetworkManager nm = NetworkManager.Singleton;
        if (lm == null || nm == null) return;

        ulong[] ids = lm.PlayerIds;
        bool[] ready = lm.PlayerReady;
        int max = ConnectionMenu.CurrentSession != null ? ConnectionMenu.CurrentSession.MaxPlayers : 4;

        if (playersTitle != null) playersTitle.text = $"Players: {ids.Length} / {max}";

        if (playersList != null)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < ids.Length; i++)
            {
                string toy = i < ToyNames.Length ? ToyNames[i] : "Player " + (i + 1);
                string tag = ids[i] == nm.LocalClientId ? " (you)" : ids[i] == NetworkManager.ServerClientId ? " (host)" : "";
                bool r = i < ready.Length && ready[i];
                sb.Append(i + 1).Append(". ").Append(toy).Append(tag).Append(r ? "  - ready" : "").Append('\n');
            }
            playersList.text = sb.ToString();
        }

        string code = ConnectionMenu.CurrentJoinCode;
        if (codeRoot != null) codeRoot.SetActive(!string.IsNullOrEmpty(code));
        if (codeText != null) codeText.text = code != null && code.StartsWith("LAN") ? "LAN game" : "Code: " + code;

        int countdown = lm.Countdown;
        if (statusText != null)
        {
            if (countdown >= 0) statusText.text = $"Starting in {countdown}...";
            else if (ids.Length < lm.MinPlayers) statusText.text = $"Waiting for players ({ids.Length}/{lm.MinPlayers})";
            else statusText.text = "The game starts when everybody is ready";
        }

        bool me = lm.LocalReady;
        if (readyLabel != null) readyLabel.text = me ? "Cancel" : "READY";
        if (readyImage != null && readySprite != null && cancelSprite != null) readyImage.sprite = me ? cancelSprite : readySprite;
    }
}
