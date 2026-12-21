using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Everything the player sees about the tasks. Drawn with OnGUI (like the clock), so there is no Canvas to build.
///
///   TAB            : opens / closes the girl's journal (locked until a toy reads the diary on the desk)
///   Mouse wheel    : scrolls the journal
///   Top left       : a small tracker with the next thing to do in every task (after the diary was read)
///   Top center     : messages ("Done: ...", "Task complete: ...")
///   In the world   : a "!" over the diary until it is read, and "[E] Put it here" over the zones
///                    that accept the item the player is carrying
///   Center         : the day result when the alarm rings
///   Extra tasks    : marked "[Extra]" (optional, they give time when they are done)
///
/// Setup: add this to any GameObject in the game scene (for example an empty one called "TaskUI").
/// </summary>
public class TaskUI : MonoBehaviour
{
    [Header("Optional sounds")]
    [SerializeField] private AudioClip messageClip;
    [SerializeField] private AudioClip journalClip;

    [Header("Look")]
    [Tooltip("ON: a small task list stays on the screen (top left) while the journal is closed. OFF: nothing shows until TAB is pressed")]
    [SerializeField] private bool showTrackerWhenClosed = false;
    [SerializeField] private Color paperColor = new Color(0.96f, 0.92f, 0.80f, 0.98f);
    [SerializeField] private Color inkColor = new Color(0.22f, 0.15f, 0.09f);
    [SerializeField] private Color doneColor = new Color(0.18f, 0.5f, 0.24f);

    [Header("World markers")]
    [Tooltip("The key shown over a zone that takes the item you carry. E drops the item you carry. It is NOT the V key (V is the funny voice)")]
    [SerializeField] private string putDownKeyText = "[E]";

    private struct Toast
    {
        public string text;
        public bool good;
        public float time;
    }

    private readonly List<Toast> toasts = new List<Toast>();
    private bool journalOpen;

    // The Canvas diary (DiaryUI) reads this
    public static bool JournalOpen { get; private set; }
    private static TaskUI instance;

    // The Back button of the Canvas diary
    public static void CloseJournal()
    {
        if (instance != null) instance.journalOpen = false;
        JournalOpen = false;
    }
    private float scroll;

    private GUIStyle headerStyle, titleStyle, diaryStyle, stepStyle, hintStyle, smallStyle, toastStyle, resultStyle, markerStyle;

    private static readonly Color Grey = new Color(0.45f, 0.42f, 0.38f);

    private void OnEnable()
    {
        instance = this;
        TaskManager.NotificationReceived += OnNotification;
        TaskManager.JournalOpenRequested += OnJournalOpenRequested;
    }

    private void OnDisable()
    {
        TaskManager.NotificationReceived -= OnNotification;
        TaskManager.JournalOpenRequested -= OnJournalOpenRequested;
    }

    // The player clicked the diary on the desk: show the journal page
    private void OnJournalOpenRequested()
    {
        journalOpen = true;
        scroll = 0f;
        PlayClip(journalClip);
    }

    private void OnNotification(string text, bool good)
    {
        toasts.Add(new Toast { text = text, good = good, time = Time.unscaledTime });
        PlayClip(messageClip);
    }

    private void PlayClip(AudioClip clip)
    {
        Camera cam = ViewCamera();
        if (clip != null && cam != null) GameAudio.PlayAt(clip, cam.transform.position, 1f);
    }

    // The camera that is drawing the game for this player
    public static Camera ViewCamera()
    {
        foreach (Camera c in Camera.allCameras)
            if (c.enabled && c.targetTexture == null) return c;
        return null;
    }

    // >>> NEW (item 5): the title as it is written on the screen. Extra tasks are marked
    private static string TitleOf(TaskDef task)
    {
        return task.isExtraTask ? "[Extra] " + task.title : task.title;
    }

    private void Update()
    {
        TaskManager tm = TaskManager.Instance;
        if (tm == null || !tm.IsSpawned) return;

        if (Keyboard.current != null && Keyboard.current.tabKey.wasPressedThisFrame)
        {
            journalOpen = !journalOpen;
            scroll = 0f;
            PlayClip(journalClip);
        }

        if (journalOpen && Mouse.current != null)
            scroll -= Mouse.current.scroll.ReadValue().y * 0.4f;

        toasts.RemoveAll(t => Time.unscaledTime - t.time > 5f);

        JournalOpen = journalOpen && tm.IsSpawned;
    }

    #region Drawing

