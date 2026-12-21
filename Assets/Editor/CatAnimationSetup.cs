using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// One-time setup for the Cat animations. Menu: Toy Anim.
///   1. Cat: Set Clip Loops      : Idle, Walk, Run, Sneak, Sit... loop. Bite, Howl, Flip... play once.
///   2. Cat: Setup Prefab        : puts the Animator with Cat.controller on the cat MODEL (the child that holds the
///                                 skeleton, so the clip paths match), removes the wrong Animator on the root,
///                                 and adds CatAnimator to the root.
/// Run 1 first, then 2. Both can be run again safely.
/// </summary>
public static class CatAnimationSetup
{
    private const string FbxPath = "Assets/Assets/character/Cat/cat.fbx";
    private const string PrefabPath = "Assets/Prefabs/cat.prefab";
    private const string ControllerPath = "Assets/Assets/character/Cat/Cat.controller";

    // Clips that repeat (the name after the "Skinned Mesh 2|")
    private static readonly string[] LoopClips =
        { "Idle", "Idle_Alert", "Walk", "Trot", "Run", "Run_Cat", "Sneak", "Sneak_Cat", "Sit", "Sit_Cat" };

    [MenuItem("Toy Anim/Cat 1 Set Clip Loops")]
    public static void SetClipLoops()
    {
        ModelImporter importer = AssetImporter.GetAtPath(FbxPath) as ModelImporter;
        if (importer == null) { Debug.LogError("ToyAnim: cat.fbx not found at " + FbxPath); return; }

        ModelImporterClipAnimation[] clips = importer.clipAnimations;
        if (clips == null || clips.Length == 0) clips = importer.defaultClipAnimations;

        int loops = 0;
        foreach (ModelImporterClipAnimation clip in clips)
        {
            string shortName = clip.name.Contains("|") ? clip.name.Substring(clip.name.LastIndexOf('|') + 1) : clip.name;
            bool loop = LoopClips.Contains(shortName);
            clip.loopTime = loop;
            clip.loopPose = loop;
            if (loop) loops++;
        }

        importer.clipAnimations = clips;
        importer.SaveAndReimport();
        Debug.Log($"ToyAnim: cat clips updated: {loops} loop, {clips.Length - loops} play once.");
    }

    [MenuItem("Toy Anim/Cat 2 Setup Prefab")]
    public static void SetupPrefab()
    {
        RuntimeAnimatorController controller = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(ControllerPath);
        if (controller == null) { Debug.LogError("ToyAnim: Cat.controller not found at " + ControllerPath); return; }

        Avatar avatar = AssetDatabase.LoadAllAssetsAtPath(FbxPath).OfType<Avatar>().FirstOrDefault();

        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            CatAI catAI = root.GetComponent<CatAI>();
            if (catAI == null) { Debug.LogError("ToyAnim: the cat prefab has no CatAI on the root."); return; }

            // The cat MODEL: the child that holds the skinned mesh and the skeleton
            SkinnedMeshRenderer skin = root.GetComponentInChildren<SkinnedMeshRenderer>(true);
            if (skin == null) { Debug.LogError("ToyAnim: no SkinnedMeshRenderer under the cat prefab."); return; }
            Transform model = skin.transform;
            while (model.parent != null && model.parent != root.transform) model = model.parent;

            Animator modelAnimator = model.GetComponent<Animator>();
            if (modelAnimator == null) modelAnimator = model.gameObject.AddComponent<Animator>();
            modelAnimator.runtimeAnimatorController = controller;
            if (modelAnimator.avatar == null && avatar != null) modelAnimator.avatar = avatar;
            modelAnimator.applyRootMotion = false;

            // The Animator on the root cannot move the model (the clip paths do not match from there)
            Animator rootAnimator = root.GetComponent<Animator>();
            if (rootAnimator != null) Object.DestroyImmediate(rootAnimator);

            CatAnimator catAnimator = root.GetComponent<CatAnimator>();
            if (catAnimator == null) catAnimator = root.AddComponent<CatAnimator>();
            SerializedObject so = new SerializedObject(catAnimator);
            so.FindProperty("cat").objectReferenceValue = catAI;
            so.FindProperty("animator").objectReferenceValue = modelAnimator;
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            Debug.Log("ToyAnim: cat prefab ready. Animator + Cat.controller are on '" + model.name + "', CatAnimator is on the root.");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }
}
