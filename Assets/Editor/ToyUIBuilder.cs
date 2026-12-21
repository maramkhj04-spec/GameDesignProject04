#if UNITY_EDITOR
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// One-shot builder for the Toy Together UI. Menu: Toy UI.
///   1 Fix Import Settings   - all UI_Export pictures become Sprites (Single, Full Rect, max 4096)
///   2 Create Fonts          - TextMeshPro font assets from Comfortaa and kindergarten
///   3 Build HUD Prefab      - Assets/UI_Prefabs/ToyHUD.prefab
///   4 Add HUD To Open Scene - puts the prefab in the scene you have open
/// It never touches your scripts or scenes except step 4 (the open scene).
/// </summary>
public static class ToyUIBuilder
{
    const string Export = "Assets/UI_Export";
    const string Typo = "Assets/UI_Export/Typography";
    const string PrefabDir = "Assets/UI_Prefabs";
    const float S = 0.5f; // the pictures are @2x

    // ---------- 1 ----------
    [MenuItem("Toy UI/1 Fix Import Settings")]
    public static void FixImport()
    {
        int n = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { Export }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var ti = AssetImporter.GetAtPath(path) as TextureImporter;
            if (ti == null) continue;

            ti.textureType = TextureImporterType.Sprite;
            ti.spriteImportMode = SpriteImportMode.Single;
            ti.mipmapEnabled = false;
            ti.alphaIsTransparency = true;
            ti.maxTextureSize = 4096;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
            ti.filterMode = FilterMode.Bilinear;

            var st = new TextureImporterSettings();
            ti.ReadTextureSettings(st);
            st.spriteMeshType = SpriteMeshType.FullRect;
            st.spriteAlignment = (int)SpriteAlignment.Center;
            ti.SetTextureSettings(st);

            ti.SaveAndReimport();
            n++;
        }
        Debug.Log($"ToyUI: {n} pictures set to Sprite (Single, Full Rect, max 4096).");
    }

    // ---------- 2 ----------
    [MenuItem("Toy UI/2 Create Fonts")]
    public static void CreateFonts()
    {
        foreach (string f in new[] { "Comfortaa-Light", "Comfortaa-Regular", "Comfortaa-Bold", "kindergarten" })
        {
            string ttf = $"{Typo}/{f}.ttf";
            string asset = $"{Typo}/{f} SDF.asset";
            var font = AssetDatabase.LoadAssetAtPath<Font>(ttf);
            if (font == null) { Debug.LogWarning("ToyUI: font not found: " + ttf); continue; }
            if (AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(asset) != null) continue;

            TMP_FontAsset fa = TMP_FontAsset.CreateFontAsset(font);
            AssetDatabase.CreateAsset(fa, asset);
            fa.atlasTextures[0].name = f + " Atlas";
            AssetDatabase.AddObjectToAsset(fa.atlasTextures[0], fa);
            fa.material.name = f + " Material";
            AssetDatabase.AddObjectToAsset(fa.material, fa);
        }
        AssetDatabase.SaveAssets();
        Debug.Log("ToyUI: TMP font assets are in " + Typo);
    }

    // ---------- helpers ----------
    static Sprite Spr(string name)
    {
        string p = $"{Export}/ui_{name}.png";
        var s = AssetDatabase.LoadAssetAtPath<Sprite>(p);
        if (s == null) s = AssetDatabase.LoadAssetAtPath<Sprite>($"{Export}/{name}.png");
        if (s == null) Debug.LogWarning("ToyUI: missing sprite " + p + " (run step 1 first)");
        return s;
    }

    static TMP_FontAsset Font(string name) =>
        AssetDatabase.LoadAssetAtPath<TMP_FontAsset>($"{Typo}/{name} SDF.asset");

    static RectTransform Rect(string name, Transform parent, Vector2 anchor, Vector2 pos, Vector2 size)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = anchor;
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        return rt;
    }

    static Image Img(string name, Transform parent, Sprite sprite, Vector2 anchor, Vector2 pos, float scale = S)
    {
        Vector2 size = sprite != null ? sprite.rect.size * scale : new Vector2(100, 100);
        var rt = Rect(name, parent, anchor, pos, size);
        var im = rt.gameObject.AddComponent<Image>();
        im.sprite = sprite;
        im.raycastTarget = false;
        return im;
    }

    static TMP_Text Txt(string name, Transform parent, string text, float size, string font, Vector2 pos, Vector2 box,
        TextAlignmentOptions align = TextAlignmentOptions.Center)
    {
        var rt = Rect(name, parent, new Vector2(0.5f, 0.5f), pos, box);
        var t = rt.gameObject.AddComponent<TextMeshProUGUI>();
        t.text = text;
        t.fontSize = size;
        t.alignment = align;
        t.color = new Color(0.30f, 0.20f, 0.28f);
        t.raycastTarget = false;
        t.overflowMode = TextOverflowModes.Ellipsis;
        var f = Font(font);
        if (f != null) t.font = f;
        return t;
    }

    // ---------- 3 ----------
    [MenuItem("Toy UI/3 Build HUD Prefab")]
    public static void BuildHud()
    {
        if (!Directory.Exists(PrefabDir)) Directory.CreateDirectory(PrefabDir);

        if (File.Exists(PrefabDir + "/ToyHUD.prefab") &&
            !EditorUtility.DisplayDialog("Toy UI", "ToyHUD.prefab already exists. Building again REPLACES it and loses your changes. Replace?", "Replace", "Cancel"))
            return;

        var root = new GameObject("ToyHUD", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        var canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 10;
        var scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;
        var hud = root.AddComponent<ToyHUD>();
        Transform r = root.transform;

        // Top-left: health
        var hFrame = Img("Health", r, Spr("hud_health_frame"), new Vector2(0, 1), new Vector2(30, -30));
        hFrame.rectTransform.pivot = new Vector2(0, 1);
        hFrame.rectTransform.anchoredPosition = new Vector2(30, -30);
        var full = Spr("heart_full"); var empty = Spr("heart_empty");
        hud.heartFull = full; hud.heartEmpty = empty;
        hud.hearts = new Image[4];
        for (int i = 0; i < 4; i++)
        {
            var h = Img("Heart" + (i + 1), hFrame.transform, full, new Vector2(0.5f, 0.5f), new Vector2(-90 + i * 60, 0), 0.3f);
            hud.hearts[i] = h;
        }

        // Top-center: time
        var tFrame = Img("Time", r, Spr("hud_time_frame"), new Vector2(0.5f, 1), new Vector2(0, -30));
        tFrame.rectTransform.pivot = new Vector2(0.5f, 1);
        tFrame.rectTransform.anchoredPosition = new Vector2(0, -30);
        hud.dayText = Txt("Day", tFrame.transform, "Day 1", 22, "Comfortaa-Bold", new Vector2(-70, 22), new Vector2(110, 30));
        hud.timeText = Txt("Clock", tFrame.transform, "9:00 AM", 30, "Comfortaa-Bold", new Vector2(40, 22), new Vector2(140, 40));
        hud.alarmText = Txt("Alarm", tFrame.transform, "Set the alarm!", 18, "Comfortaa-Regular", new Vector2(0, -8), new Vector2(220, 26));
        var track = Img("ProgressTrack", tFrame.transform, Spr("slider_track"), new Vector2(0.5f, 0.5f), new Vector2(0, -32), 0.12f);
        hud.progressFill = Img("ProgressFill", track.transform, Spr("slider_fill"), new Vector2(0.5f, 0.5f), Vector2.zero, 0.12f);
        hud.progressFill.type = Image.Type.Filled;
        hud.progressFill.fillMethod = Image.FillMethod.Horizontal;
        hud.progressFill.fillOrigin = 0;

        // Top-right: notifications
        var nFrame = Img("Notify", r, Spr("hud_notify_frame"), new Vector2(1, 1), new Vector2(-30, -30));
        nFrame.rectTransform.pivot = new Vector2(1, 1);
        nFrame.rectTransform.anchoredPosition = new Vector2(-30, -30);
        hud.notifyRoot = nFrame.gameObject;
        hud.notifyText = Txt("Text", nFrame.transform, "", 22, "Comfortaa-Bold", Vector2.zero, new Vector2(440, 90));

        // Center: interaction prompt
        var pFrame = Img("Prompt", r, Spr("hud_interact_frame"), new Vector2(0.5f, 0.5f), new Vector2(0, -170));
        hud.promptRoot = pFrame.gameObject;
        hud.promptText = Txt("Text", pFrame.transform, "", 24, "Comfortaa-Bold", Vector2.zero, new Vector2(300, 80));

        // Bottom-right: ability
        var aFrame = Img("Ability", r, Spr("hud_ability_frame"), new Vector2(1, 0), new Vector2(-30, 30));
        aFrame.rectTransform.pivot = new Vector2(1, 0);
        aFrame.rectTransform.anchoredPosition = new Vector2(-30, 30);
        hud.abilityRoot = aFrame.gameObject;
        var key = Img("Key", aFrame.transform, Spr("hud_ability_key"), new Vector2(0.5f, 0.5f), new Vector2(-95, 0), 0.5f);
        hud.abilityKeyText = Txt("KeyText", key.transform, "F", 30, "Comfortaa-Bold", Vector2.zero, new Vector2(48, 48));
        hud.abilityNameText = Txt("Name", aFrame.transform, "", 22, "Comfortaa-Bold", new Vector2(35, 15), new Vector2(170, 60), TextAlignmentOptions.Left);
        hud.abilityStateText = Txt("State", aFrame.transform, "", 16, "Comfortaa-Regular", new Vector2(35, -35), new Vector2(170, 30), TextAlignmentOptions.Left);

        // Bottom-left: bag
        var bFrame = Img("Bag", r, Spr("hud_inventory_frame"), new Vector2(0, 0), new Vector2(30, 30));
        bFrame.rectTransform.pivot = new Vector2(0, 0);
        bFrame.rectTransform.anchoredPosition = new Vector2(30, 30);
        hud.bagRoot = bFrame.gameObject;
        hud.bagText = Txt("Text", bFrame.transform, "Bag 0/3", 24, "Comfortaa-Bold", new Vector2(10, 0), new Vector2(150, 40));
        Img("BagIcon", bFrame.transform, Spr("icon_bag"), new Vector2(0.5f, 0.5f), new Vector2(-75, 0), 0.22f);

        string path = PrefabDir + "/ToyHUD.prefab";
        PrefabUtility.SaveAsPrefabAsset(root, path);
        Object.DestroyImmediate(root);
        AssetDatabase.SaveAssets();
        Debug.Log("ToyUI: HUD prefab saved: " + path);
    }

    // ---------- 4 ----------
    [MenuItem("Toy UI/4 Add HUD To Open Scene")]
    public static void AddHudToScene()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabDir + "/ToyHUD.prefab");
        if (prefab == null) { Debug.LogError("ToyUI: run step 3 first."); return; }
        if (Object.FindFirstObjectByType<ToyHUD>() != null) { Debug.Log("ToyUI: this scene already has a HUD."); return; }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        Undo.RegisterCreatedObjectUndo(go, "Add ToyHUD");
        Debug.Log("ToyUI: HUD added. Save the scene (Ctrl+S).");
    }
    // ---------- 5 ----------
    static Button MakeButton(string name, Transform parent, Sprite sprite, string label, Vector2 anchor, Vector2 pos, float scale = S)
    {
        Image im = Img(name, parent, sprite, anchor, pos, scale);
        im.raycastTarget = true;
        var b = im.gameObject.AddComponent<Button>();
        b.targetGraphic = im;
        var cb = b.colors;
        cb.highlightedColor = new Color(1f, 1f, 1f, 1f);
        cb.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
        b.colors = cb;
        Txt("Label", im.transform, label, 30, "Comfortaa-Bold", Vector2.zero, im.rectTransform.sizeDelta);
        return b;
    }

    static GameObject NewCanvas(string name, int order)
    {
        var root = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = order;
        var scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;
        return root;
    }

    [MenuItem("Toy UI/5 Build Screens Prefab (Diary + Result)")]
    public static void BuildScreens()
    {
        if (!Directory.Exists(PrefabDir)) Directory.CreateDirectory(PrefabDir);
        if (File.Exists(PrefabDir + "/ToyScreens.prefab") &&
            !EditorUtility.DisplayDialog("Toy UI", "ToyScreens.prefab already exists. Building again REPLACES it and loses your changes. Replace?", "Replace", "Cancel"))
            return;

        var root = NewCanvas("ToyScreens", 20);
        Transform r = root.transform;
        Vector2 C = new Vector2(0.5f, 0.5f);
        Color ink = new Color(0.30f, 0.20f, 0.28f);

        // ===== Diary =====
        var diary = root.AddComponent<DiaryUI>();
        var dRoot = Rect("Diary", r, C, Vector2.zero, new Vector2(1920, 1080));
        diary.root = dRoot.gameObject;
        Img("Panel", dRoot, Spr("panel_diary"), C, Vector2.zero);
        var tag = Img("DayTag", dRoot, Spr("diary_day_tag"), C, new Vector2(0, 455));
        diary.dayTitleText = Txt("DayTitle", tag.transform, "Day 1", 36, "kindergarten", Vector2.zero, new Vector2(320, 80));
        Img("Bunny", dRoot, Spr("diary_bunny"), C, new Vector2(400, 420), 0.35f);

        // locked page
        var locked = Rect("Locked", dRoot, C, new Vector2(20, -20), new Vector2(700, 400));
        diary.lockedRoot = locked.gameObject;
        Txt("Text", locked, "The diary is locked.\nFind the glowing book on the desk and click it.", 34, "kindergarten", Vector2.zero, new Vector2(700, 300));

        // task list (scroll)
        var list = Rect("List", dRoot, C, new Vector2(20, -10), new Vector2(740, 680));
        diary.listRoot = list.gameObject;
        var viewport = Rect("Viewport", list, C, Vector2.zero, new Vector2(740, 680));
        viewport.gameObject.AddComponent<RectMask2D>();
        var content = Rect("Content", viewport, new Vector2(0.5f, 1f), Vector2.zero, new Vector2(740, 100));
        var vlg = content.gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.childControlWidth = true; vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
        vlg.spacing = 4;
        content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        var scroll = list.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport; scroll.content = content;
        scroll.horizontal = false; scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        diary.scrollRect = scroll; diary.content = content;

        // row template (inactive)
        var row = Rect("RowTemplate", content, new Vector2(0.5f, 1f), Vector2.zero, new Vector2(740, 40));
        var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.childControlWidth = true; hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false; hlg.childForceExpandHeight = false;
        hlg.spacing = 12; hlg.childAlignment = TextAnchor.UpperLeft;
        var check = Img("Check", row, Spr("checkbox_empty"), C, Vector2.zero, 0.5f);
        var cl = check.gameObject.AddComponent<LayoutElement>();
        cl.preferredWidth = 30; cl.preferredHeight = 30;
        var label = Txt("Label", row, "Task", 26, "kindergarten", Vector2.zero, new Vector2(600, 30), TextAlignmentOptions.TopLeft);
        label.overflowMode = TextOverflowModes.Overflow;
        label.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
        diary.rowTemplate = row.gameObject;
        diary.checkedSprite = Spr("checkbox_checked");
        diary.emptySprite = Spr("checkbox_empty");
        diary.backButton = Btn("BackButton", dRoot, "btn_purple", "Back", new Vector2(20, -425), 0.35f, 26f);
        Img("DecoStarYellow", dRoot, Spr("deco_star_yellow"), C, new Vector2(230, 440), 0.3f);
        Img("DecoStarTeal", dRoot, Spr("deco_star_teal"), C, new Vector2(370, -380), 0.4f);

        // ===== Result =====
        var res = root.AddComponent<ResultScreen>();

        // success
        var sRoot = NewScreen("Success", r, true);
        res.successRoot = sRoot.gameObject;
        Img("Panel", sRoot, Spr("panel_result"), C, Vector2.zero);
        var gr = Img("Ribbon", sRoot, Spr("ribbon_green"), C, new Vector2(0, 400), 0.4f);
        res.successTitle = Txt("Title", gr.transform, "Success", 46, "Comfortaa-Bold", new Vector2(0, 12), new Vector2(520, 90));
        Img("CheckIcon", sRoot, Spr("icon_check"), C, new Vector2(-250, 120), 0.25f);
        res.successTasks = Txt("Tasks", sRoot, "Tasks Done: 0 / 0", 36, "Comfortaa-Bold", new Vector2(60, 120), new Vector2(420, 60), TextAlignmentOptions.Left);
        Img("ClockIcon", sRoot, Spr("icon_clock"), C, new Vector2(-250, 0), 0.25f);
        res.successTimeLeft = Txt("Time", sRoot, "Time Left:", 36, "Comfortaa-Bold", new Vector2(60, 0), new Vector2(420, 60), TextAlignmentOptions.Left);
        Img("Divider", sRoot, Spr("divider_dashed"), C, new Vector2(0, -110), 0.4f);
        var done = Img("Banner", sRoot, Spr("result_banner"), C, new Vector2(0, -230), 0.5f);
        Txt("Text", done.transform, "You completed all the tasks in time!", 28, "Comfortaa-Bold", Vector2.zero, new Vector2(520, 90));
        Img("DecoStarYellow", sRoot, Spr("deco_star_yellow"), C, new Vector2(-300, -230), 0.35f);
        Img("DecoStarPurple", sRoot, Spr("deco_star_purple"), C, new Vector2(330, -330), 0.4f);

        // fail
        var fRoot = NewScreen("Fail", r, true);
        res.failRoot = fRoot.gameObject;
        Img("Panel", fRoot, Spr("panel_result"), C, Vector2.zero);
        var yr = Img("Ribbon", fRoot, Spr("ribbon_yellow"), C, new Vector2(0, 400), 0.5f);
        res.failTitle = Txt("Title", yr.transform, "Day 1 Failed", 44, "Comfortaa-Bold", new Vector2(0, 8), new Vector2(440, 90));
        var pk = Img("ReasonBanner", fRoot, Spr("result_banner_failed"), C, new Vector2(0, 150));
        Img("AlarmIcon", pk.transform, Spr("icon_alarm"), C, new Vector2(-230, 0), 0.22f);
        res.failReasonTitle = Txt("Title", pk.transform, "Time's Up!", 40, "Comfortaa-Bold", new Vector2(40, 0), new Vector2(420, 80));
        res.failReasonTitle.color = Color.white;
        res.failReasonText = Txt("Reason", fRoot, "", 30, "Comfortaa-Regular", new Vector2(0, 10), new Vector2(720, 110));
        Img("Divider", fRoot, Spr("divider_dashed"), C, new Vector2(0, -70), 0.4f);
        res.failTasks = Txt("Tasks", fRoot, "Tasks done: 0 / 0", 34, "Comfortaa-Bold", new Vector2(0, -120), new Vector2(700, 50));
        res.failRestartText = Txt("Restart", fRoot, "The day starts again soon...", 26, "Comfortaa-Regular", new Vector2(0, -175), new Vector2(700, 40));
        res.mainMenuButton = MakeButton("MainMenuButton", fRoot, Spr("btn_purple"), "Main menu", C, new Vector2(0, -300));

        string path = PrefabDir + "/ToyScreens.prefab";
        PrefabUtility.SaveAsPrefabAsset(root, path);
        Object.DestroyImmediate(root);
        AssetDatabase.SaveAssets();
        Debug.Log("ToyUI: screens prefab saved: " + path);
    }

    [MenuItem("Toy UI/6 Add Screens To Open Scene")]
    public static void AddScreensToScene()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabDir + "/ToyScreens.prefab");
        if (prefab == null) { Debug.LogError("ToyUI: run step 5 first."); return; }
        if (Object.FindFirstObjectByType<DiaryUI>() != null) { Debug.Log("ToyUI: this scene already has the screens."); return; }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        Undo.RegisterCreatedObjectUndo(go, "Add ToyScreens");
        Debug.Log("ToyUI: screens added. Save the scene (Ctrl+S).");
    }
    // ================= Menus: pause, settings, how to play, main menu, lobby =================
    static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
    }

    static Button MakeBtn(string name, Transform parent, Sprite sprite, string label, Vector2 anchor, Vector2 pos, float scale, float fontSize, out TMP_Text text)
    {
        Image im = Img(name, parent, sprite, anchor, pos, scale);
        im.raycastTarget = true;
        var b = im.gameObject.AddComponent<Button>();
        b.targetGraphic = im;
        var cb = b.colors;
        cb.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
        b.colors = cb;
        text = Txt("Label", im.transform, label, fontSize, "Comfortaa-Bold", Vector2.zero, im.rectTransform.sizeDelta);
        return b;
    }

    static Button Btn(string name, Transform parent, string sprite, string label, Vector2 pos, float scale, float fontSize = 30f)
    {
        TMP_Text t;
        return MakeBtn(name, parent, Spr(sprite), label, new Vector2(0.5f, 0.5f), pos, scale, fontSize, out t);
    }

    static RectTransform NewScreen(string name, Transform parent, bool dim)
    {
        var rt = Rect(name, parent, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1920, 1080));
        Stretch(rt);
        if (dim)
        {
            var im = rt.gameObject.AddComponent<Image>();
            var bg = Spr("background");
            if (bg != null) { im.sprite = bg; im.color = new Color(1f, 1f, 1f, 0.6f); } // ui_background, low opacity
            else im.color = new Color(0f, 0f, 0f, 0.5f);
            im.raycastTarget = true; // clicks do not go through the screen
        }
        return rt;
    }

    static Slider MakeSlider(string name, Transform parent, Vector2 pos)
    {
        Vector2 C = new Vector2(0.5f, 0.5f);
        var rt = Rect(name, parent, C, pos, new Vector2(420, 30));
        var bg = Rect("Background", rt, C, Vector2.zero, Vector2.zero); Stretch(bg);
        var bgi = bg.gameObject.AddComponent<Image>(); bgi.sprite = Spr("slider_track");

        var fillArea = Rect("Fill Area", rt, C, Vector2.zero, Vector2.zero); Stretch(fillArea);
        var fill = Rect("Fill", fillArea, C, Vector2.zero, Vector2.zero); Stretch(fill);
        var fi = fill.gameObject.AddComponent<Image>(); fi.sprite = Spr("slider_fill");

        var handleArea = Rect("Handle Slide Area", rt, C, Vector2.zero, Vector2.zero); Stretch(handleArea);
        var handle = Rect("Handle", handleArea, C, Vector2.zero, new Vector2(40, 40));
        var hi = handle.gameObject.AddComponent<Image>(); hi.sprite = Spr("slider_handle");

        var sl = rt.gameObject.AddComponent<Slider>();
        sl.fillRect = fill; sl.handleRect = handle; sl.targetGraphic = hi;
        sl.direction = Slider.Direction.LeftToRight;
        sl.minValue = 0f; sl.maxValue = 1f; sl.value = 1f;
        return sl;
    }

    static TMP_InputField MakeInput(string name, Transform parent, Vector2 anchor, Vector2 pos, string placeholder, float scale, string startText = "")
    {
        Image img = Img(name, parent, Spr("input_field"), anchor, pos, scale);
        img.raycastTarget = true;
        Vector2 C = new Vector2(0.5f, 0.5f);
        var area = Rect("Text Area", img.transform, C, Vector2.zero, Vector2.zero); Stretch(area);
        area.offsetMin = new Vector2(24, 6); area.offsetMax = new Vector2(-24, -6);
        area.gameObject.AddComponent<RectMask2D>();
        var ph = Txt("Placeholder", area, placeholder, 26, "Comfortaa-Regular", Vector2.zero, Vector2.zero, TextAlignmentOptions.Left);
        Stretch(ph.rectTransform); ph.color = new Color(0.55f, 0.45f, 0.5f); ph.fontStyle = FontStyles.Italic;
        var tx = Txt("Text", area, startText, 28, "Comfortaa-Bold", Vector2.zero, Vector2.zero, TextAlignmentOptions.Left);
        Stretch(tx.rectTransform);
        var input = img.gameObject.AddComponent<TMP_InputField>();
        input.textViewport = area; input.textComponent = tx; input.placeholder = ph; input.targetGraphic = img;
        input.text = startText;
        return input;
    }

    static SettingsPanel BuildSettings(Transform parent)
    {
        Vector2 C = new Vector2(0.5f, 0.5f);
        var sp = NewScreen("Settings", parent, true);
        var panel = Img("Panel", sp, Spr("panel_small"), C, Vector2.zero, 0.4f);
        var rib = Img("Ribbon", sp, Spr("ribbon_yellow"), C, new Vector2(0, 330), 0.45f);
        Txt("Title", rib.transform, "Settings", 44, "Comfortaa-Bold", new Vector2(0, 8), new Vector2(420, 90));

        Img("DecoButton", sp, Spr("deco_button"), C, new Vector2(-450, 300), 0.3f);
        Img("DecoStarPurple", sp, Spr("deco_star_purple"), C, new Vector2(-390, 350), 0.3f);
        Img("DecoButtonSmall", sp, Spr("deco_button"), C, new Vector2(465, -60), 0.18f);
        Img("DecoStarTeal", sp, Spr("deco_star_teal"), C, new Vector2(420, -290), 0.4f);

        var comp = sp.gameObject.AddComponent<SettingsPanel>();
        comp.root = sp.gameObject;

        string[] icons = { "icon_music", "icon_SFX", "icon_Voice" };
        string[] names = { "Music", "Sound effects", "Voice" };
        Slider[] sliders = new Slider[3];
        for (int i = 0; i < 3; i++)
        {
            float y = 190 - i * 100;
            Img(names[i] + "Icon", sp, Spr(icons[i]), C, new Vector2(-380, y), 0.4f);
            Txt(names[i] + "Label", sp, names[i], 32, "Comfortaa-Bold", new Vector2(-190, y), new Vector2(260, 50), TextAlignmentOptions.Left);
            sliders[i] = MakeSlider(names[i] + "Slider", sp, new Vector2(150, y));
        }
        comp.musicSlider = sliders[0]; comp.sfxSlider = sliders[1]; comp.voiceSlider = sliders[2];

        Txt("QualityLabel", sp, "Quality", 32, "Comfortaa-Bold", new Vector2(-300, -120), new Vector2(200, 50), TextAlignmentOptions.Left);
        string[] q = { "Low", "Medium", "High" };
        comp.qualityButtons = new Button[3];
        for (int i = 0; i < 3; i++)
            comp.qualityButtons[i] = Btn("Quality" + q[i], sp, "btn_quality", q[i], new Vector2(-90 + i * 180, -120), 0.4f, 26f);
        comp.qualityNormal = Spr("btn_quality");
        comp.qualitySelected = Spr("btn_quality_selected");

        comp.backButton = Btn("BackButton", sp, "btn_purple", "Back", new Vector2(0, -270), 0.4f);
        return comp;
    }

    static GameObject BuildHowTo(Transform parent, out Button back)
    {
        Vector2 C = new Vector2(0.5f, 0.5f);
        var hp = NewScreen("HowToPlay", parent, true);
        Img("Picture", hp, Spr("howtoplay_full"), C, new Vector2(0, 40), 0.36f);
        back = Btn("BackButton", hp, "btn_purple", "Back", new Vector2(0, -470), 0.4f);
        return hp.gameObject;
    }

    [MenuItem("Toy UI/7 Build Menu Prefabs (Pause, Main Menu, Lobby)")]
    public static void BuildMenus()
    {
        if (!Directory.Exists(PrefabDir)) Directory.CreateDirectory(PrefabDir);
        foreach (string n in new[] { "ToyPause", "ToyMainMenu", "ToyConnection", "ToyLobby" })
            if (File.Exists($"{PrefabDir}/{n}.prefab") &&
                !EditorUtility.DisplayDialog("Toy UI", n + ".prefab already exists. Building again REPLACES it and loses your changes. Replace all four?", "Replace", "Cancel"))
                return;

        Vector2 C = new Vector2(0.5f, 0.5f);

        // ---------- Pause ----------
        {
            var root = NewCanvas("ToyPause", 30);
            var pm = root.AddComponent<PauseMenu>();
            var pr = NewScreen("Pause", root.transform, true);
            Img("Panel", pr, Spr("panel_small"), C, Vector2.zero, 0.35f);
            var rib = Img("Ribbon", pr, Spr("ribbon_yellow"), C, new Vector2(0, 300), 0.4f);
            Txt("Title", rib.transform, "Paused", 44, "Comfortaa-Bold", new Vector2(0, 8), new Vector2(380, 80));
            pm.pauseRoot = pr.gameObject;
            Img("DecoButton", pr, Spr("deco_button"), C, new Vector2(-385, 270), 0.28f);
            Img("DecoStarYellow", pr, Spr("deco_star_yellow"), C, new Vector2(390, -240), 0.3f);
            pm.resumeButton = Btn("ResumeButton", pr, "btn_pink", "Resume", new Vector2(0, 130), 0.33f, 28f);
            pm.settingsButton = Btn("SettingsButton", pr, "btn_peach", "Settings", new Vector2(0, 40), 0.3f, 28f);
            pm.howToPlayButton = Btn("HowToPlayButton", pr, "btn_peach", "How to play", new Vector2(0, -45), 0.3f, 28f);
            pm.mainMenuButton = Btn("LeaveGameButton", pr, "btn_peach", "Leave game", new Vector2(0, -130), 0.3f, 28f);
            pm.settings = BuildSettings(root.transform);
            Button back;
            pm.howToPlayRoot = BuildHowTo(root.transform, out back);
            pm.howToPlayBackButton = back;
            PrefabUtility.SaveAsPrefabAsset(root, PrefabDir + "/ToyPause.prefab");
            Object.DestroyImmediate(root);
        }

        // ---------- Main menu (logo, Play, Settings, How to play, Quit) ----------
        {
            var root = NewCanvas("ToyMainMenu", 5);
            var mm = root.AddComponent<MainMenuUI>();
            var mr = NewScreen("Main", root.transform, false);
            mm.mainRoot = mr.gameObject;
            Img("Logo", mr, Spr("logo_toytogether"), C, new Vector2(0, 280), 0.4f);
            mm.playButton = Btn("PlayButton", mr, "btn_pink", "Play", new Vector2(0, 60), 0.4f, 36f);
            mm.settingsButton = Btn("SettingsButton", mr, "btn_yellow", "Settings", new Vector2(0, -40), 0.4f, 36f);
            mm.howToPlayButton = Btn("HowToPlayButton", mr, "btn_green", "How to play", new Vector2(0, -140), 0.4f, 36f);
            mm.quitButton = Btn("QuitButton", mr, "btn_blue", "Quit", new Vector2(0, -240), 0.4f, 36f);
            mm.settings = BuildSettings(root.transform);
            Button back;
            mm.howToPlayRoot = BuildHowTo(root.transform, out back);
            mm.howToPlayBackButton = back;
            PrefabUtility.SaveAsPrefabAsset(root, PrefabDir + "/ToyMainMenu.prefab");
            Object.DestroyImmediate(root);
        }

        // ---------- Connection (Host, Join, code, Back, message banner) ----------
        {
            var root = NewCanvas("ToyConnection", 5);
            var cu = root.AddComponent<ConnectionUI>();
            var cr = NewScreen("Connection", root.transform, false);
            Img("Panel", cr, Spr("panel_small"), C, Vector2.zero, 0.4f);
            var rib = Img("Ribbon", cr, Spr("ribbon_yellow"), C, new Vector2(0, 330), 0.45f);
            Txt("Title", rib.transform, "Connection", 44, "Comfortaa-Bold", new Vector2(0, 8), new Vector2(420, 90));
            Img("DecoButton", cr, Spr("deco_button"), C, new Vector2(-450, 300), 0.3f);
            Img("DecoStarTeal", cr, Spr("deco_star_teal"), C, new Vector2(430, -140), 0.4f);
            cu.hostButton = Btn("HostButton", cr, "btn_pink", "Host", new Vector2(-170, 120), 0.4f, 36f);
            cu.joinButton = Btn("JoinButton", cr, "btn_pink", "Join", new Vector2(170, 120), 0.4f, 36f);
            cu.codeInput = MakeInput("CodeInput", cr, C, new Vector2(0, -20), "Join code", 0.4f);
            cu.backButton = Btn("BackButton", cr, "btn_purple", "Back", new Vector2(-250, -250), 0.4f);
            var frame = Img("Message", cr, Spr("connection_error_frame"), C, new Vector2(190, -250), 0.4f);
            cu.messageRoot = frame.gameObject;
            cu.messageText = Txt("Text", frame.transform, "", 20, "Comfortaa-Bold", Vector2.zero, new Vector2(320, 70));

            // LAN (no internet) group, bottom left of the screen
            var lan = Rect("LAN", cr, new Vector2(0, 0), new Vector2(30, 30), new Vector2(420, 170));
            lan.pivot = new Vector2(0, 0);
            Txt("Label", lan, "No internet (LAN / same computer)", 22, "Comfortaa-Regular", new Vector2(0, 62), new Vector2(420, 30), TextAlignmentOptions.Left);
            cu.lanInput = MakeInput("LanInput", lan, C, new Vector2(0, 8), "Host IP address", 0.28f, "127.0.0.1");
            cu.hostLanButton = Btn("HostLanButton", lan, "btn_teal", "Host LAN", new Vector2(-100, -55), 0.25f, 22f);
            cu.joinLanButton = Btn("JoinLanButton", lan, "btn_teal", "Join LAN", new Vector2(100, -55), 0.25f, 22f);

            PrefabUtility.SaveAsPrefabAsset(root, PrefabDir + "/ToyConnection.prefab");
            Object.DestroyImmediate(root);
        }

        // ---------- Lobby ----------
        {
            var root = NewCanvas("ToyLobby", 5);
            var lu = root.AddComponent<LobbyUI>();
            Transform r = root.transform;

            // players banner, top left
            var pb = Img("PlayersBanner", r, Spr("result_banner"), new Vector2(0, 1), new Vector2(30, -30));
            pb.rectTransform.pivot = new Vector2(0, 1);
            pb.rectTransform.anchoredPosition = new Vector2(30, -30);
            pb.rectTransform.sizeDelta = new Vector2(420, 250);
            lu.playersTitle = Txt("Title", pb.transform, "Players: 1 / 4", 34, "Comfortaa-Bold", new Vector2(0, 90), new Vector2(380, 50));
            lu.playersList = Txt("List", pb.transform, "", 28, "Comfortaa-Regular", new Vector2(0, -25), new Vector2(380, 160), TextAlignmentOptions.TopLeft);

            // code, top right
            var cb = Img("CodeBanner", r, Spr("result_banner"), new Vector2(1, 1), new Vector2(-30, -30));
            cb.rectTransform.pivot = new Vector2(1, 1);
            cb.rectTransform.anchoredPosition = new Vector2(-30, -30);
            cb.rectTransform.sizeDelta = new Vector2(380, 130);
            lu.codeRoot = cb.gameObject;
            lu.codeText = Txt("Code", cb.transform, "Code: ", 28, "Comfortaa-Bold", new Vector2(0, 28), new Vector2(350, 50));
            lu.copyButton = Btn("CopyButton", cb.transform, "btn_peach", "Copy", new Vector2(0, -28), 0.2f, 22f);

            // status + READY, bottom center
            var st = Img("Status", r, Spr("hud_notify_frame"), new Vector2(0.5f, 0), new Vector2(0, 210), 0.4f);
            st.rectTransform.pivot = new Vector2(0.5f, 0);
            st.rectTransform.anchoredPosition = new Vector2(0, 210);
            lu.statusText = Txt("Text", st.transform, "", 24, "Comfortaa-Bold", Vector2.zero, new Vector2(380, 80));

            TMP_Text rl;
            var rb = MakeBtn("ReadyButton", r, Spr("btn_green"), "READY", new Vector2(0.5f, 0), new Vector2(0, 60), 0.55f, 40f, out rl);
            rb.image.rectTransform.pivot = new Vector2(0.5f, 0);
            rb.image.rectTransform.anchoredPosition = new Vector2(0, 60);
            lu.readyButton = rb; lu.readyLabel = rl; lu.readyImage = rb.image;
            lu.readySprite = Spr("btn_green"); lu.cancelSprite = Spr("btn_pink");

            PrefabUtility.SaveAsPrefabAsset(root, PrefabDir + "/ToyLobby.prefab");
            Object.DestroyImmediate(root);
        }

        AssetDatabase.SaveAssets();
        EnsureSceneInBuild("Assets/Scenes/Connection.unity");
        Debug.Log("ToyUI: Pause, Main Menu, Connection and Lobby prefabs saved in " + PrefabDir);
    }

    static T AddPrefab<T>(string prefabName) where T : Object
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/{prefabName}.prefab");
        if (prefab == null) { Debug.LogError("ToyUI: run step 7 first."); return null; }
        var existing = Object.FindFirstObjectByType<T>();
        if (existing != null) { Debug.Log($"ToyUI: this scene already has {prefabName}."); return null; }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        Undo.RegisterCreatedObjectUndo(go, "Add " + prefabName);
        Debug.Log($"ToyUI: {prefabName} added. Save the scene (Ctrl+S).");
        return go.GetComponent<T>();
    }

    // The Connection scene must be in the Build Settings list (the main menu loads it)
    static void EnsureSceneInBuild(string path)
    {
        if (!File.Exists(path)) return;
        var list = EditorBuildSettings.scenes.ToList();
        if (list.Any(sc => sc.path == path)) return;
        list.Add(new EditorBuildSettingsScene(path, true));
        EditorBuildSettings.scenes = list.ToArray();
        Debug.Log("ToyUI: added " + path + " to the Build Settings scene list.");
    }

    [MenuItem("Toy UI/8 Add Pause Menu To Open Scene")]
    public static void AddPause() { AddPrefab<PauseMenu>("ToyPause"); }

    [MenuItem("Toy UI/9 Add Main Menu To Open Scene")]
    public static void AddMainMenu() { AddPrefab<MainMenuUI>("ToyMainMenu"); }

    [MenuItem("Toy UI/11 Add Connection UI To Open Scene")]
    public static void AddConnection() { AddPrefab<ConnectionUI>("ToyConnection"); }

    [MenuItem("Toy UI/10 Add Lobby UI To Open Scene")]
    public static void AddLobby()
    {
        AddPrefab<LobbyUI>("ToyLobby");

        // the lobby stage labels use Comfortaa
        var stage = Object.FindFirstObjectByType<LobbyStage>();
        if (stage != null)
        {
            var so = new SerializedObject(stage);
            var prop = so.FindProperty("labelFont");
            if (prop != null)
            {
                prop.objectReferenceValue = AssetDatabase.LoadAssetAtPath<Font>(Typo + "/Comfortaa-Bold.ttf");
                so.ApplyModifiedProperties();
                Debug.Log("ToyUI: LobbyStage label font set to Comfortaa-Bold.");
            }
        }
    }
}
#endif
