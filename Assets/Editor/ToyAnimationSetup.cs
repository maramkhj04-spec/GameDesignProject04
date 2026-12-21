using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Menu: Toy Anim / Toys Setup Prefabs
///   - Game prefabs (Bunny, Fairy, Giraffe): Animator with the game controller on the MODEL child + ToyAnimator on the root.
///   - Lobby prefabs (LobbyFairy, LobbyRobot): creates a lobby controller (idle) and puts an Animator on the MODEL child.
///   - Makes idle / walk clips loop.
/// The Robot GAME prefab is NOT touched (it is being set up in the other chat).
/// Backups are in D:\UIDesign\Toys_Backup. Safe to run again.
/// </summary>
public static class ToyAnimationSetup
{
    private const string Prefabs = "Assets/Prefabs/";
    private const string Chars = "Assets/Assets/character/";

    [MenuItem("Toy Anim/Toys Setup Prefabs")]
    public static void Run()
    {
        SetupGame("Bunny", Chars + "Bunny/Bunny.controller");
        SetupGame("Fairy", Chars + "Fairy/Fairy.controller");
        SetupGame("Giraffe", Chars + "Giraffe/Giraffe.controller");

        SetupLobby("Lobbyprefabs/LobbyFairy", Chars + "Fairy/Fairy.controller", Chars + "Fairy/FairyLobby.controller", "looby_idel");
        SetupLobby("Lobbyprefabs/LobbyRobot", Chars + "Robot/Robot.controller", Chars + "Robot/RobotLobby.controller", "idel");

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("ToyAnim: toys setup finished.");
    }

    private static void SetupGame(string prefabName, string controllerPath)
    {
        RuntimeAnimatorController controller = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(controllerPath);
        if (controller == null) { Debug.LogError("ToyAnim: controller not found: " + controllerPath); return; }

        SetLoops(controller, "idle", "idel", "walk", "waking");

        string path = Prefabs + prefabName + ".prefab";
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            Player player = root.GetComponent<Player>();
            if (player == null) { Debug.LogError("ToyAnim: no Player on " + prefabName); return; }

            Animator modelAnimator = PutAnimator(root, controller);
            if (modelAnimator == null) return;

            ToyAnimator toy = root.GetComponent<ToyAnimator>();
            if (toy == null) toy = root.AddComponent<ToyAnimator>();
            SerializedObject so = new SerializedObject(toy);
            so.FindProperty("player").objectReferenceValue = player;
            so.FindProperty("animator").objectReferenceValue = modelAnimator;
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, path);
            Debug.Log($"ToyAnim: {prefabName} ready (Animator on '{modelAnimator.name}', ToyAnimator on the root).");
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    private static void SetupLobby(string prefabName, string gameControllerPath, string lobbyControllerPath, string idleKey)
    {
        RuntimeAnimatorController game = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(gameControllerPath);
        if (game == null) { Debug.LogError("ToyAnim: controller not found: " + gameControllerPath); return; }

        AnimationClip idle = game.animationClips.FirstOrDefault(c => c != null && c.name.ToLowerInvariant().Contains(idleKey));
        if (idle == null) { Debug.LogError($"ToyAnim: no clip with '{idleKey}' for {prefabName}"); return; }

        AnimatorController lobby = AssetDatabase.LoadAssetAtPath<AnimatorController>(lobbyControllerPath);
        if (lobby == null)
        {
            lobby = AnimatorController.CreateAnimatorControllerAtPath(lobbyControllerPath);
            AnimatorState state = lobby.layers[0].stateMachine.AddState(idle.name);
            state.motion = idle;
            lobby.layers[0].stateMachine.defaultState = state;
            EditorUtility.SetDirty(lobby);
        }
        SetLoops(lobby, "idle", "idel", "looby");

        string path = Prefabs + prefabName + ".prefab";
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            Animator a = PutAnimator(root, lobby);
            if (a == null) return;
            PrefabUtility.SaveAsPrefabAsset(root, path);
            Debug.Log($"ToyAnim: {prefabName} ready (lobby controller on '{a.name}').");
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    // Animator on the MODEL child (the topmost child that holds a skinned mesh); the root keeps no Animator
    private static Animator PutAnimator(GameObject root, RuntimeAnimatorController controller)
    {
        SkinnedMeshRenderer skin = root.GetComponentInChildren<SkinnedMeshRenderer>(true);
        Transform model = root.transform;
        if (skin != null)
        {
            model = skin.transform;
            while (model.parent != null && model.parent != root.transform) model = model.parent;
        }
        else
        {
            Debug.LogWarning("ToyAnim: no skinned mesh in " + root.name + ", the Animator goes on the root.");
        }

        Animator a = model.GetComponent<Animator>();
        if (a == null) a = model.gameObject.AddComponent<Animator>();
        a.runtimeAnimatorController = controller;
        a.applyRootMotion = false;

        if (a.avatar == null)
        {
            AnimationClip clip = controller.animationClips.FirstOrDefault(c => c != null);
            if (clip != null)
            {
                string fbx = AssetDatabase.GetAssetPath(clip);
                Avatar avatar = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Avatar>().FirstOrDefault();
                if (avatar != null) a.avatar = avatar;
            }
        }

        if (model != root.transform)
        {
            Animator rootAnimator = root.GetComponent<Animator>();
            if (rootAnimator != null) Object.DestroyImmediate(rootAnimator);
        }
        return a;
    }

    // Idle / walk clips repeat. Other clips are not changed.
    private static void SetLoops(RuntimeAnimatorController controller, params string[] keys)
    {
        var fbxPaths = controller.animationClips
            .Where(c => c != null)
            .Select(c => AssetDatabase.GetAssetPath(c))
            .Where(p => p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase))
            .Distinct().ToList();

        foreach (string fbx in fbxPaths)
        {
            ModelImporter importer = AssetImporter.GetAtPath(fbx) as ModelImporter;
            if (importer == null) continue;
            ModelImporterClipAnimation[] clips = importer.clipAnimations;
            if (clips == null || clips.Length == 0) clips = importer.defaultClipAnimations;

            bool changed = false;
            foreach (ModelImporterClipAnimation clip in clips)
            {
                string lower = clip.name.ToLowerInvariant();
                if (!keys.Any(k => lower.Contains(k))) continue;
                if (clip.loopTime) continue;
                clip.loopTime = true;
                clip.loopPose = true;
                changed = true;
            }
            if (!changed) continue;
            importer.clipAnimations = clips;
            importer.SaveAndReimport();
        }
    }
}
