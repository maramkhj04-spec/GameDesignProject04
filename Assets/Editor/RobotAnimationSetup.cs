using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Menu: Toy Anim / Robot Setup (game prefab)
/// One-time setup of the Robot GAME prefab (Assets/Prefabs/Robot.prefab) and Robot.controller.
///   Controller : keeps the Base Layer as it is (ToyAnimator plays it by clip name).
///                Adds "Arm" (Robot_hand_Baked, arm bones + hand bone) and "Fingers" (Hand.fbx clip, finger bones).
///                The two layer masks are saved INSIDE Robot.controller (no new asset files).
///   Prefab     : bone names back to the FBX names (the clip paths need them), ArmAnchor on the wrist bone,
///                HandAnchor on the hand bone, the old GrabPack turned off (kept), RobotArm + ToyAnimator linked.
///                The extending arm = RobotArm moves the Robot's own hand bone (joint20) and draws the line from the wrist.
/// The lobby prefab, RobotLobby.controller, the other toys and the scenes are not touched.
/// Backups are in D:\UIDesign\Robot_Backup. Safe to run again.
/// </summary>
public static class RobotAnimationSetup
{
    private const string PrefabPath = "Assets/Prefabs/Robot.prefab";
    private const string ControllerPath = "Assets/Assets/character/Robot/Robot.controller";
    private const string RobotFbx = "Assets/Assets/character/Robot/Robot.fbx";
    private const string HandFbx = "Assets/Assets/character/Robot/Hand.fbx";

    private const string ArmClipName = "Robot_hand_Baked";
    private const string ArmLayer = "Arm";
    private const string ArmState = "ArmRaise";
    private const string FingerLayer = "Fingers";
    private const string FingerState = "HandGrip";
    private const string ArmMaskName = "Robot_ArmMask";
    private const string FingerMaskName = "Robot_FingersMask";

    // Bone paths inside Robot.fbx (relative to the model root, where the Animator is)
    private const string ShoulderPath = "joint41/joint42/joint5/joint6/joint12";
    private const string WristPath = ShoulderPath + "/joint13/joint14/joint15/joint16/joint17/joint18";
    private const string HandBonePath = "joint20";

    [MenuItem("Toy Anim/Robot Setup (game prefab)")]
    public static void Run()
    {
        AnimatorController controller = SetupController();
        if (controller == null) return;
        SetupPrefab(controller);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("RobotAnim: Robot setup finished.");
    }

    #region Controller

    private static AnimatorController SetupController()
    {
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        if (controller == null) { Debug.LogError("RobotAnim: controller not found: " + ControllerPath); return null; }

        AnimationClip armClip = LoadClips(RobotFbx).FirstOrDefault(c => c.name == ArmClipName);
        AnimationClip handClip = LoadClips(HandFbx).FirstOrDefault();
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(RobotFbx);
        if (armClip == null) { Debug.LogError("RobotAnim: clip not found: " + ArmClipName); return null; }
        if (handClip == null) { Debug.LogError("RobotAnim: no clip in " + HandFbx); return null; }
        if (model == null) { Debug.LogError("RobotAnim: model not found: " + RobotFbx); return null; }

        // Running again: remove the old Arm / Fingers layers and masks first
        for (int i = controller.layers.Length - 1; i > 0; i--)
            if (controller.layers[i].name == ArmLayer || controller.layers[i].name == FingerLayer)
                controller.RemoveLayer(i);
        foreach (AvatarMask old in AssetDatabase.LoadAllAssetsAtPath(ControllerPath).OfType<AvatarMask>().ToList())
            if (old.name == ArmMaskName || old.name == FingerMaskName)
                Object.DestroyImmediate(old, true);

        // Arm: the arm chain (shoulder -> wrist) and the hand bone. Fingers: everything under the hand bone.
        AvatarMask armMask = MakeMask(model.transform, ArmMaskName,
            p => p == HandBonePath || p == ShoulderPath || p.StartsWith(ShoulderPath + "/"));
        AvatarMask fingerMask = MakeMask(model.transform, FingerMaskName,
            p => p.StartsWith(HandBonePath + "/"));
        AssetDatabase.AddObjectToAsset(armMask, controller);
        AssetDatabase.AddObjectToAsset(fingerMask, controller);

        // Weight 0 at start: RobotArm fades the Arm layer in when F is pressed
        AddLayer(controller, ArmLayer, ArmState, armClip, armMask, 0f);
        // Weight 1: the body clips never move the fingers, so this layer only opens / closes the hand
        AddLayer(controller, FingerLayer, FingerState, handClip, fingerMask, 1f);

        EditorUtility.SetDirty(controller);
        Debug.Log($"RobotAnim: controller ready (Arm = {armClip.name}, Fingers = {handClip.name}).");
        return controller;
    }

    private static List<AnimationClip> LoadClips(string fbx)
    {
        return AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<AnimationClip>()
            .Where(c => !c.name.StartsWith("__preview__")).ToList();
    }

