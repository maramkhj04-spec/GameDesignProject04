using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The Settings screen (Canvas): Music, Sound effects and Voice sliders and the Quality buttons (Low / Medium / High).
/// Everything is saved by GameSettings. Used by the pause menu and by the main menu.
/// </summary>
public class SettingsPanel : MonoBehaviour
{
    public GameObject root;
    public Slider musicSlider;
    public Slider sfxSlider;
    public Slider voiceSlider;
    public Button[] qualityButtons;      // Low, Medium, High
    public Sprite qualityNormal;
    public Sprite qualitySelected;
    public Button backButton;

    public bool IsOpen => root != null && root.activeSelf;
    public System.Action Closed;

    private bool loading;

    private void Awake()
    {
        if (musicSlider != null) musicSlider.onValueChanged.AddListener(v => { if (!loading) GameSettings.Music = v; });
        if (sfxSlider != null) sfxSlider.onValueChanged.AddListener(v => { if (!loading) GameSettings.Sfx = v; });
        if (voiceSlider != null) voiceSlider.onValueChanged.AddListener(v => { if (!loading) GameSettings.Voice = v; });

        for (int i = 0; i < qualityButtons.Length; i++)
        {
            int level = i;
            qualityButtons[i].onClick.AddListener(() => { GameSettings.Quality = level; RefreshQuality(); });
        }

        if (backButton != null) backButton.onClick.AddListener(Close);
        if (root != null) root.SetActive(false);
    }

    public void Open()
    {
        loading = true;
        if (musicSlider != null) musicSlider.value = GameSettings.Music;
        if (sfxSlider != null) sfxSlider.value = GameSettings.Sfx;
        if (voiceSlider != null) voiceSlider.value = GameSettings.Voice;
        loading = false;
        RefreshQuality();
        root.SetActive(true);
    }

    public void Close()
    {
        if (!IsOpen) return;
        root.SetActive(false);
        Closed?.Invoke();
    }

    private void RefreshQuality()
    {
        for (int i = 0; i < qualityButtons.Length; i++)
        {
            var img = qualityButtons[i].targetGraphic as Image;
            if (img != null) img.sprite = i == GameSettings.Quality ? qualitySelected : qualityNormal;
        }
    }
}