    private void OnGUI()
    {
        TaskManager tm = TaskManager.Instance;
        if (tm == null || !tm.IsSpawned) return;

        EnsureStyles();

        // The Canvas UI draws the journal, the messages and the result. Only the world markers stay here
        if (ToyUIState.CanvasHud)
        {
            if (Event.current.type == EventType.Repaint) DrawWorldMarkers(tm);
            return;
        }

        // Work in a 720p-like space so everything scales with the window
        float s = Mathf.Max(0.75f, Screen.height / 720f);
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
        float vw = Screen.width / s;
        float vh = Screen.height / s;

        if (tm.JournalUnlocked && showTrackerWhenClosed && !journalOpen) DrawTracker(tm);
        DrawToasts(vw);
        if (journalOpen) DrawJournal(tm, vw, vh);
        if (tm.Result != DayResult.None) DrawResult(tm, vw, vh);

        GUI.matrix = Matrix4x4.identity;
        GUI.color = Color.white;

        if (Event.current.type == EventType.Repaint) DrawWorldMarkers(tm);
    }

    // ---------- Tracker (top left) ----------

    private void DrawTracker(TaskManager tm)
    {
        float width = 360f;
        int visibleTasks = 0;
        for (int v = 0; v < tm.TaskCount; v++) if (!tm.IsTaskHidden(v)) visibleTasks++;
        float height = 34f + visibleTasks * 46f;
        Rect panel = new Rect(12f, 12f, width, height);
        Fill(panel, new Color(0f, 0f, 0f, 0.5f));

        Text(new Rect(panel.x + 10f, panel.y + 4f, width - 20f, 22f), "TASKS     [TAB] journal", smallStyle, Color.white);

        float y = panel.y + 30f;
        for (int t = 0; t < tm.TaskCount; t++)
        {
            if (tm.IsTaskHidden(t)) continue; // a furniture task that is done is not shown
            TaskDef task = tm.GetTask(t);
            bool done = tm.IsTaskDone(t);

            DrawCheckbox(new Rect(panel.x + 10f, y + 3f, 14f, 14f), done);
            Text(new Rect(panel.x + 32f, y, width - 42f, 20f), TitleOf(task), stepStyle, done ? new Color(0.5f, 1f, 0.55f) : Color.white);

            int active = tm.ActiveVisibleStep(t);
            if (active >= 0)
            {
                TaskStepDef step = task.steps[active];
                string line = step.text;
                if (step.required > 1) line += $"  ({tm.StepProgress(t, active)}/{step.required})";
                Text(new Rect(panel.x + 32f, y + 18f, width - 42f, 20f), line, smallStyle, new Color(1f, 1f, 1f, 0.7f));
            }
            y += 46f;
        }
    }

    // ---------- Messages (top center) ----------

    private void DrawToasts(float vw)
    {
        float y = 14f;
        for (int i = toasts.Count - 1; i >= 0; i--)
        {
            Toast t = toasts[i];
            float age = Time.unscaledTime - t.time;
            float alpha = Mathf.Clamp01(Mathf.Min(age / 0.25f, (5f - age) / 1f));

            Rect box = new Rect(vw * 0.5f - 300f, y, 600f, 36f);
            Fill(box, new Color(0f, 0f, 0f, 0.65f * alpha));

            Color c = t.good ? new Color(0.55f, 1f, 0.6f) : new Color(1f, 0.55f, 0.5f);
            c.a = alpha;
            Text(box, t.text, toastStyle, c);

            y += 42f;
        }
    }

    // ---------- Journal ----------

