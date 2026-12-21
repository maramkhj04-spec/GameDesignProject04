using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// The diary page (Canvas). LOCAL only. It opens and closes with the same TAB / diary click as the old journal
/// (it reads TaskUI.JournalOpen). The tasks are rebuilt from TaskManager when something changes.
/// </summary>
public class DiaryUI : MonoBehaviour
{
    public GameObject root;
    public TMP_Text dayTitleText;
    public GameObject lockedRoot;
    public GameObject listRoot;
    public ScrollRect scrollRect;
    public RectTransform content;
    public GameObject rowTemplate;   // inactive: Image "Check" + TMP_Text "Label"
    public Sprite checkedSprite;
    public Sprite emptySprite;
    public Button backButton;
    public Color inkColor = new Color(0.30f, 0.20f, 0.28f);
    public Color doneColor = new Color(0.20f, 0.50f, 0.28f);
    public Color greyColor = new Color(0.50f, 0.45f, 0.45f);

    private string lastSignature;
    private bool lastUnlocked;
    private readonly List<GameObject> rows = new List<GameObject>();

    private void Awake()
    {
        if (root != null) root.SetActive(false);
        if (rowTemplate != null) rowTemplate.SetActive(false);
        if (backButton != null) backButton.onClick.AddListener(TaskUI.CloseJournal);
        ToyUIState.EnsureEventSystem();
    }

    private void OnDisable()
    {
        if (blocking) { blocking = false; ToyUIState.Unblock(); }
    }

    private bool blocking;
    private void Update()
    {
        TaskManager tm = TaskManager.Instance;
        bool open = TaskUI.JournalOpen && tm != null && tm.IsSpawned;
        if (root != null && root.activeSelf != open) root.SetActive(open);

        // The mouse is free while the diary is open (the Back button works)
        if (open && !blocking) { blocking = true; ToyUIState.Block(); }
        else if (!open && blocking) { blocking = false; ToyUIState.Unblock(); }

        if (!open) return;

        bool unlocked = tm.JournalUnlocked;
        if (lockedRoot != null) lockedRoot.SetActive(!unlocked);
        if (listRoot != null) listRoot.SetActive(unlocked);
        if (dayTitleText != null) dayTitleText.text = tm.DayTitle;

        if (!unlocked) return;

        // Mouse wheel scrolls (the mouse is locked while playing)
        if (scrollRect != null && Mouse.current != null)
        {
            float wheel = Mouse.current.scroll.ReadValue().y;
            if (Mathf.Abs(wheel) > 0.01f)
                scrollRect.verticalNormalizedPosition = Mathf.Clamp01(scrollRect.verticalNormalizedPosition + wheel * 0.0015f);
        }

        Rebuild(tm);
    }

    private struct Row { public string text; public int kind; public bool done; public bool secret; }

    private void Rebuild(TaskManager tm)
    {
        var list = new List<Row>();

        if (!string.IsNullOrEmpty(tm.DiaryIntro)) list.Add(new Row { text = tm.DiaryIntro, kind = 1 });

        int group = -1; // 0 = main tasks, 1 = extra tasks
        for (int t = 0; t < tm.TaskCount; t++)
        {
            if (tm.IsTaskHidden(t)) continue;
            TaskDef task = tm.GetTask(t);
            int g = task.isExtraTask ? 1 : 0;
            if (g != group) { group = g; list.Add(new Row { text = g == 0 ? "Main Tasks:" : "Extra Tasks:", kind = 4 }); }
            bool taskDone = tm.IsTaskDone(t);
            list.Add(new Row { text = task.isExtraTask ? "[Extra] " + task.title : task.title, kind = 0, done = taskDone });

            if (task.isExtraTask)
                list.Add(new Row { text = $"Optional: time slows down for {task.rewardSlowSeconds:0} seconds.", kind = 3 });
            if (!string.IsNullOrEmpty(task.diaryText))
                list.Add(new Row { text = task.diaryText, kind = 1 });

            int active = tm.ActiveVisibleStep(t);
            for (int s = 0; s < task.steps.Count; s++)
            {
                TaskStepDef step = task.steps[s];
                if (step.hiddenInJournal) continue;
                bool stepDone = tm.IsStepDone(t, s);
                bool secret = task.revealStepsOneByOne && active >= 0 && s > active;
                string label = secret ? "???" : step.text;
                if (!secret && step.required > 1) label += $"  ({tm.StepProgress(t, s)}/{step.required})";
                list.Add(new Row { text = label, kind = 2, done = stepDone, secret = secret });
                if (!secret && !stepDone && !string.IsNullOrEmpty(step.hint))
                    list.Add(new Row { text = "Tip: " + step.hint, kind = 3 });
            }
        }

        var sb = new StringBuilder();
        foreach (Row r in list) sb.Append(r.kind).Append(r.done ? '1' : '0').Append(r.text).Append('|');
        string signature = sb.ToString();
        if (signature == lastSignature) return;
        lastSignature = signature;

        foreach (GameObject g in rows) if (g != null) Destroy(g);
        rows.Clear();

        foreach (Row r in list) rows.Add(MakeRow(r));
        LayoutRebuilder.ForceRebuildLayoutImmediate(content);
    }

    private GameObject MakeRow(Row r)
    {
        GameObject go = Instantiate(rowTemplate, content);
        go.SetActive(true);

        Image check = go.transform.Find("Check").GetComponent<Image>();
        TMP_Text label = go.transform.Find("Label").GetComponent<TMP_Text>();
        var layout = go.GetComponent<HorizontalLayoutGroup>();
        var checkLayout = check.GetComponent<LayoutElement>();

        label.text = r.text;
        bool hasCheck = r.kind == 0 || r.kind == 2;
        if (r.kind == 4) label.fontStyle = FontStyles.Bold;
        check.gameObject.SetActive(hasCheck);

        int indent = r.kind == 0 || r.kind == 4 ? 0 : 40;
        float size = r.kind == 4 ? 34f : r.kind == 0 ? 30f : r.kind == 2 ? 24f : r.kind == 3 ? 20f : 22f;
        if (layout != null) layout.padding = new RectOffset(indent, 0, r.kind == 0 ? 14 : 2, 2);
        if (checkLayout != null) checkLayout.preferredWidth = checkLayout.preferredHeight = r.kind == 0 ? 34f : 26f;

        check.sprite = r.done ? checkedSprite : emptySprite;
        label.fontSize = size;
        label.color = r.kind == 3 ? greyColor : r.secret ? greyColor : r.done ? doneColor : inkColor;
        return go;
    }
}