    private static AvatarMask MakeMask(Transform modelRoot, string maskName, System.Func<string, bool> active)
    {
        AvatarMask mask = new AvatarMask { name = maskName };
        mask.AddTransformPath(modelRoot, true);
        for (int i = 0; i < mask.transformCount; i++)
            mask.SetTransformActive(i, active(mask.GetTransformPath(i)));
        // Generic rig: the humanoid body parts are not used
        for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
            mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, false);
        return mask;
    }

    // One state, speed 0. RobotArm sets its normalized time (0 -> 1 forwards, 1 -> 0 backwards).
    private static void AddLayer(AnimatorController controller, string layerName, string stateName,
                                 AnimationClip clip, AvatarMask mask, float weight)
    {
        AnimatorStateMachine sm = new AnimatorStateMachine
        {
            name = layerName,
            hideFlags = HideFlags.HideInHierarchy
        };
        AssetDatabase.AddObjectToAsset(sm, controller);

        AnimatorState state = sm.AddState(stateName);
        state.motion = clip;
        state.speed = 0f;
        state.writeDefaultValues = true;
        sm.defaultState = state;

        controller.AddLayer(new AnimatorControllerLayer
        {
            name = layerName,
            stateMachine = sm,
            avatarMask = mask,
            blendingMode = AnimatorLayerBlendingMode.Override,
            defaultWeight = weight
        });
    }

    #endregion

    #region Prefab

    private static void SetupPrefab(AnimatorController controller)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            Player player = root.GetComponent<Player>();
            RobotArm arm = root.GetComponent<RobotArm>();
            if (player == null || arm == null) { Debug.LogError("RobotAnim: Player or RobotArm missing on the Robot root."); return; }

            // The model child = the root child that holds the Robot.fbx instance (it already has the Animator)
            Transform model = null;
            foreach (Transform child in root.transform)
            {
                GameObject source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(child.gameObject);
                if (source != null && AssetDatabase.GetAssetPath(source) == RobotFbx) { model = child; break; }
            }
            if (model == null) { Debug.LogError("RobotAnim: the Robot.fbx model is not a child of the prefab root."); return; }

            // 1) Bone names back to the FBX names (renamed bones break every clip path)
            foreach (Transform t in model.GetComponentsInChildren<Transform>(true))
            {
                if (t == model) continue;
                GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject);
                if (source == null || source.name == t.name) continue;
                Debug.Log($"RobotAnim: name '{t.name}' set back to '{source.name}'.");
                t.gameObject.name = source.name;
            }

            Transform wrist = model.Find(WristPath);
            Transform handBone = model.Find(HandBonePath);
            if (wrist == null || handBone == null) { Debug.LogError("RobotAnim: wrist or hand bone not found in the model."); return; }

            // 2) Current RobotArm links (they point into the old GrabPack hand)
            SerializedObject so = new SerializedObject(arm);
            Transform oldHand = so.FindProperty("hand").objectReferenceValue as Transform;
            Transform armAnchor = so.FindProperty("armAnchor").objectReferenceValue as Transform;
            Transform handAnchor = so.FindProperty("handAnchor").objectReferenceValue as Transform;
            LineRenderer line = so.FindProperty("line").objectReferenceValue as LineRenderer;

            if (armAnchor == null) armAnchor = new GameObject("ArmAnchor").transform;
            if (handAnchor == null) handAnchor = new GameObject("HandAnchor").transform;

            // 3) ArmAnchor on the wrist (line start), HandAnchor on the hand bone (line end, the ball sits here)
            armAnchor.SetParent(wrist, false);
            armAnchor.localPosition = Vector3.zero;
            armAnchor.localRotation = Quaternion.identity;
            handAnchor.SetParent(handBone, false);
            handAnchor.localPosition = Vector3.zero;
            handAnchor.localRotation = Quaternion.identity;
            if (line != null) line.transform.SetParent(root.transform, false);

            // 4) Turn off the old GrabPack hand (the Robot's own hand from Robot.fbx now extends). It is kept, not deleted.
            Transform grabPack = null;
            if (oldHand != null && !oldHand.IsChildOf(model))
            {
                grabPack = oldHand;
                while (grabPack.parent != null && grabPack.parent != root.transform) grabPack = grabPack.parent;
            }
            if (grabPack == null)
                foreach (Transform child in root.transform)
                    if (child.name.StartsWith("GrabPack")) { grabPack = child; break; }
            if (grabPack != null && grabPack != model && grabPack.parent == root.transform)
            {
                Debug.Log($"RobotAnim: turned off the old hand '{grabPack.name}' (kept in the prefab).");
                grabPack.gameObject.SetActive(false);
            }

            // 5) The skinned hand mesh: always updated (it flies away from the body)
            List<Renderer> handRenderers = new List<Renderer>();
            foreach (SkinnedMeshRenderer smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.rootBone != handBone && !smr.bones.Contains(handBone)) continue;
                smr.updateWhenOffscreen = true;
                handRenderers.Add(smr);
            }

            // 6) Animator on the model child only
            Animator animator = model.GetComponent<Animator>();
            if (animator == null) animator = model.gameObject.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            Animator rootAnimator = root.GetComponent<Animator>();
            if (rootAnimator != null) Object.DestroyImmediate(rootAnimator);

            // 7) RobotArm links
            so.FindProperty("hand").objectReferenceValue = handBone;
            so.FindProperty("armAnchor").objectReferenceValue = armAnchor;
            so.FindProperty("handAnchor").objectReferenceValue = handAnchor;
            so.FindProperty("animator").objectReferenceValue = animator;
            SerializedProperty list = so.FindProperty("handRenderers");
            list.arraySize = handRenderers.Count;
            for (int i = 0; i < handRenderers.Count; i++)
                list.GetArrayElementAtIndex(i).objectReferenceValue = handRenderers[i];
            so.ApplyModifiedPropertiesWithoutUndo();

            // 8) ToyAnimator on the root (body layer)
            ToyAnimator toy = root.GetComponent<ToyAnimator>();
            if (toy == null) toy = root.AddComponent<ToyAnimator>();
            SerializedObject toySo = new SerializedObject(toy);
            toySo.FindProperty("player").objectReferenceValue = player;
            toySo.FindProperty("animator").objectReferenceValue = animator;
            toySo.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            Debug.Log($"RobotAnim: Robot prefab ready (Animator on '{model.name}', hand renderers: {handRenderers.Count}).");
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    #endregion
}