    private void DrawJournal(TaskManager tm, float vw, float vh)
    {
        // The diary has not been found yet
        if (!tm.JournalUnlocked)
        {
            Rect small = new Rect(vw * 0.5f - 280f, vh * 0.5f - 90f, 560f, 180f);
            Fill(small, paperColor);
            Text(new Rect(small.x + 20f, small.y + 16f, small.width - 40f, 36f), "The journal is locked", headerStyle, inkColor);
            Text(new Rect(small.x + 20f, small.y + 58f, small.width - 40f, 100f),
                 "The girl's diary is on her desk. Look for the glowing book, get up to the desk, look at the book and press the left mouse button. After that, everybody can open the journal with TAB.",
                 diaryStyle, inkColor);
            return;
        }

        Rect panel = new Rect(vw * 0.5f - 340f, 24f, 680f, vh - 48f);
        Fill(new Rect(panel.x - 4f, panel.y - 4f, panel.width + 8f, panel.height + 8f), new Color(0.35f, 0.22f, 0.12f, 0.95f));
        Fill(panel, paperColor);

        Text(new Rect(panel.x + 24f, panel.y + 12f, panel.width - 48f, 36f),
             $"My Diary  -  {tm.DayTitle}", headerStyle, inkColor);
        Fill(new Rect(panel.x + 24f, panel.y + 52f, panel.width - 48f, 2f), new Color(inkColor.r, inkColor.g, inkColor.b, 0.5f));

        Rect clip = new Rect(panel.x + 24f, panel.y + 62f, panel.width - 48f, panel.height - 100f);

        float contentHeight = DrawJournalBody(tm, 0f, 0f, clip.width, false);
        float maxScroll = Mathf.Max(0f, contentHeight - clip.height);
        scroll = Mathf.Clamp(scroll, 0f, maxScroll);

        GUI.BeginGroup(clip);
        DrawJournalBody(tm, 0f, -scroll, clip.width, true);
        GUI.EndGroup();

        string footer = maxScroll > 0f ? "[TAB] close      [Mouse wheel] scroll" : "[TAB] close";
        Text(new Rect(panel.x + 24f, panel.yMax - 32f, panel.width - 48f, 24f), footer, smallStyle, Grey);
    }

    // Draws the diary text and the tasks. With draw = false it only measures the height (for the scrolling)
    private float DrawJournalBody(TaskManager tm, float x, float y, float width, bool draw)
    {
        float startY = y;

        string intro = tm.DiaryIntro;
        if (!string.IsNullOrEmpty(intro))
        {
            float h = diaryStyle.CalcHeight(new GUIContent(intro), width);
            if (draw) Text(new Rect(x, y, width, h), intro, diaryStyle, inkColor);
            y += h + 18f;
        }

        for (int t = 0; t < tm.TaskCount; t++)
        {
            if (tm.IsTaskHidden(t)) continue; // a furniture task that is done is not shown
            TaskDef task = tm.GetTask(t);
            bool taskDone = tm.IsTaskDone(t);

            if (draw)
            {
                DrawCheckbox(new Rect(x, y + 4f, 20f, 20f), taskDone);
                Text(new Rect(x + 30f, y, width - 30f, 28f), TitleOf(task), titleStyle, taskDone ? doneColor : inkColor);
            }
            y += 32f;

            // >>> NEW (item 5): what an extra task gives
            if (task.isExtraTask)
            {
                string reward = $"Extra task (optional): when it is done, time slows down for {task.rewardSlowSeconds:0} seconds.";
                float hr = hintStyle.CalcHeight(new GUIContent(reward), width - 30f);
                if (draw) Text(new Rect(x + 30f, y, width - 30f, hr), reward, hintStyle, doneColor);
                y += hr + 4f;
            }

            if (!string.IsNullOrEmpty(task.diaryText))
            {
                float h = diaryStyle.CalcHeight(new GUIContent(task.diaryText), width - 30f);
                if (draw) Text(new Rect(x + 30f, y, width - 30f, h), task.diaryText, diaryStyle, new Color(inkColor.r, inkColor.g, inkColor.b, 0.85f));
                y += h + 6f;
            }

            int active = tm.ActiveVisibleStep(t);
            for (int s = 0; s < task.steps.Count; s++)
            {
                TaskStepDef step = task.steps[s];
                if (step.hiddenInJournal) continue; // works behind the scenes, not written in the journal
                bool stepDone = tm.IsStepDone(t, s);
                bool secret = task.revealStepsOneByOne && active >= 0 && s > active;

                string label = secret ? "???" : step.text;
                if (!secret && step.required > 1) label += $"   ({tm.StepProgress(t, s)}/{step.required})";

                float h = stepStyle.CalcHeight(new GUIContent(label), width - 64f);
                if (draw)
                {
                    DrawCheckbox(new Rect(x + 34f, y + 3f, 14f, 14f), stepDone);
                    Text(new Rect(x + 58f, y, width - 64f, h), label, stepStyle, stepDone ? doneColor : (secret ? Grey : inkColor));
                }
                y += Mathf.Max(h, 20f) + 2f;

                if (!secret && !stepDone && !string.IsNullOrEmpty(step.hint))
                {
                    float hh = hintStyle.CalcHeight(new GUIContent(step.hint), width - 64f);
                    if (draw) Text(new Rect(x + 58f, y, width - 64f, hh), "Tip: " + step.hint, hintStyle, Grey);
                    y += hh + 4f;
                }
            }

            y += 16f;
        }

        return y - startY;
    }

    // ---------- Day result (center, below the clock's alarm message) ----------

