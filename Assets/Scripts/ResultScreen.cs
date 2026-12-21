using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The day result screens (Canvas). LOCAL only, it just READS TaskManager and GameClock.
/// Success: tasks done / all tasks and the time left. Fail: the reason, tasks done and a Main menu button.
/// </summary>
public class ResultScreen : MonoBehaviour
{
    [Header("Success")]
    public GameObject successRoot;
    public TMP_Text successTitle;
    public TMP_Text successTasks;
    public TMP_Text successTimeLeft;

    [Header("Fail")]
    public GameObject failRoot;
    public TMP_Text failTitle;
    public TMP_Text failReasonTitle;
    public TMP_Text failReasonText;
    public TMP_Text failTasks;
    public TMP_Text failRestartText;
    public Button mainMenuButton;
    public string mainMenuScene = "MainMenu";

    private bool blocking;

    private void Awake()
    {
        if (successRoot != null) successRoot.SetActive(false);
        if (failRoot != null) failRoot.SetActive(false);
        if (mainMenuButton != null) mainMenuButton.onClick.AddListener(() => ToyUIState.GoToMainMenu(mainMenuScene));
    }

    private void OnDisable()
    {
        if (blocking) { blocking = false; ToyUIState.Unblock(); }
    }

    private DayResult lastResultPlayed = DayResult.None;

    private void Update()
    {
        TaskManager tm = TaskManager.Instance;
        DayResult result = tm != null && tm.IsSpawned ? tm.Result : DayResult.None;

        bool success = result == DayResult.Success;
        bool failed = result == DayResult.Failed;

        // Jingle once, when the result screen appears (files: result_success, result_fail)
        if (result != lastResultPlayed)
        {
            lastResultPlayed = result;
            if (success) SoundBank.Play2D("result_success");
            else if (failed) SoundBank.Play2D("result_fail");
        }

        if (successRoot != null && successRoot.activeSelf != success) successRoot.SetActive(success);
        if (failRoot != null && failRoot.activeSelf != failed) failRoot.SetActive(failed);

        // The mouse is free while the fail screen is on (for the Main menu button)
        if (failed && !blocking) { blocking = true; ToyUIState.Block(); }
        else if (!failed && blocking) { blocking = false; ToyUIState.Unblock(); }

        if (tm == null || result == DayResult.None) return;

        GameClock clock = GameClock.Instance;
        int day = clock != null ? clock.Day : 1;
        string tasks = $"{tm.CompletedRequiredTasks} / {tm.RequiredTaskCount}";

        if (success)
        {
            if (successTitle != null) successTitle.text = "Success";
            if (successTasks != null) successTasks.text = $"Tasks Done: {tasks}";
            if (successTimeLeft != null && clock != null)
                successTimeLeft.text = "Time Left: " + FormatLeft(clock.AlarmMinutes - clock.Minutes);
        }
        else
        {
            if (failTitle != null) failTitle.text = $"Day {day} Failed";
            if (failTasks != null) failTasks.text = $"Tasks done: {tasks}";
            if (failRestartText != null) failRestartText.text = "The day starts again soon...";

            string title, text;
            switch (tm.Reason)
            {
                case FailReason.AlarmNotSet:
                    title = "Alarm not set!"; text = "Nobody set the alarm before the time ran out."; break;
                case FailReason.AllThrownOut:
                    title = "Everyone is outside!"; text = "Every toy was thrown out of the house."; break;
                case FailReason.AllKilled:
                    title = "Everyone is down!"; text = "The cat got all the toys."; break;
                default:
                    title = "Time's Up!"; text = "The alarm rang before the room was ready."; break;
            }
            if (failReasonTitle != null) failReasonTitle.text = title;
            if (failReasonText != null) failReasonText.text = text;
        }
    }

    private static string FormatLeft(float minutes)
    {
        int m = Mathf.Max(0, Mathf.RoundToInt(minutes));
        int h = m / 60;
        m %= 60;
        if (h > 0) return $"{h}h {m:00}m";
        return $"{m} min";
    }
}