    private void DrawResult(TaskManager tm, float vw, float vh)
    {
        bool success = tm.Result == DayResult.Success;
        Rect box = new Rect(vw * 0.5f - 320f, vh * 0.5f + 120f, 640f, 120f);

        Fill(box, new Color(0f, 0f, 0f, 0.78f));
        Fill(new Rect(box.x, box.y, 8f, box.height), success ? new Color(0.3f, 0.85f, 0.35f) : new Color(0.9f, 0.25f, 0.25f));

        Text(new Rect(box.x, box.y + 8f, box.width, 56f), success ? "DAY COMPLETE!" : "THE DAY FAILED", resultStyle,
             success ? new Color(0.55f, 1f, 0.6f) : new Color(1f, 0.55f, 0.5f));

        // >>> CHANGED (item 5): only the NORMAL tasks count here. Extra tasks are optional
        string line = success
            ? $"All {tm.RequiredTaskCount} main tasks are done. She will love her room!"
            : $"{tm.CompletedRequiredTasks}/{tm.RequiredTaskCount} main tasks done. The day starts again...";
        Text(new Rect(box.x, box.y + 70f, box.width, 34f), line, stepStyle, Color.white);
    }

    // ---------- Helpers ----------

    private static void Fill(Rect r, Color c)
    {
        GUI.color = c;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = Color.white;
    }

    private static void DrawCheckbox(Rect r, bool done)
    {
        Fill(r, new Color(0.22f, 0.15f, 0.09f, 0.9f));
        Fill(new Rect(r.x + 2f, r.y + 2f, r.width - 4f, r.height - 4f), done ? new Color(0.3f, 0.78f, 0.38f) : new Color(1f, 1f, 1f, 0.85f));
    }

    private static void Text(Rect r, string text, GUIStyle style, Color color)
    {
        style.normal.textColor = color;
        GUI.Label(r, text, style);
    }

    private void EnsureStyles()
    {
        if (headerStyle != null) return;

        headerStyle = new GUIStyle(GUI.skin.label) { fontSize = 26, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
        titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
        diaryStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Italic, wordWrap = true, alignment = TextAnchor.UpperLeft };
        stepStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = true, alignment = TextAnchor.UpperLeft };
        hintStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Italic, wordWrap = true, alignment = TextAnchor.UpperLeft };
        smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, alignment = TextAnchor.MiddleLeft };
        toastStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        resultStyle = new GUIStyle(GUI.skin.label) { fontSize = 42, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        markerStyle = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
    }

    #endregion

    #region Markers in the world

    private void DrawWorldMarkers(TaskManager tm)
    {
        Camera cam = ViewCamera();
        if (cam == null) return;

        float pulse = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 4f);

        // The diary: until a toy reads it
        if (!tm.JournalUnlocked && DiaryBook.Instance != null)
            DrawMarker(cam, DiaryBook.Instance.MarkerPosition, "!  Diary", new Color(1f, 0.9f, 0.3f, pulse));

        // Where to put the item the player is carrying (E drops it inside the zone)
        TaskItem carried = LocalCarriedTaskItem();
        if (carried == null) return;

        foreach (DeliveryZone zone in DeliveryZone.All)
        {
            if (zone != null && zone.WantsItem(carried))
                DrawMarker(cam, zone.Center, putDownKeyText + "  " + zone.HintText, new Color(0.45f, 1f, 0.5f, pulse));
        }
    }

    // The task item the local player is holding up right now (null if none)
    private static TaskItem LocalCarriedTaskItem()
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || nm.LocalClient == null || nm.LocalClient.PlayerObject == null) return null;

        Player p = nm.LocalClient.PlayerObject.GetComponent<Player>();
        if (p == null || p.CarriedItem == null || !p.CarriedItem.IsLifted) return null;

        return p.CarriedItem.GetComponent<TaskItem>();
    }

    private void DrawMarker(Camera cam, Vector3 worldPosition, string text, Color color)
    {
        Vector3 screen = cam.WorldToScreenPoint(worldPosition);
        if (screen.z <= 0f) return; // behind the camera

        float x = Mathf.Clamp(screen.x, 120f, Screen.width - 120f);
        float y = Mathf.Clamp(Screen.height - screen.y, 30f, Screen.height - 30f);
        Rect r = new Rect(x - 160f, y - 16f, 320f, 32f);

        markerStyle.normal.textColor = new Color(0f, 0f, 0f, color.a);
        GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, markerStyle);
        markerStyle.normal.textColor = color;
        GUI.Label(r, text, markerStyle);
    }

    #endregion
}